using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Launching;
using RevitWorkerPool.Pipe;
using RevitWorkerPool.Sharding;
using RevitWorkerPool.Supervisor;
using ricaun.NUnit.Models;

namespace RevitWorkerPool.Tests;

[TestFixture]
public class WorkerPoolTelemetryTests
{
    private string _tempRoot = string.Empty;
    private string _timingDir = string.Empty;
    private string _assemblyPath = string.Empty;
    private RevitInstallationDiscovery _discovery = null!;

    private static readonly byte[] TwoFixtureDllBytes = TestAssemblyCompiler.CompileToBytes(
        "Synthetic.TelemetryTests",
        """
        using NUnit.Framework;

        namespace Ns
        {
            [TestFixture]
            [Category("RevitAdapter")]
            public class FixtureAlpha
            {
                [Test]
                public void AlphaOne() { }

                [Test]
                public void AlphaTwo() { }
            }

            [TestFixture]
            [Category("RevitAdapter")]
            public class FixtureBeta
            {
                [Test]
                public void BetaOne() { }
            }
        }
        """);

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "RevitWorkerPool_TelemetryTests",
            Guid.NewGuid().ToString("N"));
        _timingDir = Path.Combine(_tempRoot, "cache");
        Directory.CreateDirectory(_timingDir);

        string revitDir = Path.Combine(_tempRoot, "Autodesk", "Revit 2027");
        Directory.CreateDirectory(revitDir);
        File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

        _assemblyPath = Path.Combine(_tempRoot, "Synthetic.TelemetryTests.dll");
        File.WriteAllBytes(_assemblyPath, TwoFixtureDllBytes);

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
    public async Task RunAsync_SuccessfulMultiShardRun_PersistsCompleteTelemetryAndAdditiveResultMetrics()
    {
        var clientFactory = new ScriptedPipeClientFactory(request =>
        {
            bool isAlpha = (request.TestFilters ?? Array.Empty<string>())
                .Any(f => f.Contains("FixtureAlpha", StringComparison.Ordinal));
            var tests = isAlpha
                ? new[]
                {
                    new TestModel { FullName = "Ns.FixtureAlpha.AlphaOne", Name = "AlphaOne", Success = true, Time = 120.0 },
                    new TestModel { FullName = "Ns.FixtureAlpha.AlphaTwo", Name = "AlphaTwo", Success = true, Time = 80.0 }
                }
                : new[]
                {
                    new TestModel { FullName = "Ns.FixtureBeta.BetaOne", Name = "BetaOne", Success = true, Time = 100.0 }
                };

            var typeName = isAlpha ? "Ns.FixtureAlpha" : "Ns.FixtureBeta";
            return Task.FromResult(new PipeTestExecutionResult(
                new TestAssemblyModel
                {
                    Name = "Synthetic.TelemetryTests",
                    Tests = new List<TestTypeModel>
                    {
                        new() { FullName = typeName, Name = typeName, Tests = tests.ToList() }
                    }
                },
                tests,
                Info: null));
        });

        using var launcher = new StubWorkerProcessLauncher();
        await using var supervisor = CreateSupervisor(launcher, clientFactory, memoryBytes: 16UL * 1024 * 1024 * 1024);

        string trxPath = Path.Combine(_tempRoot, "results", "results_2027_net10.0-windows8.0.trx");
        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _assemblyPath,
            TrxPath = trxPath,
            Shards = 2,
            TelemetryHistoryCap = 10
        });

        Assert.That(result.Success, Is.True);
        Assert.That(result.ExitCode, Is.EqualTo(0));
        Assert.That(result.ShardCount, Is.EqualTo(2));
        Assert.That(result.WaveMode, Is.EqualTo("explicit"));
        Assert.That(result.MakespanMs, Is.Not.Null.And.GreaterThanOrEqualTo(0.0));
        Assert.That(result.IdleSkewPct, Is.Not.Null.And.GreaterThanOrEqualTo(0.0));
        Assert.That(result.InactivityTimeoutCount, Is.EqualTo(0));
        Assert.That(result.HardTimeoutCount, Is.EqualTo(0));
        Assert.That(result.TelemetrySnapshotPath, Is.Not.Null.And.EndsWith("telemetry_2027_net10.0-windows8.0.json"));
        Assert.That(File.Exists(result.TelemetrySnapshotPath!), Is.True);

        // Verify all 7 existing EXPECTED_WORKER_POOL_JSON_FIELDS remain at top level.
        JObject json = JObject.Parse(JsonConvert.SerializeObject(result));
        foreach (string requiredField in new[] { "success", "exitCode", "version", "workerIds", "totalTests", "zeroMatches", "shimEnabled" })
        {
            Assert.That(json.ContainsKey(requiredField), Is.True, $"Missing required field '{requiredField}'.");
        }

        foreach (string summaryField in new[] { "waveMode", "shardCount", "makespanMs", "idleSkewPct", "inactivityTimeoutCount", "hardTimeoutCount", "telemetrySnapshotPath" })
        {
            Assert.That(json.ContainsKey(summaryField), Is.True, $"Missing summary field '{summaryField}'.");
        }

        var store = new RunTelemetryStore(_timingDir);
        IReadOnlyList<RunTelemetryRecord> records = store.ReadRunRecords();
        Assert.That(records.Count, Is.EqualTo(1));

        RunTelemetryRecord rec = records[0];
        Assert.That(rec.RevitVersion, Is.EqualTo(2027));
        Assert.That(rec.Tfm, Is.EqualTo("net10.0-windows8.0"));
        Assert.That(rec.WaveMode, Is.EqualTo("explicit"));
        Assert.That(rec.ShardGranularity, Is.EqualTo("IsolatedDocMethods"));
        Assert.That(rec.SplitThresholdSeconds, Is.EqualTo(DurationWeightedLptSharder.DefaultSplitThresholdSeconds));
        Assert.That(rec.ActiveCap, Is.EqualTo(8));
        Assert.That(rec.MaxConcurrentBoots, Is.EqualTo(8));
        Assert.That(rec.TotalTests, Is.EqualTo(3));
        Assert.That(rec.Passed, Is.EqualTo(3));
        Assert.That(rec.Failed, Is.EqualTo(0));
        Assert.That(rec.Skipped, Is.EqualTo(0));
        Assert.That(rec.ZeroMatches, Is.False);
        Assert.That(rec.SumTestDurationMs, Is.EqualTo(300.0).Within(0.01));
        Assert.That(rec.RamMinBytes, Is.EqualTo(16UL * 1024 * 1024 * 1024));
        Assert.That(rec.RamAvgBytes, Is.EqualTo(16UL * 1024 * 1024 * 1024));
        Assert.That(rec.QueueWaitAvgMs, Is.Not.Null.And.GreaterThanOrEqualTo(0.0));
        Assert.That(rec.Shards.Count, Is.EqualTo(2));
        Assert.That(rec.Shards.All(s => s.Status == "completed"), Is.True);
        Assert.That(rec.Shards.All(s => s.UnexecutedTests.Count == 0), Is.True);
    }

    [Test]
    public async Task RunAsync_ZeroMatch_StillEmitsTelemetryRecordAndSnapshot()
    {
        var clientFactory = new ScriptedPipeClientFactory(_ =>
            throw new InvalidOperationException("No worker should run for 0 matches."));
        using var launcher = new StubWorkerProcessLauncher();
        await using var supervisor = CreateSupervisor(launcher, clientFactory);

        string trxPath = Path.Combine(_tempRoot, "results", "results_2027.trx");
        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _assemblyPath,
            TrxPath = trxPath,
            Filters = new[] { "DoesNotMatchAnything" }
        });

        Assert.That(result.Success, Is.True);
        Assert.That(result.ZeroMatches, Is.True);
        Assert.That(result.ShardCount, Is.EqualTo(0));
        Assert.That(result.TelemetrySnapshotPath, Is.Not.Null.And.EndsWith("telemetry_2027.json"));
        Assert.That(File.Exists(result.TelemetrySnapshotPath!), Is.True);

        IReadOnlyList<RunTelemetryRecord> records = new RunTelemetryStore(_timingDir).ReadRunRecords();
        Assert.That(records.Count, Is.EqualTo(1));
        Assert.That(records[0].ZeroMatches, Is.True);
        Assert.That(records[0].ExitCode, Is.EqualTo(0));
        Assert.That(records[0].Shards.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task RunAsync_MissingAssemblyError_StillEmitsTelemetryRecordAndSnapshot()
    {
        var clientFactory = new ScriptedPipeClientFactory(_ =>
            throw new InvalidOperationException("No worker should run."));
        using var launcher = new StubWorkerProcessLauncher();
        await using var supervisor = CreateSupervisor(launcher, clientFactory);

        string trxPath = Path.Combine(_tempRoot, "results", "results_2027.trx");
        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = Path.Combine(_tempRoot, "missing.dll"),
            TrxPath = trxPath
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.TelemetrySnapshotPath, Is.Not.Null);
        Assert.That(File.Exists(result.TelemetrySnapshotPath!), Is.True);

        IReadOnlyList<RunTelemetryRecord> records = new RunTelemetryStore(_timingDir).ReadRunRecords();
        Assert.That(records.Count, Is.EqualTo(1));
        Assert.That(records[0].ExitCode, Is.EqualTo(2));
        Assert.That(records[0].Error, Does.Contain("not found"));
    }

    [Test]
    public async Task RunAsync_InactivityAndHardTimeouts_EmitTimeoutKindLastCompletedAndUnexecutedTests()
    {
        var clientFactory = new ScriptedPipeClientFactory((request, onCompleted) =>
        {
            bool isAlpha = (request.TestFilters ?? Array.Empty<string>())
                .Any(f => f.Contains("FixtureAlpha", StringComparison.Ordinal));
            if (isAlpha)
            {
                onCompleted?.Invoke(new TestModel
                {
                    FullName = "Ns.FixtureAlpha.AlphaOne",
                    Name = "AlphaOne",
                    Success = true,
                    Time = 50.0
                });
                throw new PipeExecutionTimeoutException(
                    PipeExecutionTimeoutException.InactivityKind,
                    "Ns.FixtureAlpha.AlphaOne",
                    TimeSpan.FromSeconds(600),
                    TimeSpan.FromSeconds(600),
                    processId: 100);
            }

            throw new PipeExecutionTimeoutException(
                PipeExecutionTimeoutException.HardKind,
                PipeExecutionTimeoutException.NoCompletedTestSentinel,
                TimeSpan.FromSeconds(3600),
                TimeSpan.FromSeconds(3600),
                processId: 101);
        });

        using var launcher = new StubWorkerProcessLauncher();
        await using var supervisor = CreateSupervisor(launcher, clientFactory);

        string trxPath = Path.Combine(_tempRoot, "results", "results_2027_net8.0-windows8.0.trx");
        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _assemblyPath,
            TrxPath = trxPath,
            Shards = 2
        });

        Assert.That(result.Success, Is.False);
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.InactivityTimeoutCount, Is.EqualTo(1));
        Assert.That(result.HardTimeoutCount, Is.EqualTo(1));

        IReadOnlyList<RunTelemetryRecord> records = new RunTelemetryStore(_timingDir).ReadRunRecords();
        Assert.That(records.Count, Is.EqualTo(1));
        RunTelemetryRecord rec = records[0];
        Assert.That(rec.InactivityTimeoutCount, Is.EqualTo(1));
        Assert.That(rec.HardTimeoutCount, Is.EqualTo(1));

        ShardTelemetryRecord inactivityShard = rec.Shards.Single(s => s.TimeoutKind == "inactivity");
        Assert.That(inactivityShard.Status, Is.EqualTo("timeout"));
        Assert.That(inactivityShard.LastCompletedTest, Is.EqualTo("Ns.FixtureAlpha.AlphaOne"));
        Assert.That(inactivityShard.UnexecutedTests, Is.EqualTo(new[] { "Ns.FixtureAlpha.AlphaTwo" }));

        ShardTelemetryRecord hardShard = rec.Shards.Single(s => s.TimeoutKind == "hard");
        Assert.That(hardShard.Status, Is.EqualTo("timeout"));
        Assert.That(hardShard.LastCompletedTest, Is.EqualTo(PipeExecutionTimeoutException.NoCompletedTestSentinel));
        Assert.That(hardShard.UnexecutedTests, Is.EqualTo(new[] { "Ns.FixtureBeta.BetaOne" }));
    }

    [Test]
    public async Task RunAsync_PrePipeRetryRecovery_RecordsRetryCountInTelemetry()
    {
        int connectCalls = 0;
        var clientFactory = new ScriptedPipeClientFactory(
            onConnect: worker =>
            {
                if (Interlocked.Increment(ref connectCalls) == 1)
                {
                    throw new PrePipeWorkerExitException(
                        processId: worker.ProcessId,
                        exitCode: -1073740791,
                        pipeName: worker.PipeName,
                        workerId: worker.WorkerId,
                        message: "Simulated pre-pipe crash.");
                }
            },
            onExecute: (request, _) => Task.FromResult(new PipeTestExecutionResult(
                new TestAssemblyModel
                {
                    Name = "Synthetic.TelemetryTests",
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            FullName = "Ns.FixtureBeta",
                            Name = "FixtureBeta",
                            Tests = new List<TestModel>
                            {
                                new() { FullName = "Ns.FixtureBeta.BetaOne", Name = "BetaOne", Success = true, Time = 25.0 }
                            }
                        }
                    }
                },
                Array.Empty<TestModel>(),
                Info: null)));

        var clock = new WatchdogManualTimeProvider(new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero));
        using var launcher = new StubWorkerProcessLauncher();
        await using var supervisor = CreateSupervisor(launcher, clientFactory, timeProvider: clock);

        string trxPath = Path.Combine(_tempRoot, "results", "results_2027.trx");
        Task<OneShotRunResult> runTask = supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2027,
            AssemblyPath = _assemblyPath,
            TrxPath = trxPath,
            Filters = new[] { "FixtureBeta" }
        });

        // Advance ManualTimeProvider past the 2s pre-pipe retry backoff without blocking wall clock.
        for (int i = 0; i < 40 && !runTask.IsCompleted; i++)
        {
            await Task.Delay(25).ConfigureAwait(false);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        OneShotRunResult result = await runTask.ConfigureAwait(false);
        Assert.That(result.Success, Is.True);

        IReadOnlyList<RunTelemetryRecord> records = new RunTelemetryStore(_timingDir).ReadRunRecords();
        Assert.That(records.Count, Is.EqualTo(1));
        Assert.That(records[0].PrePipeRetryCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Program_TelemetryHistoryCap_ParsesCliAndEnv_AndExitsTwoOnInvalid()
    {
        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2027", "--assembly", "a.dll", "--trx", "a.trx", "--telemetry-history-cap", "25" },
                out OneShotRunOptions? cliOpts,
                out string? cliErr),
            Is.True,
            cliErr);
        Assert.That(cliOpts!.TelemetryHistoryCap, Is.EqualTo(25));

        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2027", "--assembly", "a.dll", "--trx", "a.trx" },
                out OneShotRunOptions? envOpts,
                out string? envErr,
                name => name == "SYNTHETIC_WORKER_POOL_TELEMETRY_HISTORY_CAP" ? "12" : null),
            Is.True,
            envErr);
        Assert.That(envOpts!.TelemetryHistoryCap, Is.EqualTo(12));

        foreach (string bad in new[] { "0", "-5", "abc" })
        {
            using var err = new StringWriter();
            using var output = new StringWriter();
            int exitCode = await Program.RunCliAsync(
                new[] { "run", "--version", "2027", "--assembly", "a.dll", "--trx", "a.trx", "--telemetry-history-cap", bad, "--json" },
                stdout: output,
                stderr: err);
            Assert.That(exitCode, Is.EqualTo(2), $"Expected exit code 2 for --telemetry-history-cap {bad}");
        }

        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2027", "--assembly", "a.dll", "--trx", "a.trx" },
                out _,
                out string? badEnvErr,
                name => name == "SYNTHETIC_WORKER_POOL_TELEMETRY_HISTORY_CAP" ? "0" : null),
            Is.False);
        Assert.That(badEnvErr, Does.Contain("SYNTHETIC_WORKER_POOL_TELEMETRY_HISTORY_CAP"));

        // Verify supervisor IPC validation rejects telemetryHistoryCap < 1 with exit code 2.
        var clientFactory = new ScriptedPipeClientFactory(_ =>
            throw new InvalidOperationException("Should not execute."));
        using var launcher = new StubWorkerProcessLauncher();
        await using var supervisor = CreateSupervisor(launcher, clientFactory);

        SupervisorIpcResponse ipcResp = await supervisor.HandleIpcRequestAsync(new SupervisorIpcRequest
        {
            Command = SupervisorIpcCommands.Run,
            Run = new SupervisorRunPayload
            {
                Version = 2027,
                AssemblyPath = _assemblyPath,
                TrxPath = Path.Combine(_tempRoot, "results", "results_2027.trx"),
                TelemetryHistoryCap = 0
            }
        });
        Assert.That(ipcResp.Success, Is.False);
        Assert.That(ipcResp.ExitCode, Is.EqualTo(2));
        Assert.That(ipcResp.Error, Does.Contain("telemetry-history-cap"));
    }

    private WorkerPoolSupervisor CreateSupervisor(
        IWorkerProcessLauncher launcher,
        IPipeTestClientFactory clientFactory,
        ulong memoryBytes = 16UL * 1024 * 1024 * 1024,
        TimeProvider? timeProvider = null)
    {
        return new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = $"Synthetic_TelemetryTest_{Guid.NewGuid():N}",
                MaxActiveWorkers = 8,
                CurrentLatestVersion = 2027,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = _timingDir,
                MemoryProbe = new FixedMemoryProbe(memoryBytes)
            },
            _discovery,
            launcher,
            clientFactory,
            bundleLeaseFactory: _ => NoOpDisposable.Instance,
            timeProvider: timeProvider);
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class FixedMemoryProbe : IMemoryProbe
    {
        private readonly ulong _bytes;
        public FixedMemoryProbe(ulong bytes) => _bytes = bytes;
        public ulong GetAvailablePhysicalBytes() => _bytes;
    }

    private sealed class ScriptedPipeClientFactory : IPipeTestClientFactory
    {
        private readonly Func<TestRequest, Action<TestModel>?, Task<PipeTestExecutionResult>> _onExecute;
        private readonly Action<LaunchedWorkerProcess>? _onConnect;

        public ScriptedPipeClientFactory(Func<TestRequest, Task<PipeTestExecutionResult>> onExecute)
            : this((req, _) => onExecute(req), null)
        {
        }

        public ScriptedPipeClientFactory(
            Func<TestRequest, Action<TestModel>?, Task<PipeTestExecutionResult>> onExecute,
            Action<LaunchedWorkerProcess>? onConnect = null)
        {
            _onExecute = onExecute;
            _onConnect = onConnect;
        }

        public IPipeTestClient CreateClient(LaunchedWorkerProcess worker) =>
            new ScriptedPipeClient(_onExecute, _onConnect);
    }

    private sealed class ScriptedPipeClient : IPipeTestClient
    {
        private readonly Func<TestRequest, Action<TestModel>?, Task<PipeTestExecutionResult>> _onExecute;
        private readonly Action<LaunchedWorkerProcess>? _onConnect;

        public ScriptedPipeClient(
            Func<TestRequest, Action<TestModel>?, Task<PipeTestExecutionResult>> onExecute,
            Action<LaunchedWorkerProcess>? onConnect)
        {
            _onExecute = onExecute;
            _onConnect = onConnect;
        }

        public bool IsConnected => true;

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
            _onConnect?.Invoke(worker);
            return Task.CompletedTask;
        }

        public Task<PipeTestExecutionResult> ExecuteTestsAsync(
            TestRequest request,
            LaunchedWorkerProcess worker,
            TimeSpan inactivityTimeout,
            TimeSpan hardTimeout,
            Action<TestModel>? onTestCompleted = null,
            CancellationToken cancellationToken = default)
        {
            return _onExecute(request, onTestCompleted);
        }

        public void Dispose() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
