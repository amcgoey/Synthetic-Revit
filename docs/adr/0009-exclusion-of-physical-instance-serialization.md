# ADR 0009 - Exclusion of Physical Instance Serialization

Status: Accepted (Amended for View Template vs. Canvas View Boundary)

We restrict the serialization pipeline strictly to Element Types, Base Classes, and Project Standards, explicitly abandoning the serialization of Physical Model Instances (e.g., Walls, Floors) and Canvas Elements. Attempting to serialize physical instances requires mapping complex spatial coordinates and topological host relationships, which would critically bloat the models and poison the clean "Styles and Standards" architecture.

## Amendment: View Template vs. Canvas View Boundary

Within the `Autodesk.Revit.DB.View` hierarchy, the **Serialization Engine** enforces a strict boundary between portable standards and project-bound physical views:

- **In Scope (View Templates & Portable Non-Model Views):**
  - **View Templates** (`view.IsTemplate == true`) across all view families (`FloorPlan`, `CeilingPlan`, `EngineeringPlan`, `AreaPlan`, `Section`, `Elevation`, `Detail`, `DraftingView`, `ThreeD`, and `Schedule`), which define reusable graphic, visibility, and parameter-control standards.
  - **Portable Non-Model Views** (`view.IsTemplate == false` for `ViewDrafting`, `Legend`, `ViewSchedule` excluding titleblock revision and non-schedule system views, and empty `ViewSheet` placeholders), which represent studio details, legends, schedules, and sheet cartoons independent of project-specific spatial geometry or model levels.
- **Excluded (Canvas Views & Non-Portable System Views):**
  - **Canvas Views**: non-template physical model views (`FloorPlan`, `CeilingPlan`, `EngineeringPlan`, `AreaPlan`, `Section`, `Elevation`, `Detail`, `ThreeD` with `IsTemplate == false`) bound to project levels, crop regions, elevation markers, or 3D camera geometry.
  - **Non-Portable System Views**: `ProjectBrowser`, `SystemBrowser`, `Internal`, `Undefined`, report views (`CostReport`, `LoadsReport`, `PresureLossReport`/`PressureLossReport`), `Rendering`, `Walkthrough`, `ColumnSchedule`, `PanelSchedule`, and `ViewSchedule.IsTitleblockRevisionSchedule`.

`StandardTypeRegistry.CollectViews` excludes **Canvas Views** and non-portable system views during **Standards Extraction**, and `StandardSerializationEngine.ToRevit` skips legacy JSON payloads containing them pre-transaction (`Action = "Skipped"`, `Success = true`) with a structured warning so valid standards in the same batch commit cleanly.
