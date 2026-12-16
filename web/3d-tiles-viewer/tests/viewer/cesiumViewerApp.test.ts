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
  boundingSphere: { center: unknown; radius: number };
  readyEvent: { addEventListener: ReturnType<typeof vi.fn> };
  destroy: ReturnType<typeof vi.fn>;
  triggerReady: () => void;
}

function createFakeModel(radius = 25): FakeModel {
  const listeners: Array<() => void> = [];
  return {
    show: false,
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
});
