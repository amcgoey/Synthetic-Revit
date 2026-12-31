# Research Report: Revit 2023–2027 ParameterFilterElement Rules, Unit/Range Boundaries & Partial Filter-Stack Ordering

**Date:** 2026-12-31  
**Issue:** [Research Revit 2023–2027 ParameterFilterElement rules, unit/range boundaries, and partial filter-stack ordering](https://github.com/amcgoey/Synthetic-Revit/issues/489) (parent map: [#488](https://github.com/amcgoey/Synthetic-Revit/issues/488))  
**Scope:** Autodesk Revit API (`Revit 2023`–`Revit 2027`), `ParameterFilterElement`, `ParameterFilterUtilities`, `FilterDoubleRule` / `FilterNumericRuleEvaluator`, `View` filter-stack ordering, **View Template** locks, filter identity / Extensible Storage, and gaps vs. `src/RevitDOM/`  
**Primary Sources Verified:**
- Installed Autodesk Revit `RevitAPI.xml` documentation across all five supported **Revit Versions** (`2023`, `2024`, `2025`, `2026`, `2027`) and `RevitAPI.dll` (`2023`) reflection metadata
- Official Autodesk Revit documentation and Revit API forums (`help.autodesk.com`, `revitapidocs.com`, `forums.autodesk.com`)
- Repository source & tests: [ParameterFilterElementTranslator.cs](../../src/RevitDOM/Addin/Translation/ParameterFilterElementTranslator.cs), [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs), [GraphicOverrideUtility.cs](../../src/RevitDOM/Addin/Operations/GraphicOverrideUtility.cs), [RevitIdentityService.cs](../../src/RevitDOM/Addin/Translation/RevitIdentityService.cs), [ElementIdExtensions.cs](../../src/Platform/Revit/Addin/ElementIdExtensions.cs), [StorageUtil.cs](../../src/Platform/Revit/Addin/StorageUtil.cs), [StandardSerializationEngineIsolatedDocRevitTests.cs](../../tests/RevitDOM/Revit/StandardSerializationEngineIsolatedDocRevitTests.cs), and [ViewGraphicOverrideRevitTests.cs](../../tests/RevitDOM/Revit/ViewGraphicOverrideRevitTests.cs)

---

## Executive Summary

The `ParameterFilterElement`, `ParameterFilterUtilities`, `ElementParameterFilter`, `OverrideGraphicSettings`, and `View` filter APIs are **virtually unchanged from Revit 2023 through Revit 2027**, with one breaking API removal in 2026 (the 12 deprecated `bool caseSensitive` string overloads on `ParameterFilterRuleFactory`). Designing **View Filter Schemes** safely across 2023–2027 requires accounting for five key Revit constraints and existing `src/RevitDOM/` gaps:

1. **Filterable Parameters & Special Built-Ins:** `ParameterFilterUtilities.GetFilterableParametersInCommon` returns the **intersection** across all selected categories. `ELEM_TYPE_PARAM` and `ELEM_FAMILY_AND_TYPE_PARAM` are excluded from View Filters (confirmed by repo live tests), `ELEM_PARTITION_PARAM` (Workset) is absent from the View Filter UI / common filterable set and stores `Integer` (`WorksetId`), `PHASE_CREATED`/`PHASE_DEMOLISHED` require every selected category to support phasing, and `MATERIAL_ID_PARAM` does not expose compound-layer materials.
2. **Numeric Units & Epsilon Boundary Risk:** All `FilterDoubleRule` thresholds are evaluated in **Revit internal units** (via `UnitUtils.ConvertToInternalUnits` / `UnitFormatUtils.TryParse`). `RevitAPI.xml` documents the base `FilterNumericRuleEvaluator.Evaluate(lhs, rhs, epsilon)` contract but **does not** publish the exact boundary formulas of concrete `FilterNumericGreaterOrEqual` / `FilterNumericLess` subclasses; the hard-coded `1e-6` epsilon in `ParameterFilterElementTranslator.cs` is unscaled across parameter specs and must be empirically verified on adjacent `[min, max)` boundaries in live **Revit Tests**.
3. **No `SetOrderedFilters` API & Top-Wins Precedence:** Across Revit 2023–2027, `View` provides `GetOrderedFilters()` (`0` = **top of list / highest priority**), `AddFilter(id)` (appends as **last / lowest priority**), and `RemoveFilter(id)`, with **no** reorder/setter method. Non-destructive partial reordering requires snapshotting `(OverrideGraphicSettings, IsVisible, IsEnabled)` and running a minimal suffix `RemoveFilter` / `AddFilter` rewrite starting at the first divergent index. `BuiltInParameter.VIS_GRAPHICS_FILTERS` (`-1006964`) uniquely identifies the *V/G Overrides Filters* **View Template** lock across all five versions.
4. **Filter Identity & Extensible Storage:** `ParameterFilterElement` inherits `FilterElement : Element` and supports `SetEntity` / `GetEntity` / `DeleteEntity`. However, **View Filter Scheme** definitions belong in centralized `DataStorage` / settings referencing filters by `UniqueId` (which survives upgrades, Save To Central, and manual renames) with `FilterElement.IsNameUnique` + `NamingUtils.IsValidName` collision checks—leaving optional per-filter entity tags as a carefully evaluated follow-up.
5. **Existing `src/RevitDOM/` Gaps:** `ViewTranslator` destructively detaches `ViewTemplateId` and removes absent filters (unsuitable for partial scheme syncing); `ParameterFilterElementTranslator` has legacy `#if REVIT2023` divergence (`caseSensitive: true` via obsoleted/removed overloads) and hard-coded `1e-6` epsilon; `GraphicOverrideUtility` lacks line-weight (`InvalidPenNumber` / `1..16`) and drafting-only fill-pattern guards.

---

## 1. Filterable Parameters & Storage Types (Revit 2023–2027)

### 1.1 API Surface Diff Across Revit 2023–2027

Automated diffing of `RevitAPI.xml` across `2023`, `2024`, `2025`, `2026`, and `2027` verified:

| API Surface | Changes 2023 → 2027 | Notes |
|---|---|---|
| `View.*Filter*` (11 members) | **None** | Identical across 2023–2027 (`GetOrderedFilters`, `GetFilters`, `AddFilter`, `RemoveFilter`, `IsFilterApplied`, `GetFilterOverrides`, `SetFilterOverrides`, `GetFilterVisibility`, `SetFilterVisibility`, `GetIsFilterEnabled`, `SetIsFilterEnabled`). |
| `ParameterFilterElement.*` (13 members) | **None** | Identical across 2023–2027. |
| `ParameterFilterUtilities.*` (5 members) | **None** | Identical across 2023–2027. |
| `FilterDoubleRule`, `FilterIntegerRule`, `FilterStringRule`, `FilterElementIdRule`, `FilterInverseRule`, `HasValueFilterRule`, `HasNoValueFilterRule`, `ElementParameterFilter` | **None** | All constructors/members unchanged across 2023–2027. 3-arg `FilterStringRule(provider, evaluator, ruleString)` has `<since>2022</since>`. |
| `OverrideGraphicSettings.*` | **None** | `InvalidPenNumber == -1` (verified in 2023 DLL). |
| `ParameterFilterRuleFactory.*` | **12 removed in 2025 → 2026** | All 12 `bool caseSensitive` string overloads (`CreateBeginsWithRule`, `CreateContainsRule`, `CreateEndsWithRule`, `CreateEqualsRule`, `CreateGreaterOrEqualRule`, `CreateGreaterRule`, `CreateLessOrEqualRule`, `CreateLessRule`, and `CreateNot*` variants) were marked `[Obsolete]` in Revit 2023 (`"deprecated in Revit 2023 and may be removed in a future version of Revit"`) and **removed in Revit 2026**. The remaining 35 overloads (including case-insensitive `CreateEqualsRule(ElementId, string)`, `<since>2023</since>`) are identical from 2023 to 2027. |

### 1.2 Single vs. Multi-Category Resolution (`ParameterFilterUtilities`)

Per `RevitAPI.xml` (`2023–2027`):
- `ParameterFilterUtilities.GetAllFilterableCategories()` (`<since>2011</since>`) returns the complete set of categories permitted in a `ParameterFilterElement`.
- `ParameterFilterUtilities.RemoveUnfilterableCategories(ICollection<ElementId>)` mutates a category set in place to strip unfilterable categories.
- `ParameterFilterUtilities.GetFilterableParametersInCommon(Document, ICollection<ElementId>)` (`<since>2011</since>`) returns the **intersection** of filterable parameter sets across all specified categories: *"This set defines the set of parameters that may be used to define a rule on a ParameterFilterElement with a certain set of categories."*
- `ParameterFilterUtilities.GetInapplicableParameters(doc, categories, parameters)` (`<since>2011</since>`) returns any parameters from the supplied list missing from that intersection.
- `ParameterFilterUtilities.IsParameterApplicable(Element, ElementId)` (`<since>2011</since>`) applies to **external (shared/project) parameters only**—do not rely on it for `BuiltInParameter`s.

**Multi-category OR + `FilterCategoryRule` nuance:**  
Per `RevitAPI.xml` on `ParameterFilterElement.ElementFilterIsAcceptableForParameterFilterElement` and `Create(doc, name, categories, elementFilter)` (`<since>2019</since>`), an `ElementParameterFilter` inside a `LogicalOrFilter` parent may contain:
- Exactly one `FilterCategoryRule` naming a single category from the filter's category set, **or**
- Exactly two rules: that single-category `FilterCategoryRule` plus one `FilterValueRule`, `FilterInverseRule`, or `SharedParameterApplicableRule`.

`ParameterFilterElement.GetElementFilterParameters()` returns only parameters common to **all** categories; `GetElementFilterParametersForCategory(categoryId)` (`<since>2020</since>`) retrieves category-specific parameters combined via `LogicalAnd` with a `FilterCategoryRule`. Passing `ElementId.InvalidElementId` is equivalent to `GetElementFilterParameters()`.

**`GetElementFilter` structural normalization:**  
`RevitAPI.xml` warns that calling `GetElementFilter()` after `SetElementFilter(...)` (especially after opening the UI View Filters dialog) may return a logically equivalent but structurally flattened tree (splitting multi-rule `ElementParameterFilter` nodes into separate single-rule `ElementParameterFilter` nodes inside a `LogicalAndFilter`). Scheme diffing/syncing must never assume reference/tree-shape identity.

### 1.3 Parameter Kinds, Type vs. Instance, and Storage Types

- **`ParameterValueProvider` Type fallback:** Per `RevitAPI.xml` (`T:Autodesk.Revit.DB.ParameterValueProvider`), only one of `isStringValueSupported`, `isDoubleValueSupported`, `isIntegerValueSupported`, or `isElementIdValueSupported` is true for any parameter (no implicit type coercion). *"If an element doesn't have the requested parameter or the element's parameter doesn't have a valid value, ParameterValueProvider will attempt to get the parameter value from the element's type."* This allows both Instance and Type parameters to participate uniformly in View Filters.
- **`BuiltInParameter` vs. Shared vs. Project parameters:** Negative `ElementId` values (`< -1`) identify `BuiltInParameter`s; positive IDs resolve `SharedParameterElement` (portable via `GuidValue`) or `ParameterElement` (project parameter, matched by name across documents in [RevitIdentityService.cs](../../src/RevitDOM/Addin/Translation/RevitIdentityService.cs#L302-L384)).

| Parameter Kind / `StorageType` | Native Rule Class | Key Behavior & Edge Cases (`Revit 2023–2027`) |
|---|---|---|
| `StorageType.String` | `FilterStringRule` (`<since>2022</since>` 3-arg ctor) | **Strictly case-insensitive** across 2023–2027 (`RevitAPI.xml`: *"All string comparisons in this class are performed in the case-insensitive manner."*). Do **not** use the deprecated/removed 3-arg `ParameterFilterRuleFactory.Create*Rule(..., bool caseSensitive)`. |
| `StorageType.Integer` | `FilterIntegerRule` | Exact integer comparison (`FilterNumericEquals`, `Greater`, `GreaterOrEqual`, `Less`, `LessOrEqual`); no epsilon. |
| **Yes/No** (`StorageType.Integer`, `SpecTypeId.Boolean.YesNo`) | `FilterIntegerRule` | Stored as `0` (No) / `1` (Yes). Identify via `definition.GetDataType() == SpecTypeId.Boolean.YesNo` (`RevitAPI.xml`: *"Yes/No, in discipline Common."*). |
| `StorageType.Double` | `FilterDoubleRule` | Internal Revit units + `epsilon` tolerance (see Section 2). |
| `<Empty>` / `<Set>` (any storage type) | `HasNoValueFilterRule` / `HasValueFilterRule` (`<since>2020</since>`) | Instantiated via constructors or `ParameterFilterRuleFactory.CreateHasNoValueParameterRule` / `CreateHasValueParameterRule`. Blank/empty strings match `HasNoValue`; numeric `0`/`0.0` explicitly assigned **matches `HasValue`** (unset/null matches `HasNoValue`); `ElementId.InvalidElementId` (`<None>`) matches `HasNoValue`. |
| `StorageType.ElementId` | `FilterElementIdRule` | Matches target element `ElementId` (including `ElementId.InvalidElementId` for `<None>`). Special built-in rules below. |

### 1.4 Special `FilterElementIdRule` & Built-In Parameter Restrictions

`BuiltInParameter` numeric values verified against `RevitAPI.dll` (`2023`):

| Parameter | Value | View Filter Support & Restrictions |
|---|---|---|
| `ELEM_TYPE_PARAM` | `-1002050` | **Excluded in View Filters:** Repo live test comments in [StandardSerializationEngineIsolatedDocRevitTests.cs](../../tests/RevitDOM/Revit/StandardSerializationEngineIsolatedDocRevitTests.cs#L1248-L1250) confirm `ELEM_TYPE_PARAM` is excluded from `GetFilterableParametersInCommon` and rejected by `ParameterFilterElement.SetElementFilter` (though valid in `FilteredElementCollector` queries!). Use `ALL_MODEL_TYPE_NAME` (Type Name, `String`) when filtering by type in View Filters. |
| `ELEM_FAMILY_AND_TYPE_PARAM` | `-1002052` | **Excluded in View Filters:** Same restriction as `ELEM_TYPE_PARAM` (excluded from `GetFilterableParametersInCommon` and rejected by `SetElementFilter`). |
| `ELEM_FAMILY_PARAM` | `-1002051` | Valid in `FilteredElementCollector` via `FilterElementIdRule`; **verify via live Revit Test** whether any category includes it in `GetFilterableParametersInCommon` (UI typically exposes *Family Name* / *Type Name* as strings rather than `ElementId` selectors). |
| `LEVEL_PARAM` (and `WALL_BASE_CONSTRAINT`, etc.) | `-1001952` | **Supported** on level-hosted categories (verified on `OST_Walls` in `StandardSerializationEngineIsolatedDocRevitTests.cs`). **Special ordering semantics:** `FilterElementIdRule.UsesLevelFiltering(doc, parameterId)` (`<since>2022</since>`, `RevitAPI.xml`) identifies level-filtering parameters, where relational comparisons (`<`, `<=`, `>`, `>=`) sort by **elevation → level name → ElementId**, not raw numeric ID! |
| `PHASE_CREATED` / `PHASE_DEMOLISHED` | `-1012100` / `-1012101` | **Supported natively since Revit 2022** (verified on `OST_Walls` in `StandardSerializationEngineIsolatedDocRevitTests.cs`). **Multi-category gotcha:** Including any non-phased category (annotations, datums, etc.) drops phase parameters from `GetFilterableParametersInCommon` and invalidates the rule. |
| `MATERIAL_ID_PARAM` | `-1002107` | **Limited:** Compound-structure materials (walls/floors/roofs) are not exposed as a single filterable `MATERIAL_ID_PARAM` in View Filters. Only categories/elements exposing a direct filterable material parameter in `GetFilterableParametersInCommon` can be targeted. |
| `ELEM_PARTITION_PARAM` (Workset) | `-1002053` | **Not in UI / `GetFilterableParametersInCommon`:** Built-in Workset parameter has `StorageType.Integer` (storing `WorksetId.IntegerValue`, **not** `ElementId`!). Note that some secondary web posts erroneously suggest passing `ELEM_PARTITION_PARAM` to `FilterElementIdRule`; its storage type is `Integer`. Do **not** promise Workset rules in **View Filter Schemes** without first verifying via live **Revit Test** whether `ParameterFilterElement.SetElementFilter` accepts or rejects a `FilterIntegerRule` on `ELEM_PARTITION_PARAM` across Revit 2023–2027. |

---

## 2. Internal Units & Boundary-Safe Numeric Range Rules

### 2.1 Unit Conversion & Parsing APIs (2023–2027)

All `FilterDoubleRule.RuleValue` values are stored and evaluated in **Revit internal units** (e.g., decimal feet for length, square feet for area, radians for angle). The `ForgeTypeId` unit APIs are unchanged across Revit 2023–2027 (`RevitAPI.xml`, `<since>2014</since>`):
- `UnitUtils.ConvertToInternalUnits(double value, ForgeTypeId unitTypeId)` — throws `ArgumentException` if `value` is not finite or `unitTypeId` is not a unit identifier (`UnitUtils.IsUnit`).
- `UnitUtils.ConvertFromInternalUnits(double value, ForgeTypeId unitTypeId)` — inverse conversion for display/editing.
- `UnitFormatUtils.TryParse(Units units, ForgeTypeId specTypeId, string stringToParse, out double value)` — parses project-formatted strings (e.g., `12'-6"`, `300 mm`) into internal units using `doc.GetUnits()`; throws `ArgumentException` if `!UnitUtils.IsMeasurableSpec(specTypeId)`.
- `UnitFormatUtils.Format(Units units, ForgeTypeId specTypeId, double value, bool forEditing)` — formats internal units back into project display strings for UI labels and generated filter names.

### 2.2 `FilterDoubleRule` Epsilon Semantics & Adjacent `[min, max)` Intervals

Per `RevitAPI.xml` (`2023–2027`):
- `FilterDoubleRule(FilterableValueProvider, FilterNumericRuleEvaluator, double ruleValue, double epsilon)` and `FilterDoubleRule.Epsilon` throw `ArgumentException` if either `ruleValue` or `epsilon` is `NaN` or `±Infinity`.
- Concrete evaluator subclasses (`FilterNumericEquals`, `FilterNumericGreater`, `FilterNumericGreaterOrEqual`, `FilterNumericLess`, `FilterNumericLessOrEqual`) do **not** have per-subclass `Evaluate` XML documentation (`<MISSING>` in `RevitAPI.xml`). Only the base `FilterNumericRuleEvaluator.Evaluate(double lhs, double rhs, double epsilon)` is documented:
  - `lhs` = value from element in document; `rhs` = user-supplied rule value; `epsilon` = *"Defines the tolerance within which two values may be considered equal."*

**Boundary Analysis for Stepped Intervals `[a, b)` and `[b, c)`:**  
Using `FilterNumericGreaterOrEqual(a, eps)` AND `FilterNumericLess(b, eps)` for bucket `[a, b)`, paired with `FilterNumericGreaterOrEqual(b, eps)` AND `FilterNumericLess(c, eps)` for bucket `[b, c)`:

- **Case A — Exact complement (`>=` is `lhs >= rhs - eps`, `<` is `lhs < rhs - eps`):** Zero gaps and zero double-matches occur across the entire real line, **but** the effective boundary sits at `b - eps` (so a value `b - 0.5*eps` lands in `[b, c)` rather than `[a, b)`).
- **Case B — Asymmetric / overlapping `<` (`<` is `lhs < rhs` or `lhs < rhs + eps`):** Values in `[b - eps, b)` (or `[b - eps, b + eps)`) match **both** adjacent buckets simultaneously. Because Revit applies the highest filter in the view's filter stack, the higher-priority bucket wins—making stack ordering hide the overlap until one filter is disabled or reordered.
- **Case C — Fixed `eps = 1e-6` scale mismatch:** [ParameterFilterElementTranslator.cs](../../src/RevitDOM/Addin/Translation/ParameterFilterElementTranslator.cs#L605-L619) hard-codes `const double precision = 1e-6;`. While `1e-6 ft` (`≈ 0.0003 mm`) is reasonable for architectural lengths, it is **too coarse** for small unitless/slope/coefficient parameters (e.g., step sizes near `1e-4`) and **does not round-trip** `doubleRule.Epsilon` during extraction (`ExtractRule` drops it).

**Recommendations:**
1. Verify exact `FilterDoubleRule` boundary behavior (`b - 2*eps`, `b - 0.5*eps`, `b`, `b + 0.5*eps`, `b + 2*eps`) empirically in a live **Revit Test** across Revit 2023–2027 (see Section 6).
2. Make `epsilon` configurable per rule or scaled to the spec/step magnitude (always finite and strictly smaller than `0.5 * minStep`), never hard-coded globally to `1e-6` when generating stepped ranges.
3. Ensure `FilterIntegerRule` stepped ranges remain exact (`>= min` AND `< max`, or closed `[min, max - 1]`) with zero tolerance.
4. For unitless/float thresholds converted from display units (e.g., `100 mm` → `0.32808398950131233 ft`), compute exact `UnitUtils.ConvertToInternalUnits` values once per boundary and **share the exact same `double` bit pattern** as the upper bound of bucket `i` and lower bound of bucket `i + 1`.

---

## 3. Non-Destructive Partial Filter-Stack Ordering & View Template Locks

### 3.1 `View` Filter API & Precedence Rules (2023–2027)

All 11 `View` filter methods are identical across Revit 2023–2027 (`RevitAPI.xml`):

| Method | `<since>` | Exact Behavior / Exceptions |
|---|---|---|
| `AreGraphicsOverridesAllowed()` | — | Must be `true` before calling any filter API (schedules, sheets, browsers, and reports throw `InvalidOperationException`). |
| `GetOrderedFilters()` | `2021` | Returns `IList<ElementId>` in the exact order filters are applied (**index `0` = top of V/G Filters tab = highest priority**). |
| `GetFilters()` | `2014` | Returns `ICollection<ElementId>` **sorted by `ElementId`**, NOT visual/precedence order! |
| `AddFilter(id)` | `2014` | Appends filter as the **last** item (lowest priority) with default overrides. Throws if already applied. |
| `RemoveFilter(id)` | `2014` | Removes filter from the view (drops its view-local overrides, visibility, and enabled flag). Throws if not applied. |
| `IsFilterApplied(id)` | `2014` | Returns `bool`. Throws if `id` is not a `FilterElement`. |
| `GetFilterOverrides(id)` / `SetFilterOverrides(id, ogs)` | `2014` | `SetFilterOverrides` auto-adds the filter if absent. **Fill patterns must be drafting patterns** (`OverrideGraphicSettings.SetSurface*PatternId` / `SetCut*PatternId` XML docs); model patterns throw `ArgumentException`. |
| `GetFilterVisibility(id)` / `SetFilterVisibility(id, bool)` | `2014` | `SetFilterVisibility` auto-adds the filter if absent. |
| `GetIsFilterEnabled(id)` / `SetIsFilterEnabled(id, bool)` | `2021` | Quick toggle preserving overrides without removing the filter; defaults to `true`. Throws if filter is not applied. |

**No `SetOrderedFilters` / `MoveFilter` API exists** in Revit 2023–2027.

**Precedence rule (verified against Autodesk Help):** In the V/G Overrides **Filters** tab (and on **View Templates**), filters are applied in list order and **the filter highest in the list (`GetOrderedFilters()[0]`) takes precedence** over filters below it when rules overlap on the same graphic property. `AddFilter` always appends to the **bottom** (lowest precedence).

### 3.2 Non-Destructive Partial Filter-Stack Ordering Algorithm

To slot or reorder one **View Filter Scheme**'s filters (e.g., at top, bottom, or preserving its existing first-seen slot) without disturbing manual filters or sibling schemes:

1. **Guard view support:** Confirm `view.AreGraphicsOverridesAllowed()` is `true` and (for non-template views) check whether `VIS_GRAPHICS_FILTERS` is locked by a **View Template** (Section 3.4).
2. **Read current stack:** `IList<ElementId> currentOrder = view.GetOrderedFilters();` (single call; do not call `GetFilters()` repeatedly).
3. **Compute `desiredOrder`:**
   - Remove stale IDs belonging exclusively to the target scheme (never touch manual filters or sibling schemes).
   - Keep all non-target-scheme IDs in their exact relative order.
   - Insert the target scheme's active filter IDs contiguously in scheme order at the target anchor (explicit top = `0`, bottom = end, or existing slot = index of the target scheme's first currently-applied filter).
4. **Compute first divergence index (`firstDiff`):**
   - Advance `firstDiff` while `firstDiff < currentOrder.Count && firstDiff < desiredOrder.Count && currentOrder[firstDiff] == desiredOrder[firstDiff]`.
   - **Fast path (no reorder needed):** If `firstDiff == currentOrder.Count && firstDiff == desiredOrder.Count`, skip `RemoveFilter`/`AddFilter` completely and update only changed `(OverrideGraphicSettings, IsVisible, IsEnabled)` on target scheme filters in place.
5. **Snapshot suffix state (`firstDiff .. currentOrder.Count - 1`):**
   - Capture for every filter being removed (both target-scheme and trailing non-scheme filters):
     - `OverrideGraphicSettings ogs = view.GetFilterOverrides(id)`
     - `bool isVisible = view.GetFilterVisibility(id)`
     - `bool isEnabled = view.GetIsFilterEnabled(id)`
   - Also snapshot state for any filter removed before `firstDiff` (if a stale scheme filter sat earlier than the anchor).
6. **Rewrite minimal suffix inside one `Transaction`:**
   - Call `view.RemoveFilter(id)` for every stale filter and every ID in `currentOrder[firstDiff..]` (do not call `doc.Regenerate()` between calls).
   - Call `view.AddFilter(id)` for every ID in `desiredOrder[firstDiff..]` in exact order.
   - Immediately restore `SetFilterOverrides(id, ogs)`, `SetFilterVisibility(id, isVisible)`, and `SetIsFilterEnabled(id, isEnabled)` — passing the **exact native `OverrideGraphicSettings` object** captured from `GetFilterOverrides(id)` for untouched manual/sibling filters (avoiding round-tripping through `GraphicOverrideUtility`).

### 3.3 Transaction Cost & Performance

- Performing all removals, re-additions, and restorations for a single view inside one `Transaction` (and multi-view sync inside one `TransactionGroup` / `ExecuteCommittedBatchGroup`) avoids per-filter regeneration overhead and produces a single Undo entry.
- The `firstDiff`-suffix optimization ensures zero remove/re-add calls when a scheme is already ordered or appended at the bottom, and avoids churning high-priority manual filters positioned above the scheme's slot.
- Calling `AddFilter` / `RemoveFilter` in a tight loop only mutates the view's filter table; graphics re-evaluation occurs at commit / `Regenerate()`.

### 3.4 Detecting the *V/G Overrides Filters* View Template Lock (2023–2027)

`BuiltInParameter.VIS_GRAPHICS_FILTERS` (`-1006964`, XML summary: `"V/G Overrides Filters"`) is present and unchanged across Revit 2023–2027.

```csharp
// Works identically across Revit 2023–2027 (no #if needed)
ElementId filtersParamId = BuiltInParameter.VIS_GRAPHICS_FILTERS.ToElementId();

bool IsFiltersLockedByTemplate(View view, Document doc)
{
    if (view.IsTemplate || view.ViewTemplateId == ElementId.InvalidElementId)
        return false;

    if (doc.GetElement(view.ViewTemplateId) is not View template)
        return false;

    return template.GetTemplateParameterIds().Contains(filtersParamId)
        && !template.GetNonControlledTemplateParameterIds().Contains(filtersParamId);
}
```

- **Important distinction for `View Template` targets:** When `view.IsTemplate == true`, `VIS_GRAPHICS_FILTERS` appearing inside `view.GetNonControlledTemplateParameterIds()` means the template's *Include* checkbox for **V/G Overrides Filters** is **unchecked**—edits succeed on the template itself, but will **not** propagate to assigned **Canvas Views** until *Include* is enabled. Surface this as a warning or opt-in decision rather than silently checking the box.

---

## 4. Filter Identity & Extensible Storage Support

### 4.1 Extensible Storage on `ParameterFilterElement`

Reflected directly from `RevitAPI.dll` (`2023`) and `RevitAPI.xml` (`2023–2027`):
- Inheritance: `Autodesk.Revit.DB.ParameterFilterElement → Autodesk.Revit.DB.FilterElement → Autodesk.Revit.DB.Element`.
- `SetEntity(Entity)`, `GetEntity(Schema)`, and `DeleteEntity(Schema)` are all exposed directly on `ParameterFilterElement`, and `ExtensibleStorageFilter(schemaGuid)` (`<since>2014</since>`) collects tagged filters via `FilteredElementCollector`.

**Trade-offs vs. Centralized `DataStorage` / Settings:**

| Approach | Strengths | Risks / Limitations |
|---|---|---|
| **Centralized `DataStorage` / `ISettingModule`** (primary) | Single source of truth for scheme definition, anchor order, and filter manifest (even after a user deletes a generated filter). Fits existing `revit-extensible-storage` patterns and `StorageUtil.PurgeSchema`. | Does not automatically travel with a standalone copied `ParameterFilterElement` in Transfer Project Standards. |
| **Per-filter `Entity` tag** (optional) | Travels with `ParameterFilterElement` on `CopyElements` / Transfer Project Standards (when schema is registered); survives renames; vanishes cleanly on delete. | Schema edits are **one-way doors** ([workflows.md](../agents/workflows.md)); Revit 2024 had schema-conflict loading bugs (patched in 2024.3.1+); scatters entities across filters; **must verify** whether duplicating a filter in Revit UI clones the `Entity` (causing two filters to claim the same owner key). |

**Recommendation:** Store **View Filter Scheme** definitions and generated filter manifests in centralized project settings / `DataStorage`, keyed by `UniqueId` (plus scheme ID + expected name). Only add a per-filter `Entity` schema if cross-document Transfer Project Standards tracking proves necessary.

### 4.2 `UniqueId`, `ElementId`, and Document-Wide `Name` Collisions

- **`Element.UniqueId`:** Stable across **Revit Version** upgrades and worksharing operations (*Save To Central*) per `RevitAPI.xml`; **unchanged when a user renames the filter**. `doc.GetElement(uniqueId)` returns `null` after deletion.
- **`ElementId`:** Session/worksharing-mutable (`RevitAPI.xml`: *"may change"*); `int` (`IntegerValue`) in Revit 2023 vs. `long` (`Value`) in Revit 2024–2027 (abstracted by [ElementIdExtensions.cs](../../src/Platform/Revit/Addin/ElementIdExtensions.cs#L19-L64)). Never persist bare `ElementId` as long-term scheme identity.
- **`Name` uniqueness:** `FilterElement.IsNameUnique(Document, string)` (static) and `IsNameUnique(string)` (instance) exist across 2023–2027 (`<since>2011</since>`). `ParameterFilterElement.Create` and the `Name` setter throw `ArgumentException` for:
  - Empty or whitespace-only strings
  - Prohibited characters (`{ } [ ] | ; < > ? \` ~` — check via `NamingUtils.IsValidName`, `<since>2015</since>`)
  - Any name already used by another `FilterElement` in the document (document-wide namespace across all filter elements)
- **Manual rename / delete / collision matrix:**
  - **User renamed generated filter:** `UniqueId` still resolves the filter; policy can either restore the scheme name (if unique), adopt the user name, or flag drift without creating duplicates.
  - **User deleted generated filter:** `doc.GetElement(uniqueId)` returns `null`; re-sync recreates it cleanly (unless its name is now taken).
  - **User created or renamed a manual filter to a generated name:** `FilterElement.IsNameUnique(doc, targetName)` returns `false` while no matching `UniqueId` exists—**never** silently hijack or overwrite the manual filter; surface an explicit conflict (skip / suffix / adopt opt-in).

---

## 5. Gaps in `src/RevitDOM/` & Reusable Helper Opportunities

### 5.1 Verified Gaps

| Location | Gap | Impact on View Filter Schemes |
|---|---|---|
| [ParameterFilterElementTranslator.cs](../../src/RevitDOM/Addin/Translation/ParameterFilterElementTranslator.cs#L564-L646) | Legacy `#if REVIT2023` branch calls `ParameterFilterRuleFactory` 3-arg string overloads with `caseSensitive: true` (obsolete in 2023, **removed in 2026**). | Behavioral divergence between Revit 2023 (case-sensitive) and Revit 2024–2027 (case-insensitive); unnecessary `#if` branch since 3-arg `FilterStringRule` exists since 2022. |
| [ParameterFilterElementTranslator.cs](../../src/RevitDOM/Addin/Translation/ParameterFilterElementTranslator.cs#L605-L619) | Hard-coded `const double precision = 1e-6;` in `CreateDoubleRule`; `ExtractRule` does not capture `doubleRule.Epsilon`; no `IsFinite` guard. | Unsuitable for very small unitless/slope ranges or preserving custom boundary tolerances. |
| [ParameterFilterElementTranslator.cs](../../src/RevitDOM/Addin/Translation/ParameterFilterElementTranslator.cs#L282) & [L544](../../src/RevitDOM/Addin/Translation/ParameterFilterElementTranslator.cs#L544) | Validates every leaf strictly against `GetFilterableParametersInCommon`; `ExtractFilter` / `BuildNativeFilter` do not model `FilterCategoryRule`. | Cannot round-trip or generate native multi-category **OR** rules targeting category-specific parameters. |
| [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs#L443) & [L584-L636](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs#L584-L636) | Unconditionally detaches `ViewTemplateId`, removes all filters absent from `model.ViewFilterOverrides`, and calls `revitElement.GetFilters()` repeatedly inside loops. | Destructive full-replace semantics; **cannot** update one scheme while preserving manual filters or sibling schemes, and ignores `GetOrderedFilters()` when writing updates without full rebuild. |
| [GraphicOverrideUtility.cs](../../src/RevitDOM/Addin/Operations/GraphicOverrideUtility.cs#L201) & [L222](../../src/RevitDOM/Addin/Operations/GraphicOverrideUtility.cs#L222) | Passes `projLineWeight` / `cutLineWeight` verbatim to `SetProjectionLineWeight` / `SetCutLineWeight`. | Default C# `0` throws `ArgumentException` (valid values are `OverrideGraphicSettings.InvalidPenNumber` = `-1` or `1..16`). |
| [GraphicOverrideUtility.cs](../../src/RevitDOM/Addin/Operations/GraphicOverrideUtility.cs#L254-L270) | `ResolveFillPatternId` does not verify `FillPatternElement.GetFillPattern().Target == FillPatternTarget.Drafting`. | Assigning a model pattern throws `ArgumentException` inside `View.SetFilterOverrides`. |
| [ParameterFilterElementTranslator.cs](../../src/RevitDOM/Addin/Translation/ParameterFilterElementTranslator.cs#L56-L60) | No `NamingUtils.IsValidName` or `FilterElement.IsNameUnique` pre-check before `Create` / `Name = model.Name`. | Throws `ArgumentException` on prohibited characters or manual name collisions. |

### 5.2 Reusable Helper Opportunities

- **`src/Platform/Revit/Addin/`** (pure Revit API helpers with zero `RevitDOM` coupling, reusable across slices):
  - **Non-destructive partial filter-stack helper** (e.g., `ViewFilterStackHelper`): encapsulates `AreGraphicsOverridesAllowed()` guard, `GetOrderedFilters()` diffing, `firstDiff`-suffix snapshot of `(OverrideGraphicSettings, IsVisible, IsEnabled)`, minimal `RemoveFilter`/`AddFilter`, and direct native OGS restoration.
  - **View Template lock helper** (e.g., `ViewTemplateLockHelper`): checks `IsTemplateParameterControlled(View, BuiltInParameter)` using `GetTemplateParameterIds()` / `GetNonControlledTemplateParameterIds()`—shared between **View Filter Schemes** (`VIS_GRAPHICS_FILTERS`) and Shadow Study (`GRAPHIC_DISPLAY_OPTIONS_*`).
  - **Filter parameter & naming helper** (e.g., `FilterParameterHelper`): `GetCommonFilterableParameters`, `IsYesNoParameter` (`SpecTypeId.Boolean.YesNo`), `NamingUtils.IsValidName` + `FilterElement.IsNameUnique` validation, and safe name sanitization.
- **`src/RevitDOM/Addin/`**:
  - Collapse `#if REVIT2023` in [ParameterFilterElementTranslator.cs](../../src/RevitDOM/Addin/Translation/ParameterFilterElementTranslator.cs#L564-L646) onto the uniform 2023–2027 rule constructors (`FilterStringRule`, `FilterIntegerRule`, `FilterDoubleRule`, `FilterElementIdRule`), add configurable `epsilon` / `IsFinite` validation, and harden [GraphicOverrideUtility.cs](../../src/RevitDOM/Addin/Operations/GraphicOverrideUtility.cs#L201-L270) line-weight and drafting-pattern checks.

---

## 6. Open Empirical Checks for Live Revit Tests

Static `RevitAPI.xml` / `RevitAPI.dll` inspection cannot prove internal C++ engine behavior for the following four items; validate them with targeted **Revit Tests** during implementation/prototyping:

1. **Exact `FilterDoubleRule` boundary evaluation:** Test `lhs` at `{ b - 2*eps, b - 0.5*eps, b, b + 0.5*eps, b + 2*eps }` with `FilterNumericGreaterOrEqual` + `FilterNumericLess` across Revit 2023–2027 to confirm whether adjacent `[a, b)` and `[b, c)` intervals partition cleanly (Case A) or overlap/gap (Case B).
2. **`ELEM_PARTITION_PARAM` & `ELEM_FAMILY_PARAM` acceptance:** Confirm whether `ParameterFilterElement.SetElementFilter` rejects or accepts `FilterIntegerRule` on `ELEM_PARTITION_PARAM` (Workset) and `FilterElementIdRule` on `ELEM_FAMILY_PARAM` across Revit 2023–2027, and verify `PHASE_CREATED`/`PHASE_DEMOLISHED` multi-category intersection behavior.
3. **UI Filter Duplication & Extensible Storage:** Confirm whether duplicating a `ParameterFilterElement` in Revit UI clones any attached Extensible Storage `Entity` (if per-filter tagging is ever considered).
4. **Suffix Reorder Without Intermediate `Regenerate()`:** Confirm `RemoveFilter` + `AddFilter` + snapshot restore in a single `Transaction` preserves `GetOrderedFilters()` index `0` = top-of-list visual precedence cleanly across Revit 2023–2027.
