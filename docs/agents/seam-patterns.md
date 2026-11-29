# Revit Seam Patterns & Dependency Deepening

Worked C# seam examples and dependency classification for `/codebase-design` and `/improve-codebase-architecture`, grounded in [CODING_STANDARDS.md](../../CODING_STANDARDS.md) (`Core/` in [Synthetic.Core](../../src/Synthetic.Core/Synthetic.Core.csproj), `Addin/` in `Synthetic<Year>`).

## Dependency Classification for Deepening

| Category | Synthetic Examples | Seam & Test Surface |
| :--- | :--- | :--- |
| **1. In-process pure `Core/`** | **RevitDOM** POCOs (`Synthetic.RevitDOM.Models`), `PocoIdentityService`, `MergeAnalysisEngine`, `SharedCoordinatesMath`, `SolarScheduleCalculator` | Collapse shallow helpers directly into deep `Core/` modules; test through the public interface in **Logic Tests** (`[UnitTest]`). |
| **2. Local-substitutable** | `PocoJsonSerializer`, `Config` (`Synthetic.Platform.Settings`), user prefs stores (`ShadowStudyUserPrefsStore`), filesystem streams, OpenXML `.xlsx` (`SheetIndexExporter`) | Keep the seam internal; test directly against streams or per-test temp folders in **Logic Tests**. |
| **3. Unmanaged Revit DB boundary** | `Document`, `FilteredElementCollector`, `DocumentTransactionExtensions`, `ExtensibleStorage`, `ModelDispatcher` | Define **one** narrow port `I<Slice>Adapter` in `src/Features/<Slice>/Core/Adapters/`, `Revit<Slice>Adapter` in `Addin/Adapters/`, and `Fake<Slice>Adapter` in [tests/Fixtures/Shared/](../../tests/Fixtures/Shared/). Verify `Core/` in **Logic Tests** and `Revit<Slice>Adapter` in **Revit Tests**. |
| **4. External / thread boundary** | `IFileDialogService`, `IFolderDialogService`, `IUserPromptService` (`Synthetic.Platform.UI`), `ICoalescedRevitDispatcher<TAdapter>` | Inject prompt ports and [ICoalescedRevitDispatcher&lt;TAdapter&gt;](../../src/Platform/UI/Core/ICoalescedRevitDispatcher.cs) (`CoalescedExternalEventDispatcher<TAdapter>` in [CmdMergeDuplicates.cs](../../src/Features/MergeDuplicates/Addin/Commands/CmdMergeDuplicates.cs); [SynchronousRevitDispatcher&lt;TAdapter&gt;](../../tests/Fixtures/Shared/SynchronousRevitDispatcher.cs) in **Logic Tests**). |

**One adapter vs. two:** **Direct Slices** (`Diagnostics`, `ViewManagement`, `Worksets`) execute in `Addin/Commands/` + `Addin/Utilities/` with zero pass-through interfaces until UI state or math earns `Fake<Slice>Adapter`.

## Worked C# Examples

### `Harvest -> Pure Plan -> Atomic Apply`

```csharp
// 1. Harvest at I<Slice>Adapter seam (Addin -> immutable Core snapshot)
IReadOnlyList<LinkRepositionGroupItem> groups = _adapter.GetLinkRepositionGroups();

// 2. Pure Plan in Core (zero Revit API; verified in Synthetic.LogicTests)
CoordinateTransformResult delta = SharedCoordinatesMath.ComputeAlignmentFromExpected(
    currentTransform,
    expectedTransform);

// 3. Atomic Apply at Revit<Slice>Adapter using DocumentTransactionExtensions
bool committed = _doc.ExecuteCommittedBatchGroup("Move Links to Shared Sites", () =>
{
    using Transaction tx = _doc.CreateTransaction(
        $"Reposition {group.TypeName}",
        FailurePipelines.ObserveOnly());
    tx.Start();
    // Apply pure plan transforms to Revit link instances...
    return tx.Commit() == TransactionStatus.Committed;
});
```

### `Seam CQS` (`I<Slice>Adapter`)

```csharp
namespace Synthetic.Features.SharedCoordinates.Adapters
{
    public interface ISharedCoordinatesAdapter
    {
        // Queries: side-effect-free, immutable DTO lists
        IReadOnlyList<LinkedModelItem> GetLoadedLinkedModels();
        IReadOnlyList<LinkRepositionGroupItem> GetLinkRepositionGroups();

        // Commands: pure request POCO in -> Typed Outcome Object out
        SyncSharedSitesSummary SyncSharedSites(SyncSharedSitesRequest request);
        RepositionLinksSummary RepositionLinks(RepositionLinksRequest request);
    }
}
```

### `Typed Outcome Object`

```csharp
// Deep Core exporter returns structured outcome rather than showing dialogs
SheetIndexExportOutcome outcome = new SheetIndexExporter().Export(
    selectedSheets,
    selectedRevisions,
    savePath,
    viewModel.PreserveSheetOrder);

// Entry command owns presentation decisions
if (!outcome.Succeeded)
{
    TaskDialog.Show("Export Dot Sheet Index", outcome.ErrorMessage ?? "Export failed.");
    return Result.Failed;
}
```
