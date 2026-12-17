import { afterEach, describe, expect, it, vi } from 'vitest';
import { IPC_SCHEMA_VERSION, type ViewerMessage } from '../../src/contracts/ipc';
import { HostBridge, type HostTransport } from '../../src/host/hostBridge';
import { CesiumViewerApp, type ViewerUiElements } from '../../src/viewer/cesiumViewerApp';

const cameraControllerSpies = {
  setEnuOrigin: vi.fn(),
  flyToBoundingSphere: vi.fn(),
  setPlanView: vi.fn(),
  resetNorth: vi.fn()
};

vi.mock('../../src/camera/enuInputController', () => ({
  EnuInputController: vi.fn().mockImplementation(() => cameraControllerSpies)
}));

interface FakeModel {
  show: boolean;
  modelMatrix: unknown;
  boundingSphere: { center: unknown; radius: number };
  readyEvent: { addEventListener: ReturnType<typeof vi.fn> };
  destroy: ReturnType<typeof vi.fn>;
  triggerReady: () => void;
}

function createFakeModel(radius = 25): FakeModel {
  const listeners: Array<() => void> = [];
  return {
    show: false,
    modelMatrix: {},
    boundingSphere: { center: { x: 1, y: 2, z: 3 }, radius },
    readyEvent: {
      addEventListener: vi.fn((cb: () => void) => {
        listeners.push(cb);
      })
    },
    destroy: vi.fn(),
    triggerReady: () => {
      for (const cb of listeners) {
        cb();
      }
    }
  };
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
  const makeEl = () =>
    ({
      style: { display: '' },
      textContent: '',
      addEventListener: vi.fn()
    }) as unknown as HTMLElement;

  return {
    container: makeEl(),
    copyrightText: makeEl(),
    tilesBanner: makeEl(),
    planViewButton: makeEl() as unknown as HTMLButtonElement,
    resetNorthButton: makeEl() as unknown as HTMLButtonElement
  };
}

async function flushMicrotasks(): Promise<void> {
  await new Promise((resolve) => setTimeout(resolve, 0));
}

describe('CesiumViewerApp', () => {
  afterEach(() => {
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

    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenCalledWith(40.7128, -74.006, 15, true);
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
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(42.361, -71.059, 20, true);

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
    expect(cameraControllerSpies.setEnuOrigin).toHaveBeenLastCalledWith(42.362, -71.058, 22, true);
  });
});
