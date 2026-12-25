using System;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Sharding;

namespace RevitWorkerPool.Supervisor;

/// <summary>
/// Configuration for <see cref="WorkerPoolSupervisor"/>.
/// </summary>
public sealed class SupervisorOptions
{
    public const int MinMaxActiveWorkers = 1;
    public const int MaxMaxActiveWorkers = 16;
    public const int DefaultMaxActiveWorkers = 8;
    public const int DefaultWarmWorkerCount = 2;
    public const int DefaultAdmissionFloor = 4;
    public const int MinMaxConcurrentBoots = 1;
    public const int MaxMaxConcurrentBoots = 16;
    public const int DefaultMaxConcurrentBootsCap = 8;
    public const int MinHeartbeatSeconds = 0;
    public const int MaxHeartbeatSeconds = 3600;
    public const int DefaultHeartbeatSeconds = 60;
    public const int MinTelemetryHistoryCap = RunTelemetryStore.MinHistoryCap;
    public const int DefaultTelemetryHistoryCap = RunTelemetryStore.DefaultHistoryCap;
    public const ulong DefaultAdmissionMinAvailableMemoryBytes = 10UL * 1024 * 1024 * 1024;
    public const ulong DefaultBootMemoryReservationBytes = 2UL * 1024 * 1024 * 1024;
    public const ulong DefaultLookaheadMinAvailableMemoryBytes = 12UL * 1024 * 1024 * 1024;

    public string PipeName { get; init; } = SupervisorIpcConstants.DefaultPipeName;

    public int MaxActiveWorkers { get; init; } = DefaultMaxActiveWorkers;

    /// <summary>
    /// Optional explicit cap on concurrent worker boots (<c>1..16</c>).
    /// When <see langword="null"/>, defaults dynamically to <c>min(ActiveCap, 8)</c>
    /// and recalculates on live <c>setMaxWorkers</c> updates.
    /// </summary>
    public int? MaxConcurrentBoots { get; init; }

    public static int ComputeDefaultMaxConcurrentBoots(int maxActiveWorkers) =>
        Math.Clamp(
            Math.Min(maxActiveWorkers, DefaultMaxConcurrentBootsCap),
            MinMaxConcurrentBoots,
            MaxMaxConcurrentBoots);

    public int DefaultWarmCount { get; init; } = DefaultWarmWorkerCount;

    public int AdmissionFloor { get; init; } = DefaultAdmissionFloor;

    public ulong AdmissionMinAvailableMemoryBytes { get; init; } = DefaultAdmissionMinAvailableMemoryBytes;

    public ulong BootMemoryReservationBytes { get; init; } = DefaultBootMemoryReservationBytes;

    public ulong LookaheadMinAvailableMemoryBytes { get; init; } = DefaultLookaheadMinAvailableMemoryBytes;

    public IMemoryProbe? MemoryProbe { get; init; }

    public TimeSpan DefaultBootTimeout { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan DefaultInactivityTimeout { get; init; } = TimeSpan.FromSeconds(600);

    public TimeSpan DefaultExecutionTimeout { get; init; } = TimeSpan.FromSeconds(3600);

    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(SupervisorIpcConstants.DefaultIdleTtlMinutes);

    public TimeSpan DrainGraceTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public bool ShimEnabled { get; init; }

    public string? ProjectRoot { get; init; }

    public string? TimingCacheDirectory { get; init; }

    public int? CurrentLatestVersion { get; init; }

    public bool Diagnostics { get; init; }

    public ShardGranularity ShardGranularity { get; init; } = ShardGranularity.IsolatedDocMethods;

    public int SplitThresholdSeconds { get; init; } = DurationWeightedLptSharder.DefaultSplitThresholdSeconds;

    public int TelemetryHistoryCap { get; init; } = DefaultTelemetryHistoryCap;

    public int HeartbeatSeconds { get; init; } = DefaultHeartbeatSeconds;
}
