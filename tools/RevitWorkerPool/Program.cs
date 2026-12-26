using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Launching;
using RevitWorkerPool.Pipe;
using RevitWorkerPool.Sharding;
using RevitWorkerPool.Startup;
using RevitWorkerPool.Supervisor;
using RevitWorkerPool.Windowing;

namespace RevitWorkerPool;

/// <summary>
/// Standalone CLI entry point for <c>RevitWorkerPool</c>.
/// </summary>
public static class Program
{
    internal const int WarningBannerWidth = 72;
    private const string WarningBannerMarker = "\U0001f6a8";

    public static Task<int> Main(string[] args)
    {
        TryConfigureUtf8Console();
        return RunCliAsync(args);
    }

    internal static void TryConfigureUtf8Console()
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
            // Redirected/headless hosts without a console handle may throw IOException; best-effort.
        }
    }

    internal static string FormatWarningBanner(
        string title,
        string reason,
        string action,
        int width = WarningBannerWidth)
    {
        string outer = new('=', width);
        string inner = new('-', width);
        return string.Join(
            Environment.NewLine,
            outer,
            $"{WarningBannerMarker} WARNING: {title.Trim()}",
            inner,
            $"Reason: {reason.Trim()}",
            $"Action: {action.Trim()}",
            outer);
    }

    internal static async Task<int> RunCliAsync(
        string[] args,
        Func<OneShotRunOptions, IWorkerProcessLauncher>? launcherFactory = null,
        RevitInstallationDiscovery? discoveryOverride = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        ISupervisorLauncher? supervisorLauncher = null)
    {
        TextWriter outWriter = stdout ?? Console.Out;
        TextWriter errWriter = stderr ?? Console.Error;

        if (args.Length == 0 ||
            string.Equals(args[0], "--help", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(args[0], "-h", StringComparison.OrdinalIgnoreCase))
        {
            PrintUsage(errWriter);
            return 0;
        }

        string command = args[0];
        bool wantsJson = Array.Exists(args, a => string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase));

        if (string.Equals(command, "--supervisor", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecuteSupervisorCommandAsync(args[1..], errWriter).ConfigureAwait(false);
        }

        if (string.Equals(command, "warm", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecuteWarmCommandAsync(args[1..], wantsJson, supervisorLauncher, outWriter, errWriter).ConfigureAwait(false);
        }

        if (string.Equals(command, "run", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecuteRunCommandAsync(
                args[1..],
                wantsJson,
                launcherFactory,
                discoveryOverride,
                supervisorLauncher,
                outWriter,
                errWriter).ConfigureAwait(false);
        }

        if (string.Equals(command, "status", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecuteStatusCommandAsync(args[1..], wantsJson, outWriter, errWriter).ConfigureAwait(false);
        }

        if (string.Equals(command, "scale", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecuteScaleCommandAsync(args[1..], wantsJson, outWriter, errWriter).ConfigureAwait(false);
        }

        if (string.Equals(command, "heartbeat", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecuteHeartbeatCommandAsync(args[1..], wantsJson, outWriter, errWriter).ConfigureAwait(false);
        }

        if (string.Equals(command, "drain", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecuteDrainCommandAsync(args[1..], wantsJson, outWriter, errWriter).ConfigureAwait(false);
        }

        string unknownErr = $"Unknown command '{command}'.";
        if (wantsJson)
        {
            outWriter.WriteLine(JsonConvert.SerializeObject(
                new { success = false, exitCode = 2, error = unknownErr },
                Formatting.None));
        }
        else
        {
            errWriter.WriteLine(unknownErr);
            PrintUsage(errWriter);
        }

        return 2;
    }

    internal static bool ShouldUseCleanShim(
        bool noShimFlag,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        if (noShimFlag)
        {
            return false;
        }

        Func<string, string?> envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? rawValue = envLookup("SYNTHETIC_CLEAN_SHIM");
        if (!string.IsNullOrWhiteSpace(rawValue) &&
            string.Equals(rawValue.Trim(), "0", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    internal static IWorkerProcessLauncher CreateWorkerLauncher(
        bool noShimFlag,
        Func<string, string?>? getEnvironmentVariable = null,
        string? shimDllPath = null,
        string? launcherDllPath = null,
        Action<string>? diagnosticLogger = null)
    {
        if (!ShouldUseCleanShim(noShimFlag, getEnvironmentVariable))
        {
            return new StandardProcessLauncher();
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new CleanShimLaunchException("CleanDetoursProcessLauncher requires Windows.");
        }

        return new CleanDetoursProcessLauncher(shimDllPath, launcherDllPath, diagnosticLogger);
    }

    private static async Task<int> ExecuteSupervisorCommandAsync(string[] args, TextWriter errWriter)
    {
        if (!TryParseSupervisorArguments(args, out SupervisorCliOptions? cliOptions, out string? parseError))
        {
            errWriter.WriteLine($"[error] {parseError}");
            return 2;
        }

        Action<string>? logger = cliOptions!.Diagnostics
            ? msg => errWriter.WriteLine(msg)
            : null;

        IWorkerProcessLauncher baseLauncher;
        try
        {
            baseLauncher = CreateWorkerLauncher(cliOptions.NoShim, diagnosticLogger: logger);
        }
        catch (CleanShimLaunchException ex)
        {
            errWriter.WriteLine($"[RevitWorkerPool] Clean-launch shim failed closed: {ex.Message}");
            return 2;
        }

        IWorkerProcessLauncher effectiveLauncher = baseLauncher;
        if (OperatingSystem.IsWindows() && baseLauncher is not IsolatedDesktopLauncher)
        {
            effectiveLauncher = new IsolatedDesktopLauncher(baseLauncher, logger);
        }

        var discovery = new RevitInstallationDiscovery(logger);
        var clientFactory = new RevitPipeTestClientFactory(logger);
        var supervisorOptions = new SupervisorOptions
        {
            PipeName = cliOptions.PipeName,
            MaxActiveWorkers = cliOptions.MaxWorkers ?? SupervisorOptions.DefaultMaxActiveWorkers,
            MaxConcurrentBoots = cliOptions.MaxConcurrentBoots,
            IdleTimeout = TimeSpan.FromMinutes(cliOptions.IdleTtlMinutes),
            ShimEnabled = effectiveLauncher.UsesCleanShim,
            ProjectRoot = cliOptions.ProjectRoot,
            Diagnostics = cliOptions.Diagnostics,
            TelemetryHistoryCap = cliOptions.TelemetryHistoryCap ?? SupervisorOptions.DefaultTelemetryHistoryCap,
            HeartbeatSeconds = cliOptions.HeartbeatSeconds ?? SupervisorOptions.DefaultHeartbeatSeconds
        };

        await using var supervisor = new WorkerPoolSupervisor(
            supervisorOptions,
            discovery,
            effectiveLauncher,
            clientFactory,
            diagnosticLogger: logger);

        await using var ipcServer = new SupervisorIpcServer(
            cliOptions.PipeName,
            (req, onProgress, ct) => supervisor.HandleIpcRequestAsync(req, onProgress, ct),
            logger);

        supervisor.AttachIpcServer(ipcServer);
        supervisor.Start();
        ipcServer.Start();

        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            _ = Task.Run(() => supervisor.DrainAsync(DrainMode.Force, CancellationToken.None));
        };
        Console.CancelKeyPress += cancelHandler;

        try
        {
            await supervisor.WaitForShutdownAsync().ConfigureAwait(false);
            using var drainFlushCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await ipcServer.StopAndDrainActiveResponsesAsync(drainFlushCts.Token).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            logger?.Invoke($"[supervisor] Fatal error: {ex.Message}");
            return 2;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static async Task<int> ExecuteWarmCommandAsync(
        string[] args,
        bool wantsJson,
        ISupervisorLauncher? supervisorLauncher,
        TextWriter outWriter,
        TextWriter errWriter)
    {
        if (!TryParseWarmArguments(args, out WarmCliOptions? options, out string? parseError))
        {
            EmitCliError(parseError!, wantsJson, outWriter, errWriter, () => new WarmResult
            {
                Success = false,
                ExitCode = 2,
                Error = parseError
            });
            return 2;
        }

        Action<string>? logger = options!.Diagnostics ? msg => errWriter.WriteLine(msg) : null;
        using var cancelScope = new CancelKeyPressScope();
        CancellationToken cancellationToken = cancelScope.Token;

        try
        {
            bool expectedShim = ShouldUseCleanShim(options.NoShim);
            MaybeEmitNoShimBanner(options.JsonOutput, expectedShim, options.RevitVersion, errWriter);
            var launchOptions = new SupervisorClientLaunchOptions
            {
                PipeName = options.PipeName,
                IdleTtlMinutes = options.IdleTtlMinutes,
                MaxWorkers = options.MaxWorkers,
                ExplicitMaxWorkers = options.ExplicitMaxWorkers,
                MaxConcurrentBoots = options.MaxConcurrentBoots,
                ExplicitMaxConcurrentBoots = options.ExplicitMaxConcurrentBoots,
                HeartbeatSeconds = options.HeartbeatSeconds,
                NoShim = !expectedShim,
                ProjectRoot = options.ProjectRoot ?? RevitInstallationDiscovery.FindRepositoryRoot(),
                Diagnostics = options.Diagnostics
            };

            await EnsureSupervisorMatchingShimModeAsync(
                launchOptions,
                expectedShim,
                supervisorLauncher,
                logger,
                errWriter,
                cancellationToken).ConfigureAwait(false);

            var request = new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Warm,
                Version = options.RevitVersion,
                Count = options.Count,
                BootTimeoutSeconds = options.BootTimeoutSeconds
            };

            TimeSpan connectTimeout = TimeSpan.FromSeconds(15);
            SupervisorIpcResponse response = await SupervisorIpcClient.SendAsync(
                options.PipeName,
                request,
                connectTimeout,
                cancellationToken).ConfigureAwait(false);

            WarmResult warmResult = response.WarmResult ?? new WarmResult
            {
                Success = response.Success,
                ExitCode = response.ExitCode,
                Error = response.Error,
                Status = response.Status
            };

            if (options.JsonOutput)
            {
                outWriter.WriteLine(JsonConvert.SerializeObject(warmResult, Formatting.None));
            }
            else if (warmResult.Success)
            {
                outWriter.WriteLine(
                    $"[RevitWorkerPool] Warmed Revit {warmResult.Version}: " +
                    $"readyStandby={warmResult.ReadyCount}, target={warmResult.TargetCount}, " +
                    $"totalResident={warmResult.Status?.TotalResident ?? warmResult.ReadyCount}/{warmResult.Status?.ActiveCap ?? SupervisorOptions.DefaultMaxActiveWorkers}");
            }
            else if (warmResult.LockedDesktop)
            {
                errWriter.WriteLine(FormatWarningBanner(
                    $"LOCKED DESKTOP DETECTED — Revit {warmResult.Version} Worker Pool warm stalled",
                    warmResult.Error ?? "Interactive Windows desktop is locked or unavailable.",
                    BootTimeoutHelper.LockedDesktopActionHint));
            }
            else
            {
                errWriter.WriteLine($"[RevitWorkerPool] Warm failed: {warmResult.Error}");
            }

            return warmResult.ExitCode;
        }
        catch (Exception ex)
        {
            EmitCliError(ex.Message, options.JsonOutput, outWriter, errWriter, () => new WarmResult
            {
                Success = false,
                ExitCode = 2,
                Version = options.RevitVersion ?? 0,
                TargetCount = options.Count,
                Error = ex.Message
            });
            return 2;
        }
    }

    private static async Task<int> ExecuteRunCommandAsync(
        string[] args,
        bool wantsJson,
        Func<OneShotRunOptions, IWorkerProcessLauncher>? launcherFactory,
        RevitInstallationDiscovery? discoveryOverride,
        ISupervisorLauncher? supervisorLauncher,
        TextWriter outWriter,
        TextWriter errWriter)
    {
        if (!TryParseRunArguments(args, out OneShotRunOptions? options, out string? parseError))
        {
            bool parseWantsStream = Array.Exists(args, a => string.Equals(a, "--stream-progress", StringComparison.OrdinalIgnoreCase));
            var parseErrResult = new OneShotRunResult
            {
                Success = false,
                ExitCode = 2,
                Error = parseError
            };
            if (parseWantsStream)
            {
                WriteStreamResultEnvelope(parseErrResult, outWriter);
            }
            else
            {
                EmitCliError(parseError!, wantsJson, outWriter, errWriter, () => parseErrResult);
            }
            return 2;
        }

        Action<string>? logger = options!.Diagnostics ? msg => errWriter.WriteLine(msg) : null;
        using var cancelScope = new CancelKeyPressScope();
        CancellationToken cancellationToken = cancelScope.Token;
        object streamWriteLock = new();

        void WriteProgressLine(ProgressEvent evt)
        {
            string line = JsonConvert.SerializeObject(new ProgressStreamEnvelope { Event = evt }, Formatting.None);
            lock (streamWriteLock)
            {
                outWriter.WriteLine(line);
                outWriter.Flush();
            }
        }

        MaybeEmitNoShimBanner(options.JsonOutput || options.StreamProgress, ShouldUseCleanShim(options.NoShim), options.RevitVersion, errWriter);

        if (options.OneShot || launcherFactory is not null || discoveryOverride is not null)
        {
            RevitInstallationDiscovery discovery = discoveryOverride ?? new RevitInstallationDiscovery(logger);
            IWorkerProcessLauncher? baseLauncher = null;
            try
            {
                baseLauncher = launcherFactory is not null
                    ? launcherFactory(options)
                    : CreateWorkerLauncher(options.NoShim, diagnosticLogger: logger);

                IWorkerProcessLauncher effectiveLauncher = baseLauncher;
                if (OperatingSystem.IsWindows() && baseLauncher is not IsolatedDesktopLauncher)
                {
                    effectiveLauncher = new IsolatedDesktopLauncher(baseLauncher, logger);
                }

                var clientFactory = new RevitPipeTestClientFactory(logger);
                var runner = new OneShotTestRunner(
                    discovery,
                    effectiveLauncher,
                    clientFactory,
                    diagnosticLogger: logger);

                OneShotRunResult oneShotResult = options.StreamProgress
                    ? await runner.RunAsync(options, WriteProgressLine, cancellationToken).ConfigureAwait(false)
                    : await runner.RunAsync(options, cancellationToken).ConfigureAwait(false);
                WriteRunOutput(oneShotResult, options.JsonOutput, options.StreamProgress, outWriter, errWriter, streamWriteLock);
                return oneShotResult.ExitCode;
            }
            catch (CleanShimLaunchException ex)
            {
                bool shimEnabled = baseLauncher?.UsesCleanShim ?? ShouldUseCleanShim(options.NoShim);
                if (options.JsonOutput || options.StreamProgress)
                {
                    OneShotRunResult errorResult = TestExecutionHelper.InfrastructureFailureResult(
                        options.RevitVersion,
                        options.TrxPath,
                        Array.Empty<string>(),
                        shimEnabled,
                        ex.Message);
                    WriteRunOutput(errorResult, options.JsonOutput, options.StreamProgress, outWriter, errWriter, streamWriteLock);
                }
                else
                {
                    errWriter.WriteLine($"[RevitWorkerPool] Clean-launch shim failed closed: {ex.Message}");
                }

                return 2;
            }
            catch (Exception ex)
            {
                bool shimEnabled = baseLauncher?.UsesCleanShim ?? ShouldUseCleanShim(options.NoShim);
                OneShotRunResult errorResult = TestExecutionHelper.InfrastructureFailureResult(
                    options.RevitVersion,
                    options.TrxPath,
                    Array.Empty<string>(),
                    shimEnabled,
                    ex.Message);
                WriteRunOutput(errorResult, options.JsonOutput, options.StreamProgress, outWriter, errWriter, streamWriteLock);
                return 2;
            }
        }

        string fullAssemblyPath = Path.GetFullPath(options.AssemblyPath);
        string fullTrxPath = Path.GetFullPath(options.TrxPath);
        string resolvedProjectRoot = TestExecutionHelper.ResolveProjectRoot(options.ProjectRoot, fullAssemblyPath);
        bool expectedShim = ShouldUseCleanShim(options.NoShim);

        try
        {
            var launchOptions = new SupervisorClientLaunchOptions
            {
                PipeName = options.PipeName,
                IdleTtlMinutes = options.IdleTtlMinutes,
                MaxWorkers = options.MaxWorkers,
                ExplicitMaxWorkers = options.ExplicitMaxWorkers,
                MaxConcurrentBoots = options.MaxConcurrentBoots,
                ExplicitMaxConcurrentBoots = options.ExplicitMaxConcurrentBoots,
                HeartbeatSeconds = options.HeartbeatSeconds,
                NoShim = !expectedShim,
                ProjectRoot = resolvedProjectRoot,
                Diagnostics = options.Diagnostics
            };

            await EnsureSupervisorMatchingShimModeAsync(
                launchOptions,
                expectedShim,
                supervisorLauncher,
                logger,
                errWriter,
                cancellationToken).ConfigureAwait(false);

            string? ipcRunId = options.StreamProgress ? Guid.NewGuid().ToString("N") : null;
            var ipcRequest = new SupervisorIpcRequest
            {
                Command = SupervisorIpcCommands.Run,
                StreamProgress = options.StreamProgress,
                RunId = ipcRunId,
                Run = new SupervisorRunPayload
                {
                    Version = options.RevitVersion,
                    AssemblyPath = fullAssemblyPath,
                    TrxPath = fullTrxPath,
                    Filters = options.Filters,
                    Category = options.Category,
                    Categories = options.Categories.Count > 0
                        ? options.Categories
                        : (string.IsNullOrWhiteSpace(options.Category)
                            ? Array.Empty<string>()
                            : new[] { options.Category }),
                    BootTimeoutSeconds = options.BootTimeout.TotalSeconds,
                    InactivityTimeoutSeconds = options.InactivityTimeout.TotalSeconds,
                    ExecutionTimeoutSeconds = options.ExecutionTimeout.TotalSeconds,
                    WorkerId = options.WorkerId,
                    ProjectRoot = resolvedProjectRoot,
                    Shards = options.Shards,
                    Diagnostics = options.Diagnostics,
                    ShardGranularity = options.ShardGranularity.ToString(),
                    SplitThresholdSeconds = options.SplitThresholdSeconds,
                    HeartbeatSeconds = options.HeartbeatSeconds,
                    RunId = ipcRunId,
                    TelemetryHistoryCap = options.TelemetryHistoryCap
                }
            };

            SupervisorIpcResponse response = options.StreamProgress
                ? await SupervisorIpcClient.SendStreamingAsync(
                    options.PipeName,
                    ipcRequest,
                    TimeSpan.FromSeconds(15),
                    evt =>
                    {
                        WriteProgressLine(evt);
                        return Task.CompletedTask;
                    },
                    cancellationToken,
                    diagnosticLogger: logger).ConfigureAwait(false)
                : await SupervisorIpcClient.SendAsync(
                    options.PipeName,
                    ipcRequest,
                    TimeSpan.FromSeconds(15),
                    cancellationToken).ConfigureAwait(false);

            OneShotRunResult result = response.RunResult ?? TestExecutionHelper.InfrastructureFailureResult(
                options.RevitVersion,
                fullTrxPath,
                Array.Empty<string>(),
                expectedShim,
                response.Error ?? "Supervisor did not return a run result.");

            WriteRunOutput(result, options.JsonOutput, options.StreamProgress, outWriter, errWriter, streamWriteLock);
            return result.ExitCode;
        }
        catch (Exception ex)
        {
            OneShotRunResult errorResult = TestExecutionHelper.InfrastructureFailureResult(
                options.RevitVersion,
                fullTrxPath,
                Array.Empty<string>(),
                expectedShim,
                ex.Message);
            WriteRunOutput(errorResult, options.JsonOutput, options.StreamProgress, outWriter, errWriter, streamWriteLock);
            return errorResult.ExitCode;
        }
    }

    private static async Task EnsureSupervisorMatchingShimModeAsync(
        SupervisorClientLaunchOptions launchOptions,
        bool expectedShim,
        ISupervisorLauncher? supervisorLauncher,
        Action<string>? logger,
        TextWriter errWriter,
        CancellationToken cancellationToken)
    {
        SupervisorIpcResponse? prePing = await SupervisorIpcClient.TryPingAsync(
            launchOptions.PipeName,
            TimeSpan.FromMilliseconds(500),
            cancellationToken).ConfigureAwait(false);

        if (prePing is { Success: true, IsDraining: false, Status: { Running: true } preStatus })
        {
            ThrowIfShimModeMismatch(preStatus, launchOptions.PipeName, expectedShim);
            await ApplyExplicitOrWarnMaxWorkersAsync(preStatus, launchOptions, errWriter, cancellationToken).ConfigureAwait(false);
            await ApplyExplicitOrWarnMaxConcurrentBootsAsync(preStatus, launchOptions, errWriter, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (supervisorLauncher is not null)
        {
            await SupervisorIpcClient.EnsureSupervisorRunningAsync(
                launchOptions,
                supervisorLauncher,
                logger,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SupervisorIpcClient.EnsureSupervisorRunningAsync(
                launchOptions,
                logger,
                cancellationToken).ConfigureAwait(false);
        }

        SupervisorIpcResponse? postPing = await SupervisorIpcClient.TryPingAsync(
            launchOptions.PipeName,
            TimeSpan.FromSeconds(2),
            cancellationToken).ConfigureAwait(false);

        if (postPing is { Success: true, IsDraining: false, Status: { Running: true } postStatus })
        {
            ThrowIfShimModeMismatch(postStatus, launchOptions.PipeName, expectedShim);
            await ApplyExplicitOrWarnMaxWorkersAsync(postStatus, launchOptions, errWriter, cancellationToken).ConfigureAwait(false);
            await ApplyExplicitOrWarnMaxConcurrentBootsAsync(postStatus, launchOptions, errWriter, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ApplyExplicitOrWarnMaxWorkersAsync(
        PoolStatusSnapshot status,
        SupervisorClientLaunchOptions launchOptions,
        TextWriter errWriter,
        CancellationToken cancellationToken)
    {
        if (launchOptions.ExplicitMaxWorkers is int explicitMax)
        {
            if (status.ActiveCap == explicitMax)
            {
                return;
            }

            SupervisorIpcResponse response = await SupervisorIpcClient.SetMaxWorkersAsync(
                launchOptions.PipeName,
                explicitMax,
                TimeSpan.FromSeconds(5),
                cancellationToken).ConfigureAwait(false);

            ScaleResult scaleResult = response.ScaleResult ?? new ScaleResult
            {
                Success = response.Success,
                ExitCode = response.ExitCode,
                PreviousCap = status.ActiveCap,
                ActiveCap = response.Status?.ActiveCap ?? status.ActiveCap,
                Error = response.Error,
                Status = response.Status
            };

            if (!scaleResult.Success)
            {
                throw new InvalidOperationException(
                    scaleResult.Error ?? $"Failed to resize supervisor activeCap to {explicitMax}.");
            }

            return;
        }

        WarnIfMaxWorkersMismatch(status, launchOptions.PipeName, launchOptions.MaxWorkers, errWriter);
    }

    private static void WarnIfMaxWorkersMismatch(
        PoolStatusSnapshot status,
        string pipeName,
        int? requestedMaxWorkers,
        TextWriter errWriter)
    {
        if (requestedMaxWorkers is not int requested || status.ActiveCap == requested)
        {
            return;
        }

        errWriter.WriteLine(
            $"[RevitWorkerPool] Warning: supervisor PID={status.SupervisorPid} on pipe '{pipeName}' is already running with " +
            $"activeCap={status.ActiveCap} (requested maxWorkers={requested}); proceeding with active supervisor cap {status.ActiveCap}.");
    }

    private static async Task ApplyExplicitOrWarnMaxConcurrentBootsAsync(
        PoolStatusSnapshot status,
        SupervisorClientLaunchOptions launchOptions,
        TextWriter errWriter,
        CancellationToken cancellationToken)
    {
        if (launchOptions.ExplicitMaxConcurrentBoots is int explicitMaxBoots)
        {
            if (status.MaxConcurrentBoots == explicitMaxBoots)
            {
                return;
            }

            SupervisorIpcResponse response = await SupervisorIpcClient.SetMaxConcurrentBootsAsync(
                launchOptions.PipeName,
                explicitMaxBoots,
                TimeSpan.FromSeconds(5),
                cancellationToken).ConfigureAwait(false);

            ScaleResult scaleResult = response.ScaleResult ?? new ScaleResult
            {
                Success = response.Success,
                ExitCode = response.ExitCode,
                PreviousCap = status.MaxConcurrentBoots,
                ActiveCap = response.Status?.MaxConcurrentBoots ?? status.MaxConcurrentBoots,
                Error = response.Error,
                Status = response.Status
            };

            if (!scaleResult.Success)
            {
                throw new InvalidOperationException(
                    scaleResult.Error ?? $"Failed to resize supervisor maxConcurrentBoots to {explicitMaxBoots}.");
            }

            return;
        }

        WarnIfMaxConcurrentBootsMismatch(status, launchOptions.PipeName, launchOptions.MaxConcurrentBoots, errWriter);
    }

    private static void WarnIfMaxConcurrentBootsMismatch(
        PoolStatusSnapshot status,
        string pipeName,
        int? requestedMaxConcurrentBoots,
        TextWriter errWriter)
    {
        if (requestedMaxConcurrentBoots is not int requested || status.MaxConcurrentBoots == requested)
        {
            return;
        }

        errWriter.WriteLine(
            $"[RevitWorkerPool] Warning: supervisor PID={status.SupervisorPid} on pipe '{pipeName}' is already running with " +
            $"maxConcurrentBoots={status.MaxConcurrentBoots} (requested maxConcurrentBoots={requested}); proceeding with active supervisor boot cap {status.MaxConcurrentBoots}.");
    }

    private static void ThrowIfShimModeMismatch(
        PoolStatusSnapshot status,
        string pipeName,
        bool expectedShim)
    {
        if (status.ShimEnabled == expectedShim)
        {
            return;
        }

        string activeMode = status.ShimEnabled ? "shimmed" : "--no-shim";
        string requestedMode = expectedShim ? "shimmed" : "--no-shim";
        throw new CleanShimLaunchException(
            $"Worker Pool supervisor PID={status.SupervisorPid} on pipe '{pipeName}' has " +
            $"shimEnabled={status.ShimEnabled.ToString().ToLowerInvariant()} ({activeMode}), " +
            $"which does not match requested expectedShim={expectedShim.ToString().ToLowerInvariant()} ({requestedMode}). " +
            $"Wait for it to drain via: RevitWorkerPool drain --when-idle --pipe-name \"{pipeName}\", or run with --no-pool --allow-visible-revit.");
    }

    private static async Task<int> ExecuteStatusCommandAsync(
        string[] args,
        bool wantsJson,
        TextWriter outWriter,
        TextWriter errWriter)
    {
        if (!TryParsePipeControlArguments(args, "status", out PipeControlCliOptions? options, out string? parseError))
        {
            EmitCliError(parseError!, wantsJson, outWriter, errWriter, () => new { success = false, exitCode = 2, error = parseError });
            return 2;
        }

        using var cancelScope = new CancelKeyPressScope();
        CancellationToken cancellationToken = cancelScope.Token;

        try
        {
            SupervisorIpcResponse? ping = await SupervisorIpcClient.TryPingAsync(
                options!.PipeName,
                TimeSpan.FromMilliseconds(500),
                cancellationToken).ConfigureAwait(false);

            PoolStatusSnapshot snapshot;
            if (ping is null)
            {
                snapshot = new PoolStatusSnapshot
                {
                    Running = false,
                    SupervisorPid = 0,
                    PipeName = options.PipeName,
                    ShimEnabled = false,
                    Draining = false,
                    Booting = 0,
                    ReadyStandby = 0,
                    Active = 0,
                    TotalResident = 0,
                    ActiveCap = SupervisorOptions.DefaultMaxActiveWorkers,
                    QueuedRuns = 0,
                    LastActivityUtc = DateTimeOffset.MinValue
                };
            }
            else
            {
                SupervisorIpcResponse response = await SupervisorIpcClient.SendAsync(
                    options.PipeName,
                    new SupervisorIpcRequest { Command = SupervisorIpcCommands.Status },
                    TimeSpan.FromSeconds(5),
                    cancellationToken).ConfigureAwait(false);

                snapshot = response.Status ?? new PoolStatusSnapshot
                {
                    Running = false,
                    PipeName = options.PipeName,
                    ActiveCap = SupervisorOptions.DefaultMaxActiveWorkers
                };
            }

            if (options.JsonOutput)
            {
                outWriter.WriteLine(JsonConvert.SerializeObject(snapshot, Formatting.None));
            }
            else if (!snapshot.Running)
            {
                outWriter.WriteLine(
                    $"[RevitWorkerPool] Supervisor not running (pipe='{snapshot.PipeName}', " +
                    $"booting=0, readyStandby=0, active=0, totalResident=0, activeCap={snapshot.ActiveCap}).");
            }
            else
            {
                string drainState = snapshot.Draining
                    ? ", state=Draining"
                    : (snapshot.DrainingWhenIdle ? ", state=DrainingWhenIdle" : string.Empty);
                outWriter.WriteLine(
                    $"[RevitWorkerPool] Supervisor PID={snapshot.SupervisorPid} pipe='{snapshot.PipeName}': " +
                    $"booting={snapshot.Booting}, readyStandby={snapshot.ReadyStandby}, active={snapshot.Active}, " +
                    $"totalResident={snapshot.TotalResident}/{snapshot.ActiveCap}, queued={snapshot.QueuedRuns}, " +
                    $"activeRuns={snapshot.ActiveRuns}, activeWarmCalls={snapshot.ActiveWarmCalls}{drainState}, " +
                    $"lastActivityUtc={snapshot.LastActivityUtc:O}");
                foreach ((int ver, VersionWorkerStatus vs) in snapshot.Versions)
                {
                    outWriter.WriteLine(
                        $"  Revit {ver}: target={vs.StandbyTarget}, booting={vs.Booting}, " +
                        $"readyStandby={vs.ReadyStandby}, active={vs.Active}, totalResident={vs.TotalResident}");
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            EmitCliError(ex.Message, options!.JsonOutput, outWriter, errWriter, () => new { success = false, exitCode = 2, error = ex.Message });
            return 2;
        }
    }

    private static async Task<int> ExecuteScaleCommandAsync(
        string[] args,
        bool wantsJson,
        TextWriter outWriter,
        TextWriter errWriter)
    {
        if (!TryParseScaleArguments(args, out ScaleCliOptions? options, out string? parseError))
        {
            EmitCliError(parseError!, wantsJson, outWriter, errWriter, () => new ScaleResult
            {
                Success = false,
                ExitCode = 2,
                Error = parseError
            });
            return 2;
        }

        using var cancelScope = new CancelKeyPressScope();
        CancellationToken cancellationToken = cancelScope.Token;

        try
        {
            SupervisorIpcResponse? ping = await SupervisorIpcClient.TryPingAsync(
                options!.PipeName,
                TimeSpan.FromMilliseconds(500),
                cancellationToken).ConfigureAwait(false);

            if (ping is null)
            {
                string notRunningErr =
                    $"Worker pool supervisor is not running on pipe '{options.PipeName}'. Start it via 'warm' or 'run' before calling 'scale'.";
                EmitCliError(notRunningErr, options.JsonOutput, outWriter, errWriter, () => new ScaleResult
                {
                    Success = false,
                    ExitCode = 2,
                    Error = notRunningErr
                });
                return 2;
            }

            SupervisorIpcResponse response = await SupervisorIpcClient.SetMaxWorkersAsync(
                options.PipeName,
                options.MaxWorkers,
                TimeSpan.FromSeconds(5),
                cancellationToken).ConfigureAwait(false);

            ScaleResult scaleResult = response.ScaleResult ?? new ScaleResult
            {
                Success = response.Success,
                ExitCode = response.ExitCode,
                PreviousCap = ping.Status?.ActiveCap ?? 0,
                ActiveCap = response.Status?.ActiveCap ?? 0,
                Error = response.Error,
                Status = response.Status
            };

            if (options.JsonOutput)
            {
                outWriter.WriteLine(JsonConvert.SerializeObject(scaleResult, Formatting.None));
            }
            else if (scaleResult.Success)
            {
                PoolStatusSnapshot? st = scaleResult.Status;
                outWriter.WriteLine(
                    $"[RevitWorkerPool] Scaled supervisor PID={st?.SupervisorPid ?? 0} pipe='{options.PipeName}': " +
                    $"activeCap {scaleResult.PreviousCap} -> {scaleResult.ActiveCap} " +
                    $"(active={st?.Active ?? 0}, booting={st?.Booting ?? 0}, readyStandby={st?.ReadyStandby ?? 0}, " +
                    $"totalResident={st?.TotalResident ?? 0}, ramAdmissionAllowed={st?.RamAdmissionAllowed ?? false}, " +
                    $"bootThrottled={st?.BootThrottled ?? false}).");
            }
            else
            {
                errWriter.WriteLine($"[RevitWorkerPool] Scale failed: {scaleResult.Error}");
            }

            return scaleResult.ExitCode;
        }
        catch (Exception ex)
        {
            EmitCliError(ex.Message, options!.JsonOutput, outWriter, errWriter, () => new ScaleResult
            {
                Success = false,
                ExitCode = 2,
                Error = ex.Message
            });
            return 2;
        }
    }

    private static async Task<int> ExecuteHeartbeatCommandAsync(
        string[] args,
        bool wantsJson,
        TextWriter outWriter,
        TextWriter errWriter)
    {
        if (!TryParseHeartbeatArguments(args, out HeartbeatCliOptions? options, out string? parseError))
        {
            EmitCliError(parseError!, wantsJson, outWriter, errWriter, () => new HeartbeatResult
            {
                Success = false,
                ExitCode = 2,
                Error = parseError
            });
            return 2;
        }

        using var cancelScope = new CancelKeyPressScope();
        CancellationToken cancellationToken = cancelScope.Token;

        try
        {
            SupervisorIpcResponse? ping = await SupervisorIpcClient.TryPingAsync(
                options!.PipeName,
                TimeSpan.FromMilliseconds(500),
                cancellationToken).ConfigureAwait(false);

            if (ping is null)
            {
                string notRunningErr =
                    $"Worker pool supervisor is not running on pipe '{options.PipeName}'. Start it via 'warm' or 'run' before calling 'heartbeat'.";
                EmitCliError(notRunningErr, options.JsonOutput, outWriter, errWriter, () => new HeartbeatResult
                {
                    Success = false,
                    ExitCode = 2,
                    RunId = options.RunId,
                    Error = notRunningErr
                });
                return 2;
            }

            SupervisorIpcResponse response = await SupervisorIpcClient.SetHeartbeatSecondsAsync(
                options.PipeName,
                options.Seconds,
                options.RunId,
                TimeSpan.FromSeconds(5),
                cancellationToken).ConfigureAwait(false);

            HeartbeatResult hbResult = response.HeartbeatResult ?? new HeartbeatResult
            {
                Success = response.Success,
                ExitCode = response.ExitCode,
                HeartbeatSeconds = options.Seconds,
                RunId = options.RunId,
                Error = response.Error,
                Status = response.Status
            };

            if (options.JsonOutput)
            {
                outWriter.WriteLine(JsonConvert.SerializeObject(hbResult, Formatting.None));
            }
            else if (hbResult.Success)
            {
                string targetLabel = string.IsNullOrWhiteSpace(hbResult.RunId)
                    ? "supervisor default"
                    : $"run '{hbResult.RunId}'";
                outWriter.WriteLine(
                    $"[RevitWorkerPool] Updated heartbeat ({targetLabel}) on pipe '{options.PipeName}': " +
                    $"{hbResult.PreviousHeartbeatSeconds}s -> {hbResult.HeartbeatSeconds}s " +
                    $"(updatedRuns={hbResult.UpdatedRuns}).");
            }
            else
            {
                errWriter.WriteLine($"[RevitWorkerPool] Heartbeat update failed: {hbResult.Error}");
            }

            return hbResult.ExitCode;
        }
        catch (Exception ex)
        {
            EmitCliError(ex.Message, options!.JsonOutput, outWriter, errWriter, () => new HeartbeatResult
            {
                Success = false,
                ExitCode = 2,
                RunId = options.RunId,
                Error = ex.Message
            });
            return 2;
        }
    }

    private static async Task<int> ExecuteDrainCommandAsync(
        string[] args,
        bool wantsJson,
        TextWriter outWriter,
        TextWriter errWriter)
    {
        if (!TryParsePipeControlArguments(args, "drain", out PipeControlCliOptions? options, out string? parseError))
        {
            EmitCliError(parseError!, wantsJson, outWriter, errWriter, () => new DrainResult
            {
                Success = false,
                ExitCode = 2,
                Error = parseError
            });
            return 2;
        }

        using var cancelScope = new CancelKeyPressScope();
        CancellationToken cancellationToken = cancelScope.Token;

        try
        {
            SupervisorIpcResponse? ping = await SupervisorIpcClient.TryPingAsync(
                options!.PipeName,
                TimeSpan.FromMilliseconds(500),
                cancellationToken).ConfigureAwait(false);

            DrainResult drainResult;
            if (ping is null)
            {
                drainResult = new DrainResult
                {
                    Success = true,
                    ExitCode = 0,
                    TerminatedWorkers = 0,
                    Status = new PoolStatusSnapshot
                    {
                        Running = false,
                        PipeName = options.PipeName,
                        ActiveCap = SupervisorOptions.DefaultMaxActiveWorkers
                    }
                };
            }
            else
            {
                SupervisorIpcResponse response = await SupervisorIpcClient.SendAsync(
                    options.PipeName,
                    new SupervisorIpcRequest
                    {
                        Command = SupervisorIpcCommands.Drain,
                        WhenIdle = options.WhenIdle,
                        Force = options.Force
                    },
                    TimeSpan.FromSeconds(5),
                    cancellationToken).ConfigureAwait(false);

                drainResult = response.DrainResult ?? new DrainResult
                {
                    Success = response.Success,
                    ExitCode = response.ExitCode,
                    Error = response.Error,
                    Status = response.Status
                };
            }

            if (options.JsonOutput)
            {
                outWriter.WriteLine(JsonConvert.SerializeObject(drainResult, Formatting.None));
            }
            else if (drainResult.Success)
            {
                outWriter.WriteLine(
                    $"[RevitWorkerPool] Drained supervisor (pipe='{options.PipeName}', " +
                    $"terminatedWorkers={drainResult.TerminatedWorkers}, totalResident=0).");
            }
            else
            {
                errWriter.WriteLine($"[RevitWorkerPool] Drain failed: {drainResult.Error}");
            }

            return drainResult.ExitCode;
        }
        catch (Exception ex)
        {
            EmitCliError(ex.Message, options!.JsonOutput, outWriter, errWriter, () => new DrainResult
            {
                Success = false,
                ExitCode = 2,
                Error = ex.Message
            });
            return 2;
        }
    }

    internal static bool TryParseRunArguments(
        IReadOnlyList<string> args,
        out OneShotRunOptions? options,
        out string? error,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        options = null;
        error = null;

        int? version = null;
        string? assemblyPath = null;
        string? trxPath = null;
        var filters = new List<string>();
        var categories = new List<string>();
        int? timeoutSeconds = null;
        int? inactivityTimeoutSeconds = null;
        int? bootTimeoutSeconds = null;
        int? shards = null;
        ShardGranularity shardGranularity = ShardGranularity.IsolatedDocMethods;
        int splitThresholdSeconds = DurationWeightedLptSharder.DefaultSplitThresholdSeconds;
        int? cliTelemetryHistoryCap = null;
        string? workerId = null;
        string? projectRoot = null;
        string? cliPipeName = null;
        int idleTtlMinutes = SupervisorIpcConstants.DefaultIdleTtlMinutes;
        int? cliMaxWorkers = null;
        int? cliMaxConcurrentBoots = null;
        int? cliHeartbeatSeconds = null;
        bool noShim = false;
        bool jsonOutput = false;
        bool streamProgress = false;
        bool oneShot = false;
        bool diagnostics = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (TryParseCommonSupervisorOption(
                    args,
                    ref i,
                    ref cliPipeName,
                    ref idleTtlMinutes,
                    ref cliMaxWorkers,
                    ref cliMaxConcurrentBoots,
                    ref cliHeartbeatSeconds,
                    ref noShim,
                    ref projectRoot,
                    ref jsonOutput,
                    ref diagnostics,
                    out bool matchedCommon,
                    out error))
            {
                if (!string.IsNullOrEmpty(error))
                {
                    return false;
                }

                if (matchedCommon)
                {
                    continue;
                }
            }

            switch (arg)
            {
                case "--version":
                    if (!TryParseIntOption(args, ref i, arg, out int parsedVersion, out error))
                        return false;
                    version = parsedVersion;
                    break;

                case "--assembly":
                    if (!TryConsumeValue(args, ref i, arg, out assemblyPath, out error))
                        return false;
                    break;

                case "--trx":
                    if (!TryConsumeValue(args, ref i, arg, out trxPath, out error))
                        return false;
                    break;

                case "--filter":
                    if (!TryConsumeValue(args, ref i, arg, out string? filterVal, out error))
                        return false;
                    if (!string.IsNullOrWhiteSpace(filterVal))
                    {
                        filters.Add(filterVal);
                    }
                    break;

                case "--category":
                    if (!TryConsumeValue(args, ref i, arg, out string? categoryVal, out error))
                        return false;
                    if (!string.IsNullOrWhiteSpace(categoryVal))
                    {
                        categories.Add(categoryVal.Trim());
                    }
                    break;

                case "--timeout-seconds":
                    if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedTimeout, out error))
                        return false;
                    timeoutSeconds = parsedTimeout;
                    break;

                case "--inactivity-timeout-seconds":
                    if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedInactivityTimeout, out error))
                        return false;
                    inactivityTimeoutSeconds = parsedInactivityTimeout;
                    break;

                case "--boot-timeout-seconds":
                    if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedBoot, out error))
                        return false;
                    bootTimeoutSeconds = parsedBoot;
                    break;

                case "--shards":
                    if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedShards, out error))
                        return false;
                    shards = parsedShards;
                    break;

                case "--shard-granularity":
                    if (!TryConsumeValue(args, ref i, arg, out string? rawGranularity, out error))
                        return false;
                    if (!Enum.TryParse(rawGranularity?.Trim(), ignoreCase: true, out ShardGranularity parsedGranularity) ||
                        !Enum.IsDefined(typeof(ShardGranularity), parsedGranularity))
                    {
                        error = $"Invalid --shard-granularity value '{rawGranularity}' (expected IsolatedDocMethods, ThresholdMethods, or FixtureOnly).";
                        return false;
                    }
                    shardGranularity = parsedGranularity;
                    break;

                case "--split-threshold-seconds":
                    if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedThreshold, out error))
                        return false;
                    splitThresholdSeconds = parsedThreshold;
                    break;

                case "--telemetry-history-cap":
                    if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedHistoryCap, out error))
                        return false;
                    cliTelemetryHistoryCap = parsedHistoryCap;
                    break;

                case "--worker-id":
                    if (!TryConsumeValue(args, ref i, arg, out workerId, out error))
                        return false;
                    break;

                case "--one-shot":
                    oneShot = true;
                    break;

                case "--stream-progress":
                    streamProgress = true;
                    break;

                default:
                    error = $"Unknown option '{arg}'.";
                    return false;
            }
        }

        if (!TryResolveMaxWorkers(cliMaxWorkers, getEnvironmentVariable, out int? resolvedMaxWorkers, out error))
        {
            return false;
        }

        if (!TryResolveMaxConcurrentBoots(cliMaxConcurrentBoots, getEnvironmentVariable, out int? resolvedMaxConcurrentBoots, out error))
        {
            return false;
        }

        if (!TryResolveTelemetryHistoryCap(cliTelemetryHistoryCap, getEnvironmentVariable, out int? resolvedTelemetryHistoryCap, out error))
        {
            return false;
        }

        string pipeName = ResolvePipeName(cliPipeName, getEnvironmentVariable);

        if (version is null)
        {
            error = "--version <Year> is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(assemblyPath))
        {
            error = "--assembly <DllPath> is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(trxPath))
        {
            error = "--trx <TrxPath> is required.";
            return false;
        }

        TimeSpan executionTimeout = timeoutSeconds.HasValue
            ? TimeSpan.FromSeconds(timeoutSeconds.Value)
            : OneShotRunOptions.DefaultExecutionTimeout;
        TimeSpan inactivityTimeout = inactivityTimeoutSeconds.HasValue
            ? TimeSpan.FromSeconds(inactivityTimeoutSeconds.Value)
            : OneShotRunOptions.DefaultInactivityTimeout;
        TimeSpan bootTimeout = bootTimeoutSeconds.HasValue
            ? TimeSpan.FromSeconds(bootTimeoutSeconds.Value)
            : OneShotRunOptions.DefaultBootTimeout;

        options = new OneShotRunOptions
        {
            RevitVersion = version.Value,
            AssemblyPath = assemblyPath,
            TrxPath = trxPath,
            Filters = filters,
            Category = categories.Count > 0 ? categories[0] : null,
            Categories = categories,
            BootTimeout = bootTimeout,
            InactivityTimeout = inactivityTimeout,
            ExecutionTimeout = executionTimeout,
            WorkerId = workerId,
            ProjectRoot = projectRoot,
            Shards = shards,
            PipeName = pipeName,
            IdleTtlMinutes = idleTtlMinutes,
            MaxWorkers = resolvedMaxWorkers,
            ExplicitMaxWorkers = cliMaxWorkers,
            MaxConcurrentBoots = resolvedMaxConcurrentBoots,
            ExplicitMaxConcurrentBoots = cliMaxConcurrentBoots,
            NoShim = noShim,
            JsonOutput = jsonOutput,
            StreamProgress = streamProgress,
            HeartbeatSeconds = cliHeartbeatSeconds,
            OneShot = oneShot,
            Diagnostics = diagnostics,
            ShardGranularity = shardGranularity,
            SplitThresholdSeconds = splitThresholdSeconds,
            TelemetryHistoryCap = resolvedTelemetryHistoryCap
        };

        return true;
    }

    internal static bool TryParseWarmArguments(
        IReadOnlyList<string> args,
        out WarmCliOptions? options,
        out string? error,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        options = null;
        error = null;

        int? version = null;
        int count = SupervisorOptions.DefaultWarmWorkerCount;
        double bootTimeoutSeconds = 120;
        string? cliPipeName = null;
        int idleTtlMinutes = SupervisorIpcConstants.DefaultIdleTtlMinutes;
        int? cliMaxWorkers = null;
        int? cliMaxConcurrentBoots = null;
        int? cliHeartbeatSeconds = null;
        string? projectRoot = null;
        bool noShim = false;
        bool jsonOutput = false;
        bool diagnostics = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (TryParseCommonSupervisorOption(
                    args,
                    ref i,
                    ref cliPipeName,
                    ref idleTtlMinutes,
                    ref cliMaxWorkers,
                    ref cliMaxConcurrentBoots,
                    ref cliHeartbeatSeconds,
                    ref noShim,
                    ref projectRoot,
                    ref jsonOutput,
                    ref diagnostics,
                    out bool matchedCommon,
                    out error))
            {
                if (!string.IsNullOrEmpty(error))
                {
                    return false;
                }

                if (matchedCommon)
                {
                    continue;
                }
            }

            switch (arg)
            {
                case "--version":
                    if (!TryParseIntOption(args, ref i, arg, out int parsedVersion, out error))
                        return false;
                    version = parsedVersion;
                    break;

                case "--count":
                    if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedCount, out error))
                        return false;
                    count = parsedCount;
                    break;

                case "--boot-timeout-seconds":
                    if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedBoot, out error))
                        return false;
                    bootTimeoutSeconds = parsedBoot;
                    break;

                default:
                    error = $"Unknown option '{arg}' for warm command.";
                    return false;
            }
        }

        if (!TryResolveMaxWorkers(cliMaxWorkers, getEnvironmentVariable, out int? resolvedMaxWorkers, out error))
        {
            return false;
        }

        if (!TryResolveMaxConcurrentBoots(cliMaxConcurrentBoots, getEnvironmentVariable, out int? resolvedMaxConcurrentBoots, out error))
        {
            return false;
        }

        string pipeName = ResolvePipeName(cliPipeName, getEnvironmentVariable);

        options = new WarmCliOptions(
            version,
            count,
            bootTimeoutSeconds,
            pipeName,
            idleTtlMinutes,
            noShim,
            projectRoot,
            jsonOutput,
            diagnostics,
            resolvedMaxWorkers,
            cliMaxWorkers,
            resolvedMaxConcurrentBoots,
            cliMaxConcurrentBoots,
            cliHeartbeatSeconds);
        return true;
    }

    internal static bool TryParseSupervisorArguments(
        IReadOnlyList<string> args,
        out SupervisorCliOptions? options,
        out string? error,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        options = null;
        error = null;

        string? cliPipeName = null;
        int idleTtlMinutes = SupervisorIpcConstants.DefaultIdleTtlMinutes;
        int? cliMaxWorkers = null;
        int? cliMaxConcurrentBoots = null;
        int? cliHeartbeatSeconds = null;
        int? cliTelemetryHistoryCap = null;
        string? projectRoot = null;
        bool noShim = false;
        bool jsonOutput = false;
        bool diagnostics = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (TryParseCommonSupervisorOption(
                    args,
                    ref i,
                    ref cliPipeName,
                    ref idleTtlMinutes,
                    ref cliMaxWorkers,
                    ref cliMaxConcurrentBoots,
                    ref cliHeartbeatSeconds,
                    ref noShim,
                    ref projectRoot,
                    ref jsonOutput,
                    ref diagnostics,
                    out bool matchedCommon,
                    out error))
            {
                if (!string.IsNullOrEmpty(error))
                {
                    return false;
                }

                if (matchedCommon)
                {
                    continue;
                }
            }

            if (arg == "--telemetry-history-cap")
            {
                if (!TryParsePositiveIntOption(args, ref i, arg, out int parsedCap, out error))
                {
                    return false;
                }

                cliTelemetryHistoryCap = parsedCap;
                continue;
            }

            error = $"Unknown option '{arg}' for --supervisor.";
            return false;
        }

        if (!TryResolveMaxWorkers(cliMaxWorkers, getEnvironmentVariable, out int? resolvedMaxWorkers, out error))
        {
            return false;
        }

        if (!TryResolveMaxConcurrentBoots(cliMaxConcurrentBoots, getEnvironmentVariable, out int? resolvedMaxConcurrentBoots, out error))
        {
            return false;
        }

        if (!TryResolveTelemetryHistoryCap(cliTelemetryHistoryCap, getEnvironmentVariable, out int? resolvedTelemetryHistoryCap, out error))
        {
            return false;
        }

        string pipeName = ResolvePipeName(cliPipeName, getEnvironmentVariable);

        options = new SupervisorCliOptions(
            pipeName,
            idleTtlMinutes,
            noShim,
            projectRoot,
            diagnostics,
            resolvedMaxWorkers,
            resolvedMaxConcurrentBoots,
            resolvedTelemetryHistoryCap,
            cliHeartbeatSeconds);
        return true;
    }

    internal static bool TryParseScaleArguments(
        IReadOnlyList<string> args,
        out ScaleCliOptions? options,
        out string? error,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        options = null;
        error = null;

        int? cliMaxWorkers = null;
        string? cliPipeName = null;
        bool jsonOutput = false;
        bool diagnostics = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--max-workers":
                    if (!TryParseIntOption(args, ref i, arg, out int parsedMaxWorkers, out error))
                        return false;
                    if (parsedMaxWorkers < SupervisorOptions.MinMaxActiveWorkers ||
                        parsedMaxWorkers > SupervisorOptions.MaxMaxActiveWorkers)
                    {
                        error = $"--max-workers must be between {SupervisorOptions.MinMaxActiveWorkers} and {SupervisorOptions.MaxMaxActiveWorkers} (got {parsedMaxWorkers}).";
                        return false;
                    }
                    cliMaxWorkers = parsedMaxWorkers;
                    break;

                case "--pipe-name":
                    if (!TryConsumeValue(args, ref i, arg, out string? parsedPipe, out error))
                        return false;
                    if (string.IsNullOrWhiteSpace(parsedPipe))
                    {
                        error = "--pipe-name must not be empty.";
                        return false;
                    }
                    cliPipeName = parsedPipe.Trim();
                    break;

                case "--json":
                    jsonOutput = true;
                    break;

                case "--diagnostics":
                    diagnostics = true;
                    break;

                default:
                    error = $"Unknown option '{arg}' for scale command.";
                    return false;
            }
        }

        if (cliMaxWorkers is not int maxWorkers)
        {
            error = $"--max-workers <{SupervisorOptions.MinMaxActiveWorkers}-{SupervisorOptions.MaxMaxActiveWorkers}> is required for scale command.";
            return false;
        }

        string pipeName = ResolvePipeName(cliPipeName, getEnvironmentVariable);
        options = new ScaleCliOptions(maxWorkers, pipeName, jsonOutput, diagnostics);
        return true;
    }

    internal static bool TryParseHeartbeatArguments(
        IReadOnlyList<string> args,
        out HeartbeatCliOptions? options,
        out string? error,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        options = null;
        error = null;

        int? cliSeconds = null;
        string? runId = null;
        string? cliPipeName = null;
        bool jsonOutput = false;
        bool diagnostics = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--seconds":
                    if (!TryParseIntOption(args, ref i, arg, out int parsedSeconds, out error))
                        return false;
                    if (parsedSeconds < SupervisorOptions.MinHeartbeatSeconds ||
                        parsedSeconds > SupervisorOptions.MaxHeartbeatSeconds)
                    {
                        error = $"--seconds must be between {SupervisorOptions.MinHeartbeatSeconds} and {SupervisorOptions.MaxHeartbeatSeconds} (got {parsedSeconds}).";
                        return false;
                    }
                    cliSeconds = parsedSeconds;
                    break;

                case "--run-id":
                    if (!TryConsumeValue(args, ref i, arg, out string? parsedRunId, out error))
                        return false;
                    if (string.IsNullOrWhiteSpace(parsedRunId))
                    {
                        error = "--run-id must not be empty.";
                        return false;
                    }
                    runId = parsedRunId.Trim();
                    break;

                case "--pipe-name":
                    if (!TryConsumeValue(args, ref i, arg, out string? parsedPipe, out error))
                        return false;
                    if (string.IsNullOrWhiteSpace(parsedPipe))
                    {
                        error = "--pipe-name must not be empty.";
                        return false;
                    }
                    cliPipeName = parsedPipe.Trim();
                    break;

                case "--json":
                    jsonOutput = true;
                    break;

                case "--diagnostics":
                    diagnostics = true;
                    break;

                default:
                    error = $"Unknown option '{arg}' for heartbeat command.";
                    return false;
            }
        }

        if (cliSeconds is not int seconds)
        {
            error = $"--seconds <{SupervisorOptions.MinHeartbeatSeconds}-{SupervisorOptions.MaxHeartbeatSeconds}> is required for heartbeat command.";
            return false;
        }

        string pipeName = ResolvePipeName(cliPipeName, getEnvironmentVariable);
        options = new HeartbeatCliOptions(seconds, runId, pipeName, jsonOutput, diagnostics);
        return true;
    }

    internal static bool TryParsePipeControlArguments(
        IReadOnlyList<string> args,
        string commandName,
        out PipeControlCliOptions? options,
        out string? error,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        options = null;
        error = null;

        string? cliPipeName = null;
        bool jsonOutput = false;
        bool diagnostics = false;
        bool whenIdle = false;
        bool force = false;
        bool isDrain = string.Equals(commandName, "drain", StringComparison.OrdinalIgnoreCase);

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--pipe-name":
                    if (!TryConsumeValue(args, ref i, arg, out string? parsedPipe, out error))
                        return false;
                    if (string.IsNullOrWhiteSpace(parsedPipe))
                    {
                        error = "--pipe-name must not be empty.";
                        return false;
                    }
                    cliPipeName = parsedPipe.Trim();
                    break;

                case "--json":
                    jsonOutput = true;
                    break;

                case "--diagnostics":
                    diagnostics = true;
                    break;

                case "--when-idle" when isDrain:
                    whenIdle = true;
                    break;

                case "--force" when isDrain:
                    force = true;
                    break;

                default:
                    error = $"Unknown option '{arg}' for {commandName} command.";
                    return false;
            }
        }

        if (whenIdle && force)
        {
            error = "--when-idle and --force cannot be combined.";
            return false;
        }

        string pipeName = ResolvePipeName(cliPipeName, getEnvironmentVariable);
        options = new PipeControlCliOptions(pipeName, jsonOutput, diagnostics, whenIdle, force);
        return true;
    }

    private static bool TryParseCommonSupervisorOption(
        IReadOnlyList<string> args,
        ref int index,
        ref string? pipeName,
        ref int idleTtlMinutes,
        ref int? maxWorkers,
        ref int? maxConcurrentBoots,
        ref int? heartbeatSeconds,
        ref bool noShim,
        ref string? projectRoot,
        ref bool jsonOutput,
        ref bool diagnostics,
        out bool matched,
        out string? error)
    {
        error = null;
        string arg = args[index];

        switch (arg)
        {
            case "--pipe-name":
                matched = true;
                if (!TryConsumeValue(args, ref index, arg, out string? parsedPipe, out error))
                    return false;
                if (string.IsNullOrWhiteSpace(parsedPipe))
                {
                    error = "--pipe-name must not be empty.";
                    return false;
                }
                pipeName = parsedPipe.Trim();
                return true;

            case "--idle-ttl-minutes":
                matched = true;
                if (!TryParseIntOption(args, ref index, arg, out int ttlMinutes, out error))
                    return false;
                if (ttlMinutes < SupervisorIpcConstants.MinIdleTtlMinutes ||
                    ttlMinutes > SupervisorIpcConstants.MaxIdleTtlMinutes)
                {
                    error = $"--idle-ttl-minutes must be between {SupervisorIpcConstants.MinIdleTtlMinutes} and {SupervisorIpcConstants.MaxIdleTtlMinutes} (got {ttlMinutes}).";
                    return false;
                }
                idleTtlMinutes = ttlMinutes;
                return true;

            case "--max-workers":
                matched = true;
                if (!TryParseIntOption(args, ref index, arg, out int parsedMaxWorkers, out error))
                    return false;
                if (parsedMaxWorkers < SupervisorOptions.MinMaxActiveWorkers ||
                    parsedMaxWorkers > SupervisorOptions.MaxMaxActiveWorkers)
                {
                    error = $"--max-workers must be between {SupervisorOptions.MinMaxActiveWorkers} and {SupervisorOptions.MaxMaxActiveWorkers} (got {parsedMaxWorkers}).";
                    return false;
                }
                maxWorkers = parsedMaxWorkers;
                return true;

            case "--max-concurrent-boots":
                matched = true;
                if (!TryParseIntOption(args, ref index, arg, out int parsedMaxConcurrentBoots, out error))
                    return false;
                if (parsedMaxConcurrentBoots < SupervisorOptions.MinMaxConcurrentBoots ||
                    parsedMaxConcurrentBoots > SupervisorOptions.MaxMaxConcurrentBoots)
                {
                    error = $"--max-concurrent-boots must be between {SupervisorOptions.MinMaxConcurrentBoots} and {SupervisorOptions.MaxMaxConcurrentBoots} (got {parsedMaxConcurrentBoots}).";
                    return false;
                }
                maxConcurrentBoots = parsedMaxConcurrentBoots;
                return true;

            case "--heartbeat-seconds":
                matched = true;
                if (!TryParseIntOption(args, ref index, arg, out int parsedHeartbeatSeconds, out error))
                    return false;
                if (parsedHeartbeatSeconds < SupervisorOptions.MinHeartbeatSeconds ||
                    parsedHeartbeatSeconds > SupervisorOptions.MaxHeartbeatSeconds)
                {
                    error = $"--heartbeat-seconds must be between {SupervisorOptions.MinHeartbeatSeconds} and {SupervisorOptions.MaxHeartbeatSeconds} (got {parsedHeartbeatSeconds}).";
                    return false;
                }
                heartbeatSeconds = parsedHeartbeatSeconds;
                return true;

            case "--no-shim":
                matched = true;
                noShim = true;
                return true;

            case "--project-root":
                matched = true;
                return TryConsumeValue(args, ref index, arg, out projectRoot, out error);

            case "--json":
                matched = true;
                jsonOutput = true;
                return true;

            case "--diagnostics":
                matched = true;
                diagnostics = true;
                return true;

            default:
                matched = false;
                return false;
        }
    }

    private static string ResolvePipeName(
        string? cliPipeName,
        Func<string, string?>? getEnvironmentVariable)
    {
        if (!string.IsNullOrWhiteSpace(cliPipeName))
        {
            return cliPipeName.Trim();
        }

        Func<string, string?> envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? rawEnv = envLookup("SYNTHETIC_WORKER_POOL_PIPE_NAME");
        return string.IsNullOrWhiteSpace(rawEnv)
            ? SupervisorIpcConstants.DefaultPipeName
            : rawEnv.Trim();
    }

    private static bool TryResolveMaxWorkers(
        int? cliMaxWorkers,
        Func<string, string?>? getEnvironmentVariable,
        out int? resolvedMaxWorkers,
        out string? error)
    {
        error = null;
        if (cliMaxWorkers.HasValue)
        {
            if (cliMaxWorkers.Value < SupervisorOptions.MinMaxActiveWorkers ||
                cliMaxWorkers.Value > SupervisorOptions.MaxMaxActiveWorkers)
            {
                resolvedMaxWorkers = null;
                error = $"--max-workers must be between {SupervisorOptions.MinMaxActiveWorkers} and {SupervisorOptions.MaxMaxActiveWorkers} (got {cliMaxWorkers.Value}).";
                return false;
            }

            resolvedMaxWorkers = cliMaxWorkers.Value;
            return true;
        }

        Func<string, string?> envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? rawEnv = envLookup("SYNTHETIC_WORKER_POOL_MAX_WORKERS");
        if (string.IsNullOrWhiteSpace(rawEnv))
        {
            resolvedMaxWorkers = null;
            return true;
        }

        if (!int.TryParse(rawEnv.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int envValue))
        {
            resolvedMaxWorkers = null;
            error = $"Invalid SYNTHETIC_WORKER_POOL_MAX_WORKERS value '{rawEnv}' (must be between {SupervisorOptions.MinMaxActiveWorkers} and {SupervisorOptions.MaxMaxActiveWorkers}).";
            return false;
        }

        if (envValue < SupervisorOptions.MinMaxActiveWorkers ||
            envValue > SupervisorOptions.MaxMaxActiveWorkers)
        {
            resolvedMaxWorkers = null;
            error = $"SYNTHETIC_WORKER_POOL_MAX_WORKERS must be between {SupervisorOptions.MinMaxActiveWorkers} and {SupervisorOptions.MaxMaxActiveWorkers} (got {envValue}).";
            return false;
        }

        resolvedMaxWorkers = envValue;
        return true;
    }

    private static bool TryResolveMaxConcurrentBoots(
        int? cliMaxConcurrentBoots,
        Func<string, string?>? getEnvironmentVariable,
        out int? resolvedMaxConcurrentBoots,
        out string? error)
    {
        error = null;
        if (cliMaxConcurrentBoots.HasValue)
        {
            if (cliMaxConcurrentBoots.Value < SupervisorOptions.MinMaxConcurrentBoots ||
                cliMaxConcurrentBoots.Value > SupervisorOptions.MaxMaxConcurrentBoots)
            {
                resolvedMaxConcurrentBoots = null;
                error = $"--max-concurrent-boots must be between {SupervisorOptions.MinMaxConcurrentBoots} and {SupervisorOptions.MaxMaxConcurrentBoots} (got {cliMaxConcurrentBoots.Value}).";
                return false;
            }

            resolvedMaxConcurrentBoots = cliMaxConcurrentBoots.Value;
            return true;
        }

        Func<string, string?> envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? rawEnv = envLookup("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS");
        if (string.IsNullOrWhiteSpace(rawEnv))
        {
            resolvedMaxConcurrentBoots = null;
            return true;
        }

        if (!int.TryParse(rawEnv.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int envValue))
        {
            resolvedMaxConcurrentBoots = null;
            error = $"Invalid SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS value '{rawEnv}' (must be between {SupervisorOptions.MinMaxConcurrentBoots} and {SupervisorOptions.MaxMaxConcurrentBoots}).";
            return false;
        }

        if (envValue < SupervisorOptions.MinMaxConcurrentBoots ||
            envValue > SupervisorOptions.MaxMaxConcurrentBoots)
        {
            resolvedMaxConcurrentBoots = null;
            error = $"SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS must be between {SupervisorOptions.MinMaxConcurrentBoots} and {SupervisorOptions.MaxMaxConcurrentBoots} (got {envValue}).";
            return false;
        }

        resolvedMaxConcurrentBoots = envValue;
        return true;
    }

    private static bool TryResolveTelemetryHistoryCap(
        int? cliTelemetryHistoryCap,
        Func<string, string?>? getEnvironmentVariable,
        out int? resolvedTelemetryHistoryCap,
        out string? error)
    {
        error = null;
        if (cliTelemetryHistoryCap.HasValue)
        {
            if (cliTelemetryHistoryCap.Value < SupervisorOptions.MinTelemetryHistoryCap)
            {
                resolvedTelemetryHistoryCap = null;
                error = $"--telemetry-history-cap must be >= {SupervisorOptions.MinTelemetryHistoryCap} (got {cliTelemetryHistoryCap.Value}).";
                return false;
            }

            resolvedTelemetryHistoryCap = cliTelemetryHistoryCap.Value;
            return true;
        }

        Func<string, string?> envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? rawEnv = envLookup("SYNTHETIC_WORKER_POOL_TELEMETRY_HISTORY_CAP");
        if (string.IsNullOrWhiteSpace(rawEnv))
        {
            resolvedTelemetryHistoryCap = null;
            return true;
        }

        if (!int.TryParse(rawEnv.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int envValue))
        {
            resolvedTelemetryHistoryCap = null;
            error = $"Invalid SYNTHETIC_WORKER_POOL_TELEMETRY_HISTORY_CAP value '{rawEnv}' (must be >= {SupervisorOptions.MinTelemetryHistoryCap}).";
            return false;
        }

        if (envValue < SupervisorOptions.MinTelemetryHistoryCap)
        {
            resolvedTelemetryHistoryCap = null;
            error = $"SYNTHETIC_WORKER_POOL_TELEMETRY_HISTORY_CAP must be >= {SupervisorOptions.MinTelemetryHistoryCap} (got {envValue}).";
            return false;
        }

        resolvedTelemetryHistoryCap = envValue;
        return true;
    }

    private static bool TryParseIntOption(
        IReadOnlyList<string> args,
        ref int index,
        string optionName,
        out int value,
        out string? error)
    {
        value = 0;
        if (!TryConsumeValue(args, ref index, optionName, out string? raw, out error))
        {
            return false;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            error = $"Invalid {optionName} value '{raw}'.";
            return false;
        }

        return true;
    }

    private static bool TryParsePositiveIntOption(
        IReadOnlyList<string> args,
        ref int index,
        string optionName,
        out int value,
        out string? error)
    {
        if (!TryParseIntOption(args, ref index, optionName, out value, out error))
        {
            return false;
        }

        if (value <= 0)
        {
            error = $"Invalid {optionName} value '{value}' (must be > 0).";
            return false;
        }

        return true;
    }

    private static bool TryConsumeValue(
        IReadOnlyList<string> args,
        ref int index,
        string optionName,
        out string? value,
        out string? error)
    {
        if (index + 1 >= args.Count)
        {
            value = null;
            error = $"Missing value for {optionName}.";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }

    private static void MaybeEmitNoShimBanner(
        bool jsonOutput,
        bool expectedShim,
        int? revitVersion,
        TextWriter errWriter)
    {
        if (jsonOutput || expectedShim)
        {
            return;
        }

        string targetLabel = revitVersion.HasValue ? $"Revit {revitVersion.Value}" : "Revit";
        errWriter.WriteLine(FormatWarningBanner(
            $"UNSHIMMED WORKER POOL MODE — {targetLabel} running without Clean-Launch Shim",
            "Invoked with --no-shim (or SYNTHETIC_CLEAN_SHIM=0); third-party add-ins may load.",
            "Remove --no-shim to restore Clean-Launch Shim isolation."));
    }

    private static void WriteStreamResultEnvelope(
        OneShotRunResult result,
        TextWriter outWriter,
        object? writeLock = null)
    {
        string line = JsonConvert.SerializeObject(
            new ResultStreamEnvelope { RunResult = result },
            Formatting.None);
        if (writeLock is not null)
        {
            lock (writeLock)
            {
                outWriter.WriteLine(line);
                outWriter.Flush();
            }
        }
        else
        {
            outWriter.WriteLine(line);
            outWriter.Flush();
        }
    }

    private static void WriteRunOutput(
        OneShotRunResult result,
        bool jsonOutput,
        bool streamProgress,
        TextWriter outWriter,
        TextWriter errWriter,
        object? streamWriteLock = null)
    {
        if (streamProgress)
        {
            WriteStreamResultEnvelope(result, outWriter, streamWriteLock);
        }
        else if (jsonOutput)
        {
            outWriter.WriteLine(JsonConvert.SerializeObject(result, Formatting.None));
        }
        else if (result.Success)
        {
            outWriter.WriteLine(
                $"[RevitWorkerPool] Revit {result.Version} run completed: " +
                $"Total={result.TotalTests}, Passed={result.PassedTests}, Failed={result.FailedTests}, " +
                $"Skipped={result.SkippedTests}, Shards={result.ShardCount}, WorkerId={string.Join(",", result.WorkerIds)}, TRX='{result.TrxPath}'");
        }
        else if (result.LockedDesktop)
        {
            errWriter.WriteLine(FormatWarningBanner(
                $"LOCKED DESKTOP DETECTED — Revit {result.Version} Worker Pool boot stalled",
                result.Error ?? "Interactive Windows desktop is locked or unavailable.",
                BootTimeoutHelper.LockedDesktopActionHint));
        }
        else
        {
            errWriter.WriteLine(
                $"[RevitWorkerPool] Revit {result.Version} run failed: {result.Error ?? $"{result.FailedTests} test(s) failed"}");
        }
    }

    private static void EmitCliError(
        string errorMessage,
        bool wantsJson,
        TextWriter outWriter,
        TextWriter errWriter,
        Func<object> jsonPayloadFactory)
    {
        if (wantsJson)
        {
            outWriter.WriteLine(JsonConvert.SerializeObject(jsonPayloadFactory(), Formatting.None));
        }
        else
        {
            errWriter.WriteLine($"[error] {errorMessage}");
        }
    }

    private static void PrintUsage(TextWriter? stderr = null)
    {
        TextWriter writer = stderr ?? Console.Error;
        writer.WriteLine("Usage:");
        writer.WriteLine(
            "  RevitWorkerPool warm [--version <Year>] [--count <N>] [--boot-timeout-seconds <Sec>] " +
            "[--max-workers <1-16>] [--max-concurrent-boots <1-16>] [--heartbeat-seconds <0-3600>] [--pipe-name <Name>] [--idle-ttl-minutes <20-30>] [--no-shim] [--project-root <Path>] [--json] [--diagnostics]");
        writer.WriteLine(
            "  RevitWorkerPool run --version <Year> --assembly <DllPath> --trx <TrxPath> " +
            "[--filter <Fragment>] [--category <Name>] [--shards <N>] [--inactivity-timeout-seconds <Sec>] [--timeout-seconds <Sec>] [--boot-timeout-seconds <Sec>] " +
            "[--worker-id <Id>] [--max-workers <1-16>] [--max-concurrent-boots <1-16>] [--heartbeat-seconds <0-3600>] [--telemetry-history-cap <N>] [--project-root <Path>] [--pipe-name <Name>] [--idle-ttl-minutes <20-30>] [--no-shim] [--one-shot] [--stream-progress] [--json] [--diagnostics]");
        writer.WriteLine(
            "  RevitWorkerPool status [--pipe-name <Name>] [--json] [--diagnostics]");
        writer.WriteLine(
            "  RevitWorkerPool scale --max-workers <1-16> [--pipe-name <Name>] [--json] [--diagnostics]");
        writer.WriteLine(
            "  RevitWorkerPool heartbeat --seconds <0-3600> [--run-id <Id>] [--pipe-name <Name>] [--json] [--diagnostics]");
        writer.WriteLine(
            "  RevitWorkerPool drain [--when-idle | --force] [--pipe-name <Name>] [--json] [--diagnostics]");
        writer.WriteLine(
            "  RevitWorkerPool --supervisor [--max-workers <1-16>] [--max-concurrent-boots <1-16>] [--heartbeat-seconds <0-3600>] [--telemetry-history-cap <N>] [--pipe-name <Name>] [--idle-ttl-minutes <20-30>] [--no-shim] [--project-root <Path>] [--diagnostics]");
    }

    internal sealed record WarmCliOptions(
        int? RevitVersion,
        int Count,
        double BootTimeoutSeconds,
        string PipeName,
        int IdleTtlMinutes,
        bool NoShim,
        string? ProjectRoot,
        bool JsonOutput,
        bool Diagnostics,
        int? MaxWorkers = null,
        int? ExplicitMaxWorkers = null,
        int? MaxConcurrentBoots = null,
        int? ExplicitMaxConcurrentBoots = null,
        int? HeartbeatSeconds = null);

    internal sealed record ScaleCliOptions(
        int MaxWorkers,
        string PipeName,
        bool JsonOutput,
        bool Diagnostics);

    internal sealed record HeartbeatCliOptions(
        int Seconds,
        string? RunId,
        string PipeName,
        bool JsonOutput,
        bool Diagnostics);

    internal sealed record SupervisorCliOptions(
        string PipeName,
        int IdleTtlMinutes,
        bool NoShim,
        string? ProjectRoot,
        bool Diagnostics,
        int? MaxWorkers = null,
        int? MaxConcurrentBoots = null,
        int? TelemetryHistoryCap = null,
        int? HeartbeatSeconds = null);

    internal sealed record PipeControlCliOptions(
        string PipeName,
        bool JsonOutput,
        bool Diagnostics,
        bool WhenIdle = false,
        bool Force = false);

    private sealed class CancelKeyPressScope : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly ConsoleCancelEventHandler _handler;

        public CancelKeyPressScope()
        {
            _handler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                try
                {
                    _cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            };
            Console.CancelKeyPress += _handler;
        }

        public CancellationToken Token => _cts.Token;

        public void Dispose()
        {
            Console.CancelKeyPress -= _handler;
            _cts.Dispose();
        }
    }
}
