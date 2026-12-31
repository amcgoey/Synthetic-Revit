import * as RealCesium from 'cesium';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { IPC_SCHEMA_VERSION, type ViewerMessage } from '../../src/contracts/ipc';
import { HostBridge, type HostTransport } from '../../src/host/hostBridge';
import { CesiumViewerApp, type ViewerUiElements } from '../../src/viewer/cesiumViewerApp';

const cameraControllerSpies = {
  setEnuOrigin: vi.fn(),
  flyToBoundingSphere: vi.fn(),
  setPlanView: vi.fn(),
  resetNorth: vi.fn(),
  setPrimaryDragEnabled: vi.fn(),
  setRightDragThresholdPx: vi.fn(),
  applySetCamera: vi.fn(),
  getCameraState: vi.fn(),
  dispose: vi.fn()
};

vi.mock('../../src/camera/enuInputController', () => ({
  EnuInputController: vi.fn().mockImplementation(() => cameraControllerSpies)
}));

interface FakeModel {
  show: boolean;
  ready: boolean;
  modelMatrix: unknown;
  boundingSphere: { center: unknown; radius: number };
  readyEvent: { addEventListener: ReturnType<typeof vi.fn> };
  destroy: ReturnType<typeof vi.fn>;
  triggerReady: () => void;
}

function createFakeModel(radius = 25): FakeModel {
  const listeners: Array<() => void> = [];
  const model: FakeModel = {
    show: false,
    ready: false,
    modelMatrix: {},
    boundingSphere: { center: { x: 1, y: 2, z: 3 }, radius },
    readyEvent: {
      addEventListener: vi.fn((cb: () => void) => {
        listeners.push(cb);
        return () => {
          const idx = listeners.indexOf(cb);
          if (idx >= 0) {
            listeners.splice(idx, 1);
          }
        };
      })
    },
    destroy: vi.fn(),
    triggerReady: () => {
      model.ready = true;
      for (const cb of [...listeners]) {
        cb();
      }
    }
  };
  return model;
}

function createFakeTransport(): {
  transport: HostTransport;
  sent: ViewerMessage[];
  emitIncoming: (raw: unknown) => void;
} {
  const sent: ViewerMessage[] = [];
  let listener: ((raw: unknown) => void) | null = null;

  return {
    transport: {
      postMessage(msg: ViewerMessage) {
        sent.push(msg);
      },
      subscribe(cb: (raw: unknown) => void) {
        listener = cb;
        return () => {
          listener = null;
        };
      }
    },
    sent,
    emitIncoming(raw: unknown) {
      listener?.(raw);
    }
  };
}

function createFakeUi(): ViewerUiElements {
  const makeEl = () => {
    const classes = new Set<string>();
    return {
      style: { display: '' },
      textContent: '',
      classList: {
        add: vi.fn((c: string) => classes.add(c)),
        remove: vi.fn((c: string) => classes.delete(c)),
        toggle: vi.fn((c: string, force?: boolean) => {
          if (force === undefined) {
            if (classes.has(c)) {
              classes.delete(c);
              return false;
            }
            classes.add(c);
            return true;
          }
          if (force) {
            classes.add(c);
            return true;
          }
          classes.delete(c);
          return false;
        }),
        contains: (c: string) => classes.has(c)
      },
      addEventListener: vi.fn()
    } as unknown as HTMLElement;
  };

  return {
    container: makeEl(),
    copyrightText: makeEl(),
    tilesBanner: makeEl(),
    planViewButton: makeEl() as unknown as HTMLButtonElement,
    resetNorthButton: makeEl() as unknown as HTMLButtonElement,
    projectionPill: makeEl(),
    sunPill: makeEl()
  };
}

async function flushMicrotasks(): Promise<void> {
  await new Promise((resolve) => setTimeout(resolve, 0));
}

describe('CesiumViewerApp', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
    vi.clearAllMocks();
  });

  it('flies to the model on initial loadModel and preserves camera view on subsequent loadModel', async () => {
    const firstModel = createFakeModel(20);
    const secondModel = createFakeModel(30);
    const fromGltfAsync = vi
      .fn()
      .mockResolvedValueOnce(firstModel)
      .mockResolvedValueOnce(secondModel);

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1)
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: {
            add: vi.fn(),
            remove: vi.fn()
          },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } }
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Cartesian3: Object.assign(vi.fn(), {
        fromDegrees: vi.fn().mockReturnValue({})
      }),
      Transforms: {
        eastNorthUpToFixedFrame: vi.fn().mockReturnValue({})
      },
      Matrix3: {
        fromRotationZ: vi.fn().mockReturnValue({})
      },
      Matrix4: Object.assign(vi.fn(), {
        fromTranslation: vi.fn().mockReturnValue({}),
        fromRotationTranslation: vi.fn().mockReturnValue({}),
        multiply: vi.fn().mockReturnValue({})
      }),
      Axis: { Y: 'Y', X: 'X' },
      Model: { fromGltfAsync }
    });

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      requestId: 'req-init',
      payload: {
        apiKey: 'test-key',
        cacheBytes: 512 * 1024 * 1024,
        cacheOverflowBytes: 256 * 1024 * 1024
      }
    });
    await flushMicrotasks();

    const placement = {
      origin: { latDeg: 42.36, lonDeg: -71.06, ellipsoidHeightMeters: 10 },
      internalToEnuYawRad: 0,
      originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
    };

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      requestId: 'req-load-1',
      payload: {
        revision: 1,
        modelUrl: 'https://synthetic-viewer.local/models/model-1.glb',
        placement
      }
    });
    await flushMicrotasks();

    expect(firstModel.readyEvent.addEventListener).toHaveBeenCalledTimes(1);
    firstModel.triggerReady();
    expect(cameraControllerSpies.flyToBoundingSphere).toHaveBeenCalledTimes(1);

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      requestId: 'req-load-2',
      payload: {
        revision: 2,
        modelUrl: 'https://synthetic-viewer.local/models/model-2.glb',
        placement
      }
    });
    await flushMicrotasks();

    expect(firstModel.destroy).toHaveBeenCalledTimes(1);
    expect(secondModel.readyEvent.addEventListener).not.toHaveBeenCalled();
    secondModel.triggerReady();
    expect(cameraControllerSpies.flyToBoundingSphere).toHaveBeenCalledTimes(1);
  });

  it('updates modelMatrix in-place on updatePlacement, flies cleanly when activeModel is null, and applies cached latestPlacement after loadModel resolves', async () => {
    const deferred: { resolve?: (m: FakeModel) => void } = {};
    const modelPromise = new Promise<FakeModel>((res) => {
      deferred.resolve = res;
    });
    const fromGltfAsync = vi.fn().mockReturnValueOnce(modelPromise);
    const updatedMatrixToken = { tag: 'updated-matrix' };
    const originEcefToken = { tag: 'origin-ecef' };

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1)
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: {
            add: vi.fn(),
            remove: vi.fn()
          },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } }
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Cartesian3: Object.assign(vi.fn(), {
        fromDegrees: vi.fn().mockReturnValue(originEcefToken)
      }),
      Transforms: {
        eastNorthUpToFixedFrame: vi.fn().mockReturnValue({})
      },
      Matrix3: {
        fromRotationZ: vi.fn().mockReturnValue({})
      },
      Matrix4: Object.assign(vi.fn(), {
        fromTranslation: vi.fn().mockReturnValue({}),
        fromRotationTranslation: vi.fn().mockReturnValue({}),
        multiply: vi.fn().mockReturnValue(updatedMatrixToken)
      }),
      Axis: { Y: 'Y', X: 'X' },
      Model: { fromGltfAsync }
    });

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      requestId: 'req-init',
      payload: {
        apiKey: 'test-key',
        cacheBytes: 512 * 1024 * 1024,
        cacheOverflowBytes: 256 * 1024 * 1024
      }
    });
    await flushMicrotasks();

    // 1. updatePlacement with flyTo: true while activeModel === null
    const earlyPlacement = {
      origin: { latDeg: 40.7128, lonDeg: -74.006, ellipsoidHeightMeters: 15 },
      internalToEnuYawRad: 0.5,
      originOffsetEnuMeters: { east: 1, north: 2, up: 3 }
    };
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      requestId: 'req-up-early',
      payload: { placement: earlyPlacement, flyTo: true }
    });
    await flushMicrotasks();

    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenCalledWith(40.7128, -74.006, 15, false, undefined);
    expect(cameraControllerSpies.flyToBoundingSphere).toHaveBeenCalledWith(originEcefToken, 60);

    // 2. Start loadModel with an older placement, then send updatePlacement before loadModel resolves
    const initialPlacement = {
      origin: { latDeg: 42.36, lonDeg: -71.06, ellipsoidHeightMeters: 10 },
      internalToEnuYawRad: 0,
      originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
    };
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      requestId: 'req-load-1',
      payload: {
        revision: 1,
        modelUrl: 'https://synthetic-viewer.local/models/model-1.glb',
        placement: initialPlacement
      }
    });
    await flushMicrotasks();

    const newerPlacement = {
      origin: { latDeg: 42.361, lonDeg: -71.059, ellipsoidHeightMeters: 20 },
      internalToEnuYawRad: 1.25,
      originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
    };
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      requestId: 'req-up-race',
      payload: { placement: newerPlacement, flyTo: false }
    });
    await flushMicrotasks();

    const model = createFakeModel(25);
    deferred.resolve!(model);
    await flushMicrotasks();

    // Cached latestPlacement should be applied to the newly resolved model
    expect(model.modelMatrix).toBe(updatedMatrixToken);
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(42.361, -71.059, 20, false, undefined);

    // 3. Subsequent updatePlacement updates modelMatrix in-place with zero additional fromGltfAsync calls
    model.modelMatrix = { tag: 'old' };
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      requestId: 'req-up-live',
      payload: {
        placement: {
          origin: { latDeg: 42.362, lonDeg: -71.058, ellipsoidHeightMeters: 22 },
          internalToEnuYawRad: 2.0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();

    expect(fromGltfAsync).toHaveBeenCalledTimes(1);
    expect(model.modelMatrix).toBe(updatedMatrixToken);
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(42.362, -71.058, 22, false, undefined);
  });

  it('handles setInteractionMode, defers EnuInputController ENU origin rebase until final: true, and exits to navigate on Escape', async () => {
    const canvasListeners = new Map<string, Set<EventListener>>();
    const windowListeners = new Map<string, Set<EventListener>>();
    const canvas = {
      style: { cursor: '' },
      getBoundingClientRect: () => ({ left: 0, top: 0, width: 800, height: 600 }),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!canvasListeners.has(type)) canvasListeners.set(type, new Set());
        canvasListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        canvasListeners.get(type)?.delete(fn);
      })
    };

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!windowListeners.has(type)) windowListeners.set(type, new Set());
        windowListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        windowListeners.get(type)?.delete(fn);
      })
    });

    const placement = {
      origin: { latDeg: 42.36, lonDeg: -71.06, ellipsoidHeightMeters: 10 },
      internalToEnuYawRad: 0,
      originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
    };
    const originEcef = RealCesium.Cartesian3.fromDegrees(
      placement.origin.lonDeg,
      placement.origin.latDeg,
      placement.origin.ellipsoidHeightMeters
    );
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(originEcef);
    const model = createFakeModel(25);

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Cartesian2: RealCesium.Cartesian2,
      Cartesian3: RealCesium.Cartesian3,
      Matrix3: RealCesium.Matrix3,
      Matrix4: RealCesium.Matrix4,
      Transforms: RealCesium.Transforms,
      Ray: RealCesium.Ray,
      Axis: { Y: 'Y', X: 'X' },
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Model: { fromGltfAsync: vi.fn().mockResolvedValue(model) },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          canvas,
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } },
          pickPositionSupported: false
        },
        camera: {
          getPickRay: vi.fn((pos: RealCesium.Cartesian2) => {
            const origin = RealCesium.Matrix4.multiplyByPoint(
              enuToFixed,
              new RealCesium.Cartesian3((pos.x - 100) * 0.5, 0, 50),
              new RealCesium.Cartesian3()
            );
            const dir = RealCesium.Matrix4.multiplyByPointAsVector(
              enuToFixed,
              new RealCesium.Cartesian3(0, 0, -1),
              new RealCesium.Cartesian3()
            );
            return new RealCesium.Ray(origin, dir);
          })
        }
      }))
    });

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      payload: {
        revision: 1,
        modelUrl: 'https://synthetic-viewer.local/models/model-1.glb',
        placement
      }
    });
    await flushMicrotasks();

    cameraControllerSpies.setEnuOrigin.mockClear();

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setInteractionMode',
      payload: { mode: 'moveModel' }
    });
    await flushMicrotasks();

    expect(fake.sent.some((m) => m.type === 'interactionModeChanged' && m.payload.mode === 'moveModel')).toBe(true);
    expect(cameraControllerSpies.setPrimaryDragEnabled).toHaveBeenLastCalledWith(false);

    // Start drag and move
    for (const fn of canvasListeners.get('pointerdown') ?? []) {
      fn({ button: 0, clientX: 100, clientY: 100, preventDefault: vi.fn() } as unknown as Event);
    }
    for (const fn of windowListeners.get('pointermove') ?? []) {
      fn({ clientX: 120, clientY: 100 } as unknown as Event);
    }

    const intermediateMsg = fake.sent.find((m) => m.type === 'modelMoved' && m.payload.final === false);
    expect(intermediateMsg).toBeDefined();

    // Host responds with updatePlacement while drag is still active -> matrix updates, ENU origin rebase deferred
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 42.3601, lonDeg: -71.0588, ellipsoidHeightMeters: 10 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).not.toHaveBeenCalled();

    // Release mouse -> final: true -> host sends final updatePlacement -> EnuInputController rebased once
    for (const fn of windowListeners.get('pointerup') ?? []) {
      fn({ button: 0 } as unknown as Event);
    }
    const finalMsg = fake.sent.find((m) => m.type === 'modelMoved' && m.payload.final === true);
    expect(finalMsg).toBeDefined();

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 42.3602, lonDeg: -71.0587, ellipsoidHeightMeters: 10 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenCalledTimes(1);
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenCalledWith(42.3602, -71.0587, 10, true);

    // Escape returns to navigate
    for (const fn of windowListeners.get('keydown') ?? []) {
      fn({ code: 'Escape', key: 'Escape' } as unknown as Event);
    }
    expect(
      fake.sent.some((m) => m.type === 'interactionModeChanged' && m.payload.mode === 'navigate')
    ).toBe(true);
    expect(cameraControllerSpies.setPrimaryDragEnabled).toHaveBeenLastCalledWith(true);

    app.dispose();
  });

  it('caches early setLotBoundaries until tileset resolves, applies bundled lotBoundaries on updatePlacement, and emits lotBoundaryDrawn', async () => {
    const canvasListeners = new Map<string, Set<EventListener>>();
    const windowListeners = new Map<string, Set<EventListener>>();
    const canvas = {
      style: { cursor: '' },
      getBoundingClientRect: () => ({ left: 0, top: 0, width: 800, height: 600 }),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!canvasListeners.has(type)) canvasListeners.set(type, new Set());
        canvasListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        canvasListeners.get(type)?.delete(fn);
      })
    };

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!windowListeners.has(type)) windowListeners.set(type, new Set());
        windowListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        windowListeners.get(type)?.delete(fn);
      })
    });

    const tilesetDeferred: { resolve?: (t: unknown) => void } = {};
    const tilesetPromise = new Promise((res) => {
      tilesetDeferred.resolve = res;
    });
    const fakeTileset: { clippingPolygons?: RealCesium.ClippingPolygonCollection } = {};

    const origin = { latDeg: 42.3601, lonDeg: -71.0589, ellipsoidHeightMeters: 10 };
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(
      RealCesium.Cartesian3.fromDegrees(origin.lonDeg, origin.latDeg, origin.ellipsoidHeightMeters)
    );

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Cartesian2: RealCesium.Cartesian2,
      Cartesian3: RealCesium.Cartesian3,
      Color: RealCesium.Color,
      Matrix3: RealCesium.Matrix3,
      Matrix4: RealCesium.Matrix4,
      Transforms: RealCesium.Transforms,
      Ray: RealCesium.Ray,
      ClippingPolygon: RealCesium.ClippingPolygon,
      ClippingPolygonCollection: RealCesium.ClippingPolygonCollection,
      Axis: { Y: 'Y', X: 'X' },
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Model: { fromGltfAsync: vi.fn().mockResolvedValue(createFakeModel(25)) },
      Cesium3DTileset: { fromUrl: vi.fn().mockReturnValue(tilesetPromise) },
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        entities: {
          add: vi.fn((e: unknown) => e),
          remove: vi.fn()
        },
        scene: {
          canvas,
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } },
          pickPositionSupported: false
        },
        camera: {
          getPickRay: vi.fn((pos: RealCesium.Cartesian2) => {
            const p = RealCesium.Matrix4.multiplyByPoint(
              enuToFixed,
              new RealCesium.Cartesian3((pos.x - 100) * 0.5, (100 - pos.y) * 0.5, 50),
              new RealCesium.Cartesian3()
            );
            const d = RealCesium.Matrix4.multiplyByPointAsVector(
              enuToFixed,
              new RealCesium.Cartesian3(0, 0, -1),
              new RealCesium.Cartesian3()
            );
            return new RealCesium.Ray(p, d);
          })
        }
      }))
    });

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    // Send setLotBoundaries before tileset resolves
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setLotBoundaries',
      payload: {
        enabled: true,
        polygons: [
          {
            id: 'lot-early',
            name: 'Early Lot',
            enabled: true,
            verticesEnu: [
              { east: 0, north: 0 },
              { east: 10, north: 0 },
              { east: 10, north: 10 }
            ]
          }
        ]
      }
    });
    await flushMicrotasks();
    expect(fakeTileset.clippingPolygons).toBeUndefined();

    // Now tileset resolves -> cached lot boundaries applied
    tilesetDeferred.resolve!(Object.assign(fakeTileset, {
      allTilesLoaded: { addEventListener: vi.fn() },
      tileFailed: { addEventListener: vi.fn() },
      asset: {}
    }));
    await flushMicrotasks();

    expect(fakeTileset.clippingPolygons).toBeInstanceOf(RealCesium.ClippingPolygonCollection);
    expect(fakeTileset.clippingPolygons!.length).toBe(1);

    // updatePlacement with bundled disabled lotBoundaries clears clipping atomically
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin,
          internalToEnuYawRad: 0.5,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false,
        lotBoundaries: {
          enabled: false,
          polygons: [
            {
              id: 'lot-early',
              name: 'Early Lot',
              enabled: true,
              verticesEnu: [
                { east: 0, north: 0 },
                { east: 10, north: 0 },
                { east: 10, north: 10 }
              ]
            }
          ]
        }
      }
    });
    await flushMicrotasks();
    expect(fakeTileset.clippingPolygons).toBeUndefined();

    // drawLotBoundary interaction emits lotBoundaryDrawn on right-click <= 4px
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setInteractionMode',
      payload: { mode: 'drawLotBoundary' }
    });
    await flushMicrotasks();

    for (const fn of canvasListeners.get('pointerdown') ?? []) {
      fn({ button: 0, clientX: 100, clientY: 100, detail: 1 } as unknown as Event);
      fn({ button: 0, clientX: 120, clientY: 100, detail: 1 } as unknown as Event);
      fn({ button: 0, clientX: 120, clientY: 80, detail: 1 } as unknown as Event);
      fn({ button: 2, clientX: 150, clientY: 150 } as unknown as Event);
    }
    for (const fn of windowListeners.get('pointerup') ?? []) {
      fn({ button: 2, clientX: 152, clientY: 151 } as unknown as Event);
    }

    const drawnMsg = fake.sent.find((m) => m.type === 'lotBoundaryDrawn');
    expect(drawnMsg).toBeDefined();
    if (drawnMsg && drawnMsg.type === 'lotBoundaryDrawn') {
      expect(drawnMsg.payload.verticesEnu).toHaveLength(3);
    }

    app.dispose();
  });

  it('handles pickStreetGrade mode by excluding activeModel during depth pick and emitting streetGradePicked', async () => {
    const canvasListeners = new Map<string, Set<EventListener>>();
    const windowListeners = new Map<string, Set<EventListener>>();
    const canvas = {
      style: { cursor: '' },
      getBoundingClientRect: () => ({ left: 0, top: 0, width: 800, height: 600 }),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!canvasListeners.has(type)) canvasListeners.set(type, new Set());
        canvasListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        canvasListeners.get(type)?.delete(fn);
      })
    };

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!windowListeners.has(type)) windowListeners.set(type, new Set());
        windowListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        windowListeners.get(type)?.delete(fn);
      })
    });

    const placement = {
      origin: { latDeg: 42.36, lonDeg: -71.06, ellipsoidHeightMeters: 10 },
      internalToEnuYawRad: 0,
      originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
    };
    const model = createFakeModel(25);
    const pickedTerrain = RealCesium.Cartesian3.fromDegrees(-71.06, 42.36, 19.25);
    const modelShowDuringPick: boolean[] = [];

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Cartesian2: RealCesium.Cartesian2,
      Cartesian3: RealCesium.Cartesian3,
      Cartographic: RealCesium.Cartographic,
      Matrix3: RealCesium.Matrix3,
      Matrix4: RealCesium.Matrix4,
      Transforms: RealCesium.Transforms,
      Axis: { Y: 'Y', X: 'X' },
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Model: { fromGltfAsync: vi.fn().mockResolvedValue(model) },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          canvas,
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } },
          pickPositionSupported: true,
          render: vi.fn(),
          pickPosition: vi.fn(() => {
            modelShowDuringPick.push(model.show);
            return pickedTerrain;
          })
        }
      }))
    });

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      payload: {
        revision: 1,
        modelUrl: 'https://synthetic-viewer.local/models/model-1.glb',
        placement
      }
    });
    await flushMicrotasks();
    expect(model.show).toBe(true);

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setInteractionMode',
      payload: { mode: 'pickStreetGrade' }
    });
    await flushMicrotasks();

    expect(
      fake.sent.some((m) => m.type === 'interactionModeChanged' && m.payload.mode === 'pickStreetGrade')
    ).toBe(true);

    for (const fn of canvasListeners.get('pointerdown') ?? []) {
      fn({ button: 0, clientX: 250, clientY: 300, preventDefault: vi.fn() } as unknown as Event);
    }

    expect(modelShowDuringPick).toEqual([false]);
    expect(model.show).toBe(true);

    const gradeMsg = fake.sent.find((m) => m.type === 'streetGradePicked');
    expect(gradeMsg).toBeDefined();
    if (gradeMsg && gradeMsg.type === 'streetGradePicked') {
      expect(gradeMsg.payload.wgs84EllipsoidHeightMeters).toBeCloseTo(19.25, 4);
    }

    app.dispose();
  });

  it('applies clippingPolygons immediately without waiting for the 75 ms throttle timer on the updatePlacement returning from final moveModel', async () => {
    vi.useFakeTimers();

    const canvasListeners = new Map<string, Set<EventListener>>();
    const windowListeners = new Map<string, Set<EventListener>>();
    const canvas = {
      style: { cursor: '' },
      getBoundingClientRect: () => ({ left: 0, top: 0, width: 800, height: 600 }),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!canvasListeners.has(type)) canvasListeners.set(type, new Set());
        canvasListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        canvasListeners.get(type)?.delete(fn);
      })
    };

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!windowListeners.has(type)) windowListeners.set(type, new Set());
        windowListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        windowListeners.get(type)?.delete(fn);
      })
    });

    const initialOrigin = { latDeg: 42.36, lonDeg: -71.06, ellipsoidHeightMeters: 10 };
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(
      RealCesium.Cartesian3.fromDegrees(initialOrigin.lonDeg, initialOrigin.latDeg, initialOrigin.ellipsoidHeightMeters)
    );
    const model = createFakeModel(25);
    const clippingAssignments: Array<RealCesium.ClippingPolygonCollection | undefined> = [];
    const fakeTileset = {
      allTilesLoaded: { addEventListener: vi.fn() },
      tileFailed: { addEventListener: vi.fn() },
      asset: {}
    };
    Object.defineProperty(fakeTileset, 'clippingPolygons', {
      get() {
        return clippingAssignments[clippingAssignments.length - 1];
      },
      set(v: RealCesium.ClippingPolygonCollection | undefined) {
        clippingAssignments.push(v);
      }
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Cartesian2: RealCesium.Cartesian2,
      Cartesian3: RealCesium.Cartesian3,
      Color: RealCesium.Color,
      Matrix3: RealCesium.Matrix3,
      Matrix4: RealCesium.Matrix4,
      Transforms: RealCesium.Transforms,
      Ray: RealCesium.Ray,
      ClippingPolygon: RealCesium.ClippingPolygon,
      ClippingPolygonCollection: RealCesium.ClippingPolygonCollection,
      Axis: { Y: 'Y', X: 'X' },
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Model: { fromGltfAsync: vi.fn().mockResolvedValue(model) },
      Cesium3DTileset: { fromUrl: vi.fn().mockResolvedValue(fakeTileset) },
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        entities: {
          add: vi.fn((e: unknown) => e),
          remove: vi.fn()
        },
        scene: {
          canvas,
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } },
          pickPositionSupported: false
        },
        camera: {
          getPickRay: vi.fn((pos: RealCesium.Cartesian2) => {
            const p = RealCesium.Matrix4.multiplyByPoint(
              enuToFixed,
              new RealCesium.Cartesian3((pos.x - 100) * 0.5, 0, 50),
              new RealCesium.Cartesian3()
            );
            const d = RealCesium.Matrix4.multiplyByPointAsVector(
              enuToFixed,
              new RealCesium.Cartesian3(0, 0, -1),
              new RealCesium.Cartesian3()
            );
            return new RealCesium.Ray(p, d);
          })
        }
      }))
    });

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await vi.advanceTimersByTimeAsync(0);

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      payload: {
        revision: 1,
        modelUrl: 'https://synthetic-viewer.local/models/model-1.glb',
        placement: {
          origin: initialOrigin,
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        }
      }
    });
    await vi.advanceTimersByTimeAsync(0);

    const lotBoundaries = {
      enabled: true,
      polygons: [
        {
          id: 'lot-1',
          name: 'Lot 1',
          enabled: true,
          verticesEnu: [
            { east: 0, north: 0 },
            { east: 10, north: 0 },
            { east: 10, north: 10 }
          ]
        }
      ]
    };

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setLotBoundaries',
      payload: lotBoundaries
    });
    await vi.advanceTimersByTimeAsync(0);
    expect(clippingAssignments).toHaveLength(1);

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setInteractionMode',
      payload: { mode: 'moveModel' }
    });
    await vi.advanceTimersByTimeAsync(0);

    // Start drag and move
    for (const fn of canvasListeners.get('pointerdown') ?? []) {
      fn({ button: 0, clientX: 100, clientY: 100, preventDefault: vi.fn() } as unknown as Event);
    }
    for (const fn of windowListeners.get('pointermove') ?? []) {
      fn({ clientX: 120, clientY: 100 } as unknown as Event);
    }

    // Intermediate updatePlacement arrives within < 75 ms -> throttled (no immediate clipping rebuild)
    vi.advanceTimersByTime(10);
    const intermediateOrigin = { latDeg: 42.3601, lonDeg: -71.0598, ellipsoidHeightMeters: 10 };
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: intermediateOrigin,
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false,
        lotBoundaries
      }
    });
    await vi.advanceTimersByTimeAsync(0);
    expect(clippingAssignments).toHaveLength(1);

    // Mouseup emits final: true; returning updatePlacement arrives 10 ms later (< 75 ms) and must apply immediately
    for (const fn of windowListeners.get('pointerup') ?? []) {
      fn({ button: 0 } as unknown as Event);
    }
    expect(fake.sent.some((m) => m.type === 'modelMoved' && m.payload.final === true)).toBe(true);
    // flush() on mouseup ran the pending intermediate rebuild -> count is 2
    const assignmentsAfterMouseUp = clippingAssignments.length;
    expect(assignmentsAfterMouseUp).toBe(2);

    vi.advanceTimersByTime(10);
    const finalOrigin = { latDeg: 42.3605, lonDeg: -71.0595, ellipsoidHeightMeters: 10 };
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: finalOrigin,
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false,
        lotBoundaries
      }
    });
    await vi.advanceTimersByTimeAsync(0);

    // Applied immediately without advancing the 75 ms timer
    expect(clippingAssignments).toHaveLength(assignmentsAfterMouseUp + 1);
    const expectedFirstCorner = RealCesium.Matrix4.multiplyByPoint(
      RealCesium.Transforms.eastNorthUpToFixedFrame(
        RealCesium.Cartesian3.fromDegrees(finalOrigin.lonDeg, finalOrigin.latDeg, finalOrigin.ellipsoidHeightMeters)
      ),
      new RealCesium.Cartesian3(0, 0, 0),
      new RealCesium.Cartesian3()
    );
    const latestCollection = clippingAssignments[clippingAssignments.length - 1]!;
    expect(RealCesium.Cartesian3.distance(latestCollection.get(0).positions[0], expectedFirstCorner)).toBeLessThan(1e-6);

    app.dispose();
  });

  it('buffers pre-init setCamera, suppresses initial loadModel flyToModel and post-await placement pose reset, and updates projection pill', async () => {
    const deferred: { resolve?: (m: FakeModel) => void } = {};
    const modelPromise = new Promise<FakeModel>((res) => {
      deferred.resolve = res;
    });
    const fromGltfAsync = vi.fn().mockReturnValueOnce(modelPromise);

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1)
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: {
            add: vi.fn(),
            remove: vi.fn()
          },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } }
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Cartesian3: Object.assign(vi.fn(), {
        fromDegrees: vi.fn().mockReturnValue({})
      }),
      Transforms: {
        eastNorthUpToFixedFrame: vi.fn().mockReturnValue({})
      },
      Matrix3: {
        fromRotationZ: vi.fn().mockReturnValue({})
      },
      Matrix4: Object.assign(vi.fn(), {
        fromTranslation: vi.fn().mockReturnValue({}),
        fromRotationTranslation: vi.fn().mockReturnValue({}),
        multiply: vi.fn().mockReturnValue({})
      }),
      Axis: { Y: 'Y', X: 'X' },
      Model: { fromGltfAsync }
    });

    const ui = createFakeUi();
    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    new CesiumViewerApp(bridge, ui);

    const setCameraPayload = {
      pose: {
        positionEnu: { east: 12, north: -30, up: 10 },
        forwardEnu: { east: 0, north: 1, up: -0.2 },
        upEnu: { east: 0, north: 0.2, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 43,
      fovMode: 'hfov' as const,
      projection: 'threePoint' as const,
      verticalShiftRad: 0,
      orthoWidthMeters: 50,
      preservePosition: false
    };

    // 1. Pre-init setCamera is buffered and updates HUD pill immediately
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      requestId: 'req-cam-preinit',
      payload: setCameraPayload
    });
    await flushMicrotasks();

    expect(ui.projectionPill!.textContent).toBe('3-Point');
    expect(cameraControllerSpies.applySetCamera).not.toHaveBeenCalled();

    // 2. Init flushes buffered setCamera onto cameraController
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      requestId: 'req-init',
      payload: {
        apiKey: 'test-key',
        cacheBytes: 512 * 1024 * 1024,
        cacheOverflowBytes: 256 * 1024 * 1024
      }
    });
    await flushMicrotasks();

    expect(cameraControllerSpies.applySetCamera).toHaveBeenCalledTimes(1);
    expect(cameraControllerSpies.applySetCamera).toHaveBeenCalledWith(setCameraPayload);

    // 3. loadModel resolves after setCamera arrived -> must NOT call post-await setEnuOrigin(..., true) or flyToModel
    const placement = {
      origin: { latDeg: 42.36, lonDeg: -71.06, ellipsoidHeightMeters: 10 },
      internalToEnuYawRad: 0,
      originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
    };
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      requestId: 'req-load-1',
      payload: {
        revision: 1,
        modelUrl: 'https://synthetic-viewer.local/models/model-1.glb',
        placement
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenCalledTimes(1);

    const model = createFakeModel(25);
    deferred.resolve!(model);
    await flushMicrotasks();

    // Post-await placement must not invoke a second setEnuOrigin pose reset when setCamera has arrived
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenCalledTimes(1);
    model.triggerReady();
    expect(cameraControllerSpies.flyToBoundingSphere).not.toHaveBeenCalled();

    // 4. Projection pill reflects native and override modes cleanly
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      payload: { ...setCameraPayload, projection: 'twoPoint' }
    });
    await flushMicrotasks();
    expect(ui.projectionPill!.textContent).toBe('2-Point');

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      payload: { ...setCameraPayload, projection: 'twoPoint', isProjectionOverride: true }
    });
    await flushMicrotasks();
    expect(ui.projectionPill!.textContent).toBe('2-Point (Override)');

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      payload: { ...setCameraPayload, projection: 'orthographic' }
    });
    await flushMicrotasks();
    expect(ui.projectionPill!.textContent).toBe('Orthographic');

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      payload: { ...setCameraPayload, projection: 'orthographic', isProjectionOverride: true }
    });
    await flushMicrotasks();
    expect(ui.projectionPill!.textContent).toBe('Orthographic (Override)');

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      payload: { ...setCameraPayload, projection: 'threePoint', isProjectionOverride: true }
    });
    await flushMicrotasks();
    expect(ui.projectionPill!.textContent).toBe('3-Point (Override)');
  });

  it('suppresses initial loadModel readyEvent flyToModel when setCamera arrives after loadModel finishes but before readyEvent fires', async () => {
    const model = createFakeModel(25);
    const fromGltfAsync = vi.fn().mockResolvedValueOnce(model);

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1)
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } }
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Cartesian3: Object.assign(vi.fn(), { fromDegrees: vi.fn().mockReturnValue({}) }),
      Transforms: { eastNorthUpToFixedFrame: vi.fn().mockReturnValue({}) },
      Matrix3: { fromRotationZ: vi.fn().mockReturnValue({}) },
      Matrix4: Object.assign(vi.fn(), {
        fromTranslation: vi.fn().mockReturnValue({}),
        fromRotationTranslation: vi.fn().mockReturnValue({}),
        multiply: vi.fn().mockReturnValue({})
      }),
      Axis: { Y: 'Y', X: 'X' },
      Model: { fromGltfAsync }
    });

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      payload: {
        revision: 1,
        modelUrl: 'https://synthetic-viewer.local/models/model-1.glb',
        placement: {
          origin: { latDeg: 42.36, lonDeg: -71.06, ellipsoidHeightMeters: 10 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        }
      }
    });
    await flushMicrotasks();

    // setCamera arrives after loadModel resolved, before readyEvent fires
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      payload: {
        pose: {
          positionEnu: { east: 1, north: 2, up: 3 },
          forwardEnu: { east: 0, north: 1, up: 0 },
          upEnu: { east: 0, north: 0, up: 1 }
        },
        hfovDeg: 70,
        vfovDeg: 43,
        fovMode: 'hfov',
        projection: 'threePoint',
        verticalShiftRad: 0,
        orthoWidthMeters: 50,
        preservePosition: false
      }
    });
    await flushMicrotasks();

    model.triggerReady();
    expect(cameraControllerSpies.flyToBoundingSphere).not.toHaveBeenCalled();
  });

  it('buffers pre-init setSun, sets Cesium JulianDate with shouldAnimate=false, and updates #hudControls Sun pill', async () => {
    const fakeClock: { currentTime: RealCesium.JulianDate | null; shouldAnimate: boolean } = {
      currentTime: null,
      shouldAnimate: true
    };

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1)
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      JulianDate: RealCesium.JulianDate,
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        clock: fakeClock,
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } }
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      }
    });

    const ui = createFakeUi();
    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, ui);

    // 1. Pre-init setSun buffers clock update and updates Sun pill immediately
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setSun',
      requestId: 'req-sun-preinit',
      payload: {
        isoUtc: '2026-06-21T18:00:00Z',
        sourceLabel: 'Jun 21, 14:00',
        isOverride: false
      }
    });
    await flushMicrotasks();

    expect(fakeClock.currentTime).toBeNull();
    expect(ui.sunPill!.textContent).toBe('Sun: Jun 21, 14:00');
    expect(ui.sunPill!.classList.contains('hud-pill-override')).toBe(false);

    // 2. init flushes buffered setSun onto viewer.clock with shouldAnimate = false
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      requestId: 'req-init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    const expectedInitial = RealCesium.JulianDate.fromIso8601('2026-06-21T18:00:00Z');
    expect(fakeClock.currentTime).not.toBeNull();
    expect(RealCesium.JulianDate.secondsDifference(fakeClock.currentTime!, expectedInitial)).toBeCloseTo(0, 6);
    expect(fakeClock.shouldAnimate).toBe(false);
    expect(ui.sunPill!.textContent).toBe('Sun: Jun 21, 14:00');

    // 3. Post-init manual override updates clock immediately and marks Sun pill as Manual
    fakeClock.shouldAnimate = true;
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setSun',
      requestId: 'req-sun-override',
      payload: {
        isoUtc: '2026-06-21T19:30:00Z',
        sourceLabel: 'Manual 15:30',
        isOverride: true
      }
    });
    await flushMicrotasks();

    const expectedOverride = RealCesium.JulianDate.fromIso8601('2026-06-21T19:30:00Z');
    expect(RealCesium.JulianDate.secondsDifference(fakeClock.currentTime!, expectedOverride)).toBeCloseTo(0, 6);
    expect(fakeClock.shouldAnimate).toBe(false);
    expect(ui.sunPill!.textContent).toBe('Sun: Manual 15:30');
    expect(ui.sunPill!.classList.contains('hud-pill-override')).toBe(true);

    app.dispose();
  });

  it('forwards EnuInputController user cameraChanged callbacks to HostBridge.sendCameraChanged', async () => {
    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1)
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } }
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      }
    });

    const { EnuInputController } = await import('../../src/camera/enuInputController');
    const controllerCtor = vi.mocked(EnuInputController);

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      requestId: 'req-init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    expect(controllerCtor).toHaveBeenCalledTimes(1);
    const options = controllerCtor.mock.calls[0]?.[4] as
      | { onUserCameraChanged?: (payload: unknown) => void }
      | undefined;
    expect(options?.onUserCameraChanged).toBeTypeOf('function');

    options!.onUserCameraChanged!({
      pose: {
        positionEnu: { east: 12, north: -15, up: 8 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      verticalShiftRad: 0.15,
      orthoWidthMeters: 60
    });

    const sentMsg = fake.sent.find((m) => m.type === 'cameraChanged');
    expect(sentMsg).toBeDefined();
    if (sentMsg && sentMsg.type === 'cameraChanged') {
      expect(sentMsg.payload.pose.positionEnu).toEqual({ east: 12, north: -15, up: 8 });
      expect(sentMsg.payload.verticalShiftRad).toBeCloseTo(0.15, 9);
      expect(sentMsg.payload.orthoWidthMeters).toBeCloseTo(60, 9);
    }

    app.dispose();
  });

  it('replies immediately to requestCameraState with cameraState echoing top-level requestId', async () => {
    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1)
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } }
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      }
    });

    const snapshot = {
      pose: {
        positionEnu: { east: 21.5, north: -28.0, up: 14.25 },
        forwardEnu: { east: 0.25881904510252074, north: 0.9330127018922193, up: -0.25 },
        upEnu: { east: 0.06698729810778066, north: 0.24148145657226705, up: 0.9682458365518543 }
      },
      hfovDeg: 72.5,
      vfovDeg: 45.2,
      projection: 'twoPoint' as const,
      verticalShiftRad: 0.22,
      orthoWidthMeters: 64.0
    };
    cameraControllerSpies.getCameraState.mockReturnValue(snapshot);

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, createFakeUi());

    // Pre-init requestCameraState responds with NOT_INITIALIZED echoing requestId
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'requestCameraState',
      requestId: 'req-pre-init',
      payload: {}
    });
    await flushMicrotasks();

    const preInitError = fake.sent.find((m) => m.type === 'error' && m.requestId === 'req-pre-init');
    expect(preInitError).toBeDefined();
    if (preInitError && preInitError.type === 'error') {
      expect(preInitError.payload.code).toBe('NOT_INITIALIZED');
    }

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      requestId: 'req-init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'requestCameraState',
      requestId: 'req-live-capture-42',
      payload: {}
    });
    await flushMicrotasks();

    expect(cameraControllerSpies.getCameraState).toHaveBeenCalledTimes(1);
    const stateReply = fake.sent.find((m) => m.type === 'cameraState');
    expect(stateReply).toBeDefined();
    expect(stateReply?.requestId).toBe('req-live-capture-42');
    if (stateReply && stateReply.type === 'cameraState') {
      expect(stateReply.payload).toEqual(snapshot);
    }

    app.dispose();
  });

  it('renders and updates Safe Frame DOM overlay on setSafeFrame and hides when disabled or viewport', async () => {
    const ui = createFakeUi();
    (ui.container as unknown as { clientWidth: number; clientHeight: number }).clientWidth = 800;
    (ui.container as unknown as { clientWidth: number; clientHeight: number }).clientHeight = 600;
    const makeDiv = () => ({ style: {} as CSSStyleDeclaration, textContent: '' }) as unknown as HTMLElement;
    ui.safeFrame = {
      overlay: makeDiv(),
      topBar: makeDiv(),
      bottomBar: makeDiv(),
      leftBar: makeDiv(),
      rightBar: makeDiv(),
      frameBox: makeDiv(),
      badge: makeDiv()
    };

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, ui);

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setSafeFrame',
      payload: { enabled: true, targetWidthPx: 1920, targetHeightPx: 1080, preset: 'fullHd' }
    });
    await flushMicrotasks();

    expect(ui.safeFrame.overlay.style.display).toBe('block');
    expect(ui.safeFrame.frameBox.style.width).toBe('800px');
    expect(ui.safeFrame.frameBox.style.height).toBe('450px');
    expect(ui.safeFrame.frameBox.style.top).toBe('75px');
    expect(ui.safeFrame.topBar.style.height).toBe('75px');
    expect(ui.safeFrame.bottomBar.style.height).toBe('75px');
    expect(ui.safeFrame.badge.textContent).toBe('1920×1080');

    // Viewport preset hides overlay
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setSafeFrame',
      payload: { enabled: true, targetWidthPx: 1920, targetHeightPx: 1080, preset: 'viewport' }
    });
    await flushMicrotasks();
    expect(ui.safeFrame.overlay.style.display).toBe('none');

    // Disabled hides overlay
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setSafeFrame',
      payload: { enabled: false, targetWidthPx: 1920, targetHeightPx: 1080, preset: 'fullHd' }
    });
    await flushMicrotasks();
    expect(ui.safeFrame.overlay.style.display).toBe('none');

    app.dispose();
  });

  it('enables preserveDrawingBuffer and sends CAPTURE_FAILED when captureImage arrives before init', async () => {
    const viewerCtor = vi.fn().mockImplementation(() => ({
      destroy: vi.fn(),
      resize: vi.fn(),
      resolutionScale: 1,
      canvas: { getContext: vi.fn(() => null) },
      camera: { frustum: { fov: 1, aspectRatio: 1 } },
      scene: {
        highDynamicRange: false,
        postProcessStages: { tonemapper: null },
        primitives: { add: vi.fn(), remove: vi.fn() },
        render: vi.fn()
      }
    }));

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: viewerCtor,
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Cartesian3: Object.assign(vi.fn(), { fromDegrees: vi.fn().mockReturnValue({}) }),
      Transforms: { eastNorthUpToFixedFrame: vi.fn().mockReturnValue({}) },
      Matrix3: { fromRotationZ: vi.fn().mockReturnValue({}) },
      Matrix4: Object.assign(vi.fn(), {
        fromTranslation: vi.fn().mockReturnValue({}),
        fromRotationTranslation: vi.fn().mockReturnValue({}),
        multiply: vi.fn().mockReturnValue({})
      }),
      Axis: { Y: 'Y', X: 'X' },
      ScreenSpaceEventHandler: vi.fn().mockImplementation(() => ({
        setInputAction: vi.fn(),
        destroy: vi.fn()
      })),
      ScreenSpaceEventType: {},
      JulianDate: { fromIso8601: vi.fn() }
    });

    const ui = createFakeUi();
    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, ui);

    // Before init -> CAPTURE_FAILED
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'captureImage',
      requestId: 'req-pre-init',
      payload: { widthPx: 1920, heightPx: 1080, useViewportSize: false, timeoutMs: 15000 }
    });
    await flushMicrotasks();

    const errMsg = fake.sent.find((m) => m.type === 'error');
    expect(errMsg).toEqual({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'error',
      requestId: 'req-pre-init',
      payload: {
        code: 'CAPTURE_FAILED',
        message: 'Viewer must be initialized before captureImage.'
      }
    });

    // Init -> verify preserveDrawingBuffer: true
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      requestId: 'req-init',
      payload: { apiKey: 'test-key', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    expect(viewerCtor).toHaveBeenCalledWith(
      ui.container,
      expect.objectContaining({
        contextOptions: { webgl: { preserveDrawingBuffer: true } }
      })
    );

    app.dispose();
  });

  it('extracts, HTML-strips, and deduplicates attribution from viewer.creditDisplay.container with tileset and default fallbacks', async () => {
    const creditContainer = {
      innerHTML:
        '<span>&copy; Google</span><span>Airbus</span><span>&copy; Google</span><a class="cesium-credit-lightbox-link">Data attribution</a>',
      textContent: '© GoogleAirbus© GoogleData attribution'
    };

    const tilesetAsset: { copyright?: string } = { copyright: 'Tileset Fallback © Google' };
    let intervalCallback: (() => void) | null = null;

    vi.stubGlobal('window', {
      setInterval: vi.fn((cb: () => void) => {
        intervalCallback = cb;
        return 1;
      }),
      clearInterval: vi.fn(),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        resize: vi.fn(),
        canvas: { clientWidth: 1200, clientHeight: 800, width: 1200, height: 800, addEventListener: vi.fn(), removeEventListener: vi.fn() },
        camera: { frustum: {}, position: {}, direction: {}, up: {}, setView: vi.fn() },
        clock: { currentTime: null, shouldAnimate: false },
        creditDisplay: { container: creditContainer },
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          canvas: { clientWidth: 1200, clientHeight: 800, width: 1200, height: 800, addEventListener: vi.fn(), removeEventListener: vi.fn() },
          screenSpaceCameraController: { enableInputs: true },
          render: vi.fn()
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: tilesetAsset
        })
      },
      Cartesian3: Object.assign(vi.fn(), { fromDegrees: vi.fn().mockReturnValue({}) }),
      Transforms: { eastNorthUpToFixedFrame: vi.fn().mockReturnValue({}) },
      Matrix3: { fromRotationZ: vi.fn().mockReturnValue({}) },
      Matrix4: Object.assign(vi.fn(), {
        fromTranslation: vi.fn().mockReturnValue({}),
        fromRotationTranslation: vi.fn().mockReturnValue({}),
        multiply: vi.fn().mockReturnValue({}),
        inverseTransformation: vi.fn().mockReturnValue({})
      }),
      Axis: { Y: 'Y', X: 'X' },
      PerspectiveFrustum: vi.fn(),
      OrthographicFrustum: vi.fn(),
      ScreenSpaceEventHandler: vi.fn().mockImplementation(() => ({
        setInputAction: vi.fn(),
        destroy: vi.fn()
      })),
      ScreenSpaceEventType: {},
      JulianDate: { fromIso8601: vi.fn() }
    });

    const ui = createFakeUi();
    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, ui);

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      requestId: 'req-attr',
      payload: { apiKey: 'test-key', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    expect(ui.copyrightText.textContent).toBe('© Google • Airbus');

    // Empty creditDisplay falls back to tileset.asset.copyright
    creditContainer.innerHTML = '';
    creditContainer.textContent = '';
    (intervalCallback as (() => void) | null)?.();
    expect(ui.copyrightText.textContent).toBe('Tileset Fallback © Google');

    // Empty both falls back to 'Map data © Google'
    tilesetAsset.copyright = '';
    (intervalCallback as (() => void) | null)?.();
    expect(ui.copyrightText.textContent).toBe('Map data © Google');

    app.dispose();
  });

  it('observes container resize via injected ResizeObserver to relayout Safe Frame and disconnects on dispose', async () => {
    const ui = createFakeUi();
    const container = ui.container as unknown as { clientWidth: number; clientHeight: number };
    container.clientWidth = 900;
    container.clientHeight = 450;

    const makeSafeFrameEl = () => ({ style: { display: '', height: '', width: '', left: '', top: '' }, textContent: '' }) as unknown as HTMLElement;
    ui.safeFrame = {
      overlay: makeSafeFrameEl(),
      topBar: makeSafeFrameEl(),
      bottomBar: makeSafeFrameEl(),
      leftBar: makeSafeFrameEl(),
      rightBar: makeSafeFrameEl(),
      frameBox: makeSafeFrameEl(),
      badge: makeSafeFrameEl()
    };

    let resizeCallback: (() => void) | null = null;
    const observe = vi.fn();
    const disconnect = vi.fn();

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, ui, {
      createResizeObserver: (cb) => {
        resizeCallback = cb;
        return { observe, disconnect };
      }
    });

    expect(observe).toHaveBeenCalledWith(ui.container);
    expect(resizeCallback).not.toBeNull();

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setSafeFrame',
      payload: {
        enabled: true,
        targetWidthPx: 1920,
        targetHeightPx: 1080,
        preset: 'fullHd'
      }
    });
    await flushMicrotasks();

    expect(ui.safeFrame.overlay.style.display).toBe('block');
    expect(ui.safeFrame.frameBox.style.width).toBe('800px');
    expect(ui.safeFrame.frameBox.style.height).toBe('450px');

    // Simulate container resize without window resize event
    container.clientWidth = 1600;
    container.clientHeight = 900;
    resizeCallback!();

    expect(ui.safeFrame.frameBox.style.width).toBe('1600px');
    expect(ui.safeFrame.frameBox.style.height).toBe('900px');

    app.dispose();
    expect(disconnect).toHaveBeenCalledTimes(1);
  });

  it('guards pre-ready flyToModel boundingSphere access, deduplicates listeners, and cleans up on loadModel replacement and dispose', async () => {
    const firstModel = createFakeModel(25);
    const secondModel = createFakeModel(35);
    const thirdModel = createFakeModel(45);
    let firstBoundingSphereReads = 0;
    const firstSphere = { center: { x: 10, y: 20, z: 30 }, radius: 25 };
    Object.defineProperty(firstModel, 'boundingSphere', {
      get() {
        firstBoundingSphereReads += 1;
        if (!firstModel.ready) {
          throw new Error('DeveloperError: model is not ready');
        }
        return firstSphere;
      }
    });

    const fromGltfAsync = vi
      .fn()
      .mockResolvedValueOnce(firstModel)
      .mockResolvedValueOnce(secondModel)
      .mockResolvedValueOnce(thirdModel);

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1),
      clearInterval: vi.fn(),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    });

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } }
        }
      })),
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Cartesian3: Object.assign(vi.fn(), { fromDegrees: vi.fn().mockReturnValue({}) }),
      Transforms: { eastNorthUpToFixedFrame: vi.fn().mockReturnValue({}) },
      Matrix3: { fromRotationZ: vi.fn().mockReturnValue({}) },
      Matrix4: Object.assign(vi.fn(), {
        fromTranslation: vi.fn().mockReturnValue({}),
        fromRotationTranslation: vi.fn().mockReturnValue({}),
        multiply: vi.fn().mockReturnValue({})
      }),
      Axis: { Y: 'Y', X: 'X' },
      Model: { fromGltfAsync }
    });

    const placement = {
      origin: { latDeg: 40.6461, lonDeg: -111.498, ellipsoidHeightMeters: 2200 },
      internalToEnuYawRad: 0,
      originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
    };

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    // Send setCamera first so loadModel does not install its own auto-flyTo listener
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      payload: {
        pose: {
          positionEnu: { east: 1, north: -20, up: 5 },
          forwardEnu: { east: 0, north: 1, up: 0 },
          upEnu: { east: 0, north: 0, up: 1 }
        },
        hfovDeg: 70,
        vfovDeg: 43,
        fovMode: 'hfov',
        projection: 'threePoint',
        verticalShiftRad: 0,
        orthoWidthMeters: 50,
        preservePosition: false
      }
    });
    await flushMicrotasks();

    // 1. Pre-ready repeated flyToModel calls do not read boundingSphere and register at most 1 listener
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      payload: { revision: 1, modelUrl: 'https://synthetic-viewer.local/models/m1.glb', placement }
    });
    await flushMicrotasks();

    fake.emitIncoming({ schemaVersion: IPC_SCHEMA_VERSION, type: 'flyToModel', payload: {} });
    fake.emitIncoming({ schemaVersion: IPC_SCHEMA_VERSION, type: 'flyToModel', payload: {} });
    await flushMicrotasks();

    expect(firstBoundingSphereReads).toBe(0);
    expect(firstModel.readyEvent.addEventListener).toHaveBeenCalledTimes(1);

    // Firing ready executes flyToBoundingSphere exactly once
    firstModel.triggerReady();
    expect(firstBoundingSphereReads).toBe(1);
    expect(cameraControllerSpies.flyToBoundingSphere).toHaveBeenCalledTimes(1);
    expect(cameraControllerSpies.flyToBoundingSphere).toHaveBeenCalledWith(firstSphere.center, 25);

    // 2. loadModel replacement removes pending listener so superseded model fires 0 times
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      payload: { revision: 2, modelUrl: 'https://synthetic-viewer.local/models/m2.glb', placement }
    });
    await flushMicrotasks();

    fake.emitIncoming({ schemaVersion: IPC_SCHEMA_VERSION, type: 'flyToModel', payload: {} });
    await flushMicrotasks();
    expect(secondModel.readyEvent.addEventListener).toHaveBeenCalledTimes(1);

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      payload: { revision: 3, modelUrl: 'https://synthetic-viewer.local/models/m3.glb', placement }
    });
    await flushMicrotasks();

    cameraControllerSpies.flyToBoundingSphere.mockClear();
    secondModel.triggerReady();
    expect(cameraControllerSpies.flyToBoundingSphere).not.toHaveBeenCalled();

    // 3. dispose() removes pending listener so disposed model fires 0 times
    fake.emitIncoming({ schemaVersion: IPC_SCHEMA_VERSION, type: 'flyToModel', payload: {} });
    await flushMicrotasks();
    expect(thirdModel.readyEvent.addEventListener).toHaveBeenCalledTimes(1);

    app.dispose();
    thirdModel.triggerReady();
    expect(cameraControllerSpies.flyToBoundingSphere).not.toHaveBeenCalled();
  });

  it('preserves world pose on pointercancel release, tracks net delta on subsequent non-drag shifts and datum flips, and honors explicit flyTo after setCamera', async () => {
    const canvasListeners = new Map<string, Set<EventListener>>();
    const windowListeners = new Map<string, Set<EventListener>>();
    const canvas = {
      style: { cursor: '' },
      getBoundingClientRect: () => ({ left: 0, top: 0, width: 800, height: 600 }),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!canvasListeners.has(type)) canvasListeners.set(type, new Set());
        canvasListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        canvasListeners.get(type)?.delete(fn);
      })
    };

    vi.stubGlobal('window', {
      setInterval: vi.fn(() => 1),
      clearInterval: vi.fn(),
      addEventListener: vi.fn((type: string, fn: EventListener) => {
        if (!windowListeners.has(type)) windowListeners.set(type, new Set());
        windowListeners.get(type)!.add(fn);
      }),
      removeEventListener: vi.fn((type: string, fn: EventListener) => {
        windowListeners.get(type)?.delete(fn);
      })
    });

    const initialPlacement = {
      origin: { latDeg: 40.6461, lonDeg: -111.498, ellipsoidHeightMeters: 0 },
      internalToEnuYawRad: 0,
      originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
    };
    let activePickOrigin = initialPlacement.origin;
    const model = createFakeModel(30);

    vi.stubGlobal('Cesium', {
      VERSION: '1.148.1',
      Cartesian2: RealCesium.Cartesian2,
      Cartesian3: RealCesium.Cartesian3,
      Matrix3: RealCesium.Matrix3,
      Matrix4: RealCesium.Matrix4,
      Transforms: RealCesium.Transforms,
      Ray: RealCesium.Ray,
      Axis: { Y: 'Y', X: 'X' },
      SkyAtmosphere: vi.fn(),
      Tonemapper: { PBR_NEUTRAL: 'PBR_NEUTRAL' },
      Model: { fromGltfAsync: vi.fn().mockResolvedValue(model) },
      Cesium3DTileset: {
        fromUrl: vi.fn().mockResolvedValue({
          allTilesLoaded: { addEventListener: vi.fn() },
          tileFailed: { addEventListener: vi.fn() },
          asset: {}
        })
      },
      Viewer: vi.fn().mockImplementation(() => ({
        destroy: vi.fn(),
        scene: {
          canvas,
          highDynamicRange: false,
          postProcessStages: { tonemapper: null },
          primitives: { add: vi.fn(), remove: vi.fn() },
          creditDisplay: { _currentFrameCredits: { screenCredits: [] } },
          pickPositionSupported: false
        },
        camera: {
          getPickRay: vi.fn((pos: RealCesium.Cartesian2) => {
            const pickEnuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(
              RealCesium.Cartesian3.fromDegrees(
                activePickOrigin.lonDeg,
                activePickOrigin.latDeg,
                activePickOrigin.ellipsoidHeightMeters
              )
            );
            const origin = RealCesium.Matrix4.multiplyByPoint(
              pickEnuToFixed,
              new RealCesium.Cartesian3((pos.x - 100) * 0.5, 0, 50),
              new RealCesium.Cartesian3()
            );
            const dir = RealCesium.Matrix4.multiplyByPointAsVector(
              pickEnuToFixed,
              new RealCesium.Cartesian3(0, 0, -1),
              new RealCesium.Cartesian3()
            );
            return new RealCesium.Ray(origin, dir);
          })
        }
      }))
    });

    const fake = createFakeTransport();
    const bridge = new HostBridge(fake.transport);
    const app = new CesiumViewerApp(bridge, createFakeUi());

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'init',
      payload: { apiKey: 'k', cacheBytes: 1024, cacheOverflowBytes: 512 }
    });
    await flushMicrotasks();

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'loadModel',
      payload: {
        revision: 1,
        modelUrl: 'https://synthetic-viewer.local/models/deer-valley.glb',
        placement: initialPlacement
      }
    });
    await flushMicrotasks();
    model.triggerReady();
    cameraControllerSpies.flyToBoundingSphere.mockClear();

    // Establish hasReceivedSetCamera = true
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setCamera',
      payload: {
        pose: {
          positionEnu: { east: 10, north: -40, up: 20 },
          forwardEnu: { east: 0, north: 1, up: -0.2 },
          upEnu: { east: 0, north: 0.2, up: 1 }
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
    await flushMicrotasks();
    cameraControllerSpies.setEnuOrigin.mockClear();

    // 1. Background launch elevation shift (0 m -> 2200 m, flyTo: false): tracks net delta, suppresses flyTo
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 40.6461, lonDeg: -111.498, ellipsoidHeightMeters: 2200 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(40.6461, -111.498, 2200, false, undefined);
    expect(cameraControllerSpies.flyToBoundingSphere).not.toHaveBeenCalled();

    // 2. Opposite-sign LocalReference -> SurveyedAsl flip (origin 2200->0, offset.up 0->2200)
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 40.6461, lonDeg: -111.498, ellipsoidHeightMeters: 0 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 2200 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(
      40.6461,
      -111.498,
      0,
      false,
      { east: 0, north: 0, up: 2200 }
    );

    // 3. Opposite-sign SurveyedAsl -> LocalReference flip (origin 0->2200, offset.up 2200->0)
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 40.6461, lonDeg: -111.498, ellipsoidHeightMeters: 2200 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(
      40.6461,
      -111.498,
      2200,
      false,
      { east: 0, north: 0, up: -2200 }
    );

    // 4. SelectedLevel shift (origin unchanged at 2200, offset.up 0 -> -10)
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 40.6461, lonDeg: -111.498, ellipsoidHeightMeters: 2200 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: -10 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(
      40.6461,
      -111.498,
      2200,
      false,
      { east: 0, north: 0, up: -10 }
    );

    // 5. Explicit user updatePlacement (flyTo: true) still frames even after hasReceivedSetCamera === true
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 40.65, lonDeg: -111.5, ellipsoidHeightMeters: 2250 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: -10 }
        },
        flyTo: true
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(40.65, -111.5, 2250, false, undefined);
    expect(cameraControllerSpies.flyToBoundingSphere).toHaveBeenCalledTimes(1);

    // 6. Explicit flyToModel IPC still frames even after hasReceivedSetCamera === true
    cameraControllerSpies.flyToBoundingSphere.mockClear();
    fake.emitIncoming({ schemaVersion: IPC_SCHEMA_VERSION, type: 'flyToModel', payload: {} });
    await flushMicrotasks();
    expect(cameraControllerSpies.flyToBoundingSphere).toHaveBeenCalledTimes(1);

    // 7. MoveModel drag (deferred rebase) + pointercancel release preserves world pose (true), then subsequent non-drag shift uses false
    activePickOrigin = { latDeg: 40.65, lonDeg: -111.5, ellipsoidHeightMeters: 2250 };
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'setInteractionMode',
      payload: { mode: 'moveModel' }
    });
    await flushMicrotasks();
    cameraControllerSpies.setEnuOrigin.mockClear();

    for (const fn of canvasListeners.get('pointerdown') ?? []) {
      fn({ button: 0, pointerId: 7, clientX: 100, clientY: 100, preventDefault: vi.fn() } as unknown as Event);
    }
    for (const fn of windowListeners.get('pointermove') ?? []) {
      fn({ pointerId: 7, clientX: 130, clientY: 100 } as unknown as Event);
    }
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 40.6501, lonDeg: -111.5001, ellipsoidHeightMeters: 2250 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: -10 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).not.toHaveBeenCalled();

    for (const fn of windowListeners.get('pointercancel') ?? []) {
      fn({ pointerId: 7 } as unknown as Event);
    }
    expect(fake.sent.some((m) => m.type === 'modelMoved' && m.payload.final === true)).toBe(true);

    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 40.6502, lonDeg: -111.5002, ellipsoidHeightMeters: 2250 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: -10 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenCalledTimes(1);
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenCalledWith(40.6502, -111.5002, 2250, true);

    // Next non-drag update must NOT reuse the cleared pendingFinalMovePlacement flag
    fake.emitIncoming({
      schemaVersion: IPC_SCHEMA_VERSION,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 40.6502, lonDeg: -111.5002, ellipsoidHeightMeters: 2300 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: -10 }
        },
        flyTo: false
      }
    });
    await flushMicrotasks();
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(40.6502, -111.5002, 2300, false, undefined);

    app.dispose();
  });
});
