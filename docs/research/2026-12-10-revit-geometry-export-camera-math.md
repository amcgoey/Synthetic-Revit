# Revit 3D Geometry Export & View3D Perspective Camera Math

**Date:** 2026-12-10
**Scope:** Research ticket `#338` (blocking `#342`, under parent map `#335`)
**Targets:** Revit `2023`–`2027` (`net48`, `net8.0-windows8.0`, `net10.0-windows8.0`), glTF 2.0 / GLB, OGC 3D Tiles 1.0–1.1 / CesiumJS
**Primary Sources Verified:**
- Installed Autodesk `RevitAPI.xml`, `RevitAPIUI.xml`, and `RevitAPI.dll` metadata/reflection across Revit `2023.0.0`, `2024.2.0`, `2025.0.0`, `2026.0.0`, and `2027.2.0`
- [Khronos glTF 2.0.1 Specification](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html) & [EXT_mesh_gpu_instancing](https://github.com/KhronosGroup/glTF/blob/main/extensions/2.0/Vendor/EXT_mesh_gpu_instancing/README.md)
- [OGC / Cesium 3D Tiles 1.0–1.1 Specification](https://github.com/CesiumGS/3d-tiles/blob/main/specification/README.adoc)
- [CesiumJS Camera & Coordinate Source](https://github.com/CesiumGS/cesium) (`Camera.js`, `Transforms.js` / `FixedFrameTransforms.js`, `PerspectiveFrustum.js`, `Quaternion.js`)
- [McNeel Rhino.Inside.Revit](https://github.com/mcneel/rhino.inside-revit) (`ViewportInfoConverter.cs`, `CropRegion.cs`, `ViewFrame.cs`)
- [Autodesk APS Viewer Revit Camera Sync](https://github.com/yiskang/aps-viewer-revit-camera-sync) & [The Building Coder](https://thebuildingcoder.typepad.com/)
- Repo context: [GLOSSARY.md](../../GLOSSARY.md), [SharedCoordinatesMath.cs](../../src/Features/SharedCoordinates/Core/Models/SharedCoordinatesMath.cs), [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs), [ThreeDSettingsModel.cs](../../src/RevitDOM/Core/Models/ThreeDSettingsModel.cs), [CoalescedExternalEventDispatcher.cs](../../src/Platform/UI/Addin/CoalescedExternalEventDispatcher.cs), [Synthetic.Core.csproj](../../src/Synthetic.Core/Synthetic.Core.csproj)

---

## Executive Summary

1. **Geometry Export Mechanism:** Use `CustomExporter` (`IncludeGeometricObjects = false`) implementing `IModelExportContext` (with `RenderNodeAction.Skip` on `OnCurve`, `OnPolyline`, `OnText`, `OnPoint` when only triangle meshes are desired — or `IPhotoRenderContext` after verifying `CustomExporter.IsRenderingSupported()` if RPC geometry is handled separately) streaming directly into a `.glb` (glTF 2.0 binary) builder. `CustomExporter` outperforms direct `Element.get_Geometry()` / `Solid` traversal because Revit applies view visibility/phase/design-option/crop/section-box rules (including linked models), preserves instancing via `InstanceNode.GetSymbolGeometryId()` (`since 2023`) and `LinkNode`, and pre-tessellates faces at a controllable `ViewNode.LevelOfDetail`. Native `Document.Export` in Revit `2023`–`2027` supports `OBJ`, `USD`, `FBX`, `STEP`, and `STL`, but **not** glTF/GLB.
2. **Bidirectional Camera & Coordinate Math:** Revit uses right-handed `+Z` up in decimal feet relative to the Internal Origin; 3D Tiles / ENU uses right-handed `+Z` up in meters; glTF 2.0 uses right-handed `+Y` up in meters (`M_z_to_y = Rx(-pi/2)` sends `(x, y, z) -> (x, z, -y)` with `det = +1`, preserving CCW winding). For reading a Revit perspective `View3D`, pair `View3D.GetOrientation()` (`EyePosition`, `ForwardDirection`, `UpDirection`) with `CameraInfo` (`OnViewBegin(ViewNode)` inside an instant `RenderNodeAction.Skip` export pass) to recover exact `fovY` / `fovX` without relying on `UIView` zoom corners. For writing a pose back into Revit, inject orthonormalized `ViewOrientation3D` and update symmetric perspective FOV via `View3D.CropBox` on the `z = -0.1 ft` front clip plane (`CropBox.Max = (+near*tan(fovX/2), +near*tan(fovY/2), -near)`, `CropBox.Min = (-near*tan(fovX/2), -near*tan(fovY/2), -far)`).
3. **`View3D` & `ExternalEvent` Constraints:** `SetOrientation` mutates temporary orientation only and throws `InvalidOperationException` when `View3D.IsLocked == true`. `SaveOrientation` and `SaveOrientationAndLock` throw `InvalidOperationException` on the default `{3D}` view (`CanSaveOrientation() == false`) unless `{3D}` is renamed or a new `View3D` is created. Most critically, `UIDocument.ActiveView` and `UIDocument.RequestViewChange` **both throw `InvalidOperationException` if `doc.IsModifiable == true`** — transactions modifying `View3D` must commit before switching active views inside an `ExternalEvent`.

---

## 1. 3D Geometry Export Mechanisms (Revit 2023–2027)

### 1.1 Strategy Comparison Matrix

| Criterion | `CustomExporter` (`IPhotoRenderContext`) | `CustomExporter` (`IModelExportContext` / `WithSolid`) | Direct `Element.get_Geometry()` + `Solid` / `Mesh` | Native `Document.Export` (`OBJ` / `USD` / `FBX`) |
| :--- | :--- | :--- | :--- | :--- |
| **View fidelity (filters, phases, design options, overrides)** | Full render-view visibility & overrides automatically applied (`RevitAPI.xml`) | Full open-view visibility & overrides automatically applied (`RevitAPI.xml`) | Manual: `Options.View` handles basic view visibility, not link/override graph automatically | View-scoped (`OBJ`, `FBX`, `USD`), no live in-memory mesh/material graph |
| **Multi-pass behavior** | Single view traversal (`OnViewBegin` called once) | Multiple passes (model layer, annotation layer: `OnViewBegin`/`OnViewEnd` invoked multiple times) | Single element query loop | Opaque native export |
| **Linked models (`RevitLinkInstance`)** | Traversed automatically (`OnLinkBegin`/`OnLinkEnd`) with view link overrides | Traversed automatically (`OnLinkBegin`/`OnLinkEnd`) with view link overrides | Must manually walk `RevitLinkInstance.GetLinkDocument()` & `GetTotalTransform()` | Included if visible in view |
| **RPC content (trees, people, cars)** | Delivered only as metadata (`OnRPC(RPCNode)`); no polymesh | Rendered as `PolymeshTopology` via `OnPolymesh` | Placeholder geometry / symbols only | Included in `FBX`; `OBJ` varies |
| **Curves, text, points** | Not emitted (`OnCurve` etc. excluded from `IPhotoRenderContext`) | Emitted (`OnCurve`, `OnPolyline`, `OnLineSegment`, `OnText`, `OnPoint`); return `Skip` if undesired | Separate `Curve` / `PolyLine` extraction | Not exported as triangles |
| **Instancing support** | `InstanceNode.GetSymbolGeometryId()` (`since 2023`) + `GetTransform()` | Same (`IExportContext` base) | `GeometryInstance.GetSymbolGeometryId()` (`since 2023`) + `Transform` | Flattened or tool-specific |
| **Tessellation control** | `ViewNode.LevelOfDetail` (`-1` default or `0..15`, `8` = normal) | Same | `Options.DetailLevel` (`Coarse`/`Medium`/`Fine`) or `Solid.Faces.Triangulate(lod)` | View DetailLevel |
| **Runtime dependency risk** | Fails if `IsRenderingSupported() == false` (material libraries absent) | `CustomExporter.Export` remarks also cite `IsRenderingSupported()` | Zero rendering-library dependency | Built-in Revit exporters |
| **glTF 2.0 / GLB support** | Build `.glb` directly from callbacks | Build `.glb` directly from callbacks | Build `.glb` manually | **Not supported** (`OBJ` / `USD` / `FBX` require external transcoding) |

*Primary sources: `RevitAPI.xml` (`T:Autodesk.Revit.DB.CustomExporter`, `M:Autodesk.Revit.DB.CustomExporter.Export(Autodesk.Revit.DB.View)`, `M:Autodesk.Revit.DB.CustomExporter.IsRenderingSupported`, `T:Autodesk.Revit.DB.IPhotoRenderContext`, `T:Autodesk.Revit.DB.IModelExportContext`, `T:Autodesk.Revit.DB.IModelExportContextWithSolid`, `P:Autodesk.Revit.DB.ViewNode.LevelOfDetail`); The Building Coder `#0979`, `#1002`, `#1405`.*

### 1.2 Interface Hierarchy & Revit 2023–2027 API Differences

Verified via direct reflection of `RevitAPI.dll` and XML schema diffs across NuGet packages `Revit_All_Main_Versions_API_x64` (`2023.0.0`, `2024.2.0`, `2025.0.0`, `2026.0.0`, `2027.2.0`) and installed Revit `2023`–`2027`:

```
IExportContext (since 2014)
 ├── IExportContextBase
 │    ├── IModelExportContext (since 2016)        ── adds OnPoint(PointNode)
 │    │    └── IModelExportContextWithSolid (since 2021) ── adds OnSolidBegin/OnSolidEnd
 │    └── IExportContext2D (since 2020)
 └── IPhotoRenderContext (since 2016)             ── marker interface; no geometric objects
```

Key version and compiled-API findings for multi-targeting (`#if REVIT2023 || REVIT2024 || ...` per repo convention in [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs)):

1. **`GroupNode.GetSymbolId()` removed in Revit 2024+:** Present in `2023.0.0`, removed from `GroupNode` in `2024.2.0`–`2027.2.0`. Replace with `InstanceNode.GetSymbolGeometryId()` (`since 2023`, returning `SymbolGeometryId` with `.SymbolId` and `.AsUniqueIdentifier()`) and `LinkNode.SymbolId` (`since 2023`) + `LinkNode.GetDocument()`. Do **not** key instancing dictionaries on `ElementId` alone when linked documents or variant symbol geometry exist — `SymbolGeometryId.AsUniqueIdentifier()` disambiguates shared symbol geometry (`RevitAPI.xml`, `2023+`).
2. **`ElementId.IntegerValue` removed in Revit 2026+:** Replaced by `ElementId.Value` (`long`, available `2024+`).
3. **`View3D.ScalePerspectiveCropBox(double multiplier)` added in Revit 2024.1+:** Present in `2024.2.0`–`2027.2.0` XMLs and verified in installed Revit 2024 (`24.3.60.12`)–2027 binaries; absent in `2023.0.0` (verified in installed Revit `23.1.90.15`).
4. **`MaterialNode.GetColorWithTransparency()` visibility trap:** Although `RevitAPI.xml` documents `M:Autodesk.Revit.DB.MaterialNode.GetColorWithTransparency` (`since 2014`) through `2027.2.0`, reflection with `BindingFlags.Public | BindingFlags.NonPublic` on installed Revit `2023` and `2024` `RevitAPI.dll` confirms `GetColorWithTransparency` is compiled as **non-public (`IsPublic == false`)**. Export code **cannot** call it; use `MaterialNode.Color` (checking `Color.IsValid` against `Color.InvalidColorValue`) + `MaterialNode.Transparency` + `MaterialNode.GetAppearance()` / `GetAppearanceOverride()` instead.
5. **Native `Document.Export` additions (`2023`–`2027`):** `OBJ` (`since 2023`), `STEP`, and `USD` (`USDExportOptions`) exist in 2027 alongside `FBX`, `IFC`, `STL`, `DWG`, `Navisworks`, etc. Neither glTF nor GLB exists natively in any version through 2027.2.0.
6. **Multi-pass `IModelExportContext` handling:** `CustomExporter.Export(View)` notes that `IModelExportContext` may traverse model and annotation layers separately, calling `OnViewBegin`/`OnViewEnd` multiple times for a single `Export(View)` call. Also set `CustomExporter.IncludeGeometricObjects = false` when only triangles are needed: `OnFaceBegin`/`OnFaceEnd`/`OnCurve` are suppressed (avoiding B-Rep marshaling overhead), while tessellated `PolymeshTopology` output in `OnPolymesh` continues normally (`RevitAPI.xml`).

### 1.3 Geometry, Transforms, Winding Order & Instancing

1. **Units & Axis Conversion (`Revit Internal Origin -> glTF 2.0`):**
   - Revit `PolymeshTopology.GetPoints()` emits `XYZ` in **decimal feet** relative to Revit's **Internal Origin** (`+X` right/project east, `+Y` up-in-plan/project north, `+Z` up) when multiplied by the current stack of `GroupNode.GetTransform()` matrices (`InstanceNode` and `LinkNode` inherit `GroupNode`).
   - glTF 2.0 §3.4 requires right-handed **meters** with **`+Y` up, `+Z` forward, `-X` right** (spec wording: *"glTF defines +Y as up, +Z as forward, and -X as right; the front of a glTF asset faces +Z"*), while OGC 3D Tiles 1.0/1.1 (`#core-y-up-to-z-up`) assumes **Z-up** meters and instructs 3D Tiles runtimes (including CesiumJS) to multiply glTF assets by $M_{y\to z} = R_x(+\pi/2)$:
     $$M_{y\to z} = \begin{bmatrix} 1 & 0 & 0 \\ 0 & 0 & -1 \\ 0 & 1 & 0 \end{bmatrix}, \qquad M_{z\to y} = M_{y\to z}^T = R_x(-\pi/2) = \begin{bmatrix} 1 & 0 & 0 \\ 0 & 0 & 1 \\ 0 & -1 & 0 \end{bmatrix}$$
   - Applying $0.3048 \cdot M_{z\to y}$ maps a Revit point $(x, y, z)_{\text{ft}}$ to $(0.3048\,x,\; 0.3048\,z,\; -0.3048\,y)_{\text{m}}$ in glTF Y-up space. When CesiumJS loads that `.glb` inside a Z-up ENU tileset, $M_{y\to z} \cdot M_{z\to y} = I_3$ recovers exact Z-up coordinates.
   - Determinant $\det(M_{z\to y}) = +1$ (verified numerically), so axis conversion itself **preserves counter-clockwise (CCW) triangle winding**.

2. **Negative-Determinant (`HasReflection`) Transforms & Triangle Winding:**
   - Mirrored Revit `FamilyInstance` transforms have `Transform.Determinant < 0` (`Transform.HasReflection == true`).
   - Under glTF 2.0 §3.7.4 (*Instantiation*), triangle winding is determined at runtime from the **sign of the determinant of the node's global transform**: positive determinant = CCW, negative determinant = CW.
   - **Rule:**
     - If baking transforms directly into vertex buffers (or batching non-instanced geometry under one root transform): whenever accumulated `transform.Determinant < 0`, **swap triangle indices `(v0, v1, v2) -> (v0, v2, v1)`** while transforming normals by the inverse-transpose of the linear 3x3 matrix and normalizing (which already reflects the outward direction correctly without an extra sign flip).
     - If preserving glTF node instancing (`node.mesh` shared across multiple nodes): store the Revit 4x4 transform (converted via $M_{z\to y} \, T_{\text{Revit}} \, M_{y\to z}$) on the glTF node `matrix` (column-major, `§3.5.3` / `§5.25`) or decomposed TRS (`scale` containing a negative component). Because $M_{z\to y}$ is orthogonal with determinant `+1`, similarity conjugation preserves `det(T)` sign, so a reflected Revit instance keeps `det < 0` in glTF and compliant glTF viewers automatically interpret its winding as CW per `§3.7.4`.

3. **Normals & Facets (`PolymeshTopology`):**
   - Check `polymesh.DistributionOfNormals` (`RevitAPI.xml`):
     - `AtEachPoint`: `NumberOfNormals == NumberOfPoints`; emit directly to `NORMAL` accessor.
     - `OnePerFace`: 1 normal shared by all vertices in the polymesh.
     - `OnEachFacet`: 1 normal per triangle (`NumberOfNormals == NumberOfFacets`); if hard edges must be preserved without splitting vertices across shared faces, duplicate facet corners (`3 * NumberOfFacets` vertices) or omit normals for smooth/runtime calculation.
   - **Critical `RenderNodeAction.Skip` invariant:** `IExportContext` guarantees that even when `OnElementBegin` or `OnInstanceBegin` returns `RenderNodeAction.Skip`, Revit **still invokes** the matching `OnElementEnd` / `OnInstanceEnd` / `OnLinkEnd` (`RevitAPI.xml`, `F:Autodesk.Revit.DB.RenderNodeAction.Skip`). Maintain a transform/element stack on every `Begin`/`End` pair unconditionally.

4. **Instancing Strategy:**
   - Inside `OnInstanceBegin(InstanceNode node)`: key on `node.GetSymbolGeometryId().AsUniqueIdentifier()` (combined with link document identity + material/LOD if material is baked into mesh).
   - Warning (`tbc_1451`): `OnPolymesh` material/face splitting still happens inside symbol subtrees; if an instance has instance-level material overrides (or `GetSymbolGeometryId` meshes share geometry across different materials), deduplicate glTF `accessor` / `mesh.primitives` geometry buffers while binding per-instance `material` indices, or batch static non-instanced elements per `MaterialId` to minimize draw calls (10k+ glTF nodes severely degrades Cesium/WebGL frame rate vs. merged material primitives or `EXT_mesh_gpu_instancing`).

### 1.4 Materials, `Autodesk.Revit.DB.Visual` Schemas & Textures

`OnMaterial(MaterialNode node)` fires before the `OnPolymesh` calls using that material (`RevitAPI.xml`):

- **Base color (`pbrMetallicRoughness.baseColorFactor`):** glTF 2.0 §5.22.1 defines `baseColorFactor` as **linear** RGBA in `[0, 1]`, whereas `MaterialNode.Color` holds 8-bit **sRGB** bytes (`0..255`). Always check `node.Color.IsValid` (recall `GetColorWithTransparency()` is non-public in `RevitAPI.dll`), convert sRGB `c = byte / 255.0` via standard IEC 61966-2-1 transfer (`c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)`), and set alpha `a = 1.0 - node.Transparency` (clamped `[0, 1]`).
- **Transparency & Alpha Mode (glTF 2.0 §3.9.4):** Set `alphaMode = "OPAQUE"` when `node.Transparency <= 0.001`; set `alphaMode = "BLEND"` (and optionally `doubleSided = true` for glazing sheets) when `node.Transparency > 0.001`.
- **PBR Asset Extraction:** Inspect `Asset asset = node.HasOverriddenAppearance ? node.GetAppearanceOverride() : node.GetAppearance();` (null-checked). Relevant `Autodesk.Revit.DB.Visual` schema constants (`RevitAPI.xml`):
  - **Generic (`Generic.*`):** `Generic.GenericDiffuse`, `Generic.GenericIsMetal`, `Generic.GenericGlossiness` (`roughness ≈ 1.0 - glossiness/100`), `Generic.GenericTransparency`.
  - **Advanced PBR (`AdvancedOpaque.*`):** `AdvancedOpaque.OpaqueAlbedo`, `AdvancedOpaque.OpaqueTranslucency` (`AdvancedMetal`, `AdvancedGlazing` also exist).
  - **Metal / Glazing (`Metal.*`, `Glazing.*`):** `Metal.MetalColor`, `Glazing.GlazingTransmittanceColor`.
  - **Textures (`UnifiedBitmap.*`):** Extract `AssetPropertyString` via `UnifiedBitmap.UnifiedbitmapBitmap` (pipe-delimited multiple paths possible; relative paths resolve against `Common Files\Autodesk Shared\Materials\Textures\` and `Revit.ini` `AdditionalRenderAppearancePaths`). Follow `baseColorTexture` sRGB requirement (glTF 2.0 §5.22.2: RGB must be sRGB; set `baseColorFactor = [1, 1, 1, alpha]` if `GenericDiffuseImageFade == 1`, or blend if faded).
- **UV Coordinates & Origin (`PolymeshTopology.GetUVs()`):**
  - Revit `PolymeshTopology` UVs are frequently expressed in **model-space / real-world feet** rather than normalized `[0, 1]` tile coordinates. Divide UVs by `UnifiedBitmap.TextureRealWorldScaleX` and `TextureRealWorldScaleY` (converting `AssetPropertyDistance` to feet via Revit display unit / `UnitUtils` — watch `TextureRealWorldScaleX` unit type!) and apply `TextureRealWorldOffsetX` / `OffsetY` and `TextureWAngle`.
  - **V-axis flip (glTF 2.0 §3.8.3 & §3.8.4.3):** glTF places texture `(0, 0)` at the **upper-left** pixel, whereas Revit/BIM UV maps follow bottom-left convention: compute **`v_glTF = 1.0f - v_revit`** (if image is not manually flipped vertically in memory). Configure sampler wrap (`CLAMP_TO_EDGE` vs `REPEAT`) from `UnifiedBitmap.TextureURepeat` / `TextureVRepeat`.

### 1.5 `.glb` Packaging & Multi-Target Dependencies

Per [Synthetic.Core.csproj](../../src/Synthetic.Core/Synthetic.Core.csproj) and [Synthetic2023.csproj](../../src/Synthetic2023/Synthetic2023.csproj), Synthetic targets `net48;net8.0-windows8.0;net10.0-windows8.0` and already ships `Newtonsoft.Json` `13.0.3`.

- **Zero-dependency `.glb` builder vs. `SharpGLTF.Toolkit`:** Writing a binary `.glb` writer directly in `Synthetic.Core` using `Newtonsoft.Json` + `BinaryWriter` takes ~250–350 LOC, avoids adding third-party NuGet assemblies to the `Add-In Bootstrap` shadow-copy graph across three TFMs, and directly enforces glTF 2.0 §4.4:
  - 12-byte little-endian header: magic `0x46546C67` (`"glTF"`), `version = 2`, total byte `length`.
  - Chunk 0 (`JSON`): type `0x4E4F534A`, UTF-8 JSON padded to 4-byte boundary with spaces (`0x20`).
  - Chunk 1 (`BIN`): type `0x004E4942`, interleaved/packed `VEC3` (`FLOAT`, componentType `5126`), `SCALAR` indices (`UNSIGNED_SHORT` `5123` if `vertexCount < 65536` else `UNSIGNED_INT` `5125`), `VEC2` (`FLOAT`), padded to 4-byte boundary with `0x00` (hard binary chunk limit $2^{32}-1 \approx 4\text{ GB}$). Every `accessor` `byteOffset` and `bufferView` `byteOffset`/`byteLength` must be 4-byte aligned, with `MIN`/`MAX` populated on `POSITION` accessors (mandatory per glTF 2.0 `§3.6.2.5`).
- **Trade-off:** Upgrade to `SharpGLTF.Toolkit` only if runtime schema validation, Draco/meshopt compression, or texture-atlas baking is later required. Keep the viewer-side WebGL/3D Tiles cache budget bounded (in Cesium WebView2 hosts, keeping `cacheBytes` below ~3 GB helps stay under single-process Chromium GPU limits alongside streamed Revit geometry).

---

## 2. Bidirectional Camera & Coordinate Math

### 2.1 Reference Frames & Handedness Summary

| Space | Basis Axes | Handedness | Units | Origin / Remarks |
| :--- | :--- | :--- | :--- | :--- |
| **Revit Internal** | `+X` Project East, `+Y` Project North, `+Z` Up | Right-handed | Decimal feet (`1 ft = 0.3048 m`) | Revit Internal Origin (`XYZ.Zero`); `CustomExporter` & `ViewOrientation3D` live here |
| **Local ENU** | `+X` True East, `+Y` True North, `+Z` Up | Right-handed | Meters | Site anchor $(\phi_0, \lambda_0, h_0)$ in WGS84 |
| **ECEF (`EPSG:4978`)** | `+X` `(0°N, 0°E)`, `+Y` `(0°N, 90°E)`, `+Z` North Pole | Right-handed | Meters | Earth center of mass (WGS84 ellipsoid) |
| **3D Tiles World** | ECEF or Local ENU (`+Z` Up) | Right-handed | Meters | `README.adoc`: runtime applies `M_y_to_z` to embedded glTFs |
| **glTF 2.0 Asset** (§3.4) | `+Y` Up, `+Z` Asset Front, `-X` Right | Right-handed | Meters | `(x, z, -y)` from ENU (`M_z_to_y`, `det = +1`) |
| **glTF 2.0 Camera** (§3.10.2) | `+X` Right, `+Y` Up, **`-Z` View/Look** | Right-handed | Meters | Matches ENU `(East, Up, -North)` at `heading = 0` (`R = I_3`) |
| **Revit `View.CropBox` Local** | `+X` Right on screen, `+Y` Up, **`+Z` Toward viewer** | Right-handed | Decimal feet | Camera looks along **`-Z`** (same local orientation as glTF camera!) |

*Sources: Khronos glTF 2.0 §3.4 & §3.10.2; 3D Tiles `README.adoc` `#core-y-up-to-z-up`; `RevitAPI.xml` `P:Autodesk.Revit.DB.View.CropBox`.*

### 2.2 Geolocation Seam (`Revit Internal <-> Local ENU <-> WGS84 ECEF`)

Let the Geolocation / Shared Coordinates module (building on [SharedCoordinatesMath.cs](../../src/Features/SharedCoordinates/Core/Models/SharedCoordinatesMath.cs)) supply:
1. WGS84 geodetic anchor $(\phi_0, \lambda_0, h_0)$ where $\phi_0$ = latitude (rad), $\lambda_0$ = longitude (rad), $h_0$ = **WGS84 ellipsoidal height** (meters; including any site elevation / EGM96 geoid-to-ellipsoid conversion $h_{\text{ellip}} = H_{\text{ortho}} + N_{\text{geoid}}$).
2. Anchor point in Revit Internal coordinates $\mathbf{p}_{\text{anchor,ft}} \in \mathbb{R}^3$ (e.g., Survey Point / Project Base Point / picked site origin) mapped to ENU origin $(0,0,0)$ and horizontal rotation angle $\theta_{\text{true}}$ (`Revit +Y -> True North`). Explicitly, a rigid Revit-Internal-to-ENU point mapping is:
   $$\mathbf{p}_{\text{ENU}} = s_{\text{ft}\to\text{m}}\, R_z(\alpha)\, (\mathbf{p}_{\text{Revit}} - \mathbf{p}_{\text{anchor,ft}}) + \mathbf{t}_{\text{ENU,offset}}, \qquad s_{\text{ft}\to\text{m}} = 0.3048$$
   where $R_z(\alpha)$ rotates Revit Project North onto True North (using `SharedCoordinatesMath.ComputeDeltaAngle` / active `ProjectLocation.GetProjectPosition` rotation sign carefully: Revit `Angle` from Project North to True North clockwise vs CCW; test against known survey benchmark), and unit direction vectors transform purely by $R_z(\alpha)$ without translation or scale:
   $$\hat{\mathbf{v}}_{\text{ENU}} = R_z(\alpha)\,\hat{\mathbf{v}}_{\text{Revit}}, \qquad \hat{\mathbf{v}}_{\text{Revit}} = R_z(-\alpha)\,\hat{\mathbf{v}}_{\text{ENU}}$$

#### WGS84 Geodetic $(\phi, \lambda, h) \leftrightarrow$ ECEF $\mathbf{P}_{\text{ECEF}}$

With WGS84 ellipsoid constants $a = 6\,378\,137.0\text{ m}$, $f = 1 / 298.257\,223\,563$, $e^2 = f(2 - f)$, and prime vertical radius of curvature $N(\phi) = \frac{a}{\sqrt{1 - e^2 \sin^2\phi}}$:

$$\mathbf{P}_{\text{ECEF}}(\phi, \lambda, h) = \begin{bmatrix} (N(\phi) + h)\cos\phi\cos\lambda \\ (N(\phi) + h)\cos\phi\sin\lambda \\ \big(N(\phi)(1 - e^2) + h\big)\sin\phi \end{bmatrix}$$

#### Local ENU $\leftrightarrow$ ECEF (`Cesium.Transforms.eastNorthUpToFixedFrame`)

Per CesiumJS `FixedFrameTransforms.js` (`east = normalize(-origin.y, origin.x, 0)`, `up = geodeticSurfaceNormal(origin)`, `north = up × east` — algebraically identical to analytical trig at the WGS84 normal):

$$E_0 = \begin{bmatrix} -\sin\lambda_0 \\ \cos\lambda_0 \\ 0 \end{bmatrix}, \quad N_0 = \begin{bmatrix} -\sin\phi_0 \cos\lambda_0 \\ -\sin\phi_0 \sin\lambda_0 \\ \cos\phi_0 \end{bmatrix}, \quad U_0 = \begin{bmatrix} \cos\phi_0 \cos\lambda_0 \\ \cos\phi_0 \sin\lambda_0 \\ \sin\phi_0 \end{bmatrix}$$

Let $R_{\text{ENU}\to\text{ECEF}} = \begin{bmatrix} E_0 & N_0 & U_0 \end{bmatrix} \in SO(3)$ (`det = +1`). Then:
- **Forward:** $\mathbf{P}_{\text{ECEF}} = \mathbf{P}_0 + R_{\text{ENU}\to\text{ECEF}}\,\mathbf{p}_{\text{ENU}}$, and for any camera direction/up vector $\hat{\mathbf{v}}_{\text{ECEF}} = R_{\text{ENU}\to\text{ECEF}}\,\hat{\mathbf{v}}_{\text{ENU}}$.
- **Inverse:** $\mathbf{p}_{\text{ENU}} = R_{\text{ENU}\to\text{ECEF}}^T (\mathbf{P}_{\text{ECEF}} - \mathbf{P}_0)$, and $\hat{\mathbf{v}}_{\text{ENU}} = R_{\text{ENU}\to\text{ECEF}}^T \hat{\mathbf{v}}_{\text{ECEF}}$ (converting $(\phi, \lambda, h) \to \mathbf{P}_{\text{ECEF}}$ first via the formula above).

*(Note: At site scale < 10 km, Earth curvature is accounted for cleanly in ECEF when computing $\mathbf{p}_{\text{ENU}}$; camera orientation in local ENU vs ECEF differs slightly with distance from anchor $(\phi_0, \lambda_0)$ if ENU is evaluated at the camera's own $(\phi_c, \lambda_c)$ instead of the site anchor — **use the camera's own $(\phi_c, \lambda_c)$ when converting Cesium `heading, pitch, roll` to/from ECEF vectors**, then project $\hat{\mathbf{v}}_{\text{ECEF}}$ into site-anchor Revit coordinates via $R_{\text{ENU,anchor}\to\text{ECEF}}^T \hat{\mathbf{v}}_{\text{ECEF}}$ so distant cameras match Cesium's horizon exactly!)*

### 2.3 Camera Basis $\leftrightarrow$ Cesium `Heading, Pitch, Roll` (`Camera.js` `setView3D`)

Directly verified against CesiumJS `Camera.js` (`setView3D`, `getHeading`, `getPitch`, `getRoll`) and `HeadingPitchRoll` conventions (`heading` clockwise from North, `pitch` upward from local ENU horizontal plane in $[-\pi/2, +\pi/2]$, `roll` right-wing-down around forward look axis):

In `Camera.js` `setView3D`, Cesium transforms ENU `(X=East, Y=North, Z=Up)` by:
1. $h_{\text{adj}} = H - \pi/2$
2. $q = q_z(-h_{\text{adj}}) \, q_y(-P) \, q_x(R)$
3. Matrix columns of $R(q)$: `direction = col_0`, `up = col_2`, `right = direction × up`.

Expanding $R(q)$ gives exact closed-form ENU vectors (verified numerically to `< 1e-12` against Cesium's quaternion product):

- **Forward (`heading = H, pitch = P, roll = R` $\to$ ENU basis):**
  $$\mathbf{d}_{\text{ENU}} = \begin{bmatrix} \sin H \cos P \\ \cos H \cos P \\ \sin P \end{bmatrix}$$
  $$\mathbf{u}_0 = \begin{bmatrix} -\sin H \sin P \\ -\cos H \sin P \\ \cos P \end{bmatrix}, \qquad \mathbf{r}_0 = \begin{bmatrix} \cos H \\ -\sin H \\ 0 \end{bmatrix}$$
  $$\mathbf{u}_{\text{ENU}} = \cos R\;\mathbf{u}_0 + \sin R\;\mathbf{r}_0, \qquad \mathbf{r}_{\text{ENU}} = \cos R\;\mathbf{r}_0 - \sin R\;\mathbf{u}_0$$
  Sanity checks: `H = 0, P = 0, R = 0` yields $\mathbf{d} = (0, 1, 0)$ (North), $\mathbf{u} = (0, 0, 1)$ (Up), $\mathbf{r} = (1, 0, 0)$ (East), and $\mathbf{d} \times \mathbf{u} = \mathbf{r}$. For viewer UI conventions specifying nadir-referenced `tiltDeg` (`0°` = straight down, `90°` = horizon), $P_{\text{rad}} = \text{deg2rad}(\text{tiltDeg} - 90^\circ)$.

- **Inverse (ENU camera $(\mathbf{d}, \mathbf{u}, \mathbf{r})$ with $\mathbf{r} = \mathbf{d} \times \mathbf{u}$ $\to$ `(H, P, R)`):**
  $$P = \arcsin\!\big(\operatorname{clamp}(d_U, -1, 1)\big)$$
  - Away from nadir/zenith gimbal lock ($|d_U| < 0.999$):
    $$H = \operatorname{atan2}(d_E,\; d_N) \bmod 2\pi, \qquad R = \operatorname{atan2}(-r_U,\; u_U)$$
    *(Note: `atan2(d_E, d_N)` is algebraically equivalent to Cesium's `Camera.js` formula `2*pi - ((atan2(d_N, d_E) - pi/2) mod 2*pi)` and verified to `< 1e-12`.)*
  - At gimbal lock ($|d_U| \ge 0.999$, straight down or straight up): per Cesium `Camera.js` (`getHeading`), derive heading from `up` when looking down ($d_U < 0$) or `-up` when looking up ($d_U > 0$), setting $R = 0$ by convention (`H = atan2(-sign(d_U)*u_E, -sign(d_U)*u_N) mod 2*pi`).

### 2.4 Revit `View3D` Perspective Frustum & FOV (`CameraInfo` vs. `CropBox`)

#### Reading FOV from an Existing Revit Perspective `View3D`

`View3D.CropBox` getter/setter transforms are confusingly documented in Revit (`RevitAPI.xml` states *"The X direction of the box is right on screen; Y is up; and Z is towards the user"*, while some community snippets misread `CropBox.Min`/`Max` coordinates relative to the camera eye). Furthermore, **a perspective `View3D` can have an asymmetric crop region** (panned crop or non-centered `RightOffset`/`UpOffset`) or `CropBoxActive = false` (default uncropped cone).

The **cleanest, exact, primary-source way** to extract Revit's actual projection frustum (`RevitAPI.xml`: `T:Autodesk.Revit.DB.CameraInfo`) is a zero-geometry `CustomExporter` pass:
- Implement `IExportContext` where `OnViewBegin(ViewNode node)` captures `CameraInfo cam = node.GetCameraInfo();` and **immediately returns `RenderNodeAction.Skip`** (or `OnElementBegin` returns `Skip`). Revit skips all elements while populating exact `CameraInfo` fields in milliseconds:
  - `IsPerspective` (`bool`; `since 2016`, fixing the `IsPespective` typo from `2014`)
  - `HorizontalExtent`, `VerticalExtent` (full width & height at `TargetDistance`, in feet)
  - `TargetDistance`, `NearDistance`, `FarDistance` (in feet)
  - `RightOffset`, `UpOffset` (principal-point shift from eye ray at `TargetDistance`, in feet)
- Exact vertical & horizontal FOV and aspect ratio (`RevitAPI.xml` + `tbc_1840`):
  $$\text{fov}_Y = 2 \arctan\!\left(\frac{\text{VerticalExtent}}{2 \cdot \text{TargetDistance}}\right), \qquad \text{fov}_X = 2 \arctan\!\left(\frac{\text{HorizontalExtent}}{2 \cdot \text{TargetDistance}}\right), \qquad \text{aspect} = \frac{\text{HorizontalExtent}}{\text{VerticalExtent}}$$
- **glTF 2.0 `camera.perspective` mapping (§3.10.3.3):** Directly set `yfov = fovY`, `aspectRatio = aspect`, `znear = max(0.01, NearDistance * 0.3048)`, and `zfar = FarDistance * 0.3048`.
- **CesiumJS `PerspectiveFrustum.fov` mapping (`PerspectiveFrustum.js`):** Cesium's `frustum.fov` property is **not always `fovY`**:
  - When viewport `aspectRatio <= 1` (portrait), `frustum.fov == fovY`.
  - When viewport `aspectRatio > 1` (landscape, the common desktop case), `frustum.fov` controls **`fovX`** (`fovy = 2 * atan(tan(frustum.fov / 2) / aspectRatio)`). Therefore, when matching a CesiumJS viewer window of aspect $a_{\text{cesium}}$, set:
    $$\text{Cesium } \texttt{frustum.fov} = \begin{cases} 2 \arctan\!\big(a_{\text{cesium}} \tan(\text{fov}_Y / 2)\big) & a_{\text{cesium}} > 1 \\ \text{fov}_Y & a_{\text{cesium}} \le 1 \end{cases}$$
    *(Verified directly against `PerspectiveFrustum.js` and `viewer_3dtiles.html`.)*
- **Asymmetric offset caveat:** If `abs(RightOffset) > eps` or `abs(UpOffset) > eps` (user dragged one edge of a Revit perspective crop region), a centered `PerspectiveFrustum` cannot represent the shift unless Cesium's `frustum.xOffset` / `frustum.yOffset` are populated (or glTF/standard viewers re-center on `ForwardDirection` and warn on asymmetry).
- **APS sample bug warning:** Autodesk's `yiskang/aps-viewer-revit-camera-sync` (`CameraInfoExportContext.cs` lines 175–185) erroneously overwrote perspective `EyePosition` with a `UIView.GetZoomCorners()` midpoint + `orthoHeight` calculation and passed `HorizontalExtent` into a vertical-FOV field. **Do not replicate that pattern** — trust `View3D.GetOrientation()` for `EyePosition` and `VerticalExtent` for `fovY`.

#### Writing Pose & FOV into a Revit Perspective `View3D`

1. **Orthonormalize `ViewOrientation3D`:** `ViewOrientation3D(eyePosition, upDirection, forwardDirection)` throws `ArgumentsInconsistentException` if `upDirection` and `forwardDirection` are not perpendicular within Revit's internal tolerance, and `ArgumentException` / `ArgumentOutOfRangeException` on near-zero vectors (`RevitAPI.xml`). Always convert `(direction_ENU, up_ENU)` to Revit axes, normalize, compute `right = forward.CrossProduct(up).Normalize()`, and recompute `up = right.CrossProduct(forward).Normalize()` before constructing `ViewOrientation3D`.
2. **Set symmetric FOV via `View3D.CropBox` (Verified in `Rhino.Inside.Revit` `ViewportInfoConverter.cs` & `CropRegion.cs`):**
   - For a symmetric perspective frustum with target vertical FOV $\text{fov}_Y$ and aspect ratio $a$ (so $\tan(\text{fov}_X / 2) = a \tan(\text{fov}_Y / 2)$):
     - Let $n = \text{near} > 0$ (Revit's default perspective front clip distance is **$n = 0.1\text{ ft}$**, or read current `-existingCrop.Max.Z` if positive and nonzero) and $f = \text{far} > n$ (preserve existing `-existingCrop.Min.Z` when valid, else a safe far clip such as $10\,000\text{ ft}$).
     - Half-extents on the near clip plane ($z = -n$):
       $$h_x = n \tan\!\left(\frac{\text{fov}_X}{2}\right), \qquad h_y = n \tan\!\left(\frac{\text{fov}_Y}{2}\right)$$
     - Construct a new `BoundingBoxXYZ` and assign `view3d.CropBox = box;` (alongside `view3d.CropBoxActive = true;`):
       ```csharp
       var crop = new BoundingBoxXYZ
       {
           Min = new XYZ(-hx, -hy, -farFt),
           Max = new XYZ(+hx, +hy, -nearFt)
       };
       view3d.CropBox = crop;
       ```
     - **Why `Min.Z = -far` and `Max.Z = -near`:** In Revit's view-local `CropBox` coordinate system (`+X` right, `+Y` up, `+Z` toward user behind the eye), the forward look direction is `-Z`. The front clip plane lies at $z = -\text{near}$ (`Max.Z`) and the back clip plane lies at $z = -\text{far}$ (`Min.Z`). Note that **assigning `crop.Transform` has no effect on `View3D.CropBox`** (`Revit` derives the crop box transform directly from `ViewOrientation3D`; `Rhino.Inside.Revit` `ViewportInfoConverter.cs`).
     - When *reading* an existing perspective `View3D.CropBox` rather than *setting* it, `RevitAPI.xml` (`P:Autodesk.Revit.DB.View.CropBox`) defines its local axes as `+X` right, `+Y` up, and `+Z` toward the user, with `Min`/`Max` spanning the cropped view frustum. Using `CustomExporter` / `CameraInfo` on read avoids ambiguity across clip states and directly supplies `fovY`, `fovX`, `RightOffset`, and `UpOffset`.

---

## 3. Revit `View3D` & `ExternalEvent` Operational Constraints

### 3.1 Orientation, Locking & `{3D}` Default View

- **Temporary vs. Saved Orientation:** `view3d.SetOrientation(orientation)` sets a *temporary* orientation (no transaction is strictly required for temporary viewing when unlocked, and closing/reopening the document discards it). Calling `view3d.SaveOrientation()` inside an open `Transaction` persists the orientation (`RevitAPI.xml`).
- **Locked views (`IsLocked`):** `view3d.SetOrientation(...)` throws `InvalidOperationException` (*"View is locked and cannot be reoriented"*) if `view3d.IsLocked == true`. Check `IsLocked` and either create a dedicated named camera view or call `view3d.Unlock()` first. Calling `view3d.SaveOrientationAndLock()` locks and saves orientation in a single call, throwing `InvalidOperationException` if the view is a view template or `!CanSaveOrientation()` (`RevitAPI.xml`); a locked view must be unlocked via `view3d.Unlock()` before any subsequent `SetOrientation(...)`.
- **Default `{3D}` constraint (`CanSaveOrientation()`):** `RevitAPI.xml` explicitly warns: *"The saved orientation of the default 3D view cannot be overwritten. To convert the default 3D view into a normal 3D view, rename the default 3D view."* Both `SaveOrientation()` and `SaveOrientationAndLock()` throw `InvalidOperationException` on `{3D}` (`CanSaveOrientation() == false`). Prefer creating/updating a dedicated named perspective `View3D` via `View3D.CreatePerspective(doc, threeDViewFamilyTypeId)` (checking `ViewFamily.ThreeDimensional`).
- **Orthographic $\to$ Perspective toggling:** `view3d.ToggleToPerspective()` (`since 2015 Subscription Update`) throws `InvalidOperationException` unless `view3d.CanToggleBetweenPerspectiveAndIsometric()` returns `true` (fails if any view-specific elements exist in the view). Creating a fresh perspective view directly via `View3D.CreatePerspective` avoids this failure mode.

### 3.2 `SectionBox` in Perspective `View3D`

- **API Support:** `View3D.SetSectionBox(BoundingBoxXYZ)` and `IsSectionBoxActive` work in **both** orthographic and perspective `View3D` (`RevitAPI.xml` only throws `ArgumentException` for empty boxes and `InvalidOperationException` on view templates). Moreover, `CustomExporter` automatically clips geometry to the active `SectionBox`.
- **Codebase note:** Synthetic's [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs) currently omits `IsSectionBoxActive` / `SectionBox` extraction when `view3d.IsPerspective == true` due to `RevitDOM` translation policy ([ThreeDSettingsModel.cs](../../src/RevitDOM/Core/Models/ThreeDSettingsModel.cs)). Camera-sync and export code must **not** assume perspective views lack section boxes; inspect `view3d.IsSectionBoxActive` directly via the Revit API.

### 3.3 `CropBox` vs. `ScalePerspectiveCropBox` vs. `UIView.ZoomAndCenterRectangle`

| Operation | Mutates Optical FOV? | Mutates `CropBox`? | Version Availability | Sheet / UI Effect & Limitations |
| :--- | :--- | :--- | :--- | :--- |
| **`View3D.CropBox = box`** | **Yes** (primary FOV setter) | **Yes** | `2013`–`2027` | Resizes angular crop window; requires active `CropBoxActive = true` |
| **`View3D.ScalePerspectiveCropBox(m)`** | **No** (preserves FOV) | Yes (proportional + sheet scale) | **`2024.1+` only** | Scales printed size & scale on sheet like orthographic scale (`RevitAPI.xml`); unavailable in Revit `2023` |
| **`UIView.ZoomAndCenterRectangle(c1, c2)`** | **No** | No | `2013`–`2027` | Only pans/zooms the already-rendered 2D viewport window (`GetOpenUIViews()`); fails if view is not open and can no-op before Revit finishes initial view paint |

**Takeaway:** Do **not** use `UIView.ZoomAndCenterRectangle` to set perspective camera framing or FOV. Use `View3D.CropBox` inside a `Transaction` for angular FOV and `SetOrientation` + `SaveOrientation` for pose.

### 3.4 Active View Switching & `ExternalEvent` Execution Order

Inside a modeless WPF surface dispatched via [CoalescedExternalEventDispatcher.cs](../../src/Platform/UI/Addin/CoalescedExternalEventDispatcher.cs) (`IExternalEventHandler.Execute(UIApplication uiapp)`):

- **Critical Ordering Constraint (`doc.IsModifiable`):** Both `UIDocument.ActiveView = targetView` (`since 2012`) and `UIDocument.RequestViewChange(targetView)` (`since 2015`) **throw `InvalidOperationException` if there is an active `Transaction` (`doc.IsModifiable == true`)**, if the document is read-only, or during `ViewActivating` / `ViewActivated` / pre-action events (`RevitAPIUI.xml`).
- **`RequestViewChange` vs. `ActiveView = ...`:** `UIDocument.RequestViewChange(view)` posts an asynchronous view-switch message processed as soon as `ExternalEvent.Execute` returns control to Revit (`RevitAPIUI.xml`: *"permitted to change the active view from the Idling event or an ExternalEvent callback"*), preventing synchronous mid-callback UI redraw contention. Both require closing/committing the `Transaction` first:

```csharp
// Inside IExternalEventHandler.Execute(UIApplication uiapp):
var uidoc = uiapp.ActiveUIDocument;
var doc = uidoc.Document;

View3D targetView;
using (var tx = new Transaction(doc, "Sync Camera to Perspective View"))
{
    tx.Start();
    targetView = FindOrCreatePerspectiveView(doc, cameraViewName); // never overwrite {3D}
    if (targetView.IsLocked)
        targetView.Unlock();

    targetView.SetOrientation(orthonormalOrientation); // EyePosition, Up, Forward
    targetView.CropBoxActive = true;
    targetView.CropBox = BuildSymmetricPerspectiveCropBox(fovY, aspect, nearFt: 0.1, farFt: 10000.0);
    if (targetView.CanSaveOrientation())
        targetView.SaveOrientation();
    tx.Commit();
}

// MUST run AFTER tx.Commit() when doc.IsModifiable == false:
uidoc.RequestViewChange(targetView);
```

---

## Primary Source Citations

| Source | Verified Scope & Key Details |
| :--- | :--- |
| `RevitAPI.xml` / `RevitAPI.dll` (`2023.0.0`–`2027.2.0`) | `CustomExporter`, `IExportContext`, `IPhotoRenderContext`, `IModelExportContext`, `IModelExportContextWithSolid`, `ViewNode`, `CameraInfo`, `MaterialNode` (incl. `GetColorWithTransparency` non-public verification), `PolymeshTopology`, `SymbolGeometryId`, `View.CropBox`, `View3D`, `ViewOrientation3D` |
| `RevitAPIUI.xml` (`2023.0.0`–`2027.2.0`) | `UIDocument.ActiveView`, `UIDocument.RequestViewChange`, `UIView.ZoomAndCenterRectangle`, `UIView.GetZoomCorners` |
| [Khronos glTF 2.0.1 Spec](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html) | §3.4 Coordinate System & Units, §3.5.3 Transformations, §3.6.2.5 Accessor bounds, §3.7.4 Instantiation & winding determinant rule, §3.8.3 Image `(0,0)` upper-left origin, §3.9.2–§3.9.4 PBR linear `baseColorFactor` vs sRGB `baseColorTexture` & `alphaMode`, §3.10.2–§3.10.3 Camera `-Z` look & `yfov`, §4.4 GLB header & chunk padding, §5.25 `node.matrix` |
| [OGC / Cesium 3D Tiles Spec](https://github.com/CesiumGS/3d-tiles/blob/main/specification/README.adoc) | `#core-y-up-to-z-up` (`M_y_to_z` matrix between glTF Y-up and 3D Tiles Z-up meters) |
| [CesiumJS](https://github.com/CesiumGS/cesium) | `Camera.js` (`setView3D`, `getHeading`, `getPitch`, `getRoll`), `FixedFrameTransforms.js` (`eastNorthUpToFixedFrame`), `PerspectiveFrustum.js` (`fov` vs `fovy` aspect switching) |
| [McNeel Rhino.Inside.Revit](https://github.com/mcneel/rhino.inside-revit) | `ViewportInfoConverter.cs`, `CropRegion.cs`, `ViewFrame.cs` (`View3D.CropBox` near-plane projection & `Transform` ignore behavior) |
| [Autodesk APS Viewer Revit Camera Sync](https://github.com/yiskang/aps-viewer-revit-camera-sync) | `CameraInfoExportContext.cs` & `ViewStateRestoringEventHandler.cs` (reference pattern + identified `UIView.GetZoomCorners` perspective eye bug) |
| Repo Context | [SharedCoordinatesMath.cs](../../src/Features/SharedCoordinates/Core/Models/SharedCoordinatesMath.cs), [ViewTranslator.cs](../../src/RevitDOM/Addin/Translation/ViewTranslator.cs), [CoalescedExternalEventDispatcher.cs](../../src/Platform/UI/Addin/CoalescedExternalEventDispatcher.cs), [Synthetic.Core.csproj](../../src/Synthetic.Core/Synthetic.Core.csproj) |
