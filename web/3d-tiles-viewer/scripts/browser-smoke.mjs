import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const projectRoot = path.resolve(__dirname, '..');
const distDir = path.join(projectRoot, 'dist');
const cesiumBuildDir = path.join(projectRoot, 'node_modules', 'cesium', 'Build', 'Cesium');

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.mjs': 'application/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.json': 'application/json',
  '.wasm': 'application/wasm'
};

function findEdgeExecutable() {
  const candidates = [
    process.env.EDGE_PATH,
    'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe'
  ].filter(Boolean);
  for (const candidate of candidates) {
    if (fs.existsSync(candidate)) {
      return candidate;
    }
  }
  throw new Error('Microsoft Edge executable not found. Set EDGE_PATH to run browser smoke test.');
}

function startStaticServer() {
  return new Promise((resolve, reject) => {
    const server = http.createServer((req, res) => {
      const reqPath = (req.url || '/').split('?')[0];
      const relPath = reqPath === '/' ? '/index.html' : reqPath;
      let filePath = path.join(distDir, relPath);
      if (!fs.existsSync(filePath) && relPath.startsWith('/Cesium/')) {
        filePath = path.join(cesiumBuildDir, relPath.slice('/Cesium/'.length));
      }
      if (!fs.existsSync(filePath) || fs.statSync(filePath).isDirectory()) {
        res.writeHead(404);
        res.end('Not Found');
        return;
      }
      const ext = path.extname(filePath).toLowerCase();
      res.writeHead(200, { 'Content-Type': MIME_TYPES[ext] || 'application/octet-stream' });
      fs.createReadStream(filePath).pipe(res);
    });
    server.on('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const addr = server.address();
      resolve({ server, port: addr.port });
    });
  });
}

async function waitForDevToolsEndpoint(port, timeoutMs = 15000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(`http://127.0.0.1:${port}/json/list`);
      if (res.ok) {
        const targets = await res.json();
        const page = targets.find((t) => t.type === 'page' && t.webSocketDebuggerUrl);
        if (page) return page.webSocketDebuggerUrl;
      }
    } catch {
      // Retry until Edge binds the debugging port.
    }
    await new Promise((r) => setTimeout(r, 150));
  }
  throw new Error(`Timed out waiting for Edge DevTools on port ${port}`);
}

class CdpClient {
  constructor(ws) {
    this.ws = ws;
    this.nextId = 1;
    this.pending = new Map();
    this.eventHandlers = new Map();
    ws.addEventListener('message', (evt) => {
      const msg = JSON.parse(String(evt.data));
      if (msg.id && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(msg.error.message || JSON.stringify(msg.error)));
        else resolve(msg.result);
      } else if (msg.method) {
        for (const fn of this.eventHandlers.get(msg.method) ?? []) {
          fn(msg.params);
        }
      }
    });
  }

  on(method, fn) {
    if (!this.eventHandlers.has(method)) this.eventHandlers.set(method, []);
    this.eventHandlers.get(method).push(fn);
  }

  send(method, params = {}) {
    const id = this.nextId++;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }

  async eval(expression) {
    const res = await this.send('Runtime.evaluate', {
      expression,
      awaitPromise: true,
      returnByValue: true
    });
    if (res.exceptionDetails) {
      throw new Error(`Runtime exception: ${JSON.stringify(res.exceptionDetails)}`);
    }
    return res.result?.value;
  }
}

function dist3(a, b) {
  return Math.hypot(a.east - b.east, a.north - b.north, a.up - b.up);
}

async function run() {
  if (!fs.existsSync(path.join(distDir, 'index.html'))) {
    throw new Error('dist/index.html not found. Run `npm run build` first.');
  }

  const edgeExe = findEdgeExecutable();
  const { server, port } = await startStaticServer();
  const debugPort = 9300 + Math.floor(Math.random() * 500);
  const userDataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'synthetic-viewer-cdp-'));

  const edgeProc = spawn(
    edgeExe,
    [
      '--headless=new',
      '--disable-gpu',
      '--enable-unsafe-swiftshader',
      '--no-first-run',
      '--no-default-browser-check',
      `--remote-debugging-port=${debugPort}`,
      `--user-data-dir=${userDataDir}`,
      '--window-size=1280,800',
      'about:blank'
    ],
    { stdio: 'ignore' }
  );

  try {
    const wsUrl = await waitForDevToolsEndpoint(debugPort);
    const ws = new WebSocket(wsUrl);
    await new Promise((resolve, reject) => {
      ws.addEventListener('open', resolve, { once: true });
      ws.addEventListener('error', reject, { once: true });
    });

    const cdp = new CdpClient(ws);
    const uncaughtErrors = [];
    cdp.on('Runtime.exceptionThrown', (params) => {
      uncaughtErrors.push(params.exceptionDetails?.text || JSON.stringify(params));
    });

    await cdp.send('Page.enable');
    await cdp.send('Runtime.enable');

    // Inject mock WebView2 bridge before viewer boots.
    await cdp.send('Page.addScriptToEvaluateOnNewDocument', {
      source: `
        (() => {
          const listeners = [];
          const posted = [];
          window.__smoke = {
            posted,
            emitHost(msg) {
              for (const fn of listeners) fn({ data: msg });
            }
          };
          window.chrome = window.chrome || {};
          window.chrome.webview = {
            postMessage(msg) { posted.push(typeof msg === 'string' ? JSON.parse(msg) : msg); },
            addEventListener(type, fn) { if (type === 'message') listeners.push(fn); },
            removeEventListener(type, fn) {
              const i = listeners.indexOf(fn);
              if (i >= 0) listeners.splice(i, 1);
            }
          };
        })();
      `
    });

    await cdp.send('Page.navigate', { url: `http://127.0.0.1:${port}/index.html` });

    // Wait for viewer `ready` message
    await cdp.eval(`
      new Promise((resolve, reject) => {
        const start = Date.now();
        const poll = () => {
          if (window.__smoke.posted.some((m) => m.type === 'ready')) return resolve(true);
          if (Date.now() - start > 10000) return reject(new Error('Timed out waiting for ready'));
          setTimeout(poll, 50);
        };
        poll();
      })
    `);

    // Send init + setCamera
    await cdp.eval(`
      window.__smoke.emitHost({
        schemaVersion: 1,
        type: 'init',
        requestId: 'req-init',
        payload: { apiKey: 'test-key', cacheBytes: 67108864, cacheOverflowBytes: 33554432 }
      });
    `);

    await cdp.eval(`
      new Promise((resolve, reject) => {
        const start = Date.now();
        const poll = () => {
          if (window.__smoke.posted.some((m) => m.type === 'initialized')) return resolve(true);
          if (Date.now() - start > 10000) return reject(new Error('Timed out waiting for initialized'));
          setTimeout(poll, 50);
        };
        poll();
      })
    `);

    await cdp.eval(`
      window.__smoke.emitHost({
        schemaVersion: 1,
        type: 'setCamera',
        payload: {
          pose: {
            positionEnu: { east: 0, north: -40, up: 15 },
            forwardEnu: { east: 0, north: 1, up: 0 },
            upEnu: { east: 0, north: 0, up: 1 }
          },
          hfovDeg: 70,
          vfovDeg: 45,
          fovMode: 'hfov',
          projection: 'threePoint',
          verticalShiftRad: 0,
          orthoWidthMeters: 50,
          preservePosition: false
        }
      });
    `);

    let reqCounter = 0;
    async function getCameraState() {
      const reqId = `cam-${++reqCounter}`;
      return await cdp.eval(`
        new Promise((resolve, reject) => {
          window.__smoke.emitHost({ schemaVersion: 1, type: 'requestCameraState', requestId: '${reqId}', payload: {} });
          const start = Date.now();
          const poll = () => {
            const msg = window.__smoke.posted.find((m) => m.type === 'cameraState' && m.requestId === '${reqId}');
            if (msg) return resolve(msg.payload);
            if (Date.now() - start > 3000) return reject(new Error('Timed out waiting for cameraState'));
            setTimeout(poll, 20);
          };
          poll();
        })
      `);
    }

    async function drag(button, buttonsMask, x0, y0, x1, y1) {
      await cdp.send('Input.dispatchMouseEvent', {
        type: 'mousePressed',
        x: x0,
        y: y0,
        button,
        buttons: buttonsMask,
        clickCount: 1
      });
      await cdp.send('Input.dispatchMouseEvent', {
        type: 'mouseMoved',
        x: (x0 + x1) / 2,
        y: (y0 + y1) / 2,
        button,
        buttons: buttonsMask
      });
      await cdp.send('Input.dispatchMouseEvent', {
        type: 'mouseMoved',
        x: x1,
        y: y1,
        button,
        buttons: buttonsMask
      });
      await cdp.send('Input.dispatchMouseEvent', {
        type: 'mouseReleased',
        x: x1,
        y: y1,
        button,
        buttons: 0,
        clickCount: 1
      });
    }

    const cx = 640;
    const cy = 400;

    // 1. LMB drag -> Enscape free-look (rotates forward, keeps position fixed)
    const beforeLmb = await getCameraState();
    await drag('left', 1, cx, cy, cx + 120, cy - 40);
    const afterLmb = await getCameraState();
    const lmbPosDelta = dist3(beforeLmb.pose.positionEnu, afterLmb.pose.positionEnu);
    const lmbFwdDelta = dist3(beforeLmb.pose.forwardEnu, afterLmb.pose.forwardEnu);
    if (lmbPosDelta > 1e-4 || lmbFwdDelta < 0.1) {
      throw new Error(`LMB look failed: posDelta=${lmbPosDelta}, fwdDelta=${lmbFwdDelta}`);
    }

    // 2. RMB drag -> Enscape orbit (rotates forward AND moves position around pivot)
    const beforeRmb = await getCameraState();
    await drag('right', 2, cx, cy, cx + 100, cy - 30);
    const afterRmb = await getCameraState();
    const rmbPosDelta = dist3(beforeRmb.pose.positionEnu, afterRmb.pose.positionEnu);
    const rmbFwdDelta = dist3(beforeRmb.pose.forwardEnu, afterRmb.pose.forwardEnu);
    if (rmbPosDelta < 1.0 || rmbFwdDelta < 0.1) {
      throw new Error(`RMB orbit failed: posDelta=${rmbPosDelta}, fwdDelta=${rmbFwdDelta}`);
    }

    // 3. MMB drag -> Enscape pan (moves position, preserves forward)
    const beforeMmb = await getCameraState();
    await drag('middle', 4, cx, cy, cx + 100, cy + 50);
    const afterMmb = await getCameraState();
    const mmbPosDelta = dist3(beforeMmb.pose.positionEnu, afterMmb.pose.positionEnu);
    const mmbFwdDelta = dist3(beforeMmb.pose.forwardEnu, afterMmb.pose.forwardEnu);
    if (mmbPosDelta < 0.1 || mmbFwdDelta > 1e-4) {
      throw new Error(`MMB pan failed: posDelta=${mmbPosDelta}, fwdDelta=${mmbFwdDelta}`);
    }

    // 4. Mouse wheel -> dolly along view
    const beforeWheel = await getCameraState();
    await cdp.send('Input.dispatchMouseEvent', {
      type: 'mouseWheel',
      x: cx,
      y: cy,
      deltaX: 0,
      deltaY: -120
    });
    const afterWheel = await getCameraState();
    const wheelPosDelta = dist3(beforeWheel.pose.positionEnu, afterWheel.pose.positionEnu);
    if (wheelPosDelta < 0.5) {
      throw new Error(`Wheel dolly failed: posDelta=${wheelPosDelta}`);
    }

    if (uncaughtErrors.length > 0) {
      throw new Error(`Uncaught JS errors: ${uncaughtErrors.join('; ')}`);
    }

    console.log(
      `PASS browser-smoke: LMB look (dPos=${lmbPosDelta.toFixed(4)}, dFwd=${lmbFwdDelta.toFixed(3)}), ` +
        `RMB orbit (dPos=${rmbPosDelta.toFixed(2)}, dFwd=${rmbFwdDelta.toFixed(3)}), ` +
        `MMB pan (dPos=${mmbPosDelta.toFixed(2)}, dFwd=${mmbFwdDelta.toFixed(4)}), ` +
        `Wheel dolly (dPos=${wheelPosDelta.toFixed(2)})`
    );

    ws.close();
  } finally {
    edgeProc.kill();
    await new Promise((r) => setTimeout(r, 300));
    server.close();
    try {
      fs.rmSync(userDataDir, { recursive: true, force: true, maxRetries: 5, retryDelay: 150 });
    } catch {
      // Ignore Windows temp file lock race during Edge shutdown.
    }
  }
}

run().catch((err) => {
  console.error('FAIL browser-smoke:', err);
  process.exit(1);
});
