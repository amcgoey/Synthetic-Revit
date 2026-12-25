using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using RevitWorkerPool.Discovery;
using RevitWorkerPool.Execution;
using RevitWorkerPool.Ipc;
using RevitWorkerPool.Launching;
using RevitWorkerPool.Sharding;
using RevitWorkerPool.Startup;
using RevitWorkerPool.Supervisor;

namespace RevitWorkerPool.Tests;

[TestFixture]
public class ProgramTests
{
    [Test]
    public void TryParseRunArguments_ParsesAllOptionsCorrectly()
    {
        string[] args =
        {
            "--version", "2026",
            "--assembly", @"C:\temp\Synthetic.RevitTests.2026.dll",
            "--trx", @"C:\temp\out.trx",
            "--filter", "BootstrapWorkerIsolationRevitTests",
            "--category", "RevitSmoke",
            "--timeout-seconds", "90",
            "--boot-timeout-seconds", "45",
            "--shards", "3",
            "--worker-id", "w_cli_1",
            "--project-root", @"C:\repo",
            "--pipe-name", "CustomControlPipe",
            "--idle-ttl-minutes", "28",
            "--no-shim",
            "--one-shot",
            "--json",
            "--diagnostics"
        };

        bool ok = Program.TryParseRunArguments(args, out OneShotRunOptions? options, out string? error);

        Assert.That(ok, Is.True, error);
        Assert.That(error, Is.Null);
        Assert.That(options, Is.Not.Null);
        Assert.That(options!.RevitVersion, Is.EqualTo(2026));
        Assert.That(options.AssemblyPath, Is.EqualTo(@"C:\temp\Synthetic.RevitTests.2026.dll"));
        Assert.That(options.TrxPath, Is.EqualTo(@"C:\temp\out.trx"));
        Assert.That(options.Filters, Is.EqualTo(new[] { "BootstrapWorkerIsolationRevitTests" }));
        Assert.That(options.Category, Is.EqualTo("RevitSmoke"));
        Assert.That(options.ExecutionTimeout.TotalSeconds, Is.EqualTo(90));
        Assert.That(options.BootTimeout.TotalSeconds, Is.EqualTo(45));
        Assert.That(options.Shards, Is.EqualTo(3));
        Assert.That(options.WorkerId, Is.EqualTo("w_cli_1"));
        Assert.That(options.ProjectRoot, Is.EqualTo(@"C:\repo"));
        Assert.That(options.PipeName, Is.EqualTo("CustomControlPipe"));
        Assert.That(options.IdleTtlMinutes, Is.EqualTo(28));
        Assert.That(options.NoShim, Is.True);
        Assert.That(options.OneShot, Is.True);
        Assert.That(options.JsonOutput, Is.True);
        Assert.That(options.Diagnostics, Is.True);
    }

    [Test]
    public void TryParseRunArguments_DefaultsToSupervisorMode_AndDefaultPipeTtlAndNoShimFalse()
    {
        string[] args =
        {
            "--version", "2026",
            "--assembly", @"C:\temp\Synthetic.RevitTests.2026.dll",
            "--trx", @"C:\temp\out.trx"
        };

        bool ok = Program.TryParseRunArguments(args, out OneShotRunOptions? options, out string? error);

        Assert.That(ok, Is.True, error);
        Assert.That(options!.OneShot, Is.False);
        Assert.That(options.Shards, Is.Null);
        Assert.That(options.PipeName, Is.EqualTo(SupervisorIpcConstants.DefaultPipeName));
        Assert.That(options.IdleTtlMinutes, Is.EqualTo(SupervisorIpcConstants.DefaultIdleTtlMinutes));
        Assert.That(options.NoShim, Is.False);
    }

    [Test]
    public void TryParseRunArguments_RejectsMissingRequiredOrInvalidOptions()
    {
        Assert.That(
            Program.TryParseRunArguments(new[] { "--assembly", "a.dll", "--trx", "a.trx" }, out _, out string? err1),
            Is.False);
        Assert.That(err1, Does.Contain("--version"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "abc", "--assembly", "a.dll", "--trx", "a.trx" }, out _, out string? err2),
            Is.False);
        Assert.That(err2, Does.Contain("--version"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--trx", "a.trx" }, out _, out string? err3),
            Is.False);
        Assert.That(err3, Does.Contain("--assembly"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll" }, out _, out string? err4),
            Is.False);
        Assert.That(err4, Does.Contain("--trx"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--timeout-seconds", "0" }, out _, out string? err5),
            Is.False);
        Assert.That(err5, Does.Contain("--timeout-seconds"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--category" }, out _, out string? err6),
            Is.False);
        Assert.That(err6, Does.Contain("--category"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--idle-ttl-minutes", "19" }, out _, out string? err7),
            Is.False);
        Assert.That(err7, Does.Contain("--idle-ttl-minutes"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--idle-ttl-minutes", "31" }, out _, out string? err8),
            Is.False);
        Assert.That(err8, Does.Contain("--idle-ttl-minutes"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--shards", "0" }, out _, out string? err9),
            Is.False);
        Assert.That(err9, Does.Contain("--shards"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--shards", "-2" }, out _, out string? err10),
            Is.False);
        Assert.That(err10, Does.Contain("--shards"));

        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--next-version", "2025" }, out _, out string? err11),
            Is.False);
        Assert.That(err11, Does.Contain("Unknown option '--next-version'"));
    }

    [Test]
    public void TryParseWarmArguments_SupportsDefaultsAndExplicitOverrides()
    {
        Assert.That(
            Program.TryParseWarmArguments(Array.Empty<string>(), out Program.WarmCliOptions? defaults, out string? errDefault),
            Is.True,
            errDefault);
        Assert.That(defaults!.RevitVersion, Is.Null);
        Assert.That(defaults.Count, Is.EqualTo(SupervisorOptions.DefaultWarmWorkerCount));
        Assert.That(defaults.PipeName, Is.EqualTo(SupervisorIpcConstants.DefaultPipeName));
        Assert.That(defaults.IdleTtlMinutes, Is.EqualTo(25));

        string[] explicitArgs =
        {
            "--version", "2024",
            "--count", "3",
            "--pipe-name", "WarmPipe",
            "--idle-ttl-minutes", "20",
            "--no-shim",
            "--json",
            "--diagnostics"
        };
        Assert.That(
            Program.TryParseWarmArguments(explicitArgs, out Program.WarmCliOptions? parsed, out string? errExplicit),
            Is.True,
            errExplicit);
        Assert.That(parsed!.RevitVersion, Is.EqualTo(2024));
        Assert.That(parsed.Count, Is.EqualTo(3));
        Assert.That(parsed.PipeName, Is.EqualTo("WarmPipe"));
        Assert.That(parsed.IdleTtlMinutes, Is.EqualTo(20));
        Assert.That(parsed.NoShim, Is.True);
        Assert.That(parsed.JsonOutput, Is.True);
        Assert.That(parsed.Diagnostics, Is.True);

        Assert.That(
            Program.TryParseWarmArguments(new[] { "--count", "0" }, out _, out string? errCount),
            Is.False);
        Assert.That(errCount, Does.Contain("--count"));
    }

    [Test]
    public void TryParseSupervisorAndControlArguments_ParseAndValidate()
    {
        string[] supArgs =
        {
            "--pipe-name", "SupPipe",
            "--idle-ttl-minutes", "30",
            "--no-shim",
            "--project-root", @"C:\repo",
            "--diagnostics"
        };
        Assert.That(
            Program.TryParseSupervisorArguments(supArgs, out Program.SupervisorCliOptions? supOpts, out string? supErr),
            Is.True,
            supErr);
        Assert.That(supOpts!.PipeName, Is.EqualTo("SupPipe"));
        Assert.That(supOpts.IdleTtlMinutes, Is.EqualTo(30));
        Assert.That(supOpts.NoShim, Is.True);
        Assert.That(supOpts.ProjectRoot, Is.EqualTo(@"C:\repo"));
        Assert.That(supOpts.Diagnostics, Is.True);

        Assert.That(
            Program.TryParseSupervisorArguments(new[] { "--idle-ttl-minutes", "10" }, out _, out string? ttlErr),
            Is.False);
        Assert.That(ttlErr, Does.Contain("--idle-ttl-minutes"));

        Assert.That(
            Program.TryParsePipeControlArguments(
                new[] { "--pipe-name", "CtrlPipe", "--json" },
                "status",
                out Program.PipeControlCliOptions? ctrlOpts,
                out string? ctrlErr),
            Is.True,
            ctrlErr);
        Assert.That(ctrlOpts!.PipeName, Is.EqualTo("CtrlPipe"));
        Assert.That(ctrlOpts.JsonOutput, Is.True);
        Assert.That(ctrlOpts.WhenIdle, Is.False);
        Assert.That(ctrlOpts.Force, Is.False);

        Assert.That(
            Program.TryParsePipeControlArguments(
                new[] { "--when-idle", "--pipe-name", "DrainPipe", "--json" },
                "drain",
                out Program.PipeControlCliOptions? whenIdleOpts,
                out string? whenIdleErr),
            Is.True,
            whenIdleErr);
        Assert.That(whenIdleOpts!.WhenIdle, Is.True);
        Assert.That(whenIdleOpts.Force, Is.False);

        Assert.That(
            Program.TryParsePipeControlArguments(
                new[] { "--force", "--pipe-name", "DrainPipe" },
                "drain",
                out Program.PipeControlCliOptions? forceOpts,
                out string? forceErr),
            Is.True,
            forceErr);
        Assert.That(forceOpts!.Force, Is.True);
        Assert.That(forceOpts.WhenIdle, Is.False);

        Assert.That(
            Program.TryParsePipeControlArguments(
                new[] { "--when-idle", "--force" },
                "drain",
                out _,
                out string? conflictErr),
            Is.False);
        Assert.That(conflictErr, Does.Contain("--when-idle"));
        Assert.That(conflictErr, Does.Contain("--force"));

        Assert.That(
            Program.TryParsePipeControlArguments(
                new[] { "--when-idle" },
                "status",
                out _,
                out string? statusWhenIdleErr),
            Is.False);
        Assert.That(statusWhenIdleErr, Does.Contain("Unknown option"));
    }

    [Test]
    public void MaxWorkersOption_ValidatesRange1To16_ReadsEnvFallback_AndCliOverridesEnv()
    {
        Assert.That(SupervisorOptions.DefaultMaxActiveWorkers, Is.EqualTo(8));
        Assert.That(SupervisorOptions.MinMaxActiveWorkers, Is.EqualTo(1));
        Assert.That(SupervisorOptions.MaxMaxActiveWorkers, Is.EqualTo(16));

        // 1. Accepted on --supervisor, warm, and run (values 1..16).
        Assert.That(
            Program.TryParseSupervisorArguments(
                new[] { "--max-workers", "16" },
                out Program.SupervisorCliOptions? sup16,
                out string? supErr,
                _ => null),
            Is.True,
            supErr);
        Assert.That(sup16!.MaxWorkers, Is.EqualTo(16));

        Assert.That(
            Program.TryParseWarmArguments(
                new[] { "--max-workers", "1" },
                out Program.WarmCliOptions? warm1,
                out string? warmErr,
                _ => null),
            Is.True,
            warmErr);
        Assert.That(warm1!.MaxWorkers, Is.EqualTo(1));

        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--max-workers", "6" },
                out OneShotRunOptions? run6,
                out string? runErr,
                _ => null),
            Is.True,
            runErr);
        Assert.That(run6!.MaxWorkers, Is.EqualTo(6));

        // 2. SYNTHETIC_WORKER_POOL_MAX_WORKERS fallback when --max-workers is omitted.
        string? EnvNine(string name) => name == "SYNTHETIC_WORKER_POOL_MAX_WORKERS" ? "9" : null;
        Assert.That(
            Program.TryParseSupervisorArguments(Array.Empty<string>(), out Program.SupervisorCliOptions? supEnv, out _, EnvNine),
            Is.True);
        Assert.That(supEnv!.MaxWorkers, Is.EqualTo(9));
        Assert.That(
            Program.TryParseWarmArguments(Array.Empty<string>(), out Program.WarmCliOptions? warmEnv, out _, EnvNine),
            Is.True);
        Assert.That(warmEnv!.MaxWorkers, Is.EqualTo(9));
        Assert.That(
            Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx" }, out OneShotRunOptions? runEnv, out _, EnvNine),
            Is.True);
        Assert.That(runEnv!.MaxWorkers, Is.EqualTo(9));

        // 3. CLI --max-workers overrides SYNTHETIC_WORKER_POOL_MAX_WORKERS.
        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--max-workers", "5" },
                out OneShotRunOptions? runOverride,
                out _,
                EnvNine),
            Is.True);
        Assert.That(runOverride!.MaxWorkers, Is.EqualTo(5));

        // 4. Out-of-range and non-numeric values rejected on CLI and env var.
        foreach (string bad in new[] { "0", "-1", "17", "abc" })
        {
            Assert.That(
                Program.TryParseSupervisorArguments(new[] { "--max-workers", bad }, out _, out string? e1, _ => null),
                Is.False);
            Assert.That(e1, Does.Contain("--max-workers"));

            Assert.That(
                Program.TryParseWarmArguments(new[] { "--max-workers", bad }, out _, out string? e2, _ => null),
                Is.False);
            Assert.That(e2, Does.Contain("--max-workers"));

            Assert.That(
                Program.TryParseRunArguments(new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--max-workers", bad }, out _, out string? e3, _ => null),
                Is.False);
            Assert.That(e3, Does.Contain("--max-workers"));

            string? EnvBad(string name) => name == "SYNTHETIC_WORKER_POOL_MAX_WORKERS" ? bad : null;
            Assert.That(
                Program.TryParseWarmArguments(Array.Empty<string>(), out _, out string? e4, EnvBad),
                Is.False);
            Assert.That(e4, Does.Contain("SYNTHETIC_WORKER_POOL_MAX_WORKERS"));
        }

        // 5. status and drain reject --max-workers.
        Assert.That(
            Program.TryParsePipeControlArguments(new[] { "--max-workers", "8" }, "status", out _, out _),
            Is.False);
        Assert.That(
            Program.TryParsePipeControlArguments(new[] { "--max-workers", "8" }, "drain", out _, out _),
            Is.False);
    }

    [Test]
    public void PipeNameOption_ReadsEnvFallbackAcrossAllCommands_AndCliOverridesEnv()
    {
        string? EnvPipe(string name) => name == "SYNTHETIC_WORKER_POOL_PIPE_NAME" ? "  EnvTestPipe_263  " : null;
        string? EnvBlank(string name) => name == "SYNTHETIC_WORKER_POOL_PIPE_NAME" ? "   " : null;

        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx" },
                out OneShotRunOptions? runEnv,
                out string? runErr,
                EnvPipe),
            Is.True,
            runErr);
        Assert.That(runEnv!.PipeName, Is.EqualTo("EnvTestPipe_263"));

        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--pipe-name", "CliPipe" },
                out OneShotRunOptions? runCli,
                out string? runCliErr,
                EnvPipe),
            Is.True,
            runCliErr);
        Assert.That(runCli!.PipeName, Is.EqualTo("CliPipe"));

        Assert.That(
            Program.TryParseWarmArguments(Array.Empty<string>(), out Program.WarmCliOptions? warmEnv, out string? warmErr, EnvPipe),
            Is.True,
            warmErr);
        Assert.That(warmEnv!.PipeName, Is.EqualTo("EnvTestPipe_263"));

        Assert.That(
            Program.TryParseSupervisorArguments(Array.Empty<string>(), out Program.SupervisorCliOptions? supEnv, out string? supErr, EnvPipe),
            Is.True,
            supErr);
        Assert.That(supEnv!.PipeName, Is.EqualTo("EnvTestPipe_263"));

        Assert.That(
            Program.TryParsePipeControlArguments(Array.Empty<string>(), "status", out Program.PipeControlCliOptions? statusEnv, out string? statusErr, EnvPipe),
            Is.True,
            statusErr);
        Assert.That(statusEnv!.PipeName, Is.EqualTo("EnvTestPipe_263"));

        Assert.That(
            Program.TryParsePipeControlArguments(new[] { "--force" }, "drain", out Program.PipeControlCliOptions? drainEnv, out string? drainErr, EnvPipe),
            Is.True,
            drainErr);
        Assert.That(drainEnv!.PipeName, Is.EqualTo("EnvTestPipe_263"));

        Assert.That(
            Program.TryParsePipeControlArguments(new[] { "--pipe-name", "ExplicitDrainPipe" }, "drain", out Program.PipeControlCliOptions? drainCli, out string? drainCliErr, EnvPipe),
            Is.True,
            drainCliErr);
        Assert.That(drainCli!.PipeName, Is.EqualTo("ExplicitDrainPipe"));

        Assert.That(
            Program.TryParseWarmArguments(Array.Empty<string>(), out Program.WarmCliOptions? warmBlank, out _, EnvBlank),
            Is.True);
        Assert.That(warmBlank!.PipeName, Is.EqualTo(SupervisorIpcConstants.DefaultPipeName));
    }

    [Test]
    public async Task RunCliAsync_MaxWorkersOutOfRange_ReturnsExitCode2_InTextAndJsonModes()
    {
        foreach (string[] args in new[]
        {
            new[] { "--supervisor", "--max-workers", "0" },
            new[] { "--supervisor", "--max-workers", "17" },
            new[] { "warm", "--max-workers", "0" },
            new[] { "warm", "--max-workers", "17", "--json" },
            new[] { "run", "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--max-workers", "0" },
            new[] { "run", "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--max-workers", "17", "--json" }
        })
        {
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            int exitCode = await Program.RunCliAsync(args, stdout: outWriter, stderr: errWriter);
            Assert.That(exitCode, Is.EqualTo(2), $"Expected exit code 2 for args: {string.Join(" ", args)}");
        }
    }

    [Test]
    public async Task RunCliAsync_WhenRunningSupervisorHasDifferentCap_ExplicitCliLiveResizes_WhileEnvOnlyWarns()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_CapWarn_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string? prevEnvMax = Environment.GetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_WORKERS");
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = TestAssemblyCompiler.CompileToFile(
                Path.Combine(tempRoot, "Synthetic.RevitTests.2026.dll"),
                "Synthetic.RevitTests.2026",
                """
                using NUnit.Framework;

                namespace CapWarnSuite
                {
                    [TestFixture]
                    public class SampleFixture
                    {
                        [Test]
                        public void SampleTest() { }
                    }
                }
                """);

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            string pipeName = $"Synthetic_CapWarn_{Guid.NewGuid():N}";
            using var launcher = new StubWorkerProcessLauncher((server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = (req, emitTest, _) =>
                {
                    var t = new ricaun.NUnit.Models.TestModel
                    {
                        Name = "SampleTest",
                        FullName = "CapWarnSuite.SampleFixture.SampleTest",
                        Success = true,
                        Time = 5.0
                    };
                    emitTest(t);
                    return Task.FromResult(new ricaun.NUnit.Models.TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "Synthetic.RevitTests.2026",
                        Success = true,
                        Tests = new System.Collections.Generic.List<ricaun.NUnit.Models.TestTypeModel>
                        {
                            new()
                            {
                                Name = "SampleFixture",
                                FullName = "CapWarnSuite.SampleFixture",
                                Success = true,
                                Tests = new System.Collections.Generic.List<ricaun.NUnit.Models.TestModel> { t }
                            }
                        }
                    });
                };
            });

            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    MaxActiveWorkers = 4,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            // 1. Ambient SYNTHETIC_WORKER_POOL_MAX_WORKERS=10 without CLI --max-workers warns only and does NOT mutate cap=4.
            Environment.SetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_WORKERS", "10");
            using var envWarmOut = new StringWriter();
            using var envWarmErr = new StringWriter();
            int envWarmExit = await Program.RunCliAsync(
                new[] { "warm", "--version", "2026", "--count", "1", "--pipe-name", pipeName, "--no-shim", "--json" },
                stdout: envWarmOut,
                stderr: envWarmErr);
            Assert.That(envWarmExit, Is.EqualTo(0), envWarmErr.ToString());
            Assert.That(envWarmErr.ToString(), Does.Contain("activeCap=4"));
            Assert.That(envWarmErr.ToString(), Does.Contain("10"));
            WarmResult? envWarmRes = JsonConvert.DeserializeObject<WarmResult>(envWarmOut.ToString().Trim());
            Assert.That(envWarmRes!.Status!.ActiveCap, Is.EqualTo(4));
            Environment.SetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_WORKERS", null);

            // 2. Explicit CLI warm --max-workers 10 against running cap=4 supervisor -> live-resizes to 10.
            using var warmOut = new StringWriter();
            using var warmErr = new StringWriter();
            int warmExit = await Program.RunCliAsync(
                new[] { "warm", "--version", "2026", "--count", "2", "--max-workers", "10", "--pipe-name", pipeName, "--no-shim", "--json" },
                stdout: warmOut,
                stderr: warmErr);
            Assert.That(warmExit, Is.EqualTo(0), warmErr.ToString());
            WarmResult? warmRes = JsonConvert.DeserializeObject<WarmResult>(warmOut.ToString().Trim());
            Assert.That(warmRes!.Success, Is.True);
            Assert.That(warmRes.Status!.ActiveCap, Is.EqualTo(10));

            // 3. Explicit CLI run --max-workers 16 against running cap=10 supervisor -> live-resizes to 16.
            using var runOut = new StringWriter();
            using var runErr = new StringWriter();
            int runExit = await Program.RunCliAsync(
                new[]
                {
                    "run", "--version", "2026", "--assembly", assemblyPath,
                    "--trx", Path.Combine(tempRoot, "out", "capwarn.trx"),
                    "--max-workers", "16", "--pipe-name", pipeName, "--no-shim", "--json"
                },
                stdout: runOut,
                stderr: runErr);
            Assert.That(runExit, Is.EqualTo(0), runErr.ToString());
            OneShotRunResult? runRes = JsonConvert.DeserializeObject<OneShotRunResult>(runOut.ToString().Trim());
            Assert.That(runRes!.Success, Is.True);
            Assert.That(supervisor.GetStatus().ActiveCap, Is.EqualTo(16));

            // 4. scale --max-workers 8 --json resizes live and emits { previousCap, activeCap, status }.
            using var scaleOut = new StringWriter();
            using var scaleErr = new StringWriter();
            int scaleExit = await Program.RunCliAsync(
                new[] { "scale", "--max-workers", "8", "--pipe-name", pipeName, "--json" },
                stdout: scaleOut,
                stderr: scaleErr);
            Assert.That(scaleExit, Is.EqualTo(0), scaleErr.ToString());
            var scaleJson = JObject.Parse(scaleOut.ToString().Trim());
            Assert.That(scaleJson["previousCap"]!.Value<int>(), Is.EqualTo(16));
            Assert.That(scaleJson["activeCap"]!.Value<int>(), Is.EqualTo(8));
            Assert.That(scaleJson["status"]!["activeCap"]!.Value<int>(), Is.EqualTo(8));
            Assert.That(supervisor.GetStatus().ActiveCap, Is.EqualTo(8));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_WORKERS", prevEnvMax);
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public async Task ScaleCommand_ParsesOptions_RejectsInvalid_AndExits2WhenSupervisorStopped()
    {
        // Valid scale args (honors --pipe-name and env pipe fallback).
        Assert.That(
            Program.TryParseScaleArguments(
                new[] { "--max-workers", "12", "--pipe-name", "MyPipe", "--json", "--diagnostics" },
                out Program.ScaleCliOptions? parsed,
                out string? parseErr,
                _ => null),
            Is.True,
            parseErr);
        Assert.That(parsed!.MaxWorkers, Is.EqualTo(12));
        Assert.That(parsed.PipeName, Is.EqualTo("MyPipe"));
        Assert.That(parsed.JsonOutput, Is.True);
        Assert.That(parsed.Diagnostics, Is.True);

        // Rejects missing or out-of-range --max-workers (and ignores env SYNTHETIC_WORKER_POOL_MAX_WORKERS).
        string? EnvTwelve(string name) => name == "SYNTHETIC_WORKER_POOL_MAX_WORKERS" ? "12" : null;
        Assert.That(Program.TryParseScaleArguments(Array.Empty<string>(), out _, out string? missErr, EnvTwelve), Is.False);
        Assert.That(missErr, Does.Contain("--max-workers"));
        Assert.That(Program.TryParseScaleArguments(new[] { "--max-workers", "0" }, out _, out _, _ => null), Is.False);
        Assert.That(Program.TryParseScaleArguments(new[] { "--max-workers", "17" }, out _, out _, _ => null), Is.False);
        Assert.That(Program.TryParseScaleArguments(new[] { "--max-workers", "8", "--unknown" }, out _, out _, _ => null), Is.False);

        // Stopped supervisor: never auto-starts and exits 2 in both text and JSON modes.
        string stoppedPipe = $"Synthetic_StoppedScale_{Guid.NewGuid():N}";
        int launchCount = 0;
        var fakeLauncher = new DelegateSupervisorLauncher(_ =>
        {
            launchCount++;
            return new SupervisorLaunchResult(SupervisorLaunchMethod.BreakawayProcess, 1234, "should not run");
        });

        using var jsonOut = new StringWriter();
        using var jsonErr = new StringWriter();
        int jsonExit = await Program.RunCliAsync(
            new[] { "scale", "--max-workers", "12", "--pipe-name", stoppedPipe, "--json" },
            stdout: jsonOut,
            stderr: jsonErr,
            supervisorLauncher: fakeLauncher);
        Assert.That(jsonExit, Is.EqualTo(2));
        Assert.That(launchCount, Is.EqualTo(0));
        var errJson = JsonConvert.DeserializeObject<ScaleResult>(jsonOut.ToString().Trim());
        Assert.That(errJson!.Success, Is.False);
        Assert.That(errJson.ExitCode, Is.EqualTo(2));

        using var textOut = new StringWriter();
        using var textErr = new StringWriter();
        int textExit = await Program.RunCliAsync(
            new[] { "scale", "--max-workers", "12", "--pipe-name", stoppedPipe },
            stdout: textOut,
            stderr: textErr,
            supervisorLauncher: fakeLauncher);
        Assert.That(textExit, Is.EqualTo(2));
        Assert.That(launchCount, Is.EqualTo(0));
        Assert.That(textErr.ToString(), Does.Contain("not running"));
    }

    [Test]
    public void ExplicitMaxWorkers_TracksCliFlagSeparatelyFromEnvFallback()
    {
        string? EnvNine(string name) => name == "SYNTHETIC_WORKER_POOL_MAX_WORKERS" ? "9" : null;

        Assert.That(
            Program.TryParseWarmArguments(Array.Empty<string>(), out Program.WarmCliOptions? warmEnvOnly, out _, EnvNine),
            Is.True);
        Assert.That(warmEnvOnly!.MaxWorkers, Is.EqualTo(9));
        Assert.That(warmEnvOnly.ExplicitMaxWorkers, Is.Null);

        Assert.That(
            Program.TryParseWarmArguments(new[] { "--max-workers", "12" }, out Program.WarmCliOptions? warmExplicit, out _, EnvNine),
            Is.True);
        Assert.That(warmExplicit!.MaxWorkers, Is.EqualTo(12));
        Assert.That(warmExplicit.ExplicitMaxWorkers, Is.EqualTo(12));

        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx" },
                out OneShotRunOptions? runEnvOnly,
                out _,
                EnvNine),
            Is.True);
        Assert.That(runEnvOnly!.MaxWorkers, Is.EqualTo(9));
        Assert.That(runEnvOnly.ExplicitMaxWorkers, Is.Null);

        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--max-workers", "16" },
                out OneShotRunOptions? runExplicit,
                out _,
                EnvNine),
            Is.True);
        Assert.That(runExplicit!.MaxWorkers, Is.EqualTo(16));
        Assert.That(runExplicit.ExplicitMaxWorkers, Is.EqualTo(16));
    }

    [Test]
    public void WorkerPoolSupervisor_RejectsMaxActiveWorkersOutside1To16()
    {
        var emptyDiscovery = new RevitInstallationDiscovery(
            () => Array.Empty<string>(),
            () => Array.Empty<UninstallRegistryEntry>());
        using var launcher = new StubWorkerProcessLauncher();
        var clientFactory = new RevitWorkerPool.Pipe.RevitPipeTestClientFactory();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WorkerPoolSupervisor(
                new SupervisorOptions { MaxActiveWorkers = 0 },
                emptyDiscovery,
                launcher,
                clientFactory));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WorkerPoolSupervisor(
                new SupervisorOptions { MaxActiveWorkers = 17 },
                emptyDiscovery,
                launcher,
                clientFactory));
    }

    [Test]
    public void CreateWorkerLauncher_DefaultsToCleanDetours_AndDowngradesOnlyOnNoShimOrEnvZero()
    {
        IWorkerProcessLauncher defaultLauncher = Program.CreateWorkerLauncher(
            noShimFlag: false,
            getEnvironmentVariable: _ => null);
        Assert.That(defaultLauncher, Is.TypeOf<CleanDetoursProcessLauncher>());
        Assert.That(defaultLauncher.UsesCleanShim, Is.True);

        IWorkerProcessLauncher envOneLauncher = Program.CreateWorkerLauncher(
            noShimFlag: false,
            getEnvironmentVariable: name => name == "SYNTHETIC_CLEAN_SHIM" ? "1" : null);
        Assert.That(envOneLauncher, Is.TypeOf<CleanDetoursProcessLauncher>());
        Assert.That(envOneLauncher.UsesCleanShim, Is.True);

        IWorkerProcessLauncher noShimLauncher = Program.CreateWorkerLauncher(
            noShimFlag: true,
            getEnvironmentVariable: _ => null);
        Assert.That(noShimLauncher, Is.TypeOf<StandardProcessLauncher>());
        Assert.That(noShimLauncher.UsesCleanShim, Is.False);

        IWorkerProcessLauncher envZeroLauncher = Program.CreateWorkerLauncher(
            noShimFlag: false,
            getEnvironmentVariable: name => name == "SYNTHETIC_CLEAN_SHIM" ? "0" : null);
        Assert.That(envZeroLauncher, Is.TypeOf<StandardProcessLauncher>());
        Assert.That(envZeroLauncher.UsesCleanShim, Is.False);
    }

    [Test]
    public async Task RunCliAsync_ReturnsExitCode2_OnFailClosedShimError_InBothTextAndJsonModes()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_CliFailClosed_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2024");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = Path.Combine(tempRoot, "Synthetic.RevitTests.2024.dll");
            File.WriteAllText(assemblyPath, string.Empty);
            string trxPath = Path.Combine(tempRoot, "out.trx");
            string missingShimPath = Path.Combine(tempRoot, "MissingRevitCleanShim.dll");

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            IWorkerProcessLauncher FailingLauncherFactory(OneShotRunOptions _) =>
                new CleanDetoursProcessLauncher(shimDllPath: missingShimPath, launcherDllPath: missingShimPath);

            using var textOut = new StringWriter();
            using var textErr = new StringWriter();
            int textExit = await Program.RunCliAsync(
                new[] { "run", "--version", "2024", "--assembly", assemblyPath, "--trx", trxPath },
                FailingLauncherFactory,
                discovery,
                textOut,
                textErr);

            Assert.That(textExit, Is.EqualTo(2));
            Assert.That(textErr.ToString(), Does.Contain("MissingRevitCleanShim.dll"));

            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            int jsonExit = await Program.RunCliAsync(
                new[] { "run", "--version", "2024", "--assembly", assemblyPath, "--trx", trxPath, "--json" },
                FailingLauncherFactory,
                discovery,
                jsonOut,
                jsonErr);

            Assert.That(jsonExit, Is.EqualTo(2));
            OneShotRunResult? parsed = JsonConvert.DeserializeObject<OneShotRunResult>(jsonOut.ToString().Trim());
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed!.Success, Is.False);
            Assert.That(parsed.ExitCode, Is.EqualTo(2));
            Assert.That(parsed.ShimEnabled, Is.True);
            Assert.That(parsed.Error, Does.Contain("MissingRevitCleanShim.dll"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public async Task RunCliAsync_SupervisorMode_ForwardsCategoryAndFilter_AndShortCircuitsZeroMatch()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_CliSup_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = TestAssemblyCompiler.CompileToFile(
                Path.Combine(tempRoot, "Synthetic.RevitTests.2026.dll"),
                "Synthetic.RevitTests.2026",
                """
                using NUnit.Framework;

                namespace CliSuite
                {
                    [TestFixture]
                    [Category("RevitSmoke")]
                    public class SmokeFixture
                    {
                        [Test]
                        public void PingTest() { }
                    }

                    [TestFixture]
                    [Category("Unit")]
                    public class UnitFixture
                    {
                        [Test]
                        public void OtherTest() { }
                    }
                }
                """);

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            string pipeName = $"Synthetic_CliSupTest_{Guid.NewGuid():N}";
            using var launcher = new StubWorkerProcessLauncher((server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = (req, emitTest, _) =>
                {
                    var t = new ricaun.NUnit.Models.TestModel
                    {
                        Name = "PingTest",
                        FullName = "CliSuite.SmokeFixture.PingTest.PingTest",
                        Success = true,
                        Time = 5.0
                    };
                    emitTest(t);
                    return Task.FromResult(new ricaun.NUnit.Models.TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "Synthetic.RevitTests.2026",
                        Success = true,
                        Tests = new System.Collections.Generic.List<ricaun.NUnit.Models.TestTypeModel>
                        {
                            new()
                            {
                                Name = "SmokeFixture",
                                FullName = "CliSuite.SmokeFixture",
                                Success = true,
                                Tests = new System.Collections.Generic.List<ricaun.NUnit.Models.TestModel> { t }
                            }
                        }
                    });
                };
            });

            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            WarmResult warm = await supervisor.WarmAsync(2026, 1);
            Assert.That(warm.Success, Is.True);

            // 1. Zero-match via CLI supervisor IPC does not consume standby worker.
            string zeroTrx = Path.Combine(tempRoot, "out", "zero.trx");
            using var zeroOut = new StringWriter();
            using var zeroErr = new StringWriter();
            int zeroExit = await Program.RunCliAsync(
                new[]
                {
                    "run",
                    "--version", "2026",
                    "--assembly", assemblyPath,
                    "--trx", zeroTrx,
                    "--category", "MissingCat",
                    "--pipe-name", pipeName,
                    "--no-shim",
                    "--json"
                },
                stdout: zeroOut,
                stderr: zeroErr);

            Assert.That(zeroExit, Is.EqualTo(0));
            OneShotRunResult? zeroResult = JsonConvert.DeserializeObject<OneShotRunResult>(zeroOut.ToString().Trim());
            Assert.That(zeroResult, Is.Not.Null);
            Assert.That(zeroResult!.ZeroMatches, Is.True);
            Assert.That(zeroResult.WorkerIds, Is.Empty);
            Assert.That(supervisor.GetStatus().ReadyStandby, Is.EqualTo(1));

            // 2. Matching --category + --filter via CLI supervisor IPC runs exact expanded Ricaun filter.
            string matchTrx = Path.Combine(tempRoot, "out", "match.trx");
            using var matchOut = new StringWriter();
            using var matchErr = new StringWriter();
            int matchExit = await Program.RunCliAsync(
                new[]
                {
                    "run",
                    "--version", "2026",
                    "--assembly", assemblyPath,
                    "--trx", matchTrx,
                    "--category", "RevitSmoke",
                    "--filter", "SmokeFixture",
                    "--pipe-name", pipeName,
                    "--no-shim",
                    "--json"
                },
                stdout: matchOut,
                stderr: matchErr);

            Assert.That(matchExit, Is.EqualTo(0));
            OneShotRunResult? matchResult = JsonConvert.DeserializeObject<OneShotRunResult>(matchOut.ToString().Trim());
            Assert.That(matchResult, Is.Not.Null);
            Assert.That(matchResult!.Success, Is.True);
            Assert.That(matchResult.ZeroMatches, Is.False);
            Assert.That(matchResult.TotalTests, Is.EqualTo(1));

            string consumedId = matchResult.WorkerIds.Single();
            var consumedWorker = launcher.Workers.Single(w => w.WorkerId == consumedId);
            Assert.That(
                consumedWorker.Server.ReceivedRequests.Single().TestFilters,
                Is.EqualTo(new[] { "CliSuite.SmokeFixture.PingTest.*" }));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestCase(true, "warm", true)]
    [TestCase(false, "warm", false)]
    [TestCase(true, "run", true)]
    [TestCase(false, "run", false)]
    public async Task RunCliAsync_SupervisorShimModeMismatch_FailsClosedInTextAndJsonModes_WithZeroWorkersLaunched(
        bool supervisorUsesShim,
        string command,
        bool callerNoShim)
    {
        string? priorCleanShimEnv = Environment.GetEnvironmentVariable("SYNTHETIC_CLEAN_SHIM");
        Environment.SetEnvironmentVariable("SYNTHETIC_CLEAN_SHIM", null);

        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_ShimMismatch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = Path.Combine(tempRoot, "Synthetic.RevitTests.2026.dll");
            File.WriteAllText(assemblyPath, string.Empty);
            string trxPath = Path.Combine(tempRoot, "out", "mismatch.trx");

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            string pipeName = $"Synthetic_ShimMismatch_{Guid.NewGuid():N}";
            using var launcher = new StubWorkerProcessLauncher(usesCleanShim: supervisorUsesShim);
            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    ShimEnabled = supervisorUsesShim,
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            int expectedSupervisorPid = Environment.ProcessId;
            string expectedActualToken = $"shimEnabled={supervisorUsesShim.ToString().ToLowerInvariant()}";
            string expectedRequestedToken = $"expectedShim={(!callerNoShim).ToString().ToLowerInvariant()}";
            string expectedRemediation = $"RevitWorkerPool drain --when-idle --pipe-name \"{pipeName}\"";
            string expectedFallbackHint = "--no-pool";

            string[] BuildArgs(bool json)
            {
                var argList = new System.Collections.Generic.List<string> { command, "--version", "2026" };
                if (command == "run")
                {
                    argList.Add("--assembly");
                    argList.Add(assemblyPath);
                    argList.Add("--trx");
                    argList.Add(trxPath);
                }

                argList.Add("--pipe-name");
                argList.Add(pipeName);
                if (callerNoShim)
                {
                    argList.Add("--no-shim");
                }

                if (json)
                {
                    argList.Add("--json");
                }

                return argList.ToArray();
            }

            // Text mode
            using var textOut = new StringWriter();
            using var textErr = new StringWriter();
            int textExit = await Program.RunCliAsync(BuildArgs(json: false), stdout: textOut, stderr: textErr);

            Assert.That(textExit, Is.EqualTo(2));
            string textErrOutput = textErr.ToString();
            Assert.That(textErrOutput, Does.Contain(pipeName));
            Assert.That(textErrOutput, Does.Contain(expectedSupervisorPid.ToString()));
            Assert.That(textErrOutput, Does.Contain(expectedActualToken));
            Assert.That(textErrOutput, Does.Contain(expectedRequestedToken));
            Assert.That(textErrOutput, Does.Contain(expectedRemediation));
            Assert.That(textErrOutput, Does.Contain(expectedFallbackHint));
            Assert.That(launcher.Workers.Count, Is.EqualTo(0));

            // JSON mode
            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            int jsonExit = await Program.RunCliAsync(BuildArgs(json: true), stdout: jsonOut, stderr: jsonErr);

            Assert.That(jsonExit, Is.EqualTo(2));
            string jsonLine = jsonOut.ToString().Trim();
            if (command == "warm")
            {
                WarmResult? warmResult = JsonConvert.DeserializeObject<WarmResult>(jsonLine);
                Assert.That(warmResult, Is.Not.Null);
                Assert.That(warmResult!.Success, Is.False);
                Assert.That(warmResult.ExitCode, Is.EqualTo(2));
                Assert.That(warmResult.Error, Does.Contain(pipeName));
                Assert.That(warmResult.Error, Does.Contain(expectedActualToken));
                Assert.That(warmResult.Error, Does.Contain(expectedRequestedToken));
                Assert.That(warmResult.Error, Does.Contain(expectedRemediation));
                Assert.That(warmResult.Error, Does.Contain(expectedFallbackHint));
            }
            else
            {
                OneShotRunResult? runResult = JsonConvert.DeserializeObject<OneShotRunResult>(jsonLine);
                Assert.That(runResult, Is.Not.Null);
                Assert.That(runResult!.Success, Is.False);
                Assert.That(runResult.ExitCode, Is.EqualTo(2));
                Assert.That(runResult.Error, Does.Contain(pipeName));
                Assert.That(runResult.Error, Does.Contain(expectedActualToken));
                Assert.That(runResult.Error, Does.Contain(expectedRequestedToken));
                Assert.That(runResult.Error, Does.Contain(expectedRemediation));
                Assert.That(runResult.Error, Does.Contain(expectedFallbackHint));
            }

            Assert.That(launcher.Workers.Count, Is.EqualTo(0));

            // status and drain remain mode-agnostic
            using var statusOut = new StringWriter();
            using var statusErr = new StringWriter();
            int statusExit = await Program.RunCliAsync(
                new[] { "status", "--pipe-name", pipeName, "--json" },
                stdout: statusOut,
                stderr: statusErr);
            Assert.That(statusExit, Is.EqualTo(0));

            using var drainOut = new StringWriter();
            using var drainErr = new StringWriter();
            int drainExit = await Program.RunCliAsync(
                new[] { "drain", "--pipe-name", pipeName, "--json" },
                stdout: drainOut,
                stderr: drainErr);
            Assert.That(drainExit, Is.EqualTo(0));
            Assert.That(launcher.Workers.Count, Is.EqualTo(0));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SYNTHETIC_CLEAN_SHIM", priorCleanShimEnv);
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public void TryParseRunArguments_AccumulatesMultipleCategoryFlags()
    {
        string[] args =
        {
            "--version", "2026",
            "--assembly", @"C:\temp\Synthetic.RevitTests.2026.dll",
            "--trx", @"C:\temp\out.trx",
            "--category", "RevitSmoke",
            "--category", "Unit",
            "--category", "SmokeExtra"
        };

        bool ok = Program.TryParseRunArguments(args, out OneShotRunOptions? options, out string? error);

        Assert.That(ok, Is.True, error);
        Assert.That(options!.Category, Is.EqualTo("RevitSmoke"));
        Assert.That(options.Categories, Is.EqualTo(new[] { "RevitSmoke", "Unit", "SmokeExtra" }));
    }

    [Test]
    public async Task RunCliAsync_SupervisorMode_ForwardsMultipleCategories_AndRunsAllMatchingFixtures()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_MultiCat_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = TestAssemblyCompiler.CompileToFile(
                Path.Combine(tempRoot, "Synthetic.RevitTests.2026.dll"),
                "Synthetic.RevitTests.2026",
                """
                using NUnit.Framework;

                namespace MultiCatSuite
                {
                    [TestFixture]
                    [Category("CatA")]
                    public class FixtureA
                    {
                        [Test]
                        public void TestA() { }
                    }

                    [TestFixture]
                    [Category("CatB")]
                    public class FixtureB
                    {
                        [Test]
                        public void TestB() { }
                    }

                    [TestFixture]
                    [Category("CatC")]
                    public class FixtureC
                    {
                        [Test]
                        public void TestC() { }
                    }
                }
                """);

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            string pipeName = $"Synthetic_MultiCat_{Guid.NewGuid():N}";
            using var launcher = new StubWorkerProcessLauncher((server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = (req, emitTest, _) =>
                {
                    var tests = (req.TestFilters ?? Array.Empty<string>()).Select(f =>
                    {
                        string name = f.TrimEnd('*').TrimEnd('.');
                        var model = new ricaun.NUnit.Models.TestModel
                        {
                            Name = name,
                            FullName = name,
                            Success = true,
                            Time = 1.0
                        };
                        emitTest(model);
                        return model;
                    }).ToList();

                    return Task.FromResult(new ricaun.NUnit.Models.TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "Synthetic.RevitTests.2026",
                        Success = true,
                        Tests = new System.Collections.Generic.List<ricaun.NUnit.Models.TestTypeModel>
                        {
                            new()
                            {
                                Name = "MultiCat",
                                FullName = "MultiCatSuite",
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
                    PipeName = pipeName,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            string trxPath = Path.Combine(tempRoot, "out", "multicat.trx");
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunCliAsync(
                new[]
                {
                    "run",
                    "--version", "2026",
                    "--assembly", assemblyPath,
                    "--trx", trxPath,
                    "--category", "CatA",
                    "--category", "CatB",
                    "--pipe-name", pipeName,
                    "--no-shim",
                    "--json"
                },
                stdout: stdout,
                stderr: stderr);

            Assert.That(exitCode, Is.EqualTo(0));
            OneShotRunResult? result = JsonConvert.DeserializeObject<OneShotRunResult>(stdout.ToString().Trim());
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Success, Is.True);
            Assert.That(result.TotalTests, Is.EqualTo(2));

            var filters = launcher.Workers
                .SelectMany(w => w.Server.ReceivedRequests)
                .SelectMany(r => r.TestFilters ?? Array.Empty<string>())
                .ToArray();
            Assert.That(filters, Is.EquivalentTo(new[] { "MultiCatSuite.FixtureA.TestA.*", "MultiCatSuite.FixtureB.TestB.*" }));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public async Task RunCliAsync_OneShotGeneralException_ReturnsExitCode2_InTextAndJsonModes()
    {
        var emptyDiscovery = new RevitInstallationDiscovery(
            () => Array.Empty<string>(),
            () => Array.Empty<UninstallRegistryEntry>());

        IWorkerProcessLauncher ThrowingLauncherFactory(OneShotRunOptions _) =>
            throw new InvalidOperationException("Simulated one-shot infrastructure failure.");

        using var textOut = new StringWriter();
        using var textErr = new StringWriter();
        int textExit = await Program.RunCliAsync(
            new[] { "run", "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--one-shot" },
            ThrowingLauncherFactory,
            emptyDiscovery,
            textOut,
            textErr);

        Assert.That(textExit, Is.EqualTo(2));
        Assert.That(textErr.ToString(), Does.Contain("Simulated one-shot infrastructure failure."));

        using var jsonOut = new StringWriter();
        using var jsonErr = new StringWriter();
        int jsonExit = await Program.RunCliAsync(
            new[] { "run", "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--one-shot", "--json" },
            ThrowingLauncherFactory,
            emptyDiscovery,
            jsonOut,
            jsonErr);

        Assert.That(jsonExit, Is.EqualTo(2));
        OneShotRunResult? parsed = JsonConvert.DeserializeObject<OneShotRunResult>(jsonOut.ToString().Trim());
        Assert.That(parsed, Is.Not.Null);
        Assert.That(parsed!.Success, Is.False);
        Assert.That(parsed.ExitCode, Is.EqualTo(2));
        Assert.That(parsed.Error, Does.Contain("Simulated one-shot infrastructure failure."));
    }

    [Test]
    public async Task RunCliAsync_DrainModes_PlainRefusesActive_WhenIdleWaits_AndForceCancelsImmediately()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_CliDrainModes_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = TestAssemblyCompiler.CompileToFile(
                Path.Combine(tempRoot, "Synthetic.RevitTests.2026.dll"),
                "Synthetic.RevitTests.2026",
                """
                using NUnit.Framework;

                namespace DrainCliSuite
                {
                    [TestFixture]
                    public class SampleFixture
                    {
                        [Test]
                        public void SampleTest() { }
                    }
                }
                """);

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            var execStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseExec = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string pipeName = $"Synthetic_CliDrainModes_{Guid.NewGuid():N}";

            using var launcher = new StubWorkerProcessLauncher((server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = async (req, emitTest, ct) =>
                {
                    execStarted.TrySetResult(true);
                    await releaseExec.Task.WaitAsync(ct).ConfigureAwait(false);
                    var t = new ricaun.NUnit.Models.TestModel
                    {
                        Name = "SampleTest",
                        FullName = "DrainCliSuite.SampleFixture.SampleTest",
                        Success = true,
                        Time = 5.0
                    };
                    emitTest(t);
                    return new ricaun.NUnit.Models.TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "Synthetic.RevitTests.2026",
                        Success = true,
                        Tests = new System.Collections.Generic.List<ricaun.NUnit.Models.TestTypeModel>
                        {
                            new()
                            {
                                Name = "SampleFixture",
                                FullName = "DrainCliSuite.SampleFixture",
                                Success = true,
                                Tests = new System.Collections.Generic.List<ricaun.NUnit.Models.TestModel> { t }
                            }
                        }
                    };
                };
            });

            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    DrainGraceTimeout = TimeSpan.FromSeconds(30),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            // 1. Conflicting flags --when-idle + --force fail with exit code 2.
            using var conflictOut = new StringWriter();
            using var conflictErr = new StringWriter();
            int conflictExit = await Program.RunCliAsync(
                new[] { "drain", "--when-idle", "--force", "--pipe-name", pipeName, "--json" },
                stdout: conflictOut,
                stderr: conflictErr);
            Assert.That(conflictExit, Is.EqualTo(2));

            // Start an active run.
            Task<int> activeRunCliTask = Program.RunCliAsync(
                new[]
                {
                    "run", "--version", "2026", "--assembly", assemblyPath,
                    "--trx", Path.Combine(tempRoot, "out", "active.trx"),
                    "--pipe-name", pipeName, "--no-shim", "--json"
                },
                stdout: new StringWriter(),
                stderr: new StringWriter());
            await execStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

            // 2. Plain drain refuses with exit code 2 and structured counts in JSON and text.
            using var plainJsonOut = new StringWriter();
            using var plainJsonErr = new StringWriter();
            int plainJsonExit = await Program.RunCliAsync(
                new[] { "drain", "--pipe-name", pipeName, "--json" },
                stdout: plainJsonOut,
                stderr: plainJsonErr);
            Assert.That(plainJsonExit, Is.EqualTo(2));
            DrainResult? refused = JsonConvert.DeserializeObject<DrainResult>(plainJsonOut.ToString().Trim());
            Assert.That(refused, Is.Not.Null);
            Assert.That(refused!.Success, Is.False);
            Assert.That(refused.ExitCode, Is.EqualTo(2));
            Assert.That(refused.ActiveRuns, Is.EqualTo(1));
            Assert.That(refused.QueuedRuns, Is.EqualTo(0));
            Assert.That(refused.ActiveWarmCalls, Is.EqualTo(0));

            using var plainTextOut = new StringWriter();
            using var plainTextErr = new StringWriter();
            int plainTextExit = await Program.RunCliAsync(
                new[] { "drain", "--pipe-name", pipeName },
                stdout: plainTextOut,
                stderr: plainTextErr);
            Assert.That(plainTextExit, Is.EqualTo(2));
            Assert.That(plainTextErr.ToString(), Does.Contain("activeRuns=1"));

            // 3. drain --when-idle waits for active run, rejects new run, and completes cleanly on release.
            using var whenIdleOut = new StringWriter();
            using var whenIdleErr = new StringWriter();
            Task<int> whenIdleTask = Program.RunCliAsync(
                new[] { "drain", "--when-idle", "--pipe-name", pipeName, "--json" },
                stdout: whenIdleOut,
                stderr: whenIdleErr);

            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (!supervisor.IsDrainingWhenIdle && DateTime.UtcNow < deadline)
            {
                await Task.Delay(15);
            }
            Assert.That(supervisor.IsDrainingWhenIdle, Is.True);

            using var rejectedOut = new StringWriter();
            using var rejectedErr = new StringWriter();
            int rejectedExit = await Program.RunCliAsync(
                new[]
                {
                    "run", "--version", "2026", "--assembly", assemblyPath,
                    "--trx", Path.Combine(tempRoot, "out", "rejected.trx"),
                    "--pipe-name", pipeName, "--no-shim", "--json"
                },
                stdout: rejectedOut,
                stderr: rejectedErr);
            Assert.That(rejectedExit, Is.EqualTo(2));
            OneShotRunResult? rejectedRun = JsonConvert.DeserializeObject<OneShotRunResult>(rejectedOut.ToString().Trim());
            Assert.That(rejectedRun!.Error, Does.Contain("Supervisor is draining when idle; retry after drain completes or run --no-pool --allow-visible-revit"));

            releaseExec.TrySetResult(true);
            Assert.That(await activeRunCliTask.WaitAsync(TimeSpan.FromSeconds(5)), Is.EqualTo(0));
            Assert.That(await whenIdleTask.WaitAsync(TimeSpan.FromSeconds(5)), Is.EqualTo(0));
            DrainResult? whenIdleResult = JsonConvert.DeserializeObject<DrainResult>(whenIdleOut.ToString().Trim());
            Assert.That(whenIdleResult!.Success, Is.True);
            Assert.That(whenIdleResult.Status!.TotalResident, Is.EqualTo(0));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public async Task RunCliAsync_DrainForce_CancelsActiveRunImmediatelyWithZeroGraceWait()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_CliForceDrain_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = TestAssemblyCompiler.CompileToFile(
                Path.Combine(tempRoot, "Synthetic.RevitTests.2026.dll"),
                "Synthetic.RevitTests.2026",
                """
                using NUnit.Framework;

                namespace ForceDrainCliSuite
                {
                    [TestFixture]
                    public class SampleFixture
                    {
                        [Test]
                        public void SampleTest() { }
                    }
                }
                """);

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            var execStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string pipeName = $"Synthetic_CliForceDrain_{Guid.NewGuid():N}";

            using var launcher = new StubWorkerProcessLauncher((server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = async (req, _, ct) =>
                {
                    execStarted.TrySetResult(true);
                    await Task.Delay(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
                    return new ricaun.NUnit.Models.TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "Synthetic.RevitTests.2026",
                        Success = true
                    };
                };
            });

            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    DrainGraceTimeout = TimeSpan.FromSeconds(30),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            Task<int> slowRunTask = Program.RunCliAsync(
                new[]
                {
                    "run", "--version", "2026", "--assembly", assemblyPath,
                    "--trx", Path.Combine(tempRoot, "out", "slow.trx"),
                    "--pipe-name", pipeName, "--no-shim", "--json"
                },
                stdout: new StringWriter(),
                stderr: new StringWriter());
            await execStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var forceOut = new StringWriter();
            using var forceErr = new StringWriter();
            int forceExit = await Program.RunCliAsync(
                new[] { "drain", "--force", "--pipe-name", pipeName, "--json" },
                stdout: forceOut,
                stderr: forceErr);
            sw.Stop();

            Assert.That(forceExit, Is.EqualTo(0));
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
            DrainResult? forceResult = JsonConvert.DeserializeObject<DrainResult>(forceOut.ToString().Trim());
            Assert.That(forceResult!.Success, Is.True);
            Assert.That(forceResult.Status!.TotalResident, Is.EqualTo(0));
            Assert.That(await slowRunTask.WaitAsync(TimeSpan.FromSeconds(3)), Is.EqualTo(2));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public void FormatWarningBanner_IncludesBorderSirenEmojiReasonAndAction()
    {
        string banner = Program.FormatWarningBanner(
            "LOCKED DESKTOP DETECTED",
            "Input desktop is 'Winlogon'.",
            "Unlock the desktop and re-run.");

        string[] lines = banner.Split(Environment.NewLine);
        Assert.That(lines.Length, Is.EqualTo(6));
        Assert.That(lines[0], Is.EqualTo(new string('=', 72)));
        Assert.That(lines[1], Is.EqualTo("🚨 WARNING: LOCKED DESKTOP DETECTED"));
        Assert.That(lines[2], Is.EqualTo(new string('-', 72)));
        Assert.That(lines[3], Is.EqualTo("Reason: Input desktop is 'Winlogon'."));
        Assert.That(lines[4], Is.EqualTo("Action: Unlock the desktop and re-run."));
        Assert.That(lines[5], Is.EqualTo(new string('=', 72)));
    }

    [Test]
    public void TryConfigureUtf8Console_DoesNotThrow_AndSetsUtf8WhenConsoleSupportsIt()
    {
        Assert.DoesNotThrow(Program.TryConfigureUtf8Console);
        if (!Console.IsOutputRedirected)
        {
            Assert.That(Console.OutputEncoding.CodePage, Is.EqualTo(System.Text.Encoding.UTF8.CodePage));
        }
    }

    [Test]
    public async Task RunCliAsync_LockedDesktop_EmitsBannerOnlyForDirectNonJson_AndKeepsJsonClean()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"RevitWorkerPool_Banner_{Guid.NewGuid():N}");
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = Path.Combine(tempRoot, "Synthetic.RevitTests.dll");
            File.WriteAllBytes(assemblyPath, TestAssemblyCompiler.CompileToBytes(
                "Synthetic.RevitTests",
                """
                using NUnit.Framework;
                namespace Ns { [TestFixture] public class F { [Test] public void T() { } } }
                """));

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            var probe = new FakeDesktopLockProbe(DesktopLockProbeResult.Locked("Input desktop is 'Winlogon'."));
            using var launcher = new StubWorkerProcessLauncher((server, _) =>
            {
                server.InitialIsBusy = true;
            });

            string pipeName = $"RevitWorkerPool_BannerTest_{Guid.NewGuid():N}";
            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    CurrentLatestVersion = 2026,
                    DefaultBootTimeout = TimeSpan.FromMilliseconds(200),
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable(),
                desktopLockProbe: probe);
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            // 1. Direct non-JSON run emits bordered 🚨 banner for locked desktop (and --no-shim).
            using var runTextOut = new StringWriter();
            using var runTextErr = new StringWriter();
            int runTextExit = await Program.RunCliAsync(
                new[]
                {
                    "run", "--version", "2026", "--assembly", assemblyPath,
                    "--trx", Path.Combine(tempRoot, "out", "locked_text.trx"),
                    "--boot-timeout-seconds", "1",
                    "--pipe-name", pipeName, "--no-shim"
                },
                stdout: runTextOut,
                stderr: runTextErr);
            Assert.That(runTextExit, Is.EqualTo(2));
            Assert.That(runTextErr.ToString(), Does.Contain("🚨").And.Contain("LOCKED DESKTOP").And.Contain("Reason:").And.Contain("Action:"));

            // 2. JSON run keeps stdout strictly clean JSON with lockedDesktop=true and zero banners.
            using var runJsonOut = new StringWriter();
            using var runJsonErr = new StringWriter();
            int runJsonExit = await Program.RunCliAsync(
                new[]
                {
                    "run", "--version", "2026", "--assembly", assemblyPath,
                    "--trx", Path.Combine(tempRoot, "out", "locked_json.trx"),
                    "--boot-timeout-seconds", "1",
                    "--pipe-name", pipeName, "--no-shim", "--json"
                },
                stdout: runJsonOut,
                stderr: runJsonErr);
            Assert.That(runJsonExit, Is.EqualTo(2));
            OneShotRunResult? runJsonResult = JsonConvert.DeserializeObject<OneShotRunResult>(runJsonOut.ToString().Trim());
            Assert.That(runJsonResult, Is.Not.Null);
            Assert.That(runJsonResult!.LockedDesktop, Is.True);
            Assert.That(runJsonOut.ToString(), Does.Not.Contain("🚨"));
            Assert.That(runJsonErr.ToString(), Does.Not.Contain("🚨"));

            // 3. Direct non-JSON warm emits bordered 🚨 banner for locked desktop.
            using var warmTextOut = new StringWriter();
            using var warmTextErr = new StringWriter();
            int warmTextExit = await Program.RunCliAsync(
                new[]
                {
                    "warm", "--version", "2026", "--count", "1",
                    "--boot-timeout-seconds", "1",
                    "--pipe-name", pipeName, "--no-shim"
                },
                stdout: warmTextOut,
                stderr: warmTextErr);
            Assert.That(warmTextExit, Is.EqualTo(2));
            Assert.That(warmTextErr.ToString(), Does.Contain("🚨").And.Contain("LOCKED DESKTOP").And.Contain("Reason:").And.Contain("Action:"));

            // 4. JSON warm keeps stdout strictly clean JSON with lockedDesktop=true and zero banners.
            using var warmJsonOut = new StringWriter();
            using var warmJsonErr = new StringWriter();
            int warmJsonExit = await Program.RunCliAsync(
                new[]
                {
                    "warm", "--version", "2026", "--count", "1",
                    "--boot-timeout-seconds", "1",
                    "--pipe-name", pipeName, "--no-shim", "--json"
                },
                stdout: warmJsonOut,
                stderr: warmJsonErr);
            Assert.That(warmJsonExit, Is.EqualTo(2));
            WarmResult? warmJsonResult = JsonConvert.DeserializeObject<WarmResult>(warmJsonOut.ToString().Trim());
            Assert.That(warmJsonResult, Is.Not.Null);
            Assert.That(warmJsonResult!.LockedDesktop, Is.True);
            Assert.That(warmJsonOut.ToString(), Does.Not.Contain("🚨"));
            Assert.That(warmJsonErr.ToString(), Does.Not.Contain("🚨"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public void MaxConcurrentBoots_ParsingAndEnvFallback_WorksAcrossRunWarmAndSupervisor()
    {
        // CLI explicit wins over env var.
        bool runOk = Program.TryParseRunArguments(
            new[]
            {
                "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx",
                "--max-concurrent-boots", "12"
            },
            out OneShotRunOptions? runOpts,
            out string? runErr,
            key => key == "SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS" ? "3" : null);
        Assert.That(runOk, Is.True, runErr);
        Assert.That(runOpts!.MaxConcurrentBoots, Is.EqualTo(12));
        Assert.That(runOpts.ExplicitMaxConcurrentBoots, Is.EqualTo(12));

        // Env fallback populates MaxConcurrentBoots while leaving ExplicitMaxConcurrentBoots null.
        bool envRunOk = Program.TryParseRunArguments(
            new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx" },
            out OneShotRunOptions? envRunOpts,
            out string? envRunErr,
            key => key == "SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS" ? "6" : null);
        Assert.That(envRunOk, Is.True, envRunErr);
        Assert.That(envRunOpts!.MaxConcurrentBoots, Is.EqualTo(6));
        Assert.That(envRunOpts.ExplicitMaxConcurrentBoots, Is.Null);

        // Default when neither CLI nor env is set is null (delegated to SupervisorOptions min(ActiveCap, 8)).
        bool defaultRunOk = Program.TryParseRunArguments(
            new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx" },
            out OneShotRunOptions? defaultRunOpts,
            out string? defaultRunErr,
            _ => null);
        Assert.That(defaultRunOk, Is.True, defaultRunErr);
        Assert.That(defaultRunOpts!.MaxConcurrentBoots, Is.Null);
        Assert.That(defaultRunOpts.ExplicitMaxConcurrentBoots, Is.Null);

        // Warm parsing.
        bool warmOk = Program.TryParseWarmArguments(
            new[] { "--version", "2026", "--max-concurrent-boots", "16" },
            out Program.WarmCliOptions? warmOpts,
            out string? warmErr,
            _ => null);
        Assert.That(warmOk, Is.True, warmErr);
        Assert.That(warmOpts!.MaxConcurrentBoots, Is.EqualTo(16));
        Assert.That(warmOpts.ExplicitMaxConcurrentBoots, Is.EqualTo(16));

        // Supervisor parsing.
        bool supOk = Program.TryParseSupervisorArguments(
            new[] { "--max-concurrent-boots", "5" },
            out Program.SupervisorCliOptions? supOpts,
            out string? supErr,
            _ => null);
        Assert.That(supOk, Is.True, supErr);
        Assert.That(supOpts!.MaxConcurrentBoots, Is.EqualTo(5));

        // Out-of-range CLI and env values fail parsing.
        foreach (string bad in new[] { "0", "-1", "17", "abc" })
        {
            Assert.That(
                Program.TryParseRunArguments(
                    new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--max-concurrent-boots", bad },
                    out _,
                    out string? badCliErr,
                    _ => null),
                Is.False);
            Assert.That(badCliErr, Does.Contain("max-concurrent-boots").Or.Contain("integer"));

            Assert.That(
                Program.TryParseRunArguments(
                    new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx" },
                    out _,
                    out string? badEnvErr,
                    key => key == "SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS" ? bad : null),
                Is.False);
            Assert.That(badEnvErr, Does.Contain("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS"));
        }
    }

    [TestCase("0")]
    [TestCase("17")]
    public async Task RunCliAsync_MaxConcurrentBootsOutOfRange_ExitsCode2(string badValue)
    {
        using var runOut = new StringWriter();
        using var runErr = new StringWriter();
        int runExit = await Program.RunCliAsync(
            new[] { "run", "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", "--max-concurrent-boots", badValue, "--json" },
            stdout: runOut,
            stderr: runErr);
        Assert.That(runExit, Is.EqualTo(2));

        using var warmOut = new StringWriter();
        using var warmErr = new StringWriter();
        int warmExit = await Program.RunCliAsync(
            new[] { "warm", "--version", "2026", "--max-concurrent-boots", badValue, "--json" },
            stdout: warmOut,
            stderr: warmErr);
        Assert.That(warmExit, Is.EqualTo(2));

        using var supOut = new StringWriter();
        using var supErr = new StringWriter();
        int supExit = await Program.RunCliAsync(
            new[] { "--supervisor", "--max-concurrent-boots", badValue },
            stdout: supOut,
            stderr: supErr);
        Assert.That(supExit, Is.EqualTo(2));
    }

    [Test]
    public void SupervisorLaunchCommandLine_ForwardsMaxConcurrentBootsWhenSpecified()
    {
        SupervisorLaunchCommand withBoots = SupervisorLaunchCommandLine.Resolve(
            new SupervisorClientLaunchOptions
            {
                PipeName = "TestPipe",
                MaxWorkers = 12,
                MaxConcurrentBoots = 6
            },
            processPathOverride: @"C:\tools\RevitWorkerPool.exe");
        Assert.That(withBoots.Arguments, Does.Contain("--max-concurrent-boots 6"));
        Assert.That(withBoots.Arguments, Does.Contain("--max-workers 12"));

        SupervisorLaunchCommand withoutBoots = SupervisorLaunchCommandLine.Resolve(
            new SupervisorClientLaunchOptions
            {
                PipeName = "TestPipe",
                MaxWorkers = 12
            },
            processPathOverride: @"C:\tools\RevitWorkerPool.exe");
        Assert.That(withoutBoots.Arguments, Does.Not.Contain("--max-concurrent-boots"));
    }

    [Test]
    public void SupervisorLaunchCommandLine_ForwardsHeartbeatSecondsWhenSpecified()
    {
        SupervisorLaunchCommand withHeartbeat = SupervisorLaunchCommandLine.Resolve(
            new SupervisorClientLaunchOptions
            {
                PipeName = "TestPipe",
                HeartbeatSeconds = 0
            },
            processPathOverride: @"C:\tools\RevitWorkerPool.exe");
        Assert.That(withHeartbeat.Arguments, Does.Contain("--heartbeat-seconds 0"));

        SupervisorLaunchCommand withoutHeartbeat = SupervisorLaunchCommandLine.Resolve(
            new SupervisorClientLaunchOptions
            {
                PipeName = "TestPipe"
            },
            processPathOverride: @"C:\tools\RevitWorkerPool.exe");
        Assert.That(withoutHeartbeat.Arguments, Does.Not.Contain("--heartbeat-seconds"));
    }

    [Test]
    public async Task WarmCommand_AmbientMaxConcurrentBootsMismatch_WarnsAndProceeds()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"SyntheticBootWarn_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string? prevEnv = Environment.GetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS");
        string pipeName = $"Synthetic_BootWarn_{Guid.NewGuid():N}";

        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);
            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());
            using var launcher = new StubWorkerProcessLauncher();

            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    MaxActiveWorkers = 8,
                    MaxConcurrentBoots = 4,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, ct) => supervisor.HandleIpcRequestAsync(req, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            Environment.SetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS", "10");
            using var warmOut = new StringWriter();
            using var warmErr = new StringWriter();
            int exitCode = await Program.RunCliAsync(
                new[] { "warm", "--version", "2026", "--count", "1", "--pipe-name", pipeName, "--no-shim", "--json" },
                stdout: warmOut,
                stderr: warmErr);
            Assert.That(exitCode, Is.EqualTo(0), warmErr.ToString());
            Assert.That(warmErr.ToString(), Does.Contain("maxConcurrentBoots=4"));
            Assert.That(warmErr.ToString(), Does.Contain("10"));
            WarmResult? res = JsonConvert.DeserializeObject<WarmResult>(warmOut.ToString().Trim());
            Assert.That(res!.Status!.MaxConcurrentBoots, Is.EqualTo(4));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS", prevEnv);
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public void TryParseRunArguments_UsesWatchdogDefaults_AndDecouplesBootTimeoutFromTimeoutSeconds()
    {
        Assert.That(
            Program.TryParseRunArguments(
                new[] { "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx" },
                out OneShotRunOptions? defaults,
                out string? defaultErr),
            Is.True,
            defaultErr);

        Assert.That(defaults!.BootTimeout, Is.EqualTo(TimeSpan.FromSeconds(120)));
        Assert.That(defaults.InactivityTimeout, Is.EqualTo(TimeSpan.FromSeconds(600)));
        Assert.That(defaults.ExecutionTimeout, Is.EqualTo(TimeSpan.FromSeconds(3600)));

        Assert.That(
            Program.TryParseRunArguments(
                new[]
                {
                    "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx",
                    "--timeout-seconds", "30",
                    "--inactivity-timeout-seconds", "90"
                },
                out OneShotRunOptions? shortHard,
                out string? shortErr),
            Is.True,
            shortErr);

        Assert.That(shortHard!.BootTimeout, Is.EqualTo(TimeSpan.FromSeconds(120)));
        Assert.That(shortHard.InactivityTimeout, Is.EqualTo(TimeSpan.FromSeconds(90)));
        Assert.That(shortHard.ExecutionTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
    }

    [TestCase("--inactivity-timeout-seconds", "0")]
    [TestCase("--inactivity-timeout-seconds", "-5")]
    [TestCase("--inactivity-timeout-seconds", "abc")]
    [TestCase("--timeout-seconds", "0")]
    [TestCase("--timeout-seconds", "-10")]
    [TestCase("--timeout-seconds", "xyz")]
    public async Task RunCliAsync_InvalidWatchdogTimeouts_ExitsWithCode2(string flag, string value)
    {
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();

        int exitCode = await Program.RunCliAsync(
            new[] { "run", "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", flag, value, "--json" },
            stdout: outWriter,
            stderr: errWriter);

        Assert.That(exitCode, Is.EqualTo(2));
        var payload = JObject.Parse(outWriter.ToString().Trim());
        Assert.That(payload["exitCode"]!.Value<int>(), Is.EqualTo(2));
        Assert.That(payload["error"]!.Value<string>(), Does.Contain(flag));
    }

    [TestCase("IsolatedDocMethods", ShardGranularity.IsolatedDocMethods)]
    [TestCase("isolateddocmethods", ShardGranularity.IsolatedDocMethods)]
    [TestCase("ThresholdMethods", ShardGranularity.ThresholdMethods)]
    [TestCase("FixtureOnly", ShardGranularity.FixtureOnly)]
    public void TryParseRunArguments_ParsesShardGranularityAndSplitThreshold(
        string rawGranularity,
        ShardGranularity expected)
    {
        bool ok = Program.TryParseRunArguments(
            new[]
            {
                "--version", "2026",
                "--assembly", "a.dll",
                "--trx", "a.trx",
                "--shard-granularity", rawGranularity,
                "--split-threshold-seconds", "45"
            },
            out OneShotRunOptions? options,
            out string? error);

        Assert.That(ok, Is.True, error);
        Assert.That(options!.ShardGranularity, Is.EqualTo(expected));
        Assert.That(options.SplitThresholdSeconds, Is.EqualTo(45));
    }

    [TestCase("--shard-granularity", "BogusMode")]
    [TestCase("--split-threshold-seconds", "0")]
    [TestCase("--split-threshold-seconds", "-5")]
    [TestCase("--split-threshold-seconds", "abc")]
    public async Task RunCliAsync_InvalidShardGranularityOrThreshold_ExitsWithCode2(string flag, string value)
    {
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();

        int exitCode = await Program.RunCliAsync(
            new[] { "run", "--version", "2026", "--assembly", "a.dll", "--trx", "a.trx", flag, value, "--json" },
            stdout: outWriter,
            stderr: errWriter);

        Assert.That(exitCode, Is.EqualTo(2));
        var payload = JObject.Parse(outWriter.ToString().Trim());
        Assert.That(payload["exitCode"]!.Value<int>(), Is.EqualTo(2));
        Assert.That(payload["error"]!.Value<string>(), Does.Contain(flag));
    }

    [Test]
    public async Task RunCliAsync_DefaultJsonRemainsSingleFlatLine_WithAllExpectedFields()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_DefaultJson_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = TestAssemblyCompiler.CompileToFile(
                Path.Combine(tempRoot, "DefaultJsonSuite.dll"),
                "DefaultJsonSuite",
                """
                using NUnit.Framework;
                namespace DefaultJsonSuite
                {
                    [TestFixture]
                    public class SampleFixture
                    {
                        [Test]
                        public void Pass() { }
                    }
                }
                """);

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            using var launcher = new StubWorkerProcessLauncher((server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = (req, emitTest, _) =>
                {
                    var t = new ricaun.NUnit.Models.TestModel
                    {
                        Name = "Pass",
                        FullName = "DefaultJsonSuite.SampleFixture.Pass",
                        Success = true,
                        Time = 5.0
                    };
                    emitTest(t);
                    return Task.FromResult(new ricaun.NUnit.Models.TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "DefaultJsonSuite",
                        Success = true,
                        Tests = new()
                        {
                            new()
                            {
                                Name = "SampleFixture",
                                FullName = "DefaultJsonSuite.SampleFixture",
                                Success = true,
                                Tests = new() { t }
                            }
                        }
                    });
                };
            });

            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            int exitCode = await Program.RunCliAsync(
                new[]
                {
                    "run", "--version", "2026", "--assembly", assemblyPath,
                    "--trx", Path.Combine(tempRoot, "out.trx"),
                    "--one-shot", "--no-shim", "--json"
                },
                launcherFactory: _ => launcher,
                discoveryOverride: discovery,
                stdout: outWriter,
                stderr: errWriter);

            Assert.That(exitCode, Is.EqualTo(0), errWriter.ToString());
            string[] lines = outWriter.ToString()
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines.Length, Is.EqualTo(1), "Default run --json must emit exactly one flat JSON line.");

            var obj = JObject.Parse(lines[0]);
            Assert.That(obj.ContainsKey("type"), Is.False, "Default run --json must not wrap in a streaming envelope.");
            foreach (string requiredField in new[] { "success", "exitCode", "version", "workerIds", "totalTests", "zeroMatches", "shimEnabled" })
            {
                Assert.That(obj.ContainsKey(requiredField), Is.True, $"Missing required field '{requiredField}'.");
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RunCliAsync_StreamProgress_EmitsNdjsonProgressEnvelopesFollowedByResultEnvelope(bool oneShot)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "RevitWorkerPool_StreamCli_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string revitDir = Path.Combine(tempRoot, "Autodesk", "Revit 2026");
            Directory.CreateDirectory(revitDir);
            File.WriteAllText(Path.Combine(revitDir, "Revit.exe"), string.Empty);

            string assemblyPath = TestAssemblyCompiler.CompileToFile(
                Path.Combine(tempRoot, "StreamCliSuite.dll"),
                "StreamCliSuite",
                """
                using NUnit.Framework;
                namespace StreamCliSuite
                {
                    [TestFixture]
                    public class SampleFixture
                    {
                        [Test]
                        public void Pass() { }
                    }
                }
                """);

            var discovery = new RevitInstallationDiscovery(
                () => new[] { Path.Combine(tempRoot, "Autodesk") },
                () => Array.Empty<UninstallRegistryEntry>());

            using var launcher = new StubWorkerProcessLauncher((server, _) =>
            {
                server.InitialIsBusy = false;
                server.ExecutionHandler = (req, emitTest, _) =>
                {
                    var t = new ricaun.NUnit.Models.TestModel
                    {
                        Name = "Pass",
                        FullName = "StreamCliSuite.SampleFixture.Pass",
                        Success = true,
                        Time = 5.0
                    };
                    emitTest(t);
                    return Task.FromResult(new ricaun.NUnit.Models.TestAssemblyModel
                    {
                        FileName = req.TestPathFile ?? string.Empty,
                        Name = "StreamCliSuite",
                        Success = true,
                        Tests = new()
                        {
                            new()
                            {
                                Name = "SampleFixture",
                                FullName = "StreamCliSuite.SampleFixture",
                                Success = true,
                                Tests = new() { t }
                            }
                        }
                    });
                };
            });

            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            int exitCode;

            if (oneShot)
            {
                exitCode = await Program.RunCliAsync(
                    new[]
                    {
                        "run", "--version", "2026", "--assembly", assemblyPath,
                        "--trx", Path.Combine(tempRoot, "out_oneshot.trx"),
                        "--one-shot", "--no-shim", "--json", "--stream-progress"
                    },
                    launcherFactory: _ => launcher,
                    discoveryOverride: discovery,
                    stdout: outWriter,
                    stderr: errWriter);
            }
            else
            {
                string pipeName = $"Synthetic_StreamCli_{Guid.NewGuid():N}";
                await using var supervisor = new WorkerPoolSupervisor(
                    new SupervisorOptions
                    {
                        PipeName = pipeName,
                        MaxActiveWorkers = 2,
                        CurrentLatestVersion = 2026,
                        IdleTimeout = TimeSpan.FromMinutes(25),
                        TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                    },
                    discovery,
                    launcher,
                    new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                    bundleLeaseFactory: _ => new NoOpDisposable());
                await using var ipcServer = new SupervisorIpcServer(
                    pipeName,
                    (req, onProgress, ct) => supervisor.HandleIpcRequestAsync(req, onProgress, ct));
                supervisor.AttachIpcServer(ipcServer);
                supervisor.Start();
                ipcServer.Start();

                exitCode = await Program.RunCliAsync(
                    new[]
                    {
                        "run", "--version", "2026", "--assembly", assemblyPath,
                        "--trx", Path.Combine(tempRoot, "out_sup.trx"),
                        "--pipe-name", pipeName, "--no-shim", "--json", "--stream-progress"
                    },
                    stdout: outWriter,
                    stderr: errWriter);
            }

            Assert.That(exitCode, Is.EqualTo(0), errWriter.ToString());
            string[] lines = outWriter.ToString()
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines.Length, Is.GreaterThanOrEqualTo(4), outWriter.ToString());

            var envelopes = new System.Collections.Generic.List<JObject>();
            foreach (string line in lines)
            {
                envelopes.Add(JObject.Parse(line));
            }

            // All lines except the last must be type=="progress"
            for (int i = 0; i < envelopes.Count - 1; i++)
            {
                Assert.That(envelopes[i]["type"]!.Value<string>(), Is.EqualTo("progress"));
                Assert.That(envelopes[i]["event"]?["kind"]?.Value<string>(), Is.Not.Null.And.Not.Empty);
            }

            var kinds = new System.Collections.Generic.HashSet<string>(
                envelopes.Take(envelopes.Count - 1).Select(e => e["event"]!["kind"]!.Value<string>()!));
            Assert.That(kinds, Does.Contain("plan"));
            Assert.That(kinds, Does.Contain("shardStarted"));
            Assert.That(kinds, Does.Contain("shardCompleted"));

            JObject finalEnv = envelopes[^1];
            Assert.That(finalEnv["type"]!.Value<string>(), Is.EqualTo("result"));
            JObject runResult = (JObject)finalEnv["runResult"]!;
            Assert.That(runResult["success"]!.Value<bool>(), Is.True);
            Assert.That(runResult["totalTests"]!.Value<int>(), Is.EqualTo(1));
            foreach (string requiredField in new[] { "success", "exitCode", "version", "workerIds", "totalTests", "zeroMatches", "shimEnabled" })
            {
                Assert.That(runResult.ContainsKey(requiredField), Is.True, $"Missing required field '{requiredField}' inside runResult.");
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Test]
    public void TryParseHeartbeatArguments_ValidatesRangeAndOptionalRunId()
    {
        Assert.That(Program.TryParseHeartbeatArguments(new[] { "--seconds", "0" }, out Program.HeartbeatCliOptions? zero, out string? err), Is.True, err);
        Assert.That(zero!.Seconds, Is.EqualTo(0));
        Assert.That(zero.RunId, Is.Null);

        Assert.That(Program.TryParseHeartbeatArguments(new[] { "--seconds", "3600", "--run-id", "run-123", "--json" }, out Program.HeartbeatCliOptions? full, out err), Is.True, err);
        Assert.That(full!.Seconds, Is.EqualTo(3600));
        Assert.That(full.RunId, Is.EqualTo("run-123"));
        Assert.That(full.JsonOutput, Is.True);

        Assert.That(Program.TryParseHeartbeatArguments(Array.Empty<string>(), out _, out _), Is.False);
        Assert.That(Program.TryParseHeartbeatArguments(new[] { "--seconds", "-1" }, out _, out _), Is.False);
        Assert.That(Program.TryParseHeartbeatArguments(new[] { "--seconds", "3601" }, out _, out _), Is.False);
        Assert.That(Program.TryParseHeartbeatArguments(new[] { "--seconds", "10", "--run-id", "   " }, out _, out _), Is.False);
    }

    [Test]
    public void TryParseHeartbeatSeconds_AcrossRunWarmAndSupervisor_DefaultsNullAndRejectsOutOfRange()
    {
        string[] baseRunArgs = { "--version", "2026", "--assembly", "a.dll", "--trx", "t.trx" };

        Assert.That(Program.TryParseRunArguments(baseRunArgs, out OneShotRunOptions? defaultRun, out string? err), Is.True, err);
        Assert.That(defaultRun!.HeartbeatSeconds, Is.Null);

        string[] overrideRunArgs = baseRunArgs.Concat(new[] { "--heartbeat-seconds", "15" }).ToArray();
        Assert.That(Program.TryParseRunArguments(overrideRunArgs, out OneShotRunOptions? overrideRun, out err), Is.True, err);
        Assert.That(overrideRun!.HeartbeatSeconds, Is.EqualTo(15));

        string[] zeroRunArgs = baseRunArgs.Concat(new[] { "--heartbeat-seconds", "0" }).ToArray();
        Assert.That(Program.TryParseRunArguments(zeroRunArgs, out OneShotRunOptions? zeroRun, out err), Is.True, err);
        Assert.That(zeroRun!.HeartbeatSeconds, Is.EqualTo(0));

        Assert.That(Program.TryParseRunArguments(baseRunArgs.Concat(new[] { "--heartbeat-seconds", "-1" }).ToArray(), out _, out _), Is.False);
        Assert.That(Program.TryParseRunArguments(baseRunArgs.Concat(new[] { "--heartbeat-seconds", "3601" }).ToArray(), out _, out _), Is.False);

        Assert.That(Program.TryParseWarmArguments(new[] { "--heartbeat-seconds", "20" }, out Program.WarmCliOptions? warm, out err), Is.True, err);
        Assert.That(warm!.HeartbeatSeconds, Is.EqualTo(20));
        Assert.That(Program.TryParseWarmArguments(new[] { "--heartbeat-seconds", "3601" }, out _, out _), Is.False);

        Assert.That(Program.TryParseSupervisorArguments(new[] { "--heartbeat-seconds", "0" }, out Program.SupervisorCliOptions? sup, out err), Is.True, err);
        Assert.That(sup!.HeartbeatSeconds, Is.EqualTo(0));
        Assert.That(Program.TryParseSupervisorArguments(new[] { "--heartbeat-seconds", "-5" }, out _, out _), Is.False);
    }

    [Test]
    public async Task RunCliAsync_Heartbeat_ValidatesStoppedOutOfRangeDraining_AndUpdatesLiveSupervisor()
    {
        string pipeName = $"Synthetic_HbCli_{Guid.NewGuid():N}";
        string tempRoot = Path.Combine(Path.GetTempPath(), $"SyntheticHbCli_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            // Out of range -> exit 2
            var badOut = new StringWriter();
            var badErr = new StringWriter();
            int badExit = await Program.RunCliAsync(
                new[] { "heartbeat", "--seconds", "4000", "--pipe-name", pipeName, "--json" },
                stdout: badOut,
                stderr: badErr);
            Assert.That(badExit, Is.EqualTo(2));
            Assert.That(JObject.Parse(badOut.ToString())["exitCode"]!.Value<int>(), Is.EqualTo(2));

            // Supervisor not running -> exit 2
            var stoppedOut = new StringWriter();
            var stoppedErr = new StringWriter();
            int stoppedExit = await Program.RunCliAsync(
                new[] { "heartbeat", "--seconds", "10", "--pipe-name", pipeName, "--json" },
                stdout: stoppedOut,
                stderr: stoppedErr);
            Assert.That(stoppedExit, Is.EqualTo(2));
            Assert.That(JObject.Parse(stoppedOut.ToString())["success"]!.Value<bool>(), Is.False);

            // Invalid --heartbeat-seconds on run -> exit 2
            var badRunOut = new StringWriter();
            var badRunErr = new StringWriter();
            int badRunExit = await Program.RunCliAsync(
                new[] { "run", "--version", "2026", "--assembly", "a.dll", "--trx", "t.trx", "--heartbeat-seconds", "9999", "--json" },
                stdout: badRunOut,
                stderr: badRunErr);
            Assert.That(badRunExit, Is.EqualTo(2));

            // Start live supervisor
            var discovery = new RevitInstallationDiscovery();
            using var launcher = new StubWorkerProcessLauncher();
            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    MaxActiveWorkers = 2,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, onProgress, ct) => supervisor.HandleIpcRequestAsync(req, onProgress, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            // Wait for AcceptLoopAsync to create the named pipe before running CLI
            DateTime readyDeadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < readyDeadline &&
                   await SupervisorIpcClient.TryPingAsync(pipeName, TimeSpan.FromMilliseconds(200)) is null)
            {
                await Task.Delay(10);
            }

            // Valid default update -> exit 0
            var okOut = new StringWriter();
            var okErr = new StringWriter();
            int okExit = await Program.RunCliAsync(
                new[] { "heartbeat", "--seconds", "12", "--pipe-name", pipeName, "--json" },
                stdout: okOut,
                stderr: okErr);
            Assert.That(okExit, Is.EqualTo(0), $"stdout={okOut} stderr={okErr}");
            JObject okJson = JObject.Parse(okOut.ToString());
            Assert.That(okJson["success"]!.Value<bool>(), Is.True);
            Assert.That(okJson["previousHeartbeatSeconds"]!.Value<int>(), Is.EqualTo(60));
            Assert.That(okJson["heartbeatSeconds"]!.Value<int>(), Is.EqualTo(12));

            // Text output mode -> exit 0
            var textOut = new StringWriter();
            var textErr = new StringWriter();
            int textExit = await Program.RunCliAsync(
                new[] { "heartbeat", "--seconds", "0", "--pipe-name", pipeName },
                stdout: textOut,
                stderr: textErr);
            Assert.That(textExit, Is.EqualTo(0), textErr.ToString());
            Assert.That(textOut.ToString(), Does.Contain("12s -> 0s"));

            // Drain supervisor -> heartbeat rejects with exit 2
            await supervisor.DrainAsync(DrainMode.Force, CancellationToken.None);
            var drainedOut = new StringWriter();
            var drainedErr = new StringWriter();
            int drainedExit = await Program.RunCliAsync(
                new[] { "heartbeat", "--seconds", "10", "--pipe-name", pipeName, "--json" },
                stdout: drainedOut,
                stderr: drainedErr);
            Assert.That(drainedExit, Is.EqualTo(2));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private sealed class FakeDesktopLockProbe : IDesktopLockProbe
    {
        private readonly DesktopLockProbeResult _result;

        public FakeDesktopLockProbe(DesktopLockProbeResult result)
        {
            _result = result;
        }

        public DesktopLockProbeResult Probe() => _result;
    }

    [Test]
    public async Task RunCliAsync_MaxConcurrentBoots_ExplicitSetsLiveCap_AmbientEnvWarnsOnly()
    {
        string pipeName = $"Synthetic_BootCapCli_{Guid.NewGuid():N}";
        string tempRoot = Path.Combine(Path.GetTempPath(), $"SyntheticBootCapCli_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string? prevEnv = Environment.GetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS");
        try
        {
            var discovery = new RevitInstallationDiscovery();
            using var launcher = new StubWorkerProcessLauncher();
            await using var supervisor = new WorkerPoolSupervisor(
                new SupervisorOptions
                {
                    PipeName = pipeName,
                    MaxActiveWorkers = 8,
                    MaxConcurrentBoots = 4,
                    ShimEnabled = true,
                    CurrentLatestVersion = 2026,
                    IdleTimeout = TimeSpan.FromMinutes(25),
                    TimingCacheDirectory = Path.Combine(tempRoot, "timing_cache")
                },
                discovery,
                launcher,
                new RevitWorkerPool.Pipe.RevitPipeTestClientFactory(),
                bundleLeaseFactory: _ => new NoOpDisposable());
            await using var ipcServer = new SupervisorIpcServer(
                pipeName,
                (req, onProgress, ct) => supervisor.HandleIpcRequestAsync(req, onProgress, ct));
            supervisor.AttachIpcServer(ipcServer);
            supervisor.Start();
            ipcServer.Start();

            // Wait for AcceptLoopAsync to create the named pipe before running CLI
            DateTime readyDeadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < readyDeadline &&
                   !ricaun.NamedPipeWrapper.NamedPipeUtils.PipeFileExists(pipeName))
            {
                await Task.Delay(25);
            }

            // 1. Ambient env mismatch warns without updating running supervisor boot cap.
            Environment.SetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS", "6");
            using var warnOut = new StringWriter();
            using var warnErr = new StringWriter();
            int warnExit = await Program.RunCliAsync(
                new[] { "warm", "--version", "2026", "--count", "1", "--pipe-name", pipeName, "--json" },
                stdout: warnOut,
                stderr: warnErr);
            Assert.That(warnExit, Is.EqualTo(2).Or.EqualTo(0));
            Assert.That(warnErr.ToString(), Does.Contain("maxConcurrentBoots=4"));
            Assert.That(warnErr.ToString(), Does.Contain("requested maxConcurrentBoots=6"));
            Assert.That(supervisor.GetStatus().MaxConcurrentBoots, Is.EqualTo(4));

            // 2. Explicit CLI --max-concurrent-boots updates running supervisor boot cap without warning.
            Environment.SetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS", null);
            using var setOut = new StringWriter();
            using var setErr = new StringWriter();
            _ = await Program.RunCliAsync(
                new[] { "warm", "--version", "2026", "--count", "1", "--max-concurrent-boots", "7", "--pipe-name", pipeName, "--json" },
                stdout: setOut,
                stderr: setErr);
            Assert.That(supervisor.GetStatus().MaxConcurrentBoots, Is.EqualTo(7));
            Assert.That(setErr.ToString(), Does.Not.Contain("proceeding with active supervisor boot cap"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("SYNTHETIC_WORKER_POOL_MAX_CONCURRENT_BOOTS", prevEnv);
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private sealed class DelegateSupervisorLauncher : ISupervisorLauncher
    {
        private readonly Func<SupervisorClientLaunchOptions, SupervisorLaunchResult> _launch;

        public DelegateSupervisorLauncher(Func<SupervisorClientLaunchOptions, SupervisorLaunchResult> launch)
        {
            _launch = launch;
        }

        public SupervisorLaunchResult Launch(
            SupervisorClientLaunchOptions options,
            Action<string>? diagnosticLogger = null) => _launch(options);
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
