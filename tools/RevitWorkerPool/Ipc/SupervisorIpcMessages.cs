using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Sharding;

namespace RevitWorkerPool.Ipc;

/// <summary>
/// Well-known control IPC commands handled by the Worker Pool supervisor.
/// </summary>
public static class SupervisorIpcCommands
{
    public const string Ping = "ping";
    public const string Warm = "warm";
    public const string Run = "run";
    public const string Status = "status";
    public const string Drain = "drain";
    public const string SetMaxWorkers = "setMaxWorkers";
    public const string SetMaxConcurrentBoots = "setMaxConcurrentBoots";
    public const string SetHeartbeatSeconds = "setHeartbeatSeconds";
}

/// <summary>
/// Envelope discriminators used in opt-in NDJSON streaming (<c>--stream-progress</c>).
/// </summary>
public static class SupervisorIpcStreamTypes
{
    public const string Progress = "progress";
    public const string Result = "result";
}

/// <summary>
/// Well-known <see cref="ProgressEvent.Kind"/> values emitted during streaming execution.
/// </summary>
public static class ProgressEventKinds
{
    public const string Plan = "plan";
    public const string ShardStarted = "shardStarted";
    public const string ShardCompleted = "shardCompleted";
    public const string Failure = "failure";
    public const string Heartbeat = "heartbeat";
}

/// <summary>
/// Structured progress milestone, failure/timeout diagnostic, or heartbeat event
/// streamed over control IPC and <c>RevitWorkerPool run --stream-progress</c>.
/// </summary>
public sealed class ProgressEvent
{
    [JsonProperty("kind")]
    public required string Kind { get; init; }

    [JsonProperty("timestampUtc")]
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;

    [JsonProperty("runId", NullValueHandling = NullValueHandling.Ignore)]
    public string? RunId { get; init; }

    [JsonProperty("version", NullValueHandling = NullValueHandling.Ignore)]
    public int? Version { get; init; }

    // plan fields
    [JsonProperty("unitCount", NullValueHandling = NullValueHandling.Ignore)]
    public int? UnitCount { get; init; }

    [JsonProperty("fixtureCount", NullValueHandling = NullValueHandling.Ignore)]
    public int? FixtureCount { get; init; }

    [JsonProperty("shardCount", NullValueHandling = NullValueHandling.Ignore)]
    public int? ShardCount { get; init; }

    [JsonProperty("waveMode", NullValueHandling = NullValueHandling.Ignore)]
    public string? WaveMode { get; init; }

    [JsonProperty("activeCap", NullValueHandling = NullValueHandling.Ignore)]
    public int? ActiveCap { get; init; }

    [JsonProperty("maxConcurrentBoots", NullValueHandling = NullValueHandling.Ignore)]
    public int? MaxConcurrentBoots { get; init; }

    [JsonProperty("granularity", NullValueHandling = NullValueHandling.Ignore)]
    public string? Granularity { get; init; }

    [JsonProperty("warnings", NullValueHandling = NullValueHandling.Ignore)]
    public IReadOnlyList<string>? Warnings { get; init; }

    // shardStarted / shardCompleted / failure shared fields
    [JsonProperty("shardIndex", NullValueHandling = NullValueHandling.Ignore)]
    public int? ShardIndex { get; init; }

    [JsonProperty("workerId", NullValueHandling = NullValueHandling.Ignore)]
    public string? WorkerId { get; init; }

    [JsonProperty("testCount", NullValueHandling = NullValueHandling.Ignore)]
    public int? TestCount { get; init; }

    [JsonProperty("estimatedMs", NullValueHandling = NullValueHandling.Ignore)]
    public double? EstimatedMs { get; init; }

    // shardCompleted fields
    [JsonProperty("actualMs", NullValueHandling = NullValueHandling.Ignore)]
    public double? ActualMs { get; init; }

    [JsonProperty("passed", NullValueHandling = NullValueHandling.Ignore)]
    public int? Passed { get; init; }

    [JsonProperty("failed", NullValueHandling = NullValueHandling.Ignore)]
    public int? Failed { get; init; }

    [JsonProperty("skipped", NullValueHandling = NullValueHandling.Ignore)]
    public int? Skipped { get; init; }

    [JsonProperty("status", NullValueHandling = NullValueHandling.Ignore)]
    public string? Status { get; init; }

    // failure fields
    [JsonProperty("testName", NullValueHandling = NullValueHandling.Ignore)]
    public string? TestName { get; init; }

    [JsonProperty("reason", NullValueHandling = NullValueHandling.Ignore)]
    public string? Reason { get; init; }

    [JsonProperty("timeoutKind", NullValueHandling = NullValueHandling.Ignore)]
    public string? TimeoutKind { get; init; }

    [JsonProperty("lastCompletedTest", NullValueHandling = NullValueHandling.Ignore)]
    public string? LastCompletedTest { get; init; }

    [JsonProperty("silentDurationMs", NullValueHandling = NullValueHandling.Ignore)]
    public double? SilentDurationMs { get; init; }

    [JsonProperty("unexecutedTests", NullValueHandling = NullValueHandling.Ignore)]
    public IReadOnlyList<string>? UnexecutedTests { get; init; }

    // heartbeat fields
    [JsonProperty("completedTests", NullValueHandling = NullValueHandling.Ignore)]
    public int? CompletedTests { get; init; }

    [JsonProperty("totalTests", NullValueHandling = NullValueHandling.Ignore)]
    public int? TotalTests { get; init; }

    [JsonProperty("activeWorkers", NullValueHandling = NullValueHandling.Ignore)]
    public int? ActiveWorkers { get; init; }

    [JsonProperty("bootingWorkers", NullValueHandling = NullValueHandling.Ignore)]
    public int? BootingWorkers { get; init; }

    [JsonProperty("queuedShards", NullValueHandling = NullValueHandling.Ignore)]
    public int? QueuedShards { get; init; }

    [JsonProperty("elapsedSec", NullValueHandling = NullValueHandling.Ignore)]
    public double? ElapsedSec { get; init; }

    [JsonProperty("etaSec", NullValueHandling = NullValueHandling.Ignore)]
    public double? EtaSec { get; init; }
}

/// <summary>
/// NDJSON envelope emitted for incremental progress events.
/// </summary>
public sealed class ProgressStreamEnvelope
{
    [JsonProperty("type")]
    public string Type { get; init; } = SupervisorIpcStreamTypes.Progress;

    [JsonProperty("event")]
    public required ProgressEvent Event { get; init; }
}

/// <summary>
/// NDJSON final envelope emitted by <c>RevitWorkerPool run --stream-progress</c>.
/// </summary>
public sealed class ResultStreamEnvelope
{
    [JsonProperty("type")]
    public string Type { get; init; } = SupervisorIpcStreamTypes.Result;

    [JsonProperty("runResult")]
    public required OneShotRunResult RunResult { get; init; }
}

/// <summary>
/// Newline-delimited JSON request sent from CLI callers to the Worker Pool supervisor.
/// </summary>
public sealed class SupervisorIpcRequest
{
    [JsonProperty("requestId")]
    public string RequestId { get; init; } = Guid.NewGuid().ToString("N");

    [JsonProperty("command")]
    public required string Command { get; init; }

    [JsonProperty("version")]
    public int? Version { get; init; }

    [JsonProperty("count")]
    public int? Count { get; init; }

    [JsonProperty("bootTimeoutSeconds")]
    public double? BootTimeoutSeconds { get; init; }

    [JsonProperty("whenIdle")]
    public bool WhenIdle { get; init; }

    [JsonProperty("force")]
    public bool Force { get; init; }

    [JsonProperty("maxWorkers")]
    public int? MaxWorkers { get; init; }

    [JsonProperty("maxConcurrentBoots", NullValueHandling = NullValueHandling.Ignore)]
    public int? MaxConcurrentBoots { get; init; }

    [JsonProperty("heartbeatSeconds", NullValueHandling = NullValueHandling.Ignore)]
    public int? HeartbeatSeconds { get; init; }

    [JsonProperty("streamProgress")]
    public bool StreamProgress { get; init; }

    [JsonProperty("runId", NullValueHandling = NullValueHandling.Ignore)]
    public string? RunId { get; init; }

    [JsonProperty("run")]
    public SupervisorRunPayload? Run { get; init; }
}

/// <summary>
/// Payload for an IPC <c>run</c> command.
/// </summary>
public sealed class SupervisorRunPayload
{
    [JsonProperty("version")]
    public int Version { get; init; }

    [JsonProperty("assemblyPath")]
    public required string AssemblyPath { get; init; }

    [JsonProperty("trxPath")]
    public required string TrxPath { get; init; }

    [JsonProperty("filters")]
    public IReadOnlyList<string> Filters { get; init; } = Array.Empty<string>();

    [JsonProperty("category")]
    public string? Category { get; init; }

    [JsonProperty("categories")]
    public IReadOnlyList<string> Categories { get; init; } = Array.Empty<string>();

    [JsonProperty("bootTimeoutSeconds")]
    public double BootTimeoutSeconds { get; init; } = 120;

    [JsonProperty("inactivityTimeoutSeconds")]
    public double InactivityTimeoutSeconds { get; init; } = 600;

    [JsonProperty("executionTimeoutSeconds")]
    public double ExecutionTimeoutSeconds { get; init; } = 3600;

    [JsonProperty("workerId")]
    public string? WorkerId { get; init; }

    [JsonProperty("projectRoot")]
    public string? ProjectRoot { get; init; }

    [JsonProperty("shards")]
    public int? Shards { get; init; }

    [JsonProperty("diagnostics")]
    public bool Diagnostics { get; init; }

    [JsonProperty("shardGranularity")]
    public string ShardGranularity { get; init; } = nameof(Sharding.ShardGranularity.IsolatedDocMethods);

    [JsonProperty("splitThresholdSeconds")]
    public int SplitThresholdSeconds { get; init; } = DurationWeightedLptSharder.DefaultSplitThresholdSeconds;

    [JsonProperty("heartbeatSeconds", NullValueHandling = NullValueHandling.Ignore)]
    public int? HeartbeatSeconds { get; init; }

    [JsonProperty("runId", NullValueHandling = NullValueHandling.Ignore)]
    public string? RunId { get; init; }

    [JsonProperty("telemetryHistoryCap", NullValueHandling = NullValueHandling.Ignore)]
    public int? TelemetryHistoryCap { get; init; }
}

/// <summary>
/// Newline-delimited JSON response returned by the Worker Pool supervisor.
/// </summary>
public sealed class SupervisorIpcResponse
{
    [JsonProperty("type")]
    public string Type { get; init; } = SupervisorIpcStreamTypes.Result;

    [JsonProperty("requestId")]
    public string RequestId { get; init; } = string.Empty;

    [JsonProperty("success")]
    public bool Success { get; init; }

    [JsonProperty("exitCode")]
    public int ExitCode { get; init; }

    [JsonProperty("error")]
    public string? Error { get; init; }

    [JsonProperty("isDraining")]
    public bool IsDraining { get; init; }

    [JsonProperty("isDrainingWhenIdle")]
    public bool IsDrainingWhenIdle { get; init; }

    [JsonProperty("status")]
    public PoolStatusSnapshot? Status { get; init; }

    [JsonProperty("warmResult")]
    public WarmResult? WarmResult { get; init; }

    [JsonProperty("runResult")]
    public OneShotRunResult? RunResult { get; init; }

    [JsonProperty("drainResult")]
    public DrainResult? DrainResult { get; init; }

    [JsonProperty("scaleResult")]
    public ScaleResult? ScaleResult { get; init; }

    [JsonProperty("heartbeatResult", NullValueHandling = NullValueHandling.Ignore)]
    public HeartbeatResult? HeartbeatResult { get; init; }
}

/// <summary>
/// Live aggregate and per-version worker pool counts returned by <c>status</c>.
/// </summary>
public sealed class PoolStatusSnapshot
{
    [JsonProperty("running")]
    public bool Running { get; init; } = true;

    [JsonProperty("supervisorPid")]
    public int SupervisorPid { get; init; }

    [JsonProperty("pipeName")]
    public string PipeName { get; init; } = string.Empty;

    [JsonProperty("shimEnabled")]
    public bool ShimEnabled { get; init; }

    [JsonProperty("draining")]
    public bool Draining { get; init; }

    [JsonProperty("drainingWhenIdle")]
    public bool DrainingWhenIdle { get; init; }

    [JsonProperty("booting")]
    public int Booting { get; init; }

    [JsonProperty("readyStandby")]
    public int ReadyStandby { get; init; }

    [JsonProperty("active")]
    public int Active { get; init; }

    [JsonProperty("totalResident")]
    public int TotalResident { get; init; }

    [JsonProperty("activeCap")]
    public int ActiveCap { get; init; }

    [JsonProperty("admissionFloor")]
    public int AdmissionFloor { get; init; }

    [JsonProperty("maxConcurrentBoots")]
    public int MaxConcurrentBoots { get; init; }

    [JsonProperty("availableMemoryBytes")]
    public ulong AvailableMemoryBytes { get; init; }

    [JsonProperty("effectiveAvailableMemoryBytes")]
    public ulong EffectiveAvailableMemoryBytes { get; init; }

    [JsonProperty("ramAdmissionAllowed")]
    public bool RamAdmissionAllowed { get; init; }

    [JsonProperty("bootThrottled")]
    public bool BootThrottled { get; init; }

    [JsonProperty("queuedRuns")]
    public int QueuedRuns { get; init; }

    [JsonProperty("activeRuns")]
    public int ActiveRuns { get; init; }

    [JsonProperty("activeWarmCalls")]
    public int ActiveWarmCalls { get; init; }

    [JsonProperty("lastActivityUtc")]
    public DateTimeOffset LastActivityUtc { get; init; }

    [JsonProperty("versions")]
    public IReadOnlyDictionary<int, VersionWorkerStatus> Versions { get; init; } =
        new Dictionary<int, VersionWorkerStatus>();
}

/// <summary>
/// Per-Revit-version worker counts inside <see cref="PoolStatusSnapshot"/>.
/// </summary>
public sealed class VersionWorkerStatus
{
    [JsonProperty("version")]
    public int Version { get; init; }

    [JsonProperty("standbyTarget")]
    public int StandbyTarget { get; init; }

    [JsonProperty("booting")]
    public int Booting { get; init; }

    [JsonProperty("readyStandby")]
    public int ReadyStandby { get; init; }

    [JsonProperty("active")]
    public int Active { get; init; }

    [JsonProperty("totalResident")]
    public int TotalResident { get; init; }
}

/// <summary>
/// Result returned from a supervisor <c>warm</c> request.
/// </summary>
public sealed class WarmResult
{
    [JsonProperty("success")]
    public bool Success { get; init; }

    [JsonProperty("exitCode")]
    public int ExitCode { get; init; }

    [JsonProperty("version")]
    public int Version { get; init; }

    [JsonProperty("targetCount")]
    public int TargetCount { get; init; }

    [JsonProperty("readyCount")]
    public int ReadyCount { get; init; }

    [JsonProperty("lockedDesktop")]
    public bool LockedDesktop { get; init; }

    [JsonProperty("error")]
    public string? Error { get; init; }

    [JsonProperty("status")]
    public PoolStatusSnapshot? Status { get; init; }
}

/// <summary>
/// Result returned from a supervisor <c>drain</c> request.
/// </summary>
public sealed class DrainResult
{
    [JsonProperty("success")]
    public bool Success { get; init; }

    [JsonProperty("exitCode")]
    public int ExitCode { get; init; }

    [JsonProperty("terminatedWorkers")]
    public int TerminatedWorkers { get; init; }

    [JsonProperty("activeRuns")]
    public int ActiveRuns { get; init; }

    [JsonProperty("queuedRuns")]
    public int QueuedRuns { get; init; }

    [JsonProperty("activeWarmCalls")]
    public int ActiveWarmCalls { get; init; }

    [JsonProperty("drainingWhenIdle")]
    public bool DrainingWhenIdle { get; init; }

    [JsonProperty("error")]
    public string? Error { get; init; }

    [JsonProperty("status")]
    public PoolStatusSnapshot? Status { get; init; }
}

/// <summary>
/// Result returned from a supervisor <c>setMaxWorkers</c> / <c>scale</c> request.
/// </summary>
public sealed class ScaleResult
{
    [JsonProperty("success")]
    public bool Success { get; init; }

    [JsonProperty("exitCode")]
    public int ExitCode { get; init; }

    [JsonProperty("previousCap")]
    public int PreviousCap { get; init; }

    [JsonProperty("activeCap")]
    public int ActiveCap { get; init; }

    [JsonProperty("error")]
    public string? Error { get; init; }

    [JsonProperty("status")]
    public PoolStatusSnapshot? Status { get; init; }
}

/// <summary>
/// Result returned from a supervisor <c>setHeartbeatSeconds</c> / <c>heartbeat</c> request.
/// </summary>
public sealed class HeartbeatResult
{
    [JsonProperty("success")]
    public bool Success { get; init; }

    [JsonProperty("exitCode")]
    public int ExitCode { get; init; }

    [JsonProperty("previousHeartbeatSeconds")]
    public int PreviousHeartbeatSeconds { get; init; }

    [JsonProperty("heartbeatSeconds")]
    public int HeartbeatSeconds { get; init; }

    [JsonProperty("runId", NullValueHandling = NullValueHandling.Ignore)]
    public string? RunId { get; init; }

    [JsonProperty("updatedRuns")]
    public int UpdatedRuns { get; init; }

    [JsonProperty("error")]
    public string? Error { get; init; }

    [JsonProperty("status")]
    public PoolStatusSnapshot? Status { get; init; }
}
