using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Launching;
using RevitWorkerPool.Pipe;
using RevitWorkerPool.Startup;
using ricaun.NUnit.Models;

namespace RevitWorkerPool.Tests;

[TestFixture]
public class PipeProtocolTests
{
    [Test]
    public async Task ConnectAndWaitForReady_RejectsHungPipeWhereIsBusyStaysTrue()
    {
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_hung_busy"
        });

        using var client = new RevitPipeTestClient(worker.PipeName);

        Assert.ThrowsAsync<TimeoutException>(async () =>
            await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromMilliseconds(250)));
    }

    [Test]
    public async Task ConnectAndWaitForReady_RejectsSilentPipeWithNoServerMessage()
    {
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.SuppressInitialMessage = true;
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_silent_pipe"
        });

        using var client = new RevitPipeTestClient(worker.PipeName);

        // Default TestResponse.IsBusy is false; client must NOT treat pipe connection alone as ready.
        Assert.ThrowsAsync<TimeoutException>(async () =>
            await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromMilliseconds(250)));
    }

    [Test]
    public async Task ExecuteTests_WaitsForDelayedReady_AndStaysConnectedUntilCompletion()
    {
        bool disconnectedDuringRun = false;
        InProcessPipeTestServer? activeServer = null;

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            activeServer = server;
            server.InitialIsBusy = true;
            server.AutoReadyDelay = TimeSpan.FromMilliseconds(80);
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                await Task.Delay(50, ct);
                disconnectedDuringRun = server.ClientDisconnected;

                var t1 = new TestModel
                {
                    Name = "TestOne",
                    FullName = "Ns.Fixture.TestOne",
                    Success = true,
                    Time = 123.4
                };
                emitTest(t1);

                return new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = "Sample.Tests",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "Fixture",
                            FullName = "Ns.Fixture",
                            Success = true,
                            Tests = new List<TestModel> { t1 }
                        }
                    }
                };
            };
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_ready_run"
        });

        using var client = new RevitPipeTestClient(worker.PipeName);
        await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromSeconds(3));

        var streamed = new List<TestModel>();
        PipeTestExecutionResult result = await client.ExecuteTestsAsync(
            new TestRequest
            {
                TestPathFile = @"C:\temp\Sample.Tests.dll",
                TestFilters = new[] { "*Fixture*" }
            },
            worker,
            inactivityTimeout: TimeSpan.FromSeconds(3),
            hardTimeout: TimeSpan.FromSeconds(10),
            onTestCompleted: streamed.Add);

        Assert.That(disconnectedDuringRun, Is.False);
        Assert.That(activeServer!.ClientDisconnected, Is.False);
        Assert.That(streamed.Count, Is.EqualTo(1));
        Assert.That(result.AssemblyResult, Is.Not.Null);
        Assert.That(result.AssemblyResult!.Tests.Count, Is.EqualTo(1));
        Assert.That(result.AssemblyResult.Tests[0].Tests[0].Time, Is.EqualTo(123.4));
    }

    [Test]
    public async Task RevitPipeTestClientFactory_ForwardsDiagnosticLogger_ToCreatedClient()
    {
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_diag_factory"
        });

        var messages = new List<string>();
        IPipeTestClientFactory factory = new RevitPipeTestClientFactory(msg => messages.Add(msg));

        await using IPipeTestClient client = factory.CreateClient(worker);
        await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromSeconds(3));

        Assert.That(messages, Has.Some.Contains("IsBusy=False"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void LockedDesktop_SerializesAndDeserializes_OnOneShotRunResultAndWarmResult(bool lockedDesktop)
    {
        var runResult = new OneShotRunResult
        {
            Success = false,
            ExitCode = 2,
            Version = 2026,
            TrxPath = @"C:\temp\out.trx",
            LockedDesktop = lockedDesktop,
            Error = lockedDesktop ? "Desktop locked." : "Generic error."
        };

        string runJson = JsonConvert.SerializeObject(runResult, Formatting.None);
        var runObj = JObject.Parse(runJson);
        Assert.That(runObj["lockedDesktop"], Is.Not.Null);
        Assert.That(runObj["lockedDesktop"]!.Value<bool>(), Is.EqualTo(lockedDesktop));
        OneShotRunResult? runRoundTrip = JsonConvert.DeserializeObject<OneShotRunResult>(runJson);
        Assert.That(runRoundTrip!.LockedDesktop, Is.EqualTo(lockedDesktop));

        var warmResult = new WarmResult
        {
            Success = false,
            ExitCode = 2,
            Version = 2026,
            TargetCount = 2,
            ReadyCount = 0,
            LockedDesktop = lockedDesktop,
            Error = lockedDesktop ? "Desktop locked." : "Generic error."
        };

        string warmJson = JsonConvert.SerializeObject(warmResult, Formatting.None);
        var warmObj = JObject.Parse(warmJson);
        Assert.That(warmObj["lockedDesktop"], Is.Not.Null);
        Assert.That(warmObj["lockedDesktop"]!.Value<bool>(), Is.EqualTo(lockedDesktop));
        WarmResult? warmRoundTrip = JsonConvert.DeserializeObject<WarmResult>(warmJson);
        Assert.That(warmRoundTrip!.LockedDesktop, Is.EqualTo(lockedDesktop));
    }

    [Test]
    public void ConnectAndWaitForReady_PipeNeverOpenedTimeout_TagsLockedDesktop()
    {
        var probe = new CountingDesktopLockProbe(DesktopLockProbeResult.Locked("Input desktop is 'Winlogon'."));
        var worker = new LaunchedWorkerProcess(
            processId: 99991,
            processName: $"MissingPipe_{Guid.NewGuid():N}",
            workerId: "w_missing_pipe_lock",
            hasExited: () => false,
            exitCode: () => null,
            terminateAsync: _ => Task.CompletedTask);

        using var client = new RevitPipeTestClient(worker.PipeName, diagnosticLogger: null, desktopLockProbe: probe);

        BootTimeoutException? ex = Assert.ThrowsAsync<BootTimeoutException>(async () =>
            await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromMilliseconds(150)));

        Assert.That(ex, Is.Not.Null);
        Assert.That(ex!.IsLockedDesktop, Is.True);
        Assert.That(ex.ProbedDesktopLock, Is.True);
        Assert.That(ex.Message, Does.Contain("pipe"));
        Assert.That(ex.Message, Does.Contain("[LOCKED_DESKTOP]"));
        Assert.That(ex.Message, Does.Contain("Winlogon"));
        Assert.That(probe.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ConnectAndWaitForReady_IsBusyTimeout_TagsLockedDesktop()
    {
        var probe = new CountingDesktopLockProbe(DesktopLockProbeResult.Locked("Active screensaver detected."));
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_isbusy_lock"
        });

        var factory = new RevitPipeTestClientFactory(diagnosticLogger: null, desktopLockProbe: probe);
        await using IPipeTestClient client = factory.CreateClient(worker);

        BootTimeoutException? ex = Assert.ThrowsAsync<BootTimeoutException>(async () =>
            await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromMilliseconds(200)));

        Assert.That(ex, Is.Not.Null);
        Assert.That(ex!.IsLockedDesktop, Is.True);
        Assert.That(ex.ProbedDesktopLock, Is.True);
        Assert.That(ex.Message, Does.Contain("IsBusy == false"));
        Assert.That(ex.Message, Does.Contain("[LOCKED_DESKTOP]"));
        Assert.That(ex.Message, Does.Contain("screensaver"));
        Assert.That(probe.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ConnectAndWaitForReady_WorkerExitsBeforePipeOpens_ThrowsPrePipeWorkerExitException()
    {
        const int crashExitCode = -1073740791; // 0xC0000409
        using var launcher = new StubWorkerProcessLauncher(
            prePipeExitCodeProvider: _ => crashExitCode);

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2027,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_prepipe_crash"
        });

        using var client = new RevitPipeTestClient(worker.PipeName);

        PrePipeWorkerExitException? ex = Assert.ThrowsAsync<PrePipeWorkerExitException>(async () =>
            await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromSeconds(2)));

        Assert.That(ex, Is.Not.Null);
        Assert.That(ex!.ProcessId, Is.EqualTo(worker.ProcessId));
        Assert.That(ex.ExitCode, Is.EqualTo(crashExitCode));
        Assert.That(ex.PipeName, Is.EqualTo(worker.PipeName));
        Assert.That(ex.WorkerId, Is.EqualTo("w_prepipe_crash"));
        Assert.That(ex.Message, Does.Contain("-1073740791"));
        Assert.That(ex.Message, Does.Contain(worker.PipeName));
    }

    [Test]
    public async Task ConnectAndWaitForReady_WorkerExitsAfterPipeOpens_DoesNotThrowPrePipeWorkerExitException()
    {
        InProcessPipeTestServer? activeServer = null;
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            activeServer = server;
            server.InitialIsBusy = true;
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2027,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_postpipe_exit"
        });

        using var client = new RevitPipeTestClient(worker.PipeName);

        // Terminate the worker shortly after the pipe opens and handshake starts.
        _ = Task.Run(async () =>
        {
            while (!activeServer!.ClientEverConnected)
            {
                await Task.Delay(5);
            }

            await worker.TerminateAsync();
        });

        Exception? ex = Assert.CatchAsync<Exception>(async () =>
            await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromSeconds(3)));

        Assert.That(ex, Is.Not.Null);
        Assert.That(ex, Is.Not.InstanceOf<PrePipeWorkerExitException>());
    }

    [Test]
    public async Task ExecuteTests_HealthyShardExceeding600Seconds_SucceedsWhenTestsResetInactivityTimer()
    {
        var clock = new WatchdogManualTimeProvider();
        var releaseStep2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStep3 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var test1Emitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var test2Emitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var test3Emitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                var t1 = new TestModel { Name = "T1", FullName = "Ns.Fixture.T1", Success = true, Time = 300_000 };
                var t2 = new TestModel { Name = "T2", FullName = "Ns.Fixture.T2", Success = true, Time = 300_000 };
                var t3 = new TestModel { Name = "T3", FullName = "Ns.Fixture.T3", Success = true, Time = 300_000 };

                await releaseStep2.Task.WaitAsync(ct);
                emitTest(t1);
                test1Emitted.TrySetResult(true);

                await releaseStep3.Task.WaitAsync(ct);
                emitTest(t2);
                test2Emitted.TrySetResult(true);

                await releaseFinish.Task.WaitAsync(ct);
                emitTest(t3);
                test3Emitted.TrySetResult(true);

                return new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = "Sample.Tests",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "Fixture",
                            FullName = "Ns.Fixture",
                            Success = true,
                            Tests = new List<TestModel> { t1, t2, t3 }
                        }
                    }
                };
            };
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_long_healthy"
        });

        using var client = new RevitPipeTestClient(worker.PipeName, timeProvider: clock);
        await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromSeconds(3));

        var received = new List<TestModel>();
        var test1Observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var test2Observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var test3Observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<PipeTestExecutionResult> execTask = client.ExecuteTestsAsync(
            new TestRequest { TestPathFile = @"C:\temp\Sample.Tests.dll" },
            worker,
            inactivityTimeout: TimeSpan.FromSeconds(600),
            hardTimeout: TimeSpan.FromSeconds(3600),
            onTestCompleted: test =>
            {
                received.Add(test);
                if (test.Name == "T1") test1Observed.TrySetResult(true);
                if (test.Name == "T2") test2Observed.TrySetResult(true);
                if (test.Name == "T3") test3Observed.TrySetResult(true);
            });

        await clock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(3));

        clock.Advance(TimeSpan.FromSeconds(350));
        releaseStep2.TrySetResult(true);
        await test1Observed.Task.WaitAsync(TimeSpan.FromSeconds(3));

        clock.Advance(TimeSpan.FromSeconds(350)); // total 700s > 600s!
        releaseStep3.TrySetResult(true);
        await test2Observed.Task.WaitAsync(TimeSpan.FromSeconds(3));

        clock.Advance(TimeSpan.FromSeconds(350)); // total 1050s > 600s!
        releaseFinish.TrySetResult(true);
        await test3Observed.Task.WaitAsync(TimeSpan.FromSeconds(3));

        PipeTestExecutionResult result = await execTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(received.Count, Is.EqualTo(3));
        Assert.That(result.AssemblyResult, Is.Not.Null);
    }

    [Test]
    public async Task ExecuteTests_SilentBeforeFirstTest_ThrowsInactivityTimeoutWithNoneSentinel()
    {
        var clock = new WatchdogManualTimeProvider();
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (_, _, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new TestAssemblyModel();
            };
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_silent_pre_first"
        });

        using var client = new RevitPipeTestClient(worker.PipeName, timeProvider: clock);
        await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromSeconds(3));

        Task<PipeTestExecutionResult> execTask = client.ExecuteTestsAsync(
            new TestRequest { TestPathFile = @"C:\temp\Sample.Tests.dll" },
            worker,
            inactivityTimeout: TimeSpan.FromSeconds(600),
            hardTimeout: TimeSpan.FromSeconds(3600));

        await clock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(599));
        Assert.That(execTask.IsCompleted, Is.False);

        clock.Advance(TimeSpan.FromSeconds(1));

        PipeExecutionTimeoutException? ex = Assert.ThrowsAsync<PipeExecutionTimeoutException>(async () =>
            await execTask.WaitAsync(TimeSpan.FromSeconds(3)));

        Assert.That(ex, Is.Not.Null);
        Assert.That(ex!.TimeoutKind, Is.EqualTo(PipeExecutionTimeoutException.InactivityKind));
        Assert.That(ex.LastCompletedTest, Is.EqualTo(PipeExecutionTimeoutException.NoCompletedTestSentinel));
        Assert.That(ex.LastCompletedTest, Is.EqualTo("<none>"));
        Assert.That(ex.SilentDuration, Is.EqualTo(TimeSpan.FromSeconds(600)));
        Assert.That(ex.Message, Does.Contain("inactivity"));
        Assert.That(ex.Message, Does.Contain("<none>"));
    }

    [Test]
    public async Task ExecuteTests_SilentAfterFirstTest_ThrowsInactivityTimeoutWithLastCompletedTest()
    {
        var clock = new WatchdogManualTimeProvider();
        var test1Observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (_, emitTest, ct) =>
            {
                emitTest(new TestModel
                {
                    Name = "FirstTest",
                    FullName = "Ns.Fixture.FirstTest",
                    Success = true,
                    Time = 1200
                });
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new TestAssemblyModel();
            };
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_silent_after_first"
        });

        using var client = new RevitPipeTestClient(worker.PipeName, timeProvider: clock);
        await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromSeconds(3));

        Task<PipeTestExecutionResult> execTask = client.ExecuteTestsAsync(
            new TestRequest { TestPathFile = @"C:\temp\Sample.Tests.dll" },
            worker,
            inactivityTimeout: TimeSpan.FromSeconds(600),
            hardTimeout: TimeSpan.FromSeconds(3600),
            onTestCompleted: _ => test1Observed.TrySetResult(true));

        await clock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(120));
        await test1Observed.Task.WaitAsync(TimeSpan.FromSeconds(3));

        clock.Advance(TimeSpan.FromSeconds(599));
        Assert.That(execTask.IsCompleted, Is.False);

        clock.Advance(TimeSpan.FromSeconds(1));

        PipeExecutionTimeoutException? ex = Assert.ThrowsAsync<PipeExecutionTimeoutException>(async () =>
            await execTask.WaitAsync(TimeSpan.FromSeconds(3)));

        Assert.That(ex, Is.Not.Null);
        Assert.That(ex!.TimeoutKind, Is.EqualTo(PipeExecutionTimeoutException.InactivityKind));
        Assert.That(ex.LastCompletedTest, Is.EqualTo("Ns.Fixture.FirstTest"));
        Assert.That(ex.SilentDuration, Is.EqualTo(TimeSpan.FromSeconds(600)));
    }

    [Test]
    public async Task ExecuteTests_TricklingCompletions_CancelsAtHardOuterCeiling()
    {
        var clock = new WatchdogManualTimeProvider();
        var nextTick = new SemaphoreSlim(0, 20);
        TaskCompletionSource<bool> currentObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (_, emitTest, ct) =>
            {
                for (int i = 1; i <= 20; i++)
                {
                    await nextTick.WaitAsync(ct);
                    emitTest(new TestModel
                    {
                        Name = $"Trickle{i}",
                        FullName = $"Ns.Fixture.Trickle{i}",
                        Success = true,
                        Time = 100
                    });
                }

                return new TestAssemblyModel();
            };
        });

        await using LaunchedWorkerProcess worker = await launcher.LaunchAsync(new WorkerLaunchRequest
        {
            RevitVersion = 2026,
            ExecutablePath = "Revit.exe",
            WorkerId = "w_trickle_hard"
        });

        using var client = new RevitPipeTestClient(worker.PipeName, timeProvider: clock);
        await client.ConnectAndWaitForReadyAsync(worker, TimeSpan.FromSeconds(3));

        Task<PipeTestExecutionResult> execTask = client.ExecuteTestsAsync(
            new TestRequest { TestPathFile = @"C:\temp\Sample.Tests.dll" },
            worker,
            inactivityTimeout: TimeSpan.FromSeconds(600),
            hardTimeout: TimeSpan.FromSeconds(3600),
            onTestCompleted: _ => currentObserved.TrySetResult(true));

        await clock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(3));

        // 11 completions spaced 300s apart -> t = 3300s (never hits 600s inactivity!)
        for (int i = 1; i <= 11; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(300));
            currentObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            nextTick.Release();
            await currentObserved.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }

        // Advance remaining 300s to hit 3600s hard outer ceiling.
        clock.Advance(TimeSpan.FromSeconds(299));
        Assert.That(execTask.IsCompleted, Is.False);

        clock.Advance(TimeSpan.FromSeconds(1));

        PipeExecutionTimeoutException? ex = Assert.ThrowsAsync<PipeExecutionTimeoutException>(async () =>
            await execTask.WaitAsync(TimeSpan.FromSeconds(3)));

        Assert.That(ex, Is.Not.Null);
        Assert.That(ex!.TimeoutKind, Is.EqualTo(PipeExecutionTimeoutException.HardKind));
        Assert.That(ex.LastCompletedTest, Is.EqualTo("Ns.Fixture.Trickle11"));
        Assert.That(ex.SilentDuration, Is.EqualTo(TimeSpan.FromSeconds(300)));
        Assert.That(ex.ConfiguredTimeout, Is.EqualTo(TimeSpan.FromSeconds(3600)));
    }

    private sealed class CountingDesktopLockProbe : IDesktopLockProbe
    {
        private readonly DesktopLockProbeResult _result;
        public int CallCount;

        public CountingDesktopLockProbe(DesktopLockProbeResult result)
        {
            _result = result;
        }

        public DesktopLockProbeResult Probe()
        {
            System.Threading.Interlocked.Increment(ref CallCount);
            return _result;
        }
    }

    [TestCase("", "\"\"")]
    [TestCase(@"C:\repo\", @"C:\repo\")]
    [TestCase(@"C:\my repo\", "\"C:\\my repo\\\\\"")]
    [TestCase("a\"b", "\"a\\\"b\"")]
    [TestCase(@"a\""b", "\"a\\\\\\\"b\"")]
    [TestCase("tab\tpath\\", "\"tab\tpath\\\\\"")]
    public void QuoteArg_HandlesTrailingBackslashesAndEmbeddedQuotes_PerCommandLineToArgvW(
        string rawArgument,
        string expectedQuoted)
    {
        string quoted = Win32ProcessLaunchUtilities.QuoteArg(rawArgument);
        Assert.That(quoted, Is.EqualTo(expectedQuoted));

        if (OperatingSystem.IsWindows())
        {
            string[] parsed = ParseWindowsCommandLine($"app.exe {quoted}");
            Assert.That(parsed, Is.EqualTo(new[] { "app.exe", rawArgument }));
        }
    }

    [Test]
    public void SetMaxWorkers_WireContract_SerializesCamelCaseCommandAndStatusDiagnostics()
    {
        Assert.That(SupervisorIpcCommands.SetMaxWorkers, Is.EqualTo("setMaxWorkers"));

        var req = new SupervisorIpcRequest
        {
            Command = SupervisorIpcCommands.SetMaxWorkers,
            MaxWorkers = 16
        };

        var reqObj = JObject.Parse(JsonConvert.SerializeObject(req, Formatting.None));
        Assert.That(reqObj["command"]!.Value<string>(), Is.EqualTo("setMaxWorkers"));
        Assert.That(reqObj["maxWorkers"]!.Value<int>(), Is.EqualTo(16));

        var status = new PoolStatusSnapshot
        {
            ActiveCap = 16,
            AdmissionFloor = 4,
            MaxConcurrentBoots = 4,
            AvailableMemoryBytes = 20UL * 1024 * 1024 * 1024,
            EffectiveAvailableMemoryBytes = 18UL * 1024 * 1024 * 1024,
            RamAdmissionAllowed = true,
            BootThrottled = false
        };

        var scaleResult = new ScaleResult
        {
            Success = true,
            ExitCode = 0,
            PreviousCap = 8,
            ActiveCap = 16,
            Status = status
        };

        var scaleObj = JObject.Parse(JsonConvert.SerializeObject(scaleResult, Formatting.None));
        Assert.That(scaleObj["previousCap"]!.Value<int>(), Is.EqualTo(8));
        Assert.That(scaleObj["activeCap"]!.Value<int>(), Is.EqualTo(16));
        Assert.That(scaleObj["status"]!["activeCap"]!.Value<int>(), Is.EqualTo(16));
        Assert.That(scaleObj["status"]!["admissionFloor"]!.Value<int>(), Is.EqualTo(4));
        Assert.That(scaleObj["status"]!["maxConcurrentBoots"]!.Value<int>(), Is.EqualTo(4));
        Assert.That(scaleObj["status"]!["availableMemoryBytes"]!.Value<ulong>(), Is.EqualTo(20UL * 1024 * 1024 * 1024));
        Assert.That(scaleObj["status"]!["effectiveAvailableMemoryBytes"]!.Value<ulong>(), Is.EqualTo(18UL * 1024 * 1024 * 1024));
        Assert.That(scaleObj["status"]!["ramAdmissionAllowed"]!.Value<bool>(), Is.True);
        Assert.That(scaleObj["status"]!["bootThrottled"]!.Value<bool>(), Is.False);
    }

    [Test]
    public void SetHeartbeatSeconds_WireContract_SerializesCamelCaseCommandAndHeartbeatResult()
    {
        Assert.That(SupervisorIpcCommands.SetHeartbeatSeconds, Is.EqualTo("setHeartbeatSeconds"));

        var req = new SupervisorIpcRequest
        {
            Command = SupervisorIpcCommands.SetHeartbeatSeconds,
            HeartbeatSeconds = 10,
            RunId = "run-abc"
        };

        var reqObj = JObject.Parse(JsonConvert.SerializeObject(req, Formatting.None));
        Assert.That(reqObj["command"]!.Value<string>(), Is.EqualTo("setHeartbeatSeconds"));
        Assert.That(reqObj["heartbeatSeconds"]!.Value<int>(), Is.EqualTo(10));
        Assert.That(reqObj["runId"]!.Value<string>(), Is.EqualTo("run-abc"));

        var heartbeatResult = new HeartbeatResult
        {
            Success = true,
            ExitCode = 0,
            PreviousHeartbeatSeconds = 60,
            HeartbeatSeconds = 10,
            RunId = "run-abc",
            UpdatedRuns = 1
        };

        var resp = new SupervisorIpcResponse
        {
            Success = true,
            ExitCode = 0,
            HeartbeatResult = heartbeatResult
        };

        var respObj = JObject.Parse(JsonConvert.SerializeObject(resp, Formatting.None));
        Assert.That(respObj["heartbeatResult"]!["previousHeartbeatSeconds"]!.Value<int>(), Is.EqualTo(60));
        Assert.That(respObj["heartbeatResult"]!["heartbeatSeconds"]!.Value<int>(), Is.EqualTo(10));
        Assert.That(respObj["heartbeatResult"]!["runId"]!.Value<string>(), Is.EqualTo("run-abc"));
        Assert.That(respObj["heartbeatResult"]!["updatedRuns"]!.Value<int>(), Is.EqualTo(1));
    }

    [Test]
    public async Task SendStreamingAsync_SerializesConcurrentProgressFrames_AndReturnsFinalResult()
    {
        string pipeName = $"Synthetic_IpcStream_{Guid.NewGuid():N}";
        const int concurrentTasks = 8;
        const int eventsPerTask = 20;

        await using var server = new SupervisorIpcServer(
            pipeName,
            async (req, onProgress, ct) =>
            {
                Assert.That(req.StreamProgress, Is.True);
                Assert.That(onProgress, Is.Not.Null);

                var emitters = new Task[concurrentTasks];
                for (int t = 0; t < concurrentTasks; t++)
                {
                    int taskIdx = t;
                    emitters[t] = Task.Run(async () =>
                    {
                        for (int i = 0; i < eventsPerTask; i++)
                        {
                            await onProgress!(new ProgressEvent
                            {
                                Kind = ProgressEventKinds.ShardStarted,
                                RunId = req.RunId ?? "run-1",
                                ShardIndex = taskIdx * 100 + i,
                                WorkerId = $"w_{taskIdx}_{i}",
                                TestCount = i + 1,
                                EstimatedMs = (i + 1) * 1000.0
                            });
                        }
                    }, ct);
                }

                await Task.WhenAll(emitters);

                return new SupervisorIpcResponse
                {
                    RequestId = req.RequestId,
                    Success = true,
                    ExitCode = 0,
                    RunResult = new OneShotRunResult
                    {
                        Success = true,
                        ExitCode = 0,
                        Version = 2027,
                        TotalTests = concurrentTasks * eventsPerTask,
                        PassedTests = concurrentTasks * eventsPerTask,
                        ShimEnabled = true
                    }
                };
            });

        server.Start();

        var receivedEvents = new List<ProgressEvent>();
        SupervisorIpcResponse response = await SupervisorIpcClient.SendStreamingAsync(
            pipeName,
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = "run-1"
            },
            TimeSpan.FromSeconds(5),
            evt =>
            {
                receivedEvents.Add(evt);
                return Task.CompletedTask;
            });

        Assert.That(response.Success, Is.True);
        Assert.That(response.RunResult, Is.Not.Null);
        Assert.That(response.RunResult!.TotalTests, Is.EqualTo(concurrentTasks * eventsPerTask));
        Assert.That(receivedEvents.Count, Is.EqualTo(concurrentTasks * eventsPerTask));
        Assert.That(receivedEvents, Has.All.Matches<ProgressEvent>(e => e.Kind == ProgressEventKinds.ShardStarted && e.RunId == "run-1"));
    }

    [Test]
    public async Task SupervisorIpcServer_ClientDisconnectDuringProgress_DetachesCleanlyWithoutThrowing()
    {
        string pipeName = $"Synthetic_IpcDisconnect_{Guid.NewGuid():N}";
        var handlerSawDisconnect = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerCompleted = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstProgressSent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var server = new SupervisorIpcServer(
            pipeName,
            async (req, onProgress, ct) =>
            {
                try
                {
                    Assert.That(onProgress, Is.Not.Null);
                    await onProgress!(new ProgressEvent
                    {
                        Kind = ProgressEventKinds.Plan,
                        RunId = "run-dc",
                        ShardCount = 2,
                        UnitCount = 2,
                        FixtureCount = 2
                    });
                    firstProgressSent.TrySetResult(true);

                    // Keep emitting after client disconnects; must never throw IOException/ObjectDisposedException.
                    for (int i = 0; i < 30; i++)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            handlerSawDisconnect.TrySetResult(true);
                        }

                        await onProgress!(new ProgressEvent
                        {
                            Kind = ProgressEventKinds.Heartbeat,
                            RunId = "run-dc",
                            CompletedTests = i,
                            TotalTests = 30
                        });
                        await Task.Delay(15, CancellationToken.None);
                    }

                    handlerCompleted.TrySetResult(null);
                    return new SupervisorIpcResponse
                    {
                        RequestId = req.RequestId,
                        Success = true,
                        ExitCode = 0
                    };
                }
                catch (Exception ex)
                {
                    handlerCompleted.TrySetResult(ex);
                    throw;
                }
            });

        server.Start();

        await using (var rawClient = new System.IO.Pipes.NamedPipeClientStream(
            ".",
            pipeName,
            System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous))
        {
            await rawClient.ConnectAsync(5000);
            string reqJson = JsonConvert.SerializeObject(new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = "run-dc"
            }, Formatting.None);
            await IpcFraming.WriteUtf8LineAsync(rawClient, reqJson);
            string? firstLine = await IpcFraming.ReadUtf8LineAsync(rawClient);
            Assert.That(firstLine, Is.Not.Null.And.Contain("\"progress\""));
            await firstProgressSent.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }

        Exception? handlerEx = await handlerCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(handlerEx, Is.Null);
        Assert.That(await handlerSawDisconnect.Task.WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
    }

    [Test]
    public async Task SupervisorIpcServer_WhenStreamProgressFalse_EmitsOnlySingleResponseLine()
    {
        string pipeName = $"Synthetic_IpcLegacy_{Guid.NewGuid():N}";

        await using var server = new SupervisorIpcServer(
            pipeName,
            async (req, onProgress, ct) =>
            {
                Assert.That(onProgress, Is.Null);
                await Task.Yield();
                return new SupervisorIpcResponse
                {
                    RequestId = req.RequestId,
                    Success = true,
                    ExitCode = 0
                };
            });

        server.Start();

        await using var rawClient = new System.IO.Pipes.NamedPipeClientStream(
            ".",
            pipeName,
            System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous);
        await rawClient.ConnectAsync(5000);
        string reqJson = JsonConvert.SerializeObject(new SupervisorIpcRequest
        {
            Command = SupervisorIpcCommands.Status,
            StreamProgress = false
        }, Formatting.None);
        await IpcFraming.WriteUtf8LineAsync(rawClient, reqJson);

        string? line1 = await IpcFraming.ReadUtf8LineAsync(rawClient);
        string? line2 = await IpcFraming.ReadUtf8LineAsync(rawClient);

        Assert.That(line1, Is.Not.Null);
        Assert.That(line2, Is.Null);
        var resp = JsonConvert.DeserializeObject<SupervisorIpcResponse>(line1!);
        Assert.That(resp!.Success, Is.True);
    }

    [Test]
    public async Task SendStreamingAsync_MalformedNdjsonLine_LogsWarningAndReturnsFinalResult()
    {
        string pipeName = $"Synthetic_IpcMalformed_{Guid.NewGuid():N}";
        using var server = new System.IO.Pipes.NamedPipeServerStream(
            pipeName,
            System.IO.Pipes.PipeDirection.InOut,
            1,
            System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous);

        Task serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            _ = await IpcFraming.ReadUtf8LineAsync(server);
            await IpcFraming.WriteUtf8LineAsync(server, "{not-valid-json");
            string finalLine = JsonConvert.SerializeObject(new SupervisorIpcResponse
            {
                Success = true,
                ExitCode = 0,
                RunResult = new OneShotRunResult
                {
                    Success = true,
                    ExitCode = 0,
                    Version = 2027,
                    TotalTests = 1,
                    PassedTests = 1,
                    ShimEnabled = true
                }
            }, Formatting.None);
            await IpcFraming.WriteUtf8LineAsync(server, finalLine);
        });

        var logs = new List<string>();
        SupervisorIpcResponse response = await SupervisorIpcClient.SendStreamingAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Run, StreamProgress = true },
            TimeSpan.FromSeconds(5),
            onProgress: null,
            cancellationToken: CancellationToken.None,
            diagnosticLogger: logs.Add);

        await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(response.Success, Is.True);
        Assert.That(response.RunResult!.PassedTests, Is.EqualTo(1));
        Assert.That(logs, Has.Some.Contains("malformed NDJSON line").And.Some.Contains("{not-valid-json"));
    }

    [SupportedOSPlatform("windows")]
    private static string[] ParseWindowsCommandLine(string commandLine)
    {
        IntPtr argvPtr = CommandLineToArgvW(commandLine, out int argc);
        if (argvPtr == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        try
        {
            var results = new string[argc];
            for (int i = 0; i < argc; i++)
            {
                IntPtr argPtr = Marshal.ReadIntPtr(argvPtr, i * IntPtr.Size);
                results[i] = Marshal.PtrToStringUni(argPtr) ?? string.Empty;
            }

            return results;
        }
        finally
        {
            _ = LocalFree(argvPtr);
        }
    }

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
