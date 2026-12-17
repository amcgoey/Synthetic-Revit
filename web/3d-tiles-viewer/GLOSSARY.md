# 3D Tiles Viewer Glossary

**v1 IPC Contract**: The locked JSON Schema message envelope (`{ schemaVersion: 1, type, requestId?, payload }`) in `contracts/3d-tiles-viewer-v1.schema.json` governing all `host -> viewer` and `viewer -> host` communication.

**ENU Frame**: Local East-North-Up tangent coordinate frame anchored at the project's `GeolocationAnchor` (`latDeg`, `lonDeg`, `ellipsoidHeightMeters`).

**Internal-to-ENU Yaw (`internalToEnuYawRad`)**: Rotation angle (radians) mapping Revit's `InternalOrigin` X-axis into the local ENU frame.

**Monotonic Revision**: Strictly increasing integer `revision` on `loadModel` messages; stale or duplicate revisions (`<= activeRevision`) are rejected without replacing the current glTF model.

**Plan View**: Top-down camera orientation with pitch clamped to `-89.5°` (never `-90°`) to avoid ENU gimbal lock while preserving target and range; in **Two-Point Perspective**, preserves the level horizon (`pitch = 0°`).

**Reset North**: Camera orientation reset setting ENU heading to `0` (True North) while preserving target, pitch (`0°` in **Two-Point Perspective**), and range.

**Browser Mock Host (`dev:mock`)**: Standalone Vite dev harness that simulates the WebView2 C# host (`init`, `loadModel`, `flyToModel`, `setPlanView`, `resetNorth`) in a standard browser.

**`updatePlacement`**: `host -> viewer` IPC message in the **v1 IPC Contract** that updates the glTF model matrix, **ENU Frame** origin, and optional **Lot Boundary** polygons in place without re-exporting `.glb` geometry.

**`setLotBoundaries`**: `host -> viewer` IPC message in the **v1 IPC Contract** carrying the global `enabled` flag and 2D ENU parcel polygons applied to the tileset's **`ClippingPolygonCollection`**.

**Interaction Mode**: Mutually exclusive pointer mode (`navigate`, `moveModel`, `pickStreetGrade`, or `drawLotBoundary`) synchronized between host and viewer via `setInteractionMode` and `interactionModeChanged`, with `Escape` canceling active tool modes back to `navigate`.

**`ClippingPolygonCollection`**: CesiumJS `Cesium3DTileset.clippingPolygons` collection (`inverse: false`) built from active **Lot Boundary** polygons to excise full vertical columns of 3D Tiles geometry across the parcel footprint.

**`setCamera`**: `host -> viewer` IPC message in the **v1 IPC Contract** applying an **ENU Frame** camera `pose` (`positionEnu`, `forwardEnu`, `upEnu`), `hfovDeg`/`vfovDeg` + `fovMode` (`hfov` | `vfov`), `projection` (`threePoint` | `twoPoint` | `orthographic`), `verticalShiftRad`, `orthoWidthMeters`, optional `preservePosition` (updates frustum/projection without moving the eye), and optional `isProjectionOverride` for **`#hudControls`**; buffered before `init` and suppresses initial `loadModel` `flyToModel()`.

**`requestCameraState`**: `host -> viewer` IPC message in the **v1 IPC Contract** requiring a top-level `requestId` and empty `{}` payload to request an immediate **`cameraState`** snapshot echoing that `requestId`.

**`cameraState`**: `viewer -> host` IPC response in the **v1 IPC Contract** echoing the top-level `requestId` from **`requestCameraState`** with the current **ENU Frame** `pose`, resolved `hfovDeg`/`vfovDeg`, active `projection`, `verticalShiftRad`, and `orthoWidthMeters`.

**`cameraChanged`**: Debounced (`150 ms`) `viewer -> host` IPC notification in the **v1 IPC Contract** carrying **ENU Frame** `pose`, `verticalShiftRad`, and `orthoWidthMeters`, emitted exclusively from user navigation input (suppressed on programmatic `setCamera`, `setEnuOrigin`, `flyToModel`, `setPlanView`, and `resetNorth` updates).

**`setSun`**: `host -> viewer` IPC message in the **v1 IPC Contract** (`isoUtc`, `sourceLabel`, `isOverride`) setting `viewer.clock.currentTime` via `Cesium.JulianDate.fromIso8601(isoUtc)` with `shouldAnimate = false` and updating the **`#hudControls`** Sun status pill (buffered before `init`).

**`ShiftPerspectiveFrustum`**: Custom `Cesium.PerspectiveFrustum` subclass (`src/camera/shiftPerspectiveFrustum.ts`) preserving `verticalShiftRad` (clamped `[-π/4, +π/4]`) across `Scene.executeCommands` per-depth-bin `clone()` calls and recomputing `yOffset = near * Math.tan(verticalShiftRad)` before projection-matrix and culling updates.

**Two-Point Perspective**: Projection mode (`twoPoint`) locking camera pitch to `0°` across orbit, look, pan, **Reset North**, **Plan View**, and `setEnuOrigin` so vertical edges remain strictly parallel, while mapping vertical right-drag look input to **`ShiftPerspectiveFrustum`** `verticalShiftRad` (`[-45°, +45°]`).

**`#hudControls`**: Top-right HTML DOM container in `index.html` positioned outside the WebGL `<canvas>` that hosts the read-only Projection (`#projectionPill`) and Sun (`#sunPill`) status pills alongside the `Plan View` and `Reset North` buttons, avoiding Win32 `HwndHost` airspace clipping over `WebView2` and staying excluded from offscreen canvas captures.

**Safe Frame**: Optional edge-to-edge HTML DOM overlay (`#safeFrameOverlay`, `z-index: 20`) drawing darkened letterbox or pillarbox bars, an accent border, and a compact `{W}×{H}` badge to preview exact WYSIWYG export boundaries while staying excluded from WebGL `<canvas>` captures.

**`setSafeFrame`**: `host -> viewer` IPC message in the **v1 IPC Contract** toggling the **Safe Frame** overlay (`enabled`, `targetWidthPx`, `targetHeightPx`, `preset`), replayed after `ProcessFailed` reloads when active.

**`captureImage`**: `host -> viewer` IPC message in the **v1 IPC Contract** requiring a top-level `requestId` (`widthPx`, `heightPx`, `useViewportSize`, `timeoutMs`) to trigger a veiled offscreen PNG capture on the single active `Cesium.Viewer` and return **`captureResult`** (or `error` `CAPTURE_FAILED`) echoing that `requestId`.

**`captureResult`**: `viewer -> host` IPC response in the **v1 IPC Contract** echoing the top-level `requestId` from **`captureImage`** with Base64 PNG bytes (`pngBase64`), actual rendered `widthPx`/`heightPx`, `tilesTimedOut`, `tilesDegraded`, `attributionText`, and optional `warningMessage` (omitted when absent).
