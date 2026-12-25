using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Launching;
using RevitWorkerPool.Pipe;
using RevitWorkerPool.Startup;
using RevitWorkerPool.Supervisor;
using ricaun.NUnit.Models;

namespace RevitWorkerPool.Tests;

[TestFixture]
public class PrePipeBootRetryTests
{
    private const int StackBufferOverrunExitCode = -1073740791; // 0xC0000409

    private string _tempRoot = null!;
    private string _fakeAssemblyPath = null!;
    private RevitInstallationDiscovery _discovery = null!;

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"Synthetic_PrePipeRetry_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        string autodeskRoot = Path.Combine(_tempRoot, "Autodesk");
        string revit2027Dir = Path.Combine(autodeskRoot, "Revit 2027");
        Directory.CreateDirectory(revit2027Dir);
        File.WriteAllBytes(Path.Combine(revit2027Dir, "Revit.exe"), Array.Empty<byte>());

        _fakeAssemblyPath = Path.Combine(_tempRoot, "Sample.RevitTests.2027.dll");
        byte[] dllBytes = TestAssemblyCompiler.CompileToBytes(
            "Sample.RevitTests.2027",
            """
            namespace NUnit.Framework {
                public class TestFixtureAttribute : System.Attribute {}
                public class TestAttribute : System.Attribute {}
            }
            namespace Sample {
                [NUnit.Framework.TestFixture]
                public class SmokeTests {
                    [NUnit.Framework.Test]
                    public void Passes() {}
                }
            }
            """);
        File.WriteAllBytes(_fakeAssemblyPath, dllBytes);

        _discovery = new RevitInstallationDiscovery(
            () => new[] { autodeskRoot },
            Array.Empty<UninstallRegistryEntry>);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Test]
    public async Task Supervisor_ShimmedBoot_PrePipeExit_RecoversOnAttempt3_RotatesIds_CleansUpBefore2sBackoff_AndLogsAbortedIds()
    {
        var clock = new BackoffTrackingTimeProvider(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        var diagnostics = new ConcurrentQueue<string>();
        var clientDisposals = new ConcurrentQueue<string>();
        var backoffSnapshots = new List<(TimeSpan DueTime, bool WorkerTerminated, bool WorkerDisposed, bool PipeDisposed)>();
        var attemptsSeen = 0;

        using var launcher = new StubWorkerProcessLauncher(
            configureServer: (server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = CreatePassingHandler();
            },
            usesCleanShim: true,
            prePipeExitCodeProvider: _ =>
            {
                int attempt = Interlocked.Increment(ref attemptsSeen);
                return attempt <= 2 ? StackBufferOverrunExitCode : null;
            });

        clock.OnTimerCreated = dueTime =>
        {
            if (dueTime == TimeSpan.FromSeconds(2))
            {
                StubWorkerProcessLauncher.StubWorkerRecord latest = launcher.Workers
                    .OrderBy(w => w.ProcessId)
                    .Last();
                bool pipeDisposed = clientDisposals.Contains(latest.WorkerId);
                lock (backoffSnapshots)
                {
                    backoffSnapshots.Add((dueTime, latest.IsTerminated, latest.IsDisposed, pipeDisposed));
                }

                _ = Task.Run(() => clock.Advance(dueTime));
            }
        };

        var trackingFactory = new TrackingPipeClientFactory(
            new RevitPipeTestClientFactory(),
            workerId => clientDisposals.Enqueue(workerId));

        await using var supervisor = CreateSupervisor(
            launcher,
            trackingFactory,
            timeProvider: clock,
            diagnosticLogger: diagnostics.Enqueue,
            shimEnabled: true);

        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "shimmed_recovered.trx"),
            WorkerId = "w_base",
            BootTimeout = TimeSpan.FromSeconds(120),
            ExecutionTimeout = TimeSpan.FromSeconds(10)
        });

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.PassedTests, Is.EqualTo(1));
        Assert.That(result.WorkerIds, Is.EqualTo(new[] { "w_base_retry2" }));

        string[] launchedIds = launcher.LaunchedRequests.Select(r => r.WorkerId).ToArray();
        Assert.That(launchedIds, Is.EqualTo(new[] { "w_base", "w_base_retry1", "w_base_retry2" }));

        Assert.That(backoffSnapshots.Count, Is.EqualTo(2));
        foreach ((TimeSpan dueTime, bool terminated, bool disposed, bool pipeDisposed) in backoffSnapshots)
        {
            Assert.That(dueTime, Is.EqualTo(TimeSpan.FromSeconds(2)));
            Assert.That(terminated, Is.True, "Failed worker must be terminated before the 2s backoff starts.");
            Assert.That(disposed, Is.True, "Failed worker must be disposed before the 2s backoff starts.");
            Assert.That(pipeDisposed, Is.True, "Failed pipe client must be disposed before the 2s backoff starts.");
        }

        string allLogs = string.Join("\n", diagnostics);
        Assert.That(allLogs, Does.Contain("w_base"));
        Assert.That(allLogs, Does.Contain("w_base_retry1"));
        Assert.That(allLogs, Does.Contain("-1073740791"));
    }

    [Test]
    public async Task Supervisor_ProtectedBoot_PrePipeExit_ReleasesStartupGateBeforeBackoff_AndRecovers()
    {
        var clock = new BackoffTrackingTimeProvider(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        string mutexPrefix = $@"Local\Synthetic_PrePipeGate_{Guid.NewGuid():N}_";
        string journalsDir = Path.Combine(_tempRoot, "JournalsProtected");
        Directory.CreateDirectory(journalsDir);

        var diagnostics = new ConcurrentQueue<string>();
        var clientDisposals = new ConcurrentQueue<string>();
        bool gateFreeBeforeBackoff = false;
        bool workerTerminatedBeforeBackoff = false;
        bool workerDisposedBeforeBackoff = false;
        bool pipeDisposedBeforeBackoff = false;
        TimeSpan? observedBackoff = null;
        int attemptsSeen = 0;

        using var launcher = new StubWorkerProcessLauncher(
            configureServer: (server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = CreatePassingHandler();
            },
            usesCleanShim: false,
            prePipeExitCodeProvider: _ =>
            {
                int attempt = Interlocked.Increment(ref attemptsSeen);
                return attempt == 1 ? StackBufferOverrunExitCode : null;
            });

        clock.OnTimerCreated = dueTime =>
        {
            if (dueTime == TimeSpan.FromSeconds(2))
            {
                observedBackoff = dueTime;
                StubWorkerProcessLauncher.StubWorkerRecord first = launcher.Workers.Single();
                workerTerminatedBeforeBackoff = first.IsTerminated;
                workerDisposedBeforeBackoff = first.IsDisposed;
                pipeDisposedBeforeBackoff = clientDisposals.Contains(first.WorkerId);

                // Verify the StartupGateMutex can be immediately acquired on another thread.
                gateFreeBeforeBackoff = TryAcquireAndReleaseMutex($"{mutexPrefix}2027");
                _ = Task.Run(() => clock.Advance(dueTime));
            }
        };

        var protector = new StartupBootProtector(
            new StartupModalWatchdog(
                processSnapshotProvider: Array.Empty<ProcessSnapshotEntry>,
                windowEnumerator: _ => Array.Empty<TopLevelDialogWindow>()),
            new ProtectedWorkerBootOptions
            {
                MutexPrefix = mutexPrefix,
                JournalsDirectory = journalsDir,
                GateAcquireTimeout = TimeSpan.FromSeconds(5),
                GateHoldCap = TimeSpan.FromSeconds(10),
                PollInterval = TimeSpan.FromMilliseconds(15),
                MaxRetries = 1,
                UseStartupGate = true
            },
            diagnostics.Enqueue);

        var trackingFactory = new TrackingPipeClientFactory(
            new RevitPipeTestClientFactory(),
            workerId => clientDisposals.Enqueue(workerId));

        await using var supervisor = CreateSupervisor(
            launcher,
            trackingFactory,
            timeProvider: clock,
            diagnosticLogger: diagnostics.Enqueue,
            startupProtector: protector,
            shimEnabled: false);

        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "protected_recovered.trx"),
            WorkerId = "w_prot",
            BootTimeout = TimeSpan.FromSeconds(120),
            ExecutionTimeout = TimeSpan.FromSeconds(10)
        });

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.PassedTests, Is.EqualTo(1));
        Assert.That(result.WorkerIds, Is.EqualTo(new[] { "w_prot_retry1" }));
        Assert.That(launcher.LaunchedRequests.Select(r => r.WorkerId).ToArray(),
            Is.EqualTo(new[] { "w_prot", "w_prot_retry1" }));

        Assert.That(observedBackoff, Is.EqualTo(TimeSpan.FromSeconds(2)));
        Assert.That(gateFreeBeforeBackoff, Is.True, "StartupGateMutex must be released before waiting during backoff.");
        Assert.That(workerTerminatedBeforeBackoff, Is.True, "Failed worker must be terminated before waiting during backoff.");
        Assert.That(workerDisposedBeforeBackoff, Is.True, "Failed worker must be disposed before waiting during backoff.");
        Assert.That(pipeDisposedBeforeBackoff, Is.True, "Failed pipe client must be disposed before waiting during backoff.");
        Assert.That(string.Join("\n", diagnostics), Does.Contain("w_prot"));
    }

    [Test]
    public async Task Supervisor_PrePipeExit_ExhaustsThreeAttempts_FailsWithPrePipeWorkerExitExceptionAndAbortedIds()
    {
        var clock = new BackoffTrackingTimeProvider(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        var diagnostics = new ConcurrentQueue<string>();

        using var launcher = new StubWorkerProcessLauncher(
            usesCleanShim: true,
            prePipeExitCodeProvider: _ => StackBufferOverrunExitCode);

        clock.OnTimerCreated = dueTime =>
        {
            if (dueTime == TimeSpan.FromSeconds(2))
            {
                _ = Task.Run(() => clock.Advance(dueTime));
            }
        };

        await using var supervisor = CreateSupervisor(
            launcher,
            new RevitPipeTestClientFactory(),
            timeProvider: clock,
            diagnosticLogger: diagnostics.Enqueue,
            shimEnabled: true);

        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "exhausted.trx"),
            WorkerId = "w_exh",
            BootTimeout = TimeSpan.FromSeconds(120),
            ExecutionTimeout = TimeSpan.FromSeconds(10)
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(launcher.LaunchedRequests.Select(r => r.WorkerId).ToArray(),
            Is.EqualTo(new[] { "w_exh", "w_exh_retry1", "w_exh_retry2" }));
        Assert.That(launcher.Workers.All(w => w.IsTerminated && w.IsDisposed), Is.True);

        Assert.That(result.Error, Does.Contain("-1073740791"));
        Assert.That(result.Error, Does.Contain("w_exh"));
        Assert.That(result.Error, Does.Contain("w_exh_retry1"));
        Assert.That(result.Error, Does.Contain("w_exh_retry2"));
    }

    [Test]
    public async Task Supervisor_PrePipeExit_DrainDuringBackoff_CancelsPromptlyWithoutNextAttempt()
    {
        var clock = new BackoffTrackingTimeProvider(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        var backoffStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher(
            usesCleanShim: true,
            prePipeExitCodeProvider: _ => StackBufferOverrunExitCode);

        clock.OnTimerCreated = dueTime =>
        {
            if (dueTime == TimeSpan.FromSeconds(2))
            {
                backoffStarted.TrySetResult(true);
                // Do NOT advance clock: drain must cancel via BootCts immediately.
            }
        };

        await using var supervisor = CreateSupervisor(
            launcher,
            new RevitPipeTestClientFactory(),
            timeProvider: clock,
            shimEnabled: true);

        Task<WarmResult> warmTask = supervisor.WarmAsync(2027, count: 1);

        await backoffStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        DrainResult drain = await supervisor.DrainAsync(DrainMode.Force).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(drain.Success, Is.True);

        // Warm task must complete promptly (cancelled or unsuccessful) without launching attempt 2.
        WarmResult warmResult = await warmTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(warmResult.Success, Is.False);

        Assert.That(launcher.LaunchedRequests.Count, Is.EqualTo(1));
        Assert.That(launcher.Workers.Single().IsTerminated, Is.True);
        Assert.That(launcher.Workers.Single().IsDisposed, Is.True);
    }

    [Test]
    public async Task Supervisor_LaunchAsyncException_IsNeverRetried()
    {
        var throwingLauncher = new ThrowingWorkerProcessLauncher(
            usesCleanShim: true,
            exceptionFactory: () => new CleanShimLaunchException("Injected Detours spawn failure"));

        await using var supervisor = CreateSupervisor(
            throwingLauncher,
            new RevitPipeTestClientFactory(),
            shimEnabled: true);

        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "launch_fail.trx"),
            WorkerId = "w_launch_fail",
            BootTimeout = TimeSpan.FromSeconds(120),
            ExecutionTimeout = TimeSpan.FromSeconds(10)
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.Error, Does.Contain("Injected Detours spawn failure"));
        Assert.That(throwingLauncher.LaunchAttempts, Is.EqualTo(1));
    }

    [Test]
    public async Task Supervisor_ProtectedBoot_ModalRetryThenPrePipeExit_RotatesWorkerIdWithoutCollision()
    {
        var clock = new BackoffTrackingTimeProvider(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        string mutexPrefix = $@"Local\Synthetic_ModalThenPrePipe_{Guid.NewGuid():N}_";
        string journalsDir = Path.Combine(_tempRoot, "JournalsModalPrePipe");
        Directory.CreateDirectory(journalsDir);

        int attemptsSeen = 0;
        using var launcher = new StubWorkerProcessLauncher(
            configureServer: (server, req) =>
            {
                if (req.WorkerId == "w_mix")
                {
                    server.InitialIsBusy = true;
                    string jPath = Path.Combine(journalsDir, "journal.0001.txt");
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(30);
                        File.WriteAllText(
                            jPath,
                            $"' 0:< SYNTHETIC_WORKER_ID:{req.WorkerId}\n'Id : TaskDialog_External_Tools_External_Tool_Failure\n");
                    });
                }
                else
                {
                    server.InitialIsBusy = false;
                    server.ExecutionHandler = CreatePassingHandler();
                }
            },
            usesCleanShim: false,
            prePipeExitCodeProvider: req =>
            {
                Interlocked.Increment(ref attemptsSeen);
                // Second launch (modal retry) crashes before pipe opens!
                return req.WorkerId == "w_mix_retry1" ? StackBufferOverrunExitCode : null;
            });

        clock.OnTimerCreated = dueTime =>
        {
            if (dueTime == TimeSpan.FromSeconds(2))
            {
                _ = Task.Run(() => clock.Advance(dueTime));
            }
        };

        var protector = new StartupBootProtector(
            new StartupModalWatchdog(
                processSnapshotProvider: Array.Empty<ProcessSnapshotEntry>,
                windowEnumerator: _ => Array.Empty<TopLevelDialogWindow>()),
            new ProtectedWorkerBootOptions
            {
                MutexPrefix = mutexPrefix,
                JournalsDirectory = journalsDir,
                GateAcquireTimeout = TimeSpan.FromSeconds(5),
                GateHoldCap = TimeSpan.FromSeconds(10),
                PollInterval = TimeSpan.FromMilliseconds(15),
                MaxRetries = 1,
                UseStartupGate = true
            });

        await using var supervisor = CreateSupervisor(
            launcher,
            new RevitPipeTestClientFactory(),
            timeProvider: clock,
            startupProtector: protector,
            shimEnabled: false);

        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "modal_then_prepipe.trx"),
            WorkerId = "w_mix",
            BootTimeout = TimeSpan.FromSeconds(120),
            ExecutionTimeout = TimeSpan.FromSeconds(10)
        });

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.WorkerIds, Is.EqualTo(new[] { "w_mix_retry2" }));
        Assert.That(launcher.LaunchedRequests.Select(r => r.WorkerId).ToArray(),
            Is.EqualTo(new[] { "w_mix", "w_mix_retry1", "w_mix_retry2" }));
    }

    [Test]
    public async Task OneShotTestRunner_PrePipeExit_RemainsSingleAttempt()
    {
        using var launcher = new StubWorkerProcessLauncher(
            usesCleanShim: true,
            prePipeExitCodeProvider: _ => StackBufferOverrunExitCode);

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        OneShotRunResult result = await runner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "oneshot_prepipe.trx"),
            WorkerId = "w_oneshot",
            BootTimeout = TimeSpan.FromSeconds(5),
            ExecutionTimeout = TimeSpan.FromSeconds(5)
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.Error, Does.Contain("-1073740791"));
        Assert.That(launcher.LaunchedRequests.Count, Is.EqualTo(1));
        Assert.That(launcher.Workers.Single().IsTerminated, Is.True);
        Assert.That(launcher.Workers.Single().IsDisposed, Is.True);
    }

    [Test]
    public async Task OneShotTestRunner_ProtectedBoot_PrePipeExit_RemainsSingleAttemptAndReleasesGate()
    {
        string mutexPrefix = $@"Local\Synthetic_OneShotGate_{Guid.NewGuid():N}_";
        string journalsDir = Path.Combine(_tempRoot, "JournalsOneShot");
        Directory.CreateDirectory(journalsDir);

        using var launcher = new StubWorkerProcessLauncher(
            usesCleanShim: false,
            prePipeExitCodeProvider: _ => StackBufferOverrunExitCode);

        var protector = new StartupBootProtector(
            new StartupModalWatchdog(
                processSnapshotProvider: Array.Empty<ProcessSnapshotEntry>,
                windowEnumerator: _ => Array.Empty<TopLevelDialogWindow>()),
            new ProtectedWorkerBootOptions
            {
                MutexPrefix = mutexPrefix,
                JournalsDirectory = journalsDir,
                GateAcquireTimeout = TimeSpan.FromSeconds(5),
                GateHoldCap = TimeSpan.FromSeconds(10),
                PollInterval = TimeSpan.FromMilliseconds(15),
                MaxRetries = 1,
                UseStartupGate = true
            });

        var runner = new OneShotTestRunner(
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable(),
            startupProtector: protector);

        OneShotRunResult result = await runner.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "oneshot_protected_prepipe.trx"),
            WorkerId = "w_oneshot_prot",
            BootTimeout = TimeSpan.FromSeconds(5),
            ExecutionTimeout = TimeSpan.FromSeconds(5)
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.Error, Does.Contain("-1073740791"));
        Assert.That(launcher.LaunchedRequests.Count, Is.EqualTo(1));
        Assert.That(TryAcquireAndReleaseMutex($"{mutexPrefix}2027"), Is.True);
        Assert.That(launcher.Workers.Single().IsTerminated, Is.True);
        Assert.That(launcher.Workers.Single().IsDisposed, Is.True);
    }

    private WorkerPoolSupervisor CreateSupervisor(
        IWorkerProcessLauncher launcher,
        IPipeTestClientFactory pipeClientFactory,
        TimeProvider? timeProvider = null,
        Action<string>? diagnosticLogger = null,
        StartupBootProtector? startupProtector = null,
        bool shimEnabled = false)
    {
        return new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = $"Synthetic_PrePipeTest_{Guid.NewGuid():N}",
                CurrentLatestVersion = 2026,
                ShimEnabled = shimEnabled,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            pipeClientFactory,
            bundleLeaseFactory: _ => new NoOpDisposable(),
            timeProvider: timeProvider,
            diagnosticLogger: diagnosticLogger,
            startupProtector: startupProtector);
    }

    private static Func<TestRequest, Action<TestModel>, CancellationToken, Task<TestAssemblyModel>> CreatePassingHandler()
    {
        return (req, emit, _) =>
        {
            var test = new TestModel
            {
                Name = "Passes",
                FullName = "Sample.SmokeTests.Passes",
                Success = true,
                Time = 15.0
            };
            emit(test);
            return Task.FromResult(new TestAssemblyModel
            {
                FileName = req.TestPathFile ?? string.Empty,
                Name = "Sample.RevitTests.2027",
                Success = true,
                Tests = new List<TestTypeModel>
                {
                    new()
                    {
                        Name = "SmokeTests",
                        FullName = "Sample.SmokeTests",
                        Success = true,
                        Tests = new List<TestModel> { test }
                    }
                }
            });
        };
    }

    private static bool TryAcquireAndReleaseMutex(string mutexName)
    {
        bool acquired = false;
        Task.Run(() =>
        {
            using var mutex = new Mutex(initiallyOwned: false, mutexName);
            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            finally
            {
                if (acquired)
                {
                    mutex.ReleaseMutex();
                }
            }
        }).GetAwaiter().GetResult();

        return acquired;
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class ThrowingWorkerProcessLauncher : IWorkerProcessLauncher
    {
        private readonly Func<Exception> _exceptionFactory;
        private int _launchAttempts;

        public ThrowingWorkerProcessLauncher(bool usesCleanShim, Func<Exception> exceptionFactory)
        {
            UsesCleanShim = usesCleanShim;
            _exceptionFactory = exceptionFactory;
        }

        public bool UsesCleanShim { get; }

        public int LaunchAttempts => Volatile.Read(ref _launchAttempts);

        public Task<LaunchedWorkerProcess> LaunchAsync(
            WorkerLaunchRequest request,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _launchAttempts);
            return Task.FromException<LaunchedWorkerProcess>(_exceptionFactory());
        }
    }

    private sealed class TrackingPipeClientFactory : IPipeTestClientFactory
    {
        private readonly IPipeTestClientFactory _inner;
        private readonly Action<string> _onDisposed;

        public TrackingPipeClientFactory(IPipeTestClientFactory inner, Action<string> onDisposed)
        {
            _inner = inner;
            _onDisposed = onDisposed;
        }

        public IPipeTestClient CreateClient(LaunchedWorkerProcess worker)
        {
            return new TrackingPipeClient(_inner.CreateClient(worker), worker.WorkerId, _onDisposed);
        }
    }

    private sealed class TrackingPipeClient : IPipeTestClient
    {
        private readonly IPipeTestClient _inner;
        private readonly string _workerId;
        private readonly Action<string> _onDisposed;
        private int _disposed;

        public TrackingPipeClient(IPipeTestClient inner, string workerId, Action<string> onDisposed)
        {
            _inner = inner;
            _workerId = workerId;
            _onDisposed = onDisposed;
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
            CancellationToken cancellationToken = default)
        {
            return _inner.ConnectAndWaitForReadyAsync(worker, bootTimeout, cancellationToken);
        }

        public Task<PipeTestExecutionResult> ExecuteTestsAsync(
            TestRequest request,
            LaunchedWorkerProcess worker,
            TimeSpan inactivityTimeout,
            TimeSpan hardTimeout,
            Action<TestModel>? onTestCompleted = null,
            CancellationToken cancellationToken = default)
        {
            return _inner.ExecuteTestsAsync(request, worker, inactivityTimeout, hardTimeout, onTestCompleted, cancellationToken);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _inner.Dispose();
                _onDisposed(_workerId);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                await _inner.DisposeAsync().ConfigureAwait(false);
                _onDisposed(_workerId);
            }
        }
    }

    private sealed class BackoffTrackingTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<ManualTimer> _timers = new();
        private DateTimeOffset _utcNow;

        public BackoffTrackingTimeProvider(DateTimeOffset initialUtc)
        {
            _utcNow = initialUtc;
        }

        public Action<TimeSpan>? OnTimerCreated { get; set; }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync)
            {
                return _utcNow;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            lock (_sync)
            {
                _timers.Add(timer);
                timer.SetDueLocked(_utcNow, dueTime);
            }

            OnTimerCreated?.Invoke(dueTime);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<(TimerCallback Callback, object? State)> due = new();
            lock (_sync)
            {
                _utcNow += delta;
                foreach (ManualTimer timer in _timers.ToArray())
                {
                    if (!timer.Disposed && timer.DueUtc is DateTimeOffset dueAt && dueAt <= _utcNow)
                    {
                        timer.DueUtc = null;
                        due.Add((timer.Callback, timer.State));
                    }
                }
            }

            foreach ((TimerCallback callback, object? state) in due)
            {
                callback(state);
            }
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly BackoffTrackingTimeProvider _provider;

            public ManualTimer(BackoffTrackingTimeProvider provider, TimerCallback callback, object? state)
            {
                _provider = provider;
                Callback = callback;
                State = state;
            }

            public TimerCallback Callback { get; }

            public object? State { get; }

            public DateTimeOffset? DueUtc { get; set; }

            public bool Disposed { get; private set; }

            public void SetDueLocked(DateTimeOffset now, TimeSpan dueTime)
            {
                DueUtc = dueTime == Timeout.InfiniteTimeSpan
                    ? null
                    : (dueTime <= TimeSpan.Zero ? now : now + dueTime);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (_provider._sync)
                {
                    if (Disposed)
                    {
                        return false;
                    }

                    SetDueLocked(_provider._utcNow, dueTime);
                    return true;
                }
            }

            public void Dispose()
            {
                lock (_provider._sync)
                {
                    Disposed = true;
                    DueUtc = null;
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
