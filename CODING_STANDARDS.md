# Synthetic Coding Standards

Authoritative architecture, design, and review rules across `Synthetic.Core` (`net48;net8.0-windows8.0;net10.0-windows8.0`, C# 9.0), `Synthetic<Year>` (`2023–2027`), and `tests/` (see [GLOSSARY.md](GLOSSARY.md) for domain vocabulary and [revit-config.md](docs/agents/revit-config.md) for `CURRENT_LATEST_VERSION`).

## 1. Canonical Patterns (10)

For 4-category Revit dependency deepening and worked C# seam examples (`Harvest -> Pure Plan -> Atomic Apply`, `Seam CQS`, `Typed Outcome Object`), read [seam-patterns.md](docs/agents/seam-patterns.md).

### 1. Vertical Slice + Single-Seam Adapter
([ADR 0027](docs/adr/0027-tiered-vertical-slice-architecture-and-seam-cqs.md), [ADR 0028](docs/adr/0028-hybrid-synthetic-core-assembly-and-colocated-partitions.md), [revit-multi-versions](.agents/plugins/revit-development/skills/revit-multi-versions/SKILL.md))

- Co-locate pure C# in `Core/` (`Synthetic.Core`) and Revit/XAML in `Addin/` (`Synthetic<Year>`) under `src/{Features/<Slice>, RevitDOM, Platform/<Submodule>}/`.
- Omit `.Core`/`.Addin` from slice namespaces (`Synthetic.<Root>.<Slice>`), use distinct cross-assembly static names (`CS0433` prevention), and keep `CURRENT_LATEST_VERSION` ([revit-config.md](docs/agents/revit-config.md)) in unconditioned `#else` blocks.
- **Direct Slices** (`Diagnostics`, `ViewManagement`, `Worksets`, `FamilyManagement`, `MaterialManagement`) execute in `Addin/Commands/` + `Addin/Utilities/` (plus slice settings tabs in `Addin/Settings/`) without pass-through adapters.
- **Interactive Slices** (`DetailItemFactory`, `MergeDuplicates`, `MultiModelPdfExport`, `SheetIndex`, `SharedCoordinates`, `ShadowStudy`, `StandardsManagement`, migrating slices) isolate all Revit API access behind one narrow `I<Slice>Adapter` in `Core/Adapters/`, implemented by `Revit<Slice>Adapter` (`Addin/`) and `Fake<Slice>Adapter` (`tests/Fixtures/Shared/`).
- Enforce the 4-band acyclic DAG (`Features` -> `Domain` -> `RevitDOM` -> `Platform/{Settings, UI, Revit, IO}`), isolate `Platform/Host`, and graduate shared code to `src/Domain/` only when `>= 2` sub-modules each serve `>= 2` slices.
- Route shared Revit SDK primitives and multi-version conversions through `src/Platform/Revit/` per **Pattern 10** (ID/enum conversions enforced by Rule 14).

### 2. Harvest -> Pure Plan -> Atomic Apply
([ADR 0021](docs/adr/0021-decouple-mergeanalysisengine-into-pure-poco-engine-and-duplicate-candidate-harvesting.md), [ADR 0023](docs/adr/0023-transform-based-shared-site-link-repositioning-and-single-adapter-seam.md), [ADR 0025](docs/adr/0025-non-mutating-shadow-study-export-and-base-ratio-multiply-compositing.md))

- Harvest live Revit state at `I<Slice>Adapter` into immutable `Core/` snapshots/POCOs (e.g., `SheetIndexSnapshot`, **Duplicate Candidate Harvesting**).
- Compute schedules, coordinate transforms, matrices, or diffs headlessly in `Core/` (**Logic Tests** across `net48`, `net8.0-windows8.0`, and `net10.0-windows8.0`).
- Apply the resulting plan atomically at the adapter seam.

### 3. Seam CQS (Command–Query Separation)
([ADR 0027](docs/adr/0027-tiered-vertical-slice-architecture-and-seam-cqs.md))

- Keep `I<Slice>Adapter` queries side-effect-free, returning immutable DTOs or snapshots (`LoadProjectSnapshot`, `GetLoadedLinkedModels`, `GetEligibleViews`).
- Pass pure request objects/plans to adapter commands and mutate Revit solely inside guarded `DocumentTransactionExtensions` scopes.

### 4. Typed Outcome Object
([ADR 0027](docs/adr/0027-tiered-vertical-slice-architecture-and-seam-cqs.md))

- Return structured outcome POCOs (`SheetIndexExportOutcome`, `SyncSharedSitesSummary`, `RepositionLinksSummary`, `RawFrameExportResult`, `RedirectionResultModel`, `FailureProcessingReport`) from workflows and adapters.
- Keep presentation decisions (`ExportCompletionWindow`, summary windows, NUnit assertions) in callers (`IExternalCommand` or ViewModels), never in adapters or handlers.

### 5. Pure DI at Entry Points
([ADR 0027](docs/adr/0027-tiered-vertical-slice-architecture-and-seam-cqs.md), [revit-wpf-mvvm](.agents/plugins/revit-development/skills/revit-wpf-mvvm/SKILL.md))

- Construct concrete adapters, `Platform/UI` prompt/dialog adapters, and ViewModels via plain constructors inside `IExternalCommand.Execute` and `HostSettingsRegistrar.EnsureRegistered()`.
- Use explicit `ViewModelBase` and `RelayCommand` (`src/Platform/UI/Core/`) across `net48` C# 9.0 and `net8.0+` without IoC containers or source-generator MVVM packages; when authoring or reviewing WPF `.xaml` views, follow [Synthetic_UI_Theme_Specification.md](docs/Synthetic_UI_Theme_Specification.md).

### 6. Transaction + Failure Guard
([revit-transactions](.agents/plugins/revit-development/skills/revit-transactions/SKILL.md), [revit-failure-handling](.agents/plugins/revit-development/skills/revit-failure-handling/SKILL.md))

- Elevate `DocumentTransactionExtensions.ExecuteCommittedBatchGroup` (supports `Func<bool>` / `Func<Document, bool>` returning `false` for clean rollback) or `ExecuteRolledBackGroup` (unconditional `finally` rollback for exports/probes) to `IExternalCommand`, `IExternalEventHandler`, or `Revit<Slice>Adapter`; keep helper modules transaction-agnostic.
- Pass an explicit non-null `IFailuresPreprocessor` (`FailurePipelines.ObserveOnly()`, `Purge()`, or `SuppressConstraints()`) to every `ExecuteTransaction` / `CreateTransaction`.
- Reserve `FailurePipelines.DeleteAllWarningsRecorded()` strictly for explicitly approved specs/ADRs, surfacing `FailureProcessingReport` in the **Typed Outcome Object**.

### 7. Coalesced `ExternalEvent` Dispatcher Contract
([ADR 0027](docs/adr/0027-tiered-vertical-slice-architecture-and-seam-cqs.md), [revit-external-events](.agents/plugins/revit-development/skills/revit-external-events/SKILL.md))

- For modeless windows (exemplified by [CmdMergeDuplicates.cs](src/Features/MergeDuplicates/Addin/Commands/CmdMergeDuplicates.cs) and [CmdProjectStandards.cs](src/Features/StandardsManagement/Addin/Commands/CmdProjectStandards.cs)), `IExternalCommand.Execute` tracks one `_windowInstance` (`Focus()` if `IsLoaded`, cleared on `Closed`), constructs one `CoalescedExternalEventDispatcher<TAdapter>` (`Platform/UI/Addin/`) with `DocumentBindingMode.PinnedDocument` (or `ActiveDocument`), injects `ICoalescedRevitDispatcher<TAdapter>` into the `Core/` ViewModel, and disposes it deterministically on `window.Closed`.
- `ICoalescedRevitDispatcher<TAdapter>` enforces single-active-turn + single-pending-slot coalescing (`RevitDispatchMode.RejectIfBusy` for writes, `RevitDispatchMode.CoalesceLatest` for reads), validates document binding before binding `TAdapter`, marshals `RevitDispatchOutcome<TOutcome>` back to WPF, and logs unhandled turn faults as single-line `[DISPATCH_FAULT]` journal comments.
- Keep zero modal dialogs inside handlers or ViewModels; for modal workflows (`ShowDialog()`), run synchronously in `IExternalCommand.Execute` with `ProgressCoordinator` instead of `ExternalEvent`.

### 8. Explicit Descriptor Registry (`N >= 4`)
([ADR 0024](docs/adr/0024-unified-internal-standardtyperegistry-and-composite-class-routing.md), [ADR 0028](docs/adr/0028-hybrid-synthetic-core-assembly-and-colocated-partitions.md))

- Centralize `>= 4` peer dispatch, metadata, or filtering variants in explicit descriptor tables instead of parallel switches or reflection discovery:
  - **RevitDOM** type metadata & Revit bindings: `StandardTypeMetadataRegistry` (`Core`) + `StandardTypeRegistry` (`Addin`).
  - Ribbon & **Settings Dashboard** descriptors: `ribbon_config.json` + `RibbonItemFilter`, and `SettingsModuleRegistry` + `SettingsTabRegistry`.

### 9. Single-Field JSON Settings + Local User Prefs
([ADR 0025](docs/adr/0025-non-mutating-shadow-study-export-and-base-ratio-multiply-compositing.md), [revit-extensible-storage](.agents/plugins/revit-development/skills/revit-extensible-storage/SKILL.md))

- Persist project-stored **Firmwide Settings** (`ISettingModule` with parameterless headless `IsValid()`) through `SyntheticSettingsJsonSchema` (`JsonData` + `ModuleKey` string fields on `DataStorage`).
- Maintain 1-to-1 `ModuleKey` parity across concrete `ISettingModule` types, `HostSettingsRegistrar`, and `SyntheticSettings.template.json` (`SyncSettings` excluded from template).
- Store machine-local **Local User Preferences** (last folder, pixel widths, toggles) under `%APPDATA%\Synthetic\` (`ShadowStudyUserPrefsStore`) outside the model so normal runs leave Undo history clean.

### 10. Platform/Revit Extension Helpers
([revit-platform-helpers](.agents/plugins/revit-development/skills/revit-platform-helpers/SKILL.md))

- Inspect `src/Platform/Revit/{Core,Addin}/` live before authoring Revit SDK helpers (zero cached method lists); route `ElementId`, `WorksetId`, and built-in enum conversions through [ElementIdExtensions.cs](src/Platform/Revit/Addin/ElementIdExtensions.cs), [WorksetIdExtensions.cs](src/Platform/Revit/Addin/WorksetIdExtensions.cs), and [BuiltInIdHelper.cs](src/Platform/Revit/Addin/BuiltInIdHelper.cs), family loading/lifecycle/workset checkout/activation through [FamilyLoadOptions.cs](src/Platform/Revit/Addin/FamilyLoadOptions.cs), [FamilyEditScope.cs](src/Platform/Revit/Addin/FamilyEditScope.cs), [FamilyDocumentExtensions.cs](src/Platform/Revit/Addin/FamilyDocumentExtensions.cs), [WorksetCheckoutPolicy.cs](src/Platform/Revit/Core/WorksetCheckoutPolicy.cs), and [FamilySymbolExtensions.cs](src/Platform/Revit/Addin/FamilySymbolExtensions.cs), and `TransactionGroup` nesting checks through `DocumentTransactionExtensions.HasOpenTransactionGroup` in [DocumentTransactionExtensions.cs](src/Platform/Revit/Addin/DocumentTransactionExtensions.cs) (Rule 14).
- Default to receiver-based `*Extensions` on Revit SDK types (reserve static `*Helper` when extending BCL primitives would pollute IntelliSense; keep distinct `Core/` vs. `Addin/` static names to prevent `CS0433`) using the 3-tier fail-fast contract: **bare** (unqualified) = strict throwing (no `*Strict` suffix), **`*OrDefault`** = nullable/cancel-safe, and **`Try*`** (`bool` + `out`) = non-throwing parses/conversions or narrow exogenous worksharing/central/server failures while still rethrowing programmer-error usage guards (e.g., `TryCheckoutFamilyWorksets`).
- Build `N = 1` slice-agnostic helpers modularly under `Features/<Slice>/` and graduate to `src/Platform/Revit/` at `N >= 2`; fast-track directly to `Platform/Revit` at `N = 1` (or `N = 0` ahead-of-features) for `#if REVIT*` shims, Roslyn-guarded SDK hazards, or explicitly authorized Platform specs / Rung 2 blueprints / documented multi-slice consumer notes (overriding Speculative Generality).
- **`/code-review` Standards trigger:** Load [revit-platform-helpers](.agents/plugins/revit-development/skills/revit-platform-helpers/SKILL.md) whenever reviewing diffs touching `src/Platform/Revit/`, new Revit SDK helpers or `#if REVIT*` shims, or legacy `*Util` call sites (3-Tier Boy-Scout Trigger Rule principles applied by analogy; §4 itself scopes `DormantBoyScoutAllowlist`).

## 2. Guardrail Anti-Patterns (12)

1. **Global Horizontal Layering:** Avoid repo-wide `ViewModels/`/`Repositories/` folders, sibling `Features.<A>` -> `Features.<B>` imports, or single-slice engines in `RevitDOM/`—keep features co-located in `Features/<Slice>/`.
2. **MediatR / Event-Sourced CQRS:** Avoid mediator buses or event stores—use direct Seam CQS interfaces.
3. **Runtime IoC Containers & `CommunityToolkit.Mvvm` on `net48`:** Avoid DI containers or source-generator MVVM packages—use Pure DI at entry points and `ViewModelBase`/`RelayCommand`.
4. **Repository-per-Element-Type:** Avoid per-type repositories (`IWallRepository`)—use one workflow-scoped `I<Slice>Adapter` per Interactive Slice.
5. **Speculative Category-1 Internal Seams:** Avoid `N = 1` pass-through interfaces around pure `Core/` classes—test deterministic modules directly in **Logic Tests**.
6. **Modal Dialogs Inside Logic/Seams:** Avoid `TaskDialog.Show`, `new TaskDialog`, `MessageBox.Show`, or `.ShowDialog()` in `ViewModels/`, `Views/`, `Adapters/`, `Handlers/`, `ExternalEvents/`, `Settings/`, or `RevitDOM/`—return **Typed Outcome Objects** or inject `Platform/UI` prompt ports at entry points.
7. **Live Revit SDK Types Across Interactive Seams:** Avoid `Autodesk.Revit.*` (`Element`, `Document`, `Parameter`, `ElementId`) in `Core/`, `ViewModels/`, `Views/`, `Models/`, or `Settings/`—exchange `string` `UniqueId`s and pure POCOs.
8. **Static or ViewModel-Created `ExternalEvent`s:** Avoid `static ExternalEvent` fields anywhere or `ExternalEvent.Create(...)` inside `ViewModels/`—construct `CoalescedExternalEventDispatcher<TAdapter>` in `IExternalCommand.Execute` (or `App`).
9. **One-Shot Post-Modal `ExternalEvent`s:** Avoid closing a modal dialog solely to loop via `ExternalEvent`—run synchronously inside `IExternalCommand.Execute` with `ProgressCoordinator`.
10. **Silent `catch {}`, Unguarded Transactions, or Blanket Warning Deletion:** Never swallow exceptions silently, instantiate raw `Transaction`s without `FailurePipelines`, call raw `FailuresAccessor.DeleteAllWarnings()`, or invoke `DeleteAllWarningsRecorded()` without explicit spec/ADR authorization.
11. **Reflection Assembly Scanning or `CURRENT_LATEST_VERSION` `#if` Guards:** Avoid `Assembly.GetTypes()` discovery, `#if REVIT<CURRENT_LATEST_VERSION>` directives, duplicate cross-assembly static names (`CS0433`), or relative `SyntheticTheme.xaml` URIs—place the latest **Revit Version** in `#else` and merge `<theme:SyntheticThemeDictionary />`.
12. **Ad-Hoc `SchemaBuilder`, Model-Polluting Prefs, or Mock Expansion:** Avoid `new SchemaBuilder(...)` outside `Platform/Settings/Addin/` (or project-only `SyntheticGeolocationStorage` in `Platform/Geolocation/Addin/` and `SyntheticCameraStorage` in `Platform/Camera/Addin/`), writing **Local User Preferences** to the model, or recreating retired `RevitAPIMock`/`Synthetic.LegacyMockTests` projects—author **Logic Tests** or **Revit Tests** with typed `[Category]` attributes.

## 3. Architecture Fitness Gates (`14` `FitnessRule`s)

Enforced in **Logic Tests** (`python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version Logic`) via single-parse Roslyn + XML/JSON **Architecture Fitness Tests** ([FitnessRule.cs](tests/Architecture/Logic/FitnessRule.cs), [ArchitectureFitnessRules.cs](tests/Architecture/Logic/ArchitectureFitnessRules.cs), [ArchitectureAllowlistRatchet.cs](tests/Architecture/Logic/ArchitectureAllowlistRatchet.cs)).

| # | `FitnessRule` | Scope | Enforced Invariant |
| :--- | :--- | :--- | :--- |
| 1 | `CoLocatedPartitionLayout` | Global `0%` | `Core/`/`Addin/` & `Logic/`/`Revit/` layout, dynamic `20\d{2}` heads, zero `.shproj`/`AssemblyInfo*`, `36` `SyntheticThemeDictionary` views, forbidden mock directories (`Synthetic.LegacyMockTests`, `RevitAPIMock`, `RevitAPIUIMock`). |
| 2 | `CorePurityAndZeroPreprocessor` | Global `0%` | Zero Revit API, XAML/BAML, `ProgressCoordinator`, Excel PIA DLL, or `#if REVIT*` in `Core/`/`Logic/`; zero `#if REVIT<CURRENT_LATEST_VERSION>` repo-wide. |
| 3 | `FourBandDependencyGraph` | Global `0%` | Acyclic 4-band DAG across C# & XAML `xmlns:`, `Platform.Host` isolation, zero sibling feature imports, `App.AppControlled`/retired namespace bans. |
| 4 | `DomainGraduationThreshold` | Global `0%` | Passes vacuously while `src/Domain/` is absent; otherwise requires `>= 2` sub-modules each used by `>= 2` slices, zero sibling `Domain` imports. |
| 5 | `RibbonConfigIntegrity` | Global `0%` | Every `ribbon_config.json` `class` and `availability_class` resolves via Roslyn in `src/**/Addin/**`, and all `.png` icons exist in `src/Assets/`. |
| 6 | `SettingsRegistryTemplateParity` | Global `0%` | 1-to-1 `ModuleKey` parity across concrete `ISettingModule` types (excluding `SyncSettings`), `HostSettingsRegistrar`, and `SyntheticSettings.template.json`. |
| 7 | `TestCategoryAndLegacyMockRatchet` | Global `0%` | Typed `[Category]` on every test class or 100% of test methods, zero `Tier1_*`/`Tier2_*` or retired symbols, `0`-file `Synthetic.LegacyMockTests` lock. |
| 8 | `InteractiveSliceSeamPurity` | Ratcheted | Zero `Autodesk.Revit.*` inside `{ViewModels, Views, Models, Settings}` across all `14` feature slices. |
| 9 | `TransactionPlacement` | Ratcheted | Raw `new Transaction` permitted only in `IExternalCommand`, `IExternalEventHandler`, `I*Adapter`, or `Platform/Revit/Addin`; raw `new TransactionGroup` permitted only in `Platform/Revit/Addin` (`DocumentTransactionExtensions`). |
| 10 | `TransactionFailureGuard` | Ratcheted | Every `new Transaction` outside `Platform/Revit/Addin` must attach `FailurePipelines` / `IFailuresPreprocessor` / `SetFailuresPreprocessor`. |
| 11 | `ExternalEventAndDialogPurity` | Ratcheted | Zero `static ExternalEvent`, zero raw `DeleteAllWarnings()`, zero `ExternalEvent.Create` in `ViewModels/`, zero modal dialogs in restricted scopes. |
| 12 | `SingleSchemaExtensibleStorage` | Ratcheted | `new SchemaBuilder(...)` permitted only in `Platform/Settings/Addin` (and project-only `SyntheticGeolocationStorage` in `Platform/Geolocation/Addin` and `SyntheticCameraStorage` in `Platform/Camera/Addin`). |
| 13 | `WorkstationSecretGovernance` | Global `0%` | Zero credential/API-key properties (`ApiKey`, `Secret`, `Token`, `Password`, `Credential`, `PrivateKey`, `ClientSecret`, excluding `ISettingModule.ModuleKey`) on `ISettingModule` types (including nested POCOs) or default settings JSON files. |
| 14 | `PlatformRevitHelperGuard` | Global `0%` | Zero `.IntegerValue` accesses (regular, chained, null-conditional; `nameof(...)` excluded), zero direct `new ElementId(...)` object creations, zero `IFamilyLoadOptions` implementations (direct, qualified, aliased, partial, `#if`, nested, or transitive across merged `src/` + `tests/` indexes), and zero raw `WorksharingUtils.CheckoutWorksets` invocations across all `#if` syntax variants in `src/` and `tests/` outside `src/Platform/Revit/Addin/` and dormant `src/Features/AutoTagger/`. |

- **Global vs. Ratcheted Enforcement:** Rules `1–7`, `13`, and `14` permit `0` debt repo-wide; rules `8–12` enforce exact `(Slice, FitnessRule, TypeName)` entries in `TransitionalSpecBacklog` and `DormantBoyScoutAllowlist` (`0` entries allowed in `DetailItemFactory`, `Diagnostics`, `MaterialManagement`, `MergeDuplicates`, `MultiModelPdfExport`, `SettingsDashboard`, `ShadowStudy`, `SharedCoordinates`, `SheetIndex`, `StandardsManagement`, `ViewManagement`, `Worksets`, `Platform/Camera`, `Platform/Geolocation`, `Platform/GoogleMaps`, `Platform/Revit`, `Platform/Settings`, and `RevitDOM`), failing on both unlisted violations (**ceiling lock**) and stale entries (**one-way ratchet**).
- **Deterministic Gates Over Prose:** Encode mechanical review or `/retro` findings (banned APIs, file locations, syntactic patterns) as deterministic `FitnessRule` checks in `ArchitectureFitnessTests.cs` rather than prose rules.

## 4. 3-Tier Boy-Scout Trigger Rule

Applies to allowlisted legacy types in `DormantBoyScoutAllowlist` (`AutoTagger`; `TransitionalSpecBacklog` is now empty at `0` entries):

- **Tier A — Mechanical Sweeps (Exempt):** Folder/namespace moves, unused `using` sweeps, Revit version/`#if` updates, or `Platform` helper renames require zero architectural rewrites.

- **Tier B — Surgical Bugfix (No New Violations):** Fix bugs locally without adding allowlist entries; if touching a bare Direct-Slice `Transaction`, attach `FailurePipelines` and delete its stale allowlist entry in `ArchitectureAllowlistRatchet.cs` without forcing a full `I<Slice>Adapter` rewrite.

- **Tier C — Behavioral Graduation (Mandatory Rewrite):** Adding or redesigning workflow behavior graduates the touched Direct-Slice command (`DocumentTransactionExtensions` + `FailurePipelines` + **Revit Tests**) or extracts an `I<Slice>Adapter` seam (`Core/` + **Logic Tests**), deleting its allowlist entries in the same change.

## 5. Cross-Cutting ADR Rules

- **`ADR 0020` (Canonical Equality & Contextual Identity Comparison):** Use `ElementIdModel` canonical equality (`Class`, `Category`, `FamilyName`, `Name`, `BuiltInId < -1` — no `Aliases` or OR fallbacks) for dictionaries/sets, `ElementIdModel.SameDocumentComparer` for distinct same-document rows, and `IPocoIdentityService`/`IIdentityService` (`IdentityMatchMode.CrossDocument` default, `SameDocument` opt-in) for 5-step **Identity Comparison**. Route parameter and category identities through `ParameterIdModel`, `BuiltInIdHelper` (graduated to `Synthetic.Platform.Revit` in [BuiltInIdHelper.cs](src/Platform/Revit/Addin/BuiltInIdHelper.cs) with ID conversions delegated to [ElementIdExtensions.cs](src/Platform/Revit/Addin/ElementIdExtensions.cs)), `ParameterEngine.FindParameter`, and cache-free recursive `CategoryIdModel` (`ResolveCategory`, skipping `AliasSwapEngine`/`doc.Delete` for `CategoryModel`) ([ADR 0020](docs/adr/0020-5-step-identity-fallback-for-elementidmodel-value-equality.md)).

- **`ADR 0022` (6-Phase `AliasSwapEngine`):** Route cross-category reference redirection through **RevitDOM**'s transaction-agnostic 6-phase `AliasSwapEngine` inside a caller-owned `DocumentTransactionExtensions` guarded transaction (`doc.IsModifiable` fail-fast) rather than ad-hoc `ChangeTypeId` loops ([ADR 0022](docs/adr/0022-unified-6-phase-alias-swap-and-reference-redirection-engine-architecture.md)).

- **`ADR 0025` (`BitmapCacheOption.OnLoad`):** Decode WPF images with `BitmapCacheOption.OnLoad` over closed `FileStream`s (`FileShare.Read`) and `Freeze()` cross-thread `BitmapSource`s so Windows/WIC never locks `.png` files ([ADR 0025](docs/adr/0025-non-mutating-shadow-study-export-and-base-ratio-multiply-compositing.md)).

- **`ADR 0001` & `ADR 0026` (Fixture Isolation & Journal Cleanliness):** Inherit `RevitTemplateRollbackFixture` (`[RevitAdapterTest]`) or `RevitIsolatedDocumentFixture` (`[RevitIsolatedDocTest]`) so tracked `.rvt`/`.rfa` fixtures stay untouched and `app.Documents.Size` never leaks; enforce clean **Revit Journals** via `--assert-clean` ([ADR 0001](docs/adr/0001-hybrid-state-management-for-revit-tests.md), [ADR 0026](docs/adr/0026-revit-journal-telemetry-strategy.md)).

## 6. RevitDOM Serialization (Rung 3)

Read [revitdom-serialization.md](docs/agents/revitdom-serialization.md) when modifying `src/RevitDOM/`, translators, topological sorting, or JSON serialization schemas. It consolidates [ADR 0019](docs/adr/0019-cross-slice-revitdom-scope-and-engine-eviction.md) and the `10` surviving serialization ADRs (`0003`, `0009`–`0015`, `0017`, `0024`), the `StandardTypeMetadataRegistry` / `StandardTypeRegistry` split, and cross-assembly extension naming.
