# Research Report: Parameter-Driven BIM Naming Rule Grammars & Token/Formula Editor UX Patterns

**Date:** 2026-12-31  
**Ticket:** [Research parameter-driven BIM naming rule grammars and token/formula editor UX patterns](https://github.com/amcgoey/Synthetic-Revit/issues/499)  
**Parent Map:** [Wayfinder: Parameter-Driven Element Type & Standard Autonaming](https://github.com/amcgoey/Synthetic-Revit/issues/487)  
**Scope:** Primary-source survey of BIM/CAD naming standards, Revit naming/renaming tools, Revit API naming and unit-formatting constraints, and desktop/WPF rule-editor UX patterns compatible with Synthetic's `Core/` vs. `Addin/` architecture (`net48;net8.0-windows8.0;net10.0-windows8.0`, C# 9.0) and [Synthetic_UI_Theme_Specification.md](../Synthetic_UI_Theme_Specification.md).

**Primary Sources Consulted:**
- **Standards & Validators:**
  - ISO 19650-2 / UK National Annex (2021 revision) via [UK BIM Framework Guidance Hub](https://ukbimframework.org/standards-guidance/)
  - Autodesk Construction Cloud / Autodesk Docs Naming Standards: [File Naming Standards](https://help.autodesk.com/view/DOCS/ENU/?guid=Naming_Standards), [Create Naming Standards](https://help.autodesk.com/view/DOCS/ENU/?guid=Create_Naming_Standards), [Edit Naming Standards](https://help.autodesk.com/view/DOCS/ENU/?guid=Edit_Naming_Standards), [Apply Naming Standards to Folders](https://help.autodesk.com/view/DOCS/ENU/?guid=Apply_Naming_Standards_To_Folders), [The File Holding Area](https://help.autodesk.com/view/DOCS/ENU/?guid=The_File_Holding_Area)
  - buildingSMART Information Delivery Specification (IDS): [github.com/buildingSMART/IDS](https://github.com/buildingSMART/IDS) (Applicability, Requirements, 6 Facets, Complex Restrictions)
  - NBS BIM Object Standard (Section 5: Metadata Requirements & Subsection 5.1 Naming Standards) via `thenbs.com`
  - Autodesk BIM Interoperability Tools (Model Checker / Configurator & Standardized Data Tool) via `help.autodesk.com` / `interoperability.autodesk.com`
- **Revit API & Native Naming Features:**
  - Autodesk Revit PDF Export *Edit Naming Rules* and Schedule *Combine Parameters* documentation (`help.autodesk.com`)
  - Autodesk Revit API (`Autodesk.Revit.DB`): `NamingUtils.IsValidName`, `NamingUtils.CompareNames`, `ElementType.Name`, `ElementType.Duplicate`, `FamilySymbol`, `Material.IsNameUnique`, `UnitFormatUtils.Format`, `FormatOptions` (`UseDefault`, `Accuracy`, `SuppressTrailingZeros`, `CanSuppressTrailingZeros`) via `help.autodesk.com` / [revitapidocs.com](https://www.revitapidocs.com/)
- **Established Revit & Desktop Naming Tools:**
  - DiRootsOne documentation: [FamilyReviser — Edit](https://docs.dirootsone.diroots.com/docs/dirootsone/familyreviser/edit/), *SheetGen*, *ReOrdering*, *ParaManager*, *OneFilter* ([docs.dirootsone.diroots.com](https://docs.dirootsone.diroots.com/))
  - Ideate Software documentation: *Ideate ReNumber*, *Ideate ExportHub*, *Ideate BIMLink*, *Ideate StyleManager* ([support.ideatesoftware.com](https://support.ideatesoftware.com/))
  - Guardian for Revit (`getguardian.tech`) — conditional `AND`/`OR` rules, top-to-bottom model registration precedence, mappings, and exceptions
  - UNIFI Batch Editor, AVAIL hash-based content identity, and Kinship model health checks (`help.autodesk.com`, `getavail.com`, `kinship.io`)
  - Desktop renaming analogs: Microsoft PowerRename (`learn.microsoft.com`), Mp3tag Format Strings & scripting functions (`docs.mp3tag.de`), Bulk Rename Utility (`bulkrenameutility.co.uk`), Adobe Lightroom Classic *Filename Template Editor* (`helpx.adobe.com`)
- **Synthetic Repo Context:**
  - [CODING_STANDARDS.md](../../CODING_STANDARDS.md), [GLOSSARY.md](../../GLOSSARY.md), [Synthetic_UI_Theme_Specification.md](../Synthetic_UI_Theme_Specification.md)
  - [SyntheticTheme.xaml](../../src/Platform/UI/Addin/SyntheticTheme.xaml), [SyntheticThemeDictionary.cs](../../src/Platform/UI/Addin/SyntheticThemeDictionary.cs)
  - `src/Platform/UI/Core/` (`ViewModelBase.cs`, `RelayCommand.cs`, `ICoalescedRevitDispatcher.cs`, `ExecutionSummaryViewModel.cs`)
  - `src/Platform/Settings/Core/` (`ISettingModule.cs`, `SettingsModuleRegistry.cs`, `SettingsModuleKeys.cs`)

---

## Executive Summary

Established BIM standards and Revit renaming tools converge on a **structured, composable part-list grammar** (rather than free-form Turing-complete formula strings) paired with **deterministic specificity precedence**, **explicit lookup dictionaries**, **non-destructive escape hatches**, and **live before/after preview grids**. Free-form expression languages (Excel formulas, Python scripts, raw regex) are expressive but brittle for non-programmer BIM teams; conversely, naive fixed-delimiter concatenators (Autodesk Docs, native Revit PDF Naming Rules, Schedule *Combine Parameters*) break down when optional parameters are blank, when values contain the delimiter, or when dimensions require precision/zero-padding control.

| Research Dimension | Industry Consensus & Primary-Source Findings | Recommended Design Target for Synthetic |
|---|---|---|
| **1. Rule Matching & Specificity** | Two distinct patterns dominate: **facet-based applicability** (buildingSMART IDS: Entity + Property/Material/Classification predicates) and **ordered first-match rule lists** (Guardian for Revit). Native Revit tools bind only by single scope/category. | Combine **typed structural scoping** (`DocumentScope` + `Category` + optional `FamilyName`/system-type class + optional `AND` parameter predicate) with **deterministic specificity scoring** (tie-broken by explicit rule priority order). |
| **2. Token & Expression Primitives** | Mature builders compose ordered `Part` objects: *Constant/Literal*, *Parameter*, *Variable*, *Counter* (Ideate ExportHub/ReNumber, DiRoots SheetGen/ReOrdering, Revit PDF Rules). Standards rely heavily on **abbreviation lookup tables** (ISO 19650, NBS, BS 8541-1, USACE, Standardized Data Tool). Advanced desktop renamers (Mp3tag) add **conditional groups** so delimiters vanish when inner tokens are blank. | Ship a **closed JSON-serializable AST / ordered segment list** in `Core/` supporting: literals, parameter tokens, formatters (unit/precision/fraction/padding), string transforms (case, trim, replace/regex capture), dictionary lookup maps, conditional/optional groups with fallback text, and **automatic delimiter suppression**. |
| **3. Escape Hatches & Manual Coexistence** | Production CDEs separate **compliant** from **non-compliant** elements via a *Holding Area* / quarantine rather than silent corruption (Autodesk Docs). Guardian supports rule-specific exceptions and model-level overrides. Revit API enforces hard character rules (`NamingUtils.IsValidName`) and scoped uniqueness (`ArgumentException` / `Material.IsNameUnique`). | Support **explicit per-element opt-out** (boolean or marker parameter / pattern), **preserved custom suffix** segment (user-owned tail), **configurable missing-parameter policy** (`SkipWithDiagnostic` default; optional `Placeholder` or `Quarantine` bucket), and **pre-commit collision & `IsValidName` validation**. |
| **4. Rule-Editor & Preview UX** | Single-line free-text token editors cause syntax errors; raw `RichTextBox` + `InlineUIContainer` in WPF introduces severe caret/MVVM/clipboard friction. Effective desktop BIM UIs combine **discrete chip/part composers** (Ideate ExportHub, Lightroom *Filename Template Editor*, WPF `ItemsControl` + `WrapPanel`) with a **live sample preview and before/after diff table** (PowerRename, DiRoots, BRU, Revit *Combine Parameters*). | Build an **`ItemsControl`-based ordered token/segment composer** (`ObservableCollection<RuleSegmentViewModel>`) with per-segment inspector drawer/popover, **live active-document sample preview**, and a **mandatory before/after diff grid** styled via `<theme:SyntheticThemeDictionary />` (`#1C1B1A` / `#252423` / `#E65100` / `#C2A26A` / `#D37B75`). |

---

## 1. Rule Matching & Specificity Precedence

### 1.1 How Established BIM Engines Bind Rules to Targets

| Standard / Tool | Binding Axes | Evaluation & Precedence Model | Primary-Source Notes |
|---|---|---|---|
| **ISO 19650-2 (UK NA 2021)** | CDE information container level (folder/project scope); 7 mandatory fields (`Project`, `Originator`, `Functional Breakdown`, `Spatial Breakdown`, `Form`, `Discipline`, `Number`). | Single uniform convention per container class; *Status* and *Revision* live outside the name string as metadata attributes. | UK BIM Framework Guidance Hub (`ukbimframework.org/standards-guidance/`). Note: 2021 UK NA renamed *Volume/System* → *Functional Breakdown*, *Level/Location* → *Spatial Breakdown*, *Type* → *Form*, *Role* → *Discipline*. |
| **Autodesk Docs / ACC Naming Standards** | Folder-level enforcement (`Apply Naming Standards to Folders`). | One active naming standard per enforced folder. No sub-category or predicate branching within a folder standard. | [File Naming Standards](https://help.autodesk.com/view/DOCS/ENU/?guid=Naming_Standards), [Apply Naming Standards to Folders](https://help.autodesk.com/view/DOCS/ENU/?guid=Apply_Naming_Standards_To_Folders). |
| **buildingSMART IDS** | Two-part `Specification`: **Applicability** filters *which* elements match; **Requirements** checks *what* they must satisfy. Six facet types: `Entity`, `Attribute`, `Classification`, `Property`, `Material`, `PartOf`. | Set-based: every matching `Specification` applies independently (since IDS is a validator, not a generator). Restrictions support *Simple Value*, *Enumeration*, *Pattern* (regex), *Bounds*, and *Length*. | [github.com/buildingSMART/IDS](https://github.com/buildingSMART/IDS). Directly relevant model for predicate-based scoping (`Category` + `Material` + `Property` + `Classification`). |
| **Autodesk Model Checker** | Checkset XML filters combining element categories, type/instance flags, parameters, and operators including `Matches RegEx`. | Independent pass/fail checks per filter; no name-generation conflict resolution. | `interoperability.autodesk.com` / `help.autodesk.com` (Model Checker Configurator documentation). |
| **Guardian for Revit** | Conditional rules using filenames, file locations, family categories, family types, type names, and parameter values, combined with `AND` / `OR` logic. | **Top-to-bottom first-match** (specifically documented for Model Registration Rules: executes sequentially until the first matching rule hits). Separate Project Configurations handle firm vs. client/regional overrides. | `getguardian.tech` documentation for Rules & Project Configurations. |
| **DiRootsOne (*FamilyReviser*, *OneFilter*)** | Interactive selection tier (*Whole Model*, *Active View*, *Current Selection*) + Category/Family checkboxes. *OneFilter* supplies upstream rule-based selection. | Explicit user invocation on the currently selected set; no persistent background rule precedence. | [FamilyReviser — Edit](https://docs.dirootsone.diroots.com/docs/dirootsone/familyreviser/edit/) and *OneFilter* docs (`docs.dirootsone.diroots.com`). |
| **Ideate *ExportHub* / *ReNumber*** | *ExportHub*: deliverable rule per export setup (`Sheets.rule`, `Views.rule`). *ReNumber*: category/rule preset applied interactively. | Explicit rule selection per job or setup. | [support.ideatesoftware.com](https://support.ideatesoftware.com/). |
| **Native Revit PDF Export** | Per *Export Setup* (`Edit Naming Rules`), scoped to individual exported views/sheets. | Single rule per saved Export Setup (disabled when *"Combine selected views and sheets into a single PDF file"* is checked). | `help.autodesk.com` (Revit PDF Export Naming Rules). |

### 1.2 Specificity Precedence Models Compared

When a naming **generator** (unlike a validator like IDS) matches both a broad category rule (e.g., all `Walls`) and a narrow rule (e.g., `Basic Wall` where `Function == Interior` and `FamilyName == "Basic Wall"`), **exactly one rule must win** so autonaming remains deterministic:

| Model | How Winner Is Selected | Pros | Cons |
|---|---|---|---|
| **A. Ordered First-Match List** (Guardian model) | Evaluate rules top-to-bottom; first match wins. | Simple to explain; drag-to-reorder UI makes precedence visible. | Fragile when rules are merged/imported from firmwide + project layers (a broad rule accidentally placed above a narrow rule shadows it silently). |
| **B. Deterministic Specificity Scoring** (CSS-like) | Score by structural narrowness: e.g., `(ExactFamilyName / SystemTypeClass, PredicateClauseCount, Category, DocumentScope)` and break ties by explicit numeric `Priority` (then deterministic rule ID). | Importing a firmwide base rule and adding a project-specific exception "just works" regardless of list order; easy to test headlessly in `Core/`. | UI must clearly show *why* a rule won (e.g., "Matched rule: `Walls - Interior GWB` (specificity 4, shadows `Walls - Default`)"). |
| **C. Rule Inheritance / Overlay** | Child rule inherits segments from parent category rule and overrides only specific slots. | Reduces duplication across similar families. | Harder to reason about in previews and harder to author for casual BIM leads; high schema complexity for v1. |

**Recommendation for Synthetic:** Adopt **Model B (Deterministic Specificity Scoring)** over a typed target selector modeled after IDS `Applicability`:
1. `TargetKind` (`ElementType`, `Material`, `ViewTemplate`, `ViewSchedule`)
2. `DocumentScope` (`Any`, `ProjectOnly`, `FamilyOnly` — reusing Synthetic's existing **Document Scope** vocabulary from [GLOSSARY.md](../../GLOSSARY.md))
3. `Category` (optional `BuiltInCategory` / canonical name)
4. `FamilyOrClass` (optional exact or wildcard match on `FamilyName` / system-type class)
5. `Predicates[]` (0..N `AND`-joined conditions on parameter values: `Equals`, `NotEquals`, `Contains`, `StartsWith`, `MatchesRegex`, `IsEmpty`, `IsNotEmpty`, `NumericCompare`)

Specificity tuple comparison (higher wins): `(hasFamilyOrClass, predicateCount, hasCategory, isSpecificDocumentScope, explicitPriority, ruleId)`. Additionally, support a **Preview Winner Explanation** column in the dry-run diff so users always see which rule matched and whether another rule was shadowed.

---

## 2. Token & Expression Primitives

### 2.1 Survey of Primitives Across Standards & Tools

Real architectural naming standards require more than concatenating raw `Parameter.AsString()` values. Comparing standards and tools shows where each primitive appears:

| Primitive | ISO 19650 / ACC Docs | NBS / BS 8541-1 / USACE | Revit Native (PDF / Schedule) | DiRootsOne (*SheetGen* / *ReOrdering*) | Ideate (*ExportHub* / *ReNumber*) | Mp3tag / Desktop Renamers |
|---|---|---|---|---|---|---|
| **Literal text & separators** | Single global delimiter (`-`, `_`, or `.`); hyphens reserved in ISO 19650. | `_` field delimiter, `-` sub-field, lowercase `x` between dimensions (`0926x2040`). | Per-parameter prefix/suffix + separator (default `-`). | Default + custom field separator & custom text fields. | `Constant` part (text, spaces, `-`, `_`; bans OS-illegal chars in ExportHub). | Arbitrary literal text runs. |
| **Parameter tokens** | Fixed metadata fields (`Project`, `Originator`, etc.). | Conceptual fields (`Role`, `Source`, `Type`, `Subtype`, `Differentiator`). | Built-in/shared parameters on element/sheet/view. | Selectable project/shared parameters. | `Parameter` / `Field` + `Variable` (`Date`, `User`, `Filename`, `Version`). | Metadata placeholders (`%artist%`, `<tag>`). |
| **Unit, precision & zero-padding** | Fixed-width sequential `Number` field. | Zero-padded dimensions (`0900–2100`, `0926x2040`); max 50-char guidance (NBS). | Inherits Revit display format (no per-rule format override). | Counter start/step; reset counter on parameter change (*ReOrdering*). | `Increment` numeric/alpha sequence (*ReNumber*). | `$num(%track%,2)` zero-padding; PowerRename date tokens (`$YYYY`, `$MM`, `$DD`). |
| **String transforms** | Strict character sets; no spaces/special chars. | CamelCase inside fields (NBS); no spaces/symbols (`A–Z`, `a–z`, `0–9`, `_`, `-`). | None in native naming dialog. | Find & Replace + Match Case (`Aa`) in *FamilyReviser*/*ParaManager*. | None documented as inline transforms in *ExportHub*/*ReNumber*. | Case conversion, trim, replace, regex capture (`$1`, `$2` in PowerRename). |
| **Dictionary / abbreviation maps** | Code lists per field (e.g., `A` = Arch, `S` = Struct, `M` = Model). | Standardized lookups (`EXT`/`INT`, `GWB`, `HM`, `CONC`, `STL`, `FD30`/`FD60`). | None natively (Autodesk *Standardized Data Tool* provides Excel picklists separately). | None built into rename rule string. | Excel formulas in *BIMLink* / *RushForth* handle lookups externally. | Scripting lookup functions / external mapping tables. |
| **Conditional / fallback tokens** | Required fields enforced; optional *Related Attributes* separate from filename. | Optional `Differentiator` field omitted for generic objects. | None natively. | None documented. | *Prompt for value* constant (*ReNumber*). | Bracketed optional groups `[...]` (Mp3tag): emitted **only** if inner token resolves non-empty. |
| **Automatic delimiter suppression** | **Not supported** — warns that attribute containing delimiter breaks File Validator parsing. | Hand-authored docs omit empty fields. | **Not supported** — blank parameter can leave dangling/double separators in *Combine Parameters*. | Workaround: move delimiter into preceding/following parameter's prefix/suffix (noted in Naviate workflows too). | Blank parameters can yield `--` / `__` or preview warnings unless cleaned upstream. | Handled cleanly via conditional groups `[ - %subtitle%]` or delimiter-joining non-empty segments. |

### 2.2 Critical Revit API Constraints for Number & Unit Formatting

When building formatters for Revit parameters (e.g., turning an internal length `3.0` ft into `3'-0"`, `36"`, `036`, or `914`), primary Revit API documentation highlights four concrete pitfalls:

1. **Internal units vs. display string:** Revit stores lengths internally in decimal feet. Calling `Parameter.AsValueString()` reflects the *document's* current Project Units, which breaks cross-project determinism if one model uses `Feet and Fractional Inches` and another uses `Millimeters`.
2. **Explicit `UnitFormatUtils.Format` + `FormatOptions`:** Use `UnitFormatUtils.Format(Units, ForgeTypeId specTypeId, double value, bool forEditing, FormatValueOptions)` with a rule-scoped `FormatOptions`:
   - Must set `FormatOptions.UseDefault = false` before reading or mutating `Accuracy` or `SuppressTrailingZeros` (otherwise Revit throws `InvalidOperationException`).
   - `Accuracy` is expressed in **display units** (not internal feet), rounding to the nearest multiple.
   - `SuppressTrailingZeros` applies only to decimal formats—guard with `FormatOptions.CanSuppressTrailingZeros()` before setting it (fractional inches, feet-and-inches, and meters-centimeters throw `InvalidOperationException`).
3. **Pure `Core/` vs. Revit `Addin/` split:** Because Synthetic's `Core/` assembly allows zero `Autodesk.Revit.*` references ([CODING_STANDARDS.md](../../CODING_STANDARDS.md)), harvest typed parameter values at the `I<Slice>Adapter` seam into immutable POCOs (`RawDoubleInternal` / `SpecKind` / `DisplayString` / `StringValue` / `IntegerValue` / `ElementRefName`). Then **pure `Core/` formatters** (feet-and-inches fractions, decimal inches/mm/cm/m, precision rounding, trailing-zero stripping, integer zero-padding) run identically in headless **Logic Tests** across `net48`, `net8.0-windows8.0`, and `net10.0-windows8.0`.
4. **Revit character & length restrictions:**
   - `NamingUtils.IsValidName(string)` checks Revit's prohibited character rules (`{`, `}`, `[`, `]`, `|`, `;`, `<`, `>`, `?`, `` ` ``, `~`, plus path-sensitive characters like `\`, `/`, `:`, `*`, `"` on views/sheets/cloud names), **but does NOT check uniqueness**.
   - `ElementType.Duplicate(string)` and setting `ElementType.Name` throw `ArgumentException` for empty strings, prohibited characters, or collisions within scope.
   - Note scoping differences: `FamilySymbol` names must be unique **within their parent `Family`** (two different families may share `"36\" x 84\""`), while `Material` names must be unique **document-wide** (checkable via `Material.IsNameUnique(Document, string)`).
   - `NamingUtils.CompareNames(string, string)` implements Revit's native alphanumeric-aware comparison order.
   - **External standard limit:** NBS BIM Object Standard recommends keeping object names within 50 characters; Windows/Revit path limits apply to saved `.rfa` paths and exported views/sheets. A rule's output validator should warn on configurable max-length thresholds.

### 2.3 Delimiter-Conflict & Delimiter-Suppression Invariants

A recurring failure mode documented in Autodesk Docs (`help.autodesk.com/view/DOCS/ENU/?guid=Edit_Naming_Standards`) is **delimiter collision**: *"If a naming convention attribute value contains the same character as the delimiter in the naming standard, the attribute won't display correctly in the validator."*

Design the `Core/` evaluation pipeline with **two explicit stages** instead of raw string concatenation:

1. **Per-Segment Evaluation:** Each segment evaluates to `EvaluatedSegment { Text, IsEmpty, IsOptional, LeadingDelimiter, TrailingDelimiter, SourceKind }`.
   - Transforms execute inside the segment in a fixed, predictable pipeline: `Raw Value → Unit/Number Format → Lookup Map → String Transforms (Trim, Replace/Regex, Case, MaxLen) → Fallback (if empty)`.
2. **Join & Delimiter-Suppression Pass:**
   - **Conditional / Optional Group:** Wraps 1..N child segments; if *all* dynamic (non-literal) children evaluate empty, the entire group collapses to empty (suppressing attached prefix/suffix text such as `" - "` or `" (" / ")"`).
   - **Auto-Join with Separator:** When joining sibling segments with a rule separator (e.g., `" - "` or `"_"`), empty segments are dropped *before* joining—so `["INT", "", "GWB"]` renders `"INT - GWB"`, never `"INT -  - GWB"` or `"INT - GWB - "`.
   - **Post-Join Sanitization & Validation:** Collapse accidental duplicate whitespace (configurable), strip/replace Revit-prohibited characters per `NamingUtils.IsValidName` parity (or flag as an error rather than silently mutating), and warn if a dynamic value contains the rule's reserved delimiter (preventing round-trip parse ambiguity).

### 2.4 Lookup / Abbreviation Dictionary Primitive

Across ISO 19650, BS 8541-1, NBS, and USACE, real naming standards map verbose human parameter values to terse codes (e.g., `"Gypsum Wall Board"` → `"GWB"`, `"Interior"` → `"INT"`, `"Exterior"` → `"EXT"`, `"1 Hour"` → `"1HR"`, `"Hollow Metal"` → `"HM"`). Supporting named, reusable **Lookup Maps** directly in the ruleset JSON avoids fragile nested `IF(...)` formulas:

```json
{
  "id": "wall-function-abbr",
  "name": "Wall Function Abbreviations",
  "caseInsensitive": true,
  "trimKeys": true,
  "entries": {
    "Interior": "INT",
    "Exterior": "EXT",
    "Foundation": "FND",
    "Retaining": "RET"
  },
  "unmatchedPolicy": "PassThrough" // or "UseFallback" | "Empty" | "DiagnosticWarning"
}
```

Making `unmatchedPolicy` explicit prevents silent data loss when a designer introduces an unexpected material name while still letting strict standards flag unmapped values during preview validation.

---

## 3. Escape Hatches & Manual Coexistence

Production BIM models always contain intentional one-off types, legacy elements lacking newly required parameters, and manufacturer content that teams do not want silently clobbered.

### 3.1 Observed Patterns in Mature BIM Tools

| Coexistence Mechanism | Where Seen in Primary Sources | Trade-offs |
|---|---|---|
| **Quarantine / Holding Area** | Autodesk Docs ([The File Holding Area](https://help.autodesk.com/view/DOCS/ENU/?guid=The_File_Holding_Area)): non-compliant uploads are routed to a Holding Area for admin review/rename instead of silently entering or being corrupted. | Keeps compliant items moving while surfacing exceptions clearly instead of failing the entire batch. |
| **Exception Configurations & Overrides** | Guardian for Revit (`getguardian.tech`): model-level overrides, manual registrations, and project-specific configurations bypass global firmwide rules for sandboxes or client exceptions. | Prevents automation from fighting legitimate project-specific needs. |
| **Rule-Level Scoping / Pre-Filtering** | DiRoots *OneFilter* + *FamilyReviser*; Naviate pre-filtering: exclude incomplete or exempted elements *before* running batch rename. | Works well for manual batch runs, but requires an explicit persisted marker for repeatable/automated runs. |
| **Preserve Unmatched Tail / Suffix** | Practical BIM workflows and desktop rename tools (find/replace preserving existing custom suffixes, or explicit free-text parameter segment appended at end). | Allows designers to add `" - Custom Corner Condition"` or `" (Existing)"` without breaking rule compliance—*provided* the suffix lives in a structured parameter (e.g., `Type Comments` or `Custom Name Suffix`) rather than ad-hoc parsing of the name string. |
| **Soft-Fail Diagnostics vs. Hard Blocking** | Guardian custom command messages + telemetry; Ideate preview warnings; Autodesk Docs validator errors. | Soft warnings + explicit skip/review keep production unblocked; hard blocks should be reserved for invalid Revit characters or duplicate-name collisions. |

### 3.2 Recommended Escape-Hatch Policy for Synthetic

1. **Opt-out Marker (First-Class Exemption):**
   - Check a configurable opt-out condition **before** rule execution (e.g., a boolean/Yes-No shared parameter like `Synthetic_LockName == true`, or a prefix/marker token rule). Opted-out elements appear in the preview diff under an `Exempted (Locked)` status with zero mutation.
2. **Structured Custom Suffix (Preferred over Regex Tail-Scraping):**
   - Include an optional trailing parameter segment (e.g., `[ - {Custom Suffix / Type Comments}]`) inside rules rather than attempting brittle reverse-parsing of free-form text typed directly into `ElementType.Name`. Reverse-parsing fails whenever a user edits an earlier part of the name or uses the delimiter character inside their note.
   - *(Optional fallback for migration only:)* A one-time import/audit helper may offer to extract unrecognized tails into the suffix parameter for human approval.
3. **Missing Required Driving Parameter Policy (Per-Rule Setting):**
   - **`SkipWithDiagnostic` (recommended default):** Do not rename; record in the **Typed Outcome Object** (`MissingParameters[]`) and surface in the preview/summary grid so partial names like `"W--GWB"` never replace readable legacy names.
   - **`Placeholder`:** Substitute a configured sentinel (e.g., `"TBD"` or `"??"`) for early schematic modeling where incomplete types still need tagging.
   - **`Quarantine`:** Flag into a separate "Needs Data" review bucket (modeled on Autodesk Docs' *Holding Area*) with one-click filtering so BIM leads can fix parameters in batch and re-run.
4. **Collision Resolution Policy:**
   - Because `ElementType.Name` uniqueness is scoped per `Family` (loadable) or category/class (system) and `Material.Name` is document-wide, pre-compute the full target name set **before** opening the Revit write transaction (per Synthetic's **Harvest → Pure Plan → Atomic Apply** pattern in [CODING_STANDARDS.md](../../CODING_STANDARDS.md)).
   - Never silently append `_1` / `_2` by default on type standards—duplicate generated names usually mean two types share identical driving parameters and should either be flagged as a **Merge Candidate** (cross-linkable conceptually to Synthetic's **Duplicate Merging** / `AliasSwapEngine`) or **Blocked With Collision Diagnostic**. Offer opt-in disambiguation (`NumericSuffix`) only if a rule explicitly permits it.

---

## 4. Rule-Editor & Dry-Run Preview UX Patterns (Desktop / WPF)

### 4.1 Comparison of Authoring Paradigms

| UX Paradigm | Representative Tools | Authoring Error Risk | Power / Expressiveness | WPF + MVVM Implementation Fit |
|---|---|---|---|---|
| **A. Ordered Chip / Part Builder** (`ItemsControl` + `WrapPanel` + Segment Inspector) | Ideate *ExportHub* / *ReNumber* ("Add a Part"), Lightroom *Filename Template Editor*, DiRoots *SheetGen* / *ReOrdering* | **Low.** Cannot produce unmatched braces or syntax errors; invalid parameter names prevented by picker dropdown. | **High** when each chip opens a compact inspector for formatter, lookup map, case, fallback, and optional/conditional flag. | **Excellent.** Every chip is a `RuleSegmentViewModel` in an `ObservableCollection<T>` bound to `DataTemplateSelector`. Full keyboard/tab/command support with zero `FlowDocument` hacks. |
| **B. Raw Text Template + Autocomplete** (`{Width:000} - {Mat|map:wall}`) | Mp3tag format strings, custom regex/template boxes | **Medium–High.** Typos, unclosed braces, and opaque modifier syntax deter non-technical architects. | **Very High** for power users; easy copy/paste between rules. | **Moderate.** Easy as a *secondary* read-only/exportable string preview or "Advanced: Edit Template Text" toggle, but poor as the primary authoring surface. |
| **C. `RichTextBox` with `InlineUIContainer` Pills** | Rich document mail-merge editors | **Low–Medium.** Visually slick, feels like prose. | **High.** | **Poor in vanilla WPF.** `FlowDocument` lacks collection binding, `TextPointer` caret management around `InlineUIContainer` is brittle, and backspace/copy-paste edge cases consume significant maintenance effort. |
| **D. Tabular Field Composer** (1 row per segment: Kind \| Source \| Format \| Lookup \| Sep \| Fallback) | Native Revit *Combine Parameters* / PDF *Edit Naming Rules*, structured spreadsheet editors | **Lowest** for structured standards (every modifier is visible simultaneously without clicking chips). | **High** — maps 1:1 to JSON schema and supports easy Up/Down reordering and inline validation badges. | **Excellent** in Synthetic's flat `#252423` DataGrid/ListView design (no zebra striping, 1px `#3A3938` bottom borders). |

### 4.2 Recommended Hybrid Layout for Synthetic

Combine **Paradigm A (Compact Chip Strip)** + **Paradigm D (Tabular Segment Inspector)** + **Live Sample Preview & Dry-Run Diff Grid** in a single cohesive master-detail layout adhering strictly to [Synthetic_UI_Theme_Specification.md](../Synthetic_UI_Theme_Specification.md):

```text
+---------------------------------------------------------------------------------+
| Synthetic — Naming Standards Editor                           [_] [□] [×]       |
+-----------------------+---------------------------------------------------------+
| RULES (Left Rail)     | Rule: Interior Partition Walls    Specificity: 4        |
| [+ New] [Import/Exp]  | Scope: Project | Category: Walls | Family: Basic Wall   |
|                       | Filter: Function = "Interior"     [Edit Filter...]      |
| > Walls - Interior *  +---------------------------------------------------------+
|   Walls - Default     | TEMPLATE STRIP (Drag/Move chips, click to edit below)   |
|   Doors - All         | [INT] [-] [Thickness] [-] [Fire Rating?] [- Custom?]    |
|   Materials - Finish  | [+ Literal] [+ Parameter] [+ Group] [+ Suffix]          |
|                       | Compact form: "INT" - {Thickness:in_frac} - [{Fire}]    |
|                       +---------------------------------------------------------+
|                       | SELECTED SEGMENT: Fire Rating (Optional Group)          |
|                       | Format: [Raw Text v]   Lookup: [fire-rating-abbr v]     |
|                       | Transform: [Upper v]   If Empty: [Omit w/ Delimiter v]  |
|                       +---------------------------------------------------------+
|                       | LIVE PREVIEW (Active Document — 14 matched, 2 skipped)  |
|                       | Filter: [All] [Changed: 11] [Warnings: 2] [Exempt: 1]   |
|                       | Element / Type     | Current Name     | Proposed | Stat |
|                       | Basic Wall : ...   | Int Gwb 4-7/8"   | INT-4.88 | OK   |
|                       | Basic Wall : ...   | Legacy Stud      | (skip)   | WARN |
|                       | Basic Wall : ...   | Custom Acoustic  | (locked) | EXMP |
+-----------------------+---------------------------------------------------------+
| [Validate All]                             [Cancel]   [Preview]   [Apply (11)]  |
+---------------------------------------------------------------------------------+
```

### 4.3 Key UX Safeguards Derived from Primary Sources

1. **Always Show a Live Read-Only Sample Formula String:** Render the chip sequence as a compact human-readable string directly beneath the strip (e.g., `"INT" - {Thickness:frac_in} - [{FireRating|map:fire-abbr}]`). Power users get fast scannability and copy-paste diagnostics while authoring stays syntax-error-free.
2. **Real Active-Document Previews (Not Fake `"Sample"` Strings):** Native Revit *Combine Parameters* uses sample values; PowerRename, DiRoots, and Ideate *ExportHub* show **actual target items** side-by-side (`Current Name → Proposed Name`). Always evaluate against harvested live document snapshots on a debounced read call (`RevitDispatchMode.CoalesceLatest` via `ICoalescedRevitDispatcher<TAdapter>` for modeless windows per [CODING_STANDARDS.md](../../CODING_STANDARDS.md)).
3. **Structured Diff Statuses & Filter Chips:** Classify every matched item into an explicit status bucket mapped to Synthetic's WCAG 2.1 AA theme tokens in [SyntheticTheme.xaml](../../src/Platform/UI/Addin/SyntheticTheme.xaml):
   - **Changed / Compliant (`OK`)** → `Synthetic.Brushes.Success` (`#7A8F75`)
   - **Missing Parameter / Unmapped Lookup / Length Warning / Delimiter Conflict (`WARN`)** → `Synthetic.Brushes.Warning` (`#C2A26A`)
   - **Collision / Invalid Revit Character (`ERROR`)** → `Synthetic.Brushes.Error` (`#D37B75`)
   - **Exempt / Opt-Out Locked (`EXMP`)** → `Synthetic.Brushes.TextSecondary` (`#A1A1AA`)
4. **Match Synthetic Theme & Partition Guardrails:**
   - Merge `<theme:SyntheticThemeDictionary />` per view (`xmlns:theme="clr-namespace:Synthetic.Platform.UI"` with no `;assembly=...`).
   - Use flat `#252423` surfaces, 1px `#3A3938` bottom row borders (no zebra striping), 4px corner radius, `#E65100` Rust Orange strictly on `IsFocused` borders and the primary `Apply` CTA button (`#121111` text), and zero drop shadows.
   - Keep zero `Autodesk.Revit.*` types in `Core/` ViewModels (`ViewModelBase` / `RelayCommand`), and keep zero modal dialogs inside ViewModels or handlers.
   - Persist project rulesets through **Firmwide Settings** (`ISettingModule` + `SyntheticSettingsJsonSchema` on `DataStorage`) or JSON import/export, never ad-hoc `SchemaBuilder` calls.
5. **Inline Error Feedback Next to the Offending Segment:** When a rule references a parameter missing from a category, uses an invalid regex, or specifies a literal containing a Revit-prohibited character (`\ / : { } [ ] | ; < > ? ~ \``), highlight the specific chip border in `Synthetic.Brushes.Error` (`#D37B75`) with an explanatory tooltip rather than waiting until `Apply`.

---

## 5. Recommended Minimal Grammar Sketch (for Follow-On Prototyping & Specs)

To guide the upcoming rule-editor prototype and [Decide spec decomposition, INC default ruleset delivery plan, and graduate audited spec-authoring tickets](https://github.com/amcgoey/Synthetic-Revit/issues/507), the smallest closed grammar that covers all findings above is **7 pure POCO node types** (easily serialized with `System.Text.Json` / `Newtonsoft.Json` in `Synthetic.Core` on C# 9.0 without third-party expression parsers):

1. `LiteralSegment` — fixed text (with `IsDelimiter` flag for auto-suppression rules).
2. `ParameterSegment` — references a parameter by canonical `ParameterIdModel` / built-in ID / shared parameter GUID / name fallback, with optional `Formatter`, `LookupMapId`, `Transforms[]`, and `FallbackText`.
3. `ConditionalGroupSegment` — ordered child segments emitted **only if** at least one dynamic descendant resolves non-empty (eliminates orphaned prefixes/suffixes like `" ("` / `")"` or `" - "`).
4. `FormatterSpec` — `Raw`, `IntegerPad(width)`, `DecimalUnit(unit, accuracy, suppressTrailingZeros, showSymbol)`, `FeetInchesFraction(denominator, suppressZeroFeet)`, `DateFormat(pattern)`.
5. `TransformStep` — `Trim`, `Case(Upper|Lower|Title)`, `Replace(old, new, ignoreCase)`, `RegexReplace(pattern, replacement)`, `Truncate(maxLen)`.
6. `LookupMap` — reusable key→code dictionary with `CaseInsensitive`, `TrimKeys`, and `UnmatchedPolicy` (`PassThrough`, `UseFallback`, `Empty`, `DiagnosticWarning`).
7. `RuleEscapePolicy` — `OptOutPredicate`, `MissingParameterPolicy` (`SkipWithDiagnostic`, `Placeholder`, `Quarantine`), `CollisionPolicy` (`BlockWithDiagnostic`, `NumericSuffix`), `CustomSuffixParameter`, and `MaxLengthWarning`.

**Why a closed AST beats a free-form expression language:**
- Zero script-injection or runtime parse-crash surface.
- Round-trips cleanly between JSON **Firmwide Settings**, C# ViewModels, and the chip/table editor UI without losing formatting or comments.
- Fully testable via fast headless **Logic Tests** against synthetic element snapshots across `net48`, `net8.0-windows8.0`, and `net10.0-windows8.0`.
- Supports importing/exporting a compact human-readable preview string while keeping structured JSON as the canonical source of truth.

---

## 6. Open Questions Deferred to Follow-On Tickets

1. **Exact INC Naming Standards Alignment:** Which specific abbreviations, delimiters (`-` vs `_` vs spaces), fraction rounding rules, and custom suffix parameters appear in INC's actual current standards? (Tracked separately via the INC standards intake on [Wayfinder: Parameter-Driven Element Type & Standard Autonaming](https://github.com/amcgoey/Synthetic-Revit/issues/487).)
2. **Revit Rename Side Effects & Trigger Mechanics:** Does renaming `ElementType`s / `Material`s / **View Templates** / `ViewSchedule`s work cleanly inside `DocumentChanged` / `IUpdater` / workshared models / `.rfa` Family Editor? (Owned by the separate trigger-lifecycle research and prototype tickets on the parent map.)
3. **Rule-Editor Ergonomics Validation:** Does the hybrid chip-strip + segment-inspector + live-diff layout feel faster than a pure tabular field composer for actual INC BIM coordinators? (Best answered via a WPF `Prototype_VariantA_*.xaml` / `VariantB` comparison per [workflows.md](../agents/workflows.md).)
