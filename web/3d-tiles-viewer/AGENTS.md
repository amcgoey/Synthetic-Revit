# 3D Tiles Viewer Web App — Agent Rules

This directory (`web/3d-tiles-viewer/`) is a **self-contained** TypeScript/CesiumJS frontend designed for future `git subtree split` extraction into `Synthetic-3DTiles-Viewer`.

## Isolation Rules
- **Zero parent-repo imports:** Never use relative imports (`../..`) reaching outside `web/3d-tiles-viewer/`.
- **Contract-first IPC:** All messages between the Revit/WebView2 host and this viewer MUST conform to [contracts/3d-tiles-viewer-v1.schema.json](contracts/3d-tiles-viewer-v1.schema.json) (`{ schemaVersion: 1, type, requestId?, payload }`).
- **Unbundled Cesium assets:** Keep CesiumJS static `Workers/`, `Assets/`, `Widgets/`, and `ThirdParty/` unbundled under `CESIUM_BASE_URL` (`./Cesium/`).
- **No secret persistence:** Never log, store in `localStorage`/`sessionStorage`, or echo back the Google Maps `apiKey` in `log` or `error` messages.

## Verification Commands
- `npm run typecheck` — `tsc --noEmit`
- `npm test` — Vitest unit & Ajv contract fixture tests
- `npm run build` — Production bundle into `dist/` (with unbundled `./Cesium/`)
- `npm run dev:mock` — Local browser mock host for interactive testing without Revit
