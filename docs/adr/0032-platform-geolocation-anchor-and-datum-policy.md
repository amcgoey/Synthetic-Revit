# 0032 — Shared Platform Geolocation Anchor, Vertical Datum Chain, and Project-Only Storage

Status: accepted (Wayfinder [#340](https://github.com/amcgoey/Synthetic-Revit/issues/340), parent map [#335](https://github.com/amcgoey/Synthetic-Revit/issues/335))

We partition shared geolocation under `src/Platform/Geolocation/` into a pure `Core/` **Module** (`GeolocationAnchor` + `GeolocationFrame` with an embedded offline `EGM96` geoid grid) and a single `Addin/` `IRevitGeolocationAdapter` **Seam** using only public Revit 2023–2027 APIs (avoiding Revit 2027's `internal` `Autodesk.Revit.DB.Geolocation.*` and `Forma*` types). Synthetic `DataStorage`—persisted via `StorageUtil` in a dedicated project-only GUID schema outside `Platform/Settings` (**Firmwide Settings**)—holds the canonical **Geolocation Anchor**, binding `(lat, lon)` to a recorded Revit Shared Coordinate `(E_anchor, N_anchor)` (defaulting to `SurveyPoint.SharedPosition`), supporting both `SurveyedAsl` and `LocalReference` vertical datum modes (`AGL → ASL/EGM96 → WGS84` plus optional visual nudge), and supporting **Acquire Geolocation Anchor** across linked or open Revit models. Reads are 100% non-mutating; writing horizontal coordinates or True North back to native Revit `SiteLocation` / `ActiveProjectLocation` is an explicit opt-in action that guards `PlaceName`/`TimeZone`, sibling **Level-Based Shared Sites**, and non-empty `GeoCoordinateSystemId`, with explicit drift detection.

## Considered Options

- **Native-first writeback vs. Synthetic-canonical + opt-in sync:** Rejected automatic native writeback because unguarded `SiteLocation.Latitude`/`Longitude` assignment clobbers `PlaceName`/`TimeZone` (pre-2027.1+), mutating `ProjectLocation` risks coordinated linked/workshared models and **Level-Based Shared Sites**, and Revit lacks vertical geoid and **Lot Boundary** storage.
- **`Platform/Settings` (`ISettingModule`) vs. dedicated `DataStorage` schema:** Rejected `ISettingModule` because geolocation is strictly per-project and must never leak into **Firmwide Settings** templates or Settings Dashboard firmwide sync.
- **Direct `WGS84`-only vertical anchor vs. dual `SurveyedAsl`/`LocalReference` + `EGM96`:** Rejected bypassing `ASL`/`EGM96` because Civil surveys and Autodesk Forma use orthometric MSL (`Z = MSL`) while 3D Tiles / Cesium require WGS84 ellipsoidal height ($h = H_{\text{ASL}} + N_{\text{EGM96}}$).

## Consequences

- Moving a clipped `SurveyPoint` shifts the building in 3D Tiles alongside Revit Shared Coordinates, whereas moving an unclipped `SurveyPoint` moves only the marker icon without shifting the building.
- All `Core/` coordinate, datum, True/Grid North convergence, and **Lot Boundary** math is deterministic and testable in headless **Logic Tests** across `net48;net8.0-windows8.0;net10.0-windows8.0` with zero Revit or network dependencies.
- Cross-slice consumers (3D Tiles Viewer, camera sync, and future Forma workflows) share one **Module** and **Seam** without touching existing `Features/SharedCoordinates` or `Features/ShadowStudy` implementations.

> **Addendum ([#342](https://github.com/amcgoey/Synthetic-Revit/issues/342)):** Wayfinder `#342` expanded **Lot Boundary** on `GeolocationAnchor` to `IReadOnlyList<LotBoundaryPolygon>`, supporting multiple closed 2D parcel polygons authored via dual-source input (interactive **3D Tiles Viewer** draw/edit or closed Revit curve import).
