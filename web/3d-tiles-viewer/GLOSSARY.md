# 3D Tiles Viewer Glossary

**v1 IPC Contract**: The locked JSON Schema message envelope (`{ schemaVersion: 1, type, requestId?, payload }`) in `contracts/3d-tiles-viewer-v1.schema.json` governing all `host -> viewer` and `viewer -> host` communication.

**ENU Frame**: Local East-North-Up tangent coordinate frame anchored at the project's `GeolocationAnchor` (`latDeg`, `lonDeg`, `ellipsoidHeightMeters`).

**Internal-to-ENU Yaw (`internalToEnuYawRad`)**: Rotation angle (radians) mapping Revit's `InternalOrigin` X-axis into the local ENU frame.

**Monotonic Revision**: Strictly increasing integer `revision` on `loadModel` messages; stale or duplicate revisions (`<= activeRevision`) are rejected without replacing the current glTF model.

**Plan View**: Top-down camera orientation with pitch clamped to `-89.5°` (never `-90°`) to avoid ENU gimbal lock while preserving target and range.

**Reset North**: Camera orientation reset setting ENU heading to `0` (True North) while preserving target, pitch, and range.

**Browser Mock Host (`dev:mock`)**: Standalone Vite dev harness that simulates the WebView2 C# host (`init`, `loadModel`, `flyToModel`, `setPlanView`, `resetNorth`) in a standard browser.

**`updatePlacement`**: `host -> viewer` IPC message in the **v1 IPC Contract** that updates the glTF model matrix, **ENU Frame** origin, and optional **Lot Boundary** polygons in place without re-exporting `.glb` geometry.

**`setLotBoundaries`**: `host -> viewer` IPC message in the **v1 IPC Contract** carrying the global `enabled` flag and 2D ENU parcel polygons applied to the tileset's **`ClippingPolygonCollection`**.

**Interaction Mode**: Mutually exclusive pointer mode (`navigate`, `moveModel`, `pickStreetGrade`, or `drawLotBoundary`) synchronized between host and viewer via `setInteractionMode` and `interactionModeChanged`, with `Escape` canceling active tool modes back to `navigate`.

**`ClippingPolygonCollection`**: CesiumJS `Cesium3DTileset.clippingPolygons` collection (`inverse: false`) built from active **Lot Boundary** polygons to excise full vertical columns of 3D Tiles geometry across the parcel footprint.
