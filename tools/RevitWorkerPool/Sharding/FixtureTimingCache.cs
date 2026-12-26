using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using RevitWorkerPool.Discovery;
using ricaun.NUnit.Models;

namespace RevitWorkerPool.Sharding;

/// <summary>
/// Persists rolling per-fixture test execution durations (in milliseconds) per Revit version
/// to <c>%LOCALAPPDATA%\Synthetic\WorkerPool\fixture_timings_&lt;Year&gt;.json</c> using
/// Exponential Moving Average (EMA) updates and atomic temp-file replacement.
/// </summary>
public sealed class FixtureTimingCache
{
    public const int CurrentSchemaVersion = 2;
    public const double DefaultEmaAlpha = 0.6;
    public const double DefaultMethodEmaAlpha = 0.6;
    public const double DefaultBootEmaAlpha = 0.3;
    public const double DefaultBootDurationPriorMs = 15_000.0;
    public const int MinCategoryMedianSamples = 3;

    public const string IsolatedDocCategoryKey = "RevitIsolatedDocTest";
    public const string AdapterCategoryKey = "RevitAdapterTest";
    public const string SmokeCategoryKey = "RevitSmokeTest";

    public const double IsolatedDocFallbackPriorMs = 10_000.0;
    public const double AdapterFallbackPriorMs = 1_000.0;
    public const double SmokeFallbackPriorMs = 1_000.0;

    public const string DefaultMutexPrefix = @"Local\Synthetic_FixtureTimingCache_";

    private const int MutexTimeoutMs = 15000;
    private const int IoRetryCount = 5;

    private static readonly string[] CanonicalCategoryKeys =
    {
        IsolatedDocCategoryKey,
        AdapterCategoryKey,
        SmokeCategoryKey
    };

    private readonly double _emaAlpha;
    private readonly double _methodEmaAlpha;
    private readonly double _bootEmaAlpha;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string>? _diagnosticLogger;

    public FixtureTimingCache(
        string? cacheRootDirectory = null,
        double emaAlpha = DefaultEmaAlpha,
        Action<string>? diagnosticLogger = null,
        double methodEmaAlpha = DefaultMethodEmaAlpha,
        double bootEmaAlpha = DefaultBootEmaAlpha,
        TimeProvider? timeProvider = null)
    {
        if (!double.IsFinite(emaAlpha) || emaAlpha <= 0.0 || emaAlpha > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(emaAlpha),
                emaAlpha,
                "EMA alpha must be finite and within (0.0, 1.0].");
        }

        if (!double.IsFinite(methodEmaAlpha) || methodEmaAlpha <= 0.0 || methodEmaAlpha > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(methodEmaAlpha),
                methodEmaAlpha,
                "Method EMA alpha must be finite and within (0.0, 1.0].");
        }

        if (!double.IsFinite(bootEmaAlpha) || bootEmaAlpha <= 0.0 || bootEmaAlpha > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bootEmaAlpha),
                bootEmaAlpha,
                "Boot EMA alpha must be finite and within (0.0, 1.0].");
        }

        CacheRootDirectory = ResolveRootDirectory(cacheRootDirectory);
        _emaAlpha = emaAlpha;
        _methodEmaAlpha = methodEmaAlpha;
        _bootEmaAlpha = bootEmaAlpha;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _diagnosticLogger = diagnosticLogger;
    }

    public string CacheRootDirectory { get; }

    public string GetCacheFilePath(int revitVersion)
    {
        return Path.Combine(CacheRootDirectory, $"fixture_timings_{revitVersion}.json");
    }

    /// <summary>
    /// Loads historical per-fixture durations (ms) for <paramref name="revitVersion"/>.
    /// Returns an empty dictionary when no cache exists yet or the cache file cannot be parsed.
    /// </summary>
    public IReadOnlyDictionary<string, double> LoadFixtureDurations(int revitVersion)
    {
        string filePath = GetCacheFilePath(revitVersion);
        return WithFileMutex(filePath, () =>
        {
            FixtureTimingCacheDocument doc = ReadDocumentUnlocked(filePath, revitVersion);
            var result = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach ((string fixtureName, FixtureTimingEntry? entry) in doc.Fixtures)
            {
                if (string.IsNullOrWhiteSpace(fixtureName) || entry is null)
                {
                    continue;
                }

                if (double.IsFinite(entry.EmaMs) && entry.EmaMs >= 0.0)
                {
                    result[fixtureName] = entry.EmaMs;
                }
            }

            return (IReadOnlyDictionary<string, double>)result;
        });
    }

    /// <summary>
    /// Loads the full structured cache snapshot for <paramref name="revitVersion"/>.
    /// </summary>
    public FixtureTimingCacheDocument LoadDocument(int revitVersion)
    {
        string filePath = GetCacheFilePath(revitVersion);
        return WithFileMutex(filePath, () => ReadDocumentUnlocked(filePath, revitVersion));
    }

    /// <summary>
    /// Returns the empirical post-gate worker boot duration EMA (ms) for <paramref name="revitVersion"/>,
    /// falling back to <see cref="DefaultBootDurationPriorMs"/> when no positive sample has been recorded.
    /// </summary>
    public double GetEffectiveBootDurationMs(int revitVersion)
    {
        FixtureTimingCacheDocument doc = LoadDocument(revitVersion);
        return doc.BootDurationEmaMs is double bootMs &&
               double.IsFinite(bootMs) &&
               bootMs > 0.0
            ? bootMs
            : DefaultBootDurationPriorMs;
    }

    /// <summary>
    /// Returns the derived per-category medians (ms) for <paramref name="revitVersion"/>,
    /// falling back to conservative priors when fewer than <see cref="MinCategoryMedianSamples"/>
    /// positive method samples exist for a category.
    /// </summary>
    public IReadOnlyDictionary<string, double> GetCategoryMediansMs(int revitVersion)
    {
        FixtureTimingCacheDocument doc = LoadDocument(revitVersion);
        return doc.CategoryMediansMs;
    }

    /// <summary>
    /// Loads same-test (per-method) positive EMAs from sibling Revit version caches, ordering
    /// versions by proximity to <paramref name="targetRevitVersion"/> (ties prefer the newer version).
    /// </summary>
    public IReadOnlyDictionary<string, double> LoadCrossVersionMethodDurations(int targetRevitVersion)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (!Directory.Exists(CacheRootDirectory))
        {
            return result;
        }

        var siblingVersions = new List<int>();
        foreach (string filePath in Directory.EnumerateFiles(CacheRootDirectory, "fixture_timings_*.json"))
        {
            string stem = Path.GetFileNameWithoutExtension(filePath);
            const string prefix = "fixture_timings_";
            if (!stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (int.TryParse(
                    stem[prefix.Length..],
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out int version) &&
                version != targetRevitVersion)
            {
                siblingVersions.Add(version);
            }
        }

        siblingVersions.Sort((a, b) =>
        {
            int distCmp = Math.Abs(a - targetRevitVersion).CompareTo(Math.Abs(b - targetRevitVersion));
            return distCmp != 0 ? distCmp : b.CompareTo(a);
        });

        foreach (int version in siblingVersions)
        {
            FixtureTimingCacheDocument doc = LoadDocument(version);
            foreach ((string methodName, MethodTimingEntry? entry) in doc.Methods)
            {
                if (string.IsNullOrWhiteSpace(methodName) ||
                    entry is null ||
                    entry.SampleCount < 1 ||
                    !double.IsFinite(entry.EmaMs) ||
                    entry.EmaMs <= 0.0)
                {
                    continue;
                }

                result.TryAdd(methodName, entry.EmaMs);
            }
        }

        return result;
    }

    /// <summary>
    /// Builds consolidated <see cref="ShardTimingPriors"/> for <paramref name="targetRevitVersion"/>,
    /// including target fixtures, target methods, cross-version same-test EMAs, and category medians.
    /// </summary>
    public ShardTimingPriors BuildTimingPriors(int targetRevitVersion)
    {
        FixtureTimingCacheDocument targetDoc = LoadDocument(targetRevitVersion);

        var targetFixtures = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach ((string fixtureName, FixtureTimingEntry? entry) in targetDoc.Fixtures)
        {
            if (!string.IsNullOrWhiteSpace(fixtureName) &&
                entry is not null &&
                double.IsFinite(entry.EmaMs) &&
                entry.EmaMs >= 0.0)
            {
                targetFixtures[fixtureName] = entry.EmaMs;
            }
        }

        var targetMethods = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach ((string methodName, MethodTimingEntry? entry) in targetDoc.Methods)
        {
            if (!string.IsNullOrWhiteSpace(methodName) &&
                entry is not null &&
                entry.SampleCount >= 1 &&
                double.IsFinite(entry.EmaMs) &&
                entry.EmaMs > 0.0)
            {
                targetMethods[methodName] = entry.EmaMs;
            }
        }

        IReadOnlyDictionary<string, double> crossVersionMethods =
            LoadCrossVersionMethodDurations(targetRevitVersion);

        return new ShardTimingPriors(
            TargetFixtureDurationsMs: targetFixtures,
            TargetMethodDurationsMs: targetMethods,
            CrossVersionMethodDurationsMs: crossVersionMethods,
            TargetCategoryMediansMs: targetDoc.CategoryMediansMs,
            BootDurationMs: targetDoc.BootDurationEmaMs);
    }

    /// <summary>
    /// Updates cached fixture durations using EMA (<c>alpha * observed + (1 - alpha) * previous</c>,
    /// or <c>observed</c> on first observation) and atomically persists the updated cache file.
    /// </summary>
    public IReadOnlyDictionary<string, double> RecordObservedDurations(
        int revitVersion,
        IReadOnlyDictionary<string, double> observedFixtureDurationsMs)
    {
        ArgumentNullException.ThrowIfNull(observedFixtureDurationsMs);

        string filePath = GetCacheFilePath(revitVersion);
        return WithFileMutex(filePath, () =>
        {
            FixtureTimingCacheDocument doc = ReadDocumentUnlocked(filePath, revitVersion);
            bool anyUpdated = ApplyTelemetryUpdateUnlocked(
                doc,
                observedFixtureDurationsMs,
                observedMethodDurations: null,
                observedBootDurationsMs: null);

            if (anyUpdated)
            {
                doc.SchemaVersion = CurrentSchemaVersion;
                doc.RevitVersion = revitVersion;
                doc.UpdatedUtc = _timeProvider.GetUtcNow();
                doc.CategoryMediansMs = ComputeCategoryMediansMs(doc.Methods);
                WriteDocumentAtomicallyUnlocked(filePath, doc);
            }

            var updatedMap = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach ((string fixtureName, FixtureTimingEntry entry) in doc.Fixtures)
            {
                if (double.IsFinite(entry.EmaMs) && entry.EmaMs >= 0.0)
                {
                    updatedMap[fixtureName] = entry.EmaMs;
                }
            }

            return (IReadOnlyDictionary<string, double>)updatedMap;
        });
    }

    /// <summary>
    /// Updates cached per-method durations using method EMA (<see cref="DefaultMethodEmaAlpha"/> by default),
    /// recomputes per-category medians, and atomically persists the upgraded v2 cache file.
    /// </summary>
    public FixtureTimingCacheDocument RecordObservedMethodDurations(
        int revitVersion,
        IReadOnlyDictionary<string, ObservedMethodTiming> observedMethodDurations)
    {
        ArgumentNullException.ThrowIfNull(observedMethodDurations);

        string filePath = GetCacheFilePath(revitVersion);
        return WithFileMutex(filePath, () =>
        {
            FixtureTimingCacheDocument doc = ReadDocumentUnlocked(filePath, revitVersion);
            bool anyUpdated = ApplyTelemetryUpdateUnlocked(
                doc,
                observedFixtureDurationsMs: null,
                observedMethodDurations,
                observedBootDurationsMs: null);

            if (anyUpdated)
            {
                doc.SchemaVersion = CurrentSchemaVersion;
                doc.RevitVersion = revitVersion;
                doc.UpdatedUtc = _timeProvider.GetUtcNow();
                doc.CategoryMediansMs = ComputeCategoryMediansMs(doc.Methods);
                WriteDocumentAtomicallyUnlocked(filePath, doc);
            }

            return doc;
        });
    }

    /// <summary>
    /// Updates the empirical post-gate worker boot duration EMA (<see cref="DefaultBootEmaAlpha"/> by default)
    /// and atomically persists the upgraded v2 cache file. Non-positive or non-finite values are ignored.
    /// </summary>
    public FixtureTimingCacheDocument RecordObservedBootDuration(
        int revitVersion,
        double bootDurationMs)
    {
        string filePath = GetCacheFilePath(revitVersion);
        return WithFileMutex(filePath, () =>
        {
            FixtureTimingCacheDocument doc = ReadDocumentUnlocked(filePath, revitVersion);
            bool anyUpdated = ApplyTelemetryUpdateUnlocked(
                doc,
                observedFixtureDurationsMs: null,
                observedMethodDurations: null,
                observedBootDurationsMs: new[] { bootDurationMs });

            if (anyUpdated)
            {
                doc.SchemaVersion = CurrentSchemaVersion;
                doc.RevitVersion = revitVersion;
                doc.UpdatedUtc = _timeProvider.GetUtcNow();
                doc.CategoryMediansMs = ComputeCategoryMediansMs(doc.Methods);
                WriteDocumentAtomicallyUnlocked(filePath, doc);
            }

            return doc;
        });
    }

    private bool ApplyTelemetryUpdateUnlocked(
        FixtureTimingCacheDocument doc,
        IReadOnlyDictionary<string, double>? observedFixtureDurationsMs,
        IReadOnlyDictionary<string, ObservedMethodTiming>? observedMethodDurations,
        IEnumerable<double>? observedBootDurationsMs)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        bool anyUpdated = false;

        if (observedFixtureDurationsMs is not null)
        {
            foreach ((string rawName, double rawObservedMs) in observedFixtureDurationsMs)
            {
                if (string.IsNullOrWhiteSpace(rawName) || !double.IsFinite(rawObservedMs))
                {
                    continue;
                }

                string fixtureName = rawName.Trim();
                double observedMs = Math.Max(0.0, rawObservedMs);

                if (doc.Fixtures.TryGetValue(fixtureName, out FixtureTimingEntry? existing) &&
                    existing is not null &&
                    double.IsFinite(existing.EmaMs) &&
                    existing.EmaMs >= 0.0)
                {
                    double updatedEma = (_emaAlpha * observedMs) + ((1.0 - _emaAlpha) * existing.EmaMs);
                    doc.Fixtures[fixtureName] = new FixtureTimingEntry
                    {
                        EmaMs = updatedEma,
                        LastObservedMs = observedMs,
                        SampleCount = existing.SampleCount + 1,
                        LastUpdatedUtc = now
                    };
                }
                else
                {
                    doc.Fixtures[fixtureName] = new FixtureTimingEntry
                    {
                        EmaMs = observedMs,
                        LastObservedMs = observedMs,
                        SampleCount = 1,
                        LastUpdatedUtc = now
                    };
                }

                anyUpdated = true;
            }
        }

        if (observedMethodDurations is not null)
        {
            foreach ((string rawMethodName, ObservedMethodTiming timing) in observedMethodDurations)
            {
                if (string.IsNullOrWhiteSpace(rawMethodName) ||
                    timing is null ||
                    !double.IsFinite(timing.DurationMs))
                {
                    continue;
                }

                string methodName = rawMethodName.Trim();
                double observedMs = Math.Max(0.0, timing.DurationMs);
                string? normalizedCategory = NormalizeCategoryKey(timing.Category);

                if (doc.Methods.TryGetValue(methodName, out MethodTimingEntry? existing) &&
                    existing is not null &&
                    double.IsFinite(existing.EmaMs) &&
                    existing.EmaMs >= 0.0)
                {
                    double updatedEma = (_methodEmaAlpha * observedMs) + ((1.0 - _methodEmaAlpha) * existing.EmaMs);
                    doc.Methods[methodName] = new MethodTimingEntry
                    {
                        EmaMs = updatedEma,
                        LastObservedMs = observedMs,
                        SampleCount = existing.SampleCount + 1,
                        Category = normalizedCategory ?? NormalizeCategoryKey(existing.Category),
                        LastUpdatedUtc = now
                    };
                }
                else
                {
                    doc.Methods[methodName] = new MethodTimingEntry
                    {
                        EmaMs = observedMs,
                        LastObservedMs = observedMs,
                        SampleCount = 1,
                        Category = normalizedCategory,
                        LastUpdatedUtc = now
                    };
                }

                anyUpdated = true;
            }
        }

        if (observedBootDurationsMs is not null)
        {
            foreach (double rawBootMs in observedBootDurationsMs)
            {
                if (!double.IsFinite(rawBootMs) || rawBootMs <= 0.0)
                {
                    continue;
                }

                if (doc.BootDurationEmaMs is double existingBootMs &&
                    double.IsFinite(existingBootMs) &&
                    existingBootMs > 0.0 &&
                    doc.BootSampleCount > 0)
                {
                    doc.BootDurationEmaMs = (_bootEmaAlpha * rawBootMs) + ((1.0 - _bootEmaAlpha) * existingBootMs);
                    doc.BootSampleCount++;
                }
                else
                {
                    doc.BootDurationEmaMs = rawBootMs;
                    doc.BootSampleCount = 1;
                }

                anyUpdated = true;
            }
        }

        return anyUpdated;
    }

    /// <summary>
    /// Extracts observed per-fixture durations in milliseconds from a completed shard's
    /// <see cref="TestAssemblyModel"/> (falling back to <paramref name="streamedTests"/> when absent).
    /// Note that <c>ricaun.NUnit.Models.TestModel.Time</c> is already in milliseconds.
    /// </summary>
    public static IReadOnlyDictionary<string, double> ExtractFixtureDurationsMs(
        TestAssemblyModel? assemblyModel,
        IReadOnlyList<TestModel>? streamedTests = null,
        IReadOnlyList<DiscoveredFixtureTests>? shardFixtures = null)
    {
        var totals = new Dictionary<string, double>(StringComparer.Ordinal);

        if (assemblyModel?.Tests is not null)
        {
            foreach (TestTypeModel typeModel in assemblyModel.Tests)
            {
                if (typeModel?.Tests is null || typeModel.Tests.Count == 0)
                {
                    continue;
                }

                bool hasExecutedTest = false;
                double sumMs = 0.0;
                foreach (TestModel test in typeModel.Tests)
                {
                    if (test is null)
                    {
                        continue;
                    }

                    double ms = double.IsFinite(test.Time) && test.Time > 0.0 ? test.Time : 0.0;
                    if (!test.Skipped || ms > 0.0)
                    {
                        hasExecutedTest = true;
                    }

                    sumMs += ms;
                }

                if (!hasExecutedTest)
                {
                    continue;
                }

                string? fixtureName = ResolveFixtureNameFromTypeModel(typeModel, shardFixtures);
                if (string.IsNullOrWhiteSpace(fixtureName))
                {
                    continue;
                }

                totals[fixtureName] = totals.GetValueOrDefault(fixtureName) + sumMs;
            }
        }

        if (totals.Count == 0 && streamedTests is { Count: > 0 })
        {
            foreach (TestModel test in streamedTests)
            {
                if (test is null)
                {
                    continue;
                }

                double ms = double.IsFinite(test.Time) && test.Time > 0.0 ? test.Time : 0.0;
                if (test.Skipped && ms <= 0.0)
                {
                    continue;
                }

                string? fixtureName = ResolveFixtureNameFromTestModel(test, shardFixtures);
                if (string.IsNullOrWhiteSpace(fixtureName))
                {
                    continue;
                }

                totals[fixtureName] = totals.GetValueOrDefault(fixtureName) + ms;
            }
        }

        return totals;
    }

    /// <summary>
    /// Extracts durations across multiple completed shard results and updates the version's rolling cache.
    /// </summary>
    public IReadOnlyDictionary<string, double> UpdateFromCompletedShards(
        int revitVersion,
        IEnumerable<(TestAssemblyModel? AssemblyModel, IReadOnlyList<TestModel>? StreamedTests, IReadOnlyList<DiscoveredFixtureTests>? ShardFixtures)> completedShards)
    {
        ArgumentNullException.ThrowIfNull(completedShards);

        var observations = completedShards.Select(s => new ShardTimingObservation(
            ShardFixtures: s.ShardFixtures,
            Succeeded: true,
            AssemblyModel: s.AssemblyModel,
            StreamedTests: s.StreamedTests));

        FixtureTimingCacheDocument doc = UpdateFromShardObservations(revitVersion, observations);
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach ((string fixtureName, FixtureTimingEntry entry) in doc.Fixtures)
        {
            if (double.IsFinite(entry.EmaMs) && entry.EmaMs >= 0.0)
            {
                result[fixtureName] = entry.EmaMs;
            }
        }

        return result;
    }

    /// <summary>
    /// Extracts per-method durations (ms) for completed, non-skipped test executions from a shard's
    /// <see cref="TestAssemblyModel"/> (falling back to <paramref name="streamedTests"/> when absent).
    /// Parameterized test cases sharing the same logical method are summed into one observation.
    /// </summary>
    public static IReadOnlyDictionary<string, ObservedMethodTiming> ExtractMethodDurationsMs(
        TestAssemblyModel? assemblyModel,
        IReadOnlyList<TestModel>? streamedTests = null,
        IReadOnlyList<DiscoveredFixtureTests>? shardFixtures = null,
        IReadOnlyDictionary<string, string>? methodCategories = null)
    {
        var totals = new Dictionary<string, double>(StringComparer.Ordinal);
        var resolvedCategories = new Dictionary<string, string?>(StringComparer.Ordinal);

        void RecordMethodSample(string? methodName, double durationMs)
        {
            if (string.IsNullOrWhiteSpace(methodName))
            {
                return;
            }

            totals[methodName] = totals.GetValueOrDefault(methodName) + durationMs;
            if (!resolvedCategories.ContainsKey(methodName) || resolvedCategories[methodName] is null)
            {
                string? rawCategory = null;
                if (methodCategories is not null && methodCategories.TryGetValue(methodName, out string? found))
                {
                    rawCategory = found;
                }

                resolvedCategories[methodName] = NormalizeCategoryKey(rawCategory);
            }
        }

        if (assemblyModel?.Tests is not null)
        {
            foreach (TestTypeModel typeModel in assemblyModel.Tests)
            {
                if (typeModel?.Tests is null || typeModel.Tests.Count == 0)
                {
                    continue;
                }

                string? fixtureName = ResolveFixtureNameFromTypeModel(typeModel, shardFixtures);
                foreach (TestModel test in typeModel.Tests)
                {
                    if (test is null || test.Skipped || !double.IsFinite(test.Time) || test.Time < 0.0)
                    {
                        continue;
                    }

                    string? methodName = ResolveMethodNameFromTestModel(test, fixtureName, shardFixtures);
                    RecordMethodSample(methodName, test.Time);
                }
            }
        }

        if (totals.Count == 0 && streamedTests is { Count: > 0 })
        {
            foreach (TestModel test in streamedTests)
            {
                if (test is null || test.Skipped || !double.IsFinite(test.Time) || test.Time < 0.0)
                {
                    continue;
                }

                string? fixtureName = ResolveFixtureNameFromTestModel(test, shardFixtures);
                string? methodName = ResolveMethodNameFromTestModel(test, fixtureName, shardFixtures);
                RecordMethodSample(methodName, test.Time);
            }
        }

        var result = new Dictionary<string, ObservedMethodTiming>(StringComparer.Ordinal);
        foreach ((string methodName, double ms) in totals)
        {
            result[methodName] = new ObservedMethodTiming(ms, resolvedCategories.GetValueOrDefault(methodName));
        }

        return result;
    }

    /// <summary>
    /// Updates fixture, per-method, and empirical boot EMAs from shard observations in a single
    /// atomic write. Per-method EMAs update only for completed, non-skipped executions; fixture EMAs
    /// update only when every shard containing that fixture succeeded without error or timeout.
    /// </summary>
    public FixtureTimingCacheDocument UpdateFromShardObservations(
        int revitVersion,
        IEnumerable<ShardTimingObservation> shardObservations)
    {
        ArgumentNullException.ThrowIfNull(shardObservations);

        var combinedFixtures = new Dictionary<string, double>(StringComparer.Ordinal);
        var poisonedFixtures = new HashSet<string>(StringComparer.Ordinal);
        var combinedMethodTotals = new Dictionary<string, double>(StringComparer.Ordinal);
        var combinedMethodCategories = new Dictionary<string, string?>(StringComparer.Ordinal);
        var observedBootDurationsMs = new List<double>();

        foreach (ShardTimingObservation obs in shardObservations)
        {
            if (obs is null)
            {
                continue;
            }

            if (obs.BootDuration is TimeSpan boot &&
                boot > TimeSpan.Zero &&
                double.IsFinite(boot.TotalMilliseconds))
            {
                observedBootDurationsMs.Add(boot.TotalMilliseconds);
            }

            IReadOnlyDictionary<string, double> shardFixtures =
                ExtractFixtureDurationsMs(obs.AssemblyModel, obs.StreamedTests, obs.ShardFixtures);

            if (!obs.Succeeded)
            {
                if (obs.ShardFixtures is not null)
                {
                    foreach (DiscoveredFixtureTests fixture in obs.ShardFixtures)
                    {
                        if (!string.IsNullOrWhiteSpace(fixture?.FixtureFullName))
                        {
                            poisonedFixtures.Add(fixture.FixtureFullName.Trim());
                        }
                    }
                }

                foreach (string fixtureName in shardFixtures.Keys)
                {
                    poisonedFixtures.Add(fixtureName);
                }
            }
            else
            {
                foreach ((string fixtureName, double ms) in shardFixtures)
                {
                    combinedFixtures[fixtureName] = combinedFixtures.GetValueOrDefault(fixtureName) + ms;
                }
            }

            IReadOnlyDictionary<string, ObservedMethodTiming> shardMethods =
                ExtractMethodDurationsMs(obs.AssemblyModel, obs.StreamedTests, obs.ShardFixtures, obs.MethodCategories);
            foreach ((string methodName, ObservedMethodTiming timing) in shardMethods)
            {
                combinedMethodTotals[methodName] = combinedMethodTotals.GetValueOrDefault(methodName) + timing.DurationMs;
                string? normalizedCategory = NormalizeCategoryKey(timing.Category);
                if (normalizedCategory is not null || !combinedMethodCategories.ContainsKey(methodName))
                {
                    combinedMethodCategories[methodName] = normalizedCategory;
                }
            }
        }

        foreach (string poisoned in poisonedFixtures)
        {
            combinedFixtures.Remove(poisoned);
        }

        var combinedMethods = new Dictionary<string, ObservedMethodTiming>(StringComparer.Ordinal);
        foreach ((string methodName, double ms) in combinedMethodTotals)
        {
            combinedMethods[methodName] = new ObservedMethodTiming(ms, combinedMethodCategories.GetValueOrDefault(methodName));
        }

        string filePath = GetCacheFilePath(revitVersion);
        return WithFileMutex(filePath, () =>
        {
            FixtureTimingCacheDocument doc = ReadDocumentUnlocked(filePath, revitVersion);
            bool anyUpdated = ApplyTelemetryUpdateUnlocked(
                doc,
                combinedFixtures,
                combinedMethods,
                observedBootDurationsMs);

            if (anyUpdated)
            {
                doc.SchemaVersion = CurrentSchemaVersion;
                doc.RevitVersion = revitVersion;
                doc.UpdatedUtc = _timeProvider.GetUtcNow();
                doc.CategoryMediansMs = ComputeCategoryMediansMs(doc.Methods);
                WriteDocumentAtomicallyUnlocked(filePath, doc);
            }

            return doc;
        });
    }

    private static string? ResolveFixtureNameFromTypeModel(
        TestTypeModel typeModel,
        IReadOnlyList<DiscoveredFixtureTests>? shardFixtures)
    {
        if (!string.IsNullOrWhiteSpace(typeModel.FullName))
        {
            return typeModel.FullName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(typeModel.Name))
        {
            string shortName = typeModel.Name.Trim();
            if (shardFixtures is not null)
            {
                DiscoveredFixtureTests? matched = shardFixtures.FirstOrDefault(f =>
                    string.Equals(f.FixtureFullName, shortName, StringComparison.Ordinal) ||
                    f.FixtureFullName.EndsWith("." + shortName, StringComparison.Ordinal) ||
                    f.FixtureFullName.EndsWith("+" + shortName, StringComparison.Ordinal));
                if (matched is not null)
                {
                    return matched.FixtureFullName;
                }
            }

            return shortName;
        }

        return null;
    }

    private static string? ResolveFixtureNameFromTestModel(
        TestModel test,
        IReadOnlyList<DiscoveredFixtureTests>? shardFixtures)
    {
        string? fullName = test.FullName;
        if (string.IsNullOrWhiteSpace(fullName))
        {
            return null;
        }

        if (shardFixtures is { Count: > 0 })
        {
            string? bestFixture = null;
            int bestMatchLength = -1;

            foreach (DiscoveredFixtureTests fixture in shardFixtures)
            {
                foreach (string methodFullName in fixture.TestFullNames)
                {
                    if (IsTestInMethodScope(fullName, methodFullName) && methodFullName.Length > bestMatchLength)
                    {
                        bestMatchLength = methodFullName.Length;
                        bestFixture = fixture.FixtureFullName;
                    }
                }

                string prefix = fixture.FixtureFullName + ".";
                if (fullName.StartsWith(prefix, StringComparison.Ordinal) &&
                    fixture.FixtureFullName.Length > bestMatchLength)
                {
                    bestMatchLength = fixture.FixtureFullName.Length;
                    bestFixture = fixture.FixtureFullName;
                }
            }

            if (bestFixture is not null)
            {
                return bestFixture;
            }
        }

        int parenIdx = fullName.IndexOf('(');
        string head = parenIdx >= 0 ? fullName[..parenIdx] : fullName;
        int lastDot = head.LastIndexOf('.');
        return lastDot > 0 ? head[..lastDot] : null;
    }

    private static string? ResolveMethodNameFromTestModel(
        TestModel test,
        string? fixtureName,
        IReadOnlyList<DiscoveredFixtureTests>? shardFixtures)
    {
        string? fullName = test.FullName;
        if (!string.IsNullOrWhiteSpace(fullName))
        {
            if (shardFixtures is { Count: > 0 })
            {
                string? bestMethod = null;
                int bestMatchLength = -1;

                foreach (DiscoveredFixtureTests fixture in shardFixtures)
                {
                    foreach (string methodFullName in fixture.TestFullNames)
                    {
                        if (IsTestInMethodScope(fullName, methodFullName) && methodFullName.Length > bestMatchLength)
                        {
                            bestMatchLength = methodFullName.Length;
                            bestMethod = methodFullName;
                        }
                    }
                }

                if (bestMethod is not null)
                {
                    return bestMethod;
                }
            }

            if (!string.IsNullOrWhiteSpace(fixtureName))
            {
                string prefix = fixtureName + ".";
                if (fullName.StartsWith(prefix, StringComparison.Ordinal) && fullName.Length > prefix.Length)
                {
                    string remainder = fullName[prefix.Length..];
                    int sepIdx = remainder.IndexOfAny(new[] { '.', '(' });
                    string methodSegment = sepIdx >= 0 ? remainder[..sepIdx] : remainder;
                    if (!string.IsNullOrWhiteSpace(methodSegment))
                    {
                        return prefix + methodSegment;
                    }
                }
            }

            int parenIdx = fullName.IndexOf('(');
            return parenIdx >= 0 ? fullName[..parenIdx] : fullName;
        }

        if (!string.IsNullOrWhiteSpace(fixtureName) && !string.IsNullOrWhiteSpace(test.Name))
        {
            int parenIdx = test.Name.IndexOf('(');
            string methodSegment = parenIdx >= 0 ? test.Name[..parenIdx] : test.Name;
            return $"{fixtureName}.{methodSegment}";
        }

        return null;
    }

    private static bool IsTestInMethodScope(string testFullName, string methodFullName)
    {
        if (string.Equals(testFullName, methodFullName, StringComparison.Ordinal))
        {
            return true;
        }

        if (!testFullName.StartsWith(methodFullName, StringComparison.Ordinal) ||
            testFullName.Length <= methodFullName.Length)
        {
            return false;
        }

        char next = testFullName[methodFullName.Length];
        return next is '.' or '(';
    }

    private static FixtureTimingCacheDocument CreateEmptyDocument(int revitVersion)
    {
        return new FixtureTimingCacheDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            RevitVersion = revitVersion,
            CategoryMediansMs = ComputeCategoryMediansMs(null),
            Fixtures = new Dictionary<string, FixtureTimingEntry>(StringComparer.Ordinal),
            Methods = new Dictionary<string, MethodTimingEntry>(StringComparer.Ordinal)
        };
    }

    public static string? NormalizeCategoryKey(string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return null;
        }

        return category.Trim() switch
        {
            "RevitIsolatedDoc" or "RevitIsolatedDocTest" or "RevitIsolatedDocTestAttribute" => IsolatedDocCategoryKey,
            "RevitAdapter" or "RevitAdapterTest" or "RevitAdapterTestAttribute" => AdapterCategoryKey,
            "RevitSmoke" or "RevitSmokeTest" or "RevitSmokeTestAttribute" => SmokeCategoryKey,
            _ => null
        };
    }

    public static double GetCategoryFallbackPriorMs(string? category)
    {
        return NormalizeCategoryKey(category) switch
        {
            IsolatedDocCategoryKey => IsolatedDocFallbackPriorMs,
            AdapterCategoryKey => AdapterFallbackPriorMs,
            SmokeCategoryKey => SmokeFallbackPriorMs,
            _ => AdapterFallbackPriorMs
        };
    }

    public static Dictionary<string, double> ComputeCategoryMediansMs(
        IReadOnlyDictionary<string, MethodTimingEntry>? methods)
    {
        var medians = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string categoryKey in CanonicalCategoryKeys)
        {
            medians[categoryKey] = GetCategoryFallbackPriorMs(categoryKey);
        }

        if (methods is null || methods.Count == 0)
        {
            return medians;
        }

        foreach (string categoryKey in CanonicalCategoryKeys)
        {
            var samples = new List<double>();
            foreach (MethodTimingEntry? entry in methods.Values)
            {
                if (entry is null ||
                    entry.SampleCount < 1 ||
                    !double.IsFinite(entry.EmaMs) ||
                    entry.EmaMs <= 0.0)
                {
                    continue;
                }

                if (string.Equals(NormalizeCategoryKey(entry.Category), categoryKey, StringComparison.Ordinal))
                {
                    samples.Add(entry.EmaMs);
                }
            }

            if (samples.Count >= MinCategoryMedianSamples)
            {
                samples.Sort();
                int count = samples.Count;
                medians[categoryKey] = (count % 2 == 1)
                    ? samples[count / 2]
                    : (samples[(count / 2) - 1] + samples[count / 2]) / 2.0;
            }
        }

        return medians;
    }

    private FixtureTimingCacheDocument ReadDocumentUnlocked(string filePath, int revitVersion)
    {
        if (!File.Exists(filePath))
        {
            return CreateEmptyDocument(revitVersion);
        }

        for (int attempt = 0; attempt < IoRetryCount; attempt++)
        {
            try
            {
                using var stream = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string json = reader.ReadToEnd();
                if (string.IsNullOrWhiteSpace(json))
                {
                    return CreateEmptyDocument(revitVersion);
                }

                FixtureTimingCacheDocument? parsed =
                    JsonConvert.DeserializeObject<FixtureTimingCacheDocument>(json);
                if (parsed is null)
                {
                    return CreateEmptyDocument(revitVersion);
                }

                Dictionary<string, FixtureTimingEntry> fixtures = parsed.Fixtures is null
                    ? new Dictionary<string, FixtureTimingEntry>(StringComparer.Ordinal)
                    : new Dictionary<string, FixtureTimingEntry>(parsed.Fixtures, StringComparer.Ordinal);
                Dictionary<string, MethodTimingEntry> methods = parsed.Methods is null
                    ? new Dictionary<string, MethodTimingEntry>(StringComparer.Ordinal)
                    : new Dictionary<string, MethodTimingEntry>(parsed.Methods, StringComparer.Ordinal);

                return new FixtureTimingCacheDocument
                {
                    SchemaVersion = parsed.SchemaVersion <= 0 ? 1 : parsed.SchemaVersion,
                    RevitVersion = parsed.RevitVersion == 0 ? revitVersion : parsed.RevitVersion,
                    UpdatedUtc = parsed.UpdatedUtc,
                    BootDurationEmaMs = parsed.BootDurationEmaMs is double b && double.IsFinite(b) && b > 0.0
                        ? b
                        : null,
                    BootSampleCount = parsed.BootSampleCount > 0 ? parsed.BootSampleCount : 0,
                    CategoryMediansMs = ComputeCategoryMediansMs(methods),
                    Fixtures = fixtures,
                    Methods = methods
                };
            }
            catch (FileNotFoundException)
            {
                return CreateEmptyDocument(revitVersion);
            }
            catch (DirectoryNotFoundException)
            {
                return CreateEmptyDocument(revitVersion);
            }
            catch (JsonException ex)
            {
                _diagnosticLogger?.Invoke(
                    $"[sharding] Ignoring malformed timing cache '{filePath}': {ex.Message}");
                return CreateEmptyDocument(revitVersion);
            }
            catch (IOException ex) when (attempt < IoRetryCount - 1)
            {
                _diagnosticLogger?.Invoke(
                    $"[sharding] Retrying read of '{filePath}' after transient I/O error: {ex.Message}");
                Thread.Sleep(10 * (attempt + 1));
            }
        }

        return CreateEmptyDocument(revitVersion);
    }

    /// <summary>
    /// Builds a deterministic named Win32 mutex identifier for <paramref name="filePath"/>.
    /// </summary>
    public static string BuildFileMutexName(string filePath, string mutexPrefix = DefaultMutexPrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexPrefix);

        string normalized = Path.GetFullPath(filePath).ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return $"{mutexPrefix}{Convert.ToHexString(hash.AsSpan(0, 8))}";
    }

    /// <summary>
    /// Writes <paramref name="content"/> as BOM-less UTF-8 to <paramref name="filePath"/> via a
    /// sibling temporary file and atomic overwrite move. Caller must hold the corresponding file mutex.
    /// </summary>
    public static void WriteTextAtomicallyUnlocked(string filePath, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(content);

        string fullPath = Path.GetFullPath(filePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = Path.Combine(
            directory ?? Path.GetTempPath(),
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            for (int attempt = 0; attempt < IoRetryCount; attempt++)
            {
                try
                {
                    File.Move(tempPath, fullPath, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < IoRetryCount - 1)
                {
                    Thread.Sleep(10 * (attempt + 1));
                }
                catch (UnauthorizedAccessException) when (attempt < IoRetryCount - 1)
                {
                    Thread.Sleep(10 * (attempt + 1));
                }
            }

            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>
    /// Serializes a <see cref="FixtureTimingCacheDocument"/> as indented JSON and writes it atomically.
    /// Caller must hold the corresponding file mutex.
    /// </summary>
    public static void WriteDocumentAtomicallyUnlocked(string filePath, FixtureTimingCacheDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string json = JsonConvert.SerializeObject(doc, Formatting.Indented);
        WriteTextAtomicallyUnlocked(filePath, json);
    }

    /// <summary>
    /// Executes <paramref name="action"/> while holding the named Win32 file mutex for
    /// <paramref name="filePath"/>, treating <see cref="AbandonedMutexException"/> as acquired.
    /// </summary>
    public static T WithFileMutex<T>(
        string filePath,
        Func<T> action,
        string mutexPrefix = DefaultMutexPrefix,
        int timeoutMs = MutexTimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(action);

        string mutexName = BuildFileMutexName(filePath, mutexPrefix);

        using var mutex = new Mutex(initiallyOwned: false, mutexName);
        bool acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(timeoutMs);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
            {
                throw new TimeoutException(
                    $"Timed out waiting for file mutex '{mutexName}'.");
            }

            return action();
        }
        finally
        {
            if (acquired)
            {
                mutex.ReleaseMutex();
            }
        }
    }

    /// <summary>
    /// Executes <paramref name="action"/> while holding the named Win32 file mutex for
    /// <paramref name="filePath"/>, treating <see cref="AbandonedMutexException"/> as acquired.
    /// </summary>
    public static void WithFileMutex(
        string filePath,
        Action action,
        string mutexPrefix = DefaultMutexPrefix,
        int timeoutMs = MutexTimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(action);

        WithFileMutex<object?>(
            filePath,
            () =>
            {
                action();
                return null;
            },
            mutexPrefix,
            timeoutMs);
    }

    private static string ResolveRootDirectory(string? cacheRootDirectory)
    {
        if (!string.IsNullOrWhiteSpace(cacheRootDirectory))
        {
            return Path.GetFullPath(cacheRootDirectory);
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath();
        }

        return Path.Combine(localAppData, "Synthetic", "WorkerPool");
    }
}

/// <summary>
/// Observed duration and optional category for a single logical test method execution.
/// </summary>
public sealed record ObservedMethodTiming(
    double DurationMs,
    string? Category = null);

/// <summary>
/// Per-shard timing observation fed into <see cref="FixtureTimingCache.UpdateFromShardObservations"/>.
/// </summary>
public sealed record ShardTimingObservation(
    IReadOnlyList<DiscoveredFixtureTests>? ShardFixtures,
    bool Succeeded,
    TestAssemblyModel? AssemblyModel = null,
    IReadOnlyList<TestModel>? StreamedTests = null,
    IReadOnlyDictionary<string, string>? MethodCategories = null,
    TimeSpan? BootDuration = null);

/// <summary>
/// Persisted JSON document for a single Revit version's rolling fixture, method, and boot durations.
/// </summary>
public sealed class FixtureTimingCacheDocument
{
    [JsonProperty("schemaVersion")]
    public int SchemaVersion { get; set; }

    [JsonProperty("revitVersion")]
    public int RevitVersion { get; set; }

    [JsonProperty("updatedUtc")]
    public DateTimeOffset UpdatedUtc { get; set; }

    [JsonProperty("bootDurationEmaMs")]
    public double? BootDurationEmaMs { get; set; }

    [JsonProperty("bootSampleCount")]
    public int BootSampleCount { get; set; }

    [JsonProperty("categoryMediansMs")]
    public Dictionary<string, double> CategoryMediansMs { get; set; } =
        new(StringComparer.Ordinal);

    [JsonProperty("fixtures")]
    public Dictionary<string, FixtureTimingEntry> Fixtures { get; set; } =
        new(StringComparer.Ordinal);

    [JsonProperty("methods")]
    public Dictionary<string, MethodTimingEntry> Methods { get; set; } =
        new(StringComparer.Ordinal);
}

/// <summary>
/// Rolling EMA timing record for a single test fixture.
/// </summary>
public sealed class FixtureTimingEntry
{
    [JsonProperty("emaMs")]
    public double EmaMs { get; set; }

    [JsonProperty("lastObservedMs")]
    public double LastObservedMs { get; set; }

    [JsonProperty("sampleCount")]
    public int SampleCount { get; set; }

    [JsonProperty("lastUpdatedUtc")]
    public DateTimeOffset LastUpdatedUtc { get; set; }
}

/// <summary>
/// Rolling EMA timing record for a single logical test method.
/// </summary>
public sealed class MethodTimingEntry
{
    [JsonProperty("emaMs")]
    public double EmaMs { get; set; }

    [JsonProperty("lastObservedMs")]
    public double LastObservedMs { get; set; }

    [JsonProperty("sampleCount")]
    public int SampleCount { get; set; }

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string? Category { get; set; }

    [JsonProperty("lastUpdatedUtc")]
    public DateTimeOffset LastUpdatedUtc { get; set; }
}
