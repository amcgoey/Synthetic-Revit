---
name: revit-tests
description: Run any Synthetic test suite (Logic Tests or live Revit Tests) via test_executor.py and the Worker Pool. Use whenever running, verifying, filtering, or troubleshooting tests, scaling workers (1-8), running TDD loops, or choosing shared Revit test fixtures.
---

# Revit Testing Playbook (`revit-tests`)

Run **Logic Tests** and live **Revit Tests** via [test_executor.py](scripts/test_executor.py). Concurrent runs stay isolated from each other and from interactive Revit sessions through per-target MSBuild isolation, **Add-In Bootstrap** ([ADR 0018](../../../../../docs/adr/0018-universal-add-in-bootstrap-manifest-routing-and-studio-deployment.md)), the **Worker Pool** and **Clean-Launch Shim** ([ADR 0030](../../../../../docs/adr/0030-clean-standby-worker-pool-and-clean-launch-shim.md)), and automatic `--assert-clean` journal gating ([revit-journal-telemetry](../revit-journal-telemetry/SKILL.md), [ADR 0026](../../../../../docs/adr/0026-revit-journal-telemetry-strategy.md)).

## 1. Canonical 3-Step Execution Order

Under the global `tdd` skill (see [testing-tdd.md](../../../../../docs/agents/testing-tdd.md)), run every step through `test_executor.py` from fastest headless feedback to full cross-version validation. Direct `dotnet test` against live `Synthetic.RevitTests.*` projects is blocked by MSBuild target `SyntheticRequireTestExecutor` (error `SYN003` in [tests/Directory.Build.targets](../../../../../tests/Directory.Build.targets)) unless `SYNTHETIC_TEST_EXECUTOR=1` (set on child `env=` dicts by `test_executor.py`), `-p:AllowDirectRevitTest=true`, or `-p:BuildingInsideVisualStudio=true` is present.

1. **Step 1 — Logic Tests:** Run headless unit and architecture checks (`Synthetic.LogicTests` across `net48`, `net8.0-windows8.0`, and `net10.0-windows8.0`):
   ```powershell
   python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version Logic
   ```
2. **Step 2 — Latest Revit Tests:** Run live **Revit Tests** for `CURRENT_LATEST_VERSION` in [revit-config.md](../../../../../docs/agents/revit-config.md) (`2027`):
   ```powershell
   python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version 2027
   ```
3. **Step 3 — Multi-Version Revit Tests:** Omit `--version` (or pass a comma-separated list such as `--version 2025,2026,2027`) in a single command. `test_executor.py` runs headless targets first, then executes all selected **Revit Versions** concurrently in **Worker Pool** mode with isolated per-target builds, printing `[TESTS] Revit <Ver>: ...` lines as each version finishes and one combined Markdown summary. Consult [revit-multi-versions](../revit-multi-versions/SKILL.md) for cross-version API or `#if` fixes:
   ```powershell
   python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py
   ```

**Completion criterion:** `test_executor.py` exits `0` after parsing `.trx` results with zero NUnit failures and passing `--assert-clean` verification on every worker **Revit Journal**.

## 2. Declaring What to Test & Typed Categories

Declare *what* to test using `--version`, `--filter`, `--category`, and `--framework` from the repository root (requires `.NET 10.0` SDK `10.0.100+`; `test_executor.py` runs a fail-fast SDK preflight). Run multi-version checks as one comma-separated or omitted-`--version` command so `test_executor.py` and the **Worker Pool** handle multi-version parallelism, fixture sharding, and detached worker lifecycle automatically:

```powershell
# Headless Logic Tests (all TFMs or one TFM)
python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version Logic
python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version Logic --framework net48

# Single or multi-version live Revit Tests (Worker Pool shards and runs versions concurrently)
python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version 2027 --category RevitAdapter --filter StandardSerializationEngine
python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version 2025,2026,2027 --category RevitSmoke
```

Run `python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --help` for the full CLI flag reference (including `--fail-fast`, `--shards`, `--max-workers <1-8>`, `--max-concurrent-boots <1-16>`, `--allow-empty`, `--no-auto-upgrade`, `--no-shim`, and `--no-pool --allow-visible-revit`). Filtered or targeted runs that match `0` tests fail fast unless `--allow-empty` is passed (filtered headless `Logic` targets and pre-skipped `0`-match Revit targets abort before booting Revit; journal gating still runs whenever a worker booted).

### Typed `[Category]` Attributes ([TypedCategoryAttributes.cs](../../../../../tests/Fixtures/Shared/TypedCategoryAttributes.cs))

| Category / Attribute | Target Project | Scope & Lifecycle |
| :--- | :--- | :--- |
| `Unit` (`[UnitTest]`) | [Synthetic.LogicTests](../../../../../tests/Projects/Synthetic.LogicTests/Synthetic.LogicTests.csproj) | Pure `Core/` / `Logic/` tests (including STA WPF layout/theme tests) with zero Revit process dependency. |
| `Architecture` (`[ArchitectureTest]`) | [Synthetic.LogicTests](../../../../../tests/Projects/Synthetic.LogicTests/Synthetic.LogicTests.csproj) | Single-parse Roslyn and XML/JSON `FitnessRule` gates enforcing partitions, 4-band DAG, registry parity, and allowlist ratchets ([ArchitectureFitnessTests](../../../../../tests/Architecture/Logic/ArchitectureFitnessTests.cs), [ADR 0029](../../../../../docs/adr/0029-isomorphic-test-mirror-and-architecture-fitness-guardrails.md)). |
| `RevitSmoke` (`[RevitSmokeTest]`) | `Synthetic.RevitTests.<Year>` | Minimal live Revit host checks (assembly load, ribbon wiring, `ExternalEvent`, BAML `Window.Show()`). |
| `RevitAdapter` (`[RevitAdapterTest]`) | `Synthetic.RevitTests.<Year>` | Live Revit API/adapter tests executing inside rolled-back `TransactionGroup`s against a cached baseline document. |
| `RevitIsolatedDoc` (`[RevitIsolatedDocTest]`) | `Synthetic.RevitTests.<Year>` | Live Revit tests opening temp copies of `.rvt`/`.rfa` fixtures, `EditFamily`/`LoadFamily`, or linked models. |
| `Quarantine` (`[QuarantineTest]`) | Any `Synthetic.LogicTests` or `Synthetic.RevitTests.<Year>` | Quarantined suites for confirmed upstream Autodesk defects (pair with `[Explicit]` in live Revit projects). |

## 3. Worker Pool, Tooling Build, & Clean-Launch Guarantees

Pool architecture, live scaling (`1–8`), RAM admission, makespan-aware sharding, pre-pipe retry, narrow deterministic cold fallback, read-share coercion, and detached supervisor lifecycle are specified in [ADR 0030](../../../../../docs/adr/0030-clean-standby-worker-pool-and-clean-launch-shim.md) (including the Spec #256, Spec #423, Auto-Balancing, and Install-Directory Read-Share Coercion and Pool Cap Tuning Addenda); inspect `tools/bin/RevitWorkerPool/RevitWorkerPool.exe --help` for standalone CLI options.

- **Cross-worktree discovery & mutex-locked auto-build:** `Logic` always runs headlessly via `dotnet test`. For **Revit Tests**, `test_executor.py` probes `SYNTHETIC_WORKER_POOL_CMD`, then the local worktree, then the main git worktree (via `git rev-parse --git-common-dir`), requiring all 3 artifacts in `tools/bin/RevitWorkerPool/`: `RevitWorkerPool.exe`, `RevitCleanShim.dll`, and `RevitCleanLauncher.dll`. When absent, `test_executor.py` acquires `Local\Synthetic_WorkerPoolBuild` and runs `tools/build.ps1` once in the main checkout (treating `WAIT_ABANDONED` or missing artifacts as incomplete and staging atomically).
- **Binary/protocol skew diagnostic:** If an invoked pool binary rejects a CLI flag or omits expected JSON fields (`success`, `exitCode`, `version`, `workerIds`, `totalTests`, `zeroMatches`, `shimEnabled`), `test_executor.py` emits a `WORKER POOL BINARY/PROTOCOL SKEW` `🚨` banner pointing to `tools/build.ps1`.
- **Live worker cap scaling (`scale`, `--max-workers <1-8>`):** Host-wide default active cap is `8`, configurable `1–8` (`AdmissionFloor = 4`). Default `MaxConcurrentBoots` cap is `min(ActiveCap, 4)`, overridable via `--max-concurrent-boots <1-16>`. Explicit `--max-workers <1-8>` on `test_executor.py`, `RevitWorkerPool.exe run`, or `warm`, or standalone `RevitWorkerPool.exe scale --max-workers <1-8>`, resizes a running supervisor live via `setMaxWorkers` IPC (raising wakes queued runs immediately; lowering finishes active runs, preserves `ReadyStandby`, trims only surplus lookahead/unassigned booting workers, and gates new dispatches; `scale` exits `2` when stopped or draining). Ambient `SYNTHETIC_WORKER_POOL_MAX_WORKERS` only warns on mismatch without resizing sibling runs.
- **Pre-pipe boot crash auto-retry & `lockedDesktop` detection:** `WorkerPoolSupervisor` retries pre-pipe worker exits (such as Revit 2027 `-1073740791` / `0xC0000409`) up to `2` times (`3` total attempts) with `2s` `BootCts`-cancellable backoff, rotating `WorkerId` (`<base>_retry<N>`) and releasing `StartupGateMutex` before backoff (`LaunchAsync` throws fail with zero retry). `IDesktopLockProbe` sets `lockedDesktop: true` in pool JSON output across timeout paths (`pre-pipe`, `IsBusy`, supervisor timeout, `StartupBootProtector`, `WarmAsync`, `OneShotTestRunner`), blocking cold fallback and emitting a `🚨` banner to unlock the interactive Windows session.
- **Narrow deterministic cold fallback & manual bypass guard:** `test_executor.py` owns fallback; it falls back sequentially to cold `--no-build` execution under **Startup Gate** only on eligible boot/pipe exhaustion when `lockedDesktop` is false, partial shard journals are clean, and no **Clean-Launch Shim** or `DrainingWhenIdle` error occurred (all other failures fail closed). Manual `--no-pool` requires `--allow-visible-revit` (bare `--no-pool` fails CLI parsing) because cold runs launch *visible*, unshimmed Revit windows on `WinSta0\Default`.
- **Standalone tooling build:** Compile `tools/RevitWorkerPool.sln`, publish `tools/bin/RevitWorkerPool/RevitWorkerPool.exe`, and compile + Authenticode-sign (`CN=Synthetic`) the native Detours **Clean-Launch Shim** binaries via [tools/build.ps1](../../../../../tools/build.ps1) (drains an idle supervisor safely and stages outputs atomically):
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1
  ```
- **Per-worker secondary desktop & fail-closed Clean-Launch Shim:** Shimmed workers isolate `.addin` / `ApplicationPlugins` visibility, virtualize `AddInsSettings.json` / `AdminSettings.json` per worker PID, run on a dedicated secondary `WinSta0\<WorkerDesktop>` desktop (zero flash, taskbar, or focus leakage on `WinSta0\Default`), and fail closed (`exit 2` in `RevitWorkerPool.exe`, `exit 1` in `test_executor.py`) on injection, signature, or mode mismatch. Pass `--no-shim` (or `--no-pool --allow-visible-revit`) only when unshimmed execution under **Startup Gate** is explicitly required (preflight also emits a read-only warning for legacy machine-wide `Synthetic*.addin` entries whose `<FullClassName>` differs from `Synthetic.Bootstrap.BootstrapApp`).
- **🚨 Warning banner verbatim-quoting rule:** Both `test_executor.py` and `RevitWorkerPool.exe` emit bordered UTF-8 `🚨 WARNING:` banners (with `Reason:` and `Action:` lines) for manual `--no-pool --allow-visible-revit`, `--no-shim`, automatic cold fallback, auto-build failure, `lockedDesktop`, and binary/protocol skew. Whenever any `🚨` banner appears in tool output, **quote the entire banner verbatim in your response to the user** instead of summarizing or omitting it.

## 4. Shared Fixtures & State Management

State-management design rationale lives in [ADR 0001](../../../../../docs/adr/0001-hybrid-state-management-for-revit-tests.md). Test workers set `SYNTHETIC_TEST_WORKER=1` so [`BootstrapApp`](../../../../../src/Synthetic.Bootstrap/BootstrapApp.cs) skips payload loading while `ricaun.NUnit` loads the isolated test build. Inherit from the shared base class matching the test's isolation profile:

- **[`RevitTemplateRollbackFixture`](../../../../../tests/Fixtures/Revit/RevitTemplateRollbackFixture.cs) (`[RevitAdapterTest]`):**
  - Caches one baseline `Document` per `[TestFixture]` across `[OneTimeSetUp]` / `[OneTimeTearDown]` (`BaselineKind`: `MetricProject`, `ImperialProject`, `TestTemplateCopy`, or `None`—compatible with `ricaun.NUnit 1.5.0`, which injects `UIApplication` into `[OneTimeSetUp]` and omits `[SetUpFixture]`).
  - Invokes worker initializers [`HostSettingsRegistrar.EnsureRegistered()`](../../../../../src/Platform/Host/Addin/HostSettingsRegistrar.cs) and [`TestWorkerJournalMarker.EnsureWritten(uiapp)`](../../../../../tests/Fixtures/Revit/TestWorkerJournalMarker.cs) in `[OneTimeSetUp]`.
  - Executes database writes inside `WithRolledBackDocument(...)` / `WithRolledBackDocumentPair(...)` via [`DocumentTransactionExtensions.ExecuteRolledBackGroup`](../../../../../src/Platform/Revit/Addin/DocumentTransactionExtensions.cs), recreates invalidated documents (`doc == null || !doc.IsValidObject || doc.IsModifiable`), and asserts `app.Documents.Size == initialDocCount` in `[OneTimeTearDown]`.
- **[`RevitIsolatedDocumentFixture`](../../../../../tests/Fixtures/Revit/RevitIsolatedDocumentFixture.cs) (`[RevitIsolatedDocTest]`):**
  - Runs the same worker initializers in `[OneTimeSetUp]` and creates a run root under `%TEMP%\SyntheticRevitTestDocs\<RunGuid>\`.
  - Copies `.rvt`/`.rfa` fixtures into per-test `%TEMP%\SyntheticRevitTestDocs\<RunGuid>\<TestId>\` via `OpenIsolatedModelCopy(...)` / `OpenIsolatedTestTemplateCopy(...)` (preserving tracked assets on disk), tracks opened or created documents with `TrackDocument(doc)` / `NewTrackedProjectDocument(...)`, closes tracked documents (`doc.Close(false)`) and deletes the per-test directory in `[TearDown]`, and asserts `app.Documents.Size == initialDocCount` in `[OneTimeTearDown]`.
- **Standalone `[RevitSmokeTest]` fixtures:** Call `HostSettingsRegistrar.EnsureRegistered()` and `TestWorkerJournalMarker.EnsureWritten(uiapp)` in `[OneTimeSetUp]` and assert `app.Documents.Size == initialDocCount` in `[OneTimeTearDown]`.

## 5. Build Isolation, Trust Leases, & Journal Gating

- **Per-target MSBuild & temp isolation:** Each invocation generates `<RunId>` (`YYYYMMDD_HHMMSS_<pid>_<hex>`) and builds each target inside its own `<RunBuildRoot>\<TargetKey>` subfolder (`%TEMP%\SyntheticBuilds\<RunId>\<TargetKey>`, passed via `/p:SyntheticIsolatedBuildRoot=...` and `/p:SyntheticRunId=<RunId>`; [tests/Directory.Build.props](../../../../../tests/Directory.Build.props), [src/Directory.Build.props](../../../../../src/Directory.Build.props), [tests/Directory.Build.targets](../../../../../tests/Directory.Build.targets)), preserving `output/Synthetic/` and **Local Deployment** (`%APPDATA%\Autodesk\Revit\Addins\`). Logs and `.trx` reports write to `tests/TestResults/<RunId>/` (latest 10 runs kept). Passing runs remove `<RunBuildRoot>` and `%TEMP%\RevitTest\*<RunId>*`; failing runs preserve `<RunBuildRoot>` for inspection.
- **Persistent `CodeSigning` & shared bundle lease:** [guid_whitelister.py](scripts/guid_whitelister.py) writes permanent `REG_DWORD=1` entries in `HKCU\Software\Autodesk\Revit\Autodesk Revit <ver>\CodeSigning` across add-in and `ApplicationPlugins` roots (`%APPDATA%`, `%ProgramData%`, and `%ProgramFiles%\Autodesk\ApplicationPlugins`). Active workers coordinate `%APPDATA%\Autodesk\ApplicationPlugins\ricaun.RevitTest.Application.bundle\PackageContents.xml` via `Local\Synthetic_RicaunBundleLease`.
- **Ascending `TestTemplate` preflight (`--no-auto-upgrade`):** Before building live **Revit Tests**, `test_executor.py` checks `tests/Assets/test_models/TestTemplate<Year>.rvt` sequentially in ascending **Revit Version** order and upgrades missing templates via `tools/RevitModelUpgrader/revit_model_upgrader.py` under a Win32 mutex (leaving `INC Standards` models untouched). Pass `--no-auto-upgrade` to fail fast instead.
- **Automatic per-shard & cold journal gating:**
  - **Worker Pool runs:** **Add-In Bootstrap** ([BootstrapApp.cs](../../../../../src/Synthetic.Bootstrap/BootstrapApp.cs)) emits `SYNTHETIC_WORKER_ID:<WorkerId>` into each **Standby Worker**'s **Revit Journal** (`TestWorkerJournalMarker` fallback). `test_executor.py` gates every returned `WorkerId` via [revit_journal_tool.py](../revit-journal-telemetry/scripts/revit_journal_tool.py) (`--version <ver> --worker-id <WorkerId> --assert-clean`).
  - **Cold runs (`--no-pool --allow-visible-revit` or automatic cold fallback):** `test_executor.py` snapshots `tests/TestResults/<RunId>/known_journals_<ver>.json` pre-launch (with `_cold_fallback` suffix on automatic fallback), sets `SYNTHETIC_TEST_RUN_ID=<RunId>`, terminates only that worker's PID tree on `660` s timeout, and gates via `--version <ver> --run-id <run_id> --known-journals-file <snapshot_path> --assert-clean`.
  - Any matching `.dmp` **Crash Dump**, orphaned open API transaction, or unhandled `Synthetic.*` / `SyntheticTests.*` exception fails the run even when NUnit passes. Use [revit-journal-telemetry](../revit-journal-telemetry/SKILL.md) to inspect dirty runs.
