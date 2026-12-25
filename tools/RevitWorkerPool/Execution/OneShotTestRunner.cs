using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RevitWorkerPool.Containment;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Launching;
using RevitWorkerPool.Pipe;
using RevitWorkerPool.Reporting;
using RevitWorkerPool.Sharding;
using RevitWorkerPool.Startup;
using RevitWorkerPool.Supervisor;

namespace RevitWorkerPool.Execution;

/// <summary>
/// Orchestrates a single-use worker launch, bundle lease, readiness handshake,
/// named-pipe test execution, TRX emission, and immediate worker termination.
/// </summary>
public sealed class OneShotTestRunner
{
    private readonly RevitInstallationDiscovery _discovery;
    private readonly IWorkerProcessLauncher _launcher;
    private readonly IPipeTestClientFactory _pipeClientFactory;
    private readonly Func<string, IDisposable> _bundleLeaseFactory;
    private readonly Action<string>? _diagnosticLogger;
    private readonly StartupBootProtector? _startupProtector;
    private readonly IDesktopLockProbe _desktopLockProbe;
    private readonly TimeProvider _timeProvider;

    public OneShotTestRunner(
        RevitInstallationDiscovery discovery,
        IWorkerProcessLauncher launcher,
        IPipeTestClientFactory pipeClientFactory,
        Func<string, IDisposable>? bundleLeaseFactory = null,
        Action<string>? diagnosticLogger = null,
        StartupBootProtector? startupProtector = null,
        IDesktopLockProbe? desktopLockProbe = null,
        TimeProvider? timeProvider = null)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _pipeClientFactory = pipeClientFactory ?? throw new ArgumentNullException(nameof(pipeClientFactory));
        _bundleLeaseFactory = bundleLeaseFactory ?? DefaultAcquireBundleLease;
        _diagnosticLogger = diagnosticLogger;
        _startupProtector = startupProtector;
        _desktopLockProbe = desktopLockProbe ?? Win32DesktopLockProbe.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<OneShotRunResult> RunAsync(
        OneShotRunOptions options,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(options, onProgress: null, cancellationToken);
    }

    public async Task<OneShotRunResult> RunAsync(
        OneShotRunOptions options,
        Action<ProgressEvent>? onProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        string runId = Guid.NewGuid().ToString("N");
        string fullTrxPath = Path.GetFullPath(options.TrxPath);
        if (string.IsNullOrWhiteSpace(options.AssemblyPath) || !File.Exists(options.AssemblyPath))
        {
            return FailureResult(
                options.RevitVersion,
                fullTrxPath,
                Array.Empty<string>(),
                $"Test assembly not found: '{options.AssemblyPath}'.",
                shimEnabled: _launcher.UsesCleanShim);
        }

        string fullAssemblyPath = Path.GetFullPath(options.AssemblyPath);
        RevitInstallation? installation = _discovery.TryFindInstallation(options.RevitVersion);
        if (installation is null)
        {
            return FailureResult(
                options.RevitVersion,
                fullTrxPath,
                Array.Empty<string>(),
                $"Autodesk Revit {options.RevitVersion} installation was not found.",
                shimEnabled: _launcher.UsesCleanShim);
        }

        string workerId = string.IsNullOrWhiteSpace(options.WorkerId)
            ? WorkerLaunchRequest.CreateWorkerId()
            : options.WorkerId.Trim();

        string projectRoot = TestExecutionHelper.ResolveProjectRoot(options.ProjectRoot, fullAssemblyPath);

        TestDiscoveryResult? discovered = null;
        string[] resolvedTestFilters;
        bool hasFilter = options.Filters is not null && System.Linq.Enumerable.Any(options.Filters, f => !string.IsNullOrWhiteSpace(f));
        bool hasCategory = !string.IsNullOrWhiteSpace(options.Category) ||
            (options.Categories is not null && System.Linq.Enumerable.Any(options.Categories, c => !string.IsNullOrWhiteSpace(c)));

        FilterPreparationResult filterPrep = TestExecutionHelper.PrepareExecutionFilters(
            options.RevitVersion,
            fullAssemblyPath,
            fullTrxPath,
            options.Filters,
            options.Category,
            options.Categories,
            _launcher.UsesCleanShim,
            _diagnosticLogger);

        if (!filterPrep.ShouldExecute)
        {
            return filterPrep.ImmediateResult!;
        }

        resolvedTestFilters = filterPrep.ResolvedTestFilters;
        if (onProgress is not null)
        {
            try
            {
                discovered = Ecma335TestDiscovery.DiscoverAndFilterByCategories(
                    fullAssemblyPath,
                    hasFilter ? options.Filters : null,
                    hasCategory
                        ? (options.Categories is { Count: > 0 } ? options.Categories : new[] { options.Category! })
                        : null);
            }
            catch
            {
                discovered = null;
            }
        }

        int plannedTestCount = discovered?.TestFullNames.Count ?? 0;
        EmitProgressSafe(onProgress, new ProgressEvent
        {
            Kind = ProgressEventKinds.Plan,
            RunId = runId,
            Version = options.RevitVersion,
            UnitCount = discovered?.Fixtures.Count ?? 1,
            FixtureCount = discovered?.Fixtures.Count ?? 1,
            ShardCount = 1,
            WaveMode = DurationWeightedLptSharder.StaticWaveMode,
            ActiveCap = 1,
            MaxConcurrentBoots = 1,
            Granularity = options.ShardGranularity.ToString(),
            Warnings = Array.Empty<string>()
        });

        Log($"[runner] Starting one-shot run: version={options.RevitVersion}, workerId={workerId}, exe='{installation.ExecutablePath}'");

        IDisposable? bundleLease = null;
        LaunchedWorkerProcess? worker = null;
        IPipeTestClient? pipeClient = null;
        ITimer? heartbeatTimer = null;
        bool isBooting = true;
        int completedCount = 0;
        var completedStreamed = new List<ricaun.NUnit.Models.TestModel>();
        object streamedLock = new();
        long startTimestamp = _timeProvider.GetTimestamp();

        try
        {
            string? assemblyDir = Path.GetDirectoryName(fullAssemblyPath);
            bundleLease = _bundleLeaseFactory(assemblyDir ?? string.Empty);

            var launchRequest = new WorkerLaunchRequest
            {
                RevitVersion = options.RevitVersion,
                ExecutablePath = installation.ExecutablePath,
                Arguments = "/nosplash",
                WorkerId = workerId,
                ProjectRoot = projectRoot
            };

            StartupBootProtector? protector = TestExecutionHelper.ResolveStartupBootProtector(
                _launcher,
                _startupProtector,
                _diagnosticLogger,
                _desktopLockProbe);
            if (protector is not null && OperatingSystem.IsWindows())
            {
                ProtectedWorkerBootOptions bootOptions = protector.DefaultOptions with
                {
                    BootTimeout = options.BootTimeout
                };

                ProtectedWorkerBootResult bootResult = await protector.BootWorkerWithStartupProtectionAsync(
                    _launcher,
                    _pipeClientFactory,
                    launchRequest,
                    bootOptions,
                    cancellationToken).ConfigureAwait(false);

                worker = bootResult.Worker;
                pipeClient = bootResult.PipeClient;
                Log($"[runner] Worker PID={worker.ProcessId} reported IsBusy=false (ready, attempts={bootResult.AttemptsUsed}).");
            }
            else
            {
                worker = await TestExecutionHelper.LaunchWithJournalCreationGateAsync(
                    _launcher,
                    launchRequest,
                    options.BootTimeout,
                    _diagnosticLogger,
                    cancellationToken).ConfigureAwait(false);
                Log($"[runner] Launched worker PID={worker.ProcessId}, pipe='{worker.PipeName}'.");

                pipeClient = _pipeClientFactory.CreateClient(worker);
                await pipeClient.ConnectAndWaitForReadyAsync(worker, options.BootTimeout, cancellationToken)
                    .ConfigureAwait(false);
                Log($"[runner] Worker PID={worker.ProcessId} reported IsBusy=false (ready).");
            }

            isBooting = false;
            EmitProgressSafe(onProgress, new ProgressEvent
            {
                Kind = ProgressEventKinds.ShardStarted,
                RunId = runId,
                Version = options.RevitVersion,
                ShardIndex = 0,
                WorkerId = worker.WorkerId,
                TestCount = plannedTestCount
            });

            int heartbeatSeconds = options.HeartbeatSeconds ?? SupervisorOptions.DefaultHeartbeatSeconds;
            if (onProgress is not null && heartbeatSeconds > 0)
            {
                TimeSpan period = TimeSpan.FromSeconds(heartbeatSeconds);
                heartbeatTimer = _timeProvider.CreateTimer(
                    _ => EmitProgressSafe(onProgress, new ProgressEvent
                    {
                        Kind = ProgressEventKinds.Heartbeat,
                        RunId = runId,
                        Version = options.RevitVersion,
                        CompletedTests = Volatile.Read(ref completedCount),
                        TotalTests = plannedTestCount,
                        ActiveWorkers = 1,
                        BootingWorkers = 0,
                        QueuedShards = 0,
                        ElapsedSec = _timeProvider.GetElapsedTime(startTimestamp).TotalSeconds
                    }),
                    state: null,
                    dueTime: period,
                    period: period);
            }

            ShardExecutionOutcome outcome = await TestExecutionHelper.ExecuteShardOnReadyWorkerAsync(
                worker,
                pipeClient,
                fullAssemblyPath,
                resolvedTestFilters,
                options.InactivityTimeout,
                options.ExecutionTimeout,
                _diagnosticLogger,
                cancellationToken,
                onTestCompleted: test =>
                {
                    if (test is null)
                    {
                        return;
                    }

                    lock (streamedLock)
                    {
                        completedStreamed.Add(test);
                    }

                    Interlocked.Increment(ref completedCount);
                    if (!test.Success && !test.Skipped)
                    {
                        EmitProgressSafe(onProgress, new ProgressEvent
                        {
                            Kind = ProgressEventKinds.Failure,
                            RunId = runId,
                            Version = options.RevitVersion,
                            ShardIndex = 0,
                            WorkerId = worker.WorkerId,
                            TestName = test.FullName,
                            Reason = test.Message ?? "Test failed."
                        });
                    }
                }).ConfigureAwait(false);

            TrxSummary summary = TrxWriter.Write(
                fullTrxPath,
                fullAssemblyPath,
                outcome.Execution.AssemblyResult,
                outcome.Execution.StreamedTests,
                outcome.StartTime,
                outcome.FinishTime);

            bool zeroMatches = summary.TotalTests == 0;
            bool success = summary.FailedTests == 0;
            int exitCode = success ? 0 : 1;

            EmitProgressSafe(onProgress, new ProgressEvent
            {
                Kind = ProgressEventKinds.ShardCompleted,
                RunId = runId,
                Version = options.RevitVersion,
                ShardIndex = 0,
                WorkerId = worker.WorkerId,
                ActualMs = Math.Max(0.0, (outcome.FinishTime - outcome.StartTime).TotalMilliseconds),
                Passed = summary.PassedTests,
                Failed = summary.FailedTests,
                Skipped = summary.SkippedTests,
                Status = success ? "passed" : "failed"
            });

            return new OneShotRunResult
            {
                Success = success,
                ExitCode = exitCode,
                Version = options.RevitVersion,
                TrxPath = summary.TrxPath,
                WorkerIds = new[] { worker.WorkerId },
                ShardCount = 1,
                TotalTests = summary.TotalTests,
                PassedTests = summary.PassedTests,
                FailedTests = summary.FailedTests,
                SkippedTests = summary.SkippedTests,
                ZeroMatches = zeroMatches,
                ShimEnabled = _launcher.UsesCleanShim,
                Error = null
            };
        }
        catch (PipeExecutionTimeoutException ex)
        {
            ricaun.NUnit.Models.TestModel[] snapshot;
            lock (streamedLock)
            {
                snapshot = completedStreamed.ToArray();
            }

            IReadOnlyList<string> unexecuted = TestExecutionHelper.ComputeUnexecutedTests(
                discovered?.Fixtures,
                snapshot);
            (int passed, int failed, int skipped) = TestExecutionHelper.CountStreamedTestOutcomes(snapshot);

            EmitProgressSafe(onProgress, new ProgressEvent
            {
                Kind = ProgressEventKinds.Failure,
                RunId = runId,
                Version = options.RevitVersion,
                ShardIndex = 0,
                WorkerId = worker?.WorkerId ?? workerId,
                Reason = ex.Message,
                TimeoutKind = ex.TimeoutKind,
                LastCompletedTest = ex.LastCompletedTest,
                SilentDurationMs = ex.SilentDuration.TotalMilliseconds,
                UnexecutedTests = unexecuted
            });
            EmitProgressSafe(onProgress, new ProgressEvent
            {
                Kind = ProgressEventKinds.ShardCompleted,
                RunId = runId,
                Version = options.RevitVersion,
                ShardIndex = 0,
                WorkerId = worker?.WorkerId ?? workerId,
                ActualMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds,
                Passed = passed,
                Failed = failed,
                Skipped = skipped,
                Status = "timeout"
            });

            return FailureResult(
                options.RevitVersion,
                fullTrxPath,
                worker is not null ? new[] { worker.WorkerId } : new[] { workerId },
                ex.Message,
                shimEnabled: _launcher.UsesCleanShim);
        }
        catch (CleanShimLaunchException ex)
        {
            EmitProgressSafe(onProgress, new ProgressEvent
            {
                Kind = ProgressEventKinds.Failure,
                RunId = runId,
                Version = options.RevitVersion,
                ShardIndex = 0,
                WorkerId = worker?.WorkerId ?? workerId,
                Reason = ex.Message
            });
            return FailureResult(
                options.RevitVersion,
                fullTrxPath,
                worker is not null ? new[] { worker.WorkerId } : new[] { workerId },
                ex.Message,
                shimEnabled: _launcher.UsesCleanShim);
        }
        catch (StartupModalDetectedException ex)
        {
            EmitProgressSafe(onProgress, new ProgressEvent
            {
                Kind = ProgressEventKinds.Failure,
                RunId = runId,
                Version = options.RevitVersion,
                ShardIndex = 0,
                WorkerId = worker?.WorkerId ?? workerId,
                Reason = ex.Message
            });
            return FailureResult(
                options.RevitVersion,
                fullTrxPath,
                ex.AbortedWorkerIds.Count > 0 ? ex.AbortedWorkerIds : new[] { workerId },
                ex.Message,
                shimEnabled: _launcher.UsesCleanShim);
        }
        catch (Exception ex)
        {
            Exception effective = isBooting
                ? BootTimeoutHelper.AnnotateIfTimeout(ex, _desktopLockProbe, _diagnosticLogger)
                : ex;
            EmitProgressSafe(onProgress, new ProgressEvent
            {
                Kind = ProgressEventKinds.Failure,
                RunId = runId,
                Version = options.RevitVersion,
                ShardIndex = 0,
                WorkerId = worker?.WorkerId ?? workerId,
                Reason = effective.Message
            });
            return FailureResult(
                options.RevitVersion,
                fullTrxPath,
                worker is not null ? new[] { worker.WorkerId } : new[] { workerId },
                effective.Message,
                shimEnabled: _launcher.UsesCleanShim,
                lockedDesktop: BootTimeoutHelper.IsLockedDesktop(effective));
        }
        finally
        {
            heartbeatTimer?.Dispose();
            await TestExecutionHelper.TerminateAndDisposeWorkerAsync(worker, pipeClient, _diagnosticLogger)
                .ConfigureAwait(false);
            bundleLease?.Dispose();
        }
    }

    private static void EmitProgressSafe(Action<ProgressEvent>? onProgress, ProgressEvent evt)
    {
        if (onProgress is null)
        {
            return;
        }

        try
        {
            onProgress(evt);
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Normalizes CLI filter fragments for <c>ricaun.NUnit.Services.WildcardPattern</c>
    /// (which uses full-string wildcard matching without implicit substring wrapping).
    /// </summary>
    public static string[] NormalizeTestFilters(IReadOnlyList<string>? filters)
    {
        if (filters is null || filters.Count == 0)
        {
            return Array.Empty<string>();
        }

        var normalized = new List<string>(filters.Count);
        foreach (string raw in filters)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string trimmed = raw.Trim();
            if (trimmed.Contains('*') || trimmed.Contains('?'))
            {
                normalized.Add(trimmed);
            }
            else
            {
                normalized.Add($"*{trimmed}*");
            }
        }

        return normalized.ToArray();
    }

    private static IDisposable DefaultAcquireBundleLease(string assemblyDir)
    {
        string[] searchDirs = string.IsNullOrWhiteSpace(assemblyDir)
            ? Array.Empty<string>()
            : new[] { assemblyDir };
        return RicaunBundleLease.Acquire(testAdapterSearchDirectories: searchDirs);
    }

    private static OneShotRunResult FailureResult(
        int version,
        string trxPath,
        IReadOnlyList<string> workerIds,
        string error,
        bool shimEnabled = false,
        bool lockedDesktop = false)
    {
        return TestExecutionHelper.InfrastructureFailureResult(
            version,
            trxPath,
            workerIds,
            shimEnabled,
            error,
            lockedDesktop: lockedDesktop);
    }

    private void Log(string message)
    {
        _diagnosticLogger?.Invoke(message);
    }
}
