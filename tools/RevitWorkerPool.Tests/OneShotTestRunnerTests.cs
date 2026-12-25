using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Launching;
using RevitWorkerPool.Pipe;
using RevitWorkerPool.Startup;
using ricaun.NUnit.Models;

namespace RevitWorkerPool.Tests;

[TestFixture]
public class OneShotTestRunnerTests
{
    private string _tempRoot = string.Empty;
    private string _fakeAssemblyPath = string.Empty;
    private RevitInstallationDiscovery _discovery = null!;
    private static readonly byte[] CompiledRunnerTestDllBytes = TestAssemblyCompiler.CompileToBytes(
        "Synthetic.RevitTests.2026",
        """
        using NUnit.Framework;

        namespace SyntheticTests.Platform.Host
        {
            [TestFixture]
            public class BootstrapWorkerIsolationRevitTests
            {
                [Test]
                public void SmokeTest() { }
            }
        }

        namespace Ns
        {
            [TestFixture]
            public class FailingFixture
            {
                [Test]
                public void Boom() { }
            }
        }
        """);

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "RevitWorkerPool_RunnerTests",
            Guid.NewGuid().ToString("N"));
        string revit2026Dir = Path.Combine(_tempRoot, "Autodesk", "Revit 2026");
        Directory.CreateDirectory(revit2026Dir);
        File.WriteAllText(Path.Combine(revit2026Dir, "Revit.exe"), string.Empty);

        _fakeAssemblyPath = Path.Combine(_tempRoot, "Synthetic.RevitTests.2026.dll");
        File.WriteAllBytes(_fakeAssemblyPath, CompiledRunnerTestDllBytes);

        _discovery = new RevitInstallationDiscovery(
            () => new[] { Path.Combine(_tempRoot, "Autodesk") },
            () => Array.Empty<UninstallRegistryEntry>());
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Test]
    public async Task RunAsync_PropagatesWorkerId_GeneratesTrx_AndTerminatesWorkerImmediately()
    {
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
            server.AutoReadyDelay = TimeSpan.FromMilliseconds(30);
            server.ExecutionHandler = (req, emitTest, _) =>
            {
                var test = new TestModel
                {
                    Name = "SmokeTest",
                    FullName = "SyntheticTests.Platform.Host.BootstrapWorkerIsolationRevitTests.SmokeTest",
                    Success = true,
                    Time = 42.0
                };
                emitTest(test);
                return Task.FromResult(new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = "Synthetic.RevitTests.2026",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "BootstrapWorkerIsolationRevitTests",
                            FullName = "SyntheticTests.Platform.Host.BootstrapWorkerIsolationRevitTests",
                            Success = true,
                            Tests = new List<TestModel> { test }
                        }
                    }
                });
            };
        });

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        string trxPath = Path.Combine(_tempRoot, "out", "smoke.trx");
        OneShotRunResult result = await runner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = trxPath,
            Filters = new[] { "BootstrapWorkerIsolationRevitTests" },
            WorkerId = "w_explicit_228",
            BootTimeout = TimeSpan.FromSeconds(3),
            ExecutionTimeout = TimeSpan.FromSeconds(5)
        });

        Assert.That(result.Success, Is.True);
        Assert.That(result.ExitCode, Is.EqualTo(0));
        Assert.That(result.Version, Is.EqualTo(2026));
        Assert.That(result.WorkerIds, Is.EqualTo(new[] { "w_explicit_228" }));
        Assert.That(result.ShardCount, Is.EqualTo(1));
        Assert.That(result.TotalTests, Is.EqualTo(1));
        Assert.That(result.PassedTests, Is.EqualTo(1));
        Assert.That(result.FailedTests, Is.EqualTo(0));
        Assert.That(result.SkippedTests, Is.EqualTo(0));
        Assert.That(result.ZeroMatches, Is.False);
        Assert.That(result.ShimEnabled, Is.False);
        Assert.That(File.Exists(trxPath), Is.True);

        var launchedRequest = launcher.LaunchedRequests.Single();
        Assert.That(launchedRequest.WorkerId, Is.EqualTo("w_explicit_228"));

        var workerRecord = launcher.Workers.Single();
        Assert.That(workerRecord.IsTerminated, Is.True, "Worker must be terminated immediately upon run completion.");
        Assert.That(
            workerRecord.Server.ReceivedRequests.Single().TestFilters,
            Is.EqualTo(new[] { "SyntheticTests.Platform.Host.BootstrapWorkerIsolationRevitTests.SmokeTest.*" }));
    }

    [Test]
    public async Task RunAsync_FailsAndTerminatesWorker_WhenBootHangsBusy()
    {
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
        });

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        string trxPath = Path.Combine(_tempRoot, "out", "hung.trx");
        OneShotRunResult result = await runner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = trxPath,
            BootTimeout = TimeSpan.FromMilliseconds(200),
            ExecutionTimeout = TimeSpan.FromSeconds(1)
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.Error, Does.Contain("IsBusy == false"));
        Assert.That(result.WorkerIds.Count, Is.EqualTo(1));
        Assert.That(launcher.Workers.Single().IsTerminated, Is.True);
    }

    [Test]
    public void NormalizeTestFilters_WrapsPlainFragmentsWithWildcards_AndPreservesExplicitWildcards()
    {
        string[] normalized = OneShotTestRunner.NormalizeTestFilters(new[]
        {
            "BootstrapWorkerIsolationRevitTests",
            "*.MyTest*",
            "Ns.Fixture.Test?"
        });

        Assert.That(normalized, Is.EqualTo(new[]
        {
            "*BootstrapWorkerIsolationRevitTests*",
            "*.MyTest*",
            "Ns.Fixture.Test?"
        }));
    }

    [Test]
    public async Task RunAsync_ReportsZeroMatchesAndFailedTestsCorrectly()
    {
        using var zeroLauncher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = (req, _, _) => Task.FromResult(new TestAssemblyModel
            {
                FileName = req.TestPathFile ?? string.Empty,
                Name = "Synthetic.RevitTests.2026",
                Success = true,
                Tests = new List<TestTypeModel>()
            });
        });

        var zeroRunner = new OneShotTestRunner(
            _discovery,
            zeroLauncher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        string zeroTrx = Path.Combine(_tempRoot, "out", "zero.trx");
        OneShotRunResult zeroResult = await zeroRunner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = zeroTrx,
            Filters = new[] { "NonExistentFilter" }
        });

        Assert.That(zeroResult.Success, Is.True);
        Assert.That(zeroResult.ExitCode, Is.EqualTo(0));
        Assert.That(zeroResult.ZeroMatches, Is.True);
        Assert.That(zeroResult.TotalTests, Is.EqualTo(0));
        Assert.That(zeroResult.WorkerIds, Is.Empty);
        Assert.That(zeroResult.ShardCount, Is.EqualTo(0));
        Assert.That(File.Exists(zeroTrx), Is.True);
        Assert.That(zeroLauncher.Workers, Is.Empty, "Zero-match pre-discovery must short-circuit without launching a worker.");

        using var failLauncher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = (req, _, _) => Task.FromResult(new TestAssemblyModel
            {
                FileName = req.TestPathFile ?? string.Empty,
                Name = "Synthetic.RevitTests.2026",
                Success = false,
                Tests = new List<TestTypeModel>
                {
                    new()
                    {
                        Name = "FailingFixture",
                        FullName = "Ns.FailingFixture",
                        Success = false,
                        Tests = new List<TestModel>
                        {
                            new()
                            {
                                Name = "Boom",
                                FullName = "Ns.FailingFixture.Boom",
                                Success = false,
                                Message = "Assertion failed",
                                Time = 15.0
                            }
                        }
                    }
                }
            });
        });

        var failRunner = new OneShotTestRunner(
            _discovery,
            failLauncher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        string failTrx = Path.Combine(_tempRoot, "out", "fail.trx");
        OneShotRunResult failResult = await failRunner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = failTrx
        });

        Assert.That(failResult.Success, Is.False);
        Assert.That(failResult.ExitCode, Is.EqualTo(1));
        Assert.That(failResult.FailedTests, Is.EqualTo(1));
        Assert.That(failResult.TotalTests, Is.EqualTo(1));
        Assert.That(failResult.ZeroMatches, Is.False);
        Assert.That(failLauncher.Workers.Single().IsTerminated, Is.True);
    }

    [Test]
    public async Task RunAsync_ReportsShimEnabledFromLauncher_AndReturnsExitCode2OnFailClosedShimError()
    {
        using var shimmedStub = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = (req, _, _) => Task.FromResult(new TestAssemblyModel
            {
                FileName = req.TestPathFile ?? string.Empty,
                Name = "Synthetic.RevitTests.2026",
                Success = true,
                Tests = new List<TestTypeModel>()
            });
        }, usesCleanShim: true);

        var shimmedRunner = new OneShotTestRunner(
            _discovery,
            shimmedStub,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        OneShotRunResult okResult = await shimmedRunner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "shimmed.trx")
        });

        Assert.That(okResult.Success, Is.True);
        Assert.That(okResult.ShimEnabled, Is.True);

        var failingCleanLauncher = new CleanDetoursProcessLauncher(
            shimDllPath: Path.Combine(_tempRoot, "MissingShim.dll"),
            launcherDllPath: Path.Combine(_tempRoot, "MissingLauncher.dll"));

        var failingRunner = new OneShotTestRunner(
            _discovery,
            failingCleanLauncher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        OneShotRunResult failResult = await failingRunner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "fail_closed.trx")
        });

        Assert.That(failResult.Success, Is.False);
        Assert.That(failResult.ExitCode, Is.EqualTo(2));
        Assert.That(failResult.ShimEnabled, Is.True);
        Assert.That(failResult.Error, Does.Contain("MissingShim.dll"));
    }

    [Test]
    public async Task RunAsync_BootTimeoutWithLockedDesktop_SetsLockedDesktopTrueAndProbesOnce()
    {
        var probe = new CountingDesktopLockProbe(DesktopLockProbeResult.Locked("RDP session is disconnected."));
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
        });

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable(),
            desktopLockProbe: probe);

        OneShotRunResult result = await runner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "oneshot_locked.trx"),
            BootTimeout = TimeSpan.FromMilliseconds(200),
            ExecutionTimeout = TimeSpan.FromSeconds(1)
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.LockedDesktop, Is.True);
        Assert.That(result.Error, Does.Contain("[LOCKED_DESKTOP]"));
        Assert.That(result.Error, Does.Contain("RDP session is disconnected"));
        Assert.That(probe.CallCount, Is.EqualTo(1));
        Assert.That(launcher.Workers.Single().IsTerminated, Is.True);
    }

    [Test]
    public async Task RunAsync_ExecutionTimeoutAfterBoot_DoesNotProbeDesktopLock()
    {
        var probe = new CountingDesktopLockProbe(DesktopLockProbeResult.Locked("Should not be probed."));
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (_, _, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new TestAssemblyModel();
            };
        });

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable(),
            desktopLockProbe: probe);

        OneShotRunResult result = await runner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "oneshot_exec_timeout.trx"),
            BootTimeout = TimeSpan.FromSeconds(3),
            ExecutionTimeout = TimeSpan.FromMilliseconds(200)
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.LockedDesktop, Is.False);
        Assert.That(probe.CallCount, Is.EqualTo(0));
        Assert.That(result.Error, Does.Contain("hard"));
        Assert.That(result.Error, Does.Contain("<none>"));
    }

    [Test]
    public async Task RunAsync_OneShotInactivityTimeout_ReportsKindLastTestAndSilentDuration()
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

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(timeProvider: clock),
            bundleLeaseFactory: _ => new NoOpDisposable());

        Task<OneShotRunResult> runTask = runner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "oneshot_inactivity_timeout.trx"),
            BootTimeout = TimeSpan.FromSeconds(120),
            InactivityTimeout = TimeSpan.FromSeconds(600),
            ExecutionTimeout = TimeSpan.FromSeconds(3600),
            OneShot = true
        });

        await clock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(600));

        OneShotRunResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.Error, Does.Contain("inactivity"));
        Assert.That(result.Error, Does.Contain("<none>"));
        Assert.That(result.Error, Does.Contain("600.0s"));
    }

    [Test]
    public async Task RunAsync_WithProgressCallback_EmitsPlanShardStartedFailureAndShardCompletedOnTimeout()
    {
        string dllPath = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempRoot, "OneShotProgressTimeout.dll"),
            "OneShotProgressTimeout",
            """
            using NUnit.Framework;

            namespace OneShotProgressSuite
            {
                [TestFixture]
                public class SampleFixture
                {
                    [Test]
                    public void DoneTest() { }

                    [Test]
                    public void HangingTest() { }
                }
            }
            """);

        var clock = new WatchdogManualTimeProvider();
        var clientObservedDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                emitTest(new TestModel
                {
                    Name = "DoneTest",
                    FullName = "OneShotProgressSuite.SampleFixture.DoneTest",
                    Success = true,
                    Time = 12.0
                });
                await System.Threading.Tasks.Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
                return new TestAssemblyModel();
            };
        });

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new ObservingPipeClientFactory(clock, test =>
            {
                if (test.FullName == "OneShotProgressSuite.SampleFixture.DoneTest")
                {
                    clientObservedDone.TrySetResult(true);
                }
            }),
            bundleLeaseFactory: _ => new NoOpDisposable(),
            timeProvider: clock);

        var events = new List<RevitWorkerPool.Ipc.ProgressEvent>();
        Task<OneShotRunResult> runTask = runner.RunAsync(
            new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = dllPath,
                TrxPath = Path.Combine(_tempRoot, "out", "oneshot_progress.trx"),
                BootTimeout = TimeSpan.FromSeconds(5),
                InactivityTimeout = TimeSpan.FromSeconds(600),
                ExecutionTimeout = TimeSpan.FromSeconds(3600),
                OneShot = true,
                StreamProgress = true
            },
            evt => events.Add(evt));

        await clientObservedDone.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await clock.WaitForActiveTimerCountAsync(3, TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(600));

        OneShotRunResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(events.Any(e => e.Kind == RevitWorkerPool.Ipc.ProgressEventKinds.Plan), Is.True);
        Assert.That(events.Any(e => e.Kind == RevitWorkerPool.Ipc.ProgressEventKinds.ShardStarted), Is.True);
        RevitWorkerPool.Ipc.ProgressEvent failure = events.Single(e => e.Kind == RevitWorkerPool.Ipc.ProgressEventKinds.Failure);
        Assert.That(failure.TimeoutKind, Is.EqualTo(PipeExecutionTimeoutException.InactivityKind));
        Assert.That(failure.LastCompletedTest, Is.EqualTo("OneShotProgressSuite.SampleFixture.DoneTest"));
        Assert.That(failure.UnexecutedTests, Does.Contain("OneShotProgressSuite.SampleFixture.HangingTest"));
        Assert.That(failure.UnexecutedTests, Does.Not.Contain("OneShotProgressSuite.SampleFixture.DoneTest"));
        Assert.That(events.Single(e => e.Kind == RevitWorkerPool.Ipc.ProgressEventKinds.ShardCompleted).Status, Is.EqualTo("timeout"));
    }

    [Test]
    public async Task PrepareExecutionFilters_ReturnsDiscoveryResult_AndOneShotReusesItWithoutSecondDiscovery()
    {
        string dllPath = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempRoot, "OneShotReuseSuite.dll"),
            "OneShotReuseSuite",
            """
            using NUnit.Framework;

            namespace OneShotReuseSuite
            {
                [TestFixture]
                [Category("ReuseCat")]
                public class ReuseFixture
                {
                    [Test]
                    public void DoneTest() { }

                    [Test]
                    public void HangingTest() { }
                }

                [TestFixture]
                [Category("OtherCat")]
                public class OtherFixture
                {
                    [Test]
                    public void UnrelatedTest() { }
                }
            }
            """);

        FilterPreparationResult prep = TestExecutionHelper.PrepareExecutionFilters(
            2026,
            dllPath,
            Path.Combine(_tempRoot, "out", "prep.trx"),
            filters: new[] { "ReuseFixture" },
            category: "ReuseCat",
            categories: null,
            shimEnabled: true,
            logger: null);

        Assert.That(prep.ShouldExecute, Is.True);
        Assert.That(prep.DiscoveryResult, Is.Not.Null);
        Assert.That(prep.DiscoveryResult!.TestFullNames, Is.EquivalentTo(new[]
        {
            "OneShotReuseSuite.ReuseFixture.DoneTest",
            "OneShotReuseSuite.ReuseFixture.HangingTest"
        }));

        var clock = new WatchdogManualTimeProvider();
        var clientObservedDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                emitTest(new TestModel
                {
                    Name = "DoneTest",
                    FullName = "OneShotReuseSuite.ReuseFixture.DoneTest",
                    Success = true,
                    Time = 5.0
                });
                await System.Threading.Tasks.Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
                return new TestAssemblyModel();
            };
        });

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new ObservingPipeClientFactory(clock, test =>
            {
                if (test.FullName == "OneShotReuseSuite.ReuseFixture.DoneTest")
                {
                    clientObservedDone.TrySetResult(true);
                }
            }),
            bundleLeaseFactory: _ => new NoOpDisposable(),
            timeProvider: clock);

        var events = new List<RevitWorkerPool.Ipc.ProgressEvent>();
        Task<OneShotRunResult> runTask = runner.RunAsync(
            new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = dllPath,
                TrxPath = Path.Combine(_tempRoot, "out", "oneshot_reuse.trx"),
                Filters = new[] { "ReuseFixture" },
                Category = "ReuseCat",
                BootTimeout = TimeSpan.FromSeconds(5),
                InactivityTimeout = TimeSpan.FromSeconds(600),
                ExecutionTimeout = TimeSpan.FromSeconds(3600),
                OneShot = true,
                StreamProgress = true
            },
            evt => events.Add(evt));

        await clientObservedDone.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await clock.WaitForActiveTimerCountAsync(3, TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(600));

        OneShotRunResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(result.ExitCode, Is.EqualTo(2));
        RevitWorkerPool.Ipc.ProgressEvent failure = events.Single(e => e.Kind == RevitWorkerPool.Ipc.ProgressEventKinds.Failure);
        Assert.That(failure.UnexecutedTests, Is.EquivalentTo(new[] { "OneShotReuseSuite.ReuseFixture.HangingTest" }));
    }

    [Test]
    public async Task RunAsync_WhenProgressCallbackThrowsStreamException_LogsDiagnosticAndContinues()
    {
        var logs = new List<string>();
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = (req, emitTest, _) =>
            {
                var test = new TestModel
                {
                    Name = "SmokeTest",
                    FullName = "SyntheticTests.Platform.Host.BootstrapWorkerIsolationRevitTests.SmokeTest",
                    Success = true,
                    Time = 1.0
                };
                emitTest(test);
                return Task.FromResult(new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = "Synthetic.RevitTests.2026",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "BootstrapWorkerIsolationRevitTests",
                            FullName = "SyntheticTests.Platform.Host.BootstrapWorkerIsolationRevitTests",
                            Success = true,
                            Tests = new List<TestModel> { test }
                        }
                    }
                });
            };
        });

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable(),
            diagnosticLogger: msg => logs.Add(msg));

        OneShotRunResult result = await runner.RunAsync(
            new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = _fakeAssemblyPath,
                TrxPath = Path.Combine(_tempRoot, "out", "progress_err.trx"),
                Filters = new[] { "SmokeTest" },
                BootTimeout = TimeSpan.FromSeconds(5),
                InactivityTimeout = TimeSpan.FromSeconds(30),
                ExecutionTimeout = TimeSpan.FromSeconds(60),
                OneShot = true,
                StreamProgress = true
            },
            _ => throw new IOException("pipe broken"));

        Assert.That(result.Success, Is.True);
        Assert.That(
            logs,
            Has.Some.Contain("[runner] Progress emission failed (plan): IOException: pipe broken"));
    }

    private sealed class ObservingPipeClientFactory : IPipeTestClientFactory
    {
        private readonly RevitPipeTestClientFactory _inner;
        private readonly Action<TestModel> _onTestCompleted;

        public ObservingPipeClientFactory(TimeProvider timeProvider, Action<TestModel> onTestCompleted)
        {
            _inner = new RevitPipeTestClientFactory(timeProvider: timeProvider);
            _onTestCompleted = onTestCompleted;
        }

        public IPipeTestClient CreateClient(LaunchedWorkerProcess worker) =>
            new ObservingPipeClient(_inner.CreateClient(worker), _onTestCompleted);
    }

    private sealed class ObservingPipeClient : IPipeTestClient
    {
        private readonly IPipeTestClient _inner;
        private readonly Action<TestModel> _onTestCompleted;

        public ObservingPipeClient(IPipeTestClient inner, Action<TestModel> onTestCompleted)
        {
            _inner = inner;
            _onTestCompleted = onTestCompleted;
        }

        public bool IsConnected => _inner.IsConnected;

        public event Action? Disconnected
        {
            add => _inner.Disconnected += value;
            remove => _inner.Disconnected -= value;
        }

        public Task ConnectAndWaitForReadyAsync(
            LaunchedWorkerProcess worker,
            TimeSpan bootTimeout,
            System.Threading.CancellationToken cancellationToken = default) =>
            _inner.ConnectAndWaitForReadyAsync(worker, bootTimeout, cancellationToken);

        public Task<PipeTestExecutionResult> ExecuteTestsAsync(
            TestRequest request,
            LaunchedWorkerProcess worker,
            TimeSpan inactivityTimeout,
            TimeSpan hardTimeout,
            Action<TestModel>? onTestCompleted = null,
            System.Threading.CancellationToken cancellationToken = default) =>
            _inner.ExecuteTestsAsync(
                request,
                worker,
                inactivityTimeout,
                hardTimeout,
                test =>
                {
                    onTestCompleted?.Invoke(test);
                    _onTestCompleted(test);
                },
                cancellationToken);

        public void Dispose() => _inner.Dispose();

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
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

    private sealed class NoOpDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
