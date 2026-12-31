# Research Report: Revit 2023–2027 `ElementType`, `Material`, View Standard, and Family Editor (`.rfa`) Parameter & Rename Constraints

**Date:** 2026-12-31  
**Ticket:** [Research Revit 2023–2027 ElementType, Material, View standard, and Family Editor (.rfa) parameter & rename constraints](https://github.com/amcgoey/Synthetic-Revit/issues/498)  
**Parent Map:** [Wayfinder: Parameter-Driven Element Type & Standard Autonaming](https://github.com/amcgoey/Synthetic-Revit/issues/487)  
**Scope:** Autodesk Revit API (`Revit 2023`–`Revit 2027`), `.rvt` vs. `.rfa` renaming invariants, deterministic parameter/unit/compound-structure extraction, and `DataStorage` / Extensible Storage persistence  
**Primary Sources Verified:**
- Installed Autodesk `RevitAPI.xml` documentation across Revit `2023`, `2024`, `2025`, `2026`, and `2027`
- Official Autodesk Revit API & Help documentation (`help.autodesk.com`, `forums.autodesk.com`, `revitapidocs.com`, `thebuildingcoder.typepad.com` mirror)
- Synthetic repository source code:
  - [StandardTypeMetadataRegistry.cs](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs)
  - [StandardTypeRegistry.cs](../../src/RevitDOM/Addin/Operations/StandardTypeRegistry.cs)
  - [HostObjTypeTranslator.cs](../../src/RevitDOM/Addin/Translation/HostObjTypeTranslator.cs)
  - [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs)
  - [ParameterEngine.cs](../../src/RevitDOM/Addin/Operations/ParameterEngine.cs)
  - [RevitFamilyEnforcer.cs](../../src/Features/StandardsManagement/Addin/RevitFamilyEnforcer.cs)
  - [FamilyUtil.cs](../../src/Platform/Revit/Addin/FamilyUtil.cs)
  - [StorageUtil.cs](../../src/Platform/Revit/Addin/StorageUtil.cs)
  - [NamingUtils.cs](../../src/Features/MergeDuplicates/Core/Utilities/NamingUtils.cs)

---

## Executive Summary

Parameter-driven autonaming across **Revit 2023–2027** is fully viable for `ElementType`s, `Material`s, **View Templates**, `ViewSchedule`s, and `.rfa` family types, provided the engine explicitly models four Revit API boundaries:

1. **Naming validity ≠ uniqueness ≠ mutability:** `Autodesk.Revit.DB.NamingUtils.IsValidName(string)` checks *only* for prohibited characters (`{ } [ ] | ; < > ? \` ~` plus context-specific `\`, `:`, `/`, `*`, `"` in some dialogs/file contexts); it does **not** check empty/whitespace strings, uniqueness, or case-folding rules. Always guard `ElementType` renames with `ElementType.CanBeRenamed`, guard internal schedules (`IsTitleblockRevisionSchedule`, `IsInternalKeynoteSchedule`), and treat attempting `.Name = ...` (or `FamilyManager.RenameCurrentType(...)`) inside a transaction as the authoritative final validator.
2. **Uniqueness keys are class- and context-specific:** `FamilySymbol.Name` is unique per `Family`; `Material.Name` is document-wide (`Material.IsNameUnique(Document, string)`); **View Templates** (`View.IsTemplate == true`) occupy a separate namespace from non-template `View`s; and non-template plan views of *different* `ViewType`s (e.g., `FloorPlan` vs. `CeilingPlan`) may share a name (such as `"Level 1"`), while two views of the same `ViewType` may not. `AssemblyType` names are mutated via `AssemblyInstance.AssemblyTypeName` (not directly in the creation transaction).
3. **Deterministic parameter formatting requires bypassing `AsValueString()` defaults:** `Parameter.AsValueString()` (and `FamilyType.AsValueString(FamilyParameter)`) formats using the document's `Units` settings. Crucially, `FamilyType` lacks both `AsValueString(FamilyParameter, FormatOptions)` and `AsDoubleInForgeStorageUnit()` across **Revit 2023–2027**. For unit-override-independent output across `.rvt` and `.rfa`, extract raw internal doubles (`Parameter.AsDouble()` / `FamilyType.AsDouble(fp)`), resolve the spec with `Definition.GetDataType()` (`ForgeTypeId`), and format via `UnitFormatUtils.Format(doc.GetUnits(), specTypeId, value, false, formatValueOptions)` with an explicit `FormatOptions` (`UseDefault = false`).
4. **`.rfa` persistence & execution diverge sharply from `.rvt`:** Inside `doc.IsFamilyDocument == true`, family types are edited exclusively via `FamilyManager.CurrentType` / `FamilyManager.RenameCurrentType(string)` (with `CurrentType == null` possible in empty families). `DataStorage.Create(Document)` works inside `.rfa` files, but `.rfa`-embedded `DataStorage` elements stay local to the family document and do not merge into the host `.rvt` as standalone project `DataStorage` elements on `LoadFamily`. Background batch processing via `doc.EditFamily(family)` cannot run inside modifiable/read-only document states, dynamic updaters, or `DocumentChanged` handlers, and requires `ExternalEvent` orchestration.

---

## 1. `ElementType`, `Material`, & View Standard Inventory and Rename Invariants (`.rvt`)

### 1.1 API Presence & Breaking Changes Across Revit 2023–2027

Diffing `RevitAPI.xml` across Revit `2023`, `2024`, `2025`, `2026`, and `2027` surfaces the following version deltas affecting autonaming and parameter reading:

| API Member / Type | 2023 | 2024 | 2025 | 2026 | 2027 | Impact on Autonaming |
|---|:---:|:---:|:---:|:---:|:---:|---|
| `Autodesk.Revit.DB.ToposolidType` | — | Yes | Yes | Yes | Yes | Added in Revit 2024; gate behind `#if !REVIT2023` (or class-name lookup in `RevitDOM`). |
| `Autodesk.Revit.DB.FaceToposolid` | — | — | Yes | Yes | Yes | Added in Revit 2025. |
| `Autodesk.Revit.DB.BuildingPadType` | Yes | Yes | Yes | Yes | Yes | Exists in **`Autodesk.Revit.DB`**, *not* `Autodesk.Revit.DB.Architecture` (see §1.5). |
| `CompoundStructureLayer.LayerPriority` | — | — | — | Yes | Yes | Added in Revit 2026 (1–5; `999` for membrane layers). |
| `ViewSchedule.ImageRowHeight` | Yes | Yes | — | — | — | Removed after 2024; replaced by `RowHeight` / `RowHeightOverride` (2024+). |
| `ElementId.IntegerValue` | Yes | Dep. | Dep. | — | — | Removed in Revit 2026; use `ElementId.Value` (`long`) on 2024+ per repo convention. |
| `Electrical.ConductorMaterial.Name` / `InsulationMaterial.Name` | — | — | — | Yes | Yes | Added in Revit 2026 XML docs. |
| `Autodesk.Revit.DB.Architecture.StairsSupportType` | — | — | — | — | — | **Does not exist** as a public class in Revit 2023–2027 `RevitAPI.xml`. |
| `ElementType.CanBeRenamed` | Yes | Yes | Yes | Yes | Yes | Stable across all five versions. |
| `NamingUtils.IsValidName` / `CompareNames` | Yes | Yes | Yes | Yes | Yes | Stable across all five versions. |
| `Material.IsNameUnique(Document, string)` | Yes | Yes | Yes | Yes | Yes | Stable across all five versions. |
| `Parameter.AsDoubleInForgeStorageUnit` | Yes | Yes | Yes | Yes | Yes | Stable across all five versions (absent on `FamilyType`). |
| `Parameter.AsValueString(FormatOptions)` | Yes | Yes | Yes | Yes | Yes | Stable across all five versions (absent on `FamilyType`). |
| `FamilyType.AsValueString(FamilyParameter)` | Yes | Yes | Yes | Yes | Yes | Only overload present across all five versions. |
| `UnitFormatUtils.Format` (both overloads) | Yes | Yes | Yes | Yes | Yes | Stable across all five versions. |

*Source: Diff of installed `RevitAPI.xml` files (`2023`–`2027`).*

### 1.2 Character Restrictions & Name Comparison (`Autodesk.Revit.DB.NamingUtils`)

From `RevitAPI.xml` (`M:Autodesk.Revit.DB.NamingUtils.IsValidName(System.String)` and `CompareNames`):

- **`NamingUtils.IsValidName(string name)`**
  - Returns `false` if `name` contains prohibited characters; throws `ArgumentNullException` if `null`.
  - **Explicitly documented limitation:** *"This routine checks only for prohibited characters in the string. When setting the name for an object there are other specific considerations which are checked (for example, the same name cannot be used twice for different elements of the same type). This routine does not check those conditions."*
- **Prohibited characters documented across `RevitAPI.xml` exception messages** (e.g., `ElementType.Duplicate`, `Material.Create`, `Material.Duplicate`, `ViewSheet.SheetNumber`, `ParameterFilterElement.Create`, `PropertySetElement.Duplicate`):
  - Core Revit prohibited set: `{`, `}`, `[`, `]`, `|`, `;`, `<`, `>`, `?`, `` ` ``, `~`
  - Additional characters prohibited in specific UI/file/path contexts (and Autodesk Help error documentation): `\`, `:`, `/`, `*`, `"` (and control characters). Avoid emitting any of these in autonaming format templates, especially when family/type names are later sanitized for `.rfa` temp paths (compare `SanitizeFileName` in [RevitFamilyEnforcer.cs](../../src/Features/StandardsManagement/Addin/RevitFamilyEnforcer.cs#L291-L310)).
  - Empty strings (`""`) and whitespace-only strings throw `ArgumentException` across `ElementType.Duplicate`, `ViewSheet.SheetNumber`, and similar setters; validate `!string.IsNullOrWhiteSpace(name)` before calling `IsValidName`.
- **`NamingUtils.CompareNames(string nameA, string nameB)`**
  - Performs Revit's natural alphanumeric token comparison (*"breaking the names into alphabetic and numeric tokens and comparing tokens individually"*).
  - **Case-sensitivity caveat (`RevitAPI.xml`):** *"Note that this routine does consider case in comparing names. Some Revit element types disallow assignment of names where the only difference with existing names is the case of one or more characters, while other element types do not have this restriction... Attempting to set the name on the target Element should provide the final indication of whether it is valid."*
- **Repo naming collision note:** Synthetic already defines [Synthetic.Features.MergeDuplicates.Utilities.NamingUtils](../../src/Features/MergeDuplicates/Core/Utilities/NamingUtils.cs) (`GetBaseName(string)`). Always fully qualify `Autodesk.Revit.DB.NamingUtils` (or alias it) when calling Revit's validator from `Addin/` code.

### 1.3 Class-by-Class `.rvt` Inventory, Rename Mutability, & Uniqueness Scope

All `ElementType` subclasses inherit `Element.Name` (throws `InvalidOperationException` if the name cannot be changed; throws `ArgumentException` if non-unique where uniqueness is required) and `ElementType.CanBeRenamed` (`bool`). `ElementType.FamilyName` returns the localized family grouping string (for `FamilySymbol`, the owning `Family.Name`; for system family types, the UI group such as `"Curtain Wall"` or `"Oval Duct"`).

| Class / Group | Base Class | Rename API / Restrictions | Exact Uniqueness Scope Key | `RevitDOM` Bucket / Scope |
|---|---|---|---|---|
| `FamilySymbol` | `InsertableObject` → `ElementType` | `fs.Name = ...` (guard `CanBeRenamed`); also mapped to `BuiltInParameter.ALL_MODEL_TYPE_NAME` / `SYMBOL_NAME_PARAM`. | Per owning **`Family`** (and category); two different families may share the same `FamilySymbol.Name`. | `ElementTypes` (`ProjectOnly`; nested in `.rfa`) |
| `WallType`, `FloorType`, `RoofType`, `CeilingType`, `BuildingPadType`, `ToposolidType` (2024+), `CurtainSystemType`, `WallFoundationType` | `HostObjAttributes` → `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per system family (`ElementType.FamilyName` + class); e.g., Basic Wall vs. Curtain Wall vs. Stacked Wall. | `HostObjTypes` / `ToposolidTypes` / `CurtainSystemTypes` (`ProjectOnly`) |
| `PipeType`, `FlexPipeType`, `DuctType`, `FlexDuctType`, `ConduitType`, `CableTrayType` | `MEPCurveType` → `HostObjAttributes` → `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per class / `FamilyName` (e.g., Rectangular Duct vs. Round Duct vs. Oval Duct). | Not yet in `StandardTypeMetadataRegistry` |
| `PipeInsulationType`, `DuctInsulationType`, `DuctLiningType` | `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per class (`FamilyName`). | Not yet in `StandardTypeMetadataRegistry` |
| `PipingSystemType`, `MechanicalSystemType` | `MEPSystemType` → `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per class (`FamilyName`). | Not yet in `StandardTypeMetadataRegistry` |
| `WireType`, `VoltageType`, `DistributionSysType` | `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per class (`FamilyName`). | Not yet in `StandardTypeMetadataRegistry` |
| `RailingType` | `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per class (`FamilyName`). | `HostObjTypes` (`ProjectOnly`) |
| `TopRailType`, `HandRailType` (`ContinuousRailType`) | `ContinuousRailType` → `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per concrete rail type class (`TopRailType` vs. `HandRailType`). | Not registered separately |
| `StairsType`, `StairsRunType`, `StairsLandingType` | `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). *Note: `StairsSupportType` does not exist in Revit 2023–2027 `RevitAPI.xml`; stringer/carriage types are plain `ElementType`s.* | Per concrete class / `FamilyName`. | `StairsType` under `HostObjTypes` (`ProjectOnly`) |
| `MullionType` | `FamilySymbol` | `et.Name = ...` (guard `CanBeRenamed`). | Per `FamilyName` (system mullion family such as Rectangular/Circular/Corner Mullion). | `MullionTypes` (`ProjectOnly`) |
| `DimensionType`, `SpotDimensionType` | `ElementType` / `DimensionType` | `et.Name = ...` (guard `CanBeRenamed`). | Per dimension style family (`DimensionStyle` / `FamilyName`, e.g., Linear vs. Angular vs. Radial). | `DimensionTypes` (`Universal`), `SpotDimensionTypes` (`ProjectOnly`) |
| `TextNoteType`, `ModelTextType`, `TextElementType` | `LineAndTextAttrSymbol` → `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per concrete class (`TextNoteType`, `ModelTextType`, or `TextElementType` for `.rfa` Label Types). | `TextNoteTypes` / `ModelTextTypes` (`Universal`), `TextElementTypes` (`FamilyOnly`) |
| `FilledRegionType` | `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per class (`FilledRegionType`). | `FilledRegionTypes` (`Universal`) |
| `GridType`, `LevelType` | `ElementType` | `et.Name = ...` (guard `CanBeRenamed`). | Per class (`GridType` / `LevelType`). | `GridTypes` / `LevelTypes` (`ProjectOnly`) |
| `GroupType` | `ElementType` | `groupType.Name = ...` (renaming updates all placed instances; guard `CanBeRenamed`). | Per group category/type (`Model Group` vs. `Detail Group`). | Not in `StandardTypeMetadataRegistry` |
| `AssemblyType` | `ElementType` | **Restricted:** Per `RevitAPI.xml`, prefer `AssemblyInstance.AssemblyTypeName` (throws `ArgumentException` if empty, invalid chars, or non-unique for its naming category). **Transaction rule:** an `AssemblyInstance` must be committed in its creation transaction before setting `AssemblyTypeName` in a subsequent transaction. | Per naming category (`AssemblyInstance` naming category). | Not in `StandardTypeMetadataRegistry` |
| `ViewFamilyType` | `ElementType` | `vft.Name = ...` (guard `CanBeRenamed`). | Per `ViewFamily` (`vft.ViewFamily`). | `ViewFamilyTypes` (`ProjectOnly`) |
| `Material` | `Element` (not `ElementType`) | `mat.Name = ...`; validate uniqueness via `Material.IsNameUnique(doc, name)`. | **Document-wide** across all `Material` elements. | `Materials` (`Universal`) |
| **View Templates** (`View.IsTemplate == true`) | `View` → `Element` | `view.Name = ...`. | Unique among **View Templates** (separate namespace from non-template `View`s). | `ViewTemplates` (`ProjectOnly`) |
| `ViewSchedule` (`!IsTemplate`) | `TableView` → `View` → `Element` | `vs.Name = ...`. **Exclude** internal schedules where `vs.IsTitleblockRevisionSchedule == true` or `vs.IsInternalKeynoteSchedule == true` (`RevitAPI.xml`: *"cannot be modified by the user or placed on sheets"*). | Unique among `ViewType.Schedule` views (and checked against `View.Name` uniqueness rules for the view family). | `Views` (`ProjectOnly`) |
| Other `View` subclasses (`ViewPlan`, `View3D`, `ViewSection`, `ViewDrafting`, `ViewSheet`) | `View` → `Element` | `view.Name = ...` (`ViewSheet.SheetNumber` is separate and must be unique across sheets). | `View.Name` is unique within its view-type group (e.g., a `FloorPlan` and a `CeilingPlan` may both be named `"Level 1"`, whereas two `FloorPlan`s may not; `ViewSheet.SheetNumber` is document-wide unique across sheets). | `Views` (`ProjectOnly`) |

### 1.4 Notes on `View.Name` Uniqueness Across `ViewType`s

Web/community commentary occasionally conflates *same view type* with *all views*. Cross-checking Autodesk Help and out-of-the-box Revit behavior confirms:
- **Different view types *can* share a name** (for example, Revit's default templates ship with both a **Floor Plan** and a **Ceiling Plan** named `"Level 1"`, which is why renaming a Level triggers *"Would you like to rename corresponding levels and views?"*).
- **Same view type *cannot* share a name** (e.g., two `FloorPlan`s cannot both be named `"Level 1"`).
- **View Templates** (`View.IsTemplate == true`) occupy a distinct namespace from regular project views (a template and a non-template view may share a name).
- **Composite key alignment:** Synthetic's [StandardTypeMetadataRegistry.cs](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs#L283-L296) already encodes this separation via `ViewKeySelector` (`[{ViewType}]_{Name}`, or `[{ViewType}]_{SheetNumber}` for sheets) and separate `ViewTemplates` vs. `Views` buckets.

### 1.5 Discrepancies Observed in Synthetic Source Code

1. **`BuildingPadType` namespace mismatch:** [StandardTypeMetadataRegistry.cs](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs#L103) lists `"BuildingPadType"` in `_architectureClassShortNames` and line [122](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs#L122) maps `"Autodesk.Revit.DB.Architecture.BuildingPadType"` in `_classParentMap`, whereas line [435](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs#L435) uses `"Autodesk.Revit.DB.BuildingPadType"`. Verified against Revit 2023–2027 `RevitAPI.xml`: the actual CLR type is **`Autodesk.Revit.DB.BuildingPadType`**.
2. **`IsInternalKeynoteSchedule` guard gap:** [StandardTypeRegistry.cs](../../src/RevitDOM/Addin/Operations/StandardTypeRegistry.cs#L458) and [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs#L834) guard `!vs.IsTitleblockRevisionSchedule`, but do not yet guard `!vs.IsInternalKeynoteSchedule`. An autonaming scanner targeting `ViewSchedule` must exclude both.
3. **Unregistered `ElementType` families:** MEP curve/insulation/system types, `GroupType`, `AssemblyType`, `StairsRunType`, `StairsLandingType`, `TopRailType`, and `HandRailType` are not yet first-class descriptors in [StandardTypeMetadataRegistry.cs](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs).

---

## 2. Driving Parameter Extraction & Deterministic Formatting

### 2.1 Parameter Accessors & `ForgeTypeId` Type Metadata

Across Revit 2023–2027, parameters are accessed uniformly via:

| Parameter Kind | Lookup API | Identification & Guards |
|---|---|---|
| Built-in parameter | `element.get_Parameter(BuiltInParameter)` (or `element.GetParameter(ForgeTypeId)` with `ParameterTypeId.*`) | Never localized; stable across UI languages and Revit versions. |
| Shared parameter | `element.get_Parameter(Guid)` | Check `param.IsShared` before reading `param.GUID` — `RevitAPI.xml` specifies `GUID` throws **`InvalidOperationException`** if the parameter is not shared. |
| Project / Family parameter (non-shared) | `element.GetParameters(string name)` (prefer over `LookupParameter`, which returns only the first match if duplicates exist) | Match by `InternalDefinition` / name + `Definition.GetDataType()` (`ForgeTypeId`). |
| Presence check | `param != null && param.HasValue` | `HasValue == false` indicates an unassigned placeholder parameter (even when `AsDouble()` / `AsInteger()` returns `0`). |
| Data type / spec | `param.Definition.GetDataType()` | Returns a `ForgeTypeId` (check `UnitUtils.IsMeasurableSpec(specTypeId)` before passing to `UnitFormatUtils.Format`). |

*Note:* For type-level driving parameters, read directly from the `ElementType` (`FamilySymbol`, `WallType`, etc.). For referenced parameters (`StorageType.ElementId`), see §2.2.

### 2.2 Dereferencing `StorageType.ElementId` Parameters

When `param.StorageType == StorageType.ElementId`:
1. Call `ElementId refId = param.AsElementId();`
2. Guard `if (refId == null || refId == ElementId.InvalidElementId)` (e.g., `<By Category>` materials or unset type references).
3. Resolve `Element? refElem = doc.GetElement(refId);`
4. Read the target token from `refElem`:
   - For a `Material`: `refElem.Name`, or a parameter on the `Material` (e.g., `BuiltInParameter.ALL_MODEL_MANUFACTURER`, `ALL_MODEL_MARK`, or `Keynote` / `Description`).
   - For a nested profile/symbol (`FamilySymbol`): `refElem.Name` (and/or `((ElementType)refElem).FamilyName`).
   - For other elements (`FillPatternElement`, `LinePatternElement`, etc.): `refElem.Name`.
5. Synthetic's [ParameterEngine.cs](../../src/RevitDOM/Addin/Operations/ParameterEngine.cs) already models `StorageType.ElementId` via `IIdentityService.ToModel(parameter.AsElementId(), doc, isTemplate)`.

### 2.3 Compound Assembly Layers (`HostObjAttributes.GetCompoundStructure()`)

For compound system types (`WallType`, `FloorType`, `RoofType`, `CeilingType`, `ToposolidType`, etc.), `HostObjAttributes.GetCompoundStructure()` returns a **copy** of the `CompoundStructure`, or **`null`** if the type has no compound structure (e.g., Curtain Walls, Stacked Walls).

Key read-only API surface (verified in Revit 2023–2027 `RevitAPI.xml`; `LayerPriority` added in 2026):
- **Total thickness:** `cs.GetWidth()` (internal feet). For vertically compound walls, returns the width of the rectangular grid; ignores variable-width expansion.
- **Layers collection:** `IList<CompoundStructureLayer> layers = cs.GetLayers();`
  - `layer.Width` (`double`, internal feet; `0.0` allowed for membrane layers)
  - `layer.Function` (`MaterialFunctionAssignment`: Structure, Substrate, Insulation, Finish1, Finish2, Membrane, StructuralDeck)
  - `layer.MaterialId` (`ElementId`; may be `ElementId.InvalidElementId` → `<By Category>`)
  - `layer.LayerPriority` (`int`, **Revit 2026+ only**: `1–5` effective priority, `999` for membrane layers)
- **Core / special layer indices:**
  - `cs.GetFirstCoreLayerIndex()` / `cs.GetLastCoreLayerIndex()` / `cs.IsCoreLayer(int layerIndex)`
  - `cs.StructuralMaterialIndex` (layer supplying analytical structural material)
  - `cs.VariableLayerIndex` (variable-thickness layer for shape-edited floors/roofs; at most one)

*Repo alignment:* [HostObjTypeTranslator.cs](../../src/RevitDOM/Addin/Translation/HostObjTypeTranslator.cs#L32-L120) already extracts/injects `CompoundStructure`, including Revit 2026+ `LayerPriority` handling and graceful `<By Category>` material degradation.

### 2.4 Unit-Formatted Values Independent of Document/Workstation Display Overrides

`doc.GetUnits()` stores **project-level** display units (inside the `.rvt`/`.rfa`, though users override them frequently per template or locale). Calling `Parameter.AsValueString()` without overrides mirrors those mutable settings, causing different projects or machines to generate inconsistent type names for the same physical dimension (e.g., `6"` vs. `0' - 6"` vs. `152 mm`).

| Approach | Respects `FormatOptions` Override? | Available on `Parameter` (`.rvt`) | Available on `FamilyType` (`.rfa`) | Deterministic Across Workstations/Templates? |
|---|:---:|:---:|:---:|:---:|
| `AsValueString()` | No | Yes | Yes | **No** (follows `doc.GetUnits()`). |
| `AsValueString(FormatOptions)` | Yes | Yes | **No** | Yes (if `UseDefault = false`). |
| `AsDoubleInForgeStorageUnit()` | Raw numeric | Yes | **No** | Yes (returns Forge storage unit, unformatted). |
| `UnitUtils.ConvertFromInternalUnits(val, unitTypeId)` | Raw numeric | Yes (via `AsDouble()`) | Yes (via `AsDouble(fp)`) | Yes (caller formats with `CultureInfo.InvariantCulture`). |
| **`UnitFormatUtils.Format(doc.GetUnits(), specTypeId, val, false, formatValueOptions)`** | **Yes** | **Yes** (via `AsDouble()`) | **Yes** (via `AsDouble(fp)`) | **Yes** (unified path for `.rvt` & `.rfa`). |

**Recommended deterministic formatting pattern (Revit 2023–2027):**

```csharp
double internalValue = /* param.AsDouble() or familyType.AsDouble(familyParam) */;
ForgeTypeId specTypeId = definition.GetDataType();

if (UnitUtils.IsMeasurableSpec(specTypeId))
{
    var formatOptions = new FormatOptions(targetUnitTypeId) // sets UseDefault = false
    {
        Accuracy = targetAccuracy,           // in display units (note: divide by 12 for feet-fractional-inches)
        SuppressTrailingZeros = true,
        SuppressLeadingZeros = true,
        SuppressSpaces = true
    };
    if (symbolTypeId != null)
    {
        formatOptions.SetSymbolTypeId(symbolTypeId);
    }

    using var valueOptions = new FormatValueOptions();
    valueOptions.SetFormatOptions(formatOptions);
    valueOptions.AppendUnitSymbol = appendSymbol;

    string formatted = UnitFormatUtils.Format(
        doc.GetUnits(),
        specTypeId,
        internalValue,
        forEditing: false,
        valueOptions);
}
```

*Important `RevitAPI.xml` caveats on `FormatOptions`:*
- Always verify `UnitUtils.IsValidUnit(specTypeId, targetUnitTypeId)` before `SetUnitTypeId(...)`, or `UnitFormatUtils.Format` throws `ArgumentException`.
- For `DUT_FEET_FRACTIONAL_INCHES` (`UnitTypeId.FeetFractionalInches`), `Accuracy` is expressed in **feet** (e.g., `1.0 / 96.0` for `1/8"`), whereas for decimal units (e.g., `Millimeters`, `Inches`, `Meters`) it is in the target display unit directly.
- `SuppressTrailingZeros` is ignored for specialized formats such as `FeetFractionalInches`, `FractionalInches`, and `MetersCentimeters`.
- Note `FormatValueOptions` implements `IDisposable` — wrap in `using`.
- Non-numeric `StorageType.String` / `StorageType.Integer` (including `SpecTypeId.Boolean.YesNo`, where `1` = Yes, `0` = No) should be handled explicitly before calling `UnitFormatUtils.Format`.

---

## 3. Family Editor (`.rfa`) Execution & Persistence Differences

### 3.1 `FamilyManager` / `FamilyType` / `FamilyParameter` vs. `.rvt` `FamilySymbol`

Inside a family document (`doc.IsFamilyDocument == true`), loadable family types are **not** edited as `FamilySymbol`s via `doc.FamilyManager`; instead, all type metadata flows through `doc.FamilyManager`:

| Concern | Project (`.rvt`) — `FamilySymbol` | Family Editor (`.rfa`) — `FamilyManager` | Key Difference / Pitfall |
|---|---|---|---|
| Enumerating types | `FilteredElementCollector(doc).OfClass(typeof(FamilySymbol))` | `doc.FamilyManager.Types` (`FamilyTypeSet`) | A newly created `.rfa` may have **0 types** (`CurrentType == null`). |
| Mutating / renaming a type | `symbol.Name = newName;` (direct on any symbol) | Set `fm.CurrentType = ft;`, then **`fm.RenameCurrentType(newName);`** | Only `CurrentType` is editable; `CurrentType == null` throws `InvalidOperationException` on rename. |
| Rename guard | `symbol.CanBeRenamed` | None on `FamilyType` | Must validate non-empty, `Autodesk.Revit.DB.NamingUtils.IsValidName`, and uniqueness within `fm.Types`; catch `ArgumentException` (duplicate) and `InvalidOperationException` (failure). |
| Creating / deleting types | `symbol.Duplicate(name)` / `doc.Delete(symbol.Id)` | `fm.NewType(name)` / `fm.DeleteCurrentType()` | `DeleteCurrentType()` throws `InvalidOperationException` when only 1 type remains. |
| Reading parameter values | `param.AsDouble()` / `AsInteger()` / `AsString()` / `AsElementId()` | `ft.AsDouble(fp)` / `AsInteger(fp)` / `AsString(fp)` / `AsElementId(fp)` | `ft.HasValue(fp)` checks assignment; `AsElementId` returns `ElementId.InvalidElementId` when unset or wrong storage type. |
| Formatting with unit override | `param.AsValueString(formatOptions)` or `UnitFormatUtils.Format(...)` | **`UnitFormatUtils.Format(...)` only** | `FamilyType` has **no** `AsValueString(fp, FormatOptions)` overload and **no** `AsDoubleInForgeStorageUnit()` across Revit 2023–2027. |
| Formula-driven / instance params | Type parameters on `FamilySymbol` | `fm.Parameters` exposes **both** type and instance `FamilyParameter`s | Filter `!fp.IsInstance` (and inspect `fp.IsDeterminedByFormula` / `fp.Formula` for read-only awareness). |
| Shared parameter GUID | `param.IsShared` → `param.GUID` | `fp.IsShared` → `fp.GUID` | Both throw `InvalidOperationException` when `IsShared == false`. |
| Type regeneration on switch | None needed | Setting `fm.CurrentType = ft` triggers family regeneration if geometry/formulas depend on it | Save and restore the original `fm.CurrentType` after iterating types to avoid leaving the user's open `.rfa` on an unexpected active type. |

*Note on `FamilyType.AsElementId` XML typo:* Revit 2027 `RevitAPI.xml` contains a minor documentation typo (*"if the storage type of the input argument is Autodesk::Revit::DB::ElementId^ type"* — missing *"not"*). Runtime behavior returns `ElementId.InvalidElementId` when the storage type is *not* `ElementId` or the parameter has no value.

### 3.2 `ElementType`s & `Material`s That Exist Directly Inside `.rfa` Documents

Even when `doc.IsFamilyDocument == true`, the following classes exist as first-class `Element`s inside the `.rfa` database (consistent with Synthetic's `DocumentScope` definitions in [StandardTypeMetadataRegistry.cs](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs)):

- **`DocumentScope.Universal` (present in both `.rvt` and `.rfa`):**
  - `Material` (document-wide unique name via `Material.IsNameUnique`)
  - `FillPatternElement`, `LinePatternElement`, `PropertySetElement`
  - `Category` (subcategories created inside the family)
  - `FilledRegionType` (detail/annotation families)
  - `DimensionType`
  - `TextNoteType`, `ModelTextType`
- **`DocumentScope.FamilyOnly`:**
  - `TextElementType` (e.g., Label Types in tags/titleblocks)
- **Nested loadable families:**
  - `Family` elements inside `familyDoc` (`FilteredElementCollector(familyDoc).OfClass(typeof(Family))`) with `IsEditable == true` contain their own `FamilySymbol`s in the host `.rfa` (and can be opened recursively via `familyDoc.EditFamily(nestedFamily)`, as implemented in [RevitFamilyEnforcer.cs](../../src/Features/StandardsManagement/Addin/RevitFamilyEnforcer.cs#L165-L195)).

### 3.3 `DataStorage` / Extensible Storage Inside `.rfa` Files

1. **API support:** `DataStorage.Create(Document)` (`RevitAPI.xml`) imposes **no** project-only restriction — it works identically inside `.rfa` documents for storing per-family Extensible Storage `Entity` payloads (such as family-local autonaming rules or provenance metadata) without cluttering the UI with shared parameters.
2. **Persistence boundary on `LoadFamily`:** `DataStorage` elements created inside an `.rfa` remain **document-local to that `.rfa`**. Loading a family into a project (`.rvt`) via `Document.LoadFamily` does **not** automatically copy or merge those `.rfa`-level `DataStorage` elements into the host `.rvt` as standalone project `DataStorage` elements. If project-level autonaming needs to inspect a family's stored rules, it must either:
   - Store the rule set centrally in the host `.rvt`'s `DataStorage` (keyed by family/category/type), or
   - Open the family via `doc.EditFamily(family)` to inspect/update `.rfa`-embedded `DataStorage` (see §3.4).
3. **Transaction timing on save:** Writing Extensible Storage during `DocumentSaving` / `DocumentSavingAs` works because transactions are permitted before save; post-save events (`DocumentSaved` / `DocumentSavedAs`) forbid transactions.
4. **Revit 2024 schema conflict history:** Revit `2024.1` / `2024.2` introduced a widely documented Extensible Storage schema-conflict bug (blocking dialog / `DBG_WARN: Missing ESSchema` when files or families with colliding schema GUIDs were loaded or linked). Autodesk resolved the core conflict handling in **`2024.3.1+`**. Keep schema definitions immutable once shipped, check `Schema.Lookup(guid)` before `SchemaBuilder`, and reuse Synthetic's cleanup utility [StorageUtil.cs](../../src/Platform/Revit/Addin/StorageUtil.cs) where purging is needed.
5. **Dirty-state caveat on reload:** Revit skips reloading a family if it considers the `.rfa` unmodified. Synthetic addresses this in [FamilyUtil.cs](../../src/Platform/Revit/Addin/FamilyUtil.cs) (`SetIsChanged`, creating and deleting a temporary `TextNote` outside the main batch group) before calling `SaveAs` and `LoadFamily`.

### 3.4 Live Interactive Family Editor vs. Background `doc.EditFamily(family)` Batch Processing

| Dimension | Live Interactive Family Editor (`doc.IsFamilyDocument == true`) | Background Batch `doc.EditFamily(family)` (cf. [RevitFamilyEnforcer.cs](../../src/Features/StandardsManagement/Addin/RevitFamilyEnforcer.cs)) |
|---|---|---|
| **API preconditions** | Requires active open `.rfa` and open transaction (user-initiated command or `ExternalEvent`). | `parentDoc.IsModifiable` must be `false`, `IsReadOnly` must be `false`, and cannot run during dynamic update / `DocumentChanged` — requires `ExternalEvent`. Guard `family.IsEditable && !family.IsInPlace`. |
| **Editing & reload mechanics** | Mutates open `familyDoc` directly via `FamilyManager.RenameCurrentType`; user saves/loads when ready. | Creates an independent in-memory copy of the `.rfa`. Must save/close/reload back via `LoadFamily(path, IFamilyLoadOptions, out Family)` (or `familyDoc.LoadFamily(parentDoc, IFamilyLoadOptions)`). Note: `familyDoc.LoadFamily(parentDoc)` **without** `IFamilyLoadOptions` *always fails* when reloading into the source document (`RevitAPI.xml`). |
| **Disk I/O & locks** | None until user saves. | Synthetic's `RevitFamilyEnforcer` writes to a temp directory via `SaveAs`, calls `familyDoc.Close(false)` to release the file lock, then calls `parentDoc.LoadFamily(tempPath, new ImportFamilyLoadOptions(), out _)` inside a `Transaction`. |
| **Worksharing impact** | Single `.rfa` file (non-workshared). | Must call `WorksharingUtils.CheckoutWorksets(doc, worksetIds)` before modifying families in a workshared `.rvt` (see [RevitFamilyEnforcer.cs](../../src/Features/StandardsManagement/Addin/RevitFamilyEnforcer.cs#L62-L75)). |
| **Nested families** | Must manually open nested `.rfa`s to rename their internal types. | Supports recursive depth-first traversal (`UpdateFamilyRecursively`), though each nested level multiplies `EditFamily` / `SaveAs` / `LoadFamily` cost. |
| **Dirty detection & regeneration** | Instant feedback in active Family Types dialog; low blast radius. | Higher memory/CPU cost; requires `FailurePipelines` (`FailuresProcessing` attached during `EditFamily` and load/commit transactions) and `FamilyUtil.SetIsChanged` when Revit might otherwise skip reload. |
| **Instance/type preservation** | Renaming in `.rfa` + reloading updates matching type names **only** if type identity matches; renaming a type in `.rfa` and reloading into `.rvt` **creates a new `FamilySymbol`** instead of renaming the existing in-project `FamilySymbol`! | **Critical design insight:** To rename existing `FamilySymbol`s *already placed* in a project without breaking placed instances or losing instance bindings, rename the `FamilySymbol.Name` **directly in the `.rvt`** (or map/swap types explicitly) rather than relying solely on `EditFamily` + `LoadFamily`. |

---

## Summary Recommendations for Downstream Design

1. **Unify reading/formatting behind a pure strategy:** Always read raw internal values + `Definition.GetDataType()` (`ForgeTypeId`) and format through `UnitFormatUtils.Format(..., FormatValueOptions)` so `.rvt` (`Parameter`) and `.rfa` (`FamilyType`) share identical, workstation-independent output.
2. **Use explicit rename capability & exclusion guards:** Check `ElementType.CanBeRenamed`, `!vs.IsTitleblockRevisionSchedule && !vs.IsInternalKeynoteSchedule`, `Autodesk.Revit.DB.NamingUtils.IsValidName`, `!string.IsNullOrWhiteSpace`, and `Material.IsNameUnique` before attempting writes; treat transaction-scoped setter exceptions as the final truth for case-sensitivity and class-specific collisions.
3. **Separate `.rvt` `FamilySymbol` renaming from `.rfa` `FamilyManager` renaming:** Never assume renaming types inside `EditFamily` + `LoadFamily` preserves existing project `FamilySymbol` identities; rename `.rvt` `FamilySymbol`s in-place for project standards, and reserve `FamilyManager.RenameCurrentType` for authoring/updating `.rfa` files (live or batch).
4. **Fix existing repo discrepancies when touching those files:** Correct `"Autodesk.Revit.DB.Architecture.BuildingPadType"` → `"Autodesk.Revit.DB.BuildingPadType"` (and remove `"BuildingPadType"` from `_architectureClassShortNames`) in [StandardTypeMetadataRegistry.cs](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs#L103-L122) and add `!vs.IsInternalKeynoteSchedule` alongside `!vs.IsTitleblockRevisionSchedule` in [StandardTypeRegistry.cs](../../src/RevitDOM/Addin/Operations/StandardTypeRegistry.cs#L458).

---

## Primary Source References

- Autodesk `RevitAPI.xml` (`2023`, `2024`, `2025`, `2026`, `2027`): `NamingUtils.IsValidName`, `NamingUtils.CompareNames`, `Element.Name`, `ElementType.CanBeRenamed`, `ElementType.FamilyName`, `ElementType.Duplicate`, `Material.IsNameUnique`, `Material.Duplicate`, `View.IsTemplate`, `ViewSchedule.IsInternalKeynoteSchedule`, `ViewSchedule.IsTitleblockRevisionSchedule`, `ViewSheet.SheetNumber`, `AssemblyInstance.AssemblyTypeName`, `Parameter.GUID`, `Parameter.AsDoubleInForgeStorageUnit`, `Parameter.AsValueString`, `UnitFormatUtils.Format`, `FormatOptions`, `FormatValueOptions`, `HostObjAttributes.GetCompoundStructure`, `CompoundStructure`, `CompoundStructureLayer`, `FamilyManager.RenameCurrentType`, `FamilyManager.CurrentType`, `FamilyManager.DeleteCurrentType`, `FamilyType.As*`, `FamilyParameter`, `ExtensibleStorage.DataStorage.Create`, `Document.EditFamily`, `Document.LoadFamily`.
- Autodesk Revit API Docs / Help (`help.autodesk.com`, `revitapidocs.com`, `forums.autodesk.com`):
  - `NamingUtils.IsValidName` & prohibited character rules
  - `UnitFormatUtils.Format`, `FormatOptions`, & `FormatValueOptions` unit override guidance
  - `View.Name` / `View.IsTemplate` / `FloorPlan` vs. `CeilingPlan` naming uniqueness
  - Revit `2024.1` / `2024.2` Extensible Storage Schema Conflict issue and `2024.3.1+` resolution
  - `DataStorage` persistence boundary across `Document.LoadFamily` and `EditFamily` `ExternalEvent` requirement
- Synthetic codebase:
  - [StandardTypeMetadataRegistry.cs](../../src/RevitDOM/Core/Operations/StandardTypeMetadataRegistry.cs)
  - [StandardTypeRegistry.cs](../../src/RevitDOM/Addin/Operations/StandardTypeRegistry.cs)
  - [HostObjTypeTranslator.cs](../../src/RevitDOM/Addin/Translation/HostObjTypeTranslator.cs)
  - [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs)
  - [ParameterEngine.cs](../../src/RevitDOM/Addin/Operations/ParameterEngine.cs)
  - [RevitFamilyEnforcer.cs](../../src/Features/StandardsManagement/Addin/RevitFamilyEnforcer.cs)
  - [FamilyUtil.cs](../../src/Platform/Revit/Addin/FamilyUtil.cs)
  - [StorageUtil.cs](../../src/Platform/Revit/Addin/StorageUtil.cs)
  - [NamingUtils.cs](../../src/Features/MergeDuplicates/Core/Utilities/NamingUtils.cs)
