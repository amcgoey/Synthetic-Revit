import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { defineConfig, type Plugin } from 'vite';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const cesiumBuildDir = path.resolve(__dirname, 'node_modules/cesium/Build/Cesium');

function unbundledCesiumPlugin(): Plugin {
  const mimeTypes: Record<string, string> = {
    '.js': 'application/javascript; charset=utf-8',
    '.css': 'text/css; charset=utf-8',
    '.json': 'application/json; charset=utf-8',
    '.wasm': 'application/wasm',
    '.svg': 'image/svg+xml',
    '.png': 'image/png',
    '.gif': 'image/gif',
    '.woff': 'font/woff',
    '.woff2': 'font/woff2'
  };

  return {
    name: 'unbundled-cesium',
    configureServer(server) {
      server.middlewares.use('/Cesium', (req, res, next) => {
        const reqPath = (req.url ?? '/').split('?')[0];
        const safeRel = path.normalize(reqPath).replace(/^(\.\.[/\\])+/, '');
        const filePath = path.join(cesiumBuildDir, safeRel);
        if (!filePath.startsWith(cesiumBuildDir) || !fs.existsSync(filePath) || fs.statSync(filePath).isDirectory()) {
          next();
          return;
        }
        const ext = path.extname(filePath).toLowerCase();
        res.setHeader('Content-Type', mimeTypes[ext] ?? 'application/octet-stream');
        fs.createReadStream(filePath).pipe(res);
      });
    },
    writeBundle(options) {
      const outDir = options.dir ? path.resolve(__dirname, options.dir) : path.resolve(__dirname, 'dist');
      const targetDir = path.join(outDir, 'Cesium');
      fs.cpSync(cesiumBuildDir, targetDir, { recursive: true, force: true });
    }
  };
}

export default defineConfig({
  base: './',
  plugins: [unbundledCesiumPlugin()],
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    rollupOptions: {
      input: {
        main: path.resolve(__dirname, 'index.html')
      }
    }
  },
  test: {
    environment: 'node',
    include: ['tests/**/*.test.ts']
  }
});
