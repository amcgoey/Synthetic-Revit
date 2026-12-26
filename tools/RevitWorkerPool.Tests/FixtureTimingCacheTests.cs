using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Pipe;
using RevitWorkerPool.Sharding;
using RevitWorkerPool.Supervisor;
using ricaun.NUnit.Models;

namespace RevitWorkerPool.Tests;

[TestFixture]
public class FixtureTimingCacheTests
{
    private string _tempDir = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "RevitWorkerPool_FixtureTimingCacheTests",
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
    public void LoadAndWrite_LegacyV1Cache_LoadsWithoutLossAndUpgradesInPlaceToV2()
    {
        string cachePath = Path.Combine(_tempDir, "fixture_timings_2027.json");
        const string legacyV1Json = """
            {
              "revitVersion": 2027,
              "updatedUtc": "2026-10-01T12:00:00Z",
              "fixtures": {
                "Suite.LegacySlow": {
                  "emaMs": 20000.0,
                  "lastObservedMs": 18000.0,
                  "sampleCount": 4,
                  "lastUpdatedUtc": "2026-10-01T12:00:00Z"
                }
              }
            }
            """;
        File.WriteAllText(cachePath, legacyV1Json);

        var cache = new FixtureTimingCache(_tempDir);
        FixtureTimingCacheDocument loaded = cache.LoadDocument(2027);

        Assert.That(loaded.SchemaVersion, Is.EqualTo(1));
        Assert.That(loaded.RevitVersion, Is.EqualTo(2027));
        Assert.That(loaded.Fixtures, Contains.Key("Suite.LegacySlow"));
        Assert.That(loaded.Fixtures["Suite.LegacySlow"].EmaMs, Is.EqualTo(20_000.0).Within(0.001));
        Assert.That(loaded.Fixtures["Suite.LegacySlow"].SampleCount, Is.EqualTo(4));
        Assert.That(loaded.BootDurationEmaMs, Is.Null);
        Assert.That(loaded.BootSampleCount, Is.EqualTo(0));
        Assert.That(loaded.Methods, Is.Empty);
        Assert.That(loaded.CategoryMediansMs["RevitIsolatedDocTest"], Is.EqualTo(10_000.0));
        Assert.That(loaded.CategoryMediansMs["RevitAdapterTest"], Is.EqualTo(1_000.0));
        Assert.That(loaded.CategoryMediansMs["RevitSmokeTest"], Is.EqualTo(1_000.0));

        // Next write upgrades the same file in place to schemaVersion 2 without losing v1 data.
        cache.RecordObservedDurations(2027, new Dictionary<string, double>
        {
            ["Suite.NewFixture"] = 5_000.0
        });

        JObject onDisk = JObject.Parse(File.ReadAllText(cachePath));
        Assert.That(onDisk["schemaVersion"]?.Value<int>(), Is.EqualTo(2));
        Assert.That(onDisk["revitVersion"]?.Value<int>(), Is.EqualTo(2027));
        Assert.That(onDisk.ContainsKey("bootDurationEmaMs"), Is.True);
        Assert.That(onDisk["bootSampleCount"]?.Value<int>(), Is.EqualTo(0));
        Assert.That(onDisk["categoryMediansMs"]?["RevitIsolatedDocTest"]?.Value<double>(), Is.EqualTo(10_000.0));
        Assert.That(onDisk["categoryMediansMs"]?["RevitAdapterTest"]?.Value<double>(), Is.EqualTo(1_000.0));
        Assert.That(onDisk["categoryMediansMs"]?["RevitSmokeTest"]?.Value<double>(), Is.EqualTo(1_000.0));
        Assert.That(onDisk["methods"]?.Type, Is.EqualTo(JTokenType.Object));
        Assert.That(onDisk["fixtures"]?["Suite.LegacySlow"]?["emaMs"]?.Value<double>(), Is.EqualTo(20_000.0).Within(0.001));
        Assert.That(onDisk["fixtures"]?["Suite.LegacySlow"]?["sampleCount"]?.Value<int>(), Is.EqualTo(4));
        Assert.That(onDisk["fixtures"]?["Suite.NewFixture"]?["emaMs"]?.Value<double>(), Is.EqualTo(5_000.0).Within(0.001));
    }

    [Test]
    public void EmaUpdates_ApplyExpectedAlphas_ForFixturesMethodsAndBootDuration()
    {
        var cache = new FixtureTimingCache(_tempDir);

        // Cold boot prior is 15,000 ms before any observation.
        Assert.That(cache.GetEffectiveBootDurationMs(2027), Is.EqualTo(15_000.0));

        // First observation seeds exact values.
        cache.RecordObservedDurations(2027, new Dictionary<string, double>
        {
            ["Suite.FixA"] = 10_000.0
        });
        cache.RecordObservedMethodDurations(2027, new Dictionary<string, ObservedMethodTiming>
        {
            ["Suite.FixA.M1"] = new(4_000.0, "RevitIsolatedDocTest")
        });
        cache.RecordObservedBootDuration(2027, 12_000.0);

        // Second observation applies fixture alpha 0.6, method alpha 0.6, boot alpha 0.3.
        cache.RecordObservedDurations(2027, new Dictionary<string, double>
        {
            ["Suite.FixA"] = 20_000.0
        });
        cache.RecordObservedMethodDurations(2027, new Dictionary<string, ObservedMethodTiming>
        {
            ["Suite.FixA.M1"] = new(9_000.0, null) // omitted category preserves existing
        });
        cache.RecordObservedBootDuration(2027, 22_000.0);

        FixtureTimingCacheDocument doc = cache.LoadDocument(2027);
        // 0.6 * 20,000 + 0.4 * 10,000 = 16,000
        Assert.That(doc.Fixtures["Suite.FixA"].EmaMs, Is.EqualTo(16_000.0).Within(0.001));
        Assert.That(doc.Fixtures["Suite.FixA"].SampleCount, Is.EqualTo(2));
        // 0.6 * 9,000 + 0.4 * 4,000 = 7,000
        Assert.That(doc.Methods["Suite.FixA.M1"].EmaMs, Is.EqualTo(7_000.0).Within(0.001));
        Assert.That(doc.Methods["Suite.FixA.M1"].SampleCount, Is.EqualTo(2));
        Assert.That(doc.Methods["Suite.FixA.M1"].Category, Is.EqualTo("RevitIsolatedDocTest"));
        // 0.3 * 22,000 + 0.7 * 12,000 = 15,000
        Assert.That(doc.BootDurationEmaMs, Is.EqualTo(15_000.0).Within(0.001));
        Assert.That(doc.BootSampleCount, Is.EqualTo(2));
        Assert.That(cache.GetEffectiveBootDurationMs(2027), Is.EqualTo(15_000.0).Within(0.001));

        // Non-positive or non-finite boot durations are ignored without altering EMA or sample count.
        cache.RecordObservedBootDuration(2027, 0.0);
        cache.RecordObservedBootDuration(2027, -100.0);
        cache.RecordObservedBootDuration(2027, double.NaN);

        FixtureTimingCacheDocument afterInvalidBoot = cache.LoadDocument(2027);
        Assert.That(afterInvalidBoot.BootDurationEmaMs, Is.EqualTo(15_000.0).Within(0.001));
        Assert.That(afterInvalidBoot.BootSampleCount, Is.EqualTo(2));
    }

    [Test]
    public void CategoryMedians_FallBackBelowThreePositiveSamples_ComputeOddAndEvenMedians_AndIsolateByVersion()
    {
        var cache = new FixtureTimingCache(_tempDir);

        // Two positive samples + one zero sample -> only 2 positive -> fallback to conservative priors.
        cache.RecordObservedMethodDurations(2027, new Dictionary<string, ObservedMethodTiming>
        {
            ["Ns.Iso.M1"] = new(12_000.0, "RevitIsolatedDocTest"),
            ["Ns.Iso.M2"] = new(18_000.0, "RevitIsolatedDoc"), // short discovery name normalizes
            ["Ns.Iso.Zero"] = new(0.0, "RevitIsolatedDocTest"), // ignored in median count
            ["Ns.Adp.M1"] = new(500.0, "RevitAdapterTest"),
            ["Ns.Adp.M2"] = new(700.0, "RevitAdapter")
        });

        IReadOnlyDictionary<string, double> belowThreshold = cache.GetCategoryMediansMs(2027);
        Assert.That(belowThreshold["RevitIsolatedDocTest"], Is.EqualTo(10_000.0));
        Assert.That(belowThreshold["RevitAdapterTest"], Is.EqualTo(1_000.0));
        Assert.That(belowThreshold["RevitSmokeTest"], Is.EqualTo(1_000.0));

        // Third positive sample triggers odd median; 4th adapter sample triggers even median.
        cache.RecordObservedMethodDurations(2027, new Dictionary<string, ObservedMethodTiming>
        {
            ["Ns.Iso.M3"] = new(30_000.0, "RevitIsolatedDocTest"),
            ["Ns.Adp.M3"] = new(900.0, "RevitAdapterTest"),
            ["Ns.Adp.M4"] = new(2_100.0, "RevitAdapterTest"),
            ["Ns.Smk.M1"] = new(300.0, "RevitSmokeTest"),
            ["Ns.Smk.M2"] = new(400.0, "RevitSmoke"),
            ["Ns.Smk.M3"] = new(800.0, "RevitSmokeTestAttribute")
        });

        IReadOnlyDictionary<string, double> computed2027 = cache.GetCategoryMediansMs(2027);
        // [12000, 18000, 30000] -> 18000
        Assert.That(computed2027["RevitIsolatedDocTest"], Is.EqualTo(18_000.0).Within(0.001));
        // [500, 700, 900, 2100] -> (700 + 900) / 2 = 800
        Assert.That(computed2027["RevitAdapterTest"], Is.EqualTo(800.0).Within(0.001));
        // [300, 400, 800] -> 400
        Assert.That(computed2027["RevitSmokeTest"], Is.EqualTo(400.0).Within(0.001));

        // Another Revit version remains isolated on conservative priors.
        IReadOnlyDictionary<string, double> priors2026 = cache.GetCategoryMediansMs(2026);
        Assert.That(priors2026["RevitIsolatedDocTest"], Is.EqualTo(10_000.0));
        Assert.That(priors2026["RevitAdapterTest"], Is.EqualTo(1_000.0));
        Assert.That(priors2026["RevitSmokeTest"], Is.EqualTo(1_000.0));
    }

    [Test]
    public void CorruptCacheJson_FallsBackSafelyToPriors_AndRecoversOnNextWrite()
    {
        string cachePath = Path.Combine(_tempDir, "fixture_timings_2027.json");
        File.WriteAllText(cachePath, "{ \"schemaVersion\": 2, \"fixtures\": { BROKEN ");

        var diagnostics = new List<string>();
        var cache = new FixtureTimingCache(_tempDir, diagnosticLogger: diagnostics.Add);

        FixtureTimingCacheDocument doc = cache.LoadDocument(2027);
        Assert.That(doc.SchemaVersion, Is.EqualTo(2));
        Assert.That(doc.Fixtures, Is.Empty);
        Assert.That(doc.Methods, Is.Empty);
        Assert.That(doc.BootDurationEmaMs, Is.Null);
        Assert.That(doc.BootSampleCount, Is.EqualTo(0));
        Assert.That(doc.CategoryMediansMs["RevitIsolatedDocTest"], Is.EqualTo(10_000.0));
        Assert.That(doc.CategoryMediansMs["RevitAdapterTest"], Is.EqualTo(1_000.0));
        Assert.That(doc.CategoryMediansMs["RevitSmokeTest"], Is.EqualTo(1_000.0));
        Assert.That(cache.GetEffectiveBootDurationMs(2027), Is.EqualTo(15_000.0));
        Assert.That(diagnostics, Has.Some.Contains("malformed timing cache"));

        cache.RecordObservedDurations(2027, new Dictionary<string, double>
        {
            ["Suite.Recovered"] = 4_200.0
        });

        FixtureTimingCacheDocument recovered = cache.LoadDocument(2027);
        Assert.That(recovered.Fixtures["Suite.Recovered"].EmaMs, Is.EqualTo(4_200.0).Within(0.001));
    }

    [Test]
    public void UpdateFromShardObservations_GuardsSplitFixtureEmaOnPartialFailure_WhileUpdatingCompletedMethodsAndHealthyFixtures()
    {
        var cache = new FixtureTimingCache(_tempDir);

        // Seed previous EMAs so we can verify poisoned fixtures remain untouched.
        cache.RecordObservedDurations(2027, new Dictionary<string, double>
        {
            ["Suite.SplitIso"] = 50_000.0,
            ["Suite.HealthyFix"] = 10_000.0
        });

        var splitFixtureShard0 = new DiscoveredFixtureTests(
            "Suite.SplitIso",
            new[] { "Suite.SplitIso.PartA" },
            TotalMethodsInFixture: 2);
        var healthyFixture = new DiscoveredFixtureTests(
            "Suite.HealthyFix",
            new[] { "Suite.HealthyFix.Run" },
            TotalMethodsInFixture: 1);
        var splitFixtureShard1 = new DiscoveredFixtureTests(
            "Suite.SplitIso",
            new[] { "Suite.SplitIso.PartB", "Suite.SplitIso.PartC" },
            TotalMethodsInFixture: 3);

        var methodCategories = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Suite.SplitIso.PartA"] = "RevitIsolatedDocTest",
            ["Suite.SplitIso.PartB"] = "RevitIsolatedDocTest",
            ["Suite.SplitIso.PartC"] = "RevitIsolatedDocTest",
            ["Suite.HealthyFix.Run"] = "RevitAdapterTest"
        };

        var shard0Model = new TestAssemblyModel
        {
            Success = true,
            Tests = new List<TestTypeModel>
            {
                new()
                {
                    FullName = "Suite.SplitIso",
                    Tests = new List<TestModel>
                    {
                        new() { Name = "PartA", FullName = "Suite.SplitIso.PartA.PartA", Success = true, Time = 8_000.0 }
                    }
                },
                new()
                {
                    FullName = "Suite.HealthyFix",
                    Tests = new List<TestModel>
                    {
                        new() { Name = "Run", FullName = "Suite.HealthyFix.Run.Run", Success = true, Time = 5_000.0 },
                        new() { Name = "Skipped", FullName = "Suite.HealthyFix.Skipped.Skipped", Skipped = true, Time = 0.0 }
                    }
                }
            }
        };

        // Shard 1 timed out after streaming PartB (PartC never completed).
        var shard1StreamedBeforeTimeout = new List<TestModel>
        {
            new() { Name = "PartB", FullName = "Suite.SplitIso.PartB.PartB", Success = true, Time = 6_000.0 }
        };

        FixtureTimingCacheDocument updated = cache.UpdateFromShardObservations(
            2027,
            new[]
            {
                new ShardTimingObservation(
                    ShardFixtures: new[] { splitFixtureShard0, healthyFixture },
                    Succeeded: true,
                    AssemblyModel: shard0Model,
                    StreamedTests: null,
                    MethodCategories: methodCategories,
                    BootDuration: TimeSpan.FromMilliseconds(10_000.0)),
                new ShardTimingObservation(
                    ShardFixtures: new[] { splitFixtureShard1 },
                    Succeeded: false,
                    AssemblyModel: null,
                    StreamedTests: shard1StreamedBeforeTimeout,
                    MethodCategories: methodCategories,
                    BootDuration: TimeSpan.FromMilliseconds(20_000.0))
            });

        // SplitIso was present in failed shard 1 -> its fixture EMA MUST remain 50,000.0 (not poisoned!).
        Assert.That(updated.Fixtures["Suite.SplitIso"].EmaMs, Is.EqualTo(50_000.0).Within(0.001));
        Assert.That(updated.Fixtures["Suite.SplitIso"].SampleCount, Is.EqualTo(1));

        // HealthyFix appeared only in succeeded shard 0 -> EMA updated: 0.6 * 5000 + 0.4 * 10000 = 7000.
        Assert.That(updated.Fixtures["Suite.HealthyFix"].EmaMs, Is.EqualTo(7_000.0).Within(0.001));
        Assert.That(updated.Fixtures["Suite.HealthyFix"].SampleCount, Is.EqualTo(2));

        // Completed non-aborted methods (PartA, PartB, Run) updated; skipped/unexecuted methods absent.
        Assert.That(updated.Methods["Suite.SplitIso.PartA"].EmaMs, Is.EqualTo(8_000.0).Within(0.001));
        Assert.That(updated.Methods["Suite.SplitIso.PartA"].Category, Is.EqualTo("RevitIsolatedDocTest"));
        Assert.That(updated.Methods["Suite.SplitIso.PartB"].EmaMs, Is.EqualTo(6_000.0).Within(0.001));
        Assert.That(updated.Methods.ContainsKey("Suite.SplitIso.PartC"), Is.False);
        Assert.That(updated.Methods["Suite.HealthyFix.Run"].EmaMs, Is.EqualTo(5_000.0).Within(0.001));
        Assert.That(updated.Methods.ContainsKey("Suite.HealthyFix.Skipped"), Is.False);

        // Post-gate boot durations from both shards updated with alpha 0.3: seed 10,000, then 0.3*20000 + 0.7*10000 = 13,000.
        Assert.That(updated.BootDurationEmaMs, Is.EqualTo(13_000.0).Within(0.001));
        Assert.That(updated.BootSampleCount, Is.EqualTo(2));
    }

    [Test]
    public void FileMutexAndAtomicWriteHelpers_AreReusable_AndTreatAbandonedMutexAsAcquired()
    {
        string historyPath = Path.Combine(_tempDir, "telemetry_runs.jsonl");
        const string customPrefix = @"Local\Synthetic_TelemetryRuns_";
        string mutexName = FixtureTimingCache.BuildFileMutexName(historyPath, customPrefix);
        Assert.That(mutexName, Does.StartWith(customPrefix));

        // Spawn a thread that acquires the mutex and exits without releasing it, abandoning it.
        var abandoned = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            using var m = new Mutex(initiallyOwned: false, mutexName);
            Assert.That(m.WaitOne(5_000), Is.True);
            abandoned.Set();
            // Intentionally exit thread without ReleaseMutex().
        });
        thread.Start();
        Assert.That(abandoned.Wait(5_000), Is.True);
        Assert.That(thread.Join(5_000), Is.True);

        // Reusable helper must treat AbandonedMutexException as acquired and atomically write UTF-8 text.
        string written = FixtureTimingCache.WithFileMutex(
            historyPath,
            () =>
            {
                const string line = "{\"runId\":\"r1\"}\n";
                FixtureTimingCache.WriteTextAtomicallyUnlocked(historyPath, line);
                return File.ReadAllText(historyPath);
            },
            customPrefix);

        Assert.That(written, Is.EqualTo("{\"runId\":\"r1\"}\n"));
        Assert.That(Directory.GetFiles(_tempDir, "*.tmp"), Is.Empty);

        // Same AbandonedMutexException recovery on FixtureTimingCache writes.
        string cachePath = Path.Combine(_tempDir, "fixture_timings_2027.json");
        string cacheMutexName = FixtureTimingCache.BuildFileMutexName(cachePath);
        var cacheAbandoned = new ManualResetEventSlim(false);
        var cacheThread = new Thread(() =>
        {
            using var m = new Mutex(initiallyOwned: false, cacheMutexName);
            Assert.That(m.WaitOne(5_000), Is.True);
            cacheAbandoned.Set();
        });
        cacheThread.Start();
        Assert.That(cacheAbandoned.Wait(5_000), Is.True);
        Assert.That(cacheThread.Join(5_000), Is.True);

        var cache = new FixtureTimingCache(_tempDir);
        cache.RecordObservedDurations(2027, new Dictionary<string, double>
        {
            ["Suite.AfterAbandon"] = 3_000.0
        });
        Assert.That(cache.LoadFixtureDurations(2027)["Suite.AfterAbandon"], Is.EqualTo(3_000.0).Within(0.001));
    }

    [Test]
    public async Task WorkerPoolSupervisor_UpdatesV2MethodAndBootEmas_AndGuardsTimedOutFixtureEma()
    {
        string revit2026Dir = Path.Combine(_tempDir, "Autodesk", "Revit 2026");
        Directory.CreateDirectory(revit2026Dir);
        File.WriteAllText(Path.Combine(revit2026Dir, "Revit.exe"), string.Empty);

        var discovery = new RevitInstallationDiscovery(
            () => new[] { Path.Combine(_tempDir, "Autodesk") },
            () => Array.Empty<UninstallRegistryEntry>());

        string asmDir = Path.Combine(_tempDir, "Asm");
        Directory.CreateDirectory(asmDir);
        string assemblyPath = TestAssemblyCompiler.CompileToFile(
            Path.Combine(asmDir, "Synthetic.RevitTests.2026.dll"),
            "Synthetic.RevitTests.2026",
            """
            using NUnit.Framework;

            namespace TimingSuite
            {
                [TestFixture]
                public class HealthyFix
                {
                    [Test]
                    public void Ok() { }
                }

                [TestFixture]
                public class TimeoutFix
                {
                    [Test]
                    public void CompletedBeforeTimeout() { }

                    [Test]
                    public void Hangs() { }
                }
            }
            """);

        string timingDir = Path.Combine(_tempDir, "TimingCache");
        var seedCache = new FixtureTimingCache(timingDir);
        seedCache.RecordObservedDurations(2026, new Dictionary<string, double>
        {
            ["TimingSuite.TimeoutFix"] = 25_000.0
        });

        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = async (req, emitTest, ct) =>
            {
                string[] filters = req.TestFilters ?? Array.Empty<string>();
                if (filters.Any(f => f.Contains("HealthyFix", StringComparison.Ordinal)))
                {
                    var ok = new TestModel
                    {
                        Name = "Ok",
                        FullName = "TimingSuite.HealthyFix.Ok.Ok",
                        Success = true,
                        Time = 4_000.0
                    };
                    emitTest(ok);
                    return new TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "Synthetic.RevitTests.2026",
                        Success = true,
                        Tests = new List<TestTypeModel>
                        {
                            new()
                            {
                                Name = "HealthyFix",
                                FullName = "TimingSuite.HealthyFix",
                                Success = true,
                                Tests = new List<TestModel> { ok }
                            }
                        }
                    };
                }

                // TimeoutFix shard completes one method, then hangs until inactivity watchdog fires.
                var completed = new TestModel
                {
                    Name = "CompletedBeforeTimeout",
                    FullName = "TimingSuite.TimeoutFix.CompletedBeforeTimeout.CompletedBeforeTimeout",
                    Success = true,
                    Time = 1_500.0
                };
                emitTest(completed);
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                return new TestAssemblyModel { FileName = req.TestPathFile ?? string.Empty, Name = "Asm", Success = false };
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = $"Synthetic_TimingV2_{Guid.NewGuid():N}",
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = timingDir
            },
            discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = assemblyPath,
            TrxPath = Path.Combine(_tempDir, "out", "timing_v2.trx"),
            Shards = 2,
            BootTimeout = TimeSpan.FromSeconds(10),
            InactivityTimeout = TimeSpan.FromMilliseconds(250),
            ExecutionTimeout = TimeSpan.FromSeconds(10)
        });

        Assert.That(result.ExitCode, Is.EqualTo(2));

        FixtureTimingCacheDocument doc = new FixtureTimingCache(timingDir).LoadDocument(2026);
        Assert.That(doc.SchemaVersion, Is.EqualTo(2));
        Assert.That(doc.BootSampleCount, Is.EqualTo(2));
        Assert.That(doc.BootDurationEmaMs, Is.Not.Null.And.GreaterThan(0.0));

        // HealthyFix succeeded -> fixture & method updated.
        Assert.That(doc.Fixtures["TimingSuite.HealthyFix"].EmaMs, Is.EqualTo(4_000.0).Within(0.001));
        Assert.That(doc.Methods["TimingSuite.HealthyFix.Ok"].EmaMs, Is.EqualTo(4_000.0).Within(0.001));

        // TimeoutFix timed out -> fixture EMA remains 25,000.0 (not poisoned!), while completed method updates.
        Assert.That(doc.Fixtures["TimingSuite.TimeoutFix"].EmaMs, Is.EqualTo(25_000.0).Within(0.001));
        Assert.That(doc.Fixtures["TimingSuite.TimeoutFix"].SampleCount, Is.EqualTo(1));
        Assert.That(doc.Methods["TimingSuite.TimeoutFix.CompletedBeforeTimeout"].EmaMs, Is.EqualTo(1_500.0).Within(0.001));
        Assert.That(doc.Methods.ContainsKey("TimingSuite.TimeoutFix.Hangs"), Is.False);

        await supervisor.DrainAsync();
    }

    [Test]
    public void LoadCrossVersionMethodDurations_PrefersClosestSiblingVersionAndIgnoresTargetAndNonPositive()
    {
        string timingDir = Path.Combine(_tempDir, "CrossVerCache");
        var cache = new FixtureTimingCache(timingDir);

        cache.RecordObservedMethodDurations(2024, new Dictionary<string, ObservedMethodTiming>
        {
            ["Suite.Fix.Shared"] = new(4_000.0, FixtureTimingCache.IsolatedDocCategoryKey),
            ["Suite.Fix.Only2024"] = new(7_500.0, FixtureTimingCache.AdapterCategoryKey),
            ["Suite.Fix.Zero2024"] = new(0.0, FixtureTimingCache.SmokeCategoryKey)
        });
        cache.RecordObservedMethodDurations(2025, new Dictionary<string, ObservedMethodTiming>
        {
            ["Suite.Fix.Shared"] = new(5_500.0, FixtureTimingCache.IsolatedDocCategoryKey)
        });
        cache.RecordObservedMethodDurations(2027, new Dictionary<string, ObservedMethodTiming>
        {
            ["Suite.Fix.Shared"] = new(9_900.0, FixtureTimingCache.IsolatedDocCategoryKey),
            ["Suite.Fix.TargetOnly"] = new(3_300.0, FixtureTimingCache.SmokeCategoryKey)
        });

        IReadOnlyDictionary<string, double> crossFor2026 = cache.LoadCrossVersionMethodDurations(2026);
        Assert.That(crossFor2026["Suite.Fix.Shared"], Is.EqualTo(9_900.0).Within(0.001),
            "Tie between 2025 (dist 1) and 2027 (dist 1) should deterministically prefer newer version 2027.");
        Assert.That(crossFor2026["Suite.Fix.Only2024"], Is.EqualTo(7_500.0).Within(0.001));
        Assert.That(crossFor2026.ContainsKey("Suite.Fix.Zero2024"), Is.False);
        Assert.That(crossFor2026.ContainsKey("Suite.Fix.TargetOnly"), Is.True);

        IReadOnlyDictionary<string, double> crossFor2027 = cache.LoadCrossVersionMethodDurations(2027);
        Assert.That(crossFor2027.ContainsKey("Suite.Fix.TargetOnly"), Is.False,
            "Target version must be excluded from cross-version lookup.");
        Assert.That(crossFor2027["Suite.Fix.Shared"], Is.EqualTo(5_500.0).Within(0.001));

        ShardTimingPriors priors = cache.BuildTimingPriors(2027);
        Assert.That(priors.TargetMethodDurationsMs!["Suite.Fix.TargetOnly"], Is.EqualTo(3_300.0).Within(0.001));
        Assert.That(priors.CrossVersionMethodDurationsMs!["Suite.Fix.Shared"], Is.EqualTo(5_500.0).Within(0.001));
        Assert.That(priors.CrossVersionMethodDurationsMs["Suite.Fix.Only2024"], Is.EqualTo(7_500.0).Within(0.001));
    }

    [Test]
    public async Task WorkerPoolSupervisor_WiresMethodCategoriesIntoFixtureTimingCache_AndUpdatesCategoryMedians()
    {
        string revit2026Dir = Path.Combine(_tempDir, "Autodesk2", "Revit 2026");
        Directory.CreateDirectory(revit2026Dir);
        File.WriteAllText(Path.Combine(revit2026Dir, "Revit.exe"), string.Empty);

        var discovery = new RevitInstallationDiscovery(
            () => new[] { Path.Combine(_tempDir, "Autodesk2") },
            () => Array.Empty<UninstallRegistryEntry>());

        string assemblyPath = TestAssemblyCompiler.CompileToFile(
            Path.Combine(_tempDir, "CatWire", "Synthetic.RevitTests.2026.dll"),
            "Synthetic.RevitTests.2026",
            """
            using System;
            using NUnit.Framework;

            namespace SyntheticTests
            {
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
                public sealed class RevitIsolatedDocTestAttribute : CategoryAttribute
                {
                    public RevitIsolatedDocTestAttribute() : base("RevitIsolatedDoc") { }
                }
            }

            namespace CatWireSuite
            {
                using SyntheticTests;

                [TestFixture, RevitIsolatedDocTest]
                public class IsoFix
                {
                    [Test] public void M1() { }
                    [Test] public void M2() { }
                    [Test] public void M3() { }
                }
            }
            """);

        string timingDir = Path.Combine(_tempDir, "CatWireCache");
        using var launcher = new StubWorkerProcessLauncher((server, _) =>
        {
            server.InitialIsBusy = false;
            server.ExecutionHandler = (req, emitTest, _) =>
            {
                var tests = new List<TestModel>();
                foreach (string filter in req.TestFilters ?? Array.Empty<string>())
                {
                    string method = filter.TrimEnd('*', '.').Split('.').Last();
                    double ms = method switch
                    {
                        "M1" => 12_000.0,
                        "M2" => 18_000.0,
                        _ => 24_000.0
                    };
                    var t = new TestModel
                    {
                        Name = method,
                        FullName = $"CatWireSuite.IsoFix.{method}.{method}",
                        Success = true,
                        Time = ms
                    };
                    emitTest(t);
                    tests.Add(t);
                }

                return Task.FromResult(new TestAssemblyModel
                {
                    FileName = req.TestPathFile ?? string.Empty,
                    Name = "Synthetic.RevitTests.2026",
                    Success = true,
                    Tests = new List<TestTypeModel>
                    {
                        new()
                        {
                            Name = "IsoFix",
                            FullName = "CatWireSuite.IsoFix",
                            Success = true,
                            Tests = tests
                        }
                    }
                });
            };
        });

        await using var supervisor = new WorkerPoolSupervisor(
            new SupervisorOptions
            {
                PipeName = $"Synthetic_CatWire_{Guid.NewGuid():N}",
                CurrentLatestVersion = 2026,
                IdleTimeout = TimeSpan.FromMinutes(25),
                TimingCacheDirectory = timingDir
            },
            discovery,
            launcher,
            new RevitPipeTestClientFactory(),
            bundleLeaseFactory: _ => new NoOpDisposable());

        OneShotRunResult result = await supervisor.RunAsync(new OneShotRunOptions
        {
            RevitVersion = 2026,
            AssemblyPath = assemblyPath,
            TrxPath = Path.Combine(_tempDir, "out", "cat_wire.trx"),
            BootTimeout = TimeSpan.FromSeconds(10),
            ExecutionTimeout = TimeSpan.FromSeconds(10)
        });

        Assert.That(result.Success, Is.True);
        Assert.That(result.ShardCount, Is.EqualTo(3), "IsolatedDocMethods should split 3 methods across 3 workers.");

        FixtureTimingCacheDocument doc = new FixtureTimingCache(timingDir).LoadDocument(2026);
        Assert.That(doc.Methods["CatWireSuite.IsoFix.M1"].Category, Is.EqualTo(FixtureTimingCache.IsolatedDocCategoryKey));
        Assert.That(doc.Methods["CatWireSuite.IsoFix.M2"].Category, Is.EqualTo(FixtureTimingCache.IsolatedDocCategoryKey));
        Assert.That(doc.Methods["CatWireSuite.IsoFix.M3"].Category, Is.EqualTo(FixtureTimingCache.IsolatedDocCategoryKey));
        Assert.That(doc.CategoryMediansMs[FixtureTimingCache.IsolatedDocCategoryKey], Is.EqualTo(18_000.0).Within(0.001));

        await supervisor.DrainAsync();
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
