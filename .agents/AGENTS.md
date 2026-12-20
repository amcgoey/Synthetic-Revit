# Project Rules

## Context Pointers
- **Coding standards:** Read [CODING_STANDARDS.md](../CODING_STANDARDS.md) when authoring, refactoring, designing, or reviewing C#, XAML, ribbon/settings configs, or tests.
- **Domain vocabulary:** Consult [GLOSSARY.md](../GLOSSARY.md) when naming features, modules, types, tests, or issues.
- **Architecture decisions:** Check [docs/adr/](../docs/adr/) before modifying a subsystem's architecture or lifecycle.
- **Testing & verification:** Load [revit-tests](plugins/revit-development/skills/revit-tests/SKILL.md) to run tests or manage the Revit **Worker Pool**; read [testing-tdd.md](../docs/agents/testing-tdd.md) when writing tests or following `/tdd` / `/to-spec`; read [testing-workflows.md](../docs/agents/testing-workflows.md) for `/implement`, `/implement-spec`, `/code-review`, or `/code-review-loop` gates.
- **Project workflows:** Read [workflows.md](../docs/agents/workflows.md) when running `/prototype` (C#/WPF), writing `/pr` risk and blast-radius notes, saving `/research` notes, or building `/diagnosing-bugs` Revit feedback loops.

## Documentation Links
- **Relative links:** Use relative links (from repo root or the document's parent directory) for all markdown files inside the repository; omit `file:///` URLs and local user paths.

## Agent skills
### Issue tracker
GitHub Issues (`amcgoey/Synthetic-Revit`). See [issue-tracker.md](../docs/agents/issue-tracker.md).
### Triage labels
Canonical triage label vocabulary. See [triage-labels.md](../docs/agents/triage-labels.md).
### Domain docs
Single-context layout (`GLOSSARY.md` + `docs/adr/`). See [domain.md](../docs/agents/domain.md).
### File editing
- **Built-in tools:** Edit code and documentation files exclusively with direct built-in file-editing tools (`replace_file_content`, `multi_replace_file_content`, `write_to_file`, `edit_file`, `write_file`) rather than Python, PowerShell, or shell search-and-replace scripts.
