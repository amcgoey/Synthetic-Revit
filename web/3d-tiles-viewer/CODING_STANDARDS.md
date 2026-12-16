# 3D Tiles Viewer Coding Standards

1. **Strict TypeScript:** Compile with `"strict": true`, `"noUnusedLocals": true`, `"noUnusedParameters": true`. Avoid `any`; narrow unknown inputs (e.g., `postMessage` payloads) at the IPC boundary.
2. **Pure Math & State Seams:** Keep ENU camera math, pitch clamping (`-89.5°`), heading reset, and monotonic `revision` tracking in pure, DOM-free modules under `src/camera/` and `src/viewer/` so Vitest tests run headlessly without WebGL.
3. **CesiumJS Public APIs Only:** Configure `globe: false`, `highDynamicRange: true`, `Tonemapper.PBR_NEUTRAL`, `msaaSamples: 4`, and `Model.fromGltfAsync(..., { upAxis: Axis.Y, forwardAxis: Axis.X })`.
4. **Resource Lifecycle:** Always call `model.destroy()` when replacing an active glTF model, and never destroy or recreate the single-session `Cesium3DTileset` during `loadModel` refreshes.
5. **Attribution Compliance:** Always display the bundled `16dp–19dp` Google Maps logo alongside the `tileset.asset.copyright` / `CreditDisplay` bar inside the viewport.
