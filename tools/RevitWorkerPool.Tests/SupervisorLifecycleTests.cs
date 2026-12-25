using System;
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
public class SupervisorLifecycleTests
{
    private string _tempRoot = string.Empty;
    private string _fakeAssemblyPath = string.Empty;
    private RevitInstallationDiscovery _discovery = null!;
    private static readonly byte[] CompiledSupervisorTestDllBytes = TestAssemblyCompiler.CompileToBytes(
        "Synthetic.RevitTests",
        """
        using NUnit.Framework;

        namespace Ns
        {
            [TestFixture]
            [Category("RevitSmoke")]
            public class Fixture
            {
                [Test]
                public void SmokeTest() { }
            }

            [TestFixture]
            [Category("RevitAdapter")]
            public class Failing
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
            "RevitWorkerPool_SupervisorTests",
            Guid.NewGuid().ToString("N"));

        foreach (int year in new[] { 2024, 2026 })
        {
            string revitDir = Path.Combine(_tempRoot, "Autodesk", $"Revit {year}");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);
        }

        _fakeAssemblyPath = Path.Combine(_tempRoot, "Synthetic.RevitTests.dll");
        File.WriteAllBytes(_fakeAssemblyPath, CompiledSupervisorTestDllBytes);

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
    public async Task Warm_Status_And_Drain_OverIpc_DefaultsLatestAndCount2_AndReleasesBundleLease()
    {
        int leaseAcquired = 0;
        int leaseDisposed = 0;
        string pipeName = CreateUniquePipeName();

        using var launcher = CreatePassingLauncher();
        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ =>
            {
                Interlocked.Increment(ref leaseAcquired);
                return new CountingDisposable(() => Interlocked.Increment(ref leaseDisposed));
            });

        await using var ipcServer = new SupervisorIpcServer(
            pipeName,
            (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
        supervisor.AttachIpcServer(ipcServer);
        supervisor.Start();
        ipcServer.Start();

        SupervisorIpcResponse warmResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm },
            TimeSpan.FromSeconds(5));

        Assert.That(warmResp.Success, Is.True, warmResp.Error);
        Assert.That(warmResp.ExitCode, Is.EqualTo(0));
        Assert.That(warmResp.WarmResult, Is.Not.Null);
        Assert.That(warmResp.WarmResult!.Version, Is.EqualTo(2026));
        Assert.That(warmResp.WarmResult.TargetCount, Is.EqualTo(2));
        Assert.That(warmResp.WarmResult.ReadyCount, Is.EqualTo(2));

        SupervisorIpcResponse statusResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Status },
            TimeSpan.FromSeconds(5));

        Assert.That(statusResp.Success, Is.True);
        PoolStatusSnapshot status = statusResp.Status!;
        Assert.That(status.Running, Is.True);
        Assert.That(status.Booting, Is.EqualTo(0));
        Assert.That(status.ReadyStandby, Is.EqualTo(2));
        Assert.That(status.Active, Is.EqualTo(0));
        Assert.That(status.TotalResident, Is.EqualTo(2));
        Assert.That(status.ActiveCap, Is.EqualTo(SupervisorOptions.DefaultMaxActiveWorkers));
        Assert.That(status.LastActivityUtc, Is.GreaterThan(DateTimeOffset.MinValue));
        Assert.That(status.Versions[2026].ReadyStandby, Is.EqualTo(2));
        Assert.That(status.Versions[2026].StandbyTarget, Is.EqualTo(2));

        Assert.That(Volatile.Read(ref leaseAcquired), Is.EqualTo(1));
        Assert.That(Volatile.Read(ref leaseDisposed), Is.EqualTo(0));

        SupervisorIpcResponse drainResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain },
            TimeSpan.FromSeconds(5));

        Assert.That(drainResp.Success, Is.True, drainResp.Error);
        Assert.That(drainResp.ExitCode, Is.EqualTo(0));
        Assert.That(drainResp.Status!.TotalResident, Is.EqualTo(0));
        Assert.That(drainResp.Status.Booting, Is.EqualTo(0));
        Assert.That(drainResp.Status.ReadyStandby, Is.EqualTo(0));
        Assert.That(drainResp.Status.Active, Is.EqualTo(0));
        Assert.That(launcher.Workers.All(w => w.IsTerminated), Is.True);
        Assert.That(Volatile.Read(ref leaseDisposed), Is.EqualTo(1));
        Assert.That(supervisor.HasShutdownCompleted, Is.True);
    }

    [Test]
    public async Task Warm_SupportsExplicitVersionAndCount_RespectsCap_AndRejectsMissingRevit()
    {
        string pipeName = CreateUniquePipeName();
        using var launcher = CreatePassingLauncher();
        await using var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        SupervisorIpcResponse missingResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm, Version = 2099, Count = 1 },
            TimeSpan.FromSeconds(5));

        Assert.That(missingResp.Success, Is.False);
        Assert.That(missingResp.ExitCode, Is.EqualTo(2));
        Assert.That(missingResp.Error, Does.Contain("2099"));

        SupervisorIpcResponse explicit2024 = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm, Version = 2024, Count = 1 },
            TimeSpan.FromSeconds(5));

        Assert.That(explicit2024.Success, Is.True, explicit2024.Error);
        Assert.That(explicit2024.WarmResult!.Version, Is.EqualTo(2024));
        Assert.That(explicit2024.WarmResult.ReadyCount, Is.EqualTo(1));

        SupervisorIpcResponse overCap = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm, Version = 2026, Count = 12 },
            TimeSpan.FromSeconds(5));

        Assert.That(overCap.Success, Is.True, overCap.Error);
        Assert.That(overCap.WarmResult!.TargetCount, Is.EqualTo(SupervisorOptions.DefaultMaxActiveWorkers));
        Assert.That(overCap.Status!.TotalResident, Is.LessThanOrEqualTo(SupervisorOptions.DefaultMaxActiveWorkers));
    }

    [Test]
    public async Task Run_OverIpc_LazyAutoStartMaintainsLatestStandby_TerminatesConsumed_AndLeavesZeroForOlderVersion()
    {
        string pipeName = CreateUniquePipeName();
        using var launcher = CreatePassingLauncher();
        await using var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        // 1. First run for CURRENT_LATEST_VERSION (2026) sets lazy target=1 and replenishes asynchronously.
        string trx1 = Path.Combine(_tempRoot, "out", "run1.trx");
        SupervisorIpcResponse run1 = await SendRunAsync(pipeName, 2026, trx1, shards: 1);

        Assert.That(run1.Success, Is.True, run1.Error);
        Assert.That(run1.ExitCode, Is.EqualTo(0));
        Assert.That(run1.RunResult!.TotalTests, Is.EqualTo(1));
        Assert.That(File.Exists(trx1), Is.True);

        string consumedId1 = run1.RunResult.WorkerIds.Single();
        StubWorkerProcessLauncher.StubWorkerRecord consumedRecord1 =
            launcher.Workers.Single(w => w.WorkerId == consumedId1);
        Assert.That(consumedRecord1.IsTerminated, Is.True, "Consumed worker must be terminated immediately.");

        PoolStatusSnapshot statusAfter1 = await WaitForStatusAsync(
            pipeName,
            s => s.ReadyStandby == 1 && s.Booting == 0 && s.Active == 0);
        Assert.That(statusAfter1.Versions[2026].StandbyTarget, Is.EqualTo(1));
        Assert.That(statusAfter1.Versions[2026].ReadyStandby, Is.EqualTo(1));

        string prewarmedStandbyId = launcher.Workers.Single(w => !w.IsTerminated).WorkerId;
        Assert.That(prewarmedStandbyId, Is.Not.EqualTo(consumedId1));

        // 2. Second run for 2026 dispatches immediately to the waiting standby worker, terminates it, and replenishes.
        string trx2 = Path.Combine(_tempRoot, "out", "run2.trx");
        SupervisorIpcResponse run2 = await SendRunAsync(pipeName, 2026, trx2, shards: 1);

        Assert.That(run2.Success, Is.True, run2.Error);
        Assert.That(run2.RunResult!.WorkerIds.Single(), Is.EqualTo(prewarmedStandbyId));
        Assert.That(
            launcher.Workers.Single(w => w.WorkerId == prewarmedStandbyId).IsTerminated,
            Is.True,
            "Consumed standby worker must never be reused.");

        await WaitForStatusAsync(pipeName, s => s.ReadyStandby == 1 && s.Booting == 0 && s.Active == 0);

        // 3. Older version (2024) runs on demand, terminates immediately, and leaves 0 persistent standbys.
        string trx2024 = Path.Combine(_tempRoot, "out", "run2024.trx");
        SupervisorIpcResponse run2024 = await SendRunAsync(pipeName, 2024, trx2024, shards: 1);

        Assert.That(run2024.Success, Is.True, run2024.Error);
        Assert.That(run2024.RunResult!.Version, Is.EqualTo(2024));
        string consumed2024 = run2024.RunResult.WorkerIds.Single();
        Assert.That(launcher.Workers.Single(w => w.WorkerId == consumed2024).IsTerminated, Is.True);

        PoolStatusSnapshot statusAfter2024 = await WaitForStatusAsync(
            pipeName,
            s => s.Active == 0 && s.Booting == 0 && s.ReadyStandby == 1);
        Assert.That(statusAfter2024.Versions.ContainsKey(2024), Is.False, "Older versions must not retain persistent standby workers.");
    }

    [Test]
    public async Task Warm_HigherTargetThanLazyOne_PreservesTargetTwoAfterRun()
    {
        string pipeName = CreateUniquePipeName();
        using var launcher = CreatePassingLauncher();
        await using var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        SupervisorIpcResponse warm = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm, Version = 2026, Count = 2 },
            TimeSpan.FromSeconds(5));
        Assert.That(warm.Success, Is.True);

        SupervisorIpcResponse run = await SendRunAsync(pipeName, 2026, Path.Combine(_tempRoot, "out", "warm2.trx"));
        Assert.That(run.Success, Is.True);

        PoolStatusSnapshot status = await WaitForStatusAsync(
            pipeName,
            s => s.ReadyStandby == 2 && s.Booting == 0 && s.Active == 0);
        Assert.That(status.Versions[2026].StandbyTarget, Is.EqualTo(2));
        Assert.That(status.Versions[2026].ReadyStandby, Is.EqualTo(2));
    }

    [Test]
    public async Task Run_WaitsForAlreadyBootingStandbyWorker_WithoutSpawningDuplicate()
    {
        string pipeName = CreateUniquePipeName();
        var workerBooting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
            server.AutoReadyDelay = TimeSpan.FromMilliseconds(60);
            server.ExecutionHandler = CreateDefaultPassingHandler();
            workerBooting.TrySetResult(true);
        });

        await using var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        Task<WarmResult> warmTask = supervisor.WarmAsync(version: 2026, count: 1);
        await workerBooting.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.That(launcher.Workers.Count, Is.EqualTo(1));
        string bootingWorkerId = launcher.Workers.Single().WorkerId;

        SupervisorIpcResponse runResp = await SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "booting.trx"),
            shards: 1);
        await warmTask;

        Assert.That(runResp.Success, Is.True, runResp.Error);
        Assert.That(runResp.RunResult!.WorkerIds.Single(), Is.EqualTo(bootingWorkerId));
        Assert.That(launcher.Workers.Single(w => w.WorkerId == bootingWorkerId).IsTerminated, Is.True);
    }

    [Test]
    public async Task WarmAsync_BootFailure_ClearsStandbyTargetAndDoesNotSpinInfiniteLaunches()
    {
        string pipeName = CreateUniquePipeName();
        var countingLauncher = new CountingThrowingWorkerProcessLauncher();
        await using var supervisor = CreateSupervisor(pipeName, countingLauncher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        WarmResult warm = await supervisor.WarmAsync(version: 2026, count: 1);

        Assert.That(warm.Success, Is.False);
        Assert.That(warm.ExitCode, Is.EqualTo(2));
        Assert.That(warm.Error, Does.Contain("Simulated launch failure."));

        await Task.Delay(75);

        PoolStatusSnapshot status = supervisor.GetStatus();
        Assert.That(countingLauncher.LaunchAttempts, Is.EqualTo(1));
        Assert.That(status.Booting, Is.EqualTo(0));
        Assert.That(status.ReadyStandby, Is.EqualTo(0));
        Assert.That(status.Versions.ContainsKey(2026), Is.False);
    }

    [Test]
    public async Task StandbyReplenishment_BootFailure_ClearsStandbyTargetAndStopsRetrying()
    {
        string pipeName = CreateUniquePipeName();
        int launchAttempts = 0;
        using var innerLauncher = CreatePassingLauncher();
        var conditionalLauncher = new DelegatingWorkerProcessLauncher(
            usesCleanShim: false,
            launchAsync: (req, ct) =>
            {
                int attempt = Interlocked.Increment(ref launchAttempts);
                if (attempt == 1)
                {
                    return innerLauncher.LaunchAsync(req, ct);
                }

                return Task.FromException<LaunchedWorkerProcess>(
                    new InvalidOperationException($"Simulated replenishment failure #{attempt}."));
            });

        await using var supervisor = CreateSupervisor(pipeName, conditionalLauncher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        WarmResult warm = await supervisor.WarmAsync(version: 2026, count: 1);
        Assert.That(warm.Success, Is.True, warm.Error);
        Assert.That(Volatile.Read(ref launchAttempts), Is.EqualTo(1));

        // Force disconnect of the ready standby worker to trigger replenishment, which fails on attempt 2.
        innerLauncher.Workers.Single().Terminate();

        PoolStatusSnapshot finalStatus = await WaitForStatusAsync(
            pipeName,
            s => s.Booting == 0 && s.ReadyStandby == 0 && !s.Versions.ContainsKey(2026));

        await Task.Delay(75);

        Assert.That(Volatile.Read(ref launchAttempts), Is.EqualTo(2));
        Assert.That(finalStatus.Booting, Is.EqualTo(0));
        Assert.That(finalStatus.ReadyStandby, Is.EqualTo(0));
    }

    [Test]
    public async Task AcquireWorkerAsync_QueuedBehindSaturatedCapFour_DoesNotTimeOutBeforeSlotOpens()
    {
        string pipeName = CreateUniquePipeName();
        int activeNow = 0;
        var fourActive = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int execIndex = 0;

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                int idx = Interlocked.Increment(ref execIndex);
                if (Interlocked.Increment(ref activeNow) == 4)
                {
                    fourActive.TrySetResult(true);
                }

                if (idx == 1)
                {
                    await releaseFirst.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await releaseRest.Task.WaitAsync(ct).ConfigureAwait(false);
                }

                Interlocked.Decrement(ref activeNow);
                var test = new TestModel
                {
                    Name = "QueueWaitTest",
                    FullName = "Ns.Fixture.QueueWaitTest",
                    Success = true,
                    Time = 5.0
                };
                emitTest(test);
                return BuildAssemblyModel(req, test);
            };
        });

        await using var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026, maxActiveWorkers: 4);
        await using var ipcServer = StartServer(pipeName, supervisor);

        Task<OneShotRunResult>[] saturatingRuns = Enumerable.Range(1, 4)
            .Select(i => supervisor.RunAsync(new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = _fakeAssemblyPath,
                TrxPath = Path.Combine(_tempRoot, "out", $"sat_{i}.trx"),
                BootTimeout = TimeSpan.FromSeconds(5),
                ExecutionTimeout = TimeSpan.FromSeconds(5)
            }))
            .ToArray();

        await fourActive.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 5th run arrives with a 400ms BootTimeout while cap-4 workers run for >750ms (well past 400ms + 250ms = 650ms).
        Task<OneShotRunResult> queuedRun = supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "queued_5th.trx"),
            BootTimeout = TimeSpan.FromMilliseconds(400),
            ExecutionTimeout = TimeSpan.FromSeconds(5)
        });

        await Task.Delay(750);
        Assert.That(queuedRun.IsCompleted, Is.False, "Queued 5th run must wait patiently while cap-4 slots are busy.");

        releaseFirst.TrySetResult(true);
        releaseRest.TrySetResult(true);

        OneShotRunResult fifthResult = await queuedRun.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(fifthResult.Success, Is.True, fifthResult.Error);
        OneShotRunResult[] satResults = await Task.WhenAll(saturatingRuns).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(satResults.All(r => r.Success), Is.True);
    }

    [Test]
    public async Task AcquireWorkerAsync_ProtectedBootRetryExceedingBootTimeout_SucceedsWithoutPrematureQueueTimeout()
    {
        string pipeName = CreateUniquePipeName();
        string mutexPrefix = $@"Local\Synthetic_ProtectedBootRetry_{Guid.NewGuid():N}_";
        string journalsDir = Path.Combine(_tempRoot, "JournalsRetry");
        Directory.CreateDirectory(journalsDir);

        int launchAttempt = 0;
        using var launcher = new StubWorkerProcessLauncher((server, req) =>
        {
            int attempt = Interlocked.Increment(ref launchAttempt);
            server.InitialIsBusy = true;

            if (attempt == 1)
            {
                string jPath = Path.Combine(journalsDir, "journal.0001.txt");
                _ = Task.Run(async () =>
                {
                    await Task.Delay(80);
                    File.WriteAllText(
                        jPath,
                        $"' 0:< SYNTHETIC_WORKER_ID:{req.WorkerId}\n'Id : TaskDialog_External_Tools_External_Tool_Failure\n");
                });
            }
            else
            {
                server.AutoReadyDelay = TimeSpan.FromMilliseconds(120);
                server.ExecutionHandler = CreateDefaultPassingHandler();
            }
        });

        var bootOptions = new RevitWorkerPool.Startup.ProtectedWorkerBootOptions
        {
            MutexPrefix = mutexPrefix,
            JournalsDirectory = journalsDir,
            GateAcquireTimeout = TimeSpan.FromSeconds(5),
            GateHoldCap = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromMilliseconds(15),
            MaxRetries = 1,
            UseStartupGate = true
        };

        var protector = new RevitWorkerPool.Startup.StartupBootProtector(
            new RevitWorkerPool.Startup.StartupModalWatchdog(
                processSnapshotProvider: Array.Empty<RevitWorkerPool.Startup.ProcessSnapshotEntry>,
                windowEnumerator: _ => Array.Empty<RevitWorkerPool.Startup.TopLevelDialogWindow>()),
            bootOptions);

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(() => { }),
            startupProtector: protector);
        await using var ipcServer = StartServer(pipeName, supervisor);

        // Hold the Startup Gate externally for 600ms so 600ms gate wait + retry > 700ms (= 450ms + 250ms)!
        using var gateHeld = new ManualResetEventSlim(false);
        using var releaseGate = new ManualResetEventSlim(false);
        var holderTask = Task.Run(() =>
        {
            using var mutex = new Mutex(initiallyOwned: false, $"{mutexPrefix}2024");
            bool acquired = false;
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
                Assert.That(acquired, Is.True);
                gateHeld.Set();
                releaseGate.Wait(TimeSpan.FromSeconds(5));
            }
            finally
            {
                if (acquired)
                {
                    mutex.ReleaseMutex();
                }
            }
        });

        Assert.That(gateHeld.Wait(TimeSpan.FromSeconds(2)), Is.True);

        Task<OneShotRunResult> runTask = supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2024,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "protected_retry.trx"),
            BootTimeout = TimeSpan.FromMilliseconds(450),
            ExecutionTimeout = TimeSpan.FromSeconds(5),
            Shards = 1
        });

        await Task.Delay(600);
        releaseGate.Set();
        await holderTask;

        OneShotRunResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.WorkerIds.Single(), Does.EndWith("_retry1"));
        Assert.That(Volatile.Read(ref launchAttempt), Is.EqualTo(2));
    }

    [Test]
    public async Task Run_EnforcesHostWideCapOfFour_AcrossMixedVersions_AndEvictsIdleStandby()
    {
        string pipeName = CreateUniquePipeName();
        int peakAlive = 0;
        int currentActiveExecutions = 0;
        int peakActiveExecutions = 0;
        var fourActiveReached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseExecutions = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateSync = new object();

        StubWorkerProcessLauncher? launcher = null;
        launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                int aliveNow = launcher!.Workers.Count(w => !w.IsTerminated);
                UpdateMax(ref peakAlive, aliveNow);

                int activeNow = Interlocked.Increment(ref currentActiveExecutions);
                UpdateMax(ref peakActiveExecutions, activeNow);
                if (activeNow >= 4)
                {
                    fourActiveReached.TrySetResult(true);
                }

                await releaseExecutions.Task.WaitAsync(ct).ConfigureAwait(false);
                Interlocked.Decrement(ref currentActiveExecutions);

                var test = new TestModel
                {
                    Name = "CapTest",
                    FullName = "Ns.Fixture.CapTest",
                    Success = true,
                    Time = 5.0
                };
                emitTest(test);
                return BuildAssemblyModel(req, test);
            };

            lock (gateSync)
            {
                int alive = launcher!.Workers.Count(w => !w.IsTerminated);
                UpdateMax(ref peakAlive, alive);
            }
        });

        using (launcher)
        await using (var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026, maxActiveWorkers: 4))
        await using (var ipcServer = StartServer(pipeName, supervisor))
        {
            SupervisorIpcResponse warm = await SupervisorIpcClient.SendAsync(
                pipeName,
                new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm, Version = 2026, Count = 2 },
                TimeSpan.FromSeconds(5));
            Assert.That(warm.Success, Is.True);

            Task<SupervisorIpcResponse>[] runs =
            {
                SendRunAsync(pipeName, 2026, Path.Combine(_tempRoot, "out", "mix1.trx")),
                SendRunAsync(pipeName, 2024, Path.Combine(_tempRoot, "out", "mix2.trx")),
                SendRunAsync(pipeName, 2024, Path.Combine(_tempRoot, "out", "mix3.trx")),
                SendRunAsync(pipeName, 2024, Path.Combine(_tempRoot, "out", "mix4.trx")),
                SendRunAsync(pipeName, 2026, Path.Combine(_tempRoot, "out", "mix5.trx")),
                SendRunAsync(pipeName, 2024, Path.Combine(_tempRoot, "out", "mix6.trx"))
            };

            await fourActiveReached.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.That(Volatile.Read(ref peakAlive), Is.LessThanOrEqualTo(4), "Host-wide resident workers must never exceed 4.");

            PoolStatusSnapshot saturatedStatus = (await SupervisorIpcClient.SendAsync(
                pipeName,
                new SupervisorIpcRequest { Command = SupervisorIpcCommands.Status },
                TimeSpan.FromSeconds(5))).Status!;
            Assert.That(saturatedStatus.TotalResident, Is.LessThanOrEqualTo(4));
            Assert.That(saturatedStatus.Active, Is.EqualTo(4));

            releaseExecutions.TrySetResult(true);
            SupervisorIpcResponse[] responses = await Task.WhenAll(runs);

            Assert.That(
                responses.All(r => r.Success && r.ExitCode == 0),
                Is.True,
                string.Join(" | ", responses.Select((r, idx) => $"[{idx}] exit={r.ExitCode} err={r.Error}")));
            Assert.That(Volatile.Read(ref peakAlive), Is.LessThanOrEqualTo(4));
            Assert.That(Volatile.Read(ref peakActiveExecutions), Is.EqualTo(4));

            PoolStatusSnapshot settled = await WaitForStatusAsync(
                pipeName,
                s => s.Active == 0 && s.Booting == 0 && s.ReadyStandby == 2);
            Assert.That(settled.Versions.ContainsKey(2024), Is.False);
            Assert.That(settled.Versions[2026].ReadyStandby, Is.EqualTo(2));
        }
    }

    [Test]
    public async Task Run_ReturnsExpectedExitCodes_ForPass_ZeroMatch_TestFailure_AndInfraFailures()
    {
        // 1. Test failure -> ExitCode 1; Zero match -> ExitCode 0.
        string pipe1 = CreateUniquePipeName();
        using (var launcher1 = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = (req, emitTest, _) =>
            {
                if (req.TestFilters is { Length: > 0 } && req.TestFilters[0].Contains("Zero"))
                {
                    return Task.FromResult(new TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "Asm",
                        Success = true,
                        Tests = new List<TestTypeModel>()
                    });
                }

                var failTest = new TestModel
                {
                    Name = "Boom",
                    FullName = "Ns.Failing.Boom",
                    Success = false,
                    Message = "Boom failed",
                    Time = 10.0
                };
                emitTest(failTest);
                return Task.FromResult(BuildAssemblyModel(req, failTest));
            };
        }))
        await using (var sup1 = CreateSupervisor(pipe1, launcher1, currentLatestVersion: 2026))
        await using (var srv1 = StartServer(pipe1, sup1))
        {
            SupervisorIpcResponse failResp = await SendRunAsync(
                pipe1,
                2024,
                Path.Combine(_tempRoot, "out", "fail.trx"),
                shards: 1);
            Assert.That(failResp.ExitCode, Is.EqualTo(1));
            Assert.That(failResp.Success, Is.False);
            Assert.That(failResp.RunResult!.FailedTests, Is.EqualTo(1));
            Assert.That(launcher1.Workers.All(w => w.IsTerminated), Is.True);

            SupervisorIpcResponse zeroResp = await SendRunAsync(
                pipe1,
                2024,
                Path.Combine(_tempRoot, "out", "zero.trx"),
                filters: new[] { "ZeroMatch" });
            Assert.That(zeroResp.ExitCode, Is.EqualTo(0));
            Assert.That(zeroResp.Success, Is.True);
            Assert.That(zeroResp.RunResult!.ZeroMatches, Is.True);

            // Missing Revit & missing DLL -> ExitCode 2.
            SupervisorIpcResponse missingRevit = await SendRunAsync(pipe1, 2099, Path.Combine(_tempRoot, "out", "missingRevit.trx"));
            Assert.That(missingRevit.ExitCode, Is.EqualTo(2));
            Assert.That(missingRevit.Success, Is.False);

            SupervisorIpcResponse missingDll = await SendRunAsync(
                pipe1,
                2026,
                Path.Combine(_tempRoot, "out", "missingDll.trx"),
                assemblyPath: Path.Combine(_tempRoot, "DoesNotExist.dll"));
            Assert.That(missingDll.ExitCode, Is.EqualTo(2));
            Assert.That(missingDll.Success, Is.False);
        }

        // 2. Hung boot timeout -> ExitCode 2, worker terminated, no standby leaked.
        string pipe2 = CreateUniquePipeName();
        using (var hungLauncher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
        }))
        await using (var sup2 = CreateSupervisor(pipe2, hungLauncher, currentLatestVersion: 2026))
        await using (var srv2 = StartServer(pipe2, sup2))
        {
            SupervisorIpcResponse hungResp = await SendRunAsync(
                pipe2,
                2026,
                Path.Combine(_tempRoot, "out", "hung.trx"),
                bootTimeoutSeconds: 0.1,
                shards: 1);

            Assert.That(hungResp.ExitCode, Is.EqualTo(2));
            Assert.That(hungResp.Success, Is.False);
            Assert.That(hungResp.Error, Does.Contain("IsBusy == false"));
            Assert.That(hungLauncher.Workers.Count, Is.EqualTo(1));
            Assert.That(hungLauncher.Workers.Single().IsTerminated, Is.True);
            Assert.That(sup2.GetStatus().TotalResident, Is.EqualTo(0));
        }

        // 3. Process launch exception -> ExitCode 2.
        string pipe3 = CreateUniquePipeName();
        var throwingLauncher = new ThrowingWorkerProcessLauncher();
        await using (var sup3 = CreateSupervisor(pipe3, throwingLauncher, currentLatestVersion: 2026))
        await using (var srv3 = StartServer(pipe3, sup3))
        {
            SupervisorIpcResponse launchErrResp = await SendRunAsync(
                pipe3,
                2026,
                Path.Combine(_tempRoot, "out", "launchfail.trx"));

            Assert.That(launchErrResp.ExitCode, Is.EqualTo(2));
            Assert.That(launchErrResp.Success, Is.False);
            Assert.That(launchErrResp.Error, Does.Contain("Simulated launch failure"));
        }
    }

    [Test]
    public async Task IdleStandbyDisconnect_EvictsDeadWorkerAndReplenishes()
    {
        string pipeName = CreateUniquePipeName();
        using var launcher = CreatePassingLauncher();
        await using var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        WarmResult warm = await supervisor.WarmAsync(version: 2026, count: 1);
        Assert.That(warm.Success, Is.True);

        StubWorkerProcessLauncher.StubWorkerRecord firstWorker = launcher.Workers.Single();
        firstWorker.Terminate();

        PoolStatusSnapshot recovered = await WaitForStatusAsync(
            pipeName,
            s => s.ReadyStandby == 1 && s.Booting == 0 && launcher.Workers.Count >= 2);
        Assert.That(recovered.ReadyStandby, Is.EqualTo(1));

        StubWorkerProcessLauncher.StubWorkerRecord replacement = launcher.Workers.Single(w => !w.IsTerminated);
        Assert.That(replacement.WorkerId, Is.Not.EqualTo(firstWorker.WorkerId));
    }

    [Test]
    public async Task IdleTtl_ScalesToZeroOnlyAfterActiveWorkCompletes()
    {
        string pipeName = CreateUniquePipeName();
        var manualClock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));
        var execStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        int leaseDisposed = 0;
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                execStarted.TrySetResult(true);
                await execRelease.Task.WaitAsync(ct).ConfigureAwait(false);
                var t = new TestModel { Name = "Slow", FullName = "Ns.F.Slow", Success = true, Time = 1.0 };
                emitTest(t);
                return BuildAssemblyModel(req, t);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(() => Interlocked.Increment(ref leaseDisposed)),
            timeProvider: manualClock);

        WarmResult warm = await supervisor.WarmAsync(2026, 2);
        Assert.That(warm.Success, Is.True);

        // 20 minutes idle (< 25 min): pool remains warm.
        manualClock.Advance(TimeSpan.FromMinutes(20));
        Assert.That(supervisor.HasShutdownCompleted, Is.False);
        Assert.That(supervisor.GetStatus().ReadyStandby, Is.EqualTo(2));

        // Start active run and advance 30 minutes while executing: must NOT scale down mid-run.
        Task<OneShotRunResult> activeRunTask = supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "ttl.trx"),
            Shards = 1
        });
        await execStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        manualClock.Advance(TimeSpan.FromMinutes(30));
        Assert.That(supervisor.HasShutdownCompleted, Is.False);
        Assert.That(supervisor.GetStatus().Active, Is.EqualTo(1));

        execRelease.TrySetResult(true);
        OneShotRunResult runResult = await activeRunTask;
        Assert.That(runResult.Success, Is.True);

        // 24 minutes after active work finished (< 25 min): still alive.
        manualClock.Advance(TimeSpan.FromMinutes(24));
        Assert.That(supervisor.HasShutdownCompleted, Is.False);

        // Cross 25 minute idle boundary: drains cleanly to zero workers and disposes bundle lease.
        manualClock.Advance(TimeSpan.FromMinutes(2));
        await supervisor.WaitForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.That(supervisor.HasShutdownCompleted, Is.True);
        Assert.That(supervisor.GetStatus().TotalResident, Is.EqualTo(0));
        Assert.That(launcher.Workers.All(w => w.IsTerminated), Is.True);
        Assert.That(Volatile.Read(ref leaseDisposed), Is.EqualTo(1));
    }

    [Test]
    public async Task SingletonMutex_AllowsAtMostOneSupervisorSpawnUnderConcurrentCallers()
    {
        string pipeName = CreateUniquePipeName();
        int spawnCount = 0;
        SupervisorIpcServer? server = null;

        try
        {
            var launchOptions = new SupervisorClientLaunchOptions
            {
                PipeName = pipeName,
                StartupTimeout = TimeSpan.FromSeconds(5)
            };

            var supervisorLauncher = new DelegateSupervisorLauncher((_, _) =>
            {
                Interlocked.Increment(ref spawnCount);
                server = new SupervisorIpcServer(
                    pipeName,
                    (req, _) => Task.FromResult(new SupervisorIpcResponse
                    {
                        RequestId = req.RequestId,
                        Success = true,
                        ExitCode = 0,
                        Status = new PoolStatusSnapshot
                        {
                            Running = true,
                            PipeName = pipeName,
                            ActiveCap = 4
                        }
                    }));
                server.Start();
                return new SupervisorLaunchResult(SupervisorLaunchMethod.BreakawayProcess, Environment.ProcessId, "test");
            });

            Task[] callers = Enumerable.Range(0, 8)
                .Select(_ => SupervisorIpcClient.EnsureSupervisorRunningAsync(
                    launchOptions,
                    supervisorLauncher))
                .ToArray();

            await Task.WhenAll(callers).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(Volatile.Read(ref spawnCount), Is.EqualTo(1));
        }
        finally
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task IpcServer_ClientCancellation_CancelsRunAndTerminatesWorker()
    {
        string pipeName = CreateUniquePipeName();
        var execStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverSawCancel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, _, ct) =>
            {
                execStarted.TrySetResult(true);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    serverSawCancel.TrySetResult(true);
                    throw;
                }

                return BuildAssemblyModel(req);
            };
        });

        await using var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        using var clientCts = new CancellationTokenSource();
        Task<SupervisorIpcResponse> runTask = SendRunAsync(
            pipeName,
            2024,
            Path.Combine(_tempRoot, "out", "cancelled.trx"),
            cancellationToken: clientCts.Token);

        await execStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        clientCts.Cancel();

        try
        {
            await runTask;
        }
        catch (OperationCanceledException)
        {
        }

        await serverSawCancel.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitForStatusAsync(pipeName, s => s.TotalResident == 0);
        Assert.That(launcher.Workers.All(w => w.IsTerminated), Is.True);
    }

    [Test]
    public async Task IdleTtl_RealShortTimeSpan_ScalesToZeroCleanly()
    {
        string pipeName = CreateUniquePipeName();
        int leaseDisposed = 0;
        using var launcher = CreatePassingLauncher();

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMilliseconds(50),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(() => Interlocked.Increment(ref leaseDisposed)));

        WarmResult warm = await supervisor.WarmAsync(2026, 1);
        Assert.That(warm.Success, Is.True);
        Assert.That(supervisor.GetStatus().ReadyStandby, Is.EqualTo(1));

        await supervisor.WaitForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(supervisor.HasShutdownCompleted, Is.True);
        Assert.That(supervisor.GetStatus().TotalResident, Is.EqualTo(0));
        Assert.That(launcher.Workers.All(w => w.IsTerminated), Is.True);
        Assert.That(Volatile.Read(ref leaseDisposed), Is.EqualTo(1));
    }

    [Test]
    public async Task Cli_StatusAndDrain_WhenSupervisorStopped_ReturnZeroWithoutAutoStart()
    {
        string unusedPipe = CreateUniquePipeName();
        using var capture = new StringWriter();
        using var errCapture = new StringWriter();

        int statusCode = await Program.RunCliAsync(
            new[] { "status", "--pipe-name", unusedPipe, "--json" },
            stdout: capture,
            stderr: errCapture);
        int drainCode = await Program.RunCliAsync(
            new[] { "drain", "--pipe-name", unusedPipe, "--json" },
            stdout: capture,
            stderr: errCapture);

        string output = capture.ToString();
        Assert.That(statusCode, Is.EqualTo(0));
        Assert.That(drainCode, Is.EqualTo(0));
        Assert.That(errCapture.ToString(), Is.Empty);
        Assert.That(output, Does.Contain("\"running\":false"));
        Assert.That(output, Does.Contain("\"terminatedWorkers\":0"));
        Assert.That(await SupervisorIpcClient.TryPingAsync(unusedPipe, TimeSpan.FromMilliseconds(50)), Is.Null);
    }

    [Test]
    public async Task Supervisor_PropagatesUsesCleanShim_AndFailsClosedWithExitCode2OnShimError()
    {
        string pipe1 = CreateUniquePipeName();
        using var shimmedStub = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = CreateDefaultPassingHandler();
        }, usesCleanShim: true);

        await using (var sup = CreateSupervisor(pipe1, shimmedStub, currentLatestVersion: 2026))
        {
            WarmResult warm = await sup.WarmAsync(2026, 1);
            Assert.That(warm.Success, Is.True);
            Assert.That(warm.Status!.ShimEnabled, Is.True);

            OneShotRunResult run = await sup.RunAsync(new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = _fakeAssemblyPath,
                TrxPath = Path.Combine(_tempRoot, "out", "shim_sup.trx")
            });
            Assert.That(run.Success, Is.True);
            Assert.That(run.ShimEnabled, Is.True);
        }

        string pipe2 = CreateUniquePipeName();
        var missingShimLauncher = new CleanDetoursProcessLauncher(
            shimDllPath: Path.Combine(_tempRoot, "MissingShim.dll"),
            launcherDllPath: Path.Combine(_tempRoot, "MissingLauncher.dll"));

        await using (var supFail = CreateSupervisor(pipe2, missingShimLauncher, currentLatestVersion: 2026))
        {
            OneShotRunResult failRun = await supFail.RunAsync(new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = _fakeAssemblyPath,
                TrxPath = Path.Combine(_tempRoot, "out", "shim_fail.trx")
            });
            Assert.That(failRun.Success, Is.False);
            Assert.That(failRun.ExitCode, Is.EqualTo(2));
            Assert.That(failRun.ShimEnabled, Is.True);
            Assert.That(failRun.Error, Does.Contain("MissingShim.dll"));
        }
    }

    [Test]
    public async Task Run_OverIpc_Ecma335CategoryAndFilter_ShortCircuitsZeroMatchBeforeConsumingStandby()
    {
        string pipeName = CreateUniquePipeName();
        using var launcher = CreatePassingLauncher();
        await using var supervisor = CreateSupervisor(pipeName, launcher, currentLatestVersion: 2026);
        await using var ipcServer = StartServer(pipeName, supervisor);

        WarmResult warm = await supervisor.WarmAsync(2026, 2);
        Assert.That(warm.Success, Is.True);
        Assert.That(warm.ReadyCount, Is.EqualTo(2));
        int workerCountAfterWarm = launcher.Workers.Count;

        // 1. Zero-match category short-circuits BEFORE consuming any standby worker.
        string zeroTrx = Path.Combine(_tempRoot, "out", "sup_zero_cat.trx");
        SupervisorIpcResponse zeroCatResp = await SendRunAsync(
            pipeName,
            2026,
            zeroTrx,
            category: "NonExistentCategory");

        Assert.That(zeroCatResp.Success, Is.True, zeroCatResp.Error);
        Assert.That(zeroCatResp.ExitCode, Is.EqualTo(0));
        Assert.That(zeroCatResp.RunResult, Is.Not.Null);
        Assert.That(zeroCatResp.RunResult!.ZeroMatches, Is.True);
        Assert.That(zeroCatResp.RunResult.TotalTests, Is.EqualTo(0));
        Assert.That(zeroCatResp.RunResult.WorkerIds, Is.Empty);
        Assert.That(zeroCatResp.RunResult.ShardCount, Is.EqualTo(0));
        Assert.That(File.Exists(zeroTrx), Is.True);

        PoolStatusSnapshot statusAfterZero = supervisor.GetStatus();
        Assert.That(statusAfterZero.ReadyStandby, Is.EqualTo(2), "Zero-match must not consume standby workers.");
        Assert.That(launcher.Workers.Count, Is.EqualTo(workerCountAfterWarm));
        Assert.That(launcher.Workers.All(w => !w.IsTerminated), Is.True);

        // 2. Corrupt assembly + category/filter returns ExitCode=2 without consuming standby worker.
        string corruptDll = Path.Combine(_tempRoot, "Corrupt.RevitTests.dll");
        File.WriteAllText(corruptDll, "not-a-valid-pe");
        SupervisorIpcResponse corruptResp = await SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "sup_corrupt.trx"),
            assemblyPath: corruptDll,
            category: "RevitSmoke");

        Assert.That(corruptResp.Success, Is.False);
        Assert.That(corruptResp.ExitCode, Is.EqualTo(2));
        Assert.That(corruptResp.Error, Does.Contain("Failed to inspect test assembly metadata"));
        Assert.That(supervisor.GetStatus().ReadyStandby, Is.EqualTo(2));

        // 3. Matching category + filter consumes 1 standby worker and passes exact RicaunTestFilters.
        string matchTrx = Path.Combine(_tempRoot, "out", "sup_match_cat.trx");
        SupervisorIpcResponse matchResp = await SendRunAsync(
            pipeName,
            2026,
            matchTrx,
            filters: new[] { "Fixture" },
            category: "RevitSmoke");

        Assert.That(matchResp.Success, Is.True, matchResp.Error);
        Assert.That(matchResp.ExitCode, Is.EqualTo(0));
        Assert.That(matchResp.RunResult!.ZeroMatches, Is.False);
        Assert.That(matchResp.RunResult.TotalTests, Is.EqualTo(1));

        string consumedWorkerId = matchResp.RunResult.WorkerIds.Single();
        StubWorkerProcessLauncher.StubWorkerRecord consumedWorker =
            launcher.Workers.Single(w => w.WorkerId == consumedWorkerId);
        Assert.That(consumedWorker.IsTerminated, Is.True);
        Assert.That(
            consumedWorker.Server.ReceivedRequests.Single().TestFilters,
            Is.EqualTo(new[] { "Ns.Fixture.SmokeTest.*" }));

        await WaitForStatusAsync(pipeName, s => s.ReadyStandby == 2 && s.Booting == 0 && s.Active == 0);

        // 4. IPC payload Categories[] (without singular Category) expands multiple categories.
        string multiCatTrx = Path.Combine(_tempRoot, "out", "sup_multi_cat.trx");
        SupervisorIpcResponse multiCatResp = await SendRunAsync(
            pipeName,
            2026,
            multiCatTrx,
            categories: new[] { "RevitSmoke", "RevitAdapter" },
            shards: 1);

        Assert.That(multiCatResp.Success, Is.True, multiCatResp.Error);
        Assert.That(multiCatResp.ExitCode, Is.EqualTo(0));
        string multiCatWorkerId = multiCatResp.RunResult!.WorkerIds.Single();
        StubWorkerProcessLauncher.StubWorkerRecord multiCatWorker =
            launcher.Workers.Single(w => w.WorkerId == multiCatWorkerId);
        Assert.That(multiCatWorker.IsTerminated, Is.True);
        Assert.That(
            multiCatWorker.Server.ReceivedRequests.Single().TestFilters,
            Is.EqualTo(new[] { "Ns.Failing.Boom.*", "Ns.Fixture.SmokeTest.*" }));

        await WaitForStatusAsync(pipeName, s => s.ReadyStandby == 2 && s.Booting == 0 && s.Active == 0);
    }

    [Test]
    public async Task DrainAsync_PlainSafe_RefusesWithStructuredCounts_WhenWorkInFlight_AndDrainsWhenIdleStandbyRemains()
    {
        string pipeName = CreateUniquePipeName();
        var execStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var execRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                execStarted.TrySetResult(true);
                await execRelease.Task.WaitAsync(ct).ConfigureAwait(false);
                var test = new TestModel
                {
                    Name = "SmokeTest",
                    FullName = "Ns.Fixture.SmokeTest",
                    Success = true,
                    Time = 5.0
                };
                emitTest(test);
                return BuildAssemblyModel(req, test);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                MaxActiveWorkers = 1,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));
        await using var ipcServer = StartServer(pipeName, supervisor);

        Task<SupervisorIpcResponse> run1 = SendRunAsync(pipeName, 2026, Path.Combine(_tempRoot, "out", "safe_drain_1.trx"), shards: 1);
        await execStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Queue a 2nd run behind cap=1 so both activeRuns (2) and queuedRuns (1) are non-zero.
        Task<SupervisorIpcResponse> run2 = SendRunAsync(pipeName, 2026, Path.Combine(_tempRoot, "out", "safe_drain_2.trx"), shards: 1);
        await WaitForStatusAsync(pipeName, s => s.QueuedRuns == 1 && s.Active == 1);

        SupervisorIpcResponse refusedResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain },
            TimeSpan.FromSeconds(5));

        Assert.That(refusedResp.Success, Is.False);
        Assert.That(refusedResp.ExitCode, Is.EqualTo(2));
        Assert.That(refusedResp.IsDraining, Is.False);
        Assert.That(refusedResp.DrainResult, Is.Not.Null);
        Assert.That(refusedResp.DrainResult!.ActiveRuns, Is.EqualTo(2));
        Assert.That(refusedResp.DrainResult.QueuedRuns, Is.EqualTo(1));
        Assert.That(refusedResp.DrainResult.ActiveWarmCalls, Is.EqualTo(0));
        Assert.That(supervisor.IsDraining, Is.False);
        Assert.That(supervisor.HasShutdownCompleted, Is.False);

        execRelease.TrySetResult(true);
        SupervisorIpcResponse[] completedRuns = await Task.WhenAll(run1, run2).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(completedRuns.All(r => r.Success), Is.True);

        // Wait until only the idle ReadyStandby worker for CURRENT_LATEST_VERSION remains.
        PoolStatusSnapshot idleStatus = await WaitForStatusAsync(
            pipeName,
            s => s.Active == 0 && s.Booting == 0 && s.ReadyStandby == 1 && s.QueuedRuns == 0);
        Assert.That(idleStatus.ReadyStandby, Is.EqualTo(1));

        // Plain drain succeeds immediately when only idle ReadyStandby workers exist.
        SupervisorIpcResponse idleDrainResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain },
            TimeSpan.FromSeconds(5));

        Assert.That(idleDrainResp.Success, Is.True, idleDrainResp.Error);
        Assert.That(idleDrainResp.ExitCode, Is.EqualTo(0));
        Assert.That(idleDrainResp.DrainResult!.TerminatedWorkers, Is.GreaterThanOrEqualTo(1));
        Assert.That(idleDrainResp.Status!.TotalResident, Is.EqualTo(0));
        Assert.That(supervisor.HasShutdownCompleted, Is.True);
    }

    [Test]
    public async Task DrainAsync_PlainSafe_RefusesDuringPlanPreparationAndActiveWarm_WithExactCounts()
    {
        // 1. Refuse while a run is inside PrepareRunPlan (blocked on FixtureTimingCache mutex).
        string pipeName = CreateUniquePipeName();
        string timingDir = Path.Combine(_tempRoot, "timing_cache_prep");
        var timingCache = new RevitWorkerPool.Sharding.FixtureTimingCache(timingDir);
        string cacheFilePath = timingCache.GetCacheFilePath(2026);
        string normalized = Path.GetFullPath(cacheFilePath).ToUpperInvariant();
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized));
        string cacheMutexName = $@"Local\Synthetic_FixtureTimingCache_{Convert.ToHexString(hash.AsSpan(0, 8))}";

        using var launcher = CreatePassingLauncher();
        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = timingDir
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }),
            timingCache: timingCache);
        await using var ipcServer = StartServer(pipeName, supervisor);

        using var mutexHeld = new ManualResetEventSlim(false);
        using var releaseMutex = new ManualResetEventSlim(false);
        Task holderTask = Task.Run(() =>
        {
            using var mutex = new Mutex(initiallyOwned: false, cacheMutexName);
            bool acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
            Assert.That(acquired, Is.True);
            try
            {
                mutexHeld.Set();
                releaseMutex.Wait(TimeSpan.FromSeconds(5));
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        });

        Assert.That(mutexHeld.Wait(TimeSpan.FromSeconds(3)), Is.True);

        Task<SupervisorIpcResponse> preparingRun = SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "prep_block.trx"));

        PoolStatusSnapshot prepStatus = await WaitForStatusAsync(pipeName, s => s.ActiveRuns == 1);
        Assert.That(prepStatus.ActiveRuns, Is.EqualTo(1));

        SupervisorIpcResponse prepRefused = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain },
            TimeSpan.FromSeconds(5));

        Assert.That(prepRefused.Success, Is.False);
        Assert.That(prepRefused.ExitCode, Is.EqualTo(2));
        Assert.That(prepRefused.DrainResult!.ActiveRuns, Is.EqualTo(1));
        Assert.That(prepRefused.DrainResult.QueuedRuns, Is.EqualTo(0));
        Assert.That(prepRefused.DrainResult.ActiveWarmCalls, Is.EqualTo(0));

        releaseMutex.Set();
        await holderTask;
        SupervisorIpcResponse prepCompleted = await preparingRun.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(prepCompleted.Success, Is.True, prepCompleted.Error);

        await WaitForStatusAsync(pipeName, s => s.ActiveRuns == 0 && s.Active == 0 && s.Booting == 0);
        DrainResult cleanAfterPrep = await supervisor.DrainAsync();
        Assert.That(cleanAfterPrep.Success, Is.True);

        // 2. Refuse while a warm call is in flight (activeWarmCalls == 1).
        string warmPipe = CreateUniquePipeName();
        var bootStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var hungWarmLauncher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
            bootStarted.TrySetResult(true);
        });
        await using var warmSupervisor = CreateSupervisor(warmPipe, hungWarmLauncher, currentLatestVersion: 2026);
        await using var warmServer = StartServer(warmPipe, warmSupervisor);

        Task<WarmResult> warmTask = warmSupervisor.WarmAsync(2026, 1, bootTimeout: TimeSpan.FromSeconds(10));
        await bootStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await WaitForStatusAsync(warmPipe, s => s.ActiveWarmCalls == 1);

        SupervisorIpcResponse warmRefused = await SupervisorIpcClient.SendAsync(
            warmPipe,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain },
            TimeSpan.FromSeconds(5));

        Assert.That(warmRefused.Success, Is.False);
        Assert.That(warmRefused.ExitCode, Is.EqualTo(2));
        Assert.That(warmRefused.DrainResult!.ActiveWarmCalls, Is.EqualTo(1));
        Assert.That(warmRefused.DrainResult.ActiveRuns, Is.EqualTo(0));

        DrainResult forced = await warmSupervisor.DrainAsync(DrainMode.Force).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(forced.Success, Is.True);
        WarmResult warmFinished = await warmTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(warmFinished.Success, Is.False);
    }

    [Test]
    public async Task DrainWhenIdle_LetsInFlightAndQueuedShardsFinish_HaltsStandbyAndLookahead_RejectsNewRunAndWarm_AndPreventsDuplicateSpawn()
    {
        string pipeName = CreateUniquePipeName();
        int execCount = 0;
        var run1Started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRun1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var memoryProbe = new MutableMemoryProbe(4UL * 1024 * 1024 * 1024);
        int leaseDisposed = 0;

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                int idx = Interlocked.Increment(ref execCount);
                if (idx == 1)
                {
                    run1Started.TrySetResult(true);
                    await releaseRun1.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await releaseRest.Task.WaitAsync(ct).ConfigureAwait(false);
                }

                var test = new TestModel
                {
                    Name = "SmokeTest",
                    FullName = "Ns.Fixture.SmokeTest",
                    Success = true,
                    Time = 5.0
                };
                emitTest(test);
                return BuildAssemblyModel(req, test);
            };
        }, usesCleanShim: true);

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                MaxActiveWorkers = 1,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache"),
                MemoryProbe = memoryProbe
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(() => Interlocked.Increment(ref leaseDisposed)));
        await using var ipcServer = StartServer(pipeName, supervisor);

        // Start 3 runs behind MaxActiveWorkers=1 (1 active, 2 queued). Low RAM probe initially prevents lookahead.
        Task<SupervisorIpcResponse> run1 = SendRunAsync(pipeName, 2026, Path.Combine(_tempRoot, "out", "when_idle_1.trx"), shards: 1);
        await run1Started.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Task<SupervisorIpcResponse> run2 = SendRunAsync(pipeName, 2026, Path.Combine(_tempRoot, "out", "when_idle_2.trx"), shards: 1);
        Task<SupervisorIpcResponse> run3 = SendRunAsync(pipeName, 2026, Path.Combine(_tempRoot, "out", "when_idle_3.trx"), shards: 1);
        await WaitForStatusAsync(pipeName, s => s.Active == 1 && s.QueuedRuns == 2);

        int workersBeforeWhenIdle = launcher.Workers.Count;
        Assert.That(workersBeforeWhenIdle, Is.EqualTo(1));

        // Latch DrainingWhenIdle over IPC, then raise available RAM above 12 GiB so lookahead would fire if not halted.
        Task<SupervisorIpcResponse> whenIdleTask = SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain, WhenIdle = true },
            TimeSpan.FromSeconds(5));

        PoolStatusSnapshot whenIdleStatus = await WaitForStatusAsync(pipeName, s => s.DrainingWhenIdle);
        Assert.That(whenIdleStatus.Running, Is.True);
        Assert.That(whenIdleStatus.Draining, Is.False);
        Assert.That(whenIdleStatus.DrainingWhenIdle, Is.True);
        Assert.That(whenIdleTask.IsCompleted, Is.False);

        memoryProbe.SetAvailableBytes(32UL * 1024 * 1024 * 1024);

        // New run and warm requests fail closed while in DrainingWhenIdle.
        SupervisorIpcResponse rejectedRun = await SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "rejected_while_draining.trx"));
        Assert.That(rejectedRun.Success, Is.False);
        Assert.That(rejectedRun.ExitCode, Is.EqualTo(2));
        Assert.That(rejectedRun.Error, Does.Contain("Supervisor is draining when idle; retry after drain completes or run --no-pool --allow-visible-revit"));

        SupervisorIpcResponse rejectedWarm = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm, Version = 2026, Count = 1 },
            TimeSpan.FromSeconds(5));
        Assert.That(rejectedWarm.Success, Is.False);
        Assert.That(rejectedWarm.ExitCode, Is.EqualTo(2));
        Assert.That(rejectedWarm.Error, Does.Contain("Supervisor is draining when idle; retry after drain completes or run --no-pool --allow-visible-revit"));

        // EnsureSupervisorRunningAsync must NOT spawn a competing second supervisor while DrainingWhenIdle is active.
        int spawnCalls = 0;
        var countingSupervisorLauncher = new DelegateSupervisorLauncher((_, _) =>
        {
            Interlocked.Increment(ref spawnCalls);
            return new SupervisorLaunchResult(SupervisorLaunchMethod.BreakawayProcess, Environment.ProcessId, "unexpected");
        });
        await SupervisorIpcClient.EnsureSupervisorRunningAsync(
            new SupervisorClientLaunchOptions { PipeName = pipeName, StartupTimeout = TimeSpan.FromSeconds(2) },
            countingSupervisorLauncher);
        Assert.That(Volatile.Read(ref spawnCalls), Is.EqualTo(0));

        // Release run1 -> run2 executes while run3 is still queued; verify no lookahead worker boots alongside run2.
        releaseRun1.TrySetResult(true);
        SupervisorIpcResponse run1Resp = await run1.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(run1Resp.Success, Is.True, run1Resp.Error);

        await WaitForStatusAsync(pipeName, s => s.Active == 1 && s.QueuedRuns == 1);
        Assert.That(launcher.Workers.Count(w => !w.IsTerminated), Is.EqualTo(1), "Lookahead must be halted in DrainingWhenIdle.");

        // Release remaining queued runs; all complete and supervisor drains to zero without standby replenishment.
        releaseRest.TrySetResult(true);
        SupervisorIpcResponse[] restResp = await Task.WhenAll(run2, run3).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(restResp.All(r => r.Success), Is.True);

        SupervisorIpcResponse whenIdleCompleted = await whenIdleTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(whenIdleCompleted.Success, Is.True, whenIdleCompleted.Error);
        Assert.That(whenIdleCompleted.ExitCode, Is.EqualTo(0));
        Assert.That(whenIdleCompleted.Status!.TotalResident, Is.EqualTo(0));
        Assert.That(launcher.Workers.Count, Is.EqualTo(3), "Only the 3 demand runs should ever have launched (zero standby replenishment or lookahead).");
        Assert.That(launcher.Workers.All(w => w.IsTerminated), Is.True);
        Assert.That(Volatile.Read(ref leaseDisposed), Is.EqualTo(1));
        Assert.That(supervisor.HasShutdownCompleted, Is.True);
    }

    [Test]
    public async Task DrainWhenIdle_StaysLatchedOnClientDisconnect_AndPreemptingForceDrainCancelsWithZeroGraceWait()
    {
        string pipeName = CreateUniquePipeName();
        var execStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverSawCancel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int leaseDisposed = 0;

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, _, ct) =>
            {
                execStarted.TrySetResult(true);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    serverSawCancel.TrySetResult(true);
                    throw;
                }

                return BuildAssemblyModel(req);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                DrainGraceTimeout = TimeSpan.FromSeconds(30),
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(() => Interlocked.Increment(ref leaseDisposed)));
        await using var ipcServer = StartServer(pipeName, supervisor);

        Task<SupervisorIpcResponse> slowRun = SendRunAsync(
            pipeName,
            2024,
            Path.Combine(_tempRoot, "out", "preempt_force.trx"),
            shards: 1);
        await execStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Client sends drain --when-idle, then disconnects (cancels).
        using (var disconnectCts = new CancellationTokenSource())
        {
            Task<SupervisorIpcResponse> whenIdleClient = SupervisorIpcClient.SendAsync(
                pipeName,
                new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain, WhenIdle = true },
                TimeSpan.FromSeconds(5),
                disconnectCts.Token);

            await WaitForStatusAsync(pipeName, s => s.DrainingWhenIdle);
            disconnectCts.Cancel();
            try
            {
                await whenIdleClient;
            }
            catch (OperationCanceledException)
            {
            }
        }

        // State must stay latched after calling client disconnects.
        await Task.Delay(60);
        SupervisorIpcResponse statusAfterDisconnect = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Status },
            TimeSpan.FromSeconds(5));
        Assert.That(statusAfterDisconnect.Status!.DrainingWhenIdle, Is.True);
        Assert.That(statusAfterDisconnect.Status.Draining, Is.False);
        Assert.That(supervisor.IsDrainingWhenIdle, Is.True);

        // Preempting drain --force cancels immediately with zero grace wait (far faster than 30s DrainGraceTimeout).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        SupervisorIpcResponse forceResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain, Force = true },
            TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.That(forceResp.Success, Is.True, forceResp.Error);
        Assert.That(forceResp.ExitCode, Is.EqualTo(0));
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), "drain --force must cancel immediately with zero grace wait.");
        await serverSawCancel.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(launcher.Workers.All(w => w.IsTerminated), Is.True);
        Assert.That(Volatile.Read(ref leaseDisposed), Is.EqualTo(1));
        Assert.That(supervisor.HasShutdownCompleted, Is.True);

        SupervisorIpcResponse cancelledRun = await slowRun.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(cancelledRun.Success, Is.False);
        Assert.That(cancelledRun.ExitCode, Is.EqualTo(2));
    }

    [Test]
    public async Task DisposeAsync_ForceDrainsInFlightRunImmediatelyWithZeroGraceWait()
    {
        string pipeName = CreateUniquePipeName();
        var execStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int leaseDisposed = 0;

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, _, ct) =>
            {
                execStarted.TrySetResult(true);
                await Task.Delay(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
                return BuildAssemblyModel(req);
            };
        });

        var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                CurrentLatestVersion = 2026,
                DrainGraceTimeout = TimeSpan.FromSeconds(30),
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(() => Interlocked.Increment(ref leaseDisposed)));

        Task<OneShotRunResult> runTask = supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2024,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "dispose_force.trx"),
            Shards = 1
        });
        await execStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await supervisor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), "DisposeAsync must force-drain immediately with zero grace wait.");
        Assert.That(launcher.Workers.All(w => w.IsTerminated), Is.True);
        Assert.That(Volatile.Read(ref leaseDisposed), Is.EqualTo(1));
        Assert.That(supervisor.HasShutdownCompleted, Is.True);

        OneShotRunResult runResult = await runTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(runResult.Success, Is.False);
    }

    private sealed class MutableMemoryProbe : IMemoryProbe
    {
        private long _availableBytes;

        public MutableMemoryProbe(ulong availableBytes)
        {
            _availableBytes = (long)availableBytes;
        }

        public void SetAvailableBytes(ulong availableBytes) => Interlocked.Exchange(ref _availableBytes, (long)availableBytes);

        public ulong GetAvailablePhysicalBytes() => (ulong)Volatile.Read(ref _availableBytes);
    }

    [Test]
    public async Task Run_OverIpc_ForwardsPerRunProjectRoot_RatherThanReusingSupervisorProjectRoot()
    {
        string supervisorRoot = Path.Combine(_tempRoot, "wt_supervisor");
        string worktreeA = Path.Combine(_tempRoot, "wt_a");
        string worktreeB = Path.Combine(_tempRoot, "wt_b");
        Directory.CreateDirectory(supervisorRoot);
        Directory.CreateDirectory(worktreeA);
        Directory.CreateDirectory(worktreeB);

        string pipeName = CreateUniquePipeName();
        using var launcher = CreatePassingLauncher();
        await using var supervisor = CreateSupervisor(
            pipeName,
            launcher,
            currentLatestVersion: 2026,
            projectRoot: supervisorRoot);
        await using var ipcServer = StartServer(pipeName, supervisor);

        SupervisorIpcResponse warmResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm, Version = 2026, Count = 1 },
            TimeSpan.FromSeconds(5));
        Assert.That(warmResp.Success, Is.True, warmResp.Error);

        SupervisorIpcResponse runAResp = await SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "wt_a.trx"),
            shards: 1,
            projectRoot: worktreeA);
        Assert.That(runAResp.Success, Is.True, runAResp.Error);

        string workerAId = runAResp.RunResult!.WorkerIds.Single();
        WorkerLaunchRequest launchA = launcher.LaunchedRequests.Single(r => r.WorkerId == workerAId);
        Assert.That(launchA.ProjectRoot, Is.EqualTo(Path.GetFullPath(worktreeA)));

        SupervisorIpcResponse runBResp = await SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "wt_b.trx"),
            shards: 1,
            projectRoot: worktreeB);
        Assert.That(runBResp.Success, Is.True, runBResp.Error);

        string workerBId = runBResp.RunResult!.WorkerIds.Single();
        WorkerLaunchRequest launchB = launcher.LaunchedRequests.Single(r => r.WorkerId == workerBId);
        Assert.That(launchB.ProjectRoot, Is.EqualTo(Path.GetFullPath(worktreeB)));

        SupervisorIpcResponse runDefaultResp = await SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "wt_default.trx"),
            shards: 1,
            projectRoot: null);
        Assert.That(runDefaultResp.Success, Is.True, runDefaultResp.Error);

        string workerDefaultId = runDefaultResp.RunResult!.WorkerIds.Single();
        WorkerLaunchRequest launchDefault = launcher.LaunchedRequests.Single(r => r.WorkerId == workerDefaultId);
        Assert.That(launchDefault.ProjectRoot, Is.EqualTo(Path.GetFullPath(supervisorRoot)));
    }

    [Test]
    public async Task Run_WithDistinctProjectRoot_AtCap_EvictsMismatchedIdleStandby_AndBootsMatchingWorker()
    {
        string supervisorRoot = Path.Combine(_tempRoot, "wt_supervisor");
        string worktreeB = Path.Combine(_tempRoot, "wt_b");
        Directory.CreateDirectory(supervisorRoot);
        Directory.CreateDirectory(worktreeB);

        string pipeName = CreateUniquePipeName();
        using var launcher = CreatePassingLauncher();
        await using var supervisor = CreateSupervisor(
            pipeName,
            launcher,
            currentLatestVersion: 2026,
            projectRoot: supervisorRoot,
            maxActiveWorkers: 2);
        await using var ipcServer = StartServer(pipeName, supervisor);

        SupervisorIpcResponse warmResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Warm, Version = 2026, Count = 2 },
            TimeSpan.FromSeconds(5));
        Assert.That(warmResp.Success, Is.True, warmResp.Error);
        Assert.That(warmResp.Status!.ReadyStandby, Is.EqualTo(2));

        SupervisorIpcResponse runBResp = await SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "evict_wt_b.trx"),
            shards: 1,
            projectRoot: worktreeB);
        Assert.That(runBResp.Success, Is.True, runBResp.Error);

        string workerBId = runBResp.RunResult!.WorkerIds.Single();
        WorkerLaunchRequest launchB = launcher.LaunchedRequests.Single(r => r.WorkerId == workerBId);
        Assert.That(launchB.ProjectRoot, Is.EqualTo(Path.GetFullPath(worktreeB)));
        Assert.That(launcher.Workers.Count(w => w.IsTerminated), Is.GreaterThanOrEqualTo(2));
    }

    [Test]
    public async Task Run_ConcurrentDistinctProjectRoots_SameVersion_DoNotCrossMatchBootingWorkers()
    {
        string supervisorRoot = Path.Combine(_tempRoot, "wt_supervisor");
        string worktreeA = Path.Combine(_tempRoot, "wt_a");
        string worktreeB = Path.Combine(_tempRoot, "wt_b");
        Directory.CreateDirectory(supervisorRoot);
        Directory.CreateDirectory(worktreeA);
        Directory.CreateDirectory(worktreeB);

        var rootABooting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowRootAReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, req) =>
        {
            if (string.Equals(req.ProjectRoot, Path.GetFullPath(worktreeA), StringComparison.OrdinalIgnoreCase))
            {
                server.InitialIsBusy = true;
                rootABooting.TrySetResult(true);
                _ = Task.Run(async () =>
                {
                    await allowRootAReady.Task.ConfigureAwait(false);
                    while (!server.ClientEverConnected)
                    {
                        await Task.Delay(5).ConfigureAwait(false);
                    }

                    server.PushStatus(isBusy: false);
                });
            }
            else
            {
                server.InitialIsBusy = true;
                server.AutoReadyDelay = TimeSpan.FromMilliseconds(5);
            }

            server.ExecutionHandler = CreateDefaultPassingHandler();
        });

        string pipeName = CreateUniquePipeName();
        await using var supervisor = CreateSupervisor(
            pipeName,
            launcher,
            currentLatestVersion: 2026,
            projectRoot: supervisorRoot,
            maxActiveWorkers: 4);
        await using var ipcServer = StartServer(pipeName, supervisor);

        Task<SupervisorIpcResponse> runATask = SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "concurrent_a.trx"),
            shards: 1,
            projectRoot: worktreeA);

        await rootABooting.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<SupervisorIpcResponse> runBTask = SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "concurrent_b.trx"),
            shards: 1,
            projectRoot: worktreeB);

        SupervisorIpcResponse runBResp = await runBTask;
        Assert.That(runBResp.Success, Is.True, runBResp.Error);

        allowRootAReady.TrySetResult(true);
        SupervisorIpcResponse runAResp = await runATask;
        Assert.That(runAResp.Success, Is.True, runAResp.Error);

        string workerAId = runAResp.RunResult!.WorkerIds.Single();
        string workerBId = runBResp.RunResult!.WorkerIds.Single();
        Assert.That(workerAId, Is.Not.EqualTo(workerBId));

        WorkerLaunchRequest launchA = launcher.LaunchedRequests.Single(r => r.WorkerId == workerAId);
        WorkerLaunchRequest launchB = launcher.LaunchedRequests.Single(r => r.WorkerId == workerBId);
        Assert.That(launchA.ProjectRoot, Is.EqualTo(Path.GetFullPath(worktreeA)));
        Assert.That(launchB.ProjectRoot, Is.EqualTo(Path.GetFullPath(worktreeB)));
    }

    [Test]
    public async Task SetMaxWorkers_OverIpc_ValidatesRange_ReturnsDiagnostics_AndRejectsWhileDrainingWhenIdle()
    {
        string pipeName = CreateUniquePipeName();
        var runStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRun = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                runStarted.TrySetResult(true);
                await releaseRun.Task.WaitAsync(ct).ConfigureAwait(false);
                var test = new TestModel
                {
                    Name = "SmokeTest",
                    FullName = "Ns.Fixture.SmokeTest",
                    Success = true,
                    Time = 5.0
                };
                emitTest(test);
                return BuildAssemblyModel(req, test);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                MaxActiveWorkers = 8,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache"),
                MemoryProbe = new MutableMemoryProbe(16UL * 1024 * 1024 * 1024)
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));
        await using var ipcServer = StartServer(pipeName, supervisor);

        // Missing maxWorkers -> exit 2
        SupervisorIpcResponse missingResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.SetMaxWorkers },
            TimeSpan.FromSeconds(5));
        Assert.That(missingResp.Success, Is.False);
        Assert.That(missingResp.ExitCode, Is.EqualTo(2));

        // Out of range (0 and 17) -> exit 2
        foreach (int bad in new[] { 0, 17 })
        {
            SupervisorIpcResponse badResp = await SupervisorIpcClient.SetMaxWorkersAsync(pipeName, bad, TimeSpan.FromSeconds(5));
            Assert.That(badResp.Success, Is.False);
            Assert.That(badResp.ExitCode, Is.EqualTo(2));
        }

        // Valid resize 8 -> 16 returns ScaleResult + PoolStatusSnapshot with RAM/boot diagnostics
        SupervisorIpcResponse upResp = await SupervisorIpcClient.SetMaxWorkersAsync(pipeName, 16, TimeSpan.FromSeconds(5));
        Assert.That(upResp.Success, Is.True, upResp.Error);
        Assert.That(upResp.ExitCode, Is.EqualTo(0));
        Assert.That(upResp.ScaleResult!.PreviousCap, Is.EqualTo(8));
        Assert.That(upResp.ScaleResult.ActiveCap, Is.EqualTo(16));
        Assert.That(upResp.Status!.ActiveCap, Is.EqualTo(16));
        Assert.That(upResp.Status.AdmissionFloor, Is.EqualTo(4));
        Assert.That(upResp.Status.MaxConcurrentBoots, Is.EqualTo(8));
        Assert.That(upResp.Status.AvailableMemoryBytes, Is.EqualTo(16UL * 1024 * 1024 * 1024));
        Assert.That(upResp.Status.RamAdmissionAllowed, Is.True);
        Assert.That(upResp.Status.BootThrottled, Is.False);

        // Start one run and enter DrainingWhenIdle -> setMaxWorkers must reject with exit 2
        Task<SupervisorIpcResponse> activeRun = SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "scale_drain.trx"),
            shards: 1);
        await runStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Task<SupervisorIpcResponse> drainTask = SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain, WhenIdle = true },
            TimeSpan.FromSeconds(5));
        await WaitForStatusAsync(pipeName, s => s.DrainingWhenIdle);

        SupervisorIpcResponse rejectedDuringDrain = await SupervisorIpcClient.SetMaxWorkersAsync(pipeName, 8, TimeSpan.FromSeconds(5));
        Assert.That(rejectedDuringDrain.Success, Is.False);
        Assert.That(rejectedDuringDrain.ExitCode, Is.EqualTo(2));
        Assert.That(rejectedDuringDrain.Error, Does.Contain("draining when idle"));
        Assert.That(supervisor.GetStatus().ActiveCap, Is.EqualTo(16));

        releaseRun.TrySetResult(true);
        await activeRun.WaitAsync(TimeSpan.FromSeconds(5));
        await drainTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Direct call on terminal drained supervisor also rejects with exit 2
        ScaleResult afterDrain = supervisor.SetMaxWorkers(8);
        Assert.That(afterDrain.Success, Is.False);
        Assert.That(afterDrain.ExitCode, Is.EqualTo(2));
    }

    [Test]
    public async Task RunAsync_ImmediateTimeoutFailureEvent_StreamsBeforeSiblingFinishes_WithUnexecutedTests()
    {
        string twoFixtureDll = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempRoot, "StreamTimeoutIsolation.dll"),
            "StreamTimeoutIsolation",
            """
            using NUnit.Framework;

            namespace StreamTimeoutSuite
            {
                [TestFixture]
                public class SlowFixture
                {
                    [Test]
                    public void DoneTest() { }

                    [Test]
                    public void HangingTest() { }
                }

                [TestFixture]
                public class HealthyFixture
                {
                    [Test]
                    public void PassingTest() { }
                }
            }
            """);

        var siblingStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hungStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHealthy = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hungObservedDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failureReceivedBeforeSibling = new TaskCompletionSource<ProgressEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hungClock = new WatchdogManualTimeProvider();
        var healthyClock = new WatchdogManualTimeProvider();

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                bool isHungShard = req.TestFilters is { Length: > 0 } &&
                    Array.Exists(req.TestFilters, f => f.Contains("SlowFixture", StringComparison.OrdinalIgnoreCase));

                if (isHungShard)
                {
                    hungStarted.TrySetResult(true);
                    emitTest(new TestModel
                    {
                        Name = "DoneTest",
                        FullName = "StreamTimeoutSuite.SlowFixture.DoneTest",
                        Success = true,
                        Time = 55.0
                    });
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    return new TestAssemblyModel();
                }

                siblingStarted.TrySetResult(true);
                await releaseHealthy.Task.WaitAsync(ct);

                var passTest = new TestModel
                {
                    Name = "PassingTest",
                    FullName = "StreamTimeoutSuite.HealthyFixture.PassingTest",
                    Success = true,
                    Time = 20.0
                };
                emitTest(passTest);

                return new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = "StreamTimeoutIsolation",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "HealthyFixture",
                            FullName = "StreamTimeoutSuite.HealthyFixture",
                            Success = true,
                            Tests = new List<TestModel> { passTest }
                        }
                    }
                };
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = $"TestPool_StreamTimeout_{Guid.NewGuid():N}",
                MaxActiveWorkers = 2,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new FilterRoutingPipeClientFactory(
                hungPredicate: req => req.TestFilters is { Length: > 0 } &&
                    Array.Exists(req.TestFilters, f => f.Contains("SlowFixture", StringComparison.OrdinalIgnoreCase)),
                hungTimeProvider: hungClock,
                healthyTimeProvider: healthyClock,
                onHungTestCompleted: test =>
                {
                    if (test.FullName == "StreamTimeoutSuite.SlowFixture.DoneTest")
                    {
                        hungObservedDone.TrySetResult(true);
                    }
                }),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));
        supervisor.Start();

        var events = new List<ProgressEvent>();
        object eventsLock = new();
        Task<OneShotRunResult> runTask = supervisor.RunAsync(
            new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = twoFixtureDll,
                TrxPath = Path.Combine(_tempRoot, "out", "stream_timeout.trx"),
                Shards = 2,
                BootTimeout = TimeSpan.FromSeconds(5),
                InactivityTimeout = TimeSpan.FromSeconds(600),
                ExecutionTimeout = TimeSpan.FromSeconds(3600),
                StreamProgress = true
            },
            evt =>
            {
                lock (eventsLock)
                {
                    events.Add(evt);
                }

                if (evt.Kind == ProgressEventKinds.Failure && evt.TimeoutKind == PipeExecutionTimeoutException.InactivityKind)
                {
                    failureReceivedBeforeSibling.TrySetResult(evt);
                }

                return Task.CompletedTask;
            });

        await Task.WhenAll(hungStarted.Task, siblingStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
        await hungObservedDone.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await hungClock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(5));
        await healthyClock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(5));

        hungClock.Advance(TimeSpan.FromSeconds(600));

        // Failure event MUST stream immediately BEFORE sibling completes.
        ProgressEvent failureEvent = await failureReceivedBeforeSibling.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(runTask.IsCompleted, Is.False);
        Assert.That(failureEvent.TimeoutKind, Is.EqualTo(PipeExecutionTimeoutException.InactivityKind));
        Assert.That(failureEvent.LastCompletedTest, Is.EqualTo("StreamTimeoutSuite.SlowFixture.DoneTest"));
        Assert.That(failureEvent.SilentDurationMs, Is.GreaterThanOrEqualTo(600_000.0));
        Assert.That(failureEvent.UnexecutedTests, Is.Not.Null);
        Assert.That(failureEvent.UnexecutedTests, Does.Contain("StreamTimeoutSuite.SlowFixture.HangingTest"));
        Assert.That(failureEvent.UnexecutedTests, Does.Not.Contain("StreamTimeoutSuite.SlowFixture.DoneTest"));

        releaseHealthy.TrySetResult(true);
        OneShotRunResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));

        lock (eventsLock)
        {
            Assert.That(events.Count(e => e.Kind == ProgressEventKinds.Plan), Is.EqualTo(1));
            Assert.That(events.Count(e => e.Kind == ProgressEventKinds.ShardStarted), Is.EqualTo(2));
            Assert.That(events.Count(e => e.Kind == ProgressEventKinds.ShardCompleted), Is.EqualTo(2));
            Assert.That(events.Single(e => e.Kind == ProgressEventKinds.ShardCompleted && e.Status == "timeout"), Is.Not.Null);
        }
    }

    [Test]
    public async Task HandleIpcRequestAsync_ConcurrentStreamingRuns_IsolateProgressCallbacksByRunId()
    {
        string suiteDll = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempRoot, "ConcurrentStreamSuite.dll"),
            "ConcurrentStreamSuite",
            """
            using NUnit.Framework;

            namespace ConcurrentSuite
            {
                [TestFixture]
                public class SampleFixture
                {
                    [Test]
                    public void SampleTest() { }
                }
            }
            """);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                await Task.Delay(30, ct);
                var t = new TestModel
                {
                    Name = "SampleTest",
                    FullName = "ConcurrentSuite.SampleFixture.SampleTest",
                    Success = true,
                    Time = 10.0
                };
                emitTest(t);
                return new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = "ConcurrentStreamSuite",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "SampleFixture",
                            FullName = "ConcurrentSuite.SampleFixture",
                            Success = true,
                            Tests = new List<TestModel> { t }
                        }
                    }
                };
            };
        });

        string pipeName = $"TestPool_ConcurrentStream_{Guid.NewGuid():N}";
        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                MaxActiveWorkers = 2,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));
        await using var ipcServer = StartServer(pipeName, supervisor);

        var eventsA = new List<ProgressEvent>();
        var eventsB = new List<ProgressEvent>();

        Task<SupervisorIpcResponse> taskA = SupervisorIpcClient.SendStreamingAsync(
            pipeName,
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = "run-A",
                Run = new SupervisorRunPayload
                {
                    Version = 2026,
                    AssemblyPath = suiteDll,
                    TrxPath = Path.Combine(_tempRoot, "out", "runA.trx"),
                    RunId = "run-A"
                }
            },
            TimeSpan.FromSeconds(5),
            evt =>
            {
                eventsA.Add(evt);
                return Task.CompletedTask;
            });

        Task<SupervisorIpcResponse> taskB = SupervisorIpcClient.SendStreamingAsync(
            pipeName,
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = "run-B",
                Run = new SupervisorRunPayload
                {
                    Version = 2026,
                    AssemblyPath = suiteDll,
                    TrxPath = Path.Combine(_tempRoot, "out", "runB.trx"),
                    RunId = "run-B"
                }
            },
            TimeSpan.FromSeconds(5),
            evt =>
            {
                eventsB.Add(evt);
                return Task.CompletedTask;
            });

        SupervisorIpcResponse[] responses = await Task.WhenAll(taskA, taskB).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(responses[0].Success, Is.True);
        Assert.That(responses[1].Success, Is.True);
        Assert.That(eventsA, Is.Not.Empty);
        Assert.That(eventsB, Is.Not.Empty);
        Assert.That(eventsA, Has.All.Matches<ProgressEvent>(e => e.RunId == "run-A"));
        Assert.That(eventsB, Has.All.Matches<ProgressEvent>(e => e.RunId == "run-B"));
    }

    [Test]
    public async Task RunAsync_HeartbeatTimer_EmitsDefault60sHeartbeatViaTimeProvider()
    {
        string suiteDll = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempRoot, "HeartbeatSuite.dll"),
            "HeartbeatSuite",
            """
            using NUnit.Framework;

            namespace HeartbeatSuite
            {
                [TestFixture]
                public class SampleFixture
                {
                    [Test]
                    public void SlowTest() { }
                }
            }
            """);

        var testStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heartbeatReceived = new TaskCompletionSource<ProgressEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new WatchdogManualTimeProvider();

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                testStarted.TrySetResult(true);
                await releaseTest.Task.WaitAsync(ct);
                var t = new TestModel
                {
                    Name = "SlowTest",
                    FullName = "HeartbeatSuite.SampleFixture.SlowTest",
                    Success = true,
                    Time = 50.0
                };
                emitTest(t);
                return new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = "HeartbeatSuite",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "SampleFixture",
                            FullName = "HeartbeatSuite.SampleFixture",
                            Success = true,
                            Tests = new List<TestModel> { t }
                        }
                    }
                };
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = $"TestPool_Heartbeat_{Guid.NewGuid():N}",
                MaxActiveWorkers = 2,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }),
            timeProvider: clock);
        supervisor.Start();

        Task<OneShotRunResult> runTask = supervisor.RunAsync(
            new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = suiteDll,
                TrxPath = Path.Combine(_tempRoot, "out", "heartbeat.trx"),
                BootTimeout = TimeSpan.FromSeconds(5),
                StreamProgress = true
            },
            evt =>
            {
                if (evt.Kind == ProgressEventKinds.Heartbeat)
                {
                    heartbeatReceived.TrySetResult(evt);
                }

                return Task.CompletedTask;
            });

        await testStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(SupervisorOptions.DefaultHeartbeatSeconds));

        ProgressEvent hb = await heartbeatReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(hb.TotalTests, Is.EqualTo(1));
        Assert.That(hb.CompletedTests, Is.EqualTo(0));
        Assert.That(hb.ActiveWorkers, Is.EqualTo(1));
        Assert.That(hb.ElapsedSec, Is.GreaterThanOrEqualTo(60.0));

        releaseTest.TrySetResult(true);
        OneShotRunResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(result.Success, Is.True);
    }

    [Test]
    public async Task SetHeartbeatSeconds_OverIpc_ValidatesRange_UnknownRun_AndRejectsDuringDrain()
    {
        string pipeName = $"TestPool_HbValidate_{Guid.NewGuid():N}";
        var runStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRun = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                runStarted.TrySetResult(true);
                await releaseRun.Task.WaitAsync(ct);
                var test = new TestModel { Name = "T", FullName = "Ns.F.T", Success = true, Time = 5.0 };
                emitTest(test);
                return BuildAssemblyModel(req, test);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                MaxActiveWorkers = 2,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));
        await using var ipcServer = StartServer(pipeName, supervisor);

        // Missing heartbeatSeconds -> exit 2
        SupervisorIpcResponse missingResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.SetHeartbeatSeconds },
            TimeSpan.FromSeconds(5));
        Assert.That(missingResp.Success, Is.False);
        Assert.That(missingResp.ExitCode, Is.EqualTo(2));

        // Out of range (-1 and 3601) -> exit 2
        foreach (int bad in new[] { -1, 3601 })
        {
            SupervisorIpcResponse badResp = await SupervisorIpcClient.SetHeartbeatSecondsAsync(
                pipeName,
                bad,
                runId: null,
                TimeSpan.FromSeconds(5));
            Assert.That(badResp.Success, Is.False);
            Assert.That(badResp.ExitCode, Is.EqualTo(2));
        }

        // Unknown runId -> exit 2
        SupervisorIpcResponse unknownRunResp = await SupervisorIpcClient.SetHeartbeatSecondsAsync(
            pipeName,
            15,
            runId: "does-not-exist",
            TimeSpan.FromSeconds(5));
        Assert.That(unknownRunResp.Success, Is.False);
        Assert.That(unknownRunResp.ExitCode, Is.EqualTo(2));

        // Valid default update -> exit 0
        SupervisorIpcResponse okResp = await SupervisorIpcClient.SetHeartbeatSecondsAsync(
            pipeName,
            15,
            runId: null,
            TimeSpan.FromSeconds(5));
        Assert.That(okResp.Success, Is.True, okResp.Error);
        Assert.That(okResp.ExitCode, Is.EqualTo(0));
        Assert.That(okResp.HeartbeatResult!.PreviousHeartbeatSeconds, Is.EqualTo(60));
        Assert.That(okResp.HeartbeatResult.HeartbeatSeconds, Is.EqualTo(15));
        Assert.That(okResp.HeartbeatResult.UpdatedRuns, Is.EqualTo(0));

        // Enter DrainingWhenIdle -> rejects with exit 2
        Task<SupervisorIpcResponse> activeRun = SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "hb_drain.trx"),
            shards: 1);
        await runStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Task<SupervisorIpcResponse> drainTask = SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain, WhenIdle = true },
            TimeSpan.FromSeconds(5));
        await WaitForStatusAsync(pipeName, s => s.DrainingWhenIdle);

        SupervisorIpcResponse drainingResp = await SupervisorIpcClient.SetHeartbeatSecondsAsync(
            pipeName,
            10,
            runId: null,
            TimeSpan.FromSeconds(5));
        Assert.That(drainingResp.Success, Is.False);
        Assert.That(drainingResp.ExitCode, Is.EqualTo(2));
        Assert.That(drainingResp.Error, Does.Contain("draining when idle"));

        releaseRun.TrySetResult(true);
        await activeRun.WaitAsync(TimeSpan.FromSeconds(5));
        await drainTask.WaitAsync(TimeSpan.FromSeconds(5));

        // After drain completes -> rejects with exit 2
        HeartbeatResult afterDrain = supervisor.SetHeartbeatSeconds(10);
        Assert.That(afterDrain.Success, Is.False);
        Assert.That(afterDrain.ExitCode, Is.EqualTo(2));
    }

    [Test]
    public async Task SetHeartbeatSeconds_InstantWakeups_ZeroToTenAndSixtyToFiveAndBackToZero()
    {
        string suiteDll = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempRoot, "HeartbeatWakeupSuite.dll"),
            "HeartbeatWakeupSuite",
            """
            using NUnit.Framework;

            namespace HeartbeatWakeupSuite
            {
                [TestFixture]
                public class SampleFixture
                {
                    [Test]
                    public void SlowTest() { }
                }
            }
            """);

        var testStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new WatchdogManualTimeProvider();
        int heartbeatCount = 0;

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                testStarted.TrySetResult(true);
                await releaseTest.Task.WaitAsync(ct);
                var t = new TestModel
                {
                    Name = "SlowTest",
                    FullName = "HeartbeatWakeupSuite.SampleFixture.SlowTest",
                    Success = true,
                    Time = 50.0
                };
                emitTest(t);
                return BuildAssemblyModel(req, t);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = $"TestPool_HbWake_{Guid.NewGuid():N}",
                MaxActiveWorkers = 2,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }),
            timeProvider: clock);
        supervisor.Start();

        Task<OneShotRunResult> runTask = supervisor.RunAsync(
            new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = suiteDll,
                TrxPath = Path.Combine(_tempRoot, "out", "hb_wake_0_10.trx"),
                BootTimeout = TimeSpan.FromSeconds(5),
                StreamProgress = true,
                HeartbeatSeconds = 0
            },
            evt =>
            {
                if (evt.Kind == ProgressEventKinds.Heartbeat)
                {
                    Interlocked.Increment(ref heartbeatCount);
                }

                return Task.CompletedTask;
            });

        await testStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 0 -> advance 120s -> still 0 heartbeats
        clock.Advance(TimeSpan.FromSeconds(120));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref heartbeatCount), Is.EqualTo(0));

        // 0 -> 10s via explicit run-id update -> wakes after 10s
        HeartbeatResult zeroToTen = supervisor.SetHeartbeatSeconds(10, runId: null);
        // Note: run had explicit 0 override so default update must NOT touch it!
        Assert.That(zeroToTen.UpdatedRuns, Is.EqualTo(0));
        // Find nothing changed -> still 0 after 20s
        clock.Advance(TimeSpan.FromSeconds(20));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref heartbeatCount), Is.EqualTo(0));

        releaseTest.TrySetResult(true);
        await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Now test 0 -> 10s and 60s -> 5s -> 0 on a run WITHOUT explicit override
        testStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        releaseTest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref heartbeatCount, 0);

        HeartbeatResult resetDefaultZero = supervisor.SetHeartbeatSeconds(0);
        Assert.That(resetDefaultZero.Success, Is.True);

        var secondHb1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondHb2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondHb3 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<OneShotRunResult> runTask2 = supervisor.RunAsync(
            new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = suiteDll,
                TrxPath = Path.Combine(_tempRoot, "out", "hb_wake_live.trx"),
                BootTimeout = TimeSpan.FromSeconds(5),
                StreamProgress = true
            },
            evt =>
            {
                if (evt.Kind == ProgressEventKinds.Heartbeat)
                {
                    int n = Interlocked.Increment(ref heartbeatCount);
                    if (n == 1) secondHb1.TrySetResult(true);
                    if (n == 2) secondHb2.TrySetResult(true);
                    if (n == 3) secondHb3.TrySetResult(true);
                }

                return Task.CompletedTask;
            });

        await testStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(120));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref heartbeatCount), Is.EqualTo(0));

        // 0 -> 10s wakes immediately on next 10s tick
        HeartbeatResult toTen = supervisor.SetHeartbeatSeconds(10);
        Assert.That(toTen.Success, Is.True);
        Assert.That(toTen.UpdatedRuns, Is.EqualTo(1));
        clock.Advance(TimeSpan.FromSeconds(10));
        await secondHb1.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 10s -> 60s, then after 1s switch 60s -> 5s -> must wake at +5s (NOT remaining 59s!)
        supervisor.SetHeartbeatSeconds(60);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(30);
        Assert.That(Volatile.Read(ref heartbeatCount), Is.EqualTo(1));

        HeartbeatResult toFive = supervisor.SetHeartbeatSeconds(5);
        Assert.That(toFive.Success, Is.True);
        Assert.That(toFive.PreviousHeartbeatSeconds, Is.EqualTo(60));
        Assert.That(toFive.HeartbeatSeconds, Is.EqualTo(5));
        clock.Advance(TimeSpan.FromSeconds(5));
        await secondHb2.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Advance(TimeSpan.FromSeconds(5));
        await secondHb3.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 5s -> 0 disables immediately
        supervisor.SetHeartbeatSeconds(0);
        clock.Advance(TimeSpan.FromSeconds(120));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref heartbeatCount), Is.EqualTo(3));

        releaseTest.TrySetResult(true);
        OneShotRunResult result2 = await runTask2.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(result2.Success, Is.True);
    }

    [Test]
    public async Task SetHeartbeatSeconds_DefaultPrecedence_VsExplicitOverride_AndRunIdTargeting()
    {
        string suiteDll = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempRoot, "HeartbeatPrecedenceSuite.dll"),
            "HeartbeatPrecedenceSuite",
            """
            using NUnit.Framework;

            namespace HeartbeatPrecedenceSuite
            {
                [TestFixture]
                public class SampleFixture
                {
                    [Test]
                    public void SlowTest() { }
                }
            }
            """);

        string pipeName = $"TestPool_HbPrec_{Guid.NewGuid():N}";
        int startedCount = 0;
        var twoStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var threeStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAll = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new WatchdogManualTimeProvider();

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                int n = Interlocked.Increment(ref startedCount);
                if (n == 2) twoStarted.TrySetResult(true);
                if (n == 3) threeStarted.TrySetResult(true);
                await releaseAll.Task.WaitAsync(ct);
                var t = new TestModel
                {
                    Name = "SlowTest",
                    FullName = "HeartbeatPrecedenceSuite.SampleFixture.SlowTest",
                    Success = true,
                    Time = 50.0
                };
                emitTest(t);
                return BuildAssemblyModel(req, t);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                MaxActiveWorkers = 2,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }),
            timeProvider: clock);
        await using var ipcServer = StartServer(pipeName, supervisor);

        int defaultRunBeats = 0;
        int overrideRunBeats = 0;
        int queuedRunBeats = 0;
        var defaultBeat1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var overrideBeat1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queuedBeat1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Run A: active, uses supervisor default (no explicit override)
        Task<SupervisorIpcResponse> runDefault = SupervisorIpcClient.SendStreamingAsync(
            pipeName,
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = "run-default",
                Run = new SupervisorRunPayload
                {
                    Version = 2026,
                    AssemblyPath = suiteDll,
                    TrxPath = Path.Combine(_tempRoot, "out", "hb_default.trx"),
                    BootTimeoutSeconds = 5,
                    RunId = "run-default"
                }
            },
            TimeSpan.FromSeconds(5),
            evt =>
            {
                if (evt.Kind == ProgressEventKinds.Heartbeat)
                {
                    Interlocked.Increment(ref defaultRunBeats);
                    defaultBeat1.TrySetResult(true);
                }
                return Task.CompletedTask;
            });

        // Run B: active, explicit per-run override (0 = muted)
        Task<SupervisorIpcResponse> runOverride = SupervisorIpcClient.SendStreamingAsync(
            pipeName,
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = "run-override",
                Run = new SupervisorRunPayload
                {
                    Version = 2026,
                    AssemblyPath = suiteDll,
                    TrxPath = Path.Combine(_tempRoot, "out", "hb_override.trx"),
                    BootTimeoutSeconds = 5,
                    HeartbeatSeconds = 0,
                    RunId = "run-override"
                }
            },
            TimeSpan.FromSeconds(5),
            evt =>
            {
                if (evt.Kind == ProgressEventKinds.Heartbeat)
                {
                    Interlocked.Increment(ref overrideRunBeats);
                    overrideBeat1.TrySetResult(true);
                }
                return Task.CompletedTask;
            });

        await twoStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Run C: queued behind MaxActiveWorkers=2, uses supervisor default
        var queuedPlanEmitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<SupervisorIpcResponse> runQueued = SupervisorIpcClient.SendStreamingAsync(
            pipeName,
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = "run-queued",
                Run = new SupervisorRunPayload
                {
                    Version = 2026,
                    AssemblyPath = suiteDll,
                    TrxPath = Path.Combine(_tempRoot, "out", "hb_queued.trx"),
                    BootTimeoutSeconds = 5,
                    RunId = "run-queued"
                }
            },
            TimeSpan.FromSeconds(5),
            evt =>
            {
                if (evt.Kind == ProgressEventKinds.Plan)
                {
                    queuedPlanEmitted.TrySetResult(true);
                }
                else if (evt.Kind == ProgressEventKinds.Heartbeat)
                {
                    Interlocked.Increment(ref queuedRunBeats);
                    queuedBeat1.TrySetResult(true);
                }
                return Task.CompletedTask;
            });

        await queuedPlanEmitted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Update supervisor default 60 -> 8: updates BOTH Run A (active) and Run C (queued), NOT Run B (explicit 0)
        SupervisorIpcResponse defaultUpdate = await SupervisorIpcClient.SetHeartbeatSecondsAsync(
            pipeName,
            8,
            runId: null,
            TimeSpan.FromSeconds(5));
        Assert.That(defaultUpdate.Success, Is.True, defaultUpdate.Error);
        Assert.That(defaultUpdate.HeartbeatResult!.UpdatedRuns, Is.EqualTo(2));

        clock.Advance(TimeSpan.FromSeconds(8));
        await defaultBeat1.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await queuedBeat1.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref overrideRunBeats), Is.EqualTo(0));

        // Target Run B explicitly with --run-id: enables Run B at 4s WITHOUT changing supervisor default (8s)
        SupervisorIpcResponse targetedUpdate = await SupervisorIpcClient.SetHeartbeatSecondsAsync(
            pipeName,
            4,
            runId: "run-override",
            TimeSpan.FromSeconds(5));
        Assert.That(targetedUpdate.Success, Is.True, targetedUpdate.Error);
        Assert.That(targetedUpdate.HeartbeatResult!.UpdatedRuns, Is.EqualTo(1));
        Assert.That(targetedUpdate.HeartbeatResult.RunId, Is.EqualTo("run-override"));
        Assert.That(targetedUpdate.HeartbeatResult.HeartbeatSeconds, Is.EqualTo(4));
        Assert.That(targetedUpdate.HeartbeatResult.PreviousHeartbeatSeconds, Is.EqualTo(0));

        clock.Advance(TimeSpan.FromSeconds(4));
        await overrideBeat1.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(50);
        // Default runs are still at 1 beat each (only 4s of their 8s interval elapsed)
        Assert.That(Volatile.Read(ref defaultRunBeats), Is.EqualTo(1));
        Assert.That(Volatile.Read(ref queuedRunBeats), Is.EqualTo(1));

        releaseAll.TrySetResult(true);
        await Task.WhenAll(runDefault, runOverride, runQueued).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestCase(PipeExecutionTimeoutException.InactivityKind)]
    [TestCase(PipeExecutionTimeoutException.HardKind)]
    public async Task RunAsync_SiblingShardIsolation_WhenOneShardTimesOut_HealthySiblingFinishesWithFullResults(
        string timeoutKind)
    {
        string twoFixtureDll = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempRoot, $"TwoFixtureIsolation_{timeoutKind}.dll"),
            $"TwoFixtureIsolation_{timeoutKind}",
            """
            using NUnit.Framework;

            namespace IsolationSuite
            {
                [TestFixture]
                public class SlowFixture
                {
                    [Test]
                    public void HangingTest() { }
                }

                [TestFixture]
                public class HealthyFixture
                {
                    [Test]
                    public void PassingTest() { }
                }
            }
            """);

        var siblingStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hungStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHealthy = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hungObservedTest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool healthyWasCancelled = false;
        var hungClock = new WatchdogManualTimeProvider();
        var healthyClock = new WatchdogManualTimeProvider();

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                bool isHungShard = req.TestFilters is { Length: > 0 } &&
                    Array.Exists(req.TestFilters, f => f.Contains("SlowFixture", StringComparison.OrdinalIgnoreCase));

                if (isHungShard)
                {
                    hungStarted.TrySetResult(true);
                    if (timeoutKind == PipeExecutionTimeoutException.HardKind)
                    {
                        emitTest(new TestModel
                        {
                            Name = "TrickleStep",
                            FullName = "IsolationSuite.SlowFixture.TrickleStep",
                            Success = true,
                            Time = 100
                        });
                    }

                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    return new TestAssemblyModel();
                }

                siblingStarted.TrySetResult(true);
                try
                {
                    await releaseHealthy.Task.WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    healthyWasCancelled = true;
                    throw;
                }

                var passTest = new TestModel
                {
                    Name = "PassingTest",
                    FullName = "IsolationSuite.HealthyFixture.PassingTest",
                    Success = true,
                    Time = 42.5
                };
                emitTest(passTest);

                return new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = $"TwoFixtureIsolation_{timeoutKind}",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "HealthyFixture",
                            FullName = "IsolationSuite.HealthyFixture",
                            Success = true,
                            Tests = new List<TestModel> { passTest }
                        }
                    }
                };
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = $"TestPool_SiblingIso_{Guid.NewGuid():N}",
                MaxActiveWorkers = 2,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new FilterRoutingPipeClientFactory(
                hungPredicate: req => req.TestFilters is { Length: > 0 } &&
                    Array.Exists(req.TestFilters, f => f.Contains("SlowFixture", StringComparison.OrdinalIgnoreCase)),
                hungTimeProvider: hungClock,
                healthyTimeProvider: healthyClock,
                onHungTestCompleted: test =>
                {
                    if (test.FullName == "IsolationSuite.SlowFixture.TrickleStep")
                    {
                        hungObservedTest.TrySetResult(true);
                    }
                }),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));
        supervisor.Start();

        string trxPath = Path.Combine(_tempRoot, "out", $"sibling_iso_{timeoutKind}.trx");
        TimeSpan inactivity = timeoutKind == PipeExecutionTimeoutException.InactivityKind
            ? TimeSpan.FromSeconds(600)
            : TimeSpan.FromSeconds(900);
        TimeSpan hard = timeoutKind == PipeExecutionTimeoutException.HardKind
            ? TimeSpan.FromSeconds(300)
            : TimeSpan.FromSeconds(3600);

        Task<OneShotRunResult> runTask = supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = twoFixtureDll,
            TrxPath = trxPath,
            Shards = 2,
            BootTimeout = TimeSpan.FromSeconds(5),
            InactivityTimeout = inactivity,
            ExecutionTimeout = hard
        });

        await Task.WhenAll(hungStarted.Task, siblingStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
        await hungClock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(5));
        await healthyClock.WaitForActiveTimerCountAsync(2, TimeSpan.FromSeconds(5));

        if (timeoutKind == PipeExecutionTimeoutException.HardKind)
        {
            await hungObservedTest.Task.WaitAsync(TimeSpan.FromSeconds(3));
            hungClock.Advance(TimeSpan.FromSeconds(300));
        }
        else
        {
            hungClock.Advance(TimeSpan.FromSeconds(600));
        }

        // Give any accidental sibling cancellation a moment to propagate before releasing healthy shard.
        await Task.Delay(100);
        Assert.That(runTask.IsCompleted, Is.False, "Healthy sibling shard must still be running.");

        releaseHealthy.TrySetResult(true);
        OneShotRunResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(healthyWasCancelled, Is.False);
        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.WorkerIds.Count, Is.EqualTo(2));
        Assert.That(result.TotalTests, Is.EqualTo(1));
        Assert.That(result.PassedTests, Is.EqualTo(1));
        Assert.That(File.Exists(trxPath), Is.True);
        Assert.That(File.ReadAllText(trxPath), Does.Contain("PassingTest"));
        Assert.That(result.Error, Does.Contain(timeoutKind));
        Assert.That(
            result.Error,
            Does.Contain(timeoutKind == PipeExecutionTimeoutException.InactivityKind
                ? "<none>"
                : "IsolationSuite.SlowFixture.TrickleStep"));
    }

    private sealed class FilterRoutingPipeClientFactory : IPipeTestClientFactory
    {
        private readonly Func<TestRequest, bool> _hungPredicate;
        private readonly TimeProvider _hungTimeProvider;
        private readonly TimeProvider _healthyTimeProvider;
        private readonly Action<TestModel>? _onHungTestCompleted;

        public FilterRoutingPipeClientFactory(
            Func<TestRequest, bool> hungPredicate,
            TimeProvider hungTimeProvider,
            TimeProvider healthyTimeProvider,
            Action<TestModel>? onHungTestCompleted = null)
        {
            _hungPredicate = hungPredicate;
            _hungTimeProvider = hungTimeProvider;
            _healthyTimeProvider = healthyTimeProvider;
            _onHungTestCompleted = onHungTestCompleted;
        }

        public IPipeTestClient CreateClient(LaunchedWorkerProcess worker)
            => new FilterRoutingPipeClient(
                worker.PipeName,
                _hungPredicate,
                _hungTimeProvider,
                _healthyTimeProvider,
                _onHungTestCompleted);

        private sealed class FilterRoutingPipeClient : IPipeTestClient
        {
            private readonly string _pipeName;
            private readonly Func<TestRequest, bool> _hungPredicate;
            private readonly TimeProvider _hungTimeProvider;
            private readonly TimeProvider _healthyTimeProvider;
            private readonly Action<TestModel>? _onHungTestCompleted;
            private RevitPipeTestClient? _active;
            private LaunchedWorkerProcess? _worker;
            private TimeSpan _bootTimeout;

            public FilterRoutingPipeClient(
                string pipeName,
                Func<TestRequest, bool> hungPredicate,
                TimeProvider hungTimeProvider,
                TimeProvider healthyTimeProvider,
                Action<TestModel>? onHungTestCompleted = null)
            {
                _pipeName = pipeName;
                _hungPredicate = hungPredicate;
                _hungTimeProvider = hungTimeProvider;
                _healthyTimeProvider = healthyTimeProvider;
                _onHungTestCompleted = onHungTestCompleted;
            }

            public bool IsConnected => _active?.IsConnected ?? true;

            public event Action? Disconnected
            {
                add { }
                remove { }
            }

            public Task ConnectAndWaitForReadyAsync(
                LaunchedWorkerProcess worker,
                TimeSpan bootTimeout,
                CancellationToken cancellationToken = default)
            {
                _worker = worker;
                _bootTimeout = bootTimeout;
                return Task.CompletedTask;
            }

            public async Task<PipeTestExecutionResult> ExecuteTestsAsync(
                TestRequest request,
                LaunchedWorkerProcess worker,
                TimeSpan inactivityTimeout,
                TimeSpan hardTimeout,
                Action<TestModel>? onTestCompleted = null,
                CancellationToken cancellationToken = default)
            {
                bool isHung = _hungPredicate(request);
                TimeProvider clock = isHung ? _hungTimeProvider : _healthyTimeProvider;
                Action<TestModel>? callback = isHung && _onHungTestCompleted is not null
                    ? test =>
                    {
                        onTestCompleted?.Invoke(test);
                        _onHungTestCompleted(test);
                    }
                    : onTestCompleted;
                _active = new RevitPipeTestClient(_pipeName, timeProvider: clock);
                await _active.ConnectAndWaitForReadyAsync(_worker ?? worker, _bootTimeout, cancellationToken)
                    .ConfigureAwait(false);
                return await _active.ExecuteTestsAsync(
                        request,
                        worker,
                        inactivityTimeout,
                        hardTimeout,
                        callback,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            public void Dispose() => _active?.Dispose();

            public ValueTask DisposeAsync() => _active?.DisposeAsync() ?? ValueTask.CompletedTask;
        }
    }

    private WorkerPoolSupervisor CreateSupervisor(
        string pipeName,
        IWorkerProcessLauncher launcher,
        int currentLatestVersion,
        TimeProvider? timeProvider = null,
        string? projectRoot = null,
        int maxActiveWorkers = SupervisorOptions.DefaultMaxActiveWorkers)
    {
        return new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                MaxActiveWorkers = maxActiveWorkers,
                CurrentLatestVersion = currentLatestVersion,
                ProjectRoot = projectRoot,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }),
            timeProvider: timeProvider);
    }

    private static SupervisorIpcServer StartServer(string pipeName, WorkerPoolSupervisor supervisor)
    {
        var server = new SupervisorIpcServer(
            pipeName,
            (req, onProgress, ct) => supervisor.HandleIpcRequestAsync(req, onProgress, ct));
        supervisor.AttachIpcServer(server);
        supervisor.Start();
        server.Start();
        return server;
    }

    private Task<SupervisorIpcResponse> SendRunAsync(
        string pipeName,
        int version,
        string trxPath,
        string? assemblyPath = null,
        IReadOnlyList<string>? filters = null,
        string? category = null,
        IReadOnlyList<string>? categories = null,
        double bootTimeoutSeconds = 5,
        int? shards = null,
        string? projectRoot = null,
        CancellationToken cancellationToken = default)
    {
        return SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                Run = new SupervisorRunPayload
                {
                    Version = version,
                    AssemblyPath = assemblyPath ?? _fakeAssemblyPath,
                    TrxPath = trxPath,
                    Filters = filters ?? Array.Empty<string>(),
                    Category = category,
                    Categories = categories ?? Array.Empty<string>(),
                    BootTimeoutSeconds = bootTimeoutSeconds,
                    ExecutionTimeoutSeconds = 10,
                    ProjectRoot = projectRoot,
                    Shards = shards
                }
            },
            TimeSpan.FromSeconds(5),
            cancellationToken);
    }

    private static async Task<PoolStatusSnapshot> WaitForStatusAsync(
        string pipeName,
        Func<PoolStatusSnapshot, bool> predicate)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            SupervisorIpcResponse resp = await SupervisorIpcClient.SendAsync(
                pipeName,
                new SupervisorIpcRequest { Command = SupervisorIpcCommands.Status },
                TimeSpan.FromSeconds(2));

            if (resp.Status is not null && predicate(resp.Status))
            {
                return resp.Status;
            }

            await Task.Delay(15);
        }

        SupervisorIpcResponse last = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Status },
            TimeSpan.FromSeconds(2));
        Assert.Fail($"Timed out waiting for pool status predicate. Last: booting={last.Status?.Booting}, readyStandby={last.Status?.ReadyStandby}, active={last.Status?.Active}, totalResident={last.Status?.TotalResident}");
        return last.Status!;
    }

    private static StubWorkerProcessLauncher CreatePassingLauncher()
    {
        return new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
            server.AutoReadyDelay = TimeSpan.FromMilliseconds(5);
            server.ExecutionHandler = CreateDefaultPassingHandler();
        });
    }

    private static Func<TestRequest, Action<TestModel>, CancellationToken, Task<TestAssemblyModel>> CreateDefaultPassingHandler()
    {
        return (req, emitTest, _) =>
        {
            var test = new TestModel
            {
                Name = "SmokeTest",
                FullName = "Ns.Fixture.SmokeTest",
                Success = true,
                Time = 12.0
            };
            emitTest(test);
            return Task.FromResult(BuildAssemblyModel(req, test));
        };
    }

    private static TestAssemblyModel BuildAssemblyModel(TestRequest req, params TestModel[] tests)
    {
        return new TestAssemblyModel
        {
            FileName = req.TestPathFile ?? string.Empty,
            Name = "Synthetic.RevitTests",
            Success = tests.All(t => t.Success || t.Skipped),
            Tests = tests.Length == 0
                ? new List<TestTypeModel>()
                : new List<TestTypeModel>
                {
                    new()
                    {
                        Name = "Fixture",
                        FullName = "Ns.Fixture",
                        Success = tests.All(t => t.Success || t.Skipped),
                        Tests = tests.ToList()
                    }
                }
        };
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        while (true)
        {
            int current = Volatile.Read(ref target);
            if (candidate <= current)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref target, candidate, current) == current)
            {
                return;
            }
        }
    }

    private static string CreateUniquePipeName()
    {
        return $"Synthetic_PoolTest_{Guid.NewGuid():N}";
    }

    private sealed class CountingDisposable : IDisposable
    {
        private readonly Action _onDispose;
        private int _disposed;

        public CountingDisposable(Action onDispose)
        {
            _onDispose = onDispose;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _onDispose();
            }
        }
    }

    private sealed class ThrowingWorkerProcessLauncher : IWorkerProcessLauncher
    {
        public bool UsesCleanShim => false;

        public Task<LaunchedWorkerProcess> LaunchAsync(
            WorkerLaunchRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromException<LaunchedWorkerProcess>(
                new InvalidOperationException("Simulated launch failure."));
        }
    }

    private sealed class CountingThrowingWorkerProcessLauncher : IWorkerProcessLauncher
    {
        private int _launchAttempts;

        public bool UsesCleanShim => false;

        public int LaunchAttempts => Volatile.Read(ref _launchAttempts);

        public Task<LaunchedWorkerProcess> LaunchAsync(
            WorkerLaunchRequest request,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _launchAttempts);
            return Task.FromException<LaunchedWorkerProcess>(
                new InvalidOperationException("Simulated launch failure."));
        }
    }

    private sealed class DelegatingWorkerProcessLauncher : IWorkerProcessLauncher
    {
        private readonly Func<WorkerLaunchRequest, CancellationToken, Task<LaunchedWorkerProcess>> _launchAsync;

        public DelegatingWorkerProcessLauncher(
            bool usesCleanShim,
            Func<WorkerLaunchRequest, CancellationToken, Task<LaunchedWorkerProcess>> launchAsync)
        {
            UsesCleanShim = usesCleanShim;
            _launchAsync = launchAsync;
        }

        public bool UsesCleanShim { get; }

        public Task<LaunchedWorkerProcess> LaunchAsync(
            WorkerLaunchRequest request,
            CancellationToken cancellationToken = default)
        {
            return _launchAsync(request, cancellationToken);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<ManualTimer> _timers = new();
        private DateTimeOffset _utcNow;

        public ManualTimeProvider(DateTimeOffset initialUtc)
        {
            _utcNow = initialUtc;
        }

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
            private readonly ManualTimeProvider _provider;

            public ManualTimer(ManualTimeProvider provider, TimerCallback callback, object? state)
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
                    _provider._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class DelegateSupervisorLauncher : ISupervisorLauncher
    {
        private readonly Func<SupervisorClientLaunchOptions, Action<string>?, SupervisorLaunchResult> _launch;

        public DelegateSupervisorLauncher(
            Func<SupervisorClientLaunchOptions, Action<string>?, SupervisorLaunchResult> launch)
        {
            _launch = launch;
        }

        public SupervisorLaunchResult Launch(
            SupervisorClientLaunchOptions options,
            Action<string>? diagnosticLogger = null) => _launch(options, diagnosticLogger);
    }

    [Test]
    public async Task RunAsync_SupervisorTimeoutCtsWithLockedDesktop_SetsLockedDesktopTrueAndProbesOnce()
    {
        var probe = new CountingDesktopLockProbe(DesktopLockProbeResult.Locked("Input desktop is 'Winlogon'."));
        using var launcher = new StubWorkerProcessLauncher();
        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = CreateUniquePipeName(),
                CurrentLatestVersion = 2026,
                DefaultBootTimeout = TimeSpan.FromMilliseconds(200),
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new HangingConnectPipeClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }),
            desktopLockProbe: probe);

        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = _fakeAssemblyPath,
            TrxPath = Path.Combine(_tempRoot, "out", "sup_timeout_locked.trx"),
            Shards = 1,
            BootTimeout = TimeSpan.FromMilliseconds(200),
            ExecutionTimeout = TimeSpan.FromSeconds(1)
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.LockedDesktop, Is.True);
        Assert.That(result.Error, Does.Contain("[LOCKED_DESKTOP]"));
        Assert.That(result.Error, Does.Contain("Winlogon"));
        Assert.That(probe.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task WarmAsync_BootTimeoutWithLockedDesktop_SetsLockedDesktopTrueAndProbesOnce()
    {
        var probe = new CountingDesktopLockProbe(DesktopLockProbeResult.Locked("Active screensaver detected."));
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = true;
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = CreateUniquePipeName(),
                CurrentLatestVersion = 2026,
                DefaultBootTimeout = TimeSpan.FromMilliseconds(200),
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }),
            desktopLockProbe: probe);

        WarmResult warm = await supervisor.WarmAsync(
            version: 2026,
            count: 1,
            bootTimeout: TimeSpan.FromMilliseconds(200));

        Assert.That(warm.Success, Is.False);
        Assert.That(warm.ExitCode, Is.EqualTo(2));
        Assert.That(warm.LockedDesktop, Is.True);
        Assert.That(warm.Error, Does.Contain("[LOCKED_DESKTOP]"));
        Assert.That(warm.Error, Does.Contain("screensaver"));
        Assert.That(probe.CallCount, Is.EqualTo(1));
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
            Interlocked.Increment(ref CallCount);
            return _result;
        }
    }

    [Test]
    public async Task HandleIpcRequestAsync_DuplicateActiveProgressRunId_RejectsWithoutClobberingExistingRun()
    {
        string pipeName = CreateUniquePipeName();
        var runStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRun = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                runStarted.TrySetResult(true);
                await releaseRun.Task.WaitAsync(ct).ConfigureAwait(false);
                var test = new TestModel
                {
                    Name = "SmokeTest",
                    FullName = "Ns.Fixture.SmokeTest",
                    Success = true,
                    Time = 5.0
                };
                emitTest(test);
                return BuildAssemblyModel(req, test);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                MaxActiveWorkers = 2,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));

        var firstEvents = new List<ProgressEvent>();
        var secondEvents = new List<ProgressEvent>();
        const string sharedRunId = "dup-run-id-1";

        Task<SupervisorIpcResponse> firstRun = supervisor.HandleIpcRequestAsync(
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = sharedRunId,
                Run = new SupervisorRunPayload
                {
                    Version = 2026,
                    AssemblyPath = _fakeAssemblyPath,
                    TrxPath = Path.Combine(_tempRoot, "out", "dup1.trx"),
                    RunId = sharedRunId,
                    Shards = 1
                }
            },
            evt =>
            {
                lock (firstEvents)
                {
                    firstEvents.Add(evt);
                }
                return Task.CompletedTask;
            });

        await runStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        SupervisorIpcResponse duplicateResp = await supervisor.HandleIpcRequestAsync(
            new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = true,
                RunId = sharedRunId,
                Run = new SupervisorRunPayload
                {
                    Version = 2026,
                    AssemblyPath = _fakeAssemblyPath,
                    TrxPath = Path.Combine(_tempRoot, "out", "dup2.trx"),
                    RunId = sharedRunId,
                    Shards = 1
                }
            },
            evt =>
            {
                lock (secondEvents)
                {
                    secondEvents.Add(evt);
                }
                return Task.CompletedTask;
            });

        Assert.That(duplicateResp.Success, Is.False);
        Assert.That(duplicateResp.ExitCode, Is.EqualTo(2));
        Assert.That(duplicateResp.Error, Does.Contain($"A run with id '{sharedRunId}' is already active."));
        Assert.That(secondEvents, Is.Empty);

        // Existing run's heartbeat registration must still be intact and live-updatable.
        HeartbeatResult hbResult = supervisor.SetHeartbeatSeconds(15, sharedRunId);
        Assert.That(hbResult.Success, Is.True, hbResult.Error);
        Assert.That(hbResult.UpdatedRuns, Is.EqualTo(1));

        releaseRun.TrySetResult(true);
        SupervisorIpcResponse firstResp = await firstRun.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(firstResp.Success, Is.True, firstResp.Error);
        lock (firstEvents)
        {
            Assert.That(firstEvents.Any(e => e.Kind == ProgressEventKinds.ShardCompleted), Is.True);
        }
    }

    [Test]
    public async Task SetMaxConcurrentBoots_OverIpc_ValidatesRange_PreservesAcrossSetMaxWorkers_AndRejectsWhileDrainingWhenIdle()
    {
        string pipeName = CreateUniquePipeName();
        var runStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRun = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                runStarted.TrySetResult(true);
                await releaseRun.Task.WaitAsync(ct).ConfigureAwait(false);
                var test = new TestModel
                {
                    Name = "SmokeTest",
                    FullName = "Ns.Fixture.SmokeTest",
                    Success = true,
                    Time = 5.0
                };
                emitTest(test);
                return BuildAssemblyModel(req, test);
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                MaxActiveWorkers = 8,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));
        await using var ipcServer = StartServer(pipeName, supervisor);

        SupervisorIpcResponse missingResp = await SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.SetMaxConcurrentBoots },
            TimeSpan.FromSeconds(5));
        Assert.That(missingResp.Success, Is.False);
        Assert.That(missingResp.ExitCode, Is.EqualTo(2));

        foreach (int bad in new[] { 0, 17 })
        {
            SupervisorIpcResponse badResp = await SupervisorIpcClient.SetMaxConcurrentBootsAsync(pipeName, bad, TimeSpan.FromSeconds(5));
            Assert.That(badResp.Success, Is.False);
            Assert.That(badResp.ExitCode, Is.EqualTo(2));
        }

        SupervisorIpcResponse updateResp = await SupervisorIpcClient.SetMaxConcurrentBootsAsync(pipeName, 3, TimeSpan.FromSeconds(5));
        Assert.That(updateResp.Success, Is.True, updateResp.Error);
        Assert.That(updateResp.ExitCode, Is.EqualTo(0));
        Assert.That(updateResp.ScaleResult!.PreviousCap, Is.EqualTo(8));
        Assert.That(updateResp.ScaleResult.ActiveCap, Is.EqualTo(3));
        Assert.That(updateResp.Status!.MaxConcurrentBoots, Is.EqualTo(3));

        // Explicit boot cap must persist when active worker cap is resized afterwards.
        SupervisorIpcResponse resizeWorkersResp = await SupervisorIpcClient.SetMaxWorkersAsync(pipeName, 12, TimeSpan.FromSeconds(5));
        Assert.That(resizeWorkersResp.Success, Is.True, resizeWorkersResp.Error);
        Assert.That(resizeWorkersResp.Status!.MaxConcurrentBoots, Is.EqualTo(3));

        Task<SupervisorIpcResponse> activeRun = SendRunAsync(
            pipeName,
            2026,
            Path.Combine(_tempRoot, "out", "bootcap_drain.trx"),
            shards: 1);
        await runStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Task<SupervisorIpcResponse> drainTask = SupervisorIpcClient.SendAsync(
            pipeName,
            new SupervisorIpcRequest { Command = SupervisorIpcCommands.Drain, WhenIdle = true },
            TimeSpan.FromSeconds(5));
        await WaitForStatusAsync(pipeName, s => s.DrainingWhenIdle);

        SupervisorIpcResponse rejectedDuringDrain = await SupervisorIpcClient.SetMaxConcurrentBootsAsync(pipeName, 6, TimeSpan.FromSeconds(5));
        Assert.That(rejectedDuringDrain.Success, Is.False);
        Assert.That(rejectedDuringDrain.ExitCode, Is.EqualTo(2));
        Assert.That(supervisor.GetStatus().MaxConcurrentBoots, Is.EqualTo(3));

        releaseRun.TrySetResult(true);
        await activeRun.WaitAsync(TimeSpan.FromSeconds(5));
        await drainTask.WaitAsync(TimeSpan.FromSeconds(5));

        ScaleResult afterDrain = supervisor.SetMaxConcurrentBoots(6);
        Assert.That(afterDrain.Success, Is.False);
        Assert.That(afterDrain.ExitCode, Is.EqualTo(2));
    }

    [Test]
    public async Task RunAsync_FlushesDelayedInFlightFailureEvents_BeforeShardCompleted()
    {
        string pipeName = CreateUniquePipeName();
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = (req, emitTest, _) =>
            {
                var failTest = new TestModel
                {
                    Name = "SmokeTest",
                    FullName = "Ns.Fixture.SmokeTest",
                    Success = false,
                    Message = "Boom failure",
                    Time = 10.0
                };
                emitTest(failTest);
                return Task.FromResult(BuildAssemblyModel(req, failTest));
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = pipeName,
                MaxActiveWorkers = 1,
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = Path.Combine(_tempRoot, "timing_cache")
            },
            _discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new CountingDisposable(static () => { }));

        var eventOrder = new List<string>();
        OneShotRunResult result = await supervisor.RunAsync(
            new OneShotRunOptions
            {
                RevitVersion = 2026,
                AssemblyPath = _fakeAssemblyPath,
                TrxPath = Path.Combine(_tempRoot, "out", "flush_failure.trx"),
                Filters = new[] { "SmokeTest" },
                StreamProgress = true,
                Shards = 1
            },
            async evt =>
            {
                if (evt.Kind == ProgressEventKinds.Failure)
                {
                    await Task.Delay(120).ConfigureAwait(false);
                }

                lock (eventOrder)
                {
                    eventOrder.Add(evt.Kind);
                }
            });

        Assert.That(result.ExitCode, Is.EqualTo(1));
        int failureIndex = eventOrder.IndexOf(ProgressEventKinds.Failure);
        int completedIndex = eventOrder.IndexOf(ProgressEventKinds.ShardCompleted);
        Assert.That(failureIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(completedIndex, Is.GreaterThan(failureIndex));
    }

    private sealed class HangingConnectPipeClientFactory : IPipeTestClientFactory
    {
        public IPipeTestClient CreateClient(LaunchedWorkerProcess worker) => new HangingConnectPipeClient();
    }

    private sealed class HangingConnectPipeClient : IPipeTestClient
    {
        public bool IsConnected => false;

        public event Action? Disconnected
        {
            add { }
            remove { }
        }

        public async Task ConnectAndWaitForReadyAsync(
            LaunchedWorkerProcess worker,
            TimeSpan bootTimeout,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        public Task<PipeTestExecutionResult> ExecuteTestsAsync(
            TestRequest request,
            LaunchedWorkerProcess worker,
            TimeSpan inactivityTimeout,
            TimeSpan hardTimeout,
            Action<TestModel>? onTestCompleted = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public void Dispose() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
