using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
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
            TimeSpan.FromSeconds(3),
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
