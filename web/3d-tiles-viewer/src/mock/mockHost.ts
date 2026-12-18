import { IPC_SCHEMA_VERSION, type HostMessage } from '../contracts/ipc';

const frame = document.getElementById('viewerFrame') as HTMLIFrameElement;
const apiKeyInput = document.getElementById('apiKeyInput') as HTMLInputElement;
const modelUrlInput = document.getElementById('modelUrlInput') as HTMLInputElement;
const logOutput = document.getElementById('logOutput') as HTMLPreElement;
const capturePreview = document.getElementById('capturePreview') as HTMLImageElement | null;

let revision = 0;

function appendLog(prefix: string, data: unknown): void {
  const line = `[${new Date().toISOString()}] ${prefix}: ${JSON.stringify(data)}\n`;
  logOutput.textContent = line + (logOutput.textContent ?? '');
}

function sendToViewer(msg: HostMessage): void {
  frame.contentWindow?.postMessage(msg, '*');
  appendLog('HOST -> VIEWER', msg);
}

window.addEventListener('message', (event) => {
  const data = event.data as { type?: string; payload?: { pngBase64?: string } } | null;
  if (data?.type === 'captureResult' && data.payload?.pngBase64 && capturePreview) {
    capturePreview.src = `data:image/png;base64,${data.payload.pngBase64}`;
    capturePreview.style.display = 'block';
    appendLog('VIEWER -> HOST', { ...data, payload: { ...data.payload, pngBase64: `<${data.payload.pngBase64.length} chars>` } });
    return;
  }
  appendLog('VIEWER -> HOST', event.data);
});

document.getElementById('btnInit')?.addEventListener('click', () => {
  sendToViewer({
    schemaVersion: IPC_SCHEMA_VERSION,
    type: 'init',
    requestId: `mock-init-${Date.now()}`,
    payload: {
      apiKey: apiKeyInput.value.trim() || 'MOCK_KEY',
      cacheBytes: 2800 * 1024 * 1024,
      cacheOverflowBytes: 512 * 1024 * 1024
    }
  });
});

document.getElementById('btnLoadModel')?.addEventListener('click', () => {
  revision += 1;
  sendToViewer({
    schemaVersion: IPC_SCHEMA_VERSION,
    type: 'loadModel',
    requestId: `mock-load-${revision}`,
    payload: {
      revision,
      modelUrl: modelUrlInput.value.trim(),
      placement: {
        origin: {
          latDeg: 42.3600825,
          lonDeg: -71.0588801,
          ellipsoidHeightMeters: -28.4
        },
        internalToEnuYawRad: 0,
        originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
      }
    }
  });
});

document.getElementById('btnFlyToModel')?.addEventListener('click', () => {
  sendToViewer({ schemaVersion: IPC_SCHEMA_VERSION, type: 'flyToModel', payload: {} });
});

document.getElementById('btnMockPlan')?.addEventListener('click', () => {
  sendToViewer({ schemaVersion: IPC_SCHEMA_VERSION, type: 'setPlanView', payload: {} });
});

document.getElementById('btnMockNorth')?.addEventListener('click', () => {
  sendToViewer({ schemaVersion: IPC_SCHEMA_VERSION, type: 'resetNorth', payload: {} });
});

document.getElementById('btnMockMoveMode')?.addEventListener('click', () => {
  sendToViewer({ schemaVersion: IPC_SCHEMA_VERSION, type: 'setInteractionMode', payload: { mode: 'moveModel' } });
});

document.getElementById('btnMockDrawMode')?.addEventListener('click', () => {
  sendToViewer({ schemaVersion: IPC_SCHEMA_VERSION, type: 'setInteractionMode', payload: { mode: 'drawLotBoundary' } });
});

document.getElementById('btnMockPickGradeMode')?.addEventListener('click', () => {
  sendToViewer({ schemaVersion: IPC_SCHEMA_VERSION, type: 'setInteractionMode', payload: { mode: 'pickStreetGrade' } });
});

document.getElementById('btnMockNavigateMode')?.addEventListener('click', () => {
  sendToViewer({ schemaVersion: IPC_SCHEMA_VERSION, type: 'setInteractionMode', payload: { mode: 'navigate' } });
});

document.getElementById('btnMockSetLots')?.addEventListener('click', () => {
  sendToViewer({
    schemaVersion: IPC_SCHEMA_VERSION,
    type: 'setLotBoundaries',
    payload: {
      enabled: true,
      polygons: [
        {
          id: 'mock-lot-1',
          name: 'Mock Parcel',
          enabled: true,
          verticesEnu: [
            { east: -25, north: -25 },
            { east: 25, north: -25 },
            { east: 25, north: 25 },
            { east: -25, north: 25 }
          ]
        }
      ]
    }
  });
});

document.getElementById('btnMockSafeFrame')?.addEventListener('click', () => {
  sendToViewer({
    schemaVersion: IPC_SCHEMA_VERSION,
    type: 'setSafeFrame',
    payload: {
      enabled: true,
      targetWidthPx: 1920,
      targetHeightPx: 1080,
      preset: 'fullHd'
    }
  });
});

document.getElementById('btnMockCaptureViewport')?.addEventListener('click', () => {
  sendToViewer({
    schemaVersion: IPC_SCHEMA_VERSION,
    type: 'captureImage',
    requestId: `mock-cap-vp-${Date.now()}`,
    payload: {
      widthPx: 0,
      heightPx: 0,
      useViewportSize: true,
      timeoutMs: 15000
    }
  });
});

document.getElementById('btnMockCapture1080')?.addEventListener('click', () => {
  sendToViewer({
    schemaVersion: IPC_SCHEMA_VERSION,
    type: 'captureImage',
    requestId: `mock-cap-1080-${Date.now()}`,
    payload: {
      widthPx: 1920,
      heightPx: 1080,
      useViewportSize: false,
      timeoutMs: 15000
    }
  });
});
