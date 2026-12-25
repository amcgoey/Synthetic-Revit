using System;
using System.Collections.Generic;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Sharding;

namespace RevitWorkerPool.Execution;

/// <summary>
/// Options controlling a test execution against a single worker or the Worker Pool supervisor.
/// </summary>
public sealed class OneShotRunOptions
{
    public int RevitVersion { get; init; }

    public required string AssemblyPath { get; init; }

    public required string TrxPath { get; init; }

    public IReadOnlyList<string> Filters { get; init; } = Array.Empty<string>();

    public string? Category { get; init; }

    public IReadOnlyList<string> Categories { get; init; } = Array.Empty<string>();

    public static readonly TimeSpan DefaultBootTimeout = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan DefaultInactivityTimeout = TimeSpan.FromSeconds(600);
    public static readonly TimeSpan DefaultExecutionTimeout = TimeSpan.FromSeconds(3600);

    public TimeSpan BootTimeout { get; init; } = DefaultBootTimeout;

    public TimeSpan InactivityTimeout { get; init; } = DefaultInactivityTimeout;

    public TimeSpan ExecutionTimeout { get; init; } = DefaultExecutionTimeout;

    public string? WorkerId { get; init; }

    public string? ProjectRoot { get; init; }

    public int? Shards { get; init; }

    public string PipeName { get; init; } = SupervisorIpcConstants.DefaultPipeName;

    public int IdleTtlMinutes { get; init; } = SupervisorIpcConstants.DefaultIdleTtlMinutes;

    public int? MaxWorkers { get; init; }

    public int? ExplicitMaxWorkers { get; init; }

    public int? MaxConcurrentBoots { get; init; }

    public int? ExplicitMaxConcurrentBoots { get; init; }

    public bool NoShim { get; init; }

    public bool Diagnostics { get; init; }

    public bool JsonOutput { get; init; }

    public bool StreamProgress { get; init; }

    public int? HeartbeatSeconds { get; init; }

    public bool OneShot { get; init; }

    public ShardGranularity ShardGranularity { get; init; } = ShardGranularity.IsolatedDocMethods;

    public int SplitThresholdSeconds { get; init; } = DurationWeightedLptSharder.DefaultSplitThresholdSeconds;

    public int? TelemetryHistoryCap { get; init; }
}
