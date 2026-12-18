import * as RealCesium from 'cesium';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { EnuInputController } from '../../src/camera/enuInputController';
import type { ModelPlacement } from '../../src/contracts/ipc';
import { InteractionToolController } from '../../src/viewer/interactionToolController';

function createDomStubEnvironment() {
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
    }),
    dispatch(type: string, event: unknown) {
      for (const fn of canvasListeners.get(type) ?? []) {
        fn(event as Event);
      }
    }
  };

  const windowStub = {
    addEventListener: vi.fn((type: string, fn: EventListener) => {
      if (!windowListeners.has(type)) windowListeners.set(type, new Set());
      windowListeners.get(type)!.add(fn);
    }),
    removeEventListener: vi.fn((type: string, fn: EventListener) => {
      windowListeners.get(type)?.delete(fn);
    }),
    dispatch(type: string, event: unknown) {
      for (const fn of windowListeners.get(type) ?? []) {
        fn(event as Event);
      }
    }
  };

  return { canvas, windowStub };
}

function makePlacement(latDeg = 42.3600825, lonDeg = -71.0588801, ellipsoidHeightMeters = 10): ModelPlacement {
  return {
    origin: { latDeg, lonDeg, ellipsoidHeightMeters },
    internalToEnuYawRad: 0,
    originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
  };
}

describe('InteractionToolController', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.clearAllMocks();
  });

  it('enforces mutual exclusion between navigate and moveModel and preserves RMB/MMB/wheel camera controls', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { canvas, windowStub } = createDomStubEnvironment();
    vi.stubGlobal('window', windowStub);
    vi.stubGlobal('requestAnimationFrame', vi.fn(() => 1));
    vi.stubGlobal('cancelAnimationFrame', vi.fn());

    let lastView: {
      destination: RealCesium.Cartesian3;
      orientation: { direction: RealCesium.Cartesian3; up: RealCesium.Cartesian3 };
    } | null = null;

    const viewer = {
      scene: {
        screenSpaceCameraController: { enableInputs: true },
        canvas,
        pickPositionSupported: true,
        pickPosition: vi.fn()
      },
      camera: {
        frustum: { fov: RealCesium.Math.toRadians(60) },
        setView: vi.fn((opts: typeof lastView) => {
          lastView = opts;
        }),
        getPickRay: vi.fn()
      }
    } as unknown as RealCesium.Viewer;

    const cameraController = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);
    const modeChanges: string[] = [];
    const toolController = new InteractionToolController(viewer, cameraController, {
      getPlacement: () => makePlacement(),
      onModelMoved: vi.fn(),
      onModeChanged: (m) => modeChanges.push(m)
    });

    expect(toolController.mode).toBe('navigate');
    toolController.setMode('moveModel');
    expect(toolController.mode).toBe('moveModel');
    expect(modeChanges).toEqual(['moveModel']);

    // Duplicate setMode is a no-op
    toolController.setMode('moveModel');
    expect(modeChanges).toEqual(['moveModel']);

    // LMB drag in moveModel mode must NOT look around
    const beforeLmb = RealCesium.Cartesian3.clone(lastView!.destination);
    const dirBeforeLmb = RealCesium.Cartesian3.clone(lastView!.orientation.direction);
    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 200, clientY: 200, preventDefault: vi.fn() });
    windowStub.dispatch('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 260, clientY: 220 });
    windowStub.dispatch('pointerup', { button: 0, pointerId: 1, pointerType: 'mouse' });
    expect(RealCesium.Cartesian3.distance(beforeLmb, lastView!.destination)).toBe(0);
    expect(RealCesium.Cartesian3.dot(dirBeforeLmb, lastView!.orientation.direction)).toBeCloseTo(1, 9);

    // RMB drag in moveModel mode MUST still orbit the camera (Enscape)
    const dirBeforeRmb = RealCesium.Cartesian3.clone(lastView!.orientation.direction);
    canvas.dispatch('pointerdown', { button: 2, pointerId: 2, pointerType: 'mouse', clientX: 200, clientY: 200, preventDefault: vi.fn() });
    windowStub.dispatch('pointermove', { pointerId: 2, pointerType: 'mouse', clientX: 250, clientY: 200 });
    windowStub.dispatch('pointerup', { button: 2, pointerId: 2, pointerType: 'mouse' });
    expect(RealCesium.Cartesian3.dot(dirBeforeRmb, lastView!.orientation.direction)).toBeLessThan(0.9999);

    // MMB drag in moveModel mode MUST still pan the camera
    const posBeforeMmb = RealCesium.Cartesian3.clone(lastView!.destination);
    canvas.dispatch('pointerdown', { button: 1, pointerId: 3, pointerType: 'mouse', clientX: 200, clientY: 200, preventDefault: vi.fn() });
    windowStub.dispatch('pointermove', { pointerId: 3, pointerType: 'mouse', clientX: 240, clientY: 200 });
    windowStub.dispatch('pointerup', { button: 1, pointerId: 3, pointerType: 'mouse' });
    expect(RealCesium.Cartesian3.distance(posBeforeMmb, lastView!.destination)).toBeGreaterThan(0.05);

    // Wheel in moveModel mode MUST still zoom
    const posBeforeWheel = RealCesium.Cartesian3.clone(lastView!.destination);
    canvas.dispatch('wheel', { deltaY: -120, preventDefault: vi.fn() });
    expect(RealCesium.Cartesian3.distance(posBeforeWheel, lastView!.destination)).toBeGreaterThan(0.5);

    toolController.dispose();
    cameraController.dispose();
  });

  it('freezes drag-start ENU plane and origin across drag moves and emits cumulative deltas', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { canvas, windowStub } = createDomStubEnvironment();
    vi.stubGlobal('window', windowStub);

    let activePlacement = makePlacement(42.3600825, -71.0588801, 10);
    const originEcef = RealCesium.Cartesian3.fromDegrees(
      activePlacement.origin.lonDeg,
      activePlacement.origin.latDeg,
      activePlacement.origin.ellipsoidHeightMeters
    );
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(originEcef);

    const enuPointToEcef = (e: number, n: number, u: number) =>
      RealCesium.Matrix4.multiplyByPoint(enuToFixed, new RealCesium.Cartesian3(e, n, u), new RealCesium.Cartesian3());
    const enuVecToEcef = (e: number, n: number, u: number) =>
      RealCesium.Matrix4.multiplyByPointAsVector(enuToFixed, new RealCesium.Cartesian3(e, n, u), new RealCesium.Cartesian3());

    // Ray mapping by clientX/clientY:
    // Start (x=100, y=100): hits (10, 20, 18) on the +18m roof plane
    // Move 1 (x=150, y=100): hits (22.5, 20, 18) -> delta (+12.5, 0)
    // Move 2 (x=150, y=80):  hits (22.5, 27.5, 18) -> delta (+12.5, +7.5)
    const rayForClient = (x: number, y: number) => {
      const targetEast = 10 + (x - 100) * 0.25;
      const targetNorth = 20 + (100 - y) * 0.375;
      const camOriginEnu = { east: targetEast, north: targetNorth - 40, up: 98 }; // 80m above +18m plane
      const dir = enuVecToEcef(0, 40, -80);
      RealCesium.Cartesian3.normalize(dir, dir);
      return new RealCesium.Ray(enuPointToEcef(camOriginEnu.east, camOriginEnu.north, camOriginEnu.up), dir);
    };

    const pickPosition = vi.fn(() => enuPointToEcef(10, 20, 18)); // +18m roof at drag start

    const viewer = {
      scene: {
        canvas,
        pickPositionSupported: true,
        pickPosition
      },
      camera: {
        getPickRay: vi.fn((pos: RealCesium.Cartesian2) => rayForClient(pos.x, pos.y))
      }
    } as unknown as RealCesium.Viewer;

    const cameraController = {
      setPrimaryDragEnabled: vi.fn(),
      setRightDragThresholdPx: vi.fn()
    } as unknown as EnuInputController;

    const movedEvents: Array<{ deltaEastMeters: number; deltaNorthMeters: number; final: boolean; wasDragging: boolean }> = [];
    const toolController = new InteractionToolController(viewer, cameraController, {
      getPlacement: () => activePlacement,
      onModelMoved: (deltaEastMeters, deltaNorthMeters, final) => {
        movedEvents.push({
          deltaEastMeters,
          deltaNorthMeters,
          final,
          wasDragging: toolController.isDraggingModel
        });
        // Simulate host shifting activePlacement mid-drag
        activePlacement = makePlacement(42.361, -71.057, 10);
      },
      onModeChanged: vi.fn()
    });

    toolController.setMode('moveModel');

    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 100, clientY: 100, preventDefault: vi.fn() });
    expect(toolController.isDraggingModel).toBe(true);
    expect(pickPosition).toHaveBeenCalledTimes(1);

    windowStub.dispatch('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 150, clientY: 100 });
    windowStub.dispatch('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 150, clientY: 80 });
    // pickPosition must NOT be re-invoked during pointermove (no roof/tree elevation jumps)
    expect(pickPosition).toHaveBeenCalledTimes(1);

    windowStub.dispatch('pointerup', { button: 0, pointerId: 1, pointerType: 'mouse' });
    expect(toolController.isDraggingModel).toBe(false);

    expect(movedEvents).toHaveLength(3);
    expect(movedEvents[0].deltaEastMeters).toBeCloseTo(12.5, 5);
    expect(movedEvents[0].deltaNorthMeters).toBeCloseTo(0, 5);
    expect(movedEvents[0].final).toBe(false);
    expect(movedEvents[0].wasDragging).toBe(true);

    expect(movedEvents[1].deltaEastMeters).toBeCloseTo(12.5, 5);
    expect(movedEvents[1].deltaNorthMeters).toBeCloseTo(7.5, 5);
    expect(movedEvents[1].final).toBe(false);

    expect(movedEvents[2].deltaEastMeters).toBeCloseTo(12.5, 5);
    expect(movedEvents[2].deltaNorthMeters).toBeCloseTo(7.5, 5);
    expect(movedEvents[2].final).toBe(true);
    expect(movedEvents[2].wasDragging).toBe(false);

    toolController.dispose();
  });

  it('falls back to placement plane when pickPosition is undefined, ignores zero-move click, and exits cleanly on Escape', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { canvas, windowStub } = createDomStubEnvironment();
    vi.stubGlobal('window', windowStub);

    const placement = makePlacement(42.3600825, -71.0588801, 10);
    const originEcef = RealCesium.Cartesian3.fromDegrees(
      placement.origin.lonDeg,
      placement.origin.latDeg,
      placement.origin.ellipsoidHeightMeters
    );
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(originEcef);

    const rayForClient = (x: number, y: number) => {
      const targetEast = (x - 100) * 0.5;
      const targetNorth = (100 - y) * 0.5;
      const origin = RealCesium.Matrix4.multiplyByPoint(
        enuToFixed,
        new RealCesium.Cartesian3(targetEast, targetNorth, 50),
        new RealCesium.Cartesian3()
      );
      const dir = RealCesium.Matrix4.multiplyByPointAsVector(
        enuToFixed,
        new RealCesium.Cartesian3(0, 0, -1),
        new RealCesium.Cartesian3()
      );
      return new RealCesium.Ray(origin, dir);
    };

    const viewer = {
      scene: {
        canvas,
        pickPositionSupported: true,
        pickPosition: vi.fn(() => undefined)
      },
      camera: {
        getPickRay: vi.fn((pos: RealCesium.Cartesian2) => rayForClient(pos.x, pos.y))
      }
    } as unknown as RealCesium.Viewer;

    const cameraController = {
      setPrimaryDragEnabled: vi.fn(),
      setRightDragThresholdPx: vi.fn()
    } as unknown as EnuInputController;

    const moved: Array<{ e: number; n: number; f: boolean }> = [];
    const modes: string[] = [];
    const toolController = new InteractionToolController(viewer, cameraController, {
      getPlacement: () => placement,
      onModelMoved: (e, n, f) => moved.push({ e, n, f }),
      onModeChanged: (m) => modes.push(m)
    });

    toolController.setMode('moveModel');

    // Click without moving -> no modelMoved emitted
    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 100, clientY: 100, preventDefault: vi.fn() });
    windowStub.dispatch('pointerup', { button: 0, pointerId: 1, pointerType: 'mouse' });
    expect(moved).toHaveLength(0);

    // Drag with fallback plane (pickPosition === undefined) then press Escape mid-drag
    canvas.dispatch('pointerdown', { button: 0, pointerId: 2, pointerType: 'mouse', clientX: 100, clientY: 100, preventDefault: vi.fn() });
    windowStub.dispatch('pointermove', { pointerId: 2, pointerType: 'mouse', clientX: 120, clientY: 100 });
    expect(moved).toHaveLength(1);
    expect(moved[0].e).toBeCloseTo(10, 5);
    expect(moved[0].f).toBe(false);

    windowStub.dispatch('keydown', { code: 'Escape', key: 'Escape' });
    expect(toolController.mode).toBe('navigate');
    expect(toolController.isDraggingModel).toBe(false);
    expect(moved).toHaveLength(2);
    expect(moved[1]).toEqual({ e: 0, n: 0, f: true });
    expect(modes).toEqual(['moveModel', 'navigate']);
    expect(cameraController.setPrimaryDragEnabled).toHaveBeenLastCalledWith(true);

    // Pressing Escape again while already in navigate is a no-op
    windowStub.dispatch('keydown', { code: 'Escape', key: 'Escape' });
    expect(modes).toEqual(['moveModel', 'navigate']);

    toolController.dispose();
  });

  it('supports drawLotBoundary with ENU-plane void fallback, <= 4px right-click guard, double-click/Finish, and Escape cancel', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { canvas, windowStub } = createDomStubEnvironment();
    vi.stubGlobal('window', windowStub);

    const placement = makePlacement(42.3600825, -71.0588801, 10);
    const originEcef = RealCesium.Cartesian3.fromDegrees(
      placement.origin.lonDeg,
      placement.origin.latDeg,
      placement.origin.ellipsoidHeightMeters
    );
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(originEcef);

    // Map clientX/clientY to ENU: east = (x - 100) * 0.5, north = (100 - y) * 0.5
    const rayForClient = (x: number, y: number) => {
      const targetEast = (x - 100) * 0.5;
      const targetNorth = (100 - y) * 0.5;
      const origin = RealCesium.Matrix4.multiplyByPoint(
        enuToFixed,
        new RealCesium.Cartesian3(targetEast, targetNorth, 50),
        new RealCesium.Cartesian3()
      );
      const dir = RealCesium.Matrix4.multiplyByPointAsVector(
        enuToFixed,
        new RealCesium.Cartesian3(0, 0, -1),
        new RealCesium.Cartesian3()
      );
      return new RealCesium.Ray(origin, dir);
    };

    // First vertex hits 3D Tiles via pickPosition; subsequent vertices return undefined (excised void) -> ENU plane fallback
    const pickPosition = vi
      .fn()
      .mockReturnValueOnce(
        RealCesium.Matrix4.multiplyByPoint(enuToFixed, new RealCesium.Cartesian3(0, 0, 5), new RealCesium.Cartesian3())
      )
      .mockReturnValue(undefined);

    const viewer = {
      scene: {
        canvas,
        pickPositionSupported: true,
        pickPosition
      },
      camera: {
        getPickRay: vi.fn((pos: RealCesium.Cartesian2) => rayForClient(pos.x, pos.y))
      }
    } as unknown as RealCesium.Viewer;

    const cameraController = {
      setPrimaryDragEnabled: vi.fn(),
      setRightDragThresholdPx: vi.fn()
    } as unknown as EnuInputController;

    const drawnPolygons: Array<Array<{ east: number; north: number }>> = [];
    const modes: string[] = [];
    const previews: Array<{ count: number; hasHover: boolean }> = [];

    const toolController = new InteractionToolController(viewer, cameraController, {
      getPlacement: () => placement,
      onModelMoved: vi.fn(),
      onModeChanged: (m) => modes.push(m),
      onLotBoundaryDrawn: (verts) => drawnPolygons.push(verts),
      onDrawPreviewChanged: (verts, hover) => previews.push({ count: verts.length, hasHover: hover !== null })
    });

    toolController.setMode('drawLotBoundary');
    expect(toolController.mode).toBe('drawLotBoundary');
    expect(cameraController.setPrimaryDragEnabled).toHaveBeenLastCalledWith(false);
    expect(canvas.style.cursor).toBe('crosshair');

    // Click 2 vertices
    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 100, clientY: 100, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 140, clientY: 100, detail: 1, preventDefault: vi.fn() });

    // Right-click <= 4px with < 3 vertices MUST stay in drawLotBoundary mode
    canvas.dispatch('pointerdown', { button: 2, pointerId: 2, pointerType: 'mouse', clientX: 150, clientY: 150, preventDefault: vi.fn() });
    windowStub.dispatch('pointerup', { button: 2, pointerId: 2, pointerType: 'mouse', clientX: 152, clientY: 151 });
    expect(toolController.mode).toBe('drawLotBoundary');
    expect(drawnPolygons).toHaveLength(0);

    // Click 3rd vertex (over void -> ENU fallback: x=140, y=60 => east=20, north=20)
    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 140, clientY: 60, detail: 1, preventDefault: vi.fn() });

    // Right-drag > 4px (orbit) MUST NOT finish drawing
    canvas.dispatch('pointerdown', { button: 2, pointerId: 3, pointerType: 'mouse', clientX: 200, clientY: 200, preventDefault: vi.fn() });
    windowStub.dispatch('pointerup', { button: 2, pointerId: 3, pointerType: 'mouse', clientX: 210, clientY: 200 });
    expect(toolController.mode).toBe('drawLotBoundary');
    expect(drawnPolygons).toHaveLength(0);

    // Right-click <= 4px (exact 4px: dx=3, dy=4 -> 5px > 4; dx=4, dy=0 -> 4px <= 4) finishes cleanly
    canvas.dispatch('pointerdown', { button: 2, pointerId: 4, pointerType: 'mouse', clientX: 200, clientY: 200, preventDefault: vi.fn() });
    windowStub.dispatch('pointerup', { button: 2, pointerId: 4, pointerType: 'mouse', clientX: 204, clientY: 200 });

    expect(toolController.mode).toBe('navigate');
    expect(cameraController.setPrimaryDragEnabled).toHaveBeenLastCalledWith(true);
    expect(drawnPolygons).toHaveLength(1);
    expect(drawnPolygons[0]).toHaveLength(3);
    expect(drawnPolygons[0][0].east).toBeCloseTo(0, 5);
    expect(drawnPolygons[0][0].north).toBeCloseTo(0, 5);
    expect(drawnPolygons[0][1].east).toBeCloseTo(20, 5);
    expect(drawnPolygons[0][1].north).toBeCloseTo(0, 5);
    expect(drawnPolygons[0][2].east).toBeCloseTo(20, 5);
    expect(drawnPolygons[0][2].north).toBeCloseTo(20, 5);

    // Double-click finishes cleanly without adding duplicate vertex
    toolController.setMode('drawLotBoundary');
    canvas.dispatch('pointerdown', { button: 0, pointerId: 5, pointerType: 'mouse', clientX: 100, clientY: 100, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 0, pointerId: 5, pointerType: 'mouse', clientX: 120, clientY: 100, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 0, pointerId: 5, pointerType: 'mouse', clientX: 120, clientY: 80, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 0, pointerId: 5, pointerType: 'mouse', clientX: 120, clientY: 80, detail: 2, preventDefault: vi.fn() });
    canvas.dispatch('dblclick', { button: 0, clientX: 120, clientY: 80, preventDefault: vi.fn() });
    expect(drawnPolygons).toHaveLength(2);
    expect(drawnPolygons[1]).toHaveLength(3);
    expect(toolController.mode).toBe('navigate');

    // Escape cancels cleanly without emitting lotBoundaryDrawn
    toolController.setMode('drawLotBoundary');
    canvas.dispatch('pointerdown', { button: 0, pointerId: 6, pointerType: 'mouse', clientX: 100, clientY: 100, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 0, pointerId: 6, pointerType: 'mouse', clientX: 120, clientY: 100, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 0, pointerId: 6, pointerType: 'mouse', clientX: 120, clientY: 80, detail: 1, preventDefault: vi.fn() });
    windowStub.dispatch('keydown', { code: 'Escape', key: 'Escape' });
    expect(toolController.mode).toBe('navigate');
    expect(drawnPolygons).toHaveLength(2);
    expect(previews[previews.length - 1]).toEqual({ count: 0, hasHover: false });

    toolController.dispose();
  });

  it('picks street grade excluding activeModel from depth picking, ignores sky hits, preserves camera nav, and exits on Escape', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { canvas, windowStub } = createDomStubEnvironment();
    vi.stubGlobal('window', windowStub);
    vi.stubGlobal('requestAnimationFrame', vi.fn(() => 1));
    vi.stubGlobal('cancelAnimationFrame', vi.fn());

    const activeModel = { show: true } as unknown as RealCesium.Model;
    const expectedHeightMeters = 27.45;
    const pickedTerrainPoint = RealCesium.Cartesian3.fromDegrees(-71.0588801, 42.3600825, expectedHeightMeters);
    const showStatesDuringPick: boolean[] = [];

    const pickPosition = vi
      .fn()
      .mockImplementationOnce(() => {
        showStatesDuringPick.push(activeModel.show);
        return pickedTerrainPoint;
      })
      .mockImplementationOnce(() => {
        showStatesDuringPick.push(activeModel.show);
        return undefined; // sky / void hit
      });

    const viewer = {
      scene: {
        screenSpaceCameraController: { enableInputs: true },
        canvas,
        pickPositionSupported: true,
        pickPosition,
        render: vi.fn()
      },
      camera: {
        frustum: { fov: RealCesium.Math.toRadians(60) },
        setView: vi.fn(),
        getPickRay: vi.fn()
      }
    } as unknown as RealCesium.Viewer;

    const cameraController = new EnuInputController(viewer, 42.3600825, -71.0588801, 10);
    const pickedHeights: number[] = [];
    const modes: string[] = [];

    const toolController = new InteractionToolController(viewer, cameraController, {
      getPlacement: () => makePlacement(),
      getActiveModel: () => activeModel,
      onModelMoved: vi.fn(),
      onStreetGradePicked: (h) => pickedHeights.push(h),
      onModeChanged: (m) => modes.push(m)
    });

    toolController.setMode('pickStreetGrade');
    expect(toolController.mode).toBe('pickStreetGrade');
    expect(canvas.style.cursor).toBe('crosshair');

    // Terrain click -> hides activeModel during depth pick, restores show=true, emits WGS84 ellipsoid height
    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 300, clientY: 250, preventDefault: vi.fn() });
    windowStub.dispatch('pointerup', { button: 0, pointerId: 1, pointerType: 'mouse' });

    expect(showStatesDuringPick).toEqual([false]);
    expect(activeModel.show).toBe(true);
    expect(pickedHeights).toHaveLength(1);
    expect(pickedHeights[0]).toBeCloseTo(expectedHeightMeters, 4);
    expect(toolController.mode).toBe('pickStreetGrade');

    // Sky / undefined hit -> ignored cleanly, activeModel restored
    canvas.dispatch('pointerdown', { button: 0, pointerId: 2, pointerType: 'mouse', clientX: 100, clientY: 20, preventDefault: vi.fn() });
    expect(showStatesDuringPick).toEqual([false, false]);
    expect(activeModel.show).toBe(true);
    expect(pickedHeights).toHaveLength(1);

    // Right-click must NOT trigger street grade pick (it picks for Enscape orbit without hiding activeModel or emitting grade)
    canvas.dispatch('pointerdown', { button: 2, pointerId: 3, pointerType: 'mouse', clientX: 200, clientY: 200, preventDefault: vi.fn() });
    expect(showStatesDuringPick).toEqual([false, false]);
    expect(pickedHeights).toHaveLength(1);

    // Escape exits pickStreetGrade to navigate
    windowStub.dispatch('keydown', { code: 'Escape', key: 'Escape' });
    expect(toolController.mode).toBe('navigate');
    expect(canvas.style.cursor).toBe('');
    expect(modes).toEqual(['pickStreetGrade', 'navigate']);

    toolController.dispose();
    cameraController.dispose();
  });

  it('ignores touch and mismatched-pointerId pointercancel during active moveModel drag', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { canvas, windowStub } = createDomStubEnvironment();
    vi.stubGlobal('window', windowStub);

    const placement = makePlacement(42.3600825, -71.0588801, 10);
    const originEcef = RealCesium.Cartesian3.fromDegrees(
      placement.origin.lonDeg,
      placement.origin.latDeg,
      placement.origin.ellipsoidHeightMeters
    );
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(originEcef);

    const rayForClient = (x: number, y: number) => {
      const targetEast = (x - 100) * 0.5;
      const targetNorth = (100 - y) * 0.5;
      const origin = RealCesium.Matrix4.multiplyByPoint(
        enuToFixed,
        new RealCesium.Cartesian3(targetEast, targetNorth, 50),
        new RealCesium.Cartesian3()
      );
      const dir = RealCesium.Matrix4.multiplyByPointAsVector(
        enuToFixed,
        new RealCesium.Cartesian3(0, 0, -1),
        new RealCesium.Cartesian3()
      );
      return new RealCesium.Ray(origin, dir);
    };

    const viewer = {
      scene: {
        canvas,
        pickPositionSupported: true,
        pickPosition: vi.fn(() => undefined)
      },
      camera: {
        getPickRay: vi.fn((pos: RealCesium.Cartesian2) => rayForClient(pos.x, pos.y))
      }
    } as unknown as RealCesium.Viewer;

    const cameraController = {
      setPrimaryDragEnabled: vi.fn(),
      setRightDragThresholdPx: vi.fn()
    } as unknown as EnuInputController;

    const moved: Array<{ e: number; n: number; f: boolean }> = [];
    const toolController = new InteractionToolController(viewer, cameraController, {
      getPlacement: () => placement,
      onModelMoved: (e, n, f) => moved.push({ e, n, f }),
      onModeChanged: vi.fn()
    });

    toolController.setMode('moveModel');
    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 100, clientY: 100, preventDefault: vi.fn() });
    windowStub.dispatch('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 120, clientY: 100 });
    expect(toolController.isDraggingModel).toBe(true);
    expect(moved).toHaveLength(1);
    expect(moved[0]).toEqual({ e: expect.closeTo(10, 5), n: expect.closeTo(0, 5), f: false });

    // Touch and mismatched pointerId pointercancel must NOT cancel or commit activeDrag
    windowStub.dispatch('pointercancel', { pointerId: 1, pointerType: 'touch' });
    windowStub.dispatch('pointercancel', { pointerId: 2, pointerType: 'mouse' });
    expect(toolController.isDraggingModel).toBe(true);
    expect(moved).toHaveLength(1);

    // Matching pointer continues dragging, and matching pointercancel commits cleanly
    windowStub.dispatch('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 140, clientY: 100 });
    expect(moved).toHaveLength(2);
    expect(moved[1]).toEqual({ e: expect.closeTo(20, 5), n: expect.closeTo(0, 5), f: false });

    windowStub.dispatch('pointercancel', { pointerId: 1, pointerType: 'mouse' });
    expect(toolController.isDraggingModel).toBe(false);
    expect(moved).toHaveLength(3);
    expect(moved[2]).toEqual({ e: expect.closeTo(20, 5), n: expect.closeTo(0, 5), f: true });

    toolController.dispose();
  });

  it('clears active moveModel drag and pending drawLotBoundary right-click on window blur and removes blur listener on dispose', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { canvas, windowStub } = createDomStubEnvironment();
    vi.stubGlobal('window', windowStub);

    const placement = makePlacement(42.3600825, -71.0588801, 10);
    const originEcef = RealCesium.Cartesian3.fromDegrees(
      placement.origin.lonDeg,
      placement.origin.latDeg,
      placement.origin.ellipsoidHeightMeters
    );
    const enuToFixed = RealCesium.Transforms.eastNorthUpToFixedFrame(originEcef);

    const rayForClient = (x: number, y: number) => {
      const targetEast = (x - 100) * 0.5;
      const targetNorth = (100 - y) * 0.5;
      const origin = RealCesium.Matrix4.multiplyByPoint(
        enuToFixed,
        new RealCesium.Cartesian3(targetEast, targetNorth, 50),
        new RealCesium.Cartesian3()
      );
      const dir = RealCesium.Matrix4.multiplyByPointAsVector(
        enuToFixed,
        new RealCesium.Cartesian3(0, 0, -1),
        new RealCesium.Cartesian3()
      );
      return new RealCesium.Ray(origin, dir);
    };

    const viewer = {
      scene: {
        canvas,
        pickPositionSupported: true,
        pickPosition: vi.fn(() => undefined)
      },
      camera: {
        getPickRay: vi.fn((pos: RealCesium.Cartesian2) => rayForClient(pos.x, pos.y))
      }
    } as unknown as RealCesium.Viewer;

    const cameraController = {
      setPrimaryDragEnabled: vi.fn(),
      setRightDragThresholdPx: vi.fn()
    } as unknown as EnuInputController;

    const moved: Array<{ e: number; n: number; f: boolean }> = [];
    const drawnPolygons: Array<Array<{ east: number; north: number }>> = [];
    const toolController = new InteractionToolController(viewer, cameraController, {
      getPlacement: () => placement,
      onModelMoved: (e, n, f) => moved.push({ e, n, f }),
      onModeChanged: vi.fn(),
      onLotBoundaryDrawn: (verts) => drawnPolygons.push(verts)
    });

    // 1. Active moveModel drag commits final: true and restores cursor to 'grab' on window blur
    toolController.setMode('moveModel');
    canvas.dispatch('pointerdown', { button: 0, pointerId: 1, pointerType: 'mouse', clientX: 100, clientY: 100, preventDefault: vi.fn() });
    expect(canvas.style.cursor).toBe('grabbing');
    windowStub.dispatch('pointermove', { pointerId: 1, pointerType: 'mouse', clientX: 120, clientY: 100 });
    expect(toolController.isDraggingModel).toBe(true);
    expect(moved).toHaveLength(1);
    expect(moved[0]).toEqual({ e: expect.closeTo(10, 5), n: expect.closeTo(0, 5), f: false });

    windowStub.dispatch('blur', {});
    expect(toolController.isDraggingModel).toBe(false);
    expect(canvas.style.cursor).toBe('grab');
    expect(moved).toHaveLength(2);
    expect(moved[1]).toEqual({ e: expect.closeTo(10, 5), n: expect.closeTo(0, 5), f: true });

    // 2. Pending drawLotBoundary rightDownPos is cleared on blur so pointerup within 4px does not finish drawing
    toolController.setMode('drawLotBoundary');
    canvas.dispatch('pointerdown', { button: 0, pointerId: 2, pointerType: 'mouse', clientX: 100, clientY: 100, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 0, pointerId: 2, pointerType: 'mouse', clientX: 140, clientY: 100, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 0, pointerId: 2, pointerType: 'mouse', clientX: 140, clientY: 60, detail: 1, preventDefault: vi.fn() });
    canvas.dispatch('pointerdown', { button: 2, pointerId: 3, pointerType: 'mouse', clientX: 200, clientY: 200, preventDefault: vi.fn() });
    windowStub.dispatch('blur', {});
    windowStub.dispatch('pointerup', { button: 2, pointerId: 3, pointerType: 'mouse', clientX: 201, clientY: 201 });
    expect(toolController.mode).toBe('drawLotBoundary');
    expect(drawnPolygons).toHaveLength(0);

    // 3. dispose() removes the blur listener
    toolController.dispose();
    const addedBlurCall = windowStub.addEventListener.mock.calls.find(([type]) => type === 'blur');
    expect(addedBlurCall).toBeDefined();
    expect(windowStub.removeEventListener).toHaveBeenCalledWith('blur', addedBlurCall![1]);
  });
});
