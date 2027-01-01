using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RevitWorkerPool.Containment;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Launching;
using RevitWorkerPool.Pipe;
using RevitWorkerPool.Reporting;
using RevitWorkerPool.Sharding;
using RevitWorkerPool.Startup;

namespace RevitWorkerPool.Supervisor;

/// <summary>
/// Drain behavior requested for <see cref="WorkerPoolSupervisor.DrainAsync(DrainMode, CancellationToken)"/>.
/// </summary>
public enum DrainMode
{
    Safe = 0,
    WhenIdle = 1,
    Force = 2
}

/// <summary>
/// On-demand Worker Pool supervisor managing pre-booted, single-use Revit Standby Workers,
/// host-wide concurrency cap enforcement, lazy auto-start/latest-version replenishment,
/// shared bundle lease lifetime, clean drain, and idle scale-to-zero.
/// </summary>
public sealed class WorkerPoolSupervisor : IAsyncDisposable, IDisposable
{
    private readonly SupervisorOptions _options;
    private readonly RevitInstallationDiscovery _discovery;
    private readonly IWorkerProcessLauncher _launcher;
    private readonly IPipeTestClientFactory _pipeClientFactory;
    private readonly Func<string?, IDisposable> _bundleLeaseFactory;
    private readonly TimeProvider _timeProvider;
    private readonly Func<int> _currentLatestVersionProvider;
    private readonly Action<string>? _diagnosticLogger;
    private readonly StartupBootProtector? _startupProtector;
    private readonly FixtureTimingCache _timingCache;
    private readonly RunTelemetryStore _telemetryStore;
    private readonly IMemoryProbe _memoryProbe;
    private readonly IDesktopLockProbe _desktopLockProbe;

    private readonly object _sync = new();
    private readonly List<ManagedWorker> _workers = new();
    private readonly FairRoundRobinScheduler<PendingWorkItem> _scheduler = new();
    private readonly Dictionary<int, int> _standbyTargets = new();
    private readonly Dictionary<int, double> _cachedBootDurationMs = new();
    private readonly List<ActiveWarmRequest> _activeWarmRequests = new();
    private readonly ConcurrentDictionary<Task, byte> _backgroundTasks = new();
    private readonly ConcurrentDictionary<Guid, ActiveRunTracking> _activeRunTasks = new();
    private readonly ConcurrentDictionary<string, Func<ProgressEvent, Task>> _progressListeners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunHeartbeatState> _runHeartbeats = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _supervisorCts = new();
    private readonly TaskCompletionSource<bool> _shutdownTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal const int MaxPrePipeBootRetries = 2;

    internal static readonly TimeSpan PrePipeRetryBackoff = TimeSpan.FromSeconds(2);

    internal const string DrainingWhenIdleErrorMessage =
        "Supervisor is draining when idle; retry after drain completes or run --no-pool --allow-visible-revit.";

    private IDisposable? _bundleLease;
    private ITimer? _idleTimer;
    private ITimer? _lookaheadWakeTimer;
    private SupervisorIpcServer? _ipcServer;
    private DateTimeOffset _lastActivityUtc;
    private int _maxActiveWorkers;
    private int _maxConcurrentBoots;
    private bool _maxConcurrentBootsIsExplicit;
    private int _defaultHeartbeatSeconds;
    private int _preparingRuns;
    private int _inFlightRuns;
    private int _activeWarmCalls;
    private int _totalTerminatedWorkers;
    private bool _started;
    private bool _draining;
    private bool _drainingWhenIdle;
    private bool _disposed;
    private Task<DrainResult>? _drainTask;
    private TaskCompletionSource<DrainResult>? _whenIdleCompletionTcs;

    public WorkerPoolSupervisor(
        SupervisorOptions options,
        RevitInstallationDiscovery discovery,
        IWorkerProcessLauncher launcher,
        IPipeTestClientFactory pipeClientFactory,
        Func<string?, IDisposable>? bundleLeaseFactory = null,
        TimeProvider? timeProvider = null,
        Func<int>? currentLatestVersionProvider = null,
        Action<string>? diagnosticLogger = null,
        StartupBootProtector? startupProtector = null,
        FixtureTimingCache? timingCache = null,
        IMemoryProbe? memoryProbe = null,
        IDesktopLockProbe? desktopLockProbe = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (_options.MaxActiveWorkers < SupervisorOptions.MinMaxActiveWorkers ||
            _options.MaxActiveWorkers > SupervisorOptions.MaxMaxActiveWorkers)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"MaxActiveWorkers must be between {SupervisorOptions.MinMaxActiveWorkers} and {SupervisorOptions.MaxMaxActiveWorkers} (got {_options.MaxActiveWorkers}).");
        }

        _maxActiveWorkers = _options.MaxActiveWorkers;

        if (_options.MaxConcurrentBoots is int explicitMaxConcurrentBoots)
        {
            if (explicitMaxConcurrentBoots < SupervisorOptions.MinMaxConcurrentBoots ||
                explicitMaxConcurrentBoots > SupervisorOptions.MaxMaxConcurrentBoots)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    $"MaxConcurrentBoots must be between {SupervisorOptions.MinMaxConcurrentBoots} and {SupervisorOptions.MaxMaxConcurrentBoots} (got {explicitMaxConcurrentBoots}).");
            }

            _maxConcurrentBoots = explicitMaxConcurrentBoots;
            _maxConcurrentBootsIsExplicit = true;
        }
        else
        {
            _maxConcurrentBoots = SupervisorOptions.ComputeDefaultMaxConcurrentBoots(_maxActiveWorkers);
            _maxConcurrentBootsIsExplicit = false;
        }

        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _pipeClientFactory = pipeClientFactory ?? throw new ArgumentNullException(nameof(pipeClientFactory));
        _bundleLeaseFactory = bundleLeaseFactory ?? DefaultAcquireBundleLease;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _currentLatestVersionProvider = currentLatestVersionProvider ?? ResolveDefaultLatestVersion;
        _diagnosticLogger = diagnosticLogger;
        _startupProtector = startupProtector;
        if (_options.TelemetryHistoryCap < SupervisorOptions.MinTelemetryHistoryCap)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"TelemetryHistoryCap must be >= {SupervisorOptions.MinTelemetryHistoryCap} (got {_options.TelemetryHistoryCap}).");
        }

        if (_options.HeartbeatSeconds < SupervisorOptions.MinHeartbeatSeconds ||
            _options.HeartbeatSeconds > SupervisorOptions.MaxHeartbeatSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"HeartbeatSeconds must be between {SupervisorOptions.MinHeartbeatSeconds} and {SupervisorOptions.MaxHeartbeatSeconds} (got {_options.HeartbeatSeconds}).");
        }

        _defaultHeartbeatSeconds = _options.HeartbeatSeconds;

        _timingCache = timingCache ?? new FixtureTimingCache(
            _options.TimingCacheDirectory,
            diagnosticLogger: diagnosticLogger,
            timeProvider: _timeProvider);
        _telemetryStore = new RunTelemetryStore(_timingCache.CacheRootDirectory, _diagnosticLogger);
        _memoryProbe = memoryProbe ?? _options.MemoryProbe ?? new Win32MemoryProbe();
        _desktopLockProbe = desktopLockProbe ?? Win32DesktopLockProbe.Instance;
        _lastActivityUtc = _timeProvider.GetUtcNow();
    }

    private int ActiveCap
    {
        get
        {
            lock (_sync)
            {
                return _maxActiveWorkers;
            }
        }
    }

    private int MaxConcurrentBoots
    {
        get
        {
            lock (_sync)
            {
                return _maxConcurrentBoots;
            }
        }
    }

    public bool IsDraining
    {
        get
        {
            lock (_sync)
            {
                return _draining;
            }
        }
    }

    public bool IsDrainingWhenIdle
    {
        get
        {
            lock (_sync)
            {
                return _drainingWhenIdle && !_draining;
            }
        }
    }

    public bool HasShutdownCompleted => _shutdownTcs.Task.IsCompleted;

    /// <summary>
    /// Attaches the IPC server so <see cref="DrainAsync"/> stops accepting new IPC clients
    /// before tearing down workers.
    /// </summary>
    public void AttachIpcServer(SupervisorIpcServer ipcServer)
    {
        ArgumentNullException.ThrowIfNull(ipcServer);
        lock (_sync)
        {
            _ipcServer = ipcServer;
        }
    }

    /// <summary>
    /// Starts the supervisor, acquires the shared bundle lease for the supervisor's active lifetime,
    /// and arms the idle scale-to-zero timer.
    /// </summary>
    public void Start(string? initialAssemblyDir = null)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_draining || _drainingWhenIdle)
            {
                return;
            }

            EnsureBundleLeaseAcquiredLocked(initialAssemblyDir);
            if (!_started)
            {
                _started = true;
                _lastActivityUtc = _timeProvider.GetUtcNow();
                ArmOrResetIdleTimerLocked();
            }
        }
    }

    /// <summary>
    /// Completes once the supervisor has drained to zero workers (via explicit <c>drain</c> or idle TTL).
    /// </summary>
    public Task WaitForShutdownAsync(CancellationToken cancellationToken = default)
    {
        return _shutdownTcs.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Pre-boots <paramref name="count"/> Standby Workers (default 2) for <paramref name="version"/>
    /// (default <c>CURRENT_LATEST_VERSION</c>) up to the host-wide active cap.
    /// </summary>
    public async Task<WarmResult> WarmAsync(
        int? version = null,
        int? count = null,
        TimeSpan? bootTimeout = null,
        CancellationToken cancellationToken = default)
    {
        int resolvedVersion;
        try
        {
            resolvedVersion = version ?? _currentLatestVersionProvider();
        }
        catch (Exception ex)
        {
            return new WarmResult
            {
                Success = false,
                ExitCode = 2,
                Version = version ?? 0,
                TargetCount = 0,
                ReadyCount = 0,
                Error = ex.Message,
                Status = GetStatus()
            };
        }

        int requestedCount = count ?? _options.DefaultWarmCount;
        if (requestedCount <= 0)
        {
            return new WarmResult
            {
                Success = false,
                ExitCode = 2,
                Version = resolvedVersion,
                TargetCount = requestedCount,
                ReadyCount = 0,
                Error = $"Warm count must be >= 1 (got {requestedCount}).",
                Status = GetStatus()
            };
        }

        RevitInstallation? installation = _discovery.TryFindInstallation(resolvedVersion);
        if (installation is null)
        {
            return new WarmResult
            {
                Success = false,
                ExitCode = 2,
                Version = resolvedVersion,
                TargetCount = 0,
                ReadyCount = 0,
                Error = $"Autodesk Revit {resolvedVersion} installation was not found.",
                Status = GetStatus()
            };
        }

        TimeSpan effectiveBootTimeout = bootTimeout ?? _options.DefaultBootTimeout;
        int cappedTarget = Math.Min(requestedCount, ActiveCap);
        var warmRequest = new ActiveWarmRequest(resolvedVersion, requestedCount);

        lock (_sync)
        {
            if (_disposed || _draining)
            {
                return new WarmResult
                {
                    Success = false,
                    ExitCode = 2,
                    Version = resolvedVersion,
                    TargetCount = cappedTarget,
                    ReadyCount = 0,
                    Error = "Worker pool supervisor is draining.",
                    Status = GetStatusLocked()
                };
            }

            if (_drainingWhenIdle)
            {
                return new WarmResult
                {
                    Success = false,
                    ExitCode = 2,
                    Version = resolvedVersion,
                    TargetCount = cappedTarget,
                    ReadyCount = 0,
                    Error = DrainingWhenIdleErrorMessage,
                    Status = GetStatusLocked()
                };
            }

            try
            {
                EnsureStartedLocked(initialAssemblyDir: null);
            }
            catch (Exception ex)
            {
                return new WarmResult
                {
                    Success = false,
                    ExitCode = 2,
                    Version = resolvedVersion,
                    TargetCount = cappedTarget,
                    ReadyCount = 0,
                    Error = ex.Message,
                    Status = GetStatusLocked()
                };
            }

            _activeWarmCalls++;
            _activeWarmRequests.Add(warmRequest);
            TouchActivityLocked();

            _standbyTargets[resolvedVersion] = cappedTarget;
        }

        try
        {
            while (true)
            {
                List<Task> waitTasks;
                bool waitingOnSameVersion;

                lock (_sync)
                {
                    if (_disposed || _draining)
                    {
                        return new WarmResult
                        {
                            Success = false,
                            ExitCode = 2,
                            Version = resolvedVersion,
                            TargetCount = cappedTarget,
                            ReadyCount = 0,
                            Error = "Worker pool supervisor is draining.",
                            Status = GetStatusLocked()
                        };
                    }

                    if (_drainingWhenIdle)
                    {
                        break;
                    }

                    cappedTarget = Math.Min(requestedCount, ActiveCap);
                    ScheduleLocked(effectiveBootTimeout);

                    string defaultProjectRoot = ResolveSupervisorProjectRoot(resolvedVersion);
                    int readyForVersion = _workers.Count(w =>
                        w.Version == resolvedVersion &&
                        ProjectRootsEqual(w.ProjectRoot, defaultProjectRoot) &&
                        w.State == WorkerState.ReadyStandby);

                    int activeTarget = _standbyTargets.GetValueOrDefault(resolvedVersion);
                    if (readyForVersion >= Math.Min(cappedTarget, activeTarget))
                    {
                        break;
                    }

                    List<Task> sameVersionBoots = _workers
                        .Where(w => w.Version == resolvedVersion && w.State == WorkerState.Booting)
                        .Select(w => (Task)w.WarmWaitTcs.Task)
                        .ToList();

                    if (sameVersionBoots.Count > 0)
                    {
                        waitTasks = sameVersionBoots;
                        waitingOnSameVersion = true;
                    }
                    else
                    {
                        bool canWaitForGlobalBootSlot =
                            CountBootingLocked() > 0 &&
                            CountTotalSlotsLocked() < ActiveCap &&
                            IsRamAdmissionAllowedLocked();

                        if (!canWaitForGlobalBootSlot)
                        {
                            break;
                        }

                        waitTasks = _workers
                            .Where(w => w.State == WorkerState.Booting)
                            .Select(w => (Task)w.WarmWaitTcs.Task)
                            .ToList();
                        waitingOnSameVersion = false;
                    }
                }

                if (waitingOnSameVersion)
                {
                    await Task.WhenAll(waitTasks).WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    Task completed = await Task.WhenAny(waitTasks).WaitAsync(cancellationToken).ConfigureAwait(false);
                    _ = completed.Exception;
                }
            }

            PoolStatusSnapshot status = GetStatus();
            int readyCount = status.Versions.TryGetValue(resolvedVersion, out VersionWorkerStatus? vs)
                ? vs.ReadyStandby
                : 0;

            return new WarmResult
            {
                Success = true,
                ExitCode = 0,
                Version = resolvedVersion,
                TargetCount = cappedTarget,
                ReadyCount = readyCount,
                Status = status
            };
        }
        catch (Exception ex)
        {
            Exception effective = BootTimeoutHelper.AnnotateIfTimeout(ex, _desktopLockProbe, _diagnosticLogger);
            PoolStatusSnapshot failureStatus;
            lock (_sync)
            {
                _standbyTargets.Remove(resolvedVersion);
                failureStatus = GetStatusLocked();
            }

            return new WarmResult
            {
                Success = false,
                ExitCode = 2,
                Version = resolvedVersion,
                TargetCount = cappedTarget,
                ReadyCount = 0,
                LockedDesktop = BootTimeoutHelper.IsLockedDesktop(effective),
                Error = effective.Message,
                Status = failureStatus
            };
        }
        finally
        {
            lock (_sync)
            {
                _activeWarmRequests.Remove(warmRequest);
                _activeWarmCalls--;
                TouchActivityLocked();
                MaybeTriggerDrainWhenIdleLocked();
            }
        }
    }

    /// <summary>
    /// Dispatches a single test run to a ready Standby Worker (or waits for a booting worker / boots on demand),
    /// terminates the consumed worker PID tree immediately on completion, and triggers async replenishment.
    /// </summary>
    public Task<OneShotRunResult> RunAsync(
        OneShotRunOptions options,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(options, onProgress: null, cancellationToken);
    }

    public Task<OneShotRunResult> RunAsync(
        OneShotRunOptions options,
        Func<ProgressEvent, Task>? onProgress,
        CancellationToken cancellationToken = default)
    {
        return RunCoreAsync(options, explicitRunId: null, onProgress, cancellationToken);
    }

    private async Task<OneShotRunResult> RunCoreAsync(
        OneShotRunOptions options,
        string? explicitRunId,
        Func<ProgressEvent, Task>? onProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        string fullTrxPath = Path.GetFullPath(options.TrxPath);
        bool countingAsPreparing = false;
        bool countingAsInFlight = false;
        Guid runId = Guid.NewGuid();
        string progressRunId = !string.IsNullOrWhiteSpace(explicitRunId)
            ? explicitRunId.Trim()
            : runId.ToString("N");
        bool registeredProgressListener = false;
        bool registeredHeartbeat = false;
        RunHeartbeatState? heartbeatState = null;
        long runStartTimestamp = _timeProvider.GetTimestamp();
        DateTimeOffset runTimestampUtc = _timeProvider.GetUtcNow();
        ShardExecutionState[]? shardStates = null;
        string waveMode = options.Shards.HasValue
            ? DurationWeightedLptSharder.ExplicitWaveMode
            : DurationWeightedLptSharder.StaticWaveMode;
        int unitCount = 0;
        var ramSamples = new List<ulong>();
        var ramLock = new object();
        int effectiveHistoryCap = options.TelemetryHistoryCap is int reqCap && reqCap >= SupervisorOptions.MinTelemetryHistoryCap
            ? reqCap
            : _options.TelemetryHistoryCap;

        void SampleRam()
        {
            try
            {
                ulong bytes = _memoryProbe.GetAvailablePhysicalBytes();
                lock (ramLock)
                {
                    ramSamples.Add(bytes);
                }
            }
            catch (Exception ex)
            {
                Log($"[telemetry] Warning: failed to sample available memory: {ex.Message}");
            }
        }

        SampleRam();

        OneShotRunResult? runResult = null;
        try
        {
            bool duplicateRunId = false;
            if (onProgress is not null)
            {
                if (!_progressListeners.TryAdd(progressRunId, onProgress))
                {
                    duplicateRunId = true;
                }
                else
                {
                    registeredProgressListener = true;
                }
            }

            if (duplicateRunId)
            {
                runResult = TestExecutionHelper.InfrastructureFailureResult(
                    options.RevitVersion,
                    fullTrxPath,
                    Array.Empty<string>(),
                    EffectiveShimEnabled,
                    $"A run with id '{progressRunId}' is already active.",
                    shardCount: 0);
            }
            else if (options.TelemetryHistoryCap is int invalidCap && invalidCap < SupervisorOptions.MinTelemetryHistoryCap)
            {
                runResult = TestExecutionHelper.InfrastructureFailureResult(
                    options.RevitVersion,
                    fullTrxPath,
                    Array.Empty<string>(),
                    EffectiveShimEnabled,
                    $"--telemetry-history-cap must be >= {SupervisorOptions.MinTelemetryHistoryCap} (got {invalidCap}).",
                    shardCount: 0);
            }
            else if (options.HeartbeatSeconds is int invalidHb &&
                     (invalidHb < SupervisorOptions.MinHeartbeatSeconds || invalidHb > SupervisorOptions.MaxHeartbeatSeconds))
            {
                runResult = TestExecutionHelper.InfrastructureFailureResult(
                    options.RevitVersion,
                    fullTrxPath,
                    Array.Empty<string>(),
                    EffectiveShimEnabled,
                    $"--heartbeat-seconds must be between {SupervisorOptions.MinHeartbeatSeconds} and {SupervisorOptions.MaxHeartbeatSeconds} (got {invalidHb}).",
                    shardCount: 0);
            }
            else
            {
                bool earlyRejected = false;
                lock (_sync)
                {
                    if (_disposed || _draining)
                    {
                        runResult = TestExecutionHelper.InfrastructureFailureResult(
                            options.RevitVersion,
                            fullTrxPath,
                            Array.Empty<string>(),
                            EffectiveShimEnabled,
                            "Worker pool supervisor is draining.",
                            shardCount: 0);
                        earlyRejected = true;
                    }
                    else if (_drainingWhenIdle)
                    {
                        runResult = TestExecutionHelper.InfrastructureFailureResult(
                            options.RevitVersion,
                            fullTrxPath,
                            Array.Empty<string>(),
                            EffectiveShimEnabled,
                            DrainingWhenIdleErrorMessage,
                            shardCount: 0);
                        earlyRejected = true;
                    }
                }

                if (!earlyRejected && (string.IsNullOrWhiteSpace(options.AssemblyPath) || !File.Exists(options.AssemblyPath)))
                {
                    runResult = TestExecutionHelper.InfrastructureFailureResult(
                        options.RevitVersion,
                        fullTrxPath,
                        Array.Empty<string>(),
                        EffectiveShimEnabled,
                        $"Test assembly not found: '{options.AssemblyPath}'.",
                        shardCount: 0);
                    earlyRejected = true;
                }

                string? fullAssemblyPath = null;
                if (!earlyRejected)
                {
                    fullAssemblyPath = Path.GetFullPath(options.AssemblyPath);
                    RevitInstallation? installation = _discovery.TryFindInstallation(options.RevitVersion);
                    if (installation is null)
                    {
                        runResult = TestExecutionHelper.InfrastructureFailureResult(
                            options.RevitVersion,
                            fullTrxPath,
                            Array.Empty<string>(),
                            EffectiveShimEnabled,
                            $"Autodesk Revit {options.RevitVersion} installation was not found.",
                            shardCount: 0);
                        earlyRejected = true;
                    }
                }

                if (!earlyRejected)
                {
                    lock (_sync)
                    {
                        if (_disposed || _draining)
                        {
                            runResult = TestExecutionHelper.InfrastructureFailureResult(
                                options.RevitVersion,
                                fullTrxPath,
                                Array.Empty<string>(),
                                EffectiveShimEnabled,
                                "Worker pool supervisor is draining.",
                                shardCount: 0);
                            earlyRejected = true;
                        }
                        else if (_drainingWhenIdle)
                        {
                            runResult = TestExecutionHelper.InfrastructureFailureResult(
                                options.RevitVersion,
                                fullTrxPath,
                                Array.Empty<string>(),
                                EffectiveShimEnabled,
                                DrainingWhenIdleErrorMessage,
                                shardCount: 0);
                            earlyRejected = true;
                        }
                        else
                        {
                            if (registeredProgressListener)
                            {
                                if (_runHeartbeats.ContainsKey(progressRunId))
                                {
                                    runResult = TestExecutionHelper.InfrastructureFailureResult(
                                        options.RevitVersion,
                                        fullTrxPath,
                                        Array.Empty<string>(),
                                        EffectiveShimEnabled,
                                        $"A run with id '{progressRunId}' is already active.",
                                        shardCount: 0);
                                    earlyRejected = true;
                                }
                                else
                                {
                                    bool hasExplicitOverride = options.HeartbeatSeconds.HasValue;
                                    int effectiveSeconds = options.HeartbeatSeconds ?? _defaultHeartbeatSeconds;
                                    heartbeatState = new RunHeartbeatState(progressRunId, hasExplicitOverride, effectiveSeconds);
                                    _runHeartbeats[progressRunId] = heartbeatState;
                                    registeredHeartbeat = true;
                                }
                            }

                            if (!earlyRejected)
                            {
                                _preparingRuns++;
                                countingAsPreparing = true;
                                if (_started)
                                {
                                    TouchActivityLocked();
                                }
                            }
                        }
                    }
                }

                if (!earlyRejected)
                {
                    runResult = await ExecutePreparedRunAsync(
                        runId,
                        progressRunId,
                        registeredProgressListener,
                        heartbeatState,
                        options,
                        fullAssemblyPath!,
                        fullTrxPath,
                        SampleRam,
                        state =>
                        {
                            shardStates = state;
                        },
                        (wm, uc) =>
                        {
                            waveMode = wm;
                            unitCount = uc;
                        },
                        () =>
                        {
                            countingAsPreparing = false;
                            countingAsInFlight = true;
                        },
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            string[] workerIds = shardStates is null
                ? Array.Empty<string>()
                : shardStates
                    .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.WorkerId))
                    .Select(s => s.WorkerId!)
                    .ToArray();
            runResult = TestExecutionHelper.InfrastructureFailureResult(
                options.RevitVersion,
                fullTrxPath,
                workerIds,
                EffectiveShimEnabled,
                ex.Message,
                shardStates?.Length ?? 0,
                lockedDesktop: BootTimeoutHelper.IsLockedDesktop(ex));
        }
        finally
        {
            if (registeredHeartbeat && heartbeatState is not null)
            {
                ITimer? timerToDispose;
                lock (_sync)
                {
                    _runHeartbeats.Remove(progressRunId);
                    timerToDispose = heartbeatState.DetachAndMarkDisposed();
                }

                timerToDispose?.Dispose();
            }

            if (registeredProgressListener)
            {
                _progressListeners.TryRemove(progressRunId, out _);
            }

            SampleRam();

            ulong[] ramSnapshot;
            lock (ramLock)
            {
                ramSnapshot = ramSamples.ToArray();
            }

            OneShotRunResult effectiveResult = runResult ?? TestExecutionHelper.InfrastructureFailureResult(
                options.RevitVersion,
                fullTrxPath,
                Array.Empty<string>(),
                EffectiveShimEnabled,
                "Run exited unexpectedly without a result.",
                shardStates?.Length ?? 0);

            RunTelemetryRecord? emittedTelemetry = PersistRunTelemetry(
                runId.ToString("N"),
                runTimestampUtc,
                options,
                fullTrxPath,
                effectiveResult,
                shardStates,
                waveMode,
                unitCount,
                Math.Max(0.0, _timeProvider.GetElapsedTime(runStartTimestamp).TotalMilliseconds),
                ramSnapshot,
                effectiveHistoryCap);

            if (emittedTelemetry is not null)
            {
                runResult = WithTelemetrySummary(effectiveResult, emittedTelemetry);
            }

            bool anyDispatched = shardStates is not null && shardStates.Any(s => s is not null && s.Dispatched);
            lock (_sync)
            {
                if (countingAsPreparing)
                {
                    _preparingRuns--;
                }

                if (countingAsInFlight)
                {
                    _activeRunTasks.TryRemove(runId, out _);
                    _scheduler.UnregisterRun(runId);

                    _inFlightRuns--;
                }

                if (countingAsInFlight || _started)
                {
                    TouchActivityLocked();
                }

                if (!_draining && !_disposed)
                {
                    if (_drainingWhenIdle)
                    {
                        MaybeTriggerDrainWhenIdleLocked();
                    }

                    if (!_draining && anyDispatched)
                    {
                        ScheduleLocked();
                    }
                }
            }
        }

        return runResult!;
    }

    private async Task<OneShotRunResult> ExecutePreparedRunAsync(
        Guid runId,
        string progressRunId,
        bool registeredProgressListener,
        RunHeartbeatState? heartbeatState,
        OneShotRunOptions options,
        string fullAssemblyPath,
        string fullTrxPath,
        Action sampleRam,
        Action<ShardExecutionState[]> onShardStatesCreated,
        Action<string, int> onPlanPrepared,
        Action onTransitionedToInFlight,
        CancellationToken cancellationToken)
    {
        var stagingDirs = new List<string>();
        ITimer? heartbeatTimer = null;
        int heartbeatInFlight = 0;
        try
        {
            RunPlanPreparationResult runPlan = TestExecutionHelper.PrepareRunPlan(
                options.RevitVersion,
                fullAssemblyPath,
                fullTrxPath,
                options.Filters,
                options.Category,
                options.Categories,
                options.Shards,
                ActiveCap,
                _timingCache,
                EffectiveShimEnabled,
                _diagnosticLogger,
                options.ShardGranularity,
                options.SplitThresholdSeconds,
                initialAvailableBytes: _memoryProbe.GetAvailablePhysicalBytes());

            onPlanPrepared(runPlan.WaveMode, runPlan.UnitCount);

            if (!runPlan.ShouldExecute)
            {
                return runPlan.ImmediateResult!;
            }

            lock (_sync)
            {
                _cachedBootDurationMs[options.RevitVersion] = runPlan.BootDurationMs;
            }

            IReadOnlyList<TestShardPlan> shards = runPlan.Shards;
            var shardStates = new ShardExecutionState[shards.Count];
            onShardStatesCreated(shardStates);

            using var runExecutionCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _supervisorCts.Token);

            lock (_sync)
            {
                if (_disposed || _draining)
                {
                    return TestExecutionHelper.InfrastructureFailureResult(
                        options.RevitVersion,
                        fullTrxPath,
                        Array.Empty<string>(),
                        EffectiveShimEnabled,
                        "Worker pool supervisor is draining.",
                        shards.Count);
                }

                EnsureStartedLocked(Path.GetDirectoryName(fullAssemblyPath));

                _preparingRuns--;
                _inFlightRuns++;
                onTransitionedToInFlight();
                TouchActivityLocked();
                _scheduler.RegisterRun(runId);
                _activeRunTasks[runId] = new ActiveRunTracking(runExecutionCts);
            }

            var shardAssemblyPaths = new string[shards.Count];
            if (shards.Count == 1)
            {
                shardAssemblyPaths[0] = fullAssemblyPath;
            }
            else
            {
                for (int i = 0; i < shards.Count; i++)
                {
                    ShardStagingHelper.StagedShardDirectory staged =
                        ShardStagingHelper.CreateStagingDirectory(
                            fullAssemblyPath,
                            shards[i].ShardIndex,
                            _diagnosticLogger);
                    stagingDirs.Add(staged.StagingDirectory);
                    shardAssemblyPaths[i] = staged.StagedAssemblyPath;
                }
            }

            DateTimeOffset runStart = DateTimeOffset.UtcNow;
            long runStartTimestamp = _timeProvider.GetTimestamp();
            int totalPlannedTests = shards.Sum(s => s.TotalMethodCount);
            using var shardRunCts = CancellationTokenSource.CreateLinkedTokenSource(runExecutionCts.Token);
            string runProjectRoot = ResolveRunProjectRoot(options.ProjectRoot, fullAssemblyPath);
            var shardTasks = new Task[shards.Count];

            for (int i = 0; i < shards.Count; i++)
            {
                shardStates[i] = new ShardExecutionState(i, shards[i]);
            }

            await EmitProgressAsync(progressRunId, new ProgressEvent
            {
                Kind = ProgressEventKinds.Plan,
                RunId = progressRunId,
                Version = options.RevitVersion,
                UnitCount = runPlan.UnitCount,
                FixtureCount = runPlan.FixtureCount,
                ShardCount = shards.Count,
                WaveMode = runPlan.WaveMode,
                ActiveCap = ActiveCap,
                MaxConcurrentBoots = MaxConcurrentBoots,
                Granularity = runPlan.Granularity.ToString(),
                Warnings = runPlan.Warnings ?? Array.Empty<string>()
            }).ConfigureAwait(false);

            if (registeredProgressListener && heartbeatState is not null)
            {
                int initialSeconds;
                lock (_sync)
                {
                    initialSeconds = heartbeatState.EffectiveSeconds;
                }

                TimeSpan initialDueAndPeriod = initialSeconds > 0
                    ? TimeSpan.FromSeconds(initialSeconds)
                    : Timeout.InfiniteTimeSpan;

                heartbeatTimer = _timeProvider.CreateTimer(
                    _ =>
                    {
                        if (Interlocked.CompareExchange(ref heartbeatInFlight, 1, 0) != 0)
                        {
                            return;
                        }

                        TrackBackgroundTask(Task.Run(async () =>
                        {
                            try
                            {
                                int completed = 0;
                                int queuedShards = 0;
                                double remainingEstimatedMs = 0.0;
                                foreach (ShardExecutionState st in shardStates)
                                {
                                    completed += st.CompletedStreamedTestCount;
                                    if (!st.Dispatched && !st.Finished)
                                    {
                                        queuedShards++;
                                        remainingEstimatedMs += st.Shard.EstimatedWeightMs;
                                    }
                                    else if (st.Dispatched && !st.Finished)
                                    {
                                        double elapsedShardMs = st.ExecutionStartTimestamp > 0
                                            ? Math.Max(0.0, _timeProvider.GetElapsedTime(st.ExecutionStartTimestamp).TotalMilliseconds)
                                            : 0.0;
                                        remainingEstimatedMs += Math.Max(0.0, st.Shard.EstimatedWeightMs - elapsedShardMs);
                                    }
                                }

                                int activeCount;
                                int bootingCount;
                                lock (_sync)
                                {
                                    activeCount = CountActiveLocked();
                                    bootingCount = CountBootingLocked();
                                }

                                double elapsedSec = Math.Max(0.0, _timeProvider.GetElapsedTime(runStartTimestamp).TotalSeconds);
                                double? etaSec = activeCount > 0 && remainingEstimatedMs > 0.0
                                    ? (remainingEstimatedMs / Math.Max(1, activeCount)) / 1000.0
                                    : null;

                                await EmitProgressAsync(progressRunId, new ProgressEvent
                                {
                                    Kind = ProgressEventKinds.Heartbeat,
                                    RunId = progressRunId,
                                    Version = options.RevitVersion,
                                    CompletedTests = completed,
                                    TotalTests = totalPlannedTests,
                                    ActiveWorkers = activeCount,
                                    BootingWorkers = bootingCount,
                                    QueuedShards = queuedShards,
                                    ElapsedSec = elapsedSec,
                                    EtaSec = etaSec
                                }).ConfigureAwait(false);
                            }
                            finally
                            {
                                Interlocked.Exchange(ref heartbeatInFlight, 0);
                            }
                        }));
                    },
                    state: null,
                    dueTime: initialDueAndPeriod,
                    period: initialDueAndPeriod);

                bool disposeImmediately = false;
                lock (_sync)
                {
                    if (heartbeatState.Disposed)
                    {
                        disposeImmediately = true;
                    }
                    else
                    {
                        heartbeatState.Timer = heartbeatTimer;
                        if (heartbeatState.EffectiveSeconds != initialSeconds)
                        {
                            heartbeatState.ApplyInterval(heartbeatState.EffectiveSeconds);
                        }
                    }
                }

                if (disposeImmediately)
                {
                    heartbeatTimer.Dispose();
                    heartbeatTimer = null;
                }
            }

            for (int i = 0; i < shards.Count; i++)
            {
                ShardExecutionState state = shardStates[i];
                string shardAssemblyPath = shardAssemblyPaths[i];
                string? preferredWorkerId = ResolveShardPreferredWorkerId(options.WorkerId, i, shards.Count);

                shardTasks[i] = ExecuteShardAsync(
                    runId,
                    progressRunId,
                    options,
                    runProjectRoot,
                    state,
                    shardAssemblyPath,
                    preferredWorkerId,
                    shardRunCts,
                    sampleRam);
            }

            await Task.WhenAll(shardTasks).ConfigureAwait(false);
            ITimer? finishedTimer = heartbeatState is not null
                ? DetachHeartbeatTimer(heartbeatState)
                : heartbeatTimer;
            finishedTimer?.Dispose();
            heartbeatTimer = null;
            DateTimeOffset runFinish = DateTimeOffset.UtcNow;

            string[] workerIds = shardStates
                .Select(s => s.WorkerId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Cast<string>()
                .ToArray();

            UpdateTimingCacheFromCompletedShards(options.RevitVersion, shardStates);

            Exception? primaryError = shardStates
                .Select(s => s.Error)
                .FirstOrDefault(e => e is not null and not OperationCanceledException)
                ?? shardStates.Select(s => s.Error).FirstOrDefault(e => e is not null);

            if (primaryError is not null)
            {
                bool hasTimeoutError = shardStates.Any(s => s.Error is PipeExecutionTimeoutException);
                if (hasTimeoutError)
                {
                    TrxShardResult[] completedTrxInputs = shardStates
                        .Where(s => s.Outcome.HasValue)
                        .Select(s =>
                        {
                            ShardExecutionOutcome outcome = s.Outcome!.Value;
                            return new TrxShardResult(
                                outcome.Execution.AssemblyResult,
                                outcome.Execution.StreamedTests,
                                outcome.StartTime,
                                outcome.FinishTime);
                        })
                        .ToArray();

                    if (completedTrxInputs.Length > 0)
                    {
                        try
                        {
                            TrxSummary partialSummary = TrxMerger.WriteMergedTrx(
                                fullTrxPath,
                                fullAssemblyPath,
                                completedTrxInputs,
                                runStart,
                                runFinish);

                            return new OneShotRunResult
                            {
                                Success = false,
                                ExitCode = 2,
                                Version = options.RevitVersion,
                                TrxPath = partialSummary.TrxPath,
                                WorkerIds = workerIds,
                                ShardCount = shards.Count,
                                TotalTests = partialSummary.TotalTests,
                                PassedTests = partialSummary.PassedTests,
                                FailedTests = partialSummary.FailedTests,
                                SkippedTests = partialSummary.SkippedTests,
                                ZeroMatches = false,
                                ShimEnabled = EffectiveShimEnabled,
                                LockedDesktop = BootTimeoutHelper.IsLockedDesktop(primaryError),
                                Error = primaryError.Message
                            };
                        }
                        catch (Exception mergeEx)
                        {
                            Log($"[runner] Warning: failed to write partial merged TRX after shard timeout: {mergeEx.Message}");
                        }
                    }
                }

                return TestExecutionHelper.InfrastructureFailureResult(
                    options.RevitVersion,
                    fullTrxPath,
                    workerIds,
                    EffectiveShimEnabled,
                    primaryError.Message,
                    shards.Count,
                    lockedDesktop: BootTimeoutHelper.IsLockedDesktop(primaryError));
            }

            var trxInputs = new TrxShardResult[shards.Count];
            for (int i = 0; i < shards.Count; i++)
            {
                ShardExecutionOutcome outcome = shardStates[i].Outcome!.Value;
                trxInputs[i] = new TrxShardResult(
                    outcome.Execution.AssemblyResult,
                    outcome.Execution.StreamedTests,
                    outcome.StartTime,
                    outcome.FinishTime);
            }

            TrxSummary summary = TrxMerger.WriteMergedTrx(
                fullTrxPath,
                fullAssemblyPath,
                trxInputs,
                runStart,
                runFinish);

            bool zeroMatches = summary.TotalTests == 0;
            bool success = summary.FailedTests == 0;
            int exitCode = success ? 0 : 1;

            return new OneShotRunResult
            {
                Success = success,
                ExitCode = exitCode,
                Version = options.RevitVersion,
                TrxPath = summary.TrxPath,
                WorkerIds = workerIds,
                ShardCount = shards.Count,
                TotalTests = summary.TotalTests,
                PassedTests = summary.PassedTests,
                FailedTests = summary.FailedTests,
                SkippedTests = summary.SkippedTests,
                ZeroMatches = zeroMatches,
                ShimEnabled = EffectiveShimEnabled,
                Error = null
            };
        }
        finally
        {
            ITimer? timerToDispose = heartbeatState is not null
                ? DetachHeartbeatTimer(heartbeatState)
                : heartbeatTimer;
            timerToDispose?.Dispose();
            if (registeredProgressListener)
            {
                _progressListeners.TryRemove(progressRunId, out _);
            }

            ShardStagingHelper.CleanupStagingDirectories(stagingDirs, _diagnosticLogger);
        }
    }

    private ITimer? DetachHeartbeatTimer(RunHeartbeatState heartbeatState)
    {
        lock (_sync)
        {
            return heartbeatState.DetachAndMarkDisposed();
        }
    }

    /// <summary>
    /// Live-updates the progress heartbeat interval (<c>0..3600</c> seconds; <c>0</c> disables).
    /// When <paramref name="runId"/> is omitted, updates the supervisor default and applies immediately
    /// to active and queued runs without an explicit per-run override. When <paramref name="runId"/>
    /// is specified, targets that run directly without changing the supervisor default.
    /// </summary>
    public HeartbeatResult SetHeartbeatSeconds(int heartbeatSeconds, string? runId = null)
    {
        if (heartbeatSeconds < SupervisorOptions.MinHeartbeatSeconds ||
            heartbeatSeconds > SupervisorOptions.MaxHeartbeatSeconds)
        {
            lock (_sync)
            {
                return new HeartbeatResult
                {
                    Success = false,
                    ExitCode = 2,
                    PreviousHeartbeatSeconds = _defaultHeartbeatSeconds,
                    HeartbeatSeconds = _defaultHeartbeatSeconds,
                    RunId = string.IsNullOrWhiteSpace(runId) ? null : runId.Trim(),
                    Error = $"heartbeatSeconds must be between {SupervisorOptions.MinHeartbeatSeconds} and {SupervisorOptions.MaxHeartbeatSeconds} (got {heartbeatSeconds}).",
                    Status = GetStatusLocked()
                };
            }
        }

        lock (_sync)
        {
            if (_disposed || _draining)
            {
                return new HeartbeatResult
                {
                    Success = false,
                    ExitCode = 2,
                    PreviousHeartbeatSeconds = _defaultHeartbeatSeconds,
                    HeartbeatSeconds = _defaultHeartbeatSeconds,
                    RunId = string.IsNullOrWhiteSpace(runId) ? null : runId.Trim(),
                    Error = "Worker pool supervisor is draining.",
                    Status = GetStatusLocked()
                };
            }

            if (_drainingWhenIdle)
            {
                return new HeartbeatResult
                {
                    Success = false,
                    ExitCode = 2,
                    PreviousHeartbeatSeconds = _defaultHeartbeatSeconds,
                    HeartbeatSeconds = _defaultHeartbeatSeconds,
                    RunId = string.IsNullOrWhiteSpace(runId) ? null : runId.Trim(),
                    Error = DrainingWhenIdleErrorMessage,
                    Status = GetStatusLocked()
                };
            }

            if (!string.IsNullOrWhiteSpace(runId))
            {
                string trimmedRunId = runId.Trim();
                if (!_runHeartbeats.TryGetValue(trimmedRunId, out RunHeartbeatState? targetState))
                {
                    return new HeartbeatResult
                    {
                        Success = false,
                        ExitCode = 2,
                        PreviousHeartbeatSeconds = _defaultHeartbeatSeconds,
                        HeartbeatSeconds = _defaultHeartbeatSeconds,
                        RunId = trimmedRunId,
                        Error = $"Run '{trimmedRunId}' was not found or is no longer active.",
                        Status = GetStatusLocked()
                    };
                }

                int previousRunSeconds = targetState.EffectiveSeconds;
                targetState.HasExplicitOverride = true;
                targetState.ApplyInterval(heartbeatSeconds);
                TouchActivityLocked();

                return new HeartbeatResult
                {
                    Success = true,
                    ExitCode = 0,
                    PreviousHeartbeatSeconds = previousRunSeconds,
                    HeartbeatSeconds = heartbeatSeconds,
                    RunId = trimmedRunId,
                    UpdatedRuns = 1,
                    Status = GetStatusLocked()
                };
            }

            int previousDefault = _defaultHeartbeatSeconds;
            _defaultHeartbeatSeconds = heartbeatSeconds;
            int updatedRuns = 0;
            foreach (RunHeartbeatState state in _runHeartbeats.Values)
            {
                if (!state.HasExplicitOverride)
                {
                    state.ApplyInterval(heartbeatSeconds);
                    updatedRuns++;
                }
            }

            TouchActivityLocked();

            return new HeartbeatResult
            {
                Success = true,
                ExitCode = 0,
                PreviousHeartbeatSeconds = previousDefault,
                HeartbeatSeconds = heartbeatSeconds,
                UpdatedRuns = updatedRuns,
                Status = GetStatusLocked()
            };
        }
    }

    /// <summary>
    /// Live-resizes the active worker ceiling (<c>1..16</c>) without draining active runs
    /// or already-ready Standby Workers. Rejected with exit code <c>2</c> while draining
    /// or <c>DrainingWhenIdle</c>.
    /// </summary>
    public ScaleResult SetMaxWorkers(int newMaxWorkers)
    {
        if (newMaxWorkers < SupervisorOptions.MinMaxActiveWorkers ||
            newMaxWorkers > SupervisorOptions.MaxMaxActiveWorkers)
        {
            return new ScaleResult
            {
                Success = false,
                ExitCode = 2,
                PreviousCap = ActiveCap,
                ActiveCap = ActiveCap,
                Error = $"maxWorkers must be between {SupervisorOptions.MinMaxActiveWorkers} and {SupervisorOptions.MaxMaxActiveWorkers} (got {newMaxWorkers}).",
                Status = GetStatus()
            };
        }

        lock (_sync)
        {
            if (_disposed || _draining)
            {
                return new ScaleResult
                {
                    Success = false,
                    ExitCode = 2,
                    PreviousCap = _maxActiveWorkers,
                    ActiveCap = _maxActiveWorkers,
                    Error = "Worker pool supervisor is draining.",
                    Status = GetStatusLocked()
                };
            }

            if (_drainingWhenIdle)
            {
                return new ScaleResult
                {
                    Success = false,
                    ExitCode = 2,
                    PreviousCap = _maxActiveWorkers,
                    ActiveCap = _maxActiveWorkers,
                    Error = DrainingWhenIdleErrorMessage,
                    Status = GetStatusLocked()
                };
            }

            int previousCap = _maxActiveWorkers;
            _maxActiveWorkers = newMaxWorkers;
            if (!_maxConcurrentBootsIsExplicit)
            {
                _maxConcurrentBoots = SupervisorOptions.ComputeDefaultMaxConcurrentBoots(newMaxWorkers);
            }

            TouchActivityLocked();

            if (newMaxWorkers > previousCap)
            {
                foreach (ActiveWarmRequest warmReq in _activeWarmRequests)
                {
                    int expanded = Math.Min(warmReq.RequestedCount, newMaxWorkers);
                    if (expanded > _standbyTargets.GetValueOrDefault(warmReq.Version))
                    {
                        _standbyTargets[warmReq.Version] = expanded;
                    }
                }
            }
            else if (newMaxWorkers < previousCap)
            {
                foreach (int version in _standbyTargets.Keys.ToList())
                {
                    if (_standbyTargets[version] > newMaxWorkers)
                    {
                        _standbyTargets[version] = newMaxWorkers;
                    }
                }

                TrimSurplusLookaheadWorkersLocked(allowLookahead: true);
            }

            ScheduleLocked();

            PoolStatusSnapshot status = GetStatusLocked();
            Log(
                $"[supervisor] Scaled activeCap {previousCap} -> {newMaxWorkers} " +
                $"(active={status.Active}, booting={status.Booting}, readyStandby={status.ReadyStandby}, " +
                $"queued={status.QueuedRuns}, ramAdmissionAllowed={status.RamAdmissionAllowed}, bootThrottled={status.BootThrottled}).");

            return new ScaleResult
            {
                Success = true,
                ExitCode = 0,
                PreviousCap = previousCap,
                ActiveCap = newMaxWorkers,
                Status = status
            };
        }
    }

    /// <summary>
    /// Live-updates the concurrent boot ceiling (<c>1..16</c>) and marks it explicit so subsequent
    /// active-worker resizes preserve it. Rejected with exit code <c>2</c> while draining
    /// or <c>DrainingWhenIdle</c>.
    /// </summary>
    public ScaleResult SetMaxConcurrentBoots(int newMaxConcurrentBoots)
    {
        if (newMaxConcurrentBoots < SupervisorOptions.MinMaxConcurrentBoots ||
            newMaxConcurrentBoots > SupervisorOptions.MaxMaxConcurrentBoots)
        {
            return new ScaleResult
            {
                Success = false,
                ExitCode = 2,
                PreviousCap = MaxConcurrentBoots,
                ActiveCap = MaxConcurrentBoots,
                Error = $"maxConcurrentBoots must be between {SupervisorOptions.MinMaxConcurrentBoots} and {SupervisorOptions.MaxMaxConcurrentBoots} (got {newMaxConcurrentBoots}).",
                Status = GetStatus()
            };
        }

        lock (_sync)
        {
            if (_disposed || _draining)
            {
                return new ScaleResult
                {
                    Success = false,
                    ExitCode = 2,
                    PreviousCap = _maxConcurrentBoots,
                    ActiveCap = _maxConcurrentBoots,
                    Error = "Worker pool supervisor is draining.",
                    Status = GetStatusLocked()
                };
            }

            if (_drainingWhenIdle)
            {
                return new ScaleResult
                {
                    Success = false,
                    ExitCode = 2,
                    PreviousCap = _maxConcurrentBoots,
                    ActiveCap = _maxConcurrentBoots,
                    Error = DrainingWhenIdleErrorMessage,
                    Status = GetStatusLocked()
                };
            }

            int previousBootCap = _maxConcurrentBoots;
            _maxConcurrentBoots = newMaxConcurrentBoots;
            _maxConcurrentBootsIsExplicit = true;
            TouchActivityLocked();

            ScheduleLocked();

            PoolStatusSnapshot status = GetStatusLocked();
            Log(
                $"[supervisor] Scaled maxConcurrentBoots {previousBootCap} -> {newMaxConcurrentBoots} " +
                $"(active={status.Active}, booting={status.Booting}, readyStandby={status.ReadyStandby}, " +
                $"queued={status.QueuedRuns}, ramAdmissionAllowed={status.RamAdmissionAllowed}, bootThrottled={status.BootThrottled}).");

            return new ScaleResult
            {
                Success = true,
                ExitCode = 0,
                PreviousCap = previousBootCap,
                ActiveCap = newMaxConcurrentBoots,
                Status = status
            };
        }
    }

    /// <summary>
    /// Returns live aggregate and per-version worker counts.
    /// </summary>
    public PoolStatusSnapshot GetStatus()
    {
        lock (_sync)
        {
            return GetStatusLocked();
        }
    }

    /// <summary>
    /// Safely drains the supervisor when no work is in flight, refusing with exit code <c>2</c>
    /// and structured active-work counts if runs, queued shards, warm calls, or active workers exist.
    /// </summary>
    public Task<DrainResult> DrainAsync(CancellationToken cancellationToken = default)
    {
        return DrainAsync(DrainMode.Safe, cancellationToken);
    }

    /// <summary>
    /// Executes supervisor drain according to <paramref name="mode"/>:
    /// <see cref="DrainMode.Safe"/> refuses while work is in flight;
    /// <see cref="DrainMode.WhenIdle"/> latches <c>DrainingWhenIdle</c>, halts standby/warm/lookahead boots,
    /// and drains once all in-flight runs finish;
    /// <see cref="DrainMode.Force"/> cancels in-flight runs immediately with zero grace wait.
    /// </summary>
    public Task<DrainResult> DrainAsync(DrainMode mode, CancellationToken cancellationToken = default)
    {
        Task<DrainResult> task;
        lock (_sync)
        {
            if (_drainTask is not null)
            {
                task = _drainTask;
            }
            else if (mode == DrainMode.Force)
            {
                task = StartTerminalDrainLocked();
            }
            else if (mode == DrainMode.WhenIdle)
            {
                EnterDrainingWhenIdleLocked();
                if (!HasActiveWorkLocked())
                {
                    task = StartTerminalDrainLocked();
                }
                else
                {
                    _whenIdleCompletionTcs ??= new TaskCompletionSource<DrainResult>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    task = _whenIdleCompletionTcs.Task;
                }
            }
            else
            {
                (int activeRuns, int queuedRuns, int activeWarmCalls, int activeWorkers) = GetActiveWorkCountsLocked();
                if (activeRuns > 0 || queuedRuns > 0 || activeWarmCalls > 0 || activeWorkers > 0)
                {
                    return Task.FromResult(new DrainResult
                    {
                        Success = false,
                        ExitCode = 2,
                        TerminatedWorkers = 0,
                        ActiveRuns = activeRuns,
                        QueuedRuns = queuedRuns,
                        ActiveWarmCalls = activeWarmCalls,
                        DrainingWhenIdle = _drainingWhenIdle,
                        Error =
                            $"Cannot drain while work is in flight (activeRuns={activeRuns}, queuedRuns={queuedRuns}, " +
                            $"activeWarmCalls={activeWarmCalls}, activeWorkers={activeWorkers}). " +
                            "Use 'drain --when-idle' to wait or 'drain --force' to cancel immediately.",
                        Status = GetStatusLocked()
                    });
                }

                task = StartTerminalDrainLocked();
            }
        }

        return task.WaitAsync(cancellationToken);
    }

    private void EnterDrainingWhenIdleLocked()
    {
        if (_drainingWhenIdle)
        {
            return;
        }

        _drainingWhenIdle = true;
        _standbyTargets.Clear();
        Log("[supervisor] Entered DrainingWhenIdle state; halting standby/warm/lookahead boots.");

        if (_activeWarmCalls == 0)
        {
            foreach (ManagedWorker worker in _workers)
            {
                if (worker.State == WorkerState.Booting &&
                    worker.Purpose != WorkerBootPurpose.Demand &&
                    !_scheduler.HasPendingMatching((v, item) =>
                        !item.Cancelled &&
                        v == worker.Version &&
                        ProjectRootsEqual(item.ProjectRoot, worker.ProjectRoot)))
                {
                    worker.State = WorkerState.Terminating;
                    DetachDisconnectHandlerLocked(worker);
                    try
                    {
                        worker.BootCts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
        }
    }

    private Task<DrainResult> StartTerminalDrainLocked()
    {
        if (_drainTask is not null)
        {
            return _drainTask;
        }

        _draining = true;
        _drainingWhenIdle = false;
        Task<DrainResult> drainTask = ExecuteDrainAsync();
        _drainTask = drainTask;

        TaskCompletionSource<DrainResult>? whenIdleTcs = _whenIdleCompletionTcs;
        if (whenIdleTcs is not null)
        {
            _ = drainTask.ContinueWith(
                t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        whenIdleTcs.TrySetResult(t.Result);
                    }
                    else if (t.IsCanceled)
                    {
                        whenIdleTcs.TrySetCanceled();
                    }
                    else if (t.Exception is not null)
                    {
                        whenIdleTcs.TrySetException(t.Exception.InnerExceptions);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return drainTask;
    }

    private void MaybeTriggerDrainWhenIdleLocked()
    {
        if (!_drainingWhenIdle || _draining || _disposed || HasActiveWorkLocked())
        {
            return;
        }

        _ = StartTerminalDrainLocked();
    }

    private (int ActiveRuns, int QueuedRuns, int ActiveWarmCalls, int ActiveWorkers) GetActiveWorkCountsLocked()
    {
        return (_inFlightRuns + _preparingRuns, _scheduler.PendingCount, _activeWarmCalls, CountActiveLocked());
    }

    private bool HasActiveWorkLocked()
    {
        (int activeRuns, int queuedRuns, int activeWarmCalls, int activeWorkers) = GetActiveWorkCountsLocked();
        return activeRuns > 0 || queuedRuns > 0 || activeWarmCalls > 0 || activeWorkers > 0;
    }

    public Task<SupervisorIpcResponse> HandleIpcRequestAsync(
        SupervisorIpcRequest request,
        CancellationToken cancellationToken = default)
    {
        return HandleIpcRequestAsync(request, onProgress: null, cancellationToken);
    }

    /// <summary>
    /// Routes a control IPC request (<c>ping</c>, <c>warm</c>, <c>run</c>, <c>status</c>, <c>drain</c>)
    /// with optional per-run progress streaming callback.
    /// </summary>
    public async Task<SupervisorIpcResponse> HandleIpcRequestAsync(
        SupervisorIpcRequest request,
        Func<ProgressEvent, Task>? onProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        switch (request.Command.Trim().ToLowerInvariant())
        {
            case SupervisorIpcCommands.Ping:
            {
                PoolStatusSnapshot status = GetStatus();
                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = !status.Draining,
                    ExitCode = status.Draining ? 2 : 0,
                    IsDraining = status.Draining,
                    IsDrainingWhenIdle = status.DrainingWhenIdle,
                    Status = status
                };
            }

            case SupervisorIpcCommands.Status:
            {
                PoolStatusSnapshot status = GetStatus();
                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = true,
                    ExitCode = 0,
                    IsDraining = status.Draining,
                    IsDrainingWhenIdle = status.DrainingWhenIdle,
                    Status = status
                };
            }

            case var cmd when string.Equals(cmd, SupervisorIpcCommands.SetMaxWorkers, StringComparison.OrdinalIgnoreCase):
            {
                if (request.MaxWorkers is not int requestedMaxWorkers)
                {
                    PoolStatusSnapshot status = GetStatus();
                    var missingErr = new ScaleResult
                    {
                        Success = false,
                        ExitCode = 2,
                        PreviousCap = status.ActiveCap,
                        ActiveCap = status.ActiveCap,
                        Error = $"maxWorkers ({SupervisorOptions.MinMaxActiveWorkers}..{SupervisorOptions.MaxMaxActiveWorkers}) is required.",
                        Status = status
                    };
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = missingErr.Error,
                        IsDraining = status.Draining,
                        IsDrainingWhenIdle = status.DrainingWhenIdle,
                        Status = status,
                        ScaleResult = missingErr
                    };
                }

                ScaleResult scale = SetMaxWorkers(requestedMaxWorkers);
                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = scale.Success,
                    ExitCode = scale.ExitCode,
                    Error = scale.Error,
                    IsDraining = scale.Status?.Draining ?? IsDraining,
                    IsDrainingWhenIdle = scale.Status?.DrainingWhenIdle ?? IsDrainingWhenIdle,
                    Status = scale.Status,
                    ScaleResult = scale
                };
            }

            case var cmd when string.Equals(cmd, SupervisorIpcCommands.SetMaxConcurrentBoots, StringComparison.OrdinalIgnoreCase):
            {
                if (request.MaxConcurrentBoots is not int requestedMaxConcurrentBoots)
                {
                    PoolStatusSnapshot status = GetStatus();
                    var missingErr = new ScaleResult
                    {
                        Success = false,
                        ExitCode = 2,
                        PreviousCap = status.MaxConcurrentBoots,
                        ActiveCap = status.MaxConcurrentBoots,
                        Error = $"maxConcurrentBoots ({SupervisorOptions.MinMaxConcurrentBoots}..{SupervisorOptions.MaxMaxConcurrentBoots}) is required.",
                        Status = status
                    };
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = missingErr.Error,
                        IsDraining = status.Draining,
                        IsDrainingWhenIdle = status.DrainingWhenIdle,
                        Status = status,
                        ScaleResult = missingErr
                    };
                }

                ScaleResult scale = SetMaxConcurrentBoots(requestedMaxConcurrentBoots);
                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = scale.Success,
                    ExitCode = scale.ExitCode,
                    Error = scale.Error,
                    IsDraining = scale.Status?.Draining ?? IsDraining,
                    IsDrainingWhenIdle = scale.Status?.DrainingWhenIdle ?? IsDrainingWhenIdle,
                    Status = scale.Status,
                    ScaleResult = scale
                };
            }

            case var cmd when string.Equals(cmd, SupervisorIpcCommands.SetHeartbeatSeconds, StringComparison.OrdinalIgnoreCase):
            {
                if (request.HeartbeatSeconds is not int requestedHeartbeatSeconds)
                {
                    PoolStatusSnapshot status = GetStatus();
                    int currentDefault;
                    lock (_sync)
                    {
                        currentDefault = _defaultHeartbeatSeconds;
                    }

                    var missingErr = new HeartbeatResult
                    {
                        Success = false,
                        ExitCode = 2,
                        PreviousHeartbeatSeconds = currentDefault,
                        HeartbeatSeconds = currentDefault,
                        RunId = string.IsNullOrWhiteSpace(request.RunId) ? null : request.RunId.Trim(),
                        Error = $"heartbeatSeconds ({SupervisorOptions.MinHeartbeatSeconds}..{SupervisorOptions.MaxHeartbeatSeconds}) is required.",
                        Status = status
                    };
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = missingErr.Error,
                        IsDraining = status.Draining,
                        IsDrainingWhenIdle = status.DrainingWhenIdle,
                        Status = status,
                        HeartbeatResult = missingErr
                    };
                }

                HeartbeatResult hb = SetHeartbeatSeconds(requestedHeartbeatSeconds, request.RunId);
                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = hb.Success,
                    ExitCode = hb.ExitCode,
                    Error = hb.Error,
                    IsDraining = hb.Status?.Draining ?? IsDraining,
                    IsDrainingWhenIdle = hb.Status?.DrainingWhenIdle ?? IsDrainingWhenIdle,
                    Status = hb.Status,
                    HeartbeatResult = hb
                };
            }

            case SupervisorIpcCommands.Warm:
            {
                TimeSpan? bootTimeout = request.BootTimeoutSeconds is > 0
                    ? TimeSpan.FromSeconds(request.BootTimeoutSeconds.Value)
                    : null;
                WarmResult warm = await WarmAsync(
                    request.Version,
                    request.Count,
                    bootTimeout,
                    cancellationToken).ConfigureAwait(false);

                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = warm.Success,
                    ExitCode = warm.ExitCode,
                    Error = warm.Error,
                    IsDraining = warm.Status?.Draining ?? IsDraining,
                    IsDrainingWhenIdle = warm.Status?.DrainingWhenIdle ?? IsDrainingWhenIdle,
                    Status = warm.Status,
                    WarmResult = warm
                };
            }

            case SupervisorIpcCommands.Run:
            {
                if (request.Run is null)
                {
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = "Run payload is required."
                    };
                }

                if (!TryParseShardGranularity(request.Run.ShardGranularity, out ShardGranularity parsedGranularity, out string? granularityError))
                {
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = granularityError
                    };
                }

                if (request.Run.SplitThresholdSeconds <= 0)
                {
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = $"--split-threshold-seconds must be >= 1 (got {request.Run.SplitThresholdSeconds})."
                    };
                }

                if (request.Run.TelemetryHistoryCap is int requestedCap &&
                    requestedCap < SupervisorOptions.MinTelemetryHistoryCap)
                {
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = $"--telemetry-history-cap must be >= {SupervisorOptions.MinTelemetryHistoryCap} (got {requestedCap})."
                    };
                }

                if (request.Run.HeartbeatSeconds is int requestedHeartbeat &&
                    (requestedHeartbeat < SupervisorOptions.MinHeartbeatSeconds ||
                     requestedHeartbeat > SupervisorOptions.MaxHeartbeatSeconds))
                {
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = $"--heartbeat-seconds must be between {SupervisorOptions.MinHeartbeatSeconds} and {SupervisorOptions.MaxHeartbeatSeconds} (got {requestedHeartbeat})."
                    };
                }

                var runOptions = new OneShotRunOptions
                {
                    RevitVersion = request.Run.Version,
                    AssemblyPath = request.Run.AssemblyPath,
                    TrxPath = request.Run.TrxPath,
                    Filters = request.Run.Filters ?? Array.Empty<string>(),
                    Category = ResolvePayloadCategory(request.Run),
                    Categories = request.Run.Categories ?? Array.Empty<string>(),
                    BootTimeout = TimeSpan.FromSeconds(Math.Max(0.05, request.Run.BootTimeoutSeconds)),
                    InactivityTimeout = TimeSpan.FromSeconds(Math.Max(0.05, request.Run.InactivityTimeoutSeconds)),
                    ExecutionTimeout = TimeSpan.FromSeconds(Math.Max(0.05, request.Run.ExecutionTimeoutSeconds)),
                    WorkerId = request.Run.WorkerId,
                    ProjectRoot = !string.IsNullOrWhiteSpace(request.Run.ProjectRoot)
                        ? request.Run.ProjectRoot
                        : _options.ProjectRoot,
                    Shards = request.Run.Shards,
                    Diagnostics = request.Run.Diagnostics,
                    ShardGranularity = parsedGranularity,
                    SplitThresholdSeconds = request.Run.SplitThresholdSeconds,
                    StreamProgress = request.StreamProgress,
                    HeartbeatSeconds = request.Run.HeartbeatSeconds,
                    TelemetryHistoryCap = request.Run.TelemetryHistoryCap
                };

                string? explicitRunId = !string.IsNullOrWhiteSpace(request.Run.RunId)
                    ? request.Run.RunId
                    : request.RunId;

                OneShotRunResult result = await RunCoreAsync(
                    runOptions,
                    explicitRunId,
                    request.StreamProgress ? onProgress : null,
                    cancellationToken).ConfigureAwait(false);
                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = result.Success,
                    ExitCode = result.ExitCode,
                    Error = result.Error,
                    IsDraining = IsDraining,
                    IsDrainingWhenIdle = IsDrainingWhenIdle,
                    RunResult = result
                };
            }

            case SupervisorIpcCommands.Drain:
            {
                if (request.WhenIdle && request.Force)
                {
                    PoolStatusSnapshot status = GetStatus();
                    var invalidDrain = new DrainResult
                    {
                        Success = false,
                        ExitCode = 2,
                        ActiveRuns = status.ActiveRuns,
                        QueuedRuns = status.QueuedRuns,
                        ActiveWarmCalls = status.ActiveWarmCalls,
                        DrainingWhenIdle = status.DrainingWhenIdle,
                        Error = "--when-idle and --force cannot be combined.",
                        Status = status
                    };
                    return new SupervisorIpcResponse
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        ExitCode = 2,
                        Error = invalidDrain.Error,
                        IsDraining = status.Draining,
                        IsDrainingWhenIdle = status.DrainingWhenIdle,
                        Status = status,
                        DrainResult = invalidDrain
                    };
                }

                DrainMode mode = request.Force
                    ? DrainMode.Force
                    : (request.WhenIdle ? DrainMode.WhenIdle : DrainMode.Safe);

                DrainResult drain = await DrainAsync(mode, cancellationToken).ConfigureAwait(false);
                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = drain.Success,
                    ExitCode = drain.ExitCode,
                    Error = drain.Error,
                    IsDraining = drain.Status?.Draining ?? IsDraining,
                    IsDrainingWhenIdle = drain.Status?.DrainingWhenIdle ?? IsDrainingWhenIdle,
                    Status = drain.Status,
                    DrainResult = drain
                };
            }

            default:
                return new SupervisorIpcResponse
                {
                    RequestId = request.RequestId,
                    Success = false,
                    ExitCode = 2,
                    Error = $"Unsupported IPC command '{request.Command}'."
                };
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
        }

        try
        {
            await DrainAsync(DrainMode.Force, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Best-effort drain during disposal.
            Log($"[supervisor] Warning: drain failed during disposal: {ex.Message}");
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _idleTimer?.Dispose();
            _idleTimer = null;
            _lookaheadWakeTimer?.Dispose();
            _lookaheadWakeTimer = null;
            _bundleLease?.Dispose();
            _bundleLease = null;
        }

        _supervisorCts.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Extension seam for #234 sharding and #235 fair round-robin queueing: acquires a single
    /// ready worker for <paramref name="version"/>, waiting for an already-booting worker or
    /// launching on demand within <see cref="SupervisorOptions.MaxActiveWorkers"/>.
    /// </summary>
    internal async Task<WorkerAssignment> AcquireWorkerAsync(
        Guid runId,
        int version,
        string? preferredWorkerId,
        string projectRoot,
        TimeSpan bootTimeout,
        CancellationToken cancellationToken,
        double estimatedWeightMs = 0.0)
    {
        string resolvedProjectRoot = TestExecutionHelper.ResolveProjectRoot(projectRoot, assemblyPath: null);
        PendingWorkItem pending;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_draining)
            {
                throw new OperationCanceledException("Worker pool supervisor is draining.");
            }

            PruneDeadStandbyLocked();

            if (CountActiveLocked() < ActiveCap &&
                !_scheduler.HasPendingMatching((v, item) =>
                    !item.Cancelled &&
                    v == version &&
                    ProjectRootsEqual(item.ProjectRoot, resolvedProjectRoot)))
            {
                ManagedWorker? readyWorker = FindHealthyStandbyLocked(version, resolvedProjectRoot);
                if (readyWorker is not null)
                {
                    AssignWorkerToActiveLocked(readyWorker, estimatedWeightMs);
                    _scheduler.RecordDispatch(runId);
                    ScheduleLocked(bootTimeout);
                    return new WorkerAssignment(readyWorker, readyWorker.Process!, readyWorker.PipeClient!);
                }
            }

            pending = new PendingWorkItem(runId, version, preferredWorkerId, resolvedProjectRoot, bootTimeout, estimatedWeightMs);
            _scheduler.Enqueue(runId, version, pending);
            ScheduleLocked(bootTimeout);
        }

        try
        {
            return await pending.AssignmentTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await CancelPendingWorkItemAsync(pending).ConfigureAwait(false);
            throw;
        }
    }

    internal Task ReleaseAndTerminateConsumedWorkerAsync(ManagedWorker worker)
    {
        return TerminateWorkerOnceAsync(worker, bootFailureError: null, isBootCancellation: false);
    }

    private async Task CancelPendingWorkItemAsync(PendingWorkItem pending)
    {
        WorkerAssignment? raceAssignment = null;
        lock (_sync)
        {
            pending.Cancelled = true;
            _scheduler.Remove(pending.RunId, pending);
            if (pending.AssignmentTcs.Task.IsCompletedSuccessfully)
            {
                raceAssignment = pending.AssignmentTcs.Task.Result;
            }
            else if (!_draining && !_disposed)
            {
                if (_drainingWhenIdle)
                {
                    MaybeTriggerDrainWhenIdleLocked();
                }

                if (!_draining)
                {
                    ScheduleLocked();
                }
            }
        }

        if (raceAssignment is not null)
        {
            await ReleaseAndTerminateConsumedWorkerAsync(raceAssignment.Worker).ConfigureAwait(false);
        }
    }

    private void ApplyLazyLatestPolicyOnDispatch(int version)
    {
        int latestVersion;
        try
        {
            latestVersion = _currentLatestVersionProvider();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log($"[supervisor] Warning: failed to resolve CURRENT_LATEST_VERSION for lazy standby policy: {ex.Message}");
            return;
        }

        if (version != latestVersion)
        {
            return;
        }

        lock (_sync)
        {
            if (_draining || _drainingWhenIdle || _disposed)
            {
                return;
            }

            int currentTarget = _standbyTargets.GetValueOrDefault(latestVersion);
            if (currentTarget < 1)
            {
                _standbyTargets[latestVersion] = 1;
            }
        }
    }

    private void ScheduleLocked(TimeSpan? overrideBootTimeout = null)
    {
        if (_draining || _disposed)
        {
            return;
        }

        PruneDeadStandbyLocked();

        // 1. Dispatch any ready standby workers to matching queued items in fair round-robin order,
        //    strictly keeping Active <= MaxActiveWorkers.
        while (CountActiveLocked() < ActiveCap &&
               _scheduler.TryDequeueMatching(
                   (version, item) => item.Cancelled || FindHealthyStandbyLocked(version, item.ProjectRoot) is not null,
                   out Guid matchedRunId,
                   out PendingWorkItem? pending))
        {
            if (pending is null || pending.Cancelled)
            {
                continue;
            }

            ManagedWorker? ready = FindHealthyStandbyLocked(pending.Version, pending.ProjectRoot);
            if (ready is null)
            {
                _scheduler.Enqueue(matchedRunId, pending.Version, pending);
                break;
            }

            AssignWorkerToActiveLocked(ready, pending.EstimatedWeightMs);
            pending.AssignmentTcs.TrySetResult(new WorkerAssignment(ready, ready.Process!, ready.PipeClient!));
        }

        if (_scheduler.PendingCount == 0)
        {
            TrimSurplusLookaheadWorkersLocked(allowLookahead: true);
        }

        // 2. Ensure queued items have booting workers within baseline cap MaxActiveWorkers
        //    in fair round-robin order (or evict idle mismatched standby if at cap).
        var accountedBooting = new Dictionary<(int Version, string NormalizedProjectRoot), int>(
            VersionProjectRootComparer.Instance);
        foreach (ManagedWorker worker in _workers)
        {
            if (worker.State == WorkerState.Booting)
            {
                var workerKey = (worker.Version, NormalizeProjectRoot(worker.ProjectRoot));
                accountedBooting[workerKey] = accountedBooting.GetValueOrDefault(workerKey) + 1;
            }
        }

        IReadOnlyList<(Guid RunId, int Version, PendingWorkItem Item)> orderedPending =
            _scheduler.GetRoundRobinPlan();
        foreach ((Guid _, int version, PendingWorkItem pending) in orderedPending)
        {
            if (pending.Cancelled)
            {
                continue;
            }

            var pendingKey = (version, NormalizeProjectRoot(pending.ProjectRoot));
            int existingBooting = accountedBooting.GetValueOrDefault(pendingKey);
            if (existingBooting > 0)
            {
                accountedBooting[pendingKey] = existingBooting - 1;
                continue;
            }

            if (CountBootingLocked() >= _maxConcurrentBoots)
            {
                break;
            }

            if (CountTotalSlotsLocked() < ActiveCap)
            {
                if (IsRamAdmissionAllowedLocked())
                {
                    LaunchWorkerLocked(
                        version,
                        pending.PreferredWorkerId,
                        pending.ProjectRoot,
                        pending.BootTimeout,
                        WorkerBootPurpose.Demand);
                }
                else
                {
                    // RAM admission blocked scaling above the floor; evict an idle mismatched standby
                    // so active demand can reach the guaranteed floor (or free RAM/slots).
                    if (CountActiveLocked() < ActiveCap &&
                        TryEvictIdleStandbyForOtherWorkLocked(orderedPending))
                    {
                        break;
                    }

                    break;
                }
            }
            else if (CountActiveLocked() < ActiveCap)
            {
                // Reclaim one idle standby worker from another version or project root so active execution can use all cap slots.
                if (TryEvictIdleStandbyForOtherWorkLocked(orderedPending))
                {
                    // Eviction transitions the victim to Terminating and re-triggers ScheduleLocked upon exit.
                    break;
                }
            }
        }

        // 3. Strictly demand-gated, shimmed-only, effective-RAM-guarded bounded multi-worker
        //    lookahead (S2 B). Permits up to min(pendingShards, finishingSoonWorkers, MaxConcurrentBoots)
        //    lookahead slots above ActiveCap with 1-for-1 slot reservation per finishing-soon worker
        //    (remainingMs <= B_boot) so overrun shards never trigger repeated re-spawns.
        if (!_drainingWhenIdle &&
            _launcher.UsesCleanShim &&
            CountActiveLocked() == ActiveCap &&
            _scheduler.PendingCount > 0)
        {
            ReconcileLookaheadReservationsLocked();
            int lookaheadCap = ComputeLookaheadCapLocked();
            int reservedLookahead = CountLiveLookaheadWorkersLocked();

            while (CountTotalSlotsLocked() < ActiveCap + lookaheadCap &&
                   reservedLookahead < lookaheadCap &&
                   CountBootingLocked() < _maxConcurrentBoots &&
                   EvaluateRamAdmissionLocked().EffectiveAvailableBytes >= _options.LookaheadMinAvailableMemoryBytes)
            {
                ManagedWorker? targetActive = FindNextUnreservedFinishingSoonWorkerLocked();
                if (targetActive is null)
                {
                    break;
                }

                if (!TryPeekNextUnreservedLookaheadCandidateLocked(
                        reservedLookahead,
                        out int lookaheadVersion,
                        out PendingWorkItem? lookaheadItem) ||
                    lookaheadItem is null ||
                    lookaheadItem.Cancelled)
                {
                    break;
                }

                ManagedWorker? launched = LaunchWorkerLocked(
                    lookaheadVersion,
                    lookaheadItem.PreferredWorkerId,
                    lookaheadItem.ProjectRoot,
                    lookaheadItem.BootTimeout,
                    WorkerBootPurpose.Lookahead,
                    reservedForActiveSlotId: targetActive.SlotId);

                if (launched is null)
                {
                    break;
                }

                reservedLookahead++;
            }
        }

        UpdateLookaheadWakeTimerLocked();

        // 4. Inside baseline cap MaxActiveWorkers: replenish background standby targets
        //    only when no pending item is starving for slots.
        if (!_drainingWhenIdle && _scheduler.PendingCount == 0)
        {
            foreach ((int version, int targetCount) in _standbyTargets.OrderBy(kvp => kvp.Key))
            {
                if (targetCount <= 0)
                {
                    continue;
                }

                if (CountBootingLocked() >= _maxConcurrentBoots)
                {
                    break;
                }

                string defaultProjectRoot = ResolveSupervisorProjectRoot(version);
                int currentStandbyAndBooting = _workers.Count(w =>
                    w.Version == version &&
                    ProjectRootsEqual(w.ProjectRoot, defaultProjectRoot) &&
                    w.State is WorkerState.Booting or WorkerState.ReadyStandby);

                while (currentStandbyAndBooting < targetCount &&
                       CountTotalSlotsLocked() < ActiveCap &&
                       CountBootingLocked() < _maxConcurrentBoots &&
                       IsRamAdmissionAllowedLocked())
                {
                    LaunchWorkerLocked(
                        version,
                        preferredWorkerId: null,
                        defaultProjectRoot,
                        overrideBootTimeout ?? _options.DefaultBootTimeout,
                        WorkerBootPurpose.StandbyTarget);
                    currentStandbyAndBooting++;
                }
            }
        }
    }

    private void TrimSurplusLookaheadWorkersLocked(bool allowLookahead)
    {
        int allowedLookahead = allowLookahead
            ? ComputeLookaheadCapLocked()
            : 0;
        int maxAllowed = ActiveCap + allowedLookahead;

        while (CountNonTerminatingWorkersLocked() > maxAllowed)
        {
            ManagedWorker? victim = _workers
                .Where(w =>
                    (w.Purpose == WorkerBootPurpose.Lookahead && w.State is WorkerState.Booting or WorkerState.ReadyStandby) ||
                    w.State == WorkerState.Booting)
                .OrderByDescending(w => w.Purpose == WorkerBootPurpose.Lookahead)
                .ThenBy(w => w.State == WorkerState.Booting ? 0 : 1)
                .ThenBy(w => w.Purpose == WorkerBootPurpose.StandbyTarget ? 0 : 1)
                .FirstOrDefault();

            if (victim is null)
            {
                break;
            }

            if (victim.State == WorkerState.ReadyStandby)
            {
                victim.State = WorkerState.Terminating;
                DetachDisconnectHandlerLocked(victim);
                Log($"[supervisor] Trimming surplus lookahead standby PID={victim.Process?.ProcessId} (Revit {victim.Version}) with empty queue.");
                TrackBackgroundTask(Task.Run(() => TerminateAndRemoveWorkerAsync(victim)));
            }
            else if (victim.State == WorkerState.Booting)
            {
                victim.State = WorkerState.Terminating;
                DetachDisconnectHandlerLocked(victim);
                Log($"[supervisor] Cancelling surplus lookahead boot (Revit {victim.Version}, workerId={victim.WorkerId}) with empty queue.");
                try
                {
                    victim.BootCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private bool TryEvictIdleStandbyForOtherWorkLocked(
        IReadOnlyList<(Guid RunId, int Version, PendingWorkItem Item)> orderedPending)
    {
        var queuedTargets = new HashSet<(int Version, string NormalizedProjectRoot)>(
            VersionProjectRootComparer.Instance);
        foreach ((Guid _, int version, PendingWorkItem item) in orderedPending)
        {
            if (!item.Cancelled)
            {
                queuedTargets.Add((version, NormalizeProjectRoot(item.ProjectRoot)));
            }
        }

        ManagedWorker? victim = _workers.FirstOrDefault(w =>
            w.State == WorkerState.ReadyStandby &&
            !queuedTargets.Contains((w.Version, NormalizeProjectRoot(w.ProjectRoot))));

        if (victim is null)
        {
            return false;
        }

        victim.State = WorkerState.Terminating;
        DetachDisconnectHandlerLocked(victim);
        Log($"[supervisor] Evicting idle standby worker PID={victim.Process?.ProcessId} (Revit {victim.Version}, root='{victim.ProjectRoot}') to free cap slot.");

        TrackBackgroundTask(Task.Run(() => TerminateAndRemoveWorkerAsync(victim)));
        return true;
    }

    private void PruneDeadStandbyLocked()
    {
        for (int i = _workers.Count - 1; i >= 0; i--)
        {
            ManagedWorker worker = _workers[i];
            if (worker.State != WorkerState.ReadyStandby)
            {
                continue;
            }

            bool alive = worker.Process is { HasExited: false } &&
                         worker.PipeClient is { IsConnected: true };
            if (!alive)
            {
                worker.State = WorkerState.Terminating;
                DetachDisconnectHandlerLocked(worker);
                TrackBackgroundTask(Task.Run(() => TerminateAndRemoveWorkerAsync(worker)));
            }
        }
    }

    private ManagedWorker? FindHealthyStandbyLocked(int version, string projectRoot)
    {
        return _workers.FirstOrDefault(w =>
            w.Version == version &&
            ProjectRootsEqual(w.ProjectRoot, projectRoot) &&
            w.State == WorkerState.ReadyStandby &&
            w.Process is { HasExited: false } &&
            w.PipeClient is { IsConnected: true });
    }

    private void AssignWorkerToActiveLocked(ManagedWorker worker, double estimatedWeightMs = 0.0)
    {
        worker.State = WorkerState.Active;
        worker.ActiveStartTimestamp = _timeProvider.GetTimestamp();
        worker.EstimatedDurationMs = Math.Max(0.0, estimatedWeightMs);
        worker.ReservedForActiveSlotId = null;
        DetachDisconnectHandlerLocked(worker);
    }

    private ManagedWorker? LaunchWorkerLocked(
        int version,
        string? preferredWorkerId,
        string? projectRootOverride,
        TimeSpan bootTimeout,
        WorkerBootPurpose purpose,
        Guid? reservedForActiveSlotId = null)
    {
        RevitInstallation? installation = _discovery.TryFindInstallation(version);
        if (installation is null)
        {
            var missingEx = new DirectoryNotFoundException(
                $"Autodesk Revit {version} installation was not found.");
            FailOnePendingLocked(version, projectRootOverride, missingEx);
            _standbyTargets.Remove(version);
            return null;
        }

        string workerId = string.IsNullOrWhiteSpace(preferredWorkerId)
            ? WorkerLaunchRequest.CreateWorkerId()
            : preferredWorkerId.Trim();

        string projectRoot = TestExecutionHelper.ResolveProjectRoot(
            !string.IsNullOrWhiteSpace(projectRootOverride) ? projectRootOverride : _options.ProjectRoot,
            installation.ExecutablePath);
        var linkedBootCts = CancellationTokenSource.CreateLinkedTokenSource(_supervisorCts.Token);

        var worker = new ManagedWorker(
            version,
            workerId,
            installation.ExecutablePath,
            projectRoot,
            bootTimeout,
            purpose,
            linkedBootCts)
        {
            ReservedForActiveSlotId = reservedForActiveSlotId
        };

        _workers.Add(worker);
        Log($"[supervisor] Launching worker (Revit {version}, workerId={workerId}, purpose={purpose}, root='{projectRoot}').");

        TrackBackgroundTask(Task.Run(() => BootWorkerAsync(worker)));
        return worker;
    }

    private double GetCachedBootDurationMsLocked(int version)
    {
        if (_cachedBootDurationMs.TryGetValue(version, out double cachedMs) &&
            double.IsFinite(cachedMs) &&
            cachedMs > 0.0)
        {
            return cachedMs;
        }

        return FixtureTimingCache.DefaultBootDurationPriorMs;
    }

    private double GetRemainingDurationMsLocked(ManagedWorker worker)
    {
        double elapsedMs = Math.Max(0.0, _timeProvider.GetElapsedTime(worker.ActiveStartTimestamp).TotalMilliseconds);
        return Math.Max(0.0, worker.EstimatedDurationMs - elapsedMs);
    }

    private int CountFinishingSoonWorkersLocked()
    {
        int count = 0;
        foreach (ManagedWorker worker in _workers)
        {
            if (worker.State == WorkerState.Active &&
                GetRemainingDurationMsLocked(worker) <= GetCachedBootDurationMsLocked(worker.Version))
            {
                count++;
            }
        }

        return count;
    }

    private int CountLiveLookaheadWorkersLocked()
    {
        int count = 0;
        foreach (ManagedWorker worker in _workers)
        {
            if (worker.Purpose == WorkerBootPurpose.Lookahead &&
                worker.State is WorkerState.Booting or WorkerState.ReadyStandby)
            {
                count++;
            }
        }

        return count;
    }

    private int ComputeLookaheadCapLocked()
    {
        if (_drainingWhenIdle ||
            !_launcher.UsesCleanShim ||
            CountActiveLocked() < ActiveCap ||
            _scheduler.PendingCount == 0)
        {
            return 0;
        }

        int finishingSoon = CountFinishingSoonWorkersLocked();
        if (finishingSoon <= 0)
        {
            return 0;
        }

        return Math.Min(_scheduler.PendingCount, Math.Min(finishingSoon, _maxConcurrentBoots));
    }

    private void ReconcileLookaheadReservationsLocked()
    {
        var activeIds = new HashSet<Guid>();
        foreach (ManagedWorker worker in _workers)
        {
            if (worker.State == WorkerState.Active)
            {
                activeIds.Add(worker.SlotId);
            }
        }

        var reservedActiveIds = new HashSet<Guid>();
        var staleLookaheads = new List<ManagedWorker>();
        foreach (ManagedWorker worker in _workers)
        {
            if (worker.Purpose != WorkerBootPurpose.Lookahead ||
                worker.State is not (WorkerState.Booting or WorkerState.ReadyStandby))
            {
                continue;
            }

            if (worker.ReservedForActiveSlotId is Guid targetId &&
                activeIds.Contains(targetId) &&
                reservedActiveIds.Add(targetId))
            {
                continue;
            }

            worker.ReservedForActiveSlotId = null;
            staleLookaheads.Add(worker);
        }

        foreach (ManagedWorker stale in staleLookaheads)
        {
            ManagedWorker? replacement = FindNextUnreservedFinishingSoonWorkerLocked(reservedActiveIds);
            if (replacement is null)
            {
                break;
            }

            stale.ReservedForActiveSlotId = replacement.SlotId;
            reservedActiveIds.Add(replacement.SlotId);
        }
    }

    private ManagedWorker? FindNextUnreservedFinishingSoonWorkerLocked(HashSet<Guid>? alreadyReservedOverride = null)
    {
        HashSet<Guid> reserved;
        if (alreadyReservedOverride is not null)
        {
            reserved = alreadyReservedOverride;
        }
        else
        {
            reserved = new HashSet<Guid>();
            foreach (ManagedWorker worker in _workers)
            {
                if (worker.Purpose == WorkerBootPurpose.Lookahead &&
                    worker.State is WorkerState.Booting or WorkerState.ReadyStandby &&
                    worker.ReservedForActiveSlotId is Guid targetId)
                {
                    reserved.Add(targetId);
                }
            }
        }

        ManagedWorker? best = null;
        double bestRemainingMs = double.PositiveInfinity;
        foreach (ManagedWorker worker in _workers)
        {
            if (worker.State != WorkerState.Active || reserved.Contains(worker.SlotId))
            {
                continue;
            }

            double remainingMs = GetRemainingDurationMsLocked(worker);
            double bootMs = GetCachedBootDurationMsLocked(worker.Version);
            if (remainingMs > bootMs)
            {
                continue;
            }

            if (best is null ||
                remainingMs < bestRemainingMs ||
                (Math.Abs(remainingMs - bestRemainingMs) <= 1e-9 && worker.SlotId.CompareTo(best.SlotId) < 0))
            {
                best = worker;
                bestRemainingMs = remainingMs;
            }
        }

        return best;
    }

    private bool TryPeekNextUnreservedLookaheadCandidateLocked(
        int skipCount,
        out int version,
        out PendingWorkItem? item)
    {
        IReadOnlyList<(Guid RunId, int Version, PendingWorkItem Item)> orderedPending =
            _scheduler.GetRoundRobinPlan();
        int nonCancelledSeen = 0;
        foreach ((Guid _, int candidateVersion, PendingWorkItem candidateItem) in orderedPending)
        {
            if (candidateItem.Cancelled)
            {
                continue;
            }

            if (nonCancelledSeen == skipCount)
            {
                version = candidateVersion;
                item = candidateItem;
                return true;
            }

            nonCancelledSeen++;
        }

        version = 0;
        item = null;
        return false;
    }

    private void UpdateLookaheadWakeTimerLocked()
    {
        if (_draining ||
            _disposed ||
            _drainingWhenIdle ||
            !_launcher.UsesCleanShim ||
            CountActiveLocked() < ActiveCap)
        {
            DisarmLookaheadWakeTimerLocked();
            return;
        }

        int pendingShards = _scheduler.PendingCount;
        int liveLookahead = CountLiveLookaheadWorkersLocked();
        if (pendingShards <= liveLookahead || liveLookahead >= _maxConcurrentBoots)
        {
            DisarmLookaheadWakeTimerLocked();
            return;
        }

        double? earliestDelayMs = null;
        foreach (ManagedWorker worker in _workers)
        {
            if (worker.State != WorkerState.Active)
            {
                continue;
            }

            double remainingMs = GetRemainingDurationMsLocked(worker);
            double bootMs = GetCachedBootDurationMsLocked(worker.Version);
            double delayMs = remainingMs - bootMs;
            if (delayMs > 0.0 && (!earliestDelayMs.HasValue || delayMs < earliestDelayMs.Value))
            {
                earliestDelayMs = delayMs;
            }
        }

        if (!earliestDelayMs.HasValue)
        {
            DisarmLookaheadWakeTimerLocked();
            return;
        }

        long dueTicks = Math.Max(1L, (long)Math.Ceiling(earliestDelayMs.Value * TimeSpan.TicksPerMillisecond));
        long maxTicks = TimeSpan.FromDays(1).Ticks;
        var dueTime = TimeSpan.FromTicks(Math.Min(dueTicks, maxTicks));

        if (_lookaheadWakeTimer is null)
        {
            _lookaheadWakeTimer = _timeProvider.CreateTimer(
                OnLookaheadWakeTimerElapsed,
                state: null,
                dueTime: dueTime,
                period: Timeout.InfiniteTimeSpan);
        }
        else
        {
            _lookaheadWakeTimer.Change(dueTime, Timeout.InfiniteTimeSpan);
        }
    }

    private void DisarmLookaheadWakeTimerLocked()
    {
        _lookaheadWakeTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void OnLookaheadWakeTimerElapsed(object? state)
    {
        lock (_sync)
        {
            if (_draining || _disposed || _drainingWhenIdle)
            {
                return;
            }

            ScheduleLocked();
        }
    }

    private async Task BootWorkerAsync(ManagedWorker worker)
    {
        try
        {
            StartupBootProtector? protector = TestExecutionHelper.ResolveStartupBootProtector(
                _launcher,
                _startupProtector,
                _diagnosticLogger,
                _desktopLockProbe);

            (LaunchedWorkerProcess Process, IPipeTestClient PipeClient)? booted =
                await BootWorkerWithPrePipeRetryAsync(worker, protector).ConfigureAwait(false);
            if (booted is null)
            {
                return;
            }

            (LaunchedWorkerProcess process, IPipeTestClient pipeClient) = booted.Value;

            bool isBootCancelled;
            lock (_sync)
            {
                isBootCancelled = _draining || _disposed || IsBootCancellationRequestedSafe(worker);
                if (isBootCancelled || worker.State == WorkerState.Terminating)
                {
                    worker.State = WorkerState.Terminating;
                }
                else
                {
                    if (CountActiveLocked() < ActiveCap)
                    {
                        PendingWorkItem? matched = DequeuePendingForWorkerLocked(worker.Version, worker.ProjectRoot);
                        if (matched is not null)
                        {
                            AssignWorkerToActiveLocked(worker, matched.EstimatedWeightMs);
                            matched.AssignmentTcs.TrySetResult(new WorkerAssignment(worker, process, pipeClient));
                            worker.WarmWaitTcs.TrySetResult(true);
                            Log($"[supervisor] Worker PID={process.ProcessId} (Revit {worker.Version}) ready ({worker.State}).");
                            ScheduleLocked();
                            return;
                        }
                    }

                    string defaultProjectRoot = ResolveSupervisorProjectRoot(worker.Version);
                    int standbyTarget = _standbyTargets.GetValueOrDefault(worker.Version);
                    int existingReady = _workers.Count(w =>
                        w != worker &&
                        w.Version == worker.Version &&
                        ProjectRootsEqual(w.ProjectRoot, defaultProjectRoot) &&
                        w.State == WorkerState.ReadyStandby);

                    bool keepAsStandbyTarget =
                        !_drainingWhenIdle &&
                        ProjectRootsEqual(worker.ProjectRoot, defaultProjectRoot) &&
                        existingReady < standbyTarget &&
                        CountNonTerminatingWorkersLocked() <= ActiveCap;

                    int allowedLookaheadCap = _launcher.UsesCleanShim
                        ? ComputeLookaheadCapLocked()
                        : 0;

                    bool keepAsLookaheadStandby =
                        !_drainingWhenIdle &&
                        _launcher.UsesCleanShim &&
                        allowedLookaheadCap > 0 &&
                        _scheduler.HasPendingMatching((v, item) =>
                            !item.Cancelled &&
                            v == worker.Version &&
                            ProjectRootsEqual(item.ProjectRoot, worker.ProjectRoot)) &&
                        CountActiveLocked() == ActiveCap &&
                        CountNonTerminatingWorkersLocked() <= ActiveCap + allowedLookaheadCap;

                    if (keepAsStandbyTarget || keepAsLookaheadStandby)
                    {
                        worker.State = WorkerState.ReadyStandby;
                        AttachDisconnectHandlerLocked(worker, pipeClient);
                        worker.WarmWaitTcs.TrySetResult(true);
                        Log($"[supervisor] Worker PID={process.ProcessId} (Revit {worker.Version}) ready ({worker.State}, purpose={worker.Purpose}).");
                        ScheduleLocked();

                        return;
                    }

                    worker.State = WorkerState.Terminating;
                    worker.WarmWaitTcs.TrySetResult(true);
                    Log($"[supervisor] Worker PID={process.ProcessId} (Revit {worker.Version}) unneeded upon ready (target={standbyTarget}, purpose={worker.Purpose}); terminating.");
                }
            }

            await CleanupUnneededOrCancelledBootAsync(
                worker,
                isCancellation: isBootCancelled).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Exception effective = BootTimeoutHelper.AnnotateIfTimeout(ex, _desktopLockProbe, _diagnosticLogger);
            await CleanupFailedBootAsync(worker, effective).ConfigureAwait(false);
        }
    }

    private async Task<(LaunchedWorkerProcess Process, IPipeTestClient PipeClient)?> BootWorkerWithPrePipeRetryAsync(
        ManagedWorker worker,
        StartupBootProtector? protector)
    {
        string baseWorkerId = worker.WorkerId;
        var abortedWorkerIds = new List<string>();
        int nextRetryIndex = 0;
        int totalAttempts = MaxPrePipeBootRetries + 1;

        for (int attempt = 0; attempt < totalAttempts; attempt++)
        {
            string attemptWorkerId = attempt == 0
                ? baseWorkerId
                : $"{baseWorkerId}_retry{nextRetryIndex}";

            bool shouldAbortBeforeAttempt;
            lock (_sync)
            {
                shouldAbortBeforeAttempt =
                    _draining || _disposed || worker.State == WorkerState.Terminating || IsBootCancellationRequestedSafe(worker);
                if (shouldAbortBeforeAttempt)
                {
                    worker.State = WorkerState.Terminating;
                }
                else
                {
                    worker.WorkerId = attemptWorkerId;
                }
            }

            if (shouldAbortBeforeAttempt)
            {
                await CleanupFailedBootAsync(worker, new OperationCanceledException("Worker boot cancelled during drain."))
                    .ConfigureAwait(false);
                return null;
            }

            var launchRequest = new WorkerLaunchRequest
            {
                RevitVersion = worker.Version,
                ExecutablePath = worker.ExecutablePath,
                Arguments = "/nosplash",
                WorkerId = attemptWorkerId,
                ProjectRoot = worker.ProjectRoot
            };

            bool pipePhaseReached = false;
            try
            {
                LaunchedWorkerProcess process;
                IPipeTestClient pipeClient;

                if (protector is not null && OperatingSystem.IsWindows())
                {
                    ProtectedWorkerBootOptions bootOptions = protector.DefaultOptions with
                    {
                        BootTimeout = worker.BootTimeout
                    };

                    pipePhaseReached = true;
                    ProtectedWorkerBootResult bootResult = await protector.BootWorkerWithStartupProtectionAsync(
                        _launcher,
                        _pipeClientFactory,
                        launchRequest,
                        bootOptions,
                        worker.BootCts.Token).ConfigureAwait(false);

                    process = bootResult.Worker;
                    pipeClient = bootResult.PipeClient;

                    bool shouldAbortProtected;
                    lock (_sync)
                    {
                        worker.WorkerId = process.WorkerId;
                        worker.Process = process;
                        worker.PipeClient = pipeClient;
                        worker.BootDuration = bootResult.BootDuration;
                        shouldAbortProtected = _draining || _disposed || worker.State == WorkerState.Terminating || IsBootCancellationRequestedSafe(worker);
                        if (shouldAbortProtected)
                        {
                            worker.State = WorkerState.Terminating;
                        }
                    }

                    if (shouldAbortProtected)
                    {
                        await CleanupFailedBootAsync(worker, new OperationCanceledException("Worker boot cancelled during drain."))
                            .ConfigureAwait(false);
                        return null;
                    }
                }
                else
                {
                    long? postGateLaunchTimestamp = null;
                    process = await TestExecutionHelper.LaunchWithJournalCreationGateAsync(
                        _launcher,
                        launchRequest,
                        worker.BootTimeout,
                        _diagnosticLogger,
                        worker.BootCts.Token,
                        maxConcurrentBoots: MaxConcurrentBoots,
                        onBeforePostGateLaunch: () => postGateLaunchTimestamp = _timeProvider.GetTimestamp()).ConfigureAwait(false);

                    bool shouldAbort;
                    lock (_sync)
                    {
                        worker.Process = process;
                        shouldAbort = _draining || _disposed || worker.State == WorkerState.Terminating || IsBootCancellationRequestedSafe(worker);
                        if (shouldAbort)
                        {
                            worker.State = WorkerState.Terminating;
                        }
                    }

                    if (shouldAbort)
                    {
                        await CleanupFailedBootAsync(worker, new OperationCanceledException("Worker boot cancelled during drain."))
                            .ConfigureAwait(false);
                        return null;
                    }

                    pipeClient = _pipeClientFactory.CreateClient(process);
                    lock (_sync)
                    {
                        worker.PipeClient = pipeClient;
                        shouldAbort = _draining || _disposed || worker.State == WorkerState.Terminating || IsBootCancellationRequestedSafe(worker);
                        if (shouldAbort)
                        {
                            worker.State = WorkerState.Terminating;
                        }
                    }

                    if (shouldAbort)
                    {
                        await CleanupFailedBootAsync(worker, new OperationCanceledException("Worker boot cancelled during drain."))
                            .ConfigureAwait(false);
                        return null;
                    }

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(worker.BootCts.Token);
                    timeoutCts.CancelAfter(worker.BootTimeout);

                    pipePhaseReached = true;
                    try
                    {
                        await pipeClient.ConnectAndWaitForReadyAsync(process, worker.BootTimeout, timeoutCts.Token)
                            .ConfigureAwait(false);
                        if (postGateLaunchTimestamp is long startTimestamp)
                        {
                            TimeSpan measuredBoot = _timeProvider.GetElapsedTime(startTimestamp);
                            lock (_sync)
                            {
                                worker.BootDuration = measuredBoot;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !IsBootCancellationRequestedSafe(worker))
                    {
                        throw BootTimeoutHelper.CreateTimeout(
                            $"Worker PID {process.ProcessId} pipe '{process.PipeName}' did not report ServerMessage.IsBusy == false within {worker.BootTimeout.TotalSeconds:F1}s.",
                            _desktopLockProbe,
                            _diagnosticLogger);
                    }
                }

                if (abortedWorkerIds.Count > 0)
                {
                    Log(
                        $"[supervisor] Worker PID={process.ProcessId} (Revit {worker.Version}, workerId={process.WorkerId}) " +
                        $"recovered after {abortedWorkerIds.Count} pre-pipe boot crash(es) " +
                        $"(abortedWorkerIds=[{string.Join(", ", abortedWorkerIds)}]).");
                }

                return (process, pipeClient);
            }
            catch (PrePipeWorkerExitException ex) when (pipePhaseReached)
            {
                string abortedId = string.IsNullOrWhiteSpace(ex.WorkerId) ? attemptWorkerId : ex.WorkerId;
                abortedWorkerIds.Add(abortedId);

                LaunchedWorkerProcess? failedProcess;
                IPipeTestClient? failedPipeClient;
                bool shouldCancel;
                lock (_sync)
                {
                    failedProcess = worker.Process;
                    failedPipeClient = worker.PipeClient;
                    worker.Process = null;
                    worker.PipeClient = null;
                    shouldCancel = _draining || _disposed || worker.State == WorkerState.Terminating || IsBootCancellationRequestedSafe(worker);
                    if (shouldCancel)
                    {
                        worker.State = WorkerState.Terminating;
                    }
                }

                if (failedProcess is not null || failedPipeClient is not null)
                {
                    await TestExecutionHelper.TerminateAndDisposeWorkerAsync(
                        failedProcess,
                        failedPipeClient,
                        _diagnosticLogger).ConfigureAwait(false);
                }

                if (shouldCancel)
                {
                    await CleanupFailedBootAsync(worker, new OperationCanceledException("Worker boot cancelled during drain.", ex))
                        .ConfigureAwait(false);
                    return null;
                }

                if (attempt >= MaxPrePipeBootRetries)
                {
                    string exhaustedMessage =
                        $"{ex.Message} Exhausted {totalAttempts} boot attempt(s) " +
                        $"(abortedWorkerIds=[{string.Join(", ", abortedWorkerIds)}]).";
                    Log($"[supervisor] {exhaustedMessage}");
                    throw new PrePipeWorkerExitException(
                        ex.ProcessId,
                        ex.ExitCode,
                        ex.PipeName,
                        abortedId,
                        exhaustedMessage,
                        ex);
                }

                int failedIndex = TryParseRetrySuffix(baseWorkerId, abortedId, out int parsedRetry)
                    ? parsedRetry
                    : 0;
                nextRetryIndex = Math.Max(nextRetryIndex, failedIndex) + 1;

                lock (_sync)
                {
                    worker.PrePipeRetryCount++;
                }

                Log(
                    $"[supervisor] Worker PID={ex.ProcessId} (Revit {worker.Version}, workerId={abortedId}) exited " +
                    $"(code {ex.ExitCode?.ToString() ?? "unknown"}) before named pipe '{ex.PipeName}' opened; " +
                    $"retrying in {PrePipeRetryBackoff.TotalSeconds:F1}s " +
                    $"(attempt {attempt + 2}/{totalAttempts}, abortedWorkerIds=[{string.Join(", ", abortedWorkerIds)}]).");

                await Task.Delay(PrePipeRetryBackoff, _timeProvider, worker.BootCts.Token).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException(
            $"Revit {worker.Version} worker boot failed unexpectedly across {totalAttempts} attempt(s).");
    }

    private static bool TryParseRetrySuffix(string baseWorkerId, string workerId, out int retryIndex)
    {
        retryIndex = 0;
        string prefix = $"{baseWorkerId}_retry";
        if (!workerId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        return int.TryParse(workerId.AsSpan(prefix.Length), out retryIndex) && retryIndex > 0;
    }

    private static bool IsBootCancellationRequestedSafe(ManagedWorker worker)
    {
        try
        {
            return worker.BootCts.IsCancellationRequested;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private Task CleanupUnneededOrCancelledBootAsync(ManagedWorker worker, bool isCancellation)
    {
        return TerminateWorkerOnceAsync(
            worker,
            bootFailureError: isCancellation ? new OperationCanceledException("Worker boot cancelled during drain.") : null,
            isBootCancellation: isCancellation);
    }

    private Task CleanupFailedBootAsync(ManagedWorker worker, Exception error)
    {
        bool isCancellation;
        lock (_sync)
        {
            bool bootCancelled = IsBootCancellationRequestedSafe(worker);
            isCancellation = _draining || _disposed || (error is OperationCanceledException && bootCancelled);
        }

        return TerminateWorkerOnceAsync(worker, error, isCancellation);
    }

    private Task TerminateAndRemoveWorkerAsync(ManagedWorker worker)
    {
        return TerminateWorkerOnceAsync(worker, bootFailureError: null, isBootCancellation: false);
    }

    private Task TerminateWorkerOnceAsync(
        ManagedWorker worker,
        Exception? bootFailureError,
        bool isBootCancellation)
    {
        Task terminationTask;
        lock (_sync)
        {
            if (worker.TerminationTask is not null)
            {
                terminationTask = worker.TerminationTask;
            }
            else
            {
                worker.State = WorkerState.Terminating;
                DetachDisconnectHandlerLocked(worker);
                LaunchedWorkerProcess? process = worker.Process;
                IPipeTestClient? pipeClient = worker.PipeClient;

                terminationTask = ExecuteWorkerTerminationAsync(
                    worker,
                    process,
                    pipeClient,
                    bootFailureError,
                    isBootCancellation);
                worker.TerminationTask = terminationTask;
            }
        }

        return terminationTask;
    }

    private async Task ExecuteWorkerTerminationAsync(
        ManagedWorker worker,
        LaunchedWorkerProcess? process,
        IPipeTestClient? pipeClient,
        Exception? bootFailureError,
        bool isBootCancellation)
    {
        await TestExecutionHelper.TerminateAndDisposeWorkerAsync(process, pipeClient, _diagnosticLogger)
            .ConfigureAwait(false);

        lock (_sync)
        {
            if (_workers.Remove(worker))
            {
                _totalTerminatedWorkers++;
            }

            try
            {
                worker.BootCts.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }

            if (isBootCancellation)
            {
                worker.WarmWaitTcs.TrySetCanceled();
            }
            else if (bootFailureError is not null)
            {
                if (worker.PrePipeRetryCount > 0 && !bootFailureError.Data.Contains("PrePipeRetryCount"))
                {
                    bootFailureError.Data["PrePipeRetryCount"] = worker.PrePipeRetryCount;
                }

                worker.WarmWaitTcs.TrySetException(bootFailureError);
                FailOnePendingLocked(worker.Version, worker.ProjectRoot, bootFailureError);
                if (_standbyTargets.Remove(worker.Version))
                {
                    Log($"[supervisor] Cleared standby target for Revit {worker.Version} after boot failure: {bootFailureError.Message}");
                }
            }

            if (!_draining && !_disposed)
            {
                if (_drainingWhenIdle)
                {
                    MaybeTriggerDrainWhenIdleLocked();
                }

                if (!_draining)
                {
                    ScheduleLocked();
                }
            }
        }
    }

    private async Task<DrainResult> ExecuteDrainAsync()
    {
        Log("[supervisor] Draining Worker Pool...");

        SupervisorIpcServer? ipcServer;
        List<ManagedWorker> workersToStop;

        var readyStandbyToStop = new List<ManagedWorker>();

        lock (_sync)
        {
            ipcServer = _ipcServer;
            _standbyTargets.Clear();

            foreach (PendingWorkItem pending in _scheduler.ClearAll())
            {
                pending.Cancelled = true;
                pending.AssignmentTcs.TrySetCanceled();
            }

            workersToStop = new List<ManagedWorker>(_workers);
            foreach (ManagedWorker worker in workersToStop)
            {
                if (worker.State == WorkerState.ReadyStandby)
                {
                    worker.State = WorkerState.Terminating;
                    DetachDisconnectHandlerLocked(worker);
                    readyStandbyToStop.Add(worker);
                }
                else if (worker.State == WorkerState.Booting)
                {
                    worker.State = WorkerState.Terminating;
                    DetachDisconnectHandlerLocked(worker);
                    try
                    {
                        worker.BootCts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }

            _idleTimer?.Dispose();
            _idleTimer = null;
            _lookaheadWakeTimer?.Dispose();
            _lookaheadWakeTimer = null;
        }

        ipcServer?.StopAcceptingNewConnections();

        // Terminate idle ready standby workers immediately; booting workers unwind via BootWorkerAsync.
        if (readyStandbyToStop.Count > 0)
        {
            List<Task> immediateStops = readyStandbyToStop
                .Select(TerminateAndRemoveWorkerAsync)
                .ToList();
            await Task.WhenAll(immediateStops).ConfigureAwait(false);
        }

        // Cancel any active runs immediately with zero grace wait (only reached on --force / DisposeAsync or when idle).
        List<ActiveRunTracking> activeRuns = _activeRunTasks.Values.ToList();
        if (activeRuns.Count > 0)
        {
            foreach (ActiveRunTracking active in activeRuns)
            {
                try
                {
                    active.ExecutionCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        try
        {
            _supervisorCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        // Wait until all active runs and background boot/termination tasks finish disposing workers.
        DateTime drainWaitDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < drainWaitDeadline)
        {
            Task[] remainingBg = _backgroundTasks.Keys.ToArray();
            if (remainingBg.Length > 0)
            {
                try
                {
                    await Task.WhenAll(remainingBg).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log($"[supervisor] Warning: waiting on background tasks during drain ended with {ex.GetType().Name}: {ex.Message}");
                }
            }

            bool empty;
            lock (_sync)
            {
                empty = _workers.Count == 0 && _inFlightRuns == 0 && _preparingRuns == 0;
            }

            if (empty)
            {
                break;
            }

            await Task.Delay(20).ConfigureAwait(false);
        }

        // Force-cleanup any stubborn worker remnants if active execution didn't unwind cleanly.
        List<ManagedWorker> remnants;
        lock (_sync)
        {
            remnants = new List<ManagedWorker>(_workers);
        }

        foreach (ManagedWorker remnant in remnants)
        {
            await TerminateAndRemoveWorkerAsync(remnant).ConfigureAwait(false);
        }

        int terminatedCount;
        PoolStatusSnapshot finalStatus;
        lock (_sync)
        {
            _bundleLease?.Dispose();
            _bundleLease = null;
            terminatedCount = _totalTerminatedWorkers;
            finalStatus = GetStatusLocked();
        }

        _shutdownTcs.TrySetResult(true);
        Log($"[supervisor] Drain complete (terminatedWorkers={terminatedCount}).");

        return new DrainResult
        {
            Success = true,
            ExitCode = 0,
            TerminatedWorkers = terminatedCount,
            Status = finalStatus
        };
    }

    private PendingWorkItem? DequeuePendingForVersionLocked(int version)
    {
        while (_scheduler.TryDequeueForVersion(version, out _, out PendingWorkItem? candidate))
        {
            if (candidate is not null && !candidate.Cancelled)
            {
                return candidate;
            }
        }

        return null;
    }

    private PendingWorkItem? DequeuePendingForWorkerLocked(int version, string projectRoot)
    {
        while (_scheduler.TryDequeueMatching(
                   (v, item) => v == version && (item.Cancelled || ProjectRootsEqual(item.ProjectRoot, projectRoot)),
                   out _,
                   out PendingWorkItem? candidate))
        {
            if (candidate is not null && !candidate.Cancelled)
            {
                return candidate;
            }
        }

        return null;
    }

    private void FailOnePendingLocked(int version, string? projectRoot, Exception error)
    {
        PendingWorkItem? pending = !string.IsNullOrWhiteSpace(projectRoot)
            ? DequeuePendingForWorkerLocked(version, projectRoot) ?? DequeuePendingForVersionLocked(version)
            : DequeuePendingForVersionLocked(version);
        if (pending is not null)
        {
            pending.AssignmentTcs.TrySetException(error);
        }
    }

    private void AttachDisconnectHandlerLocked(ManagedWorker worker, IPipeTestClient pipeClient)
    {
        void OnDisconnected()
        {
            lock (_sync)
            {
                if (_draining || _drainingWhenIdle || _disposed || worker.State != WorkerState.ReadyStandby)
                {
                    return;
                }

                worker.State = WorkerState.Terminating;
                DetachDisconnectHandlerLocked(worker);
                Log($"[supervisor] Standby worker PID={worker.Process?.ProcessId} (Revit {worker.Version}) disconnected unexpectedly; replacing.");
                TrackBackgroundTask(Task.Run(() => TerminateAndRemoveWorkerAsync(worker)));
            }
        }

        worker.DisconnectHandler = OnDisconnected;
        pipeClient.Disconnected += OnDisconnected;
    }

    private static void DetachDisconnectHandlerLocked(ManagedWorker worker)
    {
        if (worker.PipeClient is not null && worker.DisconnectHandler is not null)
        {
            worker.PipeClient.Disconnected -= worker.DisconnectHandler;
            worker.DisconnectHandler = null;
        }
    }

    private int CountTotalSlotsLocked()
    {
        return _workers.Count;
    }

    private int CountNonTerminatingWorkersLocked()
    {
        return _workers.Count(w => w.State != WorkerState.Terminating);
    }

    private int CountActiveLocked()
    {
        return _workers.Count(w => w.State == WorkerState.Active);
    }

    private int CountBootingLocked()
    {
        return _workers.Count(w => w.State == WorkerState.Booting);
    }

    private bool IsRamAdmissionAllowedLocked()
    {
        return EvaluateRamAdmissionLocked().Allowed;
    }

    private (int Floor, ulong AvailableBytes, ulong EffectiveAvailableBytes, bool Allowed) EvaluateRamAdmissionLocked()
    {
        int nonTerminating = CountNonTerminatingWorkersLocked();
        int floor = Math.Min(_options.AdmissionFloor, ActiveCap);
        ulong availableBytes = _memoryProbe.GetAvailablePhysicalBytes();
        if (nonTerminating < floor)
        {
            return (floor, availableBytes, availableBytes, true);
        }

        int bootingAboveFloor = Math.Min(CountBootingLocked(), nonTerminating - floor);
        ulong reservedBytes = (ulong)bootingAboveFloor * _options.BootMemoryReservationBytes;
        ulong effectiveAvailableBytes = availableBytes > reservedBytes
            ? availableBytes - reservedBytes
            : 0UL;
        bool allowed = effectiveAvailableBytes >= _options.AdmissionMinAvailableMemoryBytes;
        return (floor, availableBytes, effectiveAvailableBytes, allowed);
    }

    private void EnsureStartedLocked(string? initialAssemblyDir)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureBundleLeaseAcquiredLocked(initialAssemblyDir);

        if (!_started)
        {
            _started = true;
            _lastActivityUtc = _timeProvider.GetUtcNow();
            ArmOrResetIdleTimerLocked();
        }
    }

    private void EnsureBundleLeaseAcquiredLocked(string? assemblyDir)
    {
        if (_bundleLease is null)
        {
            _bundleLease = _bundleLeaseFactory(assemblyDir);
        }
    }

    private void TouchActivityLocked()
    {
        _lastActivityUtc = _timeProvider.GetUtcNow();
        ArmOrResetIdleTimerLocked();
    }

    private void ArmOrResetIdleTimerLocked()
    {
        if (_draining || _disposed || _options.IdleTimeout <= TimeSpan.Zero || _options.IdleTimeout == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        if (_idleTimer is null)
        {
            _idleTimer = _timeProvider.CreateTimer(
                OnIdleTimerElapsed,
                state: null,
                dueTime: _options.IdleTimeout,
                period: Timeout.InfiniteTimeSpan);
        }
        else
        {
            _idleTimer.Change(_options.IdleTimeout, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnIdleTimerElapsed(object? state)
    {
        bool shouldDrain = false;
        lock (_sync)
        {
            if (_draining || _drainingWhenIdle || _disposed)
            {
                return;
            }

            if (HasActiveWorkLocked())
            {
                ArmOrResetIdleTimerLocked();
                return;
            }

            TimeSpan elapsed = _timeProvider.GetUtcNow() - _lastActivityUtc;
            if (elapsed < _options.IdleTimeout)
            {
                TimeSpan remaining = _options.IdleTimeout - elapsed;
                _idleTimer?.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
                return;
            }

            shouldDrain = true;
        }

        if (shouldDrain)
        {
            Log($"[supervisor] Idle TTL ({_options.IdleTimeout}) elapsed with zero active work; scaling to zero.");
            _ = Task.Run(async () =>
            {
                try
                {
                    await DrainAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _diagnosticLogger?.Invoke($"[supervisor] Idle drain error: {ex.Message}");
                }
            });
        }
    }

    private PoolStatusSnapshot GetStatusLocked()
    {
        int booting = 0;
        int readyStandby = 0;
        int active = 0;

        var perVersion = new Dictionary<int, (int Target, int Booting, int ReadyStandby, int Active)>();

        foreach ((int version, int target) in _standbyTargets)
        {
            if (target > 0)
            {
                perVersion[version] = (target, 0, 0, 0);
            }
        }

        foreach (ManagedWorker worker in _workers)
        {
            if (worker.State == WorkerState.Terminating)
            {
                continue;
            }

            (int target, int b, int r, int a) = perVersion.GetValueOrDefault(worker.Version);
            switch (worker.State)
            {
                case WorkerState.Booting:
                    booting++;
                    b++;
                    break;
                case WorkerState.ReadyStandby:
                    readyStandby++;
                    r++;
                    break;
                case WorkerState.Active:
                    active++;
                    a++;
                    break;
            }

            perVersion[worker.Version] = (target, b, r, a);
        }

        var versionDtos = new SortedDictionary<int, VersionWorkerStatus>();
        foreach ((int version, (int target, int b, int r, int a)) in perVersion)
        {
            versionDtos[version] = new VersionWorkerStatus
            {
                Version = version,
                StandbyTarget = target,
                Booting = b,
                ReadyStandby = r,
                Active = a,
                TotalResident = b + r + a
            };
        }

        (int admissionFloor, ulong availableBytes, ulong effectiveAvailableBytes, bool ramAdmissionAllowed) =
            EvaluateRamAdmissionLocked();

        return new PoolStatusSnapshot
        {
            Running = !_draining && !_disposed,
            SupervisorPid = Environment.ProcessId,
            PipeName = _options.PipeName,
            ShimEnabled = EffectiveShimEnabled,
            Draining = _draining,
            DrainingWhenIdle = _drainingWhenIdle && !_draining,
            Booting = booting,
            ReadyStandby = readyStandby,
            Active = active,
            TotalResident = booting + readyStandby + active,
            ActiveCap = ActiveCap,
            AdmissionFloor = admissionFloor,
            MaxConcurrentBoots = _maxConcurrentBoots,
            AvailableMemoryBytes = availableBytes,
            EffectiveAvailableMemoryBytes = effectiveAvailableBytes,
            RamAdmissionAllowed = ramAdmissionAllowed,
            BootThrottled = booting >= _maxConcurrentBoots,
            QueuedRuns = _scheduler.PendingCount,
            ActiveRuns = _inFlightRuns + _preparingRuns,
            ActiveWarmCalls = _activeWarmCalls,
            LastActivityUtc = _lastActivityUtc,
            Versions = versionDtos
        };
    }

    private bool EffectiveShimEnabled => _launcher.UsesCleanShim || _options.ShimEnabled;

    private void TrackBackgroundTask(Task task)
    {
        _backgroundTasks[task] = 0;
        _ = task.ContinueWith(
            t => _backgroundTasks.TryRemove(t, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static string? ResolvePayloadCategory(SupervisorRunPayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.Category))
        {
            return payload.Category.Trim();
        }

        if (payload.Categories is { Count: 1 } && !string.IsNullOrWhiteSpace(payload.Categories[0]))
        {
            return payload.Categories[0].Trim();
        }

        return null;
    }

    private int ResolveDefaultLatestVersion()
    {
        return _options.CurrentLatestVersion
            ?? RevitInstallationDiscovery.ReadCurrentLatestVersion(_options.ProjectRoot);
    }

    private IDisposable DefaultAcquireBundleLease(string? assemblyDir)
    {
        var searchDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(assemblyDir))
        {
            searchDirs.Add(assemblyDir);
        }

        searchDirs.Add(AppContext.BaseDirectory);
        string? expectedVersion = RicaunBundleLease.TryResolvePinnedTestAdapterVersion(
            ResolveRunProjectRoot(null, assemblyDir));
        return RicaunBundleLease.Acquire(
            testAdapterSearchDirectories: searchDirs,
            expectedVersion: expectedVersion);
    }

    private string ResolveRunProjectRoot(string? runProjectRoot, string? assemblyPath)
    {
        string? explicitRoot = !string.IsNullOrWhiteSpace(runProjectRoot)
            ? runProjectRoot
            : _options.ProjectRoot;
        return TestExecutionHelper.ResolveProjectRoot(explicitRoot, assemblyPath);
    }

    private string ResolveSupervisorProjectRoot(int version)
    {
        RevitInstallation? installation = _discovery.TryFindInstallation(version);
        return TestExecutionHelper.ResolveProjectRoot(_options.ProjectRoot, installation?.ExecutablePath);
    }

    private static string NormalizeProjectRoot(string projectRoot)
    {
        return Path.GetFullPath(projectRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool ProjectRootsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        return string.Equals(
            NormalizeProjectRoot(left),
            NormalizeProjectRoot(right),
            StringComparison.OrdinalIgnoreCase);
    }

    private async Task EmitProgressAsync(string progressRunId, ProgressEvent progressEvent)
    {
        if (!_progressListeners.TryGetValue(progressRunId, out Func<ProgressEvent, Task>? listener))
        {
            return;
        }

        try
        {
            await listener(progressEvent).ConfigureAwait(false);
        }
        catch (IOException)
        {
            _progressListeners.TryRemove(progressRunId, out _);
        }
        catch (ObjectDisposedException)
        {
            _progressListeners.TryRemove(progressRunId, out _);
        }
        catch (Exception ex)
        {
            Log($"[progress] Warning: progress listener error for run '{progressRunId}': {ex.Message}");
        }
    }

    private async Task ExecuteShardAsync(
        Guid runId,
        string progressRunId,
        OneShotRunOptions options,
        string runProjectRoot,
        ShardExecutionState state,
        string shardAssemblyPath,
        string? preferredWorkerId,
        CancellationTokenSource shardRunCts,
        Action? sampleRam = null)
    {
        WorkerAssignment? assignment = null;
        long shardStartTimestamp = 0;
        if (!string.IsNullOrWhiteSpace(preferredWorkerId))
        {
            state.WorkerId = preferredWorkerId;
        }

        long queueStartTimestamp = _timeProvider.GetTimestamp();
        long? execStartTimestamp = null;
        var failureEmitTasksLock = new object();
        var failureEmitTasks = new List<Task>();

        async Task FlushFailureEmitTasksAsync()
        {
            Task[] pending;
            lock (failureEmitTasksLock)
            {
                if (failureEmitTasks.Count == 0)
                {
                    return;
                }

                pending = failureEmitTasks.ToArray();
                failureEmitTasks.Clear();
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }

        try
        {
            assignment = await AcquireWorkerAsync(
                runId,
                options.RevitVersion,
                preferredWorkerId,
                runProjectRoot,
                options.BootTimeout,
                shardRunCts.Token,
                estimatedWeightMs: state.Shard.EstimatedWeightMs).ConfigureAwait(false);

            state.QueueWaitDuration = _timeProvider.GetElapsedTime(queueStartTimestamp);
            state.WorkerId = assignment.Worker.WorkerId;
            state.BootDuration = assignment.Worker.BootDuration;
            shardStartTimestamp = _timeProvider.GetTimestamp();
            execStartTimestamp = shardStartTimestamp;
            state.ExecutionStartTimestamp = shardStartTimestamp;
            state.PrePipeRetryCount = assignment.Worker.PrePipeRetryCount;
            state.Dispatched = true;
            sampleRam?.Invoke();

            // Lazy auto-start policy: keep at least 1 standby worker only for CURRENT_LATEST_VERSION
            // unless already warmed higher (e.g., 2). Older versions keep target=0 unless explicitly warmed.
            ApplyLazyLatestPolicyOnDispatch(options.RevitVersion);

            await EmitProgressAsync(progressRunId, new ProgressEvent
            {
                Kind = ProgressEventKinds.ShardStarted,
                RunId = progressRunId,
                Version = options.RevitVersion,
                ShardIndex = state.ShardIndex,
                WorkerId = state.WorkerId,
                TestCount = state.Shard.TotalMethodCount,
                EstimatedMs = state.Shard.EstimatedWeightMs
            }).ConfigureAwait(false);
            state.Outcome = await TestExecutionHelper.ExecuteShardOnReadyWorkerAsync(
                assignment.Process,
                assignment.PipeClient,
                shardAssemblyPath,
                state.Shard.RicaunTestFilters,
                options.InactivityTimeout,
                options.ExecutionTimeout,
                _diagnosticLogger,
                shardRunCts.Token,
                onTestCompleted: test =>
                {
                    state.RecordCompletedStreamedTest(test);
                    if (test is not null && !test.Success && !test.Skipped && _progressListeners.ContainsKey(progressRunId))
                    {
                        Task emitTask = EmitProgressAsync(progressRunId, new ProgressEvent
                        {
                            Kind = ProgressEventKinds.Failure,
                            RunId = progressRunId,
                            Version = options.RevitVersion,
                            ShardIndex = state.ShardIndex,
                            WorkerId = state.WorkerId,
                            TestName = test.FullName,
                            Reason = test.Message ?? "Test failed."
                        });
                        lock (failureEmitTasksLock)
                        {
                            failureEmitTasks.Add(emitTask);
                        }
                    }
                }).ConfigureAwait(false);

            await FlushFailureEmitTasksAsync().ConfigureAwait(false);

            (int passed, int failed, int skipped) = TestExecutionHelper.CountStreamedTestOutcomes(
                state.Outcome.Value.Execution.StreamedTests);
            double actualMs = Math.Max(0.0, (state.Outcome.Value.FinishTime - state.Outcome.Value.StartTime).TotalMilliseconds);
            await EmitProgressAsync(progressRunId, new ProgressEvent
            {
                Kind = ProgressEventKinds.ShardCompleted,
                RunId = progressRunId,
                Version = options.RevitVersion,
                ShardIndex = state.ShardIndex,
                WorkerId = state.WorkerId,
                ActualMs = actualMs,
                Passed = passed,
                Failed = failed,
                Skipped = skipped,
                Status = failed > 0 ? "failed" : "passed"
            }).ConfigureAwait(false);
        }
        catch (PipeExecutionTimeoutException ex)
        {
            await FlushFailureEmitTasksAsync().ConfigureAwait(false);
            state.Error = ex;
            IReadOnlyList<ricaun.NUnit.Models.TestModel> completed = state.SnapshotCompletedStreamedTests();
            IReadOnlyList<string> unexecuted = TestExecutionHelper.ComputeUnexecutedTests(
                state.Shard.Fixtures,
                completed);
            (int passed, int failed, int skipped) = TestExecutionHelper.CountStreamedTestOutcomes(completed);

            Log(
                $"[watchdog] Shard {state.ShardIndex} ({state.WorkerId ?? "unknown"}) timed out " +
                $"({ex.TimeoutKind}, lastCompleted='{ex.LastCompletedTest}', silent={ex.SilentDuration.TotalSeconds:F1}s); " +
                "leaving healthy sibling shards running.");

            await EmitProgressAsync(progressRunId, new ProgressEvent
            {
                Kind = ProgressEventKinds.Failure,
                RunId = progressRunId,
                Version = options.RevitVersion,
                ShardIndex = state.ShardIndex,
                WorkerId = state.WorkerId,
                Reason = ex.Message,
                TimeoutKind = ex.TimeoutKind,
                LastCompletedTest = ex.LastCompletedTest,
                SilentDurationMs = ex.SilentDuration.TotalMilliseconds,
                UnexecutedTests = unexecuted
            }).ConfigureAwait(false);

            double actualMs = shardStartTimestamp > 0
                ? Math.Max(0.0, _timeProvider.GetElapsedTime(shardStartTimestamp).TotalMilliseconds)
                : 0.0;
            await EmitProgressAsync(progressRunId, new ProgressEvent
            {
                Kind = ProgressEventKinds.ShardCompleted,
                RunId = progressRunId,
                Version = options.RevitVersion,
                ShardIndex = state.ShardIndex,
                WorkerId = state.WorkerId,
                ActualMs = actualMs,
                Passed = passed,
                Failed = failed,
                Skipped = skipped,
                Status = "timeout"
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await FlushFailureEmitTasksAsync().ConfigureAwait(false);
            if (ex.Data.Contains("PrePipeRetryCount") &&
                ex.Data["PrePipeRetryCount"] is int retries &&
                retries > state.PrePipeRetryCount)
            {
                state.PrePipeRetryCount = retries;
            }

            state.Error = ex;
            IReadOnlyList<ricaun.NUnit.Models.TestModel> completed = state.SnapshotCompletedStreamedTests();
            (int passed, int failed, int skipped) = TestExecutionHelper.CountStreamedTestOutcomes(completed);

            await EmitProgressAsync(progressRunId, new ProgressEvent
            {
                Kind = ProgressEventKinds.Failure,
                RunId = progressRunId,
                Version = options.RevitVersion,
                ShardIndex = state.ShardIndex,
                WorkerId = state.WorkerId,
                Reason = ex.Message
            }).ConfigureAwait(false);

            double actualMs = shardStartTimestamp > 0
                ? Math.Max(0.0, _timeProvider.GetElapsedTime(shardStartTimestamp).TotalMilliseconds)
                : 0.0;
            await EmitProgressAsync(progressRunId, new ProgressEvent
            {
                Kind = ProgressEventKinds.ShardCompleted,
                RunId = progressRunId,
                Version = options.RevitVersion,
                ShardIndex = state.ShardIndex,
                WorkerId = state.WorkerId,
                ActualMs = actualMs,
                Passed = passed,
                Failed = failed,
                Skipped = skipped,
                Status = "error"
            }).ConfigureAwait(false);

            try
            {
                shardRunCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        finally
        {
            state.Finished = true;
            if (execStartTimestamp is long startTs)
            {
                state.ActualDuration = _timeProvider.GetElapsedTime(startTs);
            }
            else if (!state.Dispatched && !state.QueueWaitDuration.HasValue)
            {
                state.QueueWaitDuration = _timeProvider.GetElapsedTime(queueStartTimestamp);
            }

            sampleRam?.Invoke();
            if (assignment is not null)
            {
                await ReleaseAndTerminateConsumedWorkerAsync(assignment.Worker).ConfigureAwait(false);
            }
        }
    }

    private RunTelemetryRecord? PersistRunTelemetry(
        string runId,
        DateTimeOffset timestampUtc,
        OneShotRunOptions options,
        string fullTrxPath,
        OneShotRunResult result,
        ShardExecutionState[]? shardStates,
        string waveMode,
        int unitCount,
        double makespanMs,
        IReadOnlyList<ulong> ramSamples,
        int historyCap)
    {
        try
        {
            (string snapshotPath, string? tfm) = RunTelemetryStore.ResolveSnapshotPath(options.RevitVersion, fullTrxPath);

            var shardRecords = new List<ShardTelemetryRecord>();
            var dispatchedDurationsMs = new List<double>();
            var bootDurationsMs = new List<double>();
            var queueWaitsMs = new List<double>();
            double sumTestDurationMs = 0.0;
            int prePipeRetryCount = 0;
            int inactivityTimeoutCount = 0;
            int hardTimeoutCount = 0;

            if (shardStates is not null)
            {
                foreach (ShardExecutionState? state in shardStates)
                {
                    if (state is null)
                    {
                        continue;
                    }

                    prePipeRetryCount += state.PrePipeRetryCount;
                    double actualMs = state.ActualDuration is TimeSpan actual && actual >= TimeSpan.Zero && double.IsFinite(actual.TotalMilliseconds)
                        ? actual.TotalMilliseconds
                        : 0.0;
                    if (state.Dispatched)
                    {
                        dispatchedDurationsMs.Add(actualMs);
                    }

                    double? bootMs = null;
                    if (state.BootDuration is TimeSpan boot && boot > TimeSpan.Zero && double.IsFinite(boot.TotalMilliseconds))
                    {
                        bootMs = boot.TotalMilliseconds;
                        bootDurationsMs.Add(bootMs.Value);
                    }

                    double? queueWaitMs = null;
                    if (state.QueueWaitDuration is TimeSpan q && q >= TimeSpan.Zero && double.IsFinite(q.TotalMilliseconds))
                    {
                        queueWaitMs = q.TotalMilliseconds;
                        queueWaitsMs.Add(queueWaitMs.Value);
                    }

                    IReadOnlyList<ricaun.NUnit.Models.TestModel> executedTests = CollectExecutedTestModels(state);
                    foreach (ricaun.NUnit.Models.TestModel test in executedTests)
                    {
                        if (double.IsFinite(test.Time) && test.Time > 0.0)
                        {
                            sumTestDurationMs += test.Time;
                        }
                    }

                    string? timeoutKind = null;
                    string? lastCompletedTest = state.LastCompletedTest;
                    string status;
                    if (state.Error is PipeExecutionTimeoutException pte)
                    {
                        status = "timeout";
                        timeoutKind = pte.TimeoutKind;
                        lastCompletedTest = pte.LastCompletedTest;
                        if (string.Equals(pte.TimeoutKind, PipeExecutionTimeoutException.HardKind, StringComparison.OrdinalIgnoreCase))
                        {
                            hardTimeoutCount++;
                        }
                        else
                        {
                            inactivityTimeoutCount++;
                        }
                    }
                    else if (state.Error is OperationCanceledException)
                    {
                        status = "cancelled";
                    }
                    else if (state.Error is not null)
                    {
                        status = "failed";
                    }
                    else if (state.Outcome.HasValue)
                    {
                        status = "completed";
                    }
                    else
                    {
                        status = "notDispatched";
                    }

                    IReadOnlyList<string> unexecutedTests = ComputeUnexecutedTests(state.Shard, executedTests);
                    shardRecords.Add(new ShardTelemetryRecord
                    {
                        ShardIndex = state.ShardIndex,
                        WorkerId = state.WorkerId,
                        EstimatedMs = state.Shard.EstimatedWeightMs,
                        ActualMs = Math.Round(actualMs, 2),
                        TestCount = state.Shard.TotalMethodCount,
                        BootMs = bootMs.HasValue ? Math.Round(bootMs.Value, 2) : null,
                        QueueWaitMs = queueWaitMs.HasValue ? Math.Round(queueWaitMs.Value, 2) : null,
                        Status = status,
                        TimeoutKind = timeoutKind,
                        LastCompletedTest = lastCompletedTest,
                        UnexecutedTests = unexecutedTests
                    });
                }
            }

            double idleSkewPct = RunTelemetryStore.ComputeIdleSkewPct(dispatchedDurationsMs);
            double? bootMinMs = bootDurationsMs.Count > 0 ? Math.Round(bootDurationsMs.Min(), 2) : null;
            double? bootAvgMs = bootDurationsMs.Count > 0 ? Math.Round(bootDurationsMs.Average(), 2) : null;
            double? bootMaxMs = bootDurationsMs.Count > 0 ? Math.Round(bootDurationsMs.Max(), 2) : null;
            double? queueWaitAvgMs = queueWaitsMs.Count > 0 ? Math.Round(queueWaitsMs.Average(), 2) : null;

            ulong? ramMinBytes = null;
            ulong? ramAvgBytes = null;
            if (ramSamples.Count > 0)
            {
                ulong min = ramSamples[0];
                double sum = 0.0;
                foreach (ulong sample in ramSamples)
                {
                    if (sample < min)
                    {
                        min = sample;
                    }

                    sum += sample;
                }

                ramMinBytes = min;
                ramAvgBytes = (ulong)Math.Round(sum / ramSamples.Count);
            }

            var record = new RunTelemetryRecord
            {
                RunId = runId,
                TimestampUtc = timestampUtc,
                RevitVersion = options.RevitVersion,
                Tfm = tfm,
                ShardGranularity = options.ShardGranularity.ToString(),
                SplitThresholdSeconds = options.SplitThresholdSeconds,
                WaveMode = waveMode,
                ActiveCap = ActiveCap,
                MaxConcurrentBoots = MaxConcurrentBoots,
                ShardCount = result.ShardCount,
                UnitCount = unitCount,
                TotalTests = result.TotalTests,
                Passed = result.PassedTests,
                Failed = result.FailedTests,
                Skipped = result.SkippedTests,
                ZeroMatches = result.ZeroMatches,
                MakespanMs = Math.Round(Math.Max(0.0, makespanMs), 2),
                SumTestDurationMs = Math.Round(sumTestDurationMs, 2),
                IdleSkewPct = idleSkewPct,
                BootMinMs = bootMinMs,
                BootAvgMs = bootAvgMs,
                BootMaxMs = bootMaxMs,
                QueueWaitAvgMs = queueWaitAvgMs,
                RamMinBytes = ramMinBytes,
                RamAvgBytes = ramAvgBytes,
                PrePipeRetryCount = prePipeRetryCount,
                InactivityTimeoutCount = inactivityTimeoutCount,
                HardTimeoutCount = hardTimeoutCount,
                ExitCode = result.ExitCode,
                Error = result.Error,
                TelemetrySnapshotPath = snapshotPath,
                Shards = shardRecords
            };

            try
            {
                record.TelemetrySnapshotPath = _telemetryStore.WriteSnapshot(record, fullTrxPath);
            }
            catch (Exception snapEx)
            {
                Log($"[telemetry] Warning: failed to write telemetry snapshot '{snapshotPath}': {snapEx.Message}");
            }

            try
            {
                _telemetryStore.AppendRunRecord(record, historyCap);
            }
            catch (Exception histEx)
            {
                Log($"[telemetry] Warning: failed to append telemetry history '{_telemetryStore.HistoryFilePath}': {histEx.Message}");
            }

            return record;
        }
        catch (Exception ex)
        {
            Log($"[telemetry] Warning: failed to build run telemetry: {ex.Message}");
            return null;
        }
    }

    private static OneShotRunResult WithTelemetrySummary(OneShotRunResult result, RunTelemetryRecord telemetry)
    {
        return new OneShotRunResult
        {
            Success = result.Success,
            ExitCode = result.ExitCode,
            Version = result.Version,
            TrxPath = result.TrxPath,
            WorkerIds = result.WorkerIds,
            ShardCount = result.ShardCount,
            TotalTests = result.TotalTests,
            PassedTests = result.PassedTests,
            FailedTests = result.FailedTests,
            SkippedTests = result.SkippedTests,
            ZeroMatches = result.ZeroMatches,
            ShimEnabled = result.ShimEnabled,
            LockedDesktop = result.LockedDesktop,
            Error = result.Error,
            WaveMode = telemetry.WaveMode,
            MakespanMs = telemetry.MakespanMs,
            IdleSkewPct = telemetry.IdleSkewPct,
            InactivityTimeoutCount = telemetry.InactivityTimeoutCount,
            HardTimeoutCount = telemetry.HardTimeoutCount,
            TelemetrySnapshotPath = telemetry.TelemetrySnapshotPath
        };
    }

    private static IReadOnlyList<ricaun.NUnit.Models.TestModel> CollectExecutedTestModels(ShardExecutionState state)
    {
        if (state.Outcome.HasValue)
        {
            ricaun.NUnit.Models.TestAssemblyModel? assemblyModel = state.Outcome.Value.Execution.AssemblyResult;
            if (assemblyModel?.Tests is { Count: > 0 })
            {
                var models = new List<ricaun.NUnit.Models.TestModel>();
                foreach (ricaun.NUnit.Models.TestTypeModel typeModel in assemblyModel.Tests)
                {
                    if (typeModel?.Tests is null)
                    {
                        continue;
                    }

                    foreach (ricaun.NUnit.Models.TestModel test in typeModel.Tests)
                    {
                        if (test is not null)
                        {
                            models.Add(test);
                        }
                    }
                }

                if (models.Count > 0)
                {
                    return models;
                }
            }

            if (state.Outcome.Value.Execution.StreamedTests is { Count: > 0 } streamed)
            {
                return streamed;
            }
        }

        return state.SnapshotCompletedStreamedTests();
    }

    private static IReadOnlyList<string> ComputeUnexecutedTests(
        TestShardPlan shard,
        IReadOnlyList<ricaun.NUnit.Models.TestModel> executedTests)
    {
        if (shard.Fixtures is null || shard.Fixtures.Count == 0)
        {
            return Array.Empty<string>();
        }

        var planned = new List<string>();
        var seenPlanned = new HashSet<string>(StringComparer.Ordinal);
        foreach (DiscoveredFixtureTests fixture in shard.Fixtures)
        {
            foreach (string methodFullName in fixture.TestFullNames)
            {
                if (!string.IsNullOrWhiteSpace(methodFullName) && seenPlanned.Add(methodFullName))
                {
                    planned.Add(methodFullName);
                }
            }
        }

        if (planned.Count == 0)
        {
            return Array.Empty<string>();
        }

        var completedNames = new List<string>(executedTests.Count);
        foreach (ricaun.NUnit.Models.TestModel test in executedTests)
        {
            if (!string.IsNullOrWhiteSpace(test?.FullName))
            {
                completedNames.Add(test.FullName);
            }
        }

        var unexecuted = new List<string>();
        foreach (string methodFullName in planned)
        {
            bool executed = false;
            foreach (string completed in completedNames)
            {
                if (string.Equals(completed, methodFullName, StringComparison.Ordinal) ||
                    (completed.StartsWith(methodFullName, StringComparison.Ordinal) &&
                     completed.Length > methodFullName.Length &&
                     completed[methodFullName.Length] is '.' or '('))
                {
                    executed = true;
                    break;
                }
            }

            if (!executed)
            {
                unexecuted.Add(methodFullName);
            }
        }

        return unexecuted.Count == 0 ? Array.Empty<string>() : unexecuted;
    }

    private void UpdateTimingCacheFromCompletedShards(
        int revitVersion,
        ShardExecutionState[] shardStates)
    {
        try
        {
            var observations = shardStates
                .Where(s => s is not null)
                .Select(s =>
                {
                    bool succeeded = s.Error is null && s.Outcome.HasValue;
                    IReadOnlyList<ricaun.NUnit.Models.TestModel>? streamedTests = s.Outcome.HasValue
                        ? s.Outcome.Value.Execution.StreamedTests
                        : s.SnapshotCompletedStreamedTests();

                    return new ShardTimingObservation(
                        ShardFixtures: s.Shard.Fixtures,
                        Succeeded: succeeded,
                        AssemblyModel: s.Outcome?.Execution.AssemblyResult,
                        StreamedTests: streamedTests,
                        MethodCategories: BuildMethodCategoriesMap(s.Shard.Fixtures),
                        BootDuration: s.BootDuration);
                });

            _timingCache.UpdateFromShardObservations(revitVersion, observations);
            double refreshedBootMs = _timingCache.GetEffectiveBootDurationMs(revitVersion);
            lock (_sync)
            {
                _cachedBootDurationMs[revitVersion] = refreshedBootMs;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            Log($"[sharding] Warning: failed to persist fixture timing cache for Revit {revitVersion}: {ex.Message}");
        }
    }

    private static IReadOnlyDictionary<string, string>? BuildMethodCategoriesMap(
        IReadOnlyList<DiscoveredFixtureTests>? shardFixtures)
    {
        if (shardFixtures is null || shardFixtures.Count == 0)
        {
            return null;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DiscoveredFixtureTests fixture in shardFixtures)
        {
            if (fixture.MethodCategories is not null)
            {
                foreach ((string methodFullName, IReadOnlyCollection<string> categories) in fixture.MethodCategories)
                {
                    string? canonical = DurationWeightedLptSharder.ResolveCanonicalCategory(categories);
                    if (canonical is not null)
                    {
                        map[methodFullName] = canonical;
                    }
                }
            }

            string? fixtureCanonical = DurationWeightedLptSharder.ResolveCanonicalCategory(fixture.FixtureCategories);
            if (fixtureCanonical is not null)
            {
                foreach (string methodFullName in fixture.TestFullNames)
                {
                    map.TryAdd(methodFullName, fixtureCanonical);
                }
            }
        }

        return map.Count > 0 ? map : null;
    }

    private static bool TryParseShardGranularity(
        string? raw,
        out ShardGranularity granularity,
        out string? error)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            granularity = ShardGranularity.IsolatedDocMethods;
            error = null;
            return true;
        }

        if (Enum.TryParse(raw.Trim(), ignoreCase: true, out granularity) &&
            Enum.IsDefined(typeof(ShardGranularity), granularity))
        {
            error = null;
            return true;
        }

        granularity = ShardGranularity.IsolatedDocMethods;
        error = $"Invalid shardGranularity '{raw}'. Expected IsolatedDocMethods, ThresholdMethods, or FixtureOnly.";
        return false;
    }

    private static string? ResolveShardPreferredWorkerId(
        string? baseWorkerId,
        int shardIndex,
        int shardCount)
    {
        if (string.IsNullOrWhiteSpace(baseWorkerId))
        {
            return null;
        }

        string trimmed = baseWorkerId.Trim();
        return shardCount <= 1 ? trimmed : $"{trimmed}_s{shardIndex}";
    }

    private void Log(string message)
    {
        _diagnosticLogger?.Invoke(message);
    }

    private sealed class ShardExecutionState
    {
        private readonly object _streamedLock = new();
        private readonly List<ricaun.NUnit.Models.TestModel> _completedStreamedTests = new();

        public ShardExecutionState(int shardIndex, TestShardPlan shard)
        {
            ShardIndex = shardIndex;
            Shard = shard;
        }

        public int ShardIndex { get; }

        public TestShardPlan Shard { get; }

        public string? WorkerId { get; set; }

        public TimeSpan? BootDuration { get; set; }

        public TimeSpan? QueueWaitDuration { get; set; }

        public TimeSpan? ActualDuration { get; set; }

        public int PrePipeRetryCount { get; set; }

        public string? LastCompletedTest
        {
            get
            {
                lock (_streamedLock)
                {
                    return _completedStreamedTests.Count == 0
                        ? null
                        : _completedStreamedTests[^1].FullName;
                }
            }
        }

        private bool _dispatched;
        private bool _finished;
        private long _executionStartTimestamp;

        public bool Dispatched
        {
            get => Volatile.Read(ref _dispatched);
            set => Volatile.Write(ref _dispatched, value);
        }

        public bool Finished
        {
            get => Volatile.Read(ref _finished);
            set => Volatile.Write(ref _finished, value);
        }

        public long ExecutionStartTimestamp
        {
            get => Volatile.Read(ref _executionStartTimestamp);
            set => Volatile.Write(ref _executionStartTimestamp, value);
        }

        public int CompletedStreamedTestCount
        {
            get
            {
                lock (_streamedLock)
                {
                    return _completedStreamedTests.Count;
                }
            }
        }

        public ShardExecutionOutcome? Outcome { get; set; }

        public Exception? Error { get; set; }

        public void RecordCompletedStreamedTest(ricaun.NUnit.Models.TestModel test)
        {
            if (test is null)
            {
                return;
            }

            lock (_streamedLock)
            {
                _completedStreamedTests.Add(test);
            }
        }

        public IReadOnlyList<ricaun.NUnit.Models.TestModel> SnapshotCompletedStreamedTests()
        {
            lock (_streamedLock)
            {
                return _completedStreamedTests.Count == 0
                    ? Array.Empty<ricaun.NUnit.Models.TestModel>()
                    : _completedStreamedTests.ToArray();
            }
        }
    }

    internal sealed record WorkerAssignment(
        ManagedWorker Worker,
        LaunchedWorkerProcess Process,
        IPipeTestClient PipeClient);

    internal enum WorkerState
    {
        Booting,
        ReadyStandby,
        Active,
        Terminating
    }

    internal enum WorkerBootPurpose
    {
        Demand,
        StandbyTarget,
        Lookahead
    }

    internal sealed class ManagedWorker
    {
        public ManagedWorker(
            int version,
            string workerId,
            string executablePath,
            string projectRoot,
            TimeSpan bootTimeout,
            WorkerBootPurpose purpose,
            CancellationTokenSource bootCts)
        {
            Version = version;
            WorkerId = workerId;
            ExecutablePath = executablePath;
            ProjectRoot = projectRoot;
            BootTimeout = bootTimeout;
            Purpose = purpose;
            BootCts = bootCts;
            State = WorkerState.Booting;
        }

        public Guid SlotId { get; } = Guid.NewGuid();

        public int Version { get; }

        public string WorkerId { get; set; }

        public string ExecutablePath { get; }

        public string ProjectRoot { get; }

        public TimeSpan BootTimeout { get; }

        public WorkerBootPurpose Purpose { get; }

        public CancellationTokenSource BootCts { get; }

        public TaskCompletionSource<bool> WarmWaitTcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WorkerState State { get; set; }

        public long ActiveStartTimestamp { get; set; }

        public double EstimatedDurationMs { get; set; }

        public Guid? ReservedForActiveSlotId { get; set; }

        public TimeSpan? BootDuration { get; set; }

        public int PrePipeRetryCount { get; set; }

        public LaunchedWorkerProcess? Process { get; set; }

        public IPipeTestClient? PipeClient { get; set; }

        public Action? DisconnectHandler { get; set; }

        public Task? TerminationTask { get; set; }
    }

    private sealed class PendingWorkItem
    {
        public PendingWorkItem(
            Guid runId,
            int version,
            string? preferredWorkerId,
            string projectRoot,
            TimeSpan bootTimeout,
            double estimatedWeightMs = 0.0)
        {
            RunId = runId;
            Version = version;
            PreferredWorkerId = preferredWorkerId;
            ProjectRoot = projectRoot;
            BootTimeout = bootTimeout;
            EstimatedWeightMs = Math.Max(0.0, estimatedWeightMs);
        }

        public Guid RunId { get; }

        public int Version { get; }

        public string? PreferredWorkerId { get; }

        public string ProjectRoot { get; }

        public TimeSpan BootTimeout { get; }

        public double EstimatedWeightMs { get; }

        public bool Cancelled { get; set; }

        public TaskCompletionSource<WorkerAssignment> AssignmentTcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class VersionProjectRootComparer : IEqualityComparer<(int Version, string NormalizedProjectRoot)>
    {
        public static VersionProjectRootComparer Instance { get; } = new();

        public bool Equals((int Version, string NormalizedProjectRoot) x, (int Version, string NormalizedProjectRoot) y)
        {
            return x.Version == y.Version &&
                   string.Equals(x.NormalizedProjectRoot, y.NormalizedProjectRoot, StringComparison.OrdinalIgnoreCase);
        }

        public int GetHashCode((int Version, string NormalizedProjectRoot) obj)
        {
            return HashCode.Combine(
                obj.Version,
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.NormalizedProjectRoot));
        }
    }

    private sealed class ActiveWarmRequest
    {
        public ActiveWarmRequest(int version, int requestedCount)
        {
            Version = version;
            RequestedCount = requestedCount;
        }

        public int Version { get; }

        public int RequestedCount { get; }
    }

    private sealed class ActiveRunTracking
    {
        public ActiveRunTracking(CancellationTokenSource executionCts)
        {
            ExecutionCts = executionCts;
        }

        public CancellationTokenSource ExecutionCts { get; }
    }

    private sealed class RunHeartbeatState
    {
        public RunHeartbeatState(string runId, bool hasExplicitOverride, int effectiveSeconds)
        {
            RunId = runId;
            HasExplicitOverride = hasExplicitOverride;
            EffectiveSeconds = effectiveSeconds;
        }

        public string RunId { get; }

        public bool HasExplicitOverride { get; set; }

        public int EffectiveSeconds { get; set; }

        public ITimer? Timer { get; set; }

        public bool Disposed { get; set; }

        public void ApplyInterval(int seconds)
        {
            EffectiveSeconds = seconds;
            if (Timer is null || Disposed)
            {
                return;
            }

            if (seconds <= 0)
            {
                Timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            else
            {
                TimeSpan period = TimeSpan.FromSeconds(seconds);
                Timer.Change(period, period);
            }
        }

        public ITimer? DetachAndMarkDisposed()
        {
            Disposed = true;
            ITimer? timer = Timer;
            Timer = null;
            return timer;
        }
    }
}
