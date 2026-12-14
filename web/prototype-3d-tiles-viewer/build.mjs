import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const outDir = path.resolve(__dirname, '../../output/Synthetic/Payload/Shared/3DTilesViewer');
const cesiumSrc = path.resolve(__dirname, 'node_modules/cesium/Build/Cesium');
const cesiumDst = path.join(outDir, 'Cesium');

fs.mkdirSync(outDir, { recursive: true });
fs.copyFileSync(path.join(__dirname, 'index.html'), path.join(outDir, 'index.html'));
fs.copyFileSync(path.join(__dirname, 'app.js'), path.join(outDir, 'app.js'));
fs.cpSync(cesiumSrc, cesiumDst, { recursive: true, force: true });

console.log(`Staged prototype 3D Tiles viewer to ${outDir}`);
