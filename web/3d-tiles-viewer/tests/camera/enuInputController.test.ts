import * as RealCesium from 'cesium';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { EnuInputController } from '../../src/camera/enuInputController';

function createMockViewer() {
  let lastView: {
    destination: RealCesium.Cartesian3;
    orientation: { direction: RealCesium.Cartesian3; up: RealCesium.Cartesian3 };
  } | null = null;

  const canvas = {
    addEventListener: vi.fn(),
    removeEventListener: vi.fn()
  };

  const viewer = {
    scene: {
      screenSpaceCameraController: { enableInputs: true },
      canvas
    },
    camera: {
      frustum: { fov: RealCesium.Math.toRadians(60) },
      setView: vi.fn((opts: typeof lastView) => {
        lastView = opts;
      })
    }
  };

  return {
    viewer: viewer as unknown as RealCesium.Viewer,
    getLastView: () => lastView
  };
}

describe('EnuInputController.setEnuOrigin', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.clearAllMocks();
  });

  it('preserves ECEF camera position and orientation within 1e-6 m when preserveWorldPose is true', () => {
    vi.stubGlobal('Cesium', RealCesium);
    vi.stubGlobal('window', {
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    });
    vi.stubGlobal('requestAnimationFrame', vi.fn(() => 1));
    vi.stubGlobal('cancelAnimationFrame', vi.fn());

    const { viewer, getLastView } = createMockViewer();
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    const beforeView = getLastView();
    expect(beforeView).not.toBeNull();
    const beforePos = RealCesium.Cartesian3.clone(beforeView!.destination);
    const beforeDir = RealCesium.Cartesian3.clone(beforeView!.orientation.direction);

    // Shift ENU origin ~150m East, ~220m North, +15m Up
    controller.setEnuOrigin(42.36206, -71.05705, 25, true);

    const afterView = getLastView();
    expect(afterView).not.toBeNull();

    const posDriftMeters = RealCesium.Cartesian3.distance(beforePos, afterView!.destination);
    const dirDot = RealCesium.Cartesian3.dot(beforeDir, afterView!.orientation.direction);

    expect(posDriftMeters).toBeLessThan(1e-6);
    expect(dirDot).toBeGreaterThan(1 - 1e-12);

    controller.dispose();
  });
});
