import * as RealCesium from 'cesium';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { CameraChangedPayload } from '../../src/contracts/ipc';
import { EnuInputController } from '../../src/camera/enuInputController';
import { ShiftPerspectiveFrustum } from '../../src/camera/shiftPerspectiveFrustum';

function createInteractiveHarness(width = 1600, height = 900) {
  let lastView: {
    destination: RealCesium.Cartesian3;
    orientation: { direction: RealCesium.Cartesian3; up: RealCesium.Cartesian3 };
  } | null = null;

  const canvasListeners = new Map<string, Array<(e: unknown) => void>>();
  const windowListeners = new Map<string, Array<(e: unknown) => void>>();
  let rafCallback: ((nowMs: number) => void) | null = null;

  const canvas = {
    clientWidth: width,
    clientHeight: height,
    width,
    height,
    focus: vi.fn(),
    addEventListener: vi.fn((type: string, cb: (e: unknown) => void) => {
      const list = canvasListeners.get(type) ?? [];
      list.push(cb);
      canvasListeners.set(type, list);
    }),
    removeEventListener: vi.fn((type: string, cb: (e: unknown) => void) => {
      const list = canvasListeners.get(type) ?? [];
      canvasListeners.set(
        type,
        list.filter((fn) => fn !== cb)
      );
    })
  };

  vi.stubGlobal('window', {
    addEventListener: vi.fn((type: string, cb: (e: unknown) => void) => {
      const list = windowListeners.get(type) ?? [];
      list.push(cb);
      windowListeners.set(type, list);
    }),
    removeEventListener: vi.fn((type: string, cb: (e: unknown) => void) => {
      const list = windowListeners.get(type) ?? [];
      windowListeners.set(
        type,
        list.filter((fn) => fn !== cb)
      );
    })
  });

  vi.stubGlobal(
    'requestAnimationFrame',
    vi.fn((cb: (nowMs: number) => void) => {
      rafCallback = cb;
      return 1;
    })
  );
  vi.stubGlobal('cancelAnimationFrame', vi.fn());

  const viewer = {
    scene: {
      screenSpaceCameraController: { enableInputs: true },
      canvas
    },
    camera: {
      frustum: new RealCesium.PerspectiveFrustum({
        fov: RealCesium.Math.toRadians(60),
        aspectRatio: width / height,
        near: 1.0,
        far: 500000000
      }) as RealCesium.PerspectiveFrustum | RealCesium.OrthographicFrustum,
      setView: vi.fn((opts: typeof lastView) => {
        lastView = opts;
      })
    }
  };

  return {
    viewer: viewer as unknown as RealCesium.Viewer,
    rawViewer: viewer,
    canvas,
    canvasListeners,
    windowListeners,
    emitCanvas(type: string, event: unknown) {
      for (const cb of canvasListeners.get(type) ?? []) cb(event);
    },
    emitWindow(type: string, event: unknown) {
      for (const cb of windowListeners.get(type) ?? []) cb(event);
    },
    stepRaf(nowMs: number) {
      const cb = rafCallback;
      rafCallback = null;
      cb?.(nowMs);
    },
    getLastView: () => lastView
  };
}

describe('EnuInputController', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
    vi.clearAllMocks();
  });

  it('preserves ECEF camera position and orientation within 1e-6 m when preserveWorldPose is true', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, getLastView } = createInteractiveHarness();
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
    const { viewer, rawViewer, canvas, windowListeners, emitWindow, getLastView } =
      createInteractiveHarness(1600, 900);
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    // 1. Landscape (16:9) HFOV = 70 deg -> ShiftPerspectiveFrustum with verticalShiftRad = 0, near = 0.1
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

    expect(rawViewer.camera.frustum).toBeInstanceOf(ShiftPerspectiveFrustum);
    const shiftFrustum = rawViewer.camera.frustum as ShiftPerspectiveFrustum;
    expect(shiftFrustum.verticalShiftRad).toBe(0);
    expect(RealCesium.Math.toDegrees(shiftFrustum.fov!)).toBeCloseTo(70, 6);
    expect(shiftFrustum.near).toBeCloseTo(0.1, 6);
    const poseAfterFullSet = RealCesium.Cartesian3.clone(getLastView()!.destination);

    // 2. Resize to portrait (9:16) while in HFOV mode -> Cesium max-axis fov becomes VFOV = 2*atan(tan(70/2)/(9/16))
    canvas.clientWidth = 900;
    canvas.clientHeight = 1600;
    emitWindow('resize', {});

    const expectedPortraitFovDeg = RealCesium.Math.toDegrees(
      2 * Math.atan(Math.tan(RealCesium.Math.toRadians(70) / 2) / (9 / 16))
    );
    expect(RealCesium.Math.toDegrees(shiftFrustum.fov!)).toBeCloseTo(expectedPortraitFovDeg, 6);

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
    expect(RealCesium.Math.toDegrees(shiftFrustum.fov!)).toBeCloseTo(expectedLandscapeVfovAsHfovDeg, 6);
    expect(RealCesium.Cartesian3.distance(poseAfterFullSet, getLastView()!.destination)).toBeLessThan(1e-9);

    // 4. Resize back to portrait in VFOV mode -> Cesium max-axis fov === 40 deg
    canvas.clientWidth = 900;
    canvas.clientHeight = 1600;
    emitWindow('resize', {});
    expect(RealCesium.Math.toDegrees(shiftFrustum.fov!)).toBeCloseTo(40, 6);

    controller.dispose();
    expect(windowListeners.get('resize')).toHaveLength(0);
  });

  it('locks twoPoint pitchRad === 0 across look drag, orbit, setPlanView, setEnuOrigin, and nadir/zenith upEnu fallback', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, rawViewer, emitCanvas, emitWindow } = createInteractiveHarness(1600, 900);
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    // 1. Enter twoPoint from nadir vector (0, 0, -1) with upEnu = (1, 0, 0) -> heading = pi/2 (East), pitch = 0
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 10, north: 20, up: 15 },
        forwardEnu: { east: 0, north: 0, up: -1 },
        upEnu: { east: 1, north: 0, up: 0 }
      },
      hfovDeg: 70,
      vfovDeg: 45,
      fovMode: 'hfov',
      projection: 'twoPoint',
      verticalShiftRad: -0.3,
      orthoWidthMeters: 50,
      preservePosition: false
    });

    expect(controller.getActiveProjection()).toBe('twoPoint');
    expect(controller.getPose().pitchRad).toBe(0);
    expect(controller.getPose().headingRad).toBeCloseTo(Math.PI / 2, 9);
    expect(controller.getVerticalShiftRad()).toBeCloseTo(-0.3, 9);
    expect(rawViewer.camera.frustum).toBeInstanceOf(ShiftPerspectiveFrustum);
    const shiftFrustum = rawViewer.camera.frustum as ShiftPerspectiveFrustum;
    expect(shiftFrustum.near).toBeCloseTo(0.1, 9);
    expect(shiftFrustum.yOffset).toBeCloseTo(0.1 * Math.tan(-0.3), 9);

    // 2. Left-drag look (Enscape): vertical drag maps to verticalShiftRad clamped [-pi/4, +pi/4] while pitch stays 0
    emitCanvas('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 400, clientY: 300, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 450, clientY: 200 }); // dy = -100 -> shift += 0.4 -> +0.1
    emitWindow('pointerup', { pointerId: 1, pointerType: 'mouse' });

    expect(controller.getPose().pitchRad).toBe(0);
    expect(controller.getVerticalShiftRad()).toBeCloseTo(0.1, 6);
    expect(shiftFrustum.verticalShiftRad).toBeCloseTo(0.1, 6);

    // Extreme upward drag clamps at +pi/4
    emitCanvas('pointerdown', { button: 0, pointerId: 2, pointerType: 'mouse', clientX: 400, clientY: 500, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 2, pointerType: 'mouse', clientX: 400, clientY: 0 });
    emitWindow('pointerup', { pointerId: 2, pointerType: 'mouse' });
    expect(controller.getPose().pitchRad).toBe(0);
    expect(controller.getVerticalShiftRad()).toBeCloseTo(Math.PI / 4, 9);

    // 3. Right-drag orbit (Enscape): pitch stays strictly 0 despite large vertical dy
    const headingBeforeOrbit = controller.getPose().headingRad;
    emitCanvas('pointerdown', { button: 2, pointerId: 3, pointerType: 'mouse', clientX: 400, clientY: 300, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 3, pointerType: 'mouse', clientX: 500, clientY: 120 });
    emitWindow('pointerup', { pointerId: 3, pointerType: 'mouse' });
    expect(controller.getPose().pitchRad).toBe(0);
    expect(controller.getPose().headingRad).not.toBeCloseTo(headingBeforeOrbit, 3);

    // 4. setPlanView in twoPoint keeps horizon level (pitchRad === 0)
    controller.setPlanView();
    expect(controller.getActiveProjection()).toBe('twoPoint');
    expect(controller.getPose().pitchRad).toBe(0);

    // 5. setEnuOrigin(..., preserveWorldPose: true) preserves pitchRad === 0 and verticalShiftRad
    controller.setEnuOrigin(42.36206, -71.05705, 25, true);
    expect(controller.getPose().pitchRad).toBe(0);
    expect(controller.getVerticalShiftRad()).toBeCloseTo(Math.PI / 4, 9);
    expect(rawViewer.camera.frustum).toBeInstanceOf(ShiftPerspectiveFrustum);

    controller.dispose();
  });

  it('implements orthographic frustum width zoom via wheel, W/S keys, and flyToBoundingSphere, and restores near === 0.1 on switch back', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, rawViewer, emitCanvas, emitWindow, stepRaf, getLastView } =
      createInteractiveHarness(1600, 900);
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    // 1. Switch to Orthographic (width clamped [1, 50000], near = 0.1, far = 500000000)
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 20, north: -40, up: 30 },
        forwardEnu: { east: 0, north: 0.8, up: -0.6 },
        upEnu: { east: 0, north: 0.6, up: 0.8 }
      },
      hfovDeg: 70,
      vfovDeg: 45,
      fovMode: 'hfov',
      projection: 'orthographic',
      verticalShiftRad: 0,
      orthoWidthMeters: 100,
      preservePosition: false
    });

    expect(controller.getActiveProjection()).toBe('orthographic');
    expect(rawViewer.camera.frustum).toBeInstanceOf(RealCesium.OrthographicFrustum);
    const orthoFrustum = rawViewer.camera.frustum as RealCesium.OrthographicFrustum;
    expect(orthoFrustum.near).toBeCloseTo(0.1, 9);
    expect(orthoFrustum.far).toBeCloseTo(500000000, 3);
    expect(orthoFrustum.width).toBeCloseTo(100, 9);

    const posBeforeZoom = RealCesium.Cartesian3.clone(getLastView()!.destination);

    // 2. Wheel zoom scales width without dollying position
    emitCanvas('wheel', { deltaY: -120, preventDefault: vi.fn() });
    expect(orthoFrustum.width!).toBeLessThan(100);
    expect(RealCesium.Cartesian3.distance(posBeforeZoom, getLastView()!.destination)).toBeLessThan(1e-9);

    const widthAfterWheelIn = orthoFrustum.width!;
    emitCanvas('wheel', { deltaY: 120, preventDefault: vi.fn() });
    expect(orthoFrustum.width!).toBeCloseTo(100, 6);
    expect(orthoFrustum.width!).toBeGreaterThan(widthAfterWheelIn);

    // 3. W/S keys scale width without dollying position along forward
    stepRaf(1000);
    emitWindow('keydown', { code: 'KeyW' });
    stepRaf(1100); // dt = 0.1 s
    emitWindow('keyup', { code: 'KeyW' });
    expect(orthoFrustum.width!).toBeLessThan(100);
    expect(RealCesium.Cartesian3.distance(posBeforeZoom, getLastView()!.destination)).toBeLessThan(1e-9);

    const widthAfterW = orthoFrustum.width!;
    emitWindow('keydown', { code: 'KeyS' });
    stepRaf(1200);
    emitWindow('keyup', { code: 'KeyS' });
    expect(orthoFrustum.width!).toBeGreaterThan(widthAfterW);
    expect(RealCesium.Cartesian3.distance(posBeforeZoom, getLastView()!.destination)).toBeLessThan(1e-9);

    // 4. flyToBoundingSphere scales orthographic width to frame sphere safely without clipping
    const originEcef = RealCesium.Cartesian3.fromDegrees(-71.0588801, 42.3600825, 10);
    controller.flyToBoundingSphere(originEcef, 30);
    expect(orthoFrustum.width!).toBeGreaterThan(60);
    const distanceFromCenter = RealCesium.Cartesian3.distance(originEcef, getLastView()!.destination);
    expect(distanceFromCenter).toBeGreaterThan(30 + orthoFrustum.near);

    // 5. Switching orthographic -> twoPoint with preservePosition: true restores ShiftPerspectiveFrustum with near === 0.1
    const posBeforeSwitchBack = RealCesium.Cartesian3.clone(getLastView()!.destination);
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 999, north: 999, up: 999 },
        forwardEnu: { east: 1, north: 0, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 45,
      fovMode: 'hfov',
      projection: 'twoPoint',
      verticalShiftRad: 0.2,
      orthoWidthMeters: 100,
      preservePosition: true
    });

    expect(controller.getActiveProjection()).toBe('twoPoint');
    expect(rawViewer.camera.frustum).toBeInstanceOf(ShiftPerspectiveFrustum);
    const restoredFrustum = rawViewer.camera.frustum as ShiftPerspectiveFrustum;
    expect(restoredFrustum.near).toBeCloseTo(0.1, 9);
    expect(restoredFrustum.verticalShiftRad).toBeCloseTo(0.2, 9);
    expect(controller.getPose().pitchRad).toBe(0);
    expect(RealCesium.Cartesian3.distance(posBeforeSwitchBack, getLastView()!.destination)).toBeLessThan(1e-9);

    controller.dispose();
  });

  it('debounces user-input cameraChanged (~150ms) across drag, wheel, and WASD keys with verticalShiftRad and orthoWidthMeters', () => {
    vi.useFakeTimers();
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, emitCanvas, emitWindow, stepRaf } = createInteractiveHarness(1600, 900);
    const emitted: CameraChangedPayload[] = [];

    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10, {
      onUserCameraChanged: (payload) => emitted.push(payload)
    });

    // No emission on construction
    vi.advanceTimersByTime(500);
    expect(emitted).toHaveLength(0);

    // Rapid mouse drag events coalesce into a single debounced cameraChanged after 150ms
    emitCanvas('pointerdown', { button: 2, pointerId: 1, pointerType: 'mouse', clientX: 400, clientY: 300, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 420, clientY: 290 });
    vi.advanceTimersByTime(80);
    expect(emitted).toHaveLength(0);
    emitWindow('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 460, clientY: 270 });
    emitWindow('pointerup', { pointerId: 1, pointerType: 'mouse' });
    vi.advanceTimersByTime(100);
    expect(emitted).toHaveLength(0);
    vi.advanceTimersByTime(60);
    expect(emitted).toHaveLength(1);
    expect(emitted[0].verticalShiftRad).toBe(0);
    expect(emitted[0].orthoWidthMeters).toBeGreaterThan(0);

    // Wheel zoom in orthographic mode emits debounced cameraChanged with updated orthoWidthMeters
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 0, north: -40, up: 20 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 45,
      fovMode: 'hfov',
      projection: 'orthographic',
      verticalShiftRad: 0,
      orthoWidthMeters: 100,
      preservePosition: false
    });
    vi.advanceTimersByTime(300);
    expect(emitted).toHaveLength(1);

    emitCanvas('wheel', { deltaY: -120, preventDefault: vi.fn() });
    vi.advanceTimersByTime(150);
    expect(emitted).toHaveLength(2);
    expect(emitted[1].orthoWidthMeters).toBeLessThan(100);

    // WASD movement triggers debounced cameraChanged
    stepRaf(1000);
    emitWindow('keydown', { code: 'KeyD' });
    stepRaf(1100);
    emitWindow('keyup', { code: 'KeyD' });
    vi.advanceTimersByTime(150);
    expect(emitted).toHaveLength(3);

    controller.dispose();
  });

  it('suppresses cameraChanged on programmatic setCamera, setEnuOrigin, flyToBoundingSphere, setPlanView, and resetNorth and cancels pending debounce', () => {
    vi.useFakeTimers();
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, emitCanvas, emitWindow } = createInteractiveHarness(1600, 900);
    const emitted: CameraChangedPayload[] = [];

    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10, {
      onUserCameraChanged: (payload) => emitted.push(payload)
    });

    // Programmatic operations must emit 0 cameraChanged events
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 10, north: -25, up: 8 },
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
    });
    controller.setEnuOrigin(42.362, -71.057, 15, true);
    const originEcef = RealCesium.Cartesian3.fromDegrees(-71.057, 42.362, 15);
    controller.flyToBoundingSphere(originEcef, 25);
    controller.setPlanView();
    controller.resetNorth();

    vi.advanceTimersByTime(500);
    expect(emitted).toHaveLength(0);

    // Pending user-input debounce is cancelled when programmatic Reset (setCamera) arrives before debounce elapses
    emitCanvas('pointerdown', { button: 2, pointerId: 1, pointerType: 'mouse', clientX: 200, clientY: 200, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 260, clientY: 180 });
    emitWindow('pointerup', { pointerId: 1, pointerType: 'mouse' });
    vi.advanceTimersByTime(50);

    controller.applySetCamera({
      pose: {
        positionEnu: { east: 10, north: -25, up: 8 },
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
    });

    vi.advanceTimersByTime(500);
    expect(emitted).toHaveLength(0);

    controller.dispose();
  });

  it('captures exact cameraState snapshot across threePoint, twoPoint, and orthographic modes', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer } = createInteractiveHarness(1600, 800); // 2:1 aspect ratio
    const controller = new EnuInputController(viewer, 42.3601, -71.0589, 0);

    // 1. Two-Point mode with explicit HFOV=90 deg at 2:1 aspect -> VFOV = 2*atan(0.5) = 53.13010235 deg
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 12.5, north: -34.0, up: 8.25 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 90,
      vfovDeg: 45,
      fovMode: 'hfov',
      projection: 'twoPoint',
      verticalShiftRad: 0.28,
      orthoWidthMeters: 75,
      preservePosition: false
    });

    const twoPointState = controller.getCameraState();
    expect(twoPointState.pose.positionEnu).toEqual({ east: 12.5, north: -34.0, up: 8.25 });
    expect(twoPointState.pose.forwardEnu.north).toBeCloseTo(1, 6);
    expect(twoPointState.pose.forwardEnu.up).toBeCloseTo(0, 6);
    expect(twoPointState.pose.upEnu.up).toBeCloseTo(1, 6);
    expect(twoPointState.hfovDeg).toBeCloseTo(90, 6);
    expect(twoPointState.vfovDeg).toBeCloseTo(53.13010235415598, 6);
    expect(twoPointState.projection).toBe('twoPoint');
    expect(twoPointState.verticalShiftRad).toBeCloseTo(0.28, 6);
    expect(twoPointState.orthoWidthMeters).toBeCloseTo(75, 6);

    // 2. VFOV mode derives HFOV from aspect ratio (VFOV = 53.13010235 deg at 2:1 -> HFOV = 90 deg)
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 12.5, north: -34.0, up: 8.25 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 53.13010235415598,
      fovMode: 'vfov',
      projection: 'threePoint',
      verticalShiftRad: 0,
      orthoWidthMeters: 75,
      preservePosition: true
    });

    const vfovState = controller.getCameraState();
    expect(vfovState.projection).toBe('threePoint');
    expect(vfovState.verticalShiftRad).toBe(0);
    expect(vfovState.vfovDeg).toBeCloseTo(53.13010235415598, 6);
    expect(vfovState.hfovDeg).toBeCloseTo(90, 6);

    // 3. Orthographic mode preserves orthoWidthMeters and resets verticalShiftRad to 0
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 12.5, north: -34.0, up: 8.25 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 45,
      fovMode: 'hfov',
      projection: 'orthographic',
      verticalShiftRad: 0.2,
      orthoWidthMeters: 142.5,
      preservePosition: true
    });

    const orthoState = controller.getCameraState();
    expect(orthoState.projection).toBe('orthographic');
    expect(orthoState.verticalShiftRad).toBe(0);
    expect(orthoState.orthoWidthMeters).toBeCloseTo(142.5, 6);

    controller.dispose();
  });

  it('implements Enscape navigation: RMB surface-picked orbit, Double-click LMB teleport, Arrow+Ctrl/Shift speed, RMB threshold, and blur cleanup', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, rawViewer, emitCanvas, emitWindow, stepRaf } = createInteractiveHarness(1600, 900);

    const originEcef = RealCesium.Cartesian3.fromDegrees(-71.0588801, 42.3600825, 10);
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(originEcef);
    const pickedSurfaceEnu = { east: 15, north: 20, up: 5 };
    const pickedSurfaceEcef = RealCesium.Matrix4.multiplyByPoint(
      enuToFixed,
      new RealCesium.Cartesian3(pickedSurfaceEnu.east, pickedSurfaceEnu.north, pickedSurfaceEnu.up),
      new RealCesium.Cartesian3()
    );
    (rawViewer.scene as unknown as Record<string, unknown>).pickPositionSupported = true;
    (rawViewer.scene as unknown as Record<string, unknown>).pickPosition = vi.fn(() => pickedSurfaceEcef);

    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 0, north: -20, up: 5 },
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
    });

    // 1. RMB orbit around off-axis picked surface preserves distance to pivot with zero snap/jump
    const beforeOrbit = controller.getPose();
    const distBefore = Math.hypot(
      beforeOrbit.position.east - pickedSurfaceEnu.east,
      beforeOrbit.position.north - pickedSurfaceEnu.north,
      beforeOrbit.position.up - pickedSurfaceEnu.up
    );
    emitCanvas('pointerdown', { button: 2, pointerId: 10, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 10, pointerType: 'mouse', clientX: 560, clientY: 450 });
    emitWindow('pointerup', { pointerId: 10, pointerType: 'mouse' });
    const afterOrbit = controller.getPose();
    const distAfter = Math.hypot(
      afterOrbit.position.east - pickedSurfaceEnu.east,
      afterOrbit.position.north - pickedSurfaceEnu.north,
      afterOrbit.position.up - pickedSurfaceEnu.up
    );
    expect(distAfter).toBeCloseTo(distBefore, 5);
    expect(afterOrbit.headingRad).toBeGreaterThan(beforeOrbit.headingRad);

    // 2. RMB threshold (drawLotBoundary): <= 4px movement does NOT rotate camera; > 4px starts orbiting
    controller.setRightDragThresholdPx(4);
    const headingBeforeSmallRmb = controller.getPose().headingRad;
    emitCanvas('pointerdown', { button: 2, pointerId: 11, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 11, pointerType: 'mouse', clientX: 503, clientY: 450 });
    emitWindow('pointerup', { pointerId: 11, pointerType: 'mouse' });
    expect(controller.getPose().headingRad).toBeCloseTo(headingBeforeSmallRmb, 9);
    controller.setRightDragThresholdPx(0);

    // 3. Double-click LMB teleports closer to picked surface
    const distBeforeTeleport = Math.hypot(
      controller.getPose().position.east - pickedSurfaceEnu.east,
      controller.getPose().position.north - pickedSurfaceEnu.north,
      controller.getPose().position.up - pickedSurfaceEnu.up
    );
    emitCanvas('dblclick', { button: 0, clientX: 500, clientY: 450, preventDefault: vi.fn() });
    const distAfterTeleport = Math.hypot(
      controller.getPose().position.east - pickedSurfaceEnu.east,
      controller.getPose().position.north - pickedSurfaceEnu.north,
      controller.getPose().position.up - pickedSurfaceEnu.up
    );
    expect(distAfterTeleport).toBeLessThan(distBeforeTeleport * 0.5);

    // 4. ArrowUp + Shift+Ctrl moves faster than ArrowUp alone, and window blur clears held keys
    stepRaf(1000);
    const posBeforeArrow = { ...controller.getPose().position };
    emitWindow('keydown', { code: 'ArrowUp' });
    stepRaf(1100);
    const distBase = Math.hypot(
      controller.getPose().position.east - posBeforeArrow.east,
      controller.getPose().position.north - posBeforeArrow.north,
      controller.getPose().position.up - posBeforeArrow.up
    );
    emitWindow('keydown', { code: 'ShiftLeft' });
    emitWindow('keydown', { code: 'ControlLeft' });
    const posBeforeFast = { ...controller.getPose().position };
    stepRaf(1200);
    const distFast = Math.hypot(
      controller.getPose().position.east - posBeforeFast.east,
      controller.getPose().position.north - posBeforeFast.north,
      controller.getPose().position.up - posBeforeFast.up
    );
    expect(distFast).toBeGreaterThan(distBase * 10);

    // window blur clears stuck keys
    emitWindow('blur', {});
    const posAfterBlur = { ...controller.getPose().position };
    stepRaf(1300);
    expect(controller.getPose().position).toEqual(posAfterBlur);

    controller.dispose();
  });

  it('suppresses window contextmenu right after RMB pointerup and clears suppression after timer', () => {
    vi.useFakeTimers();
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, emitCanvas, emitWindow } = createInteractiveHarness(1600, 900);
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    // 1. Window contextmenu fired synchronously/immediately after RMB orbit pointerup is suppressed once
    emitCanvas('pointerdown', { button: 2, pointerId: 30, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 30, pointerType: 'mouse', clientX: 550, clientY: 450 });
    emitWindow('pointerup', { pointerId: 30, pointerType: 'mouse' });

    const preventImmediate = vi.fn();
    emitWindow('contextmenu', { preventDefault: preventImmediate });
    expect(preventImmediate).toHaveBeenCalledTimes(1);

    const preventSecond = vi.fn();
    emitWindow('contextmenu', { preventDefault: preventSecond });
    expect(preventSecond).not.toHaveBeenCalled();

    // 2. Suppression flag expires automatically after the 0ms timer if no contextmenu fires
    emitCanvas('pointerdown', { button: 2, pointerId: 31, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });
    emitWindow('pointerup', { pointerId: 31, pointerType: 'mouse' });
    vi.advanceTimersByTime(1);

    const preventAfterTimer = vi.fn();
    emitWindow('contextmenu', { preventDefault: preventAfterTimer });
    expect(preventAfterTimer).not.toHaveBeenCalled();

    // 3. Pending RMB drag (threshold > 0) released without orbiting also suppresses immediate window contextmenu
    controller.setRightDragThresholdPx(4);
    emitCanvas('pointerdown', { button: 2, pointerId: 32, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });
    emitWindow('pointerup', { pointerId: 32, pointerType: 'mouse' });

    const preventAfterPending = vi.fn();
    emitWindow('contextmenu', { preventDefault: preventAfterPending });
    expect(preventAfterPending).toHaveBeenCalledTimes(1);

    controller.dispose();
  });

  it('preserves prior off-axis targetEnu on fallback orbit when surface pick misses and no active model is loaded', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, rawViewer, emitCanvas, emitWindow } = createInteractiveHarness(1600, 900);

    const originEcef = RealCesium.Cartesian3.fromDegrees(-71.0588801, 42.3600825, 10);
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(originEcef);
    const offAxisPivot = { east: 30, north: 20, up: 5 };
    const offAxisPivotEcef = RealCesium.Matrix4.multiplyByPoint(
      enuToFixed,
      new RealCesium.Cartesian3(offAxisPivot.east, offAxisPivot.north, offAxisPivot.up),
      new RealCesium.Cartesian3()
    );

    const pickPosition = vi.fn<() => RealCesium.Cartesian3 | undefined>(() => offAxisPivotEcef);
    (rawViewer.scene as unknown as Record<string, unknown>).pickPositionSupported = true;
    (rawViewer.scene as unknown as Record<string, unknown>).pickPosition = pickPosition;

    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10, {
      hasActiveModel: () => false
    });
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 0, north: -20, up: 5 },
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
    });

    // Establish off-axis targetEnu via surface pick
    emitCanvas('pointerdown', { button: 2, pointerId: 40, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 40, pointerType: 'mouse', clientX: 540, clientY: 450 });
    emitWindow('pointerup', { pointerId: 40, pointerType: 'mouse' });

    const poseBeforeFallback = controller.getPose();
    const distBefore = Math.hypot(
      poseBeforeFallback.position.east - offAxisPivot.east,
      poseBeforeFallback.position.north - offAxisPivot.north,
      poseBeforeFallback.position.up - offAxisPivot.up
    );

    // Next RMB orbit misses surface (returns undefined) with no active model: must preserve offAxisPivot
    pickPosition.mockReturnValue(undefined);
    emitCanvas('pointerdown', { button: 2, pointerId: 41, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 41, pointerType: 'mouse', clientX: 600, clientY: 450 });
    emitWindow('pointerup', { pointerId: 41, pointerType: 'mouse' });

    const poseAfterFallback = controller.getPose();
    const distAfter = Math.hypot(
      poseAfterFallback.position.east - offAxisPivot.east,
      poseAfterFallback.position.north - offAxisPivot.north,
      poseAfterFallback.position.up - offAxisPivot.up
    );
    expect(distAfter).toBeCloseTo(distBefore, 5);
    expect(poseAfterFallback.headingRad).not.toBeCloseTo(poseBeforeFallback.headingRad, 3);

    controller.dispose();
  });

  it('ignores LMB pointerdown when leftDragEnabled is false without clobbering active or pending RMB pointerId', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, emitCanvas, emitWindow } = createInteractiveHarness(1600, 900);
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    controller.setPrimaryDragEnabled(false);
    controller.setRightDragThresholdPx(4);

    // Start pending RMB drag
    const headingStart = controller.getPose().headingRad;
    emitCanvas('pointerdown', { button: 2, pointerId: 50, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });

    // Intervening LMB pointerdown while leftDragEnabled === false must not clobber pointerId or pendingRightDragStart
    emitCanvas('pointerdown', { button: 0, pointerId: 51, pointerType: 'mouse', clientX: 100, clientY: 100, preventDefault: vi.fn() });

    // Exceed RMB threshold and orbit
    emitWindow('pointermove', { pointerId: 50, pointerType: 'mouse', clientX: 520, clientY: 450 });
    emitWindow('pointermove', { pointerId: 50, pointerType: 'mouse', clientX: 580, clientY: 450 });
    const headingMid = controller.getPose().headingRad;
    expect(headingMid).not.toBeCloseTo(headingStart, 3);

    // Another LMB pointerdown while actively orbiting must not clobber active RMB orbit
    emitCanvas('pointerdown', { button: 0, pointerId: 52, pointerType: 'mouse', clientX: 120, clientY: 120, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 50, pointerType: 'mouse', clientX: 640, clientY: 450 });
    expect(controller.getPose().headingRad).not.toBeCloseTo(headingMid, 3);

    emitWindow('pointerup', { pointerId: 50, pointerType: 'mouse' });
    controller.dispose();
  });

  it('focuses canvas on LMB pointerdown when leftDragEnabled is false without starting look or clobbering activePointerId', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, canvas, emitCanvas, emitWindow } = createInteractiveHarness(1600, 900);
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    controller.setPrimaryDragEnabled(false);

    // LMB pointerdown still restores keyboard focus without starting a look drag
    const poseBefore = controller.getPose();
    emitCanvas('pointerdown', { button: 0, pointerId: 60, pointerType: 'mouse', clientX: 300, clientY: 300, preventDefault: vi.fn() });
    expect(canvas.focus).toHaveBeenCalledWith({ preventScroll: true });

    emitWindow('pointermove', { pointerId: 60, pointerType: 'mouse', clientX: 400, clientY: 250 });
    expect(controller.getPose()).toEqual(poseBefore);

    // Active RMB orbit is not clobbered by a disabled LMB pointerdown, which still calls focus
    canvas.focus.mockClear();
    emitCanvas('pointerdown', { button: 2, pointerId: 61, pointerType: 'mouse', clientX: 500, clientY: 450, preventDefault: vi.fn() });
    emitCanvas('pointerdown', { button: 0, pointerId: 62, pointerType: 'mouse', clientX: 120, clientY: 120, preventDefault: vi.fn() });
    expect(canvas.focus).toHaveBeenCalledTimes(2);

    const headingBeforeMove = controller.getPose().headingRad;
    emitWindow('pointermove', { pointerId: 61, pointerType: 'mouse', clientX: 580, clientY: 450 });
    expect(controller.getPose().headingRad).not.toBeCloseTo(headingBeforeMove, 3);

    emitWindow('pointerup', { pointerId: 61, pointerType: 'mouse' });
    controller.dispose();
  });

  it('ignores touch and mismatched-pointerId pointercancel/pointerup during active mouse drag, and resets on matching pointercancel', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, emitCanvas, emitWindow } = createInteractiveHarness(1600, 900);
    const controller = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);

    emitCanvas('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 400, clientY: 300, preventDefault: vi.fn() });
    emitWindow('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 450, clientY: 300 });
    const headingAfterFirstMove = controller.getPose().headingRad;

    // Touch and mismatched pointerId pointercancel / pointerup must NOT abort the active drag
    emitWindow('pointercancel', { pointerId: 1, pointerType: 'touch' });
    emitWindow('pointercancel', { pointerId: 2, pointerType: 'mouse' });
    emitWindow('pointerup', { pointerId: 1, pointerType: 'touch' });
    emitWindow('pointerup', { pointerId: 2, pointerType: 'mouse' });

    emitWindow('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 520, clientY: 300 });
    const headingAfterSecondMove = controller.getPose().headingRad;
    expect(headingAfterSecondMove).not.toBeCloseTo(headingAfterFirstMove, 3);

    // Matching mouse pointercancel resets the drag
    emitWindow('pointercancel', { pointerId: 1, pointerType: 'mouse' });
    emitWindow('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 600, clientY: 300 });
    expect(controller.getPose().headingRad).toBeCloseTo(headingAfterSecondMove, 9);

    controller.dispose();
  });

  it('tracks modelOffsetDeltaEnu when preserveWorldPose is false and keeps world pose anchored on opposite-sign datum flips', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, getLastView } = createInteractiveHarness();
    const controller = new EnuInputController(viewer, 40.6461, -111.498, 0);

    // SurveyedAsl: origin at 0 m, model at +2200 m offset, camera 20 m above model (up = 2220 m)
    controller.applySetCamera({
      pose: {
        positionEnu: { east: 10, north: -40, up: 2220 },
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
    });
    const surveyedWorldPos = RealCesium.Cartesian3.clone(getLastView()!.destination);

    // 1. SurveyedAsl -> LocalReference flip: origin +2200 m, offsetDelta -2200 m -> ~0 m world jump
    // (tolerance 1e-3 m accounts for WGS84 geodetic curvature across 2,200 m vertical separation at 41 m horizontal offset)
    controller.setEnuOrigin(40.6461, -111.498, 2200, false, { east: 0, north: 0, up: -2200 });
    const localWorldPos = RealCesium.Cartesian3.clone(getLastView()!.destination);
    expect(RealCesium.Cartesian3.distance(surveyedWorldPos, localWorldPos)).toBeLessThan(1e-3);
    expect(controller.getPose().position).toEqual({ east: 10, north: -40, up: 20 });

    // 2. LocalReference -> SurveyedAsl flip: origin -2200 m, offsetDelta +2200 m -> ~0 m world jump
    controller.setEnuOrigin(40.6461, -111.498, 0, false, { east: 0, north: 0, up: 2200 });
    expect(RealCesium.Cartesian3.distance(surveyedWorldPos, getLastView()!.destination)).toBeLessThan(1e-3);
    expect(controller.getPose().position).toEqual({ east: 10, north: -40, up: 2220 });

    // 3. Within-mode LocalReference elevation lift (0 m -> 2200 m, no offset delta): camera lifts +2200 m
    controller.setEnuOrigin(40.6461, -111.498, 2200, false);
    const liftedDist = RealCesium.Cartesian3.distance(surveyedWorldPos, getLastView()!.destination);
    expect(liftedDist).toBeCloseTo(2200, 3);
    expect(controller.getPose().position).toEqual({ east: 10, north: -40, up: 2220 });

    // 4. SelectedLevel + horizontal offset shift tracks delta in ENU while preserving heading/pitch
    const headingBeforeShift = controller.getPose().headingRad;
    const pitchBeforeShift = controller.getPose().pitchRad;
    controller.setEnuOrigin(40.6461, -111.498, 2200, false, { east: 5, north: -3, up: -10 });
    expect(controller.getPose().position).toEqual({ east: 15, north: -43, up: 2210 });
    expect(controller.getPose().headingRad).toBeCloseTo(headingBeforeShift, 9);
    expect(controller.getPose().pitchRad).toBeCloseTo(pitchBeforeShift, 9);

    // 5. preserveWorldPose: true ignores modelOffsetDeltaEnu and locks world pose
    const lockedWorldPos = RealCesium.Cartesian3.clone(getLastView()!.destination);
    controller.setEnuOrigin(40.6461, -111.498, 2205, true, { east: 99, north: 99, up: 99 });
    expect(RealCesium.Cartesian3.distance(lockedWorldPos, getLastView()!.destination)).toBeLessThan(1e-6);

    controller.dispose();
  });
});
