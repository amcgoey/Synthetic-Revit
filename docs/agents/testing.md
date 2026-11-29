# Testing & Verification Router

Synthetic splits automated verification across two seams:

1. **Headless Logic seam (`Synthetic.LogicTests`):** Pure `Core/` modules, ViewModels, `Fake<Slice>Adapter` test doubles, **RevitDOM** POCOs, and **Architecture Fitness Tests** running across `net48`, `net8.0-windows8.0`, and `net10.0-windows8.0` (plus quarantined `Synthetic.LegacyMockTests`).
2. **Revit Database seam (`Synthetic.RevitTests.<Year>`):** Live `Revit<Slice>Adapter` implementations, transactions, and **RevitDOM** translators executing inside real Revit processes via `RevitTemplateRollbackFixture` or `RevitIsolatedDocumentFixture`.

## Hard Boundary: `Autodesk.Revit.DB` Is Not Mockable

`Autodesk.Revit.DB` (`Document`, `Element`, `Parameter`, `Transaction`, `FilteredElementCollector`) wraps native C++ pointers and lacks public constructors. Dynamic proxy mocks (Moq, NSubstitute) fail with `InternalException` or access violations. Isolate Revit calls in `Addin/` behind `I<Slice>Adapter` (`Fake<Slice>Adapter` in [tests/Fixtures/Shared/](../../tests/Fixtures/Shared/)) or test live inside `Synthetic.RevitTests.<Year>`.

## Load Only the Branch Your Task Needs

- **Running tests, CLI flags, typed `[Category]` attributes, fixtures & clean-launch guarantees:** Read [revit-tests](../../.agents/plugins/revit-development/skills/revit-tests/SKILL.md).
- **Writing tests, 3-step TDD loop, C# test doubles & NUnit examples (`tdd`, `to-spec`, `implement`):** Read [testing-tdd.md](testing-tdd.md).
- **Verification gates (`code-review`, `code-review-loop`, `implement`) & `implement-spec` Worker Pool orchestration:** Read [testing-workflows.md](testing-workflows.md).
