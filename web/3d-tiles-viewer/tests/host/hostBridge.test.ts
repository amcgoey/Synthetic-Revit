import { afterEach, describe, expect, it, vi } from 'vitest';
import { createBrowserHostTransport, HostBridge, type HostTransport } from '../../src/host/hostBridge';
import type { HostMessage, ViewerMessage } from '../../src/contracts/ipc';

function createFakeTransport(): {
  transport: HostTransport;
  sent: ViewerMessage[];
  emitIncoming: (raw: unknown) => void;
} {
  const sent: ViewerMessage[] = [];
  let listener: ((raw: unknown) => void) | null = null;

  const transport: HostTransport = {
    postMessage(msg: ViewerMessage) {
      sent.push(msg);
    },
    subscribe(cb: (raw: unknown) => void) {
      listener = cb;
      return () => {
        listener = null;
      };
    }
  };

  return {
    transport,
    sent,
    emitIncoming(raw: unknown) {
      listener?.(raw);
    }
  };
}

describe('HostBridge', () => {
  it('posts schema-valid ready, initialized, tilesStatus, error, and log messages', () => {
    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);

    bridge.sendReady();
    bridge.sendInitialized('1.148.1');
    bridge.sendTilesStatus('loaded');
    bridge.sendError('TILE_FAIL', '403 Forbidden', 'req-1');
    bridge.sendLog('info', 'Viewer ready');
    bridge.sendInteractionModeChanged('moveModel');
    bridge.sendModelMoved(4.5, -2.0, true);
    bridge.sendStreetGradePicked(-18.75);
    bridge.sendLotBoundaryDrawn([
      { east: 0, north: 0 },
      { east: 10, north: 0 },
      { east: 10, north: 10 }
    ]);
    bridge.sendCameraChanged({
      pose: {
        positionEnu: { east: 1, north: 2, up: 3 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      verticalShiftRad: 0.1,
      orthoWidthMeters: 50
    });

    expect(fake.sent).toHaveLength(10);
    expect(fake.sent[0]).toEqual({ schemaVersion: 1, type: 'ready', payload: {} });
    expect(fake.sent[1]).toEqual({ schemaVersion: 1, type: 'initialized', payload: { cesiumVersion: '1.148.1' } });
    expect(fake.sent[2]).toEqual({ schemaVersion: 1, type: 'tilesStatus', payload: { status: 'loaded' } });
    expect(fake.sent[3]).toEqual({
      schemaVersion: 1,
      type: 'error',
      requestId: 'req-1',
      payload: { code: 'TILE_FAIL', message: '403 Forbidden' }
    });
    expect(fake.sent[4]).toEqual({ schemaVersion: 1, type: 'log', payload: { level: 'info', message: 'Viewer ready' } });
    expect(fake.sent[5]).toEqual({
      schemaVersion: 1,
      type: 'interactionModeChanged',
      payload: { mode: 'moveModel' }
    });
    expect(fake.sent[6]).toEqual({
      schemaVersion: 1,
      type: 'modelMoved',
      payload: { deltaEastMeters: 4.5, deltaNorthMeters: -2.0, final: true }
    });
    expect(fake.sent[7]).toEqual({
      schemaVersion: 1,
      type: 'streetGradePicked',
      payload: { wgs84EllipsoidHeightMeters: -18.75 }
    });
    expect(fake.sent[8]).toEqual({
      schemaVersion: 1,
      type: 'lotBoundaryDrawn',
      payload: {
        verticesEnu: [
          { east: 0, north: 0 },
          { east: 10, north: 0 },
          { east: 10, north: 10 }
        ]
      }
    });
    expect(fake.sent[9]).toEqual({
      schemaVersion: 1,
      type: 'cameraChanged',
      payload: {
        pose: {
          positionEnu: { east: 1, north: 2, up: 3 },
          forwardEnu: { east: 0, north: 1, up: 0 },
          upEnu: { east: 0, north: 0, up: 1 }
        },
        verticalShiftRad: 0.1,
        orthoWidthMeters: 50
      }
    });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('filters echoed outbound cameraChanged messages in browser transport with zero echo errors', () => {
    const messageListeners: Array<(event: MessageEvent) => void> = [];
    const posted: unknown[] = [];

    const mockWindow: Record<string, unknown> = {
      postMessage: vi.fn((message: unknown) => {
        posted.push(message);
        // Simulate same-window echo back into window message listeners
        for (const listener of [...messageListeners]) {
          listener({ data: message } as MessageEvent);
        }
      }),
      addEventListener: vi.fn((type: string, listener: (event: MessageEvent) => void) => {
        if (type === 'message') {
          messageListeners.push(listener);
        }
      }),
      removeEventListener: vi.fn((type: string, listener: (event: MessageEvent) => void) => {
        if (type === 'message') {
          const idx = messageListeners.indexOf(listener);
          if (idx >= 0) messageListeners.splice(idx, 1);
        }
      })
    };
    mockWindow.parent = mockWindow;
    vi.stubGlobal('window', mockWindow);

    const transport = createBrowserHostTransport();
    const bridge = new HostBridge(transport);
    const received: HostMessage[] = [];
    bridge.onMessage((msg) => received.push(msg));

    bridge.sendCameraChanged({
      pose: {
        positionEnu: { east: 10, north: 20, up: 5 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      verticalShiftRad: 0,
      orthoWidthMeters: 50
    });

    bridge.sendCameraState(
      {
        pose: {
          positionEnu: { east: 10, north: 20, up: 5 },
          forwardEnu: { east: 0, north: 1, up: 0 },
          upEnu: { east: 0, north: 0, up: 1 }
        },
        hfovDeg: 70,
        vfovDeg: 43.6,
        projection: 'threePoint',
        verticalShiftRad: 0,
        orthoWidthMeters: 50
      },
      'req-echo-cam-state'
    );

    bridge.sendCaptureResult(
      {
        pngBase64: 'iVBORw0KGgo=',
        widthPx: 1920,
        heightPx: 1080,
        tilesTimedOut: false,
        tilesDegraded: false,
        attributionText: 'Map data © Google'
      },
      'req-echo-capture'
    );

    expect(received).toHaveLength(0);
    expect(posted).toHaveLength(3);
    expect((posted[0] as ViewerMessage).type).toBe('cameraChanged');
    expect((posted[1] as ViewerMessage).type).toBe('cameraState');
    expect((posted[1] as ViewerMessage).requestId).toBe('req-echo-cam-state');
    expect((posted[2] as ViewerMessage).type).toBe('captureResult');
    expect((posted[2] as ViewerMessage).requestId).toBe('req-echo-capture');
    expect(posted.some((m) => (m as ViewerMessage).type === 'error')).toBe(false);

    bridge.dispose();
  });

  it('dispatches valid host messages and reports INVALID_MESSAGE on malformed input', () => {
    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const received: HostMessage[] = [];
    const unsubscribe = bridge.onMessage((msg) => received.push(msg));

    fake.emitIncoming({ schemaVersion: 1, type: 'flyToModel', requestId: 'req-fly', payload: {} });
    fake.emitIncoming({ schemaVersion: 99, type: 'flyToModel', payload: {} });

    expect(received).toHaveLength(1);
    expect(received[0].type).toBe('flyToModel');
    expect(received[0].requestId).toBe('req-fly');
    expect(fake.sent).toHaveLength(1);
    expect(fake.sent[0].type).toBe('error');
    if (fake.sent[0].type === 'error') {
      expect(fake.sent[0].payload.code).toBe('INVALID_MESSAGE');
    }

    unsubscribe();
    const spy = vi.fn();
    bridge.onMessage(spy);
    fake.emitIncoming({ schemaVersion: 1, type: 'setPlanView', payload: {} });
    expect(spy).toHaveBeenCalledTimes(1);
  });
});
