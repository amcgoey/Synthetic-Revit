# Research: Revit 2023–2027 Live Creation, Parameter-Change, and Save/Sync Trigger Mechanics

**Date:** 2026-12-31  
**Ticket:** [Research Revit 2023–2027 live creation, parameter-change, and save/sync trigger mechanics](https://github.com/amcgoey/Synthetic-Revit/issues/497)  
**Parent Map:** [Wayfinder: Parameter-Driven Element Type & Standard Autonaming](https://github.com/amcgoey/Synthetic-Revit/issues/487)  
**Base Commit:** `e189a94c`  
**Primary Sources Inspected:**
- Installed Revit `2023–2027` `RevitAPI.dll` / `RevitAPIUI.dll` PE metadata and XML documentation (`RevitAPI.xml`, `RevitAPIUI.xml`)
- Synthetic source & ADRs: [App.cs](../../src/Platform/Host/Addin/App.cs), [DocumentTransactionExtensions.cs](../../src/Platform/Revit/Addin/DocumentTransactionExtensions.cs), [CoalescedExternalEventDispatcher.cs](../../src/Platform/UI/Addin/CoalescedExternalEventDispatcher.cs), [TilesViewerDocumentEventBridge.cs](../../src/Features/TilesViewer/Addin/Adapters/TilesViewerDocumentEventBridge.cs), [RevitFamilyEnforcer.cs](../../src/Features/StandardsManagement/Addin/RevitFamilyEnforcer.cs), [BootstrapApp.cs](../../src/Synthetic.Bootstrap/BootstrapApp.cs), [SettingsRuntimeOptions.cs](../../src/Platform/Settings/Core/SettingsRuntimeOptions.cs), [ADR 0026](../adr/0026-revit-journal-telemetry-strategy.md), [ADR 0030](../adr/0030-clean-standby-worker-pool-and-clean-launch-shim.md)
- Official Autodesk Revit API & Help docs (links inline)

## Installed Assembly Baseline (2023–2027)

Direct PE metadata inspection (`System.Reflection.Metadata`) confirms the **public** API surface for `UpdaterRegistry`, `Element.GetChangeType*`, `DocumentChangedEventArgs`, `DocumentSavingEventArgs`, `DocumentSavingAsEventArgs`, `DocumentSynchronizingWithCentralEventArgs`, `DocumentSynchronizedWithCentralEventArgs`, `FamilyLoadingIntoDocumentEventArgs`, `DocumentOpenedEventArgs`, and `WorksharingUtils` is **identical across Revit 2023–2027**:

| Revit Version | `RevitAPI.dll` FileVersion | Public `GetChangeType*` Count | Notable Internal (Non-Public) Metadata Leakage |
| :--- | :--- | :--- | :--- |
| Revit 2023 | `23.1.90.15` | 6 | None |
| Revit 2024 | `24.3.60.12` | 6 | None |
| Revit 2025 | `25.5.10.17` | 7 in XML (**6 Public**) | `Element.GetChangeTypeElementType()` is `Assembly` (`internal`) — not callable from add-ins |
| Revit 2026 | `26.5.10.38` | 7 in XML (**6 Public**) | `Element.GetChangeTypeElementType()` is `Assembly` (`internal`) |
| Revit 2027 | `27.4.0.31` | 7 in XML (**6 Public**) | `Element.GetChangeTypeElementType()` and `UpdaterRegistry.UnregisterUpdaterInternal(UpdaterId, Document)` are `Assembly` (`internal`) |

> **Version-Guard Takeaway:** Add-ins targeting Revit 2023–2027 must **not** depend on `Element.GetChangeTypeElementType()` or `UpdaterRegistry.UnregisterUpdaterInternal`. The 6 public `Element.GetChangeType*` methods are identical across all 5 versions.

---

## Executive Summary

| Trigger Mechanism | Runs In Invoking Transaction? | Undo Stack Impact | Modifiable? | Missing-Updater Warning Risk | Primary Best Fit |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Dynamic Model Updater (`IUpdater`)** | **Yes** (end of transaction; may fire multiple times) | **Single Undo/Redo step** with the user's transaction | Yes (no new `Transaction`; **`SubTransaction` is allowed**) | **High if `isOptional == false`**; suppressed when registered with `isOptional: true` | Synchronous live renaming on creation/parameter change in `.rvt` |
| **`DocumentChanged` → `ExternalEvent` / `Idling`** | **No** (read-only post-commit/undo/redo event) | **Separate second Undo entry**; breaks atomic 1-step Undo and can disrupt Redo if fired on Undo | Read-only in event; follow-up `ExternalEvent` opens its own `Transaction` | None | Non-mutating UI sync, dirty tracking (as in [TilesViewerDocumentEventBridge.cs](../../src/Features/TilesViewer/Addin/Adapters/TilesViewerDocumentEventBridge.cs)), or user-confirmed deferred batch actions |
| **`DocumentSaving` / `DocumentSavingAs` / `DocumentSynchronizingWithCentral`** | Pre-save/pre-sync callback (outside active tx) | Separate commit just prior to save/sync (or pre-sync flush) | **Yes** (must open own `Transaction`; `Close`/`Save`/`SaveAs` throw `InvalidOperationException`) | None | Backstop enforcement / collision reconciliation before persistence |
| **`DocumentOpened` / `DocumentSynchronizedWithCentral`** | Post-open / post-sync callback | Separate commit if modifying | **Yes, only if `Status == RevitAPIEventStatus.Succeeded`** and not read-only | None | Post-load audit/banner or explicit user-triggered cleanup (matches [App.cs](../../src/Platform/Host/Addin/App.cs)) |

---

## 1. Dynamic Model Updater (`IUpdater` / `UpdaterRegistry`)

### 1.1 `ChangeType` Semantics Across Revit 2023–2027

From `RevitAPI.xml` and `RevitAPI.dll` metadata (`2023–2027`), the 6 public `ChangeType` factories on `Autodesk.Revit.DB.Element` are:

- `GetChangeTypeElementAddition()` — Fires on newly added elements. **Does not trigger on Undo/Redo.**
- `GetChangeTypeElementDeletion()` — Fires on deleted elements. **Does not trigger on Undo/Redo.** (`doc.GetElement(id)` is unavailable for deleted elements in `Execute`.)
- `GetChangeTypeParameter(ElementId parameterId)` / `GetChangeTypeParameter(Parameter param)` — Fires when a specific parameter value changes. **Does not trigger on newly created or deleted elements, nor on Undo/Redo.**
- `GetChangeTypeGeometry()` — Fires on geometry changes. Does not trigger on creation/deletion or Undo/Redo.
- `GetChangeTypeAny()` — Fires on any change to an element (excluding creation, deletion, Undo, Redo). `RevitAPI.xml` explicitly warns to prefer `ChangeTypeParameter` / `ChangeTypeGeometry` and notes re-trigger risk.

**Critical Mutually-Exclusive Partitioning (`UpdaterData`):**
Per `UpdaterData.GetModifiedElementIds()` remarks in `RevitAPI.xml`:
> *"Element creation and modification in the same transaction is considered to be 'creation' only. Newly created elements are not considered to be 'modified' and are therefore not returned as part of `getModifiedElementIds()`."*

Implication for autonaming: **register both `GetChangeTypeElementAddition()` and targeted `GetChangeTypeParameter(...)` triggers** (or concatenate with `ChangeType.ConcatenateChangeTypes`) because duplicating a type and editing its parameters in the same transaction reports the new type under `GetAddedElementIds()`, not `GetModifiedElementIds()`.

**`ChangePriority` Values (Exact 2027 Enum, 0..16):**
There is no `ElementType` priority value; valid values in `Autodesk.Revit.DB.ChangePriority` are `GridsLevelsReferencePlanes (0)`, `Masses (1)`, `FloorsRoofsStructuralWalls (2)`, `Structure (3)`, `InteriorWalls (4)`, `DoorsOpeningsWindows (5)`, `MEPFixtures (6)`, `RoomsSpacesZones (7)`, `MEPCalculations (8)`, `FreeStandingComponents (9)`, `Connections (10)`, `Rebar (11)`, `MEPAccessoriesFittingsSegmentsWires (12)`, `MEPSystems (13)`, `Views (14)`, `DetailComponents (15)`, and `Annotations (16)`. `UpdaterRegistry.SetExecutionOrder(first, second)` requires both updaters to share the exact same `ChangePriority` (otherwise throws `ArgumentsInconsistentException`).

### 1.2 Filter Coverage for `ElementType`, `Material`, View Standards, and `.rfa` `FamilyType`

- **`UpdaterRegistry.AddTrigger` XML remark vs. runtime behavior:** `RevitAPI.xml` (`2023–2027`) carries a legacy remark on `AddTrigger(UpdaterId, ElementFilter, ChangeType)` stating: *"This method only works with CategoryFilter and ParameterFilter."* *(Needs live Revit 2023–2027 verification: confirm whether `ElementClassFilter` for `ElementType`, `Material`, `View`, `ParameterFilterElement`, `LinePatternElement`, `FillPatternElement`, and `ElementMulticategoryFilter` are accepted at runtime across all 5 versions or require category/parameter equivalents or `LogicalOrFilter`.)*
- **Documented `ElementClassFilter` exclusions (`RevitAPI.xml`):** `ElementClassFilter` explicitly **cannot** match subtypes of `Material`, `AnnotationSymbolType`, `RoomTagType`, `SpaceTagType`, `AreaTagType`, `AreaReinforcementType`, `PathReinforcementType`, `TrussType`, `CurveElement`, `Room`, `Space`, `Area`, etc. Use the base class (e.g., `typeof(Material)` or `typeof(ElementType)`) or category filter and narrow inside `Execute`.
- **Standards Class Hierarchy (PE-verified in Revit 2027 `RevitAPI.dll`):**
  - `ElementType : Element` (`ViewFamilyType : ElementType`, `DimensionType : ElementType`, `TextNoteType : TextElementType`, `FamilySymbol : InsertableObject`)
  - `Material : Element`
  - `View : Element`, `ParameterFilterElement : FilterElement`, `GraphicsStyle : Element`, `LinePatternElement : Element`, `FillPatternElement : Element`, `AppearanceAssetElement : Element`
  - **CRITICAL `.rfa` Finding — `FamilyType : APIObject` (NOT `Element`!):** Inside a Family Editor document (`.rfa`), `FamilyManager` types (`FamilyType`) do **not** derive from `Element` and have no `ElementId`. An `IUpdater` filter targeting `ElementType` or categories will **not** intercept `FamilyManager` type rows directly. Family type creation/renaming/parameter updates in `.rfa` must be checked against `Document.FamilyManager` (`CurrentType`, `Types`, `RenameCurrentType`, `NewType`, `DeleteCurrentType`, `Set`).

### 1.3 Allowed vs. Forbidden Operations Inside `IUpdater.Execute`

Directly from `M:Autodesk.Revit.DB.IUpdater.Execute(Autodesk.Revit.DB.UpdaterData)` in `RevitAPI.xml` (`2023–2027`):

- **New `Transaction`:** **Forbidden** (throws exception). All document modifications become part of the invoking transaction.
- **`SubTransaction`:** **Explicitly ALLOWED** (*"you may use sub-transactions as required."*). Useful for isolating per-element rename attempts (e.g., catching `ArgumentException` for duplicate names without aborting the entire updater batch).
- **`Document.Regenerate()`:** Not listed in the `ForbiddenForDynamicUpdateException` block; allowed only inside an active transaction, though `RevitAPI.xml` warns not to catch and ignore `RegenerationFailedException` (must abort). Avoid unnecessary regeneration inside DMU loops.
- **`Document.Delete(ElementId)` (collision merge):** Not listed among unconditionally forbidden DMU methods in `RevitAPI.xml`, *but* deleting an `ElementType` or `Material` in use during a collision merge can cascade or create unexpected element deletions/warnings. **Needs live Revit 2023–2027 verification** (especially deleting an `ElementType` while instances reference it or merging materials/view filters inside `IUpdater.Execute`, versus deferring destructive merges to a safe explicit command or save/sync prompt).
- **Explicitly forbidden (`ForbiddenForDynamicUpdateException`):**
  - Unconditionally forbidden: `ViewSheet.AddView`, `Document.LoadFamily`, `NewAreaReinforcement`, `NewPathReinforcement`, `MEPSystem.Add`.
  - Conditionally forbidden (if creating cross-element references): `NewFamilyInstances`, `NewFamilyInstance` overloads, `FaceWall.Create`.
  - Interactive selection UI methods: `PickObject`, `PickObjects`, `PickElementsByRectangle`, `PickPoint`, `PickOne`, `WindowSelect`.
- **Transaction-free methods forbidden:** `Save`, `SaveAs`, `Close`, `LoadFamily`, etc.
- **`UpdaterRegistry` mutations forbidden (`InvalidOperationException`):** `RegisterUpdater`, `UnregisterUpdater`, `AddTrigger`, `RemoveAllTriggers`, `RemoveDocumentTriggers` cannot be called while an updater is executing.
- **`FamilyManager` inside `.rfa` `IUpdater.Execute`:** `RevitAPI.xml` does not explicitly list `FamilyManager.RenameCurrentType` or `FamilyManager.Set` as forbidden, **but live verification is required** in Revit 2023–2027 `.rfa` documents (and `FamilyManager` does not fire `Element`-based `ElementType` triggers; see §1.2).

### 1.4 Re-Entrancy, Infinite Loops, and Automatic Suspension

- From `Element.GetChangeTypeAny()` remarks in `RevitAPI.xml`: if an updater modifies an element matched by its own trigger, Revit **re-invokes `Execute()`**. Infinite loops are detected by Revit and result in the updater being **disabled/suspended**.
- From `UpdaterRegistry.IsUpdaterEnabled(UpdaterId)` remarks: *"Even when an updater is enabled it could still be suspended for misbehaving, in which case it would not be executed regardless of its enable/disable status."*
- **Prevention rules:**
  1. Never register `GetChangeTypeAny()` when mutating `Element.Name` / `ElementType.Name` / `Material.Name`; bind strictly to `GetChangeTypeElementAddition()` + explicit driving parameter IDs (`GetChangeTypeParameter(paramId)`).
  2. Always perform an **idempotent equality check** before writing `.Name` (`if (!string.Equals(currentName, targetName, StringComparison.Ordinal))`).
  3. Guard re-entrancy per document with a scoped depth/flag (mirroring [TilesViewerDocumentEventBridge.cs](../../src/Features/TilesViewer/Addin/Adapters/TilesViewerDocumentEventBridge.cs) `BeginSuppressDocumentChanged()`), resetting in `finally`.

### 1.5 Undo Stack & Missing-Updater Warnings (`isOptional`)

- **Undo/Redo:** All changes made inside `IUpdater.Execute` become part of the invoking transaction and are undone/redone atomically in **one Undo step**. External (off-document) changes are *not* undone automatically; use `DocumentChanged` if syncing external state.
- **Missing Third-Party Updater Warnings:**
  - `UpdaterRegistry.RegisterUpdater(IUpdater, bool isOptional)` (and per-document overload `RegisterUpdater(IUpdater, Document, bool isOptional)`, plus `SetIsUpdaterOptional(UpdaterId, bool)`) controls whether Revit requires the updater on future opens of documents touched by it (`RevitAPI.xml`).
  - **`isOptional = false` (or the 1-arg / 2-arg overloads defaulting to required):** When a document modified by the updater is opened on a machine without Synthetic loaded, Revit displays the blocking **"Missing Third Party Updater"** warning dialog (citing `GetUpdaterName()` and `GetAdditionalInformation()`).
  - **`isOptional = true`:** Suppresses the missing-updater warning when opening the file without Synthetic loaded.
  - **Retroactive caveat:** Changing `isOptional` in code does **not** retroactively clear a mandatory updater record already embedded in previously saved `.rvt`/`.rfa` files (users must accept *"Do not warn about this updater again and continue working with the file"* and re-save; see [Autodesk Help: Missing Third Party Updater](https://help.autodesk.com/view/RVT/2025/ENU/)).
  - **Recommendation:** Any Synthetic autonaming `IUpdater` **must** register with `isOptional: true`. *(Needs live test to confirm whether read-only no-op `Execute()` calls embed any updater record at all.)*

---

## 2. Post-Transaction & Deferred Hooks (`DocumentChanged` → `Idling` / `ExternalEvent`)

### 2.1 What `DocumentChangedEventArgs` Exposes — and What It Loses

From `RevitAPI.dll` / `RevitAPI.xml` (`2023–2027`):

- **Exposed:**
  - `Operation` (`UndoOperation` enum): `TransactionCommitted (0)`, `TransactionRolledBack (1)`, `TransactionGroupRolledBack (2)`, `TransactionUndone (3)`, `TransactionRedone (4)`.
  - `GetDocument()`
  - `GetTransactionNames()`
  - `GetAddedElementIds()` / `GetAddedElementIds(ElementFilter)`
  - `GetModifiedElementIds()` / `GetModifiedElementIds(ElementFilter)`
  - `GetDeletedElementIds()`
- **Lost / Unavailable:**
  - **Exact changed `Parameter` IDs are NOT exposed** — you only know an `ElementId` was modified, not which parameter changed or its prior value.
  - **No deleted element snapshots** — `doc.GetElement(id)` cannot inspect deleted elements.
  - **Read-only context** — cannot open transactions or modify the document inside `DocumentChanged` (`RevitAPI.xml` explicitly directs database reactions to `IUpdater`).

### 2.2 Undo/Redo Impact of Follow-Up `ExternalEvent` or `Idling` Transactions

- Both `UIApplication.Idling` and `ExternalEvent.Raise()` run **between user commands** when Revit is idle and no command/edit mode is active (`RevitAPIUI.xml`).
- Per `UIApplication.Idling` remarks: *"In order to change a document, you must begin a new transaction for that document. This transaction will appear in the Revit undo stack and may be undone by the Revit user."*
- **Consequences for live autonaming:**
  1. **Two-step Undo breakage:** After the user commits Transaction A (e.g., *Edit Type Properties*), a deferred `ExternalEvent` / `Idling` handler commits Transaction B (e.g., *Synthetic Autoname*). Pressing **Undo** once reverts only the rename, leaving the driving parameter changed until the user presses Undo a second time.
  2. **Redo stack hazard on Undo/Redo:** Because `DocumentChanged` also fires for `UndoOperation.TransactionUndone` and `TransactionRedone`, failing to filter to `e.Operation == UndoOperation.TransactionCommitted` will trigger a new transaction during Undo and wipe the user's Redo stack.
  3. **Idling CPU risk:** Calling `IdlingEventArgs.SetRaiseWithoutDelay()` spins CPU continuously when idle. Synthetic already avoids polling `Idling` in favor of [CoalescedExternalEventDispatcher.cs](../../src/Platform/UI/Addin/CoalescedExternalEventDispatcher.cs) (`ExternalEvent.Raise()` + `DocumentBindingMode.PinnedDocument` + coalescing).
- **Synthetic Pattern Fit:** [TilesViewerDocumentEventBridge.cs](../../src/Features/TilesViewer/Addin/Adapters/TilesViewerDocumentEventBridge.cs) demonstrates the clean `DocumentChanged` pattern: reference-counted `BeginSuppressDocumentChanged()` to prevent self-notification, pinned-document equality check, and read-only UI marshaling. Do **not** use `DocumentChanged` → `ExternalEvent` for silent automatic renaming that users expect to undo in one step; reserve it for non-blocking toast/dirty notifications or explicit user-confirmed reconciliation.

---

## 3. Lifecycle Boundary Hooks (`DocumentSaving`, `DocumentSavingAs`, `DocumentSynchronizingWithCentral`, `FamilyLoadingIntoDocument`, `DocumentOpened`)

All four pre-events derive from `RevitAPIPreDocEventArgs` (`Document`, `Cancellable`, `Cancel()`), and post-events (`DocumentOpened`, `DocumentSynchronizedWithCentral`) derive from `RevitAPIPostDocEventArgs` (`Document`, `Status` of type `RevitAPIEventStatus`: `Failed (-1)`, `Succeeded (0)`, `Cancelled (1)`).

### 3.1 Modifiability & Forbidden Calls (`RevitAPI.xml`, 2023–2027)

| Event | Extra EventArgs Members | Can Open `Transaction` & Modify `Document`? | Cancellable? | Forbidden Methods (`InvalidOperationException`) |
| :--- | :--- | :--- | :--- | :--- |
| **`DocumentSaving`** | *(none)* | **Yes** (if `!doc.IsReadOnly`) | Yes, **except during app close** — must check `args.Cancellable` | `Close`, `Save`, `SaveAs` |
| **`DocumentSavingAs`** | `PathName`, `IsSavingAsCentralFile` (since 2021.1) | **Yes** (if `!doc.IsReadOnly`). *Fires instead of `DocumentSaving` on first save of a new doc!* | Yes, **except during app close** — must check `args.Cancellable` | `Close`, `Save`, `SaveAs` |
| **`DocumentSynchronizingWithCentral`** | `Location`, `Comments`, `Options` | **Yes** (if `!doc.IsReadOnly`) — changes propagate with that sync | Yes (`args.Cancel()`) | `Close`, `Save`, `SaveAs` |
| **`DocumentSynchronizedWithCentral`** | *(post-event `Status`)* | **Yes only if `Status == Succeeded`** and `!doc.IsReadOnly` | No | `Close`, `Save`, `SaveAs` |
| **`FamilyLoadingIntoDocument`** | `FamilyPath`, `FamilyName` | **Yes** (if `!doc.IsReadOnly`) | Yes (`args.Cancel()`) | `Import`, `Close`, `Save`, `SaveAs` |
| **`DocumentOpened`** | *(post-event `Status`)* | **Yes only if `Status == Succeeded`** and `!doc.IsReadOnly` | No | `Close` |

### 3.2 Edge Cases & Transaction Hygiene

1. **First Save Trap:** Newly created `.rvt` / `.rfa` documents raise `DocumentSavingAs`, **not** `DocumentSaving`. Always subscribe to both if running a pre-save backstop.
2. **Shutdown Non-Cancellable Save Trap:** During application close, `DocumentSaving` / `DocumentSavingAs` can be raised with `args.Cancellable == false`. Calling `args.Cancel()` blindly without checking `args.Cancellable` fails.
3. **Failure/Cancel Handling in Post-Events:** `DocumentOpened` and `DocumentSynchronizedWithCentral` **still fire** when the open/sync failed or was cancelled. Always guard `args.Status == RevitAPIEventStatus.Succeeded` before opening a transaction (note [App.cs](../../src/Platform/Host/Addin/App.cs) checks `doc != null && !doc.IsFamilyDocument` and runs read-only drift checks).
4. **No Open Transaction Assumption:** Event handlers run outside any open transaction, so mutations must use [DocumentTransactionExtensions.cs](../../src/Platform/Revit/Addin/DocumentTransactionExtensions.cs) (`ExecuteTransaction` / `ExecuteCommittedBatchGroup`) with an explicit `IFailuresPreprocessor`. Remember `EnsureDocumentWritableForEntry` checks `doc.IsReadOnly` and `doc.IsModifiable` (throws if a transaction is already open).
5. **Modal/Headless Safety:** Cancelling a save/sync requires providing user feedback (`RevitAPI.xml`: *"Your application is responsible for providing feedback to the user about the reason for the cancellation"*). Never cancel silently or pop modal dialogs when `ProgressCoordinator.SuppressUI` is true.
6. **Avoid `DocumentSynchronizingWithCentral` Mutation Surprises:** Silently renaming types/materials inside `DocumentSynchronizingWithCentral` modifies the local model *after* the user clicked Sync — potentially creating unexpected worksharing checkouts or failing on elements owned by other users. Prefer skipping borrowed elements or prompting before mutating on sync.

---

## 4. Worksharing & Automated Test Isolation

### 4.1 Worksharing Borrowing, Ownership, and Sync Conflicts

Directly from `Autodesk.Revit.DB.WorksharingUtils` in `RevitAPI.xml` (`2023–2027`):

- **`GetCheckoutStatus(doc, elementId)` & `GetModelUpdatesStatus(doc, elementId)` are locally cached and stale-prone:**
  > *"This method returns a locally cached value which may not be up to date with the current state of the element in the central... Also, the return value may not be dependable in the middle of a local transaction."*
- **Correct Checkout Pattern (Outside Transactions):**
  - Use **`WorksharingUtils.CheckoutElements(doc, ISet<ElementId>, TransactWithCentralOptions)`** (the 3-arg overload with options) rather than the 2-arg overload — `RevitAPI.xml` warns that the 2-arg overload *"would wait and retry endlessly until getting the lock of the central model"* on contention!
  - Batch element IDs into a single call per `RevitAPI.xml` guidance (matching how [RevitFamilyEnforcer.cs](../../src/Features/StandardsManagement/Addin/RevitFamilyEnforcer.cs) batches `WorksharingUtils.CheckoutWorksets`).
  - Note: Inside `IUpdater.Execute`, **do not** make network/central round-trips like `CheckoutElements`. If a workshared `ElementType` or `Material` is `OwnedByOtherUser` or `UpdatedInCentral`, skip renaming gracefully (no exception, no `ForbiddenForDynamicUpdateException`, no dialog) and record a non-blocking pending-rename state for save/sync/manual reconciliation.
- **Sync Conflicts on `ElementType` / `Material` Renames:**
  - `ElementType` and `Material` are project-scoped elements. When user A edits/renames a type or material, Revit borrows that element (or checks out its workset). If user B also modified/renamed that same element (or placed an instance referencing a stale/deleted type during a merge), Sync with Central fails or reports `UpdatedInCentral` / `DeletedInCentral` until Reload Latest.
  - Because `WorksharingUtils.RelinquishOwnership` explicitly states *"Newly added and modified elements cannot be relinquished until they have been synchronized with central"*, any automated pre-sync or live rename leaves the element owned by the user until Sync completes (so respect the user's sync relinquish options rather than calling `RelinquishOwnership` prematurely).
  - Never silently delete/merge a shared `ElementType` or `Material` inside `IUpdater.Execute` in a workshared model when another user may hold instances or ownership.

### 4.2 Gating Hooks for Standby Worker Pool ([ADR 0030](../adr/0030-clean-standby-worker-pool-and-clean-launch-shim.md)) & Journal Cleanliness ([ADR 0026](../adr/0026-revit-journal-telemetry-strategy.md))

Synthetic already has three layered isolation seams that any autonaming trigger must follow:

1. **Test Worker Process Bypass ([BootstrapApp.cs](../../src/Synthetic.Bootstrap/BootstrapApp.cs) & [ADR 0030](../adr/0030-clean-standby-worker-pool-and-clean-launch-shim.md)):**
   - **Standby Workers** launch with `SYNTHETIC_TEST_WORKER=1`, so `BootstrapApp.OnStartupCore` skips loading `Synthetic.Platform.Host.App` entirely (`App.OnStartup` never runs during automated **Revit Tests**).
   - Therefore, registering an `IUpdater` or `DocumentSaving` / `DocumentSynchronizingWithCentral` hook inside `App.OnStartup` will automatically stay inactive in normal **Revit Tests** unless a test explicitly instantiates/registers it.
2. **In-Process Explicit Opt-In / Suppression Scope (Matching [SettingsRuntimeOptions.cs](../../src/Platform/Settings/Core/SettingsRuntimeOptions.cs)):**
   - For any test that *does* exercise `App.OnStartup`, `OnDocumentOpen`, or the autonaming updater directly, provide a re-entrant `IDisposable` suppression/enable scope (analogous to `SettingsRuntimeOptions.BeginSuppressSyncDriftNotifications()` and `TilesViewerDocumentEventBridge.BeginSuppressDocumentChanged()`), and ensure tests that register an updater unregister it in `[TearDown]` / `finally` (`UpdaterRegistry.RemoveAllTriggers` + `UpdaterRegistry.UnregisterUpdater`), because `UpdaterRegistry` is an **application-wide singleton**.
   - Never leave an active updater enabled across tests in the same Revit worker process, and gate UI prompts/toasts behind `ProgressCoordinator.SuppressUI`.
   - Always register with `isOptional: true` so saved test fixtures (`.rvt`/`.rfa`) never embed mandatory missing-updater dialogs that would hang unattended workers or break interactive opens without the add-in.
3. **Journal Cleanliness ([ADR 0026](../adr/0026-revit-journal-telemetry-strategy.md)):**
   - `revit_journal_tool.py --assert-clean` fails (`exit 1`) on: (a) `.dmp` **Crash Dumps**, (b) orphaned open API transactions at EOF (`'inTransaction` without matching commit/rollback), and (c) unhandled `Synthetic.*` / `SyntheticTests.*` managed exception blocks.
   - Consequently:
     - Inside `IUpdater.Execute`, catch expected domain/name-collision errors (or isolate per-element `SubTransaction` rollbacks) so Revit never logs an unhandled `Synthetic.*` exception or cancels/suspends the updater.
     - Inside `DocumentSaving` / `DocumentSynchronizingWithCentral` / `DocumentOpened`, always execute writes through [DocumentTransactionExtensions.cs](../../src/Platform/Revit/Addin/DocumentTransactionExtensions.cs) (`ExecuteTransaction`) so transactions are deterministically committed or rolled back — zero orphaned transactions at EOF.
     - Do **not** let `IUpdater` or save hooks trigger unguarded exceptions in background documents during unrelated test runs (e.g., `TestTemplate` opens/saves).

---

## Open Questions Requiring Live Revit 2023–2027 Prototype Verification

The following runtime behaviors cannot be proven from static PE metadata or XML documentation alone and should be verified in a dedicated live Revit test/prototype before locking the architecture:

1. **`UpdaterRegistry.AddTrigger` filter acceptance matrix (2023–2027):** Confirm whether `ElementClassFilter(typeof(ElementType))`, `ElementClassFilter(typeof(Material))`, `ElementClassFilter(typeof(View))`, `ElementClassFilter(typeof(ParameterFilterElement))`, and `ElementMulticategoryFilter` are accepted at runtime despite the legacy *"only works with CategoryFilter and ParameterFilter"* XML remark.
2. **Exact parameter triggers for renaming & driving fields:** Verify whether `BuiltInParameter.ALL_MODEL_TYPE_NAME`, `SYMBOL_NAME_PARAM`, `MATERIAL_NAME`, `VIEW_NAME`, and custom shared/project type parameters fire `GetChangeTypeParameter(paramId)` reliably when edited in Type Properties, Material Browser, Project Browser, or API.
3. **`.rfa` Family Editor live interception:** Confirm what (if any) `ElementId` fires `IUpdater` / `DocumentChanged` when a user creates/modifies/renames a `FamilyType` in the Family Types dialog, and whether `FamilyManager.RenameCurrentType` works safely inside `IUpdater.Execute`.
4. **Collision merge via `doc.Delete` inside `IUpdater.Execute`:** Verify whether deleting a duplicate `ElementType` or `Material` (after repointing instances) succeeds cleanly inside `IUpdater.Execute` without throwing `ForbiddenForDynamicUpdateException` or triggering Revit failure dialogs.
5. **No-op `Execute()` and missing-updater metadata:** Confirm whether a saved `.rvt`/`.rfa` records an updater ID when `isOptional: true` vs. `false` and when `Execute()` inspects elements without modifying them.
