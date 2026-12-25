using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using RevitWorkerPool.Sharding;

namespace RevitWorkerPool.Tests;

[TestFixture]
public class RunTelemetryStoreTests
{
    private string _tempDir = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "RevitWorkerPool_RunTelemetryStoreTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    public void AppendRunRecord_WritesJsonlLine_AndRoundTripsAllFields()
    {
        var store = new RunTelemetryStore(_tempDir);
        var timestamp = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
        var record = new RunTelemetryRecord
        {
            RunId = "run-abc",
            TimestampUtc = timestamp,
            RevitVersion = 2027,
            Tfm = "net10.0-windows8.0",
            ShardGranularity = "IsolatedDocMethods",
            SplitThresholdSeconds = 30,
            WaveMode = "hybrid",
            ActiveCap = 8,
            MaxConcurrentBoots = 6,
            ShardCount = 2,
            UnitCount = 4,
            TotalTests = 10,
            Passed = 8,
            Failed = 1,
            Skipped = 1,
            ZeroMatches = false,
            MakespanMs = 15000.0,
            SumTestDurationMs = 22500.0,
            IdleSkewPct = 20.0,
            BootMinMs = 9000.0,
            BootAvgMs = 10000.0,
            BootMaxMs = 11000.0,
            QueueWaitAvgMs = 250.0,
            RamMinBytes = 12_000_000_000UL,
            RamAvgBytes = 14_000_000_000UL,
            PrePipeRetryCount = 1,
            InactivityTimeoutCount = 0,
            HardTimeoutCount = 0,
            ExitCode = 1,
            Shards = new[]
            {
                new ShardTelemetryRecord
                {
                    ShardIndex = 0,
                    WorkerId = "w0",
                    EstimatedMs = 10000.0,
                    ActualMs = 15000.0,
                    TestCount = 5,
                    BootMs = 9000.0,
                    QueueWaitMs = 100.0,
                    Status = "completed",
                    TimeoutKind = null,
                    LastCompletedTest = "Ns.Fixture.TestA",
                    UnexecutedTests = Array.Empty<string>()
                }
            }
        };

        store.AppendRunRecord(record);

        string[] lines = File.ReadAllLines(store.HistoryFilePath);
        Assert.That(lines.Length, Is.EqualTo(1));

        JObject obj = JObject.Parse(lines[0]);
        Assert.That(obj["runId"]?.Value<string>(), Is.EqualTo("run-abc"));
        Assert.That(obj["revitVersion"]?.Value<int>(), Is.EqualTo(2027));
        Assert.That(obj["tfm"]?.Value<string>(), Is.EqualTo("net10.0-windows8.0"));
        Assert.That(obj["waveMode"]?.Value<string>(), Is.EqualTo("hybrid"));
        Assert.That(obj["activeCap"]?.Value<int>(), Is.EqualTo(8));
        Assert.That(obj["maxConcurrentBoots"]?.Value<int>(), Is.EqualTo(6));
        Assert.That(obj["makespanMs"]?.Value<double>(), Is.EqualTo(15000.0));
        Assert.That(obj["sumTestDurationMs"]?.Value<double>(), Is.EqualTo(22500.0));
        Assert.That(obj["idleSkewPct"]?.Value<double>(), Is.EqualTo(20.0));
        Assert.That(obj["prePipeRetryCount"]?.Value<int>(), Is.EqualTo(1));

        IReadOnlyList<RunTelemetryRecord> readBack = store.ReadRunRecords();
        Assert.That(readBack.Count, Is.EqualTo(1));
        Assert.That(readBack[0].RunId, Is.EqualTo("run-abc"));
        Assert.That(readBack[0].Shards.Count, Is.EqualTo(1));
        Assert.That(readBack[0].Shards[0].WorkerId, Is.EqualTo("w0"));
        Assert.That(readBack[0].Shards[0].LastCompletedTest, Is.EqualTo("Ns.Fixture.TestA"));
    }

    [Test]
    public void AppendRunRecord_DefaultCap_PrunesStrictlyToLatest50Records()
    {
        var store = new RunTelemetryStore(_tempDir);
        for (int i = 0; i < 57; i++)
        {
            store.AppendRunRecord(new RunTelemetryRecord
            {
                RunId = $"run-{i}",
                RevitVersion = 2027,
                ExitCode = 0
            });
        }

        string[] lines = File.ReadAllLines(store.HistoryFilePath);
        Assert.That(lines.Length, Is.EqualTo(50));

        IReadOnlyList<RunTelemetryRecord> records = store.ReadRunRecords();
        Assert.That(records.Count, Is.EqualTo(50));
        Assert.That(records[0].RunId, Is.EqualTo("run-7"));
        Assert.That(records[49].RunId, Is.EqualTo("run-56"));
    }

    [Test]
    public void AppendRunRecord_CustomCap_PrunesToRequestedCount_AndRejectsLessThanOne()
    {
        var store = new RunTelemetryStore(_tempDir);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            store.AppendRunRecord(new RunTelemetryRecord { RunId = "bad" }, historyCap: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            store.AppendRunRecord(new RunTelemetryRecord { RunId = "bad" }, historyCap: -3));

        for (int i = 0; i < 6; i++)
        {
            store.AppendRunRecord(new RunTelemetryRecord { RunId = $"c-{i}", RevitVersion = 2026 }, historyCap: 3);
        }

        IReadOnlyList<RunTelemetryRecord> records = store.ReadRunRecords();
        Assert.That(records.Select(r => r.RunId).ToArray(), Is.EqualTo(new[] { "c-3", "c-4", "c-5" }));
    }

    [Test]
    public void AppendRunRecord_WithCorruptAndNonObjectLines_SkipsWithWarningAndPreservesValid()
    {
        var warnings = new List<string>();
        var store = new RunTelemetryStore(_tempDir, warnings.Add);

        string existing = string.Join("\n", new[]
        {
            """{"runId":"valid-1","revitVersion":2027,"exitCode":0}""",
            "{not valid json",
            "",
            "[1,2,3]",
            """{"runId":"valid-2","revitVersion":2027,"exitCode":1}"""
        }) + "\n";
        File.WriteAllText(store.HistoryFilePath, existing);

        store.AppendRunRecord(new RunTelemetryRecord { RunId = "valid-3", RevitVersion = 2027, ExitCode = 0 });

        IReadOnlyList<RunTelemetryRecord> records = store.ReadRunRecords();
        Assert.That(records.Select(r => r.RunId).ToArray(), Is.EqualTo(new[] { "valid-1", "valid-2", "valid-3" }));
        Assert.That(warnings.Any(w => w.Contains("corrupt", StringComparison.OrdinalIgnoreCase)), Is.True);
        Assert.That(warnings.Any(w => w.Contains("non-object", StringComparison.OrdinalIgnoreCase)), Is.True);
    }

    [Test]
    public void AppendRunRecord_WhenNamedMutexAbandoned_TreatsAsAcquiredAndSucceeds()
    {
        var store = new RunTelemetryStore(_tempDir);
        string mutexName = FixtureTimingCache.BuildFileMutexName(
            store.HistoryFilePath,
            RunTelemetryStore.DefaultMutexPrefix);

        var abandonThread = new Thread(() =>
        {
            var mutex = new Mutex(initiallyOwned: false, mutexName);
            mutex.WaitOne();
            // Intentionally exit thread without calling ReleaseMutex() to abandon the mutex.
        });
        abandonThread.Start();
        Assert.That(abandonThread.Join(TimeSpan.FromSeconds(5)), Is.True);

        Assert.DoesNotThrow(() =>
            store.AppendRunRecord(new RunTelemetryRecord { RunId = "after-abandon", RevitVersion = 2027 }));

        IReadOnlyList<RunTelemetryRecord> records = store.ReadRunRecords();
        Assert.That(records.Select(r => r.RunId).ToArray(), Is.EqualTo(new[] { "after-abandon" }));
    }

    [Test]
    public void WriteSnapshot_MultiTfmTrxPaths_WritesDisambiguatedNonClobberingFiles()
    {
        var store = new RunTelemetryStore(_tempDir);
        string net10Trx = Path.Combine(_tempDir, "results_2027_net10.0-windows8.0.trx");
        string net8Trx = Path.Combine(_tempDir, "results_2027_net8.0-windows8.0.trx");
        string singleTrx = Path.Combine(_tempDir, "results_2027.trx");
        string customTrx = Path.Combine(_tempDir, "custom_run.trx");

        var net10Rec = new RunTelemetryRecord { RunId = "r-net10", RevitVersion = 2027, TotalTests = 10 };
        var net8Rec = new RunTelemetryRecord { RunId = "r-net8", RevitVersion = 2027, TotalTests = 8 };
        var singleRec = new RunTelemetryRecord { RunId = "r-single", RevitVersion = 2027, TotalTests = 5 };

        string net10Path = store.WriteSnapshot(net10Rec, net10Trx);
        string net8Path = store.WriteSnapshot(net8Rec, net8Trx);
        string singlePath = store.WriteSnapshot(singleRec, singleTrx);
        (string customPath, string? customTfm) = RunTelemetryStore.ResolveSnapshotPath(2027, customTrx);

        Assert.That(Path.GetFileName(net10Path), Is.EqualTo("telemetry_2027_net10.0-windows8.0.json"));
        Assert.That(Path.GetFileName(net8Path), Is.EqualTo("telemetry_2027_net8.0-windows8.0.json"));
        Assert.That(Path.GetFileName(singlePath), Is.EqualTo("telemetry_2027.json"));
        Assert.That(Path.GetFileName(customPath), Is.EqualTo("telemetry_2027.json"));
        Assert.That(customTfm, Is.Null);

        JObject net10Json = JObject.Parse(File.ReadAllText(net10Path));
        JObject net8Json = JObject.Parse(File.ReadAllText(net8Path));
        Assert.That(net10Json["runId"]?.Value<string>(), Is.EqualTo("r-net10"));
        Assert.That(net10Json["tfm"]?.Value<string>(), Is.EqualTo("net10.0-windows8.0"));
        Assert.That(net8Json["runId"]?.Value<string>(), Is.EqualTo("r-net8"));
        Assert.That(net8Json["tfm"]?.Value<string>(), Is.EqualTo("net8.0-windows8.0"));
    }

    [Test]
    public void ComputeIdleSkewPct_ReturnsExpectedPercentage()
    {
        Assert.That(RunTelemetryStore.ComputeIdleSkewPct(Array.Empty<double>()), Is.EqualTo(0.0));
        Assert.That(RunTelemetryStore.ComputeIdleSkewPct(new[] { 1000.0 }), Is.EqualTo(0.0));
        Assert.That(RunTelemetryStore.ComputeIdleSkewPct(new[] { 1000.0, 1000.0 }), Is.EqualTo(0.0));
        Assert.That(RunTelemetryStore.ComputeIdleSkewPct(new[] { 1000.0, 500.0 }), Is.EqualTo(25.0));
        Assert.That(RunTelemetryStore.ComputeIdleSkewPct(new[] { 1000.0, 0.0 }), Is.EqualTo(50.0));
    }
}
