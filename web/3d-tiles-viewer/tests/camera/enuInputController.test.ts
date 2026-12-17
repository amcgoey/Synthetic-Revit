import * as RealCesium from 'cesium';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { EnuInputController } from '../../src/camera/enuInputController';

function createMockViewer(width = 1600, height = 900) {
  let lastView: {
    destination: RealCesium.Cartesian3;
    orientation: { direction: RealCesium.Cartesian3; up: RealCesium.Cartesian3 };
  } | null = null;

  const canvas = {
    clientWidth: width,
    clientHeight: height,
    width,
    height,
    addEventListener: vi.fn(),
    removeEventListener: vi.fn()
  };

  const frustum = {
    fov: RealCesium.Math.toRadians(60),
    aspectRatio: width / height,
    near: 1.0
  };

  const viewer = {
    scene: {
      screenSpaceCameraController: { enableInputs: true },
      canvas
    },
    camera: {
      frustum,
      setView: vi.fn((opts: typeof lastView) => {
        lastView = opts;
      })
    }
  };

  return {
    viewer: viewer as unknown as RealCesium.Viewer,
    canvas,
    frustum,
    getLastView: () => lastView
  };
}

describe('EnuInputController', () => {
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

  it('applies setCamera pose and aspect-aware HFOV/VFOV stably across viewport resize and preservePosition', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const windowListeners = new Map<string, Array<() => void>>();
    vi.stubGlobal('window', {
      addEventListener: vi.fn((type: string, cb: () => void) => {
        const list = windowListeners.get(type) ?? [];
        list.push(cb);
        windowListeners.set(type, list);
      }),
      removeEventListener: vi.fn((type: string, cb: () => void) => {
        const list = windowListeners.get(type) ?? [];
        windowListeners.set(
          type,
          list.filter((fn) => fn !== cb)
        );
      })
    });
    vi.stubGlobal('requestAnimationFrame', vi.fn(() => 1));
    vi.stubGlobal('cancelAnimationFrame', vi.fn());

    const { viewer, canvas, frustum, getLastView } = createMockViewer(1600, 900);
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    // 1. Landscape (16:9) HFOV = 70 deg -> Cesium max-axis fov === 70 deg
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 10, north: -25, up: 8 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 40,
      fovMode: 'hfov',
      projection: 'threePoint',
      verticalShiftRad: 0,
      orthoWidthMeters: 50,
      preservePosition: false
    });

    expect(RealCesium.Math.toDegrees(frustum.fov)).toBeCloseTo(70, 6);
    expect(frustum.near).toBeCloseTo(0.1, 6);
    const poseAfterFullSet = RealCesium.Cartesian3.clone(getLastView()!.destination);

    // 2. Resize to portrait (9:16) while in HFOV mode -> Cesium max-axis fov becomes VFOV = 2*atan(tan(70/2)/(9/16))
    canvas.clientWidth = 900;
    canvas.clientHeight = 1600;
    for (const cb of windowListeners.get('resize') ?? []) cb();

    const expectedPortraitFovDeg = RealCesium.Math.toDegrees(
      2 * Math.atan(Math.tan(RealCesium.Math.toRadians(70) / 2) / (9 / 16))
    );
    expect(RealCesium.Math.toDegrees(frustum.fov)).toBeCloseTo(expectedPortraitFovDeg, 6);

    // 3. Switch to VFOV mode with preservePosition: true -> camera position must not change
    canvas.clientWidth = 1600;
    canvas.clientHeight = 900;
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 999, north: 999, up: 999 },
        forwardEnu: { east: 1, north: 0, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 40,
      fovMode: 'vfov',
      projection: 'threePoint',
      verticalShiftRad: 0,
      orthoWidthMeters: 50,
      preservePosition: true
    });

    const expectedLandscapeVfovAsHfovDeg = RealCesium.Math.toDegrees(
      2 * Math.atan(Math.tan(RealCesium.Math.toRadians(40) / 2) * (16 / 9))
    );
    expect(RealCesium.Math.toDegrees(frustum.fov)).toBeCloseTo(expectedLandscapeVfovAsHfovDeg, 6);
    expect(RealCesium.Cartesian3.distance(poseAfterFullSet, getLastView()!.destination)).toBeLessThan(1e-9);

    // 4. Resize back to portrait in VFOV mode -> Cesium max-axis fov === 40 deg
    canvas.clientWidth = 900;
    canvas.clientHeight = 1600;
    for (const cb of windowListeners.get('resize') ?? []) cb();
    expect(RealCesium.Math.toDegrees(frustum.fov)).toBeCloseTo(40, 6);

    controller.dispose();
    expect(windowListeners.get('resize')).toHaveLength(0);
  });
});
