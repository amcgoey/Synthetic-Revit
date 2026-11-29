# TDD & Writing Tests in Synthetic

Follow the global `tdd` skill using Synthetic's C# test seams and 3-step execution cadence. For CLI flags, typed `[Category]` attributes, and shared fixture lifecycles, see [revit-tests](../../.agents/plugins/revit-development/skills/revit-tests/SKILL.md).

## 3-Step TDD Feedback Cadence

1. **Step 1 — Headless Logic Loop:** Run `--version Logic` while iterating on `Core/`, ViewModels, `Fake<Slice>Adapter` doubles, **RevitDOM** POCOs, and **Architecture Fitness Tests**.
2. **Step 2 — Latest Revit Loop:** Run `--version <CURRENT_LATEST_VERSION>` (see [revit-config.md](revit-config.md)) when exercising `Revit<Slice>Adapter`, transactions, or **RevitDOM** translators.
3. **Step 3 — Multi-Version Sweep:** Omit `--version` once complete to run `Logic` plus all supported **Revit Versions** concurrently with automatic `--assert-clean` journal gating.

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
