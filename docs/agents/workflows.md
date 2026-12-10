# Project Workflows

Synthetic-specific conventions for the global `/prototype`, `/pr`, `/research`, and `/diagnosing-bugs` skills.

## `/prototype` — C# Logic & WPF/XAML Prototypes

When a single self-contained HTML demo cannot exercise existing C# or WPF types directly:

- **Headless C# Logic Harness (`Synthetic.LogicTests`):** Add one temporary `[TestFixture]` `[UnitTest]` class in `tests/Features/<Slice>/Logic/` (keeping `ArchitectureFitnessTests` green) with zero `Autodesk.Revit.DB` dependencies, print state transitions via `TestContext.WriteLine`, and run via `python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version Logic --filter <FixtureName>`. Move the prototype onto `prototype/<name>` once settled.
- **WPF / XAML Variant Views (`Addin/Views/`):** Create temporary `Prototype_VariantA_*.xaml` UserControls/DataTemplates inside `src/Features/<Slice>/Addin/Views/`, merge `<theme:SyntheticThemeDictionary />` per [Synthetic_UI_Theme_Specification.md](../Synthetic_UI_Theme_Specification.md), switch templates via a `ContentControl` bound to `CurrentVariant`, and keep prototypes read-only (zero live Revit mutations).

## `/pr` — Risk, One-Way Doors & Blast Radius

- **One-way doors:** Call out Extensible Storage schema modifications explicitly (persisted schemas in `.rvt` files cannot be rolled back easily).
- **Blast radius:** Check compatibility across supported **Revit Versions** (legacy `#if REVIT*` vs. `CURRENT_LATEST_VERSION` in `#else` per [revit-config.md](revit-config.md)), multi-TFM [Synthetic.Core.csproj](../../src/Synthetic.Core/Synthetic.Core.csproj) (`net48;net8.0-windows8.0;net10.0-windows8.0`), `Core/`/`Addin/` or **RevitDOM** seams, and `SyntheticThemeDictionary` UI shifts.
- **Execution evidence:** Include `test_executor.py` output (`--version Logic`, `--version <CURRENT_LATEST_VERSION>`, or full multi-version sweep) and `--assert-clean` journal telemetry output.

## `/research` — Saving Findings

Save cited research notes under `docs/research/YYYY-MM-DD-<topic>.md` using a fresh-context subagent that preserves web-search and file-write access.

## `/diagnosing-bugs` — Revit Feedback-Loop Menu

Construct the tightest **red-capable** loop in this order:

1. **Headless Logic Test:** `python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version Logic --filter "<TestName>"`
2. **Live Revit Test:** `python .agents/plugins/revit-development/skills/revit-tests/scripts/test_executor.py --version <CURRENT_LATEST_VERSION> --filter "<TestName>"`
3. **Revit Journal Telemetry:** `python .agents/plugins/revit-development/skills/revit-journal-telemetry/scripts/revit_journal_tool.py --analyze` / `--search "<pattern>"` / `--watch` (check **RAM Statistics** for memory/perf regressions).
4. **Replay a captured `RevitDOM` JSON payload** through the translation or merge pipeline in isolation.
5. **Multi-version differential loop:** Run `test_executor.py` across specific **Revit Versions** (see [revit-multi-versions](../../.agents/plugins/revit-development/skills/revit-multi-versions/SKILL.md)).
6. **Interactive Visual Studio + Revit debugger (last resort):** `powershell -File .agents/plugins/revit-development/skills/revit-debug-by-user/scripts/start_debugging.ps1`.
