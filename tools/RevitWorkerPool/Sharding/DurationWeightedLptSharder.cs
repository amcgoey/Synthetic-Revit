using System;
using System.Collections.Generic;
using System.Linq;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Supervisor;

namespace RevitWorkerPool.Sharding;

/// <summary>
/// Controls how discovered fixtures are partitioned into schedulable units before LPT sharding.
/// </summary>
public enum ShardGranularity
{
    /// <summary>
    /// Default mode: splits <c>[RevitIsolatedDocTest]</c> methods individually (including inside
    /// mixed-category fixtures unless <c>[DoNotSplitFixture]</c> is present); keeps
    /// <c>RevitAdapterTest</c> and <c>RevitSmokeTest</c> fixtures intact.
    /// </summary>
    IsolatedDocMethods = 0,

    /// <summary>
    /// Splits any fixture (unless <c>[DoNotSplitFixture]</c> is present) whose estimated duration
    /// exceeds <c>splitThresholdSeconds</c> (default <c>30s</c>). Emits a plan warning when
    /// splitting a shared-baseline <c>TestTemplateCopy</c> fixture.
    /// </summary>
    ThresholdMethods = 1,

    /// <summary>
    /// Keeps every <c>[TestFixture]</c> intact in a single shard regardless of category or duration.
    /// </summary>
    FixtureOnly = 2
}

/// <summary>
/// Historical duration priors consumed during duration-weighted LPT shard planning.
/// </summary>
public sealed record ShardTimingPriors(
    IReadOnlyDictionary<string, double>? TargetFixtureDurationsMs = null,
    IReadOnlyDictionary<string, double>? TargetMethodDurationsMs = null,
    IReadOnlyDictionary<string, double>? CrossVersionMethodDurationsMs = null,
    IReadOnlyDictionary<string, double>? TargetCategoryMediansMs = null,
    double? BootDurationMs = null)
{
    public static readonly ShardTimingPriors Empty = new();
}

/// <summary>
/// Represents a single partitioned test execution shard dispatched to one Standby Worker.
/// </summary>
public sealed record TestShardPlan(
    int ShardIndex,
    IReadOnlyList<DiscoveredFixtureTests> Fixtures,
    IReadOnlyList<string> RicaunTestFilters,
    double EstimatedWeightMs,
    int TotalMethodCount);

/// <summary>
/// Full result of offline shard planning including plan warnings and unit/fixture counts.
/// </summary>
public sealed record ShardPlanResult(
    IReadOnlyList<TestShardPlan> Shards,
    IReadOnlyList<string> Warnings,
    int UnitCount,
    int FixtureCount,
    ShardGranularity Granularity,
    string WaveMode = DurationWeightedLptSharder.StaticWaveMode);

/// <summary>
/// Partitions matched <see cref="DiscoveredFixtureTests"/> into balanced shards using
/// isolation-aware granularity rules, duration-weighted Longest Processing Time (LPT)
/// scheduling, overload <c>RicaunTestFilter</c> co-location, and a hierarchical unseen-test
/// estimation prior (<c>cross-version EMA -&gt; target-version category median -&gt; conservative fallback</c>).
/// </summary>
public static class DurationWeightedLptSharder
{
    public const int DefaultAutoShardCap = SupervisorOptions.DefaultMaxActiveWorkers;
    public const int DefaultSplitThresholdSeconds = 30;
    public const string StaticWaveMode = "static";
    public const string HybridWaveMode = "hybrid";
    public const string ExplicitWaveMode = "explicit";
    public const double HybridBootCostMultiplier = 4.0;

    /// <summary>
    /// Resolves the highest-priority canonical category key for a test method or fixture
    /// (<c>RevitIsolatedDocTest</c> &gt; <c>RevitAdapterTest</c> &gt; <c>RevitSmokeTest</c>).
    /// </summary>
    public static string? ResolveCanonicalCategory(IEnumerable<string>? categories)
    {
        if (categories is null)
        {
            return null;
        }

        bool hasAdapter = false;
        bool hasSmoke = false;

        foreach (string raw in categories)
        {
            string? normalized = FixtureTimingCache.NormalizeCategoryKey(raw);
            if (string.Equals(normalized, FixtureTimingCache.IsolatedDocCategoryKey, StringComparison.Ordinal))
            {
                return FixtureTimingCache.IsolatedDocCategoryKey;
            }

            if (string.Equals(normalized, FixtureTimingCache.AdapterCategoryKey, StringComparison.Ordinal))
            {
                hasAdapter = true;
            }
            else if (string.Equals(normalized, FixtureTimingCache.SmokeCategoryKey, StringComparison.Ordinal))
            {
                hasSmoke = true;
            }
        }

        if (hasAdapter)
        {
            return FixtureTimingCache.AdapterCategoryKey;
        }

        return hasSmoke ? FixtureTimingCache.SmokeCategoryKey : null;
    }

    /// <summary>
    /// Estimates a single method's duration (ms) in strict priority order:
    /// target-version method EMA -&gt; cross-version same-test EMA -&gt; target-version category median -&gt;
    /// conservative category fallback (<c>10,000 ms</c> for <c>RevitIsolatedDocTest</c>;
    /// <c>1,000 ms</c> for <c>RevitAdapterTest</c>/<c>RevitSmokeTest</c>).
    /// </summary>
    public static double EstimateMethodDurationMs(
        string methodFullName,
        string? canonicalCategory,
        ShardTimingPriors? priors)
    {
        if (TryGetPositiveFinite(priors?.TargetMethodDurationsMs, methodFullName, out double targetMethodMs))
        {
            return targetMethodMs;
        }

        if (TryGetPositiveFinite(priors?.CrossVersionMethodDurationsMs, methodFullName, out double crossVersionMs))
        {
            return crossVersionMs;
        }

        string? normalizedCat = FixtureTimingCache.NormalizeCategoryKey(canonicalCategory);
        if (normalizedCat is not null &&
            TryGetPositiveFinite(priors?.TargetCategoryMediansMs, normalizedCat, out double medianMs))
        {
            return medianMs;
        }

        return FixtureTimingCache.GetCategoryFallbackPriorMs(normalizedCat);
    }

    /// <summary>
    /// Computes the effective shard count ceiling for <paramref name="unitCount"/> schedulable units.
    /// Single-unit runs always produce <c>1</c> shard; both automatic and explicit sharding scale
    /// up to <c>min(unitCount, maxActiveCap)</c>.
    /// </summary>
    public static int ResolveShardCount(
        int unitCount,
        int? requestedShards = null,
        int maxActiveCap = SupervisorOptions.DefaultMaxActiveWorkers)
    {
        if (unitCount <= 0)
        {
            return 0;
        }

        if (requestedShards.HasValue && requestedShards.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(requestedShards),
                requestedShards.Value,
                "Shard count must be >= 1.");
        }

        if (maxActiveCap <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxActiveCap),
                maxActiveCap,
                "MaxActiveWorkers cap must be >= 1.");
        }

        if (unitCount == 1)
        {
            return 1;
        }

        if (requestedShards.HasValue)
        {
            return Math.Clamp(Math.Min(unitCount, requestedShards.Value), 1, maxActiveCap);
        }

        return Math.Clamp(Math.Min(unitCount, maxActiveCap), 1, maxActiveCap);
    }

    /// <summary>
    /// Partitions <paramref name="fixtures"/> into balanced shards using the default
    /// <see cref="ShardGranularity.IsolatedDocMethods"/> policy and optional fixture durations.
    /// </summary>
    public static IReadOnlyList<TestShardPlan> CreatePlan(
        IReadOnlyList<DiscoveredFixtureTests> fixtures,
        IReadOnlyDictionary<string, double>? historicalDurationsMs = null,
        int? requestedShards = null,
        int maxActiveCap = SupervisorOptions.DefaultMaxActiveWorkers)
    {
        ShardTimingPriors? priors = historicalDurationsMs is null
            ? null
            : new ShardTimingPriors(TargetFixtureDurationsMs: historicalDurationsMs);

        return CreatePlanWithDiagnostics(
            fixtures,
            priors,
            requestedShards,
            maxActiveCap,
            ShardGranularity.IsolatedDocMethods,
            DefaultSplitThresholdSeconds).Shards;
    }

    /// <summary>
    /// Partitions <paramref name="fixtures"/> according to <paramref name="granularity"/>,
    /// <paramref name="splitThresholdSeconds"/>, and <paramref name="priors"/>, returning both
    /// the shard plans and any actionable warnings.
    /// </summary>
    public static ShardPlanResult CreatePlanWithDiagnostics(
        IReadOnlyList<DiscoveredFixtureTests> fixtures,
        ShardTimingPriors? priors = null,
        int? requestedShards = null,
        int maxActiveCap = SupervisorOptions.DefaultMaxActiveWorkers,
        ShardGranularity granularity = ShardGranularity.IsolatedDocMethods,
        int splitThresholdSeconds = DefaultSplitThresholdSeconds,
        bool shimEnabled = true,
        ulong? initialAvailableBytes = null)
    {
        ArgumentNullException.ThrowIfNull(fixtures);

        if (splitThresholdSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(splitThresholdSeconds),
                splitThresholdSeconds,
                "Split threshold seconds must be >= 1.");
        }

        string emptyWaveMode = requestedShards.HasValue ? ExplicitWaveMode : StaticWaveMode;
        if (fixtures.Count == 0)
        {
            return new ShardPlanResult(
                Array.Empty<TestShardPlan>(),
                Array.Empty<string>(),
                UnitCount: 0,
                FixtureCount: 0,
                Granularity: granularity,
                WaveMode: emptyWaveMode);
        }

        ShardTimingPriors effectivePriors = priors ?? ShardTimingPriors.Empty;
        var warnings = new List<string>();
        List<SchedulableUnit> units = ExpandIntoUnits(
            fixtures,
            effectivePriors,
            granularity,
            splitThresholdSeconds,
            warnings);

        if (units.Count == 0)
        {
            return new ShardPlanResult(
                Array.Empty<TestShardPlan>(),
                warnings,
                UnitCount: 0,
                FixtureCount: fixtures.Count,
                Granularity: granularity,
                WaveMode: emptyWaveMode);
        }

        // Validate shard/cap parameters and determine pure offline wave mode.
        int staticShardCount = ResolveShardCount(units.Count, requestedShards, maxActiveCap);
        double totalEstimatedMs = 0.0;
        foreach (SchedulableUnit unit in units)
        {
            totalEstimatedMs += unit.Weight;
        }

        string waveMode = ResolveWaveMode(
            totalEstimatedMs,
            maxActiveCap,
            requestedShards,
            shimEnabled,
            initialAvailableBytes,
            effectivePriors.BootDurationMs);

        bool allUnitsHavePositiveCachedTimings = units.All(u => u.HasPositiveTargetTiming);

        units.Sort(static (a, b) =>
        {
            int weightCmp = b.Weight.CompareTo(a.Weight);
            if (weightCmp != 0)
            {
                return weightCmp;
            }

            int methodCmp = b.Methods.Count.CompareTo(a.Methods.Count);
            if (methodCmp != 0)
            {
                return methodCmp;
            }

            return StringComparer.Ordinal.Compare(a.SortKey, b.SortKey);
        });

        ShardBucket[] selectedBuckets;
        if (string.Equals(waveMode, HybridWaveMode, StringComparison.Ordinal))
        {
            int hybridChunkCount = Math.Max(1, Math.Min(units.Count, 2 * maxActiveCap));
            selectedBuckets = OrderBucketsHeaviestFirst(AssignLptBuckets(units, hybridChunkCount));
        }
        else
        {
            selectedBuckets = !requestedShards.HasValue &&
                              allUnitsHavePositiveCachedTimings &&
                              staticShardCount > 1
                ? SelectMakespanOptimalBuckets(units, staticShardCount)
                : AssignLptBuckets(units, staticShardCount);
        }

        var result = new List<TestShardPlan>(selectedBuckets.Length);
        for (int i = 0; i < selectedBuckets.Length; i++)
        {
            result.Add(selectedBuckets[i].ToPlan(i));
        }

        return new ShardPlanResult(
            result,
            warnings,
            UnitCount: units.Count,
            FixtureCount: fixtures.Count,
            Granularity: granularity,
            WaveMode: waveMode);
    }

    private static string ResolveWaveMode(
        double totalEstimatedMs,
        int maxActiveCap,
        int? requestedShards,
        bool shimEnabled,
        ulong? initialAvailableBytes,
        double? bootDurationMs)
    {
        if (requestedShards.HasValue)
        {
            return ExplicitWaveMode;
        }

        if (!shimEnabled)
        {
            return StaticWaveMode;
        }

        if (!initialAvailableBytes.HasValue ||
            initialAvailableBytes.Value < SupervisorOptions.DefaultLookaheadMinAvailableMemoryBytes)
        {
            return StaticWaveMode;
        }

        double effectiveBootMs = bootDurationMs is double b && double.IsFinite(b) && b > 0.0
            ? b
            : FixtureTimingCache.DefaultBootDurationPriorMs;
        double perWorkerWorkMs = totalEstimatedMs / Math.Max(1, maxActiveCap);
        if (perWorkerWorkMs < HybridBootCostMultiplier * effectiveBootMs)
        {
            return StaticWaveMode;
        }

        return HybridWaveMode;
    }

    private static ShardBucket[] OrderBucketsHeaviestFirst(ShardBucket[] buckets)
    {
        Array.Sort(buckets, static (a, b) =>
        {
            int weightCmp = b.CumulativeWeight.CompareTo(a.CumulativeWeight);
            if (weightCmp != 0)
            {
                return weightCmp;
            }

            int methodCmp = b.TotalMethodCount.CompareTo(a.TotalMethodCount);
            if (methodCmp != 0)
            {
                return methodCmp;
            }

            string aKey = a.Units.Count > 0 ? a.Units[0].SortKey : string.Empty;
            string bKey = b.Units.Count > 0 ? b.Units[0].SortKey : string.Empty;
            return StringComparer.Ordinal.Compare(aKey, bKey);
        });
        return buckets;
    }

    private static List<SchedulableUnit> ExpandIntoUnits(
        IReadOnlyList<DiscoveredFixtureTests> fixtures,
        ShardTimingPriors priors,
        ShardGranularity granularity,
        int splitThresholdSeconds,
        List<string> warnings)
    {
        var units = new List<SchedulableUnit>(fixtures.Count);
        var globallyAssignedFilters = new HashSet<string>(StringComparer.Ordinal);
        double thresholdMs = splitThresholdSeconds * 1000.0;

        foreach (DiscoveredFixtureTests fixture in fixtures)
        {
            List<MethodDescriptor> uniqueMethods = DeduplicateFixtureMethods(fixture, globallyAssignedFilters);
            if (uniqueMethods.Count == 0)
            {
                continue;
            }

            int totalMethodsInFixture = ResolveMethodCount(fixture, uniqueMethods.Count);
            bool isFullFixtureSlice = uniqueMethods.Count == totalMethodsInFixture;

            bool indivisible = fixture.HasDoNotSplitFixture ||
                               uniqueMethods.Count <= 1 ||
                               granularity == ShardGranularity.FixtureOnly;

            if (indivisible)
            {
                units.Add(BuildMultiMethodUnit(fixture, uniqueMethods, isFullFixtureSlice, priors));
                continue;
            }

            if (granularity == ShardGranularity.IsolatedDocMethods)
            {
                var isolatedMethods = new List<MethodDescriptor>();
                var nonIsolatedMethods = new List<MethodDescriptor>();

                foreach (MethodDescriptor method in uniqueMethods)
                {
                    if (string.Equals(method.CanonicalCategory, FixtureTimingCache.IsolatedDocCategoryKey, StringComparison.Ordinal))
                    {
                        isolatedMethods.Add(method);
                    }
                    else
                    {
                        nonIsolatedMethods.Add(method);
                    }
                }

                if (isolatedMethods.Count == 0)
                {
                    units.Add(BuildMultiMethodUnit(fixture, uniqueMethods, isFullFixtureSlice, priors));
                    continue;
                }

                foreach (MethodDescriptor isolated in isolatedMethods)
                {
                    units.Add(BuildSingleMethodUnit(fixture, isolated, priors));
                }

                if (nonIsolatedMethods.Count > 0)
                {
                    units.Add(BuildMultiMethodUnit(fixture, nonIsolatedMethods, isFullFixtureSlice: false, priors));
                }

                continue;
            }

            // ThresholdMethods: split fixtures whose estimated duration exceeds splitThresholdSeconds.
            double fixtureEstimateMs = EstimateFixtureDurationMs(fixture, uniqueMethods, isFullFixtureSlice, priors);
            if (fixtureEstimateMs > thresholdMs)
            {
                foreach (MethodDescriptor method in uniqueMethods)
                {
                    units.Add(BuildSingleMethodUnit(fixture, method, priors));
                }

                if (fixture.UsesTemplateCopyBaseline)
                {
                    warnings.Add(
                        $"ThresholdMethods split shared-baseline TestTemplateCopy fixture '{fixture.FixtureFullName}' " +
                        $"({fixtureEstimateMs / 1000.0:F1}s > {splitThresholdSeconds}s) into {uniqueMethods.Count} shards; " +
                        "each shard will open its own template copy.");
                }
            }
            else
            {
                units.Add(BuildMultiMethodUnit(fixture, uniqueMethods, isFullFixtureSlice, priors));
            }
        }

        return units;
    }

    private static List<MethodDescriptor> DeduplicateFixtureMethods(
        DiscoveredFixtureTests fixture,
        HashSet<string> globallyAssignedFilters)
    {
        var result = new List<MethodDescriptor>();
        var byFilter = new Dictionary<string, (string FullName, HashSet<string> Categories)>(StringComparer.Ordinal);
        var order = new List<string>();

        foreach (string rawMethodName in fixture.TestFullNames)
        {
            if (string.IsNullOrWhiteSpace(rawMethodName))
            {
                continue;
            }

            string ricaunFilter = Ecma335TestDiscovery.FormatRicaunMethodFilter(rawMethodName);
            if (globallyAssignedFilters.Contains(ricaunFilter))
            {
                continue;
            }

            if (!byFilter.TryGetValue(ricaunFilter, out (string FullName, HashSet<string> Categories) entry))
            {
                entry = (rawMethodName, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                byFilter[ricaunFilter] = entry;
                order.Add(ricaunFilter);
            }

            if (fixture.MethodCategories is not null &&
                fixture.MethodCategories.TryGetValue(rawMethodName, out IReadOnlyCollection<string>? methodCats) &&
                methodCats is not null)
            {
                entry.Categories.UnionWith(methodCats);
            }
            else if (fixture.FixtureCategories is not null)
            {
                entry.Categories.UnionWith(fixture.FixtureCategories);
            }
        }

        foreach (string filter in order)
        {
            globallyAssignedFilters.Add(filter);
            (string fullName, HashSet<string> categories) = byFilter[filter];
            string[] orderedCats = categories.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
            result.Add(new MethodDescriptor(
                fullName,
                filter,
                orderedCats,
                ResolveCanonicalCategory(orderedCats)));
        }

        return result;
    }

    private static SchedulableUnit BuildSingleMethodUnit(
        DiscoveredFixtureTests fixture,
        MethodDescriptor method,
        ShardTimingPriors priors)
    {
        bool hasTargetMethodTiming = TryGetPositiveFinite(
            priors.TargetMethodDurationsMs,
            method.FullName,
            out double targetMethodMs);

        double weight = hasTargetMethodTiming
            ? targetMethodMs
            : EstimateMethodDurationMs(method.FullName, method.CanonicalCategory, priors);

        return new SchedulableUnit(
            fixture,
            new[] { method },
            weight,
            hasTargetMethodTiming,
            method.FullName);
    }

    private static SchedulableUnit BuildMultiMethodUnit(
        DiscoveredFixtureTests fixture,
        IReadOnlyList<MethodDescriptor> methods,
        bool isFullFixtureSlice,
        ShardTimingPriors priors)
    {
        if (isFullFixtureSlice &&
            TryGetNonNegativeFinite(priors.TargetFixtureDurationsMs, fixture.FixtureFullName, out double cachedFixtureMs))
        {
            return new SchedulableUnit(
                fixture,
                methods,
                cachedFixtureMs,
                HasPositiveTargetTiming: cachedFixtureMs > 0.0,
                fixture.FixtureFullName);
        }

        double totalMs = 0.0;
        bool allMethodsPositiveInTarget = methods.Count > 0;
        foreach (MethodDescriptor method in methods)
        {
            if (TryGetPositiveFinite(priors.TargetMethodDurationsMs, method.FullName, out double targetMethodMs))
            {
                totalMs += targetMethodMs;
            }
            else
            {
                allMethodsPositiveInTarget = false;
                totalMs += EstimateMethodDurationMs(method.FullName, method.CanonicalCategory, priors);
            }
        }

        return new SchedulableUnit(
            fixture,
            methods,
            totalMs,
            allMethodsPositiveInTarget,
            methods.Count == 1 ? methods[0].FullName : fixture.FixtureFullName);
    }

    private static double EstimateFixtureDurationMs(
        DiscoveredFixtureTests fixture,
        IReadOnlyList<MethodDescriptor> uniqueMethods,
        bool isFullFixtureSlice,
        ShardTimingPriors priors)
    {
        if (isFullFixtureSlice &&
            TryGetPositiveFinite(priors.TargetFixtureDurationsMs, fixture.FixtureFullName, out double cachedFixtureMs))
        {
            return cachedFixtureMs;
        }

        double sum = 0.0;
        foreach (MethodDescriptor method in uniqueMethods)
        {
            sum += EstimateMethodDurationMs(method.FullName, method.CanonicalCategory, priors);
        }

        return sum;
    }

    private static bool TryGetPositiveFinite(
        IReadOnlyDictionary<string, double>? map,
        string key,
        out double value)
    {
        value = 0.0;
        if (map is null || !map.TryGetValue(key, out double raw))
        {
            return false;
        }

        if (double.IsFinite(raw) && raw > 0.0)
        {
            value = raw;
            return true;
        }

        return false;
    }

    private static bool TryGetNonNegativeFinite(
        IReadOnlyDictionary<string, double>? map,
        string key,
        out double value)
    {
        value = 0.0;
        if (map is null || !map.TryGetValue(key, out double raw))
        {
            return false;
        }

        if (double.IsFinite(raw) && raw >= 0.0)
        {
            value = raw;
            return true;
        }

        return false;
    }

    private static ShardBucket[] SelectMakespanOptimalBuckets(
        IReadOnlyList<SchedulableUnit> sortedUnits,
        int maxAutoShards)
    {
        ShardBucket[] maxBuckets = AssignLptBuckets(sortedUnits, maxAutoShards);
        double targetMakespan = GetMakespan(maxBuckets);
        double tolerance = Math.Max(1e-9, targetMakespan * 1e-12);

        for (int k = 1; k < maxAutoShards; k++)
        {
            ShardBucket[] candidateBuckets = AssignLptBuckets(sortedUnits, k);
            if (Math.Abs(GetMakespan(candidateBuckets) - targetMakespan) <= tolerance)
            {
                return candidateBuckets;
            }
        }

        return maxBuckets;
    }

    private static ShardBucket[] AssignLptBuckets(
        IReadOnlyList<SchedulableUnit> sortedUnits,
        int shardCount)
    {
        var buckets = new ShardBucket[shardCount];
        for (int i = 0; i < shardCount; i++)
        {
            buckets[i] = new ShardBucket(i);
        }

        foreach (SchedulableUnit item in sortedUnits)
        {
            ShardBucket target = SelectLeastLoadedBucket(buckets);
            target.Add(item);
        }

        return buckets;
    }

    private static double GetMakespan(ShardBucket[] buckets)
    {
        double maxWeight = 0.0;
        foreach (ShardBucket bucket in buckets)
        {
            if (bucket.CumulativeWeight > maxWeight)
            {
                maxWeight = bucket.CumulativeWeight;
            }
        }

        return maxWeight;
    }

    private static int ResolveMethodCount(DiscoveredFixtureTests fixture, int fallbackCount)
    {
        int rawCount = fixture.TotalMethodsInFixture > 0
            ? fixture.TotalMethodsInFixture
            : fallbackCount;
        return Math.Max(1, rawCount);
    }

    private static ShardBucket SelectLeastLoadedBucket(ShardBucket[] buckets)
    {
        ShardBucket best = buckets[0];
        for (int i = 1; i < buckets.Length; i++)
        {
            ShardBucket candidate = buckets[i];
            int weightCmp = candidate.CumulativeWeight.CompareTo(best.CumulativeWeight);
            if (weightCmp < 0)
            {
                best = candidate;
                continue;
            }

            if (weightCmp == 0 && candidate.TotalMethodCount < best.TotalMethodCount)
            {
                best = candidate;
            }
        }

        return best;
    }

    private sealed record MethodDescriptor(
        string FullName,
        string RicaunFilter,
        IReadOnlyCollection<string> Categories,
        string? CanonicalCategory);

    private sealed record SchedulableUnit(
        DiscoveredFixtureTests SourceFixture,
        IReadOnlyList<MethodDescriptor> Methods,
        double Weight,
        bool HasPositiveTargetTiming,
        string SortKey);

    private sealed class ShardBucket
    {
        public ShardBucket(int shardIndex)
        {
            ShardIndex = shardIndex;
        }

        public int ShardIndex { get; }

        public List<SchedulableUnit> Units { get; } = new();

        public double CumulativeWeight { get; private set; }

        public int TotalMethodCount { get; private set; }

        public void Add(SchedulableUnit item)
        {
            Units.Add(item);
            CumulativeWeight += item.Weight;
            TotalMethodCount += item.Methods.Count;
        }

        public TestShardPlan ToPlan(int? overrideShardIndex = null)
        {
            var filters = new List<string>();
            var seenFilters = new HashSet<string>(StringComparer.Ordinal);
            var fixtureOrder = new List<string>();
            var fixtureGroups = new Dictionary<string, FixtureSliceAccumulator>(StringComparer.Ordinal);

            foreach (SchedulableUnit unit in Units)
            {
                string fixtureName = unit.SourceFixture.FixtureFullName;
                if (!fixtureGroups.TryGetValue(fixtureName, out FixtureSliceAccumulator? acc))
                {
                    acc = new FixtureSliceAccumulator(unit.SourceFixture);
                    fixtureGroups[fixtureName] = acc;
                    fixtureOrder.Add(fixtureName);
                }

                foreach (MethodDescriptor method in unit.Methods)
                {
                    acc.AddMethod(method);
                    if (seenFilters.Add(method.RicaunFilter))
                    {
                        filters.Add(method.RicaunFilter);
                    }
                }
            }

            var fixtures = new List<DiscoveredFixtureTests>(fixtureOrder.Count);
            foreach (string fixtureName in fixtureOrder)
            {
                fixtures.Add(fixtureGroups[fixtureName].Build());
            }

            return new TestShardPlan(
                overrideShardIndex ?? ShardIndex,
                fixtures,
                filters,
                CumulativeWeight,
                TotalMethodCount);
        }
    }

    private sealed class FixtureSliceAccumulator
    {
        private readonly DiscoveredFixtureTests _source;
        private readonly List<string> _methods = new();
        private readonly HashSet<string> _seenMethods = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyCollection<string>> _methodCategories = new(StringComparer.Ordinal);

        public FixtureSliceAccumulator(DiscoveredFixtureTests source)
        {
            _source = source;
        }

        public void AddMethod(MethodDescriptor method)
        {
            if (_seenMethods.Add(method.FullName))
            {
                _methods.Add(method.FullName);
            }

            if (method.Categories.Count > 0)
            {
                _methodCategories[method.FullName] = method.Categories;
            }
        }

        public DiscoveredFixtureTests Build()
        {
            return new DiscoveredFixtureTests(
                _source.FixtureFullName,
                _methods,
                _source.TotalMethodsInFixture,
                _source.HasDoNotSplitFixture,
                _methodCategories.Count > 0 ? _methodCategories : _source.MethodCategories,
                _source.FixtureCategories,
                _source.UsesTemplateCopyBaseline);
        }
    }
}
