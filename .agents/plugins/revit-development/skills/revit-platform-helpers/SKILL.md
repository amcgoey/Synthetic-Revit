---
name: revit-platform-helpers
description: Govern src/Platform/Revit/ helper reuse, extension-first APIs, graduation, and deferred Revit 2023–2027 blueprints. Use when authoring or reviewing Revit SDK helpers, checking Platform/Revit utilities, writing multi-version shims, or implementing deferred Revit API domains.
---

# Revit Platform Helpers Playbook (`revit-platform-helpers`)

Govern shared Revit SDK helper reuse, deep-module API design, placement/graduation, and legacy utility hygiene across [`src/Platform/Revit/Core/`](../../../../../src/Platform/Revit/Core/) (`Synthetic.Core`, zero Revit API) and [`src/Platform/Revit/Addin/`](../../../../../src/Platform/Revit/Addin/) (`Synthetic<Year>`, Revit-coupled) under `namespace Synthetic.Platform.Revit`.

## 1. Workflow Steps

1. **Inspect Live Directory First.** List and read [`src/Platform/Revit/Core/`](../../../../../src/Platform/Revit/Core/) and [`src/Platform/Revit/Addin/`](../../../../../src/Platform/Revit/Addin/) directly before writing any Revit SDK helper. Reuse existing `*Extensions` and `*Helper` modules; keep this playbook free of cached method lists.
   *Done when:* every candidate SDK primitive in the task is checked against current `src/Platform/Revit/` files.
2. **Route Specialized Subsystems.** When the task touches transactions, failure pipelines, Extensible Storage, multi-version `#if` rules, or `FilteredElementCollector` query ordering, load the owning specialist playbook in Section 2 instead of re-deriving its rules.
   *Done when:* all overlapping specialist playbooks are loaded or confirmed non-applicable.
3. **Gate Placement & Depth.** Apply the **deletion test**: promote a helper only when it hides real Revit SDK hazards, multi-version divergence, lifecycle cleanup, or null/invalid guards (omit 1-line pass-throughs). Place helpers using the Graduation & Fast-Track Matrix in Section 3 (`N >= 2` default; explicit `N = 0`/`N = 1` fast-tracks).
   *Done when:* placement (`Features/<Slice>` modular helper vs. `Platform/Revit/{Core,Addin}`) is justified and recorded.
4. **Author to the 3-Tier API Contract & Escalation Gate.** Apply Section 3's extension-first and bare / `*OrDefault` / `Try*` contract with distinct `Core/` vs. `Addin/` static names (`CS0433` prevention). If the helper replaces a mechanical syntactic SDK hazard (raw constructor, property, or interface misuse), ship a `0%` `FitnessRule` in [`ArchitectureFitnessRules.cs`](../../../../../tests/Architecture/Logic/ArchitectureFitnessRules.cs); leave design/ergonomic judgment to `/code-review` Standards.
   *Done when:* public signatures match the 3-tier contract, Logic/Revit tests cover error and null paths, and any mechanical syntactic ban has a matching `FitnessRule`.
5. **Apply Boy-Scout Legacy Hygiene & Delete Implemented Blueprints.** When touching callers of legacy static `*Util` / `Select` files in `src/Platform/Revit/Addin/`, apply the **3-Tier Boy-Scout Trigger Rule** principles *by analogy* (Tier A mechanical sweeps exempt; Tier B surgical fixes leave no new legacy calls; Tier C behavioral changes migrate touched callers to `*Extensions` / `*Helper`)—note that [`CODING_STANDARDS.md §4`](../../../../../CODING_STANDARDS.md#4-3-tier-boy-scout-trigger-rule) itself scopes the `DormantBoyScoutAllowlist` ratchet (`AutoTagger`, `FamilyManagement`). Author new code as `*Extensions` / `*Helper` modules rather than adding to or imitating legacy `*Util` files. When shipping a helper covered by Rung 2, delete its implemented sub-item from [`references/deferred-blueprints.md`](references/deferred-blueprints.md) in the same PR.
   *Done when:* zero new methods or patterns copy legacy `*Util` classes and implemented blueprint sub-items are removed.

## 2. Specialist Routing Table

| Subsystem / Concern | Owning Playbook (Single Source of Truth) |
| :--- | :--- |
| Transactions & `TransactionGroup` scopes | [`revit-transactions`](../revit-transactions/SKILL.md) |
| `FailurePipelines` presets & `IFailuresPreprocessor` | [`revit-failure-handling`](../revit-failure-handling/SKILL.md) |
| Extensible Storage schemas & `StorageUtil.PurgeSchema` | [`revit-extensible-storage`](../revit-extensible-storage/SKILL.md) |
| Inverted `#if REVIT*` hierarchy & `.NET` TFM dividers | [`revit-multi-versions`](../revit-multi-versions/SKILL.md) |
| `FilteredElementCollector` 3-phase query ordering | [`revit-data-retrieval`](../revit-data-retrieval/SKILL.md) |

## 3. API Contract, Placement, & Exception Protocol

### Extension-First & 3-Tier Fail-Fast Contract
- **Surface shape:** Default to receiver-based `public static class <Topic>Extensions` on Revit SDK types. Use a non-extension `public static class <Topic>Helper` when extending BCL primitives (`string`, `long`, `int`) would pollute global IntelliSense. Keep `Core/` and `Addin/` static class names distinct (`CS0433`).
- **Bare (unqualified) = Strict fail-fast:** Throw explicit typed exceptions (`ArgumentNullException`, `InvalidOperationException`, `InvalidCastException`, `OverflowException`) on null, invalid, missing, or mistyped inputs. Omit literal `*Strict` suffixes.
- **`*OrDefault` = Optional / cancel-safe:** Return `null` / `default` on missing, invalid, wrong-type, or user-cancelled inputs while still throwing `ArgumentNullException` for a null `Document`.
- **`Try*` (`bool` + `out`) = Ambiguous parse / conversion:** Use when `default` collides with a valid value or overflow (e.g., `TryToElementId`, `BuiltInIdHelper.TryParse*`).

### Graduation & Explicit `N = 0` / `N = 1` Fast-Track Matrix

| Scenario | Placement | Required Signal for `/code-review` Standards |
| :--- | :--- | :--- |
| **Regular feature helper (`N = 1`)** | Modular, slice-agnostic class inside `Features/<Slice>/` | Easy to lift; zero slice-domain coupling |
| **Reused across slices (`N >= 2`)** | Graduate to `src/Platform/Revit/{Core,Addin}/` | Sweeps all `>= 2` callers in the same PR |
| **`#if REVIT*` multi-version shim (`N = 1`)** | Straight to `src/Platform/Revit/Addin/` | Automatic fast-track (centralizes version cleanup) |
| **Roslyn-guarded SDK crash/leak hazard (`N = 1`)** | Straight to `src/Platform/Revit/Addin/` | Paired with a `0%` `FitnessRule` in `ArchitectureFitnessRules.cs` |
| **Ahead-of-features (`N = 0`/`N = 1`) / planned spec / Rung 2 blueprint** | Straight to `src/Platform/Revit/{Core,Addin}/` | Explicit Platform issue/spec, Rung 2 blueprint entry, or PR/XML `<remarks>` citing planned multi-slice consumers (suppresses Speculative Generality smell) |

## 4. Disclosed Reference (Rung 2 — Deferred Blueprints)

Load [`references/deferred-blueprints.md`](references/deferred-blueprints.md) **only** when planning, authoring, or reviewing helpers in one of these `7` deferred Revit 2023–2027 domains:
`UnitUtils` · `ForgeTypeId`/`GroupTypeId` · `XYZ`/geometry (`GetSymbolGeometry` vs. `GetInstanceGeometry`) · `ProjectLocation.GetTotalTransform()` · `IDuplicateTypeNamesHandler`/`ISaveSharedCoordinatesCallback` · `WorksharingUtils.CheckoutElements` · remaining `2023–2027` versioned shims.
