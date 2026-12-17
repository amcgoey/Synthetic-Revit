import { describe, expect, it, vi } from 'vitest';
import { HostBridge, type HostTransport } from '../../src/host/hostBridge';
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

    expect(fake.sent).toHaveLength(9);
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
