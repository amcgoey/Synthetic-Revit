---
name: revit-external-events
description: Modeless Revit dispatch over ICoalescedRevitDispatcher<TAdapter>, DocumentBindingMode, lifecycle invariants, and SynchronousRevitDispatcher<TAdapter>. Use when authoring modeless WPF workflows, ExternalEvent dispatchers, or headless dispatcher tests.
---

# Revit Modeless External Events Playbook (`revit-external-events`)

Rung-3 reference for modeless Revit API execution under [CODING_STANDARDS.md](../../../../../CODING_STANDARDS.md) Pattern 7 and [ADR 0027](../../../../../docs/adr/0027-tiered-vertical-slice-architecture-and-seam-cqs.md).

## 1. Coalesced Dispatcher Contract (`ICoalescedRevitDispatcher<TAdapter>`)

Keep `ExternalEvent` construction inside `IExternalCommand.Execute` (never `static ExternalEvent` fields and never `ExternalEvent.Create(...)` inside `ViewModels/`, enforced by `FitnessRule.ExternalEventAndDialogPurity`):

* **Pure DI at Entry Point ([`CmdMergeDuplicates.cs`](../../../../../src/Features/MergeDuplicates/Addin/Commands/CmdMergeDuplicates.cs)):** Track one `_windowInstance` (`Focus()` if `IsLoaded`, cleared on `Closed`), construct [`CoalescedExternalEventDispatcher<TAdapter>`](../../../../../src/Platform/UI/Addin/CoalescedExternalEventDispatcher.cs), inject [`ICoalescedRevitDispatcher<TAdapter>`](../../../../../src/Platform/UI/Core/ICoalescedRevitDispatcher.cs) into the `Core/` ViewModel, and call `dispatcher.Dispose()` inside `window.Closed`.
* **Dispatch Modes ([`RevitDispatchMode`](../../../../../src/Platform/UI/Core/RevitDispatchMode.cs)):**
  * `RevitDispatchMode.RejectIfBusy` (default for writes/exports): returns `DispatchStatus.BusyRejected` whenever an active turn or pending slot exists.
  * `RevitDispatchMode.CoalesceLatest` (for non-mutating reads/refreshes): supersedes any unstarted `CoalesceLatest` pending slot (`DispatchStatus.Superseded`) or queues behind a non-mutation active turn; returns `BusyRejected` if an active or pending `RejectIfBusy` turn exists.
* **Typed Outcome ([`RevitDispatchOutcome<TOutcome>`](../../../../../src/Platform/UI/Core/RevitDispatchOutcome.cs)):** Every `DispatchAsync(...)` resolves on the WPF UI thread with `Status` ([`DispatchStatus`](../../../../../src/Platform/UI/Core/DispatchStatus.cs)), `Value`, and `ErrorMessage`. Keep modal dialogs (`ShowDialog()`, `TaskDialog.Show`) out of adapters and handlers; for modal commands, run synchronously inside `IExternalCommand.Execute` with [`ProgressCoordinator`](../../../../../src/Platform/UI/Addin/ProgressCoordinator.cs).
* **Active-Document vs. Pinned-Document Binding:** [`CmdMergeDuplicates.cs`](../../../../../src/Features/MergeDuplicates/Addin/Commands/CmdMergeDuplicates.cs) binds to `DocumentBindingMode.PinnedDocument`, whereas [`CmdProjectStandards.cs`](../../../../../src/Features/StandardsManagement/Addin/Commands/CmdProjectStandards.cs) binds to `DocumentBindingMode.ActiveDocument` over `ICoalescedRevitDispatcher<IStandardsManagementAdapter>`.

## 2. `DocumentBindingMode` Guards

[`CoalescedExternalEventDispatcher<TAdapter>`](../../../../../src/Platform/UI/Addin/CoalescedExternalEventDispatcher.cs) validates the active Revit `Document` before invoking `adapterFactory(app, validDocument)` on every turn:

| Mode | Validation & Terminal `DispatchStatus` | Typical Use |
| :--- | :--- | :--- |
| `DocumentBindingMode.PinnedDocument` | Requires `pinnedDocument` at construction; returns `DocumentClosed` if `!pinnedDocument.IsValidObject` or `DocumentMismatch` if `activeDoc` differs. | Multi-step modeless editors bound to the launch model (`CmdMergeDuplicates`). |
| `DocumentBindingMode.ActiveDocument` | Requires a valid active document; returns `NoActiveDocument` if `activeDoc == null || !activeDoc.IsValidObject`. | Document-following modeless palettes or toast actions. |

## 3. Five Lifecycle Invariants

[`CoalescedDispatchStateMachine`](../../../../../src/Platform/UI/Core/CoalescedDispatchStateMachine.cs) and [`CoalescedRevitDispatcherBase<TAdapter>`](../../../../../src/Platform/UI/Core/CoalescedRevitDispatcherBase.cs) enforce five invariants across all turns:

1. **Single Active + Single Pending Slot:** At most one turn executes and one slot waits; `CoalesceLatest` replaces only unstarted `CoalesceLatest` pending slots (`Superseded`) and never preempts `RejectIfBusy`.
2. **Raise-Denied Rollback:** If `ExternalEvent.Raise()` returns `Denied` or `TimedOut` (or throws `ObjectDisposedException`/`InvalidOperationException`), the newly enqueued slot completes immediately with `DispatchStatus.RaiseDenied` and clears `IsBusy`.
3. **Pre-Bind Document Validation:** `TryBindAdapter` validates `DocumentBindingMode` before calling `adapterFactory`, returning `DocumentClosed`, `DocumentMismatch`, or `NoActiveDocument` without invoking the adapter.
4. **Cooperative Cancellation:** `CancelCurrent()` cancels the active turn's `CancellationToken` and drains any unstarted pending slot as `DispatchStatus.Cancelled`; `OperationCanceledException` maps to `Cancelled`.
5. **Deterministic Deferred Disposal:** `Dispose()` drains pending slots as `Cancelled`, honors `cancelOnDispose`, and defers `_externalEvent.Dispose()` onto `_uiDispatcher.BeginInvoke` whenever a turn is active so Revit never disposes an in-flight `ExternalEvent`. Unhandled turn exceptions resolve as `DispatchStatus.Faulted` and emit a single-line `[DISPATCH_FAULT]` journal comment (`[revit-journal-telemetry](../revit-journal-telemetry/SKILL.md)`).

## 4. Headless & Smoke Testing (`SynchronousRevitDispatcher<TAdapter>`)

Use [`SynchronousRevitDispatcher<TAdapter>`](../../../../../tests/Fixtures/Shared/SynchronousRevitDispatcher.cs) in **Logic Tests** (`tests/Features/<Slice>/Logic/`) and `[RevitSmokeTest]` harnesses:

* Executes operations synchronously in-process against `Fake<Slice>Adapter` with `ProgressHistory` capture.
* Simulates every non-success [`DispatchStatus`](../../../../../src/Platform/UI/Core/DispatchStatus.cs) via `SimulatedStatus`, `SimulatedErrorMessage`, `StatusHook`, or `CancelCurrent()`.

## 5. Managed Transactions Inside Adapter Turns

Revit does **not** wrap `ExternalEvent` callbacks in automatic transactions. Route every write inside `Revit<Slice>Adapter` through [`DocumentTransactionExtensions`](../../../../../src/Platform/Revit/Addin/DocumentTransactionExtensions.cs) with explicit [`FailurePipelines`](../../../../../src/Platform/Revit/Addin/FailurePipelines.cs) per [`revit-transactions`](../revit-transactions/SKILL.md) and [`revit-failure-handling`](../revit-failure-handling/SKILL.md).
