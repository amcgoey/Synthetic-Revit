# TDD & Writing Tests in Synthetic

Follow the global `tdd` skill using Synthetic's C# test seams and 3-step execution cadence. For CLI flags, typed `[Category]` attributes, and shared fixture lifecycles, see [revit-tests](../../.agents/plugins/revit-development/skills/revit-tests/SKILL.md).

## Test Seams

Synthetic splits automated verification across two seams:

1. **Headless Logic seam (`Synthetic.LogicTests`):** Pure `Core/` modules, ViewModels, `Fake<Slice>Adapter` test doubles, **RevitDOM** POCOs, and **Architecture Fitness Tests** running across `net48`, `net8.0-windows8.0`, and `net10.0-windows8.0`.
2. **Revit Database seam (`Synthetic.RevitTests.<Year>`):** Live `Revit<Slice>Adapter` implementations, transactions, and **RevitDOM** translators executing inside real Revit processes via `RevitTemplateRollbackFixture` or `RevitIsolatedDocumentFixture`.

## Hard Boundary: `Autodesk.Revit.DB` Is Not Mockable

`Autodesk.Revit.DB` (`Document`, `Element`, `Parameter`, `Transaction`, `FilteredElementCollector`) wraps native C++ pointers and lacks public constructors. Dynamic proxy mocks (Moq, NSubstitute) fail with `InternalException` or access violations. Isolate Revit calls in `Addin/` behind `I<Slice>Adapter` (`Fake<Slice>Adapter` in [tests/Fixtures/Shared/](../../tests/Fixtures/Shared/)) or test live inside `Synthetic.RevitTests.<Year>`.

## 3-Step TDD Feedback Cadence

Execute every step through [test_executor.py](../../.agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py) (direct `dotnet test` on live `Synthetic.RevitTests.*` projects is blocked by MSBuild `SYN003`):

1. **Step 1 — Headless Logic Loop:** Run `test_executor.py --version Logic` while iterating on `Core/`, ViewModels, `Fake<Slice>Adapter` doubles, **RevitDOM** POCOs, and **Architecture Fitness Tests**.
2. **Step 2 — Latest Revit Loop:** Run `test_executor.py --version <CURRENT_LATEST_VERSION>` (see [revit-config.md](revit-config.md)) when exercising `Revit<Slice>Adapter`, transactions, or **RevitDOM** translators.
3. **Step 3 — Multi-Version Sweep:** Run `test_executor.py` (omitting `--version`) once complete to execute `Logic` plus all supported **Revit Versions** concurrently via the **Worker Pool** with automatic `--assert-clean` journal gating.

## Substitutable Boundaries

Mock only at external system boundaries (never internal collaborators, `RevitDOM` models, or comparison engines):

- **Slice Revit adapters:** Implement `Fake<Slice>Adapter` (`FakeSheetIndexAdapter`, `FakeSharedCoordinatesAdapter`, `FakeShadowStudyAdapter`) in [tests/Fixtures/Shared/](../../tests/Fixtures/Shared/) against narrow `I<Slice>Adapter` ports.
- **UI prompt ports:** Inject `FakeFileDialogService`, `FakeFolderDialogService`, `FakeUserPromptService`, or `FakeGuardrailPromptService` from [tests/Fixtures/Shared/](../../tests/Fixtures/Shared/) instead of opening modal dialogs inside ViewModels.
- **Filesystem & OpenXML I/O:** Test against per-test temp folders or streams in **Logic Tests**.
- **Specific ports over generic proxies:** Prefer focused interface methods (`LoadTemplate`, `SaveTemplate`) over generic dispatchers (`Execute(string commandName, params object[] parameters)`).

## NUnit Examples

### Good: Observable behavior at the public seam

```csharp
[TestFixture]
[UnitTest]
public class SheetIndexExporterTests
{
    [Test]
    public void Export_WithSelectedSheetsAndRevisions_ReturnsSucceededOutcomeAndWritesWorkbook()
    {
        var revisions = new[] { new SheetIndexRevisionModel("rev-1", "Permit Set", "2026-01-15", 1) };
        var sheets = new[] { new SheetIndexSheetModel("s-1", "A101", "Floor Plan", new[] { "rev-1" }) };
        string outputPath = Path.Combine(Path.GetTempPath(), $"DotSheetIndex_{Guid.NewGuid():N}.xlsx");

        SheetIndexExportOutcome outcome = new SheetIndexExporter().Export(sheets, revisions, outputPath);

        Assert.IsTrue(outcome.Succeeded);
        Assert.AreEqual(1, outcome.ExportedSheetCount);
        Assert.IsTrue(File.Exists(outputPath));
    }
}
```

```csharp
[TestFixture]
[RevitAdapterTest]
public class StandardSerializationEngineRevitTests : RevitTemplateRollbackFixture
{
    [Test]
    public void ToRevit_MaterialModel_UpdatesMaterialInDocument()
    {
        WithRolledBackDocument(doc =>
        {
            var template = new MaterialModel { Name = "Synthetic Finish 01", Color = new ColorModel(255, 0, 0) };
            IEnumerable<SerializationResultModel> results = new StandardSerializationEngine().ToRevit(new[] { template }, doc);

            Assert.IsTrue(results.All(r => r.Success));
            Material? created = new FilteredElementCollector(doc)
                .OfClass(typeof(Material))
                .Cast<Material>()
                .FirstOrDefault(m => m.Name == "Synthetic Finish 01");
            Assert.IsNotNull(created);
            Assert.AreEqual(255, created!.Color.Red);
        });
    }
}
```

### Seam & Assertion Discipline

- **Test through public interfaces:** Verify observable state on the public ViewModel/module surface rather than reflecting on private fields (`GetField("_allProjectSheets", BindingFlags.NonPublic | ...)`) or asserting internal collaborator calls (`mockPurge.Verify(...)`).
- **Use independent expected values:** Assert against independent, known-good literals (`Assert.That(IdentityUtility.ComputeKey(model), Is.EqualTo("WallType::Exterior 8in"))`) rather than recomputing the implementation's expression (`$"{model.Class}::{model.Name}"`).
