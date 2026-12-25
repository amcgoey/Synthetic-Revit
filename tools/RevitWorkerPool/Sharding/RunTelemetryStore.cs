using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitWorkerPool.Sharding;

/// <summary>
/// Persists crash-safe, mutex-protected rotating Worker Pool run telemetry
/// (<c>telemetry_runs.jsonl</c>, pruned strictly to the latest <c>N</c> records, default <c>50</c>)
/// and TFM-disambiguated per-run snapshots (<c>telemetry_&lt;ver&gt;[_&lt;tfm&gt;].json</c>)
/// reusing <see cref="FixtureTimingCache"/>'s Win32 mutex and atomic temp-file swap helpers.
/// </summary>
public sealed class RunTelemetryStore
{
    public const int DefaultHistoryCap = 50;
    public const int MinHistoryCap = 1;
    public const string HistoryFileName = "telemetry_runs.jsonl";
    public const string DefaultMutexPrefix = @"Local\Synthetic_TelemetryRuns_";
    public const string DefaultSnapshotMutexPrefix = @"Local\Synthetic_TelemetrySnapshot_";

    private const int IoRetryCount = 5;

    private static readonly Regex ResultsTrxStemRegex = new(
        @"^results_(?<ver>\d+)(?:_(?<tfm>.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Action<string>? _diagnosticLogger;

    public RunTelemetryStore(
        string? rootDirectory = null,
        Action<string>? diagnosticLogger = null)
    {
        RootDirectory = ResolveRootDirectory(rootDirectory);
        _diagnosticLogger = diagnosticLogger;
    }

    public string RootDirectory { get; }

    public string HistoryFilePath => Path.Combine(RootDirectory, HistoryFileName);

    /// <summary>
    /// Appends <paramref name="record"/> to <c>telemetry_runs.jsonl</c> under a named Win32 mutex
    /// (treating <see cref="System.Threading.AbandonedMutexException"/> as acquired), skips any
    /// corrupt existing lines with a warning, prunes strictly to the latest <paramref name="historyCap"/>
    /// records, and atomically swaps the file into place.
    /// </summary>
    public void AppendRunRecord(RunTelemetryRecord record, int historyCap = DefaultHistoryCap)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (historyCap < MinHistoryCap)
        {
            throw new ArgumentOutOfRangeException(
                nameof(historyCap),
                historyCap,
                $"Telemetry history cap must be >= {MinHistoryCap}.");
        }

        string filePath = HistoryFilePath;
        FixtureTimingCache.WithFileMutex(
            filePath,
            () =>
            {
                List<string> validLines = ReadValidJsonLinesUnlocked(filePath);
                string serialized = JsonConvert.SerializeObject(record, Formatting.None);
                validLines.Add(serialized);

                if (validLines.Count > historyCap)
                {
                    int skipCount = validLines.Count - historyCap;
                    validLines.RemoveRange(0, skipCount);
                }

                string content = validLines.Count == 0
                    ? string.Empty
                    : string.Join("\n", validLines) + "\n";

                FixtureTimingCache.WriteTextAtomicallyUnlocked(filePath, content);
            },
            DefaultMutexPrefix);
    }

    /// <summary>
    /// Reads all valid run records from <c>telemetry_runs.jsonl</c>, skipping corrupt lines with a warning.
    /// </summary>
    public IReadOnlyList<RunTelemetryRecord> ReadRunRecords()
    {
        string filePath = HistoryFilePath;
        return FixtureTimingCache.WithFileMutex(
            filePath,
            () => ReadRecordsUnlocked(filePath),
            DefaultMutexPrefix);
    }

    /// <summary>
    /// Resolves the TFM-disambiguated per-run snapshot filename (<c>telemetry_&lt;ver&gt;[_&lt;tfm&gt;].json</c>)
    /// alongside <paramref name="trxPath"/> so multi-TFM runs never clobber each other.
    /// </summary>
    public static (string SnapshotPath, string? Tfm) ResolveSnapshotPath(int revitVersion, string trxPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trxPath);

        string fullTrxPath = Path.GetFullPath(trxPath);
        string directory = Path.GetDirectoryName(fullTrxPath) ?? Directory.GetCurrentDirectory();
        string stem = Path.GetFileNameWithoutExtension(fullTrxPath);

        string? tfm = null;
        string fileName = $"telemetry_{revitVersion}.json";

        Match match = ResultsTrxStemRegex.Match(stem);
        if (match.Success)
        {
            string versionToken = match.Groups["ver"].Value;
            if (int.TryParse(versionToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedVer) &&
                parsedVer == revitVersion)
            {
                if (match.Groups["tfm"].Success && !string.IsNullOrWhiteSpace(match.Groups["tfm"].Value))
                {
                    tfm = match.Groups["tfm"].Value.Trim();
                    fileName = $"telemetry_{revitVersion}_{tfm}.json";
                }
            }
        }

        return (Path.Combine(directory, fileName), tfm);
    }

    /// <summary>
    /// Atomically writes a per-run telemetry snapshot alongside <paramref name="trxPath"/>
    /// using a TFM-disambiguated filename (<c>telemetry_&lt;ver&gt;[_&lt;tfm&gt;].json</c>).
    /// </summary>
    public string WriteSnapshot(RunTelemetryRecord record, string trxPath)
    {
        ArgumentNullException.ThrowIfNull(record);

        (string snapshotPath, string? tfm) = ResolveSnapshotPath(record.RevitVersion, trxPath);
        if (record.Tfm is null && tfm is not null)
        {
            record.Tfm = tfm;
        }

        if (string.IsNullOrWhiteSpace(record.TelemetrySnapshotPath))
        {
            record.TelemetrySnapshotPath = snapshotPath;
        }

        string json = JsonConvert.SerializeObject(record, Formatting.Indented);
        FixtureTimingCache.WithFileMutex(
            snapshotPath,
            () => FixtureTimingCache.WriteTextAtomicallyUnlocked(snapshotPath, json),
            DefaultSnapshotMutexPrefix);

        return snapshotPath;
    }

    /// <summary>
    /// Computes idle skew percentage (<c>(max - avg) / max * 100</c>) across dispatched shard durations.
    /// Returns <c>0.0</c> for single-shard or zero-duration runs.
    /// </summary>
    public static double ComputeIdleSkewPct(IReadOnlyList<double> shardDurationsMs)
    {
        if (shardDurationsMs is null || shardDurationsMs.Count <= 1)
        {
            return 0.0;
        }

        double maxMs = 0.0;
        double sumMs = 0.0;
        int count = 0;

        foreach (double raw in shardDurationsMs)
        {
            if (!double.IsFinite(raw) || raw < 0.0)
            {
                continue;
            }

            if (raw > maxMs)
            {
                maxMs = raw;
            }

            sumMs += raw;
            count++;
        }

        if (count <= 1 || maxMs <= 0.0)
        {
            return 0.0;
        }

        double avgMs = sumMs / count;
        double skew = ((maxMs - avgMs) / maxMs) * 100.0;
        return Math.Round(Math.Clamp(skew, 0.0, 100.0), 2);
    }

    private List<RunTelemetryRecord> ReadRecordsUnlocked(string filePath)
    {
        var records = new List<RunTelemetryRecord>();
        foreach (string line in ReadValidJsonLinesUnlocked(filePath))
        {
            try
            {
                RunTelemetryRecord? parsed = JsonConvert.DeserializeObject<RunTelemetryRecord>(line);
                if (parsed is not null)
                {
                    records.Add(parsed);
                }
            }
            catch (JsonException ex)
            {
                _diagnosticLogger?.Invoke(
                    $"[telemetry] Warning: skipping corrupt record in '{filePath}': {ex.Message}");
            }
        }

        return records;
    }

    private List<string> ReadValidJsonLinesUnlocked(string filePath)
    {
        var validLines = new List<string>();
        if (!File.Exists(filePath))
        {
            return validLines;
        }

        string rawContent = string.Empty;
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
                rawContent = reader.ReadToEnd();
                break;
            }
            catch (FileNotFoundException)
            {
                return validLines;
            }
            catch (DirectoryNotFoundException)
            {
                return validLines;
            }
            catch (IOException ex) when (attempt < IoRetryCount - 1)
            {
                _diagnosticLogger?.Invoke(
                    $"[telemetry] Retrying read of '{filePath}' after transient I/O error: {ex.Message}");
                System.Threading.Thread.Sleep(10 * (attempt + 1));
            }
        }

        if (string.IsNullOrEmpty(rawContent))
        {
            return validLines;
        }

        string[] lines = rawContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            try
            {
                JToken token = JToken.Parse(line);
                if (token.Type != JTokenType.Object)
                {
                    _diagnosticLogger?.Invoke(
                        $"[telemetry] Warning: skipping non-object line {i + 1} in '{filePath}'.");
                    continue;
                }

                validLines.Add(token.ToString(Formatting.None));
            }
            catch (JsonException ex)
            {
                _diagnosticLogger?.Invoke(
                    $"[telemetry] Warning: skipping corrupt line {i + 1} in '{filePath}': {ex.Message}");
            }
        }

        return validLines;
    }

    private static string ResolveRootDirectory(string? rootDirectory)
    {
        if (!string.IsNullOrWhiteSpace(rootDirectory))
        {
            return Path.GetFullPath(rootDirectory);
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
/// Structured telemetry record persisted per Worker Pool run into
/// <c>telemetry_runs.jsonl</c> and per-TFM <c>telemetry_&lt;ver&gt;[_&lt;tfm&gt;].json</c>.
/// </summary>
public sealed class RunTelemetryRecord
{
    [JsonProperty("runId")]
    public string RunId { get; set; } = string.Empty;

    [JsonProperty("timestampUtc")]
    public DateTimeOffset TimestampUtc { get; set; }

    [JsonProperty("revitVersion")]
    public int RevitVersion { get; set; }

    [JsonProperty("tfm")]
    public string? Tfm { get; set; }

    [JsonProperty("shardGranularity")]
    public string ShardGranularity { get; set; } = string.Empty;

    [JsonProperty("splitThresholdSeconds")]
    public int SplitThresholdSeconds { get; set; }

    [JsonProperty("waveMode")]
    public string WaveMode { get; set; } = DurationWeightedLptSharder.StaticWaveMode;

    [JsonProperty("activeCap")]
    public int ActiveCap { get; set; }

    [JsonProperty("maxConcurrentBoots")]
    public int MaxConcurrentBoots { get; set; }

    [JsonProperty("shardCount")]
    public int ShardCount { get; set; }

    [JsonProperty("unitCount")]
    public int UnitCount { get; set; }

    [JsonProperty("totalTests")]
    public int TotalTests { get; set; }

    [JsonProperty("passed")]
    public int Passed { get; set; }

    [JsonProperty("failed")]
    public int Failed { get; set; }

    [JsonProperty("skipped")]
    public int Skipped { get; set; }

    [JsonProperty("zeroMatches")]
    public bool ZeroMatches { get; set; }

    [JsonProperty("makespanMs")]
    public double MakespanMs { get; set; }

    [JsonProperty("sumTestDurationMs")]
    public double SumTestDurationMs { get; set; }

    [JsonProperty("idleSkewPct")]
    public double IdleSkewPct { get; set; }

    [JsonProperty("bootMinMs")]
    public double? BootMinMs { get; set; }

    [JsonProperty("bootAvgMs")]
    public double? BootAvgMs { get; set; }

    [JsonProperty("bootMaxMs")]
    public double? BootMaxMs { get; set; }

    [JsonProperty("queueWaitAvgMs")]
    public double? QueueWaitAvgMs { get; set; }

    [JsonProperty("ramMinBytes")]
    public ulong? RamMinBytes { get; set; }

    [JsonProperty("ramAvgBytes")]
    public ulong? RamAvgBytes { get; set; }

    [JsonProperty("prePipeRetryCount")]
    public int PrePipeRetryCount { get; set; }

    [JsonProperty("inactivityTimeoutCount")]
    public int InactivityTimeoutCount { get; set; }

    [JsonProperty("hardTimeoutCount")]
    public int HardTimeoutCount { get; set; }

    [JsonProperty("exitCode")]
    public int ExitCode { get; set; }

    [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)]
    public string? Error { get; set; }

    [JsonProperty("telemetrySnapshotPath", NullValueHandling = NullValueHandling.Ignore)]
    public string? TelemetrySnapshotPath { get; set; }

    [JsonProperty("shards")]
    public IReadOnlyList<ShardTelemetryRecord> Shards { get; set; } = Array.Empty<ShardTelemetryRecord>();
}

/// <summary>
/// Per-shard telemetry details included inside <see cref="RunTelemetryRecord.Shards"/>.
/// </summary>
public sealed class ShardTelemetryRecord
{
    [JsonProperty("shardIndex")]
    public int ShardIndex { get; set; }

    [JsonProperty("workerId")]
    public string? WorkerId { get; set; }

    [JsonProperty("estimatedMs")]
    public double EstimatedMs { get; set; }

    [JsonProperty("actualMs")]
    public double ActualMs { get; set; }

    [JsonProperty("testCount")]
    public int TestCount { get; set; }

    [JsonProperty("bootMs")]
    public double? BootMs { get; set; }

    [JsonProperty("queueWaitMs")]
    public double? QueueWaitMs { get; set; }

    [JsonProperty("status")]
    public string Status { get; set; } = string.Empty;

    [JsonProperty("timeoutKind")]
    public string? TimeoutKind { get; set; }

    [JsonProperty("lastCompletedTest")]
    public string? LastCompletedTest { get; set; }

    [JsonProperty("unexecutedTests")]
    public IReadOnlyList<string> UnexecutedTests { get; set; } = Array.Empty<string>();
}
