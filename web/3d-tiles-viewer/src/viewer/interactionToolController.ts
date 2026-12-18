import type * as CesiumNS from 'cesium';
import type { EnuVec3 } from '../camera/enuCameraMath';
import type { EnuInputController } from '../camera/enuInputController';
import type { EnuPoint2D, InteractionMode, ModelPlacement } from '../contracts/ipc';
import {
  computeDragDeltaOnHorizontalPlane,
  intersectRayWithHorizontalEnuPlane,
  type EnuRay
} from './enuDragMath';

declare const Cesium: typeof CesiumNS;

const DEFAULT_ORIGIN = {
  latDeg: 42.3600825,
  lonDeg: -71.0588801,
  ellipsoidHeightMeters: 0
};

const RIGHT_CLICK_FINISH_MAX_MOVE_PX = 4;
const DUPLICATE_VERTEX_TOLERANCE_METERS = 1e-3;

export interface InteractionToolCallbacks {
  getPlacement: () => ModelPlacement | null;
  getActiveModel?: () => CesiumNS.Model | null;
  onModelMoved: (deltaEastMeters: number, deltaNorthMeters: number, final: boolean) => void;
  onStreetGradePicked?: (wgs84EllipsoidHeightMeters: number) => void;
  onModeChanged: (mode: InteractionMode) => void;
  onLotBoundaryDrawn?: (verticesEnu: EnuPoint2D[]) => void;
  onDrawPreviewChanged?: (verticesEnu: EnuPoint2D[], hoverPointEnu: EnuPoint2D | null) => void;
}

interface ActiveModelDrag {
  fixedToEnu: CesiumNS.Matrix4;
  startPoint: EnuVec3;
  lastDeltaEastMeters: number;
  lastDeltaNorthMeters: number;
  hasMoved: boolean;
}

export class InteractionToolController {
  private readonly viewer: CesiumNS.Viewer;
  private readonly cameraController: EnuInputController;
  private readonly callbacks: InteractionToolCallbacks;

  private _mode: InteractionMode = 'navigate';
  private activeDrag: ActiveModelDrag | null = null;
  private drawVertices: EnuPoint2D[] = [];
  private rightDownPos: { x: number; y: number } | null = null;
  private disposed = false;
  private captureLocked = false;

  private readonly onPointerDownBound: (e: PointerEvent) => void;
  private readonly onPointerMoveBound: (e: PointerEvent) => void;
  private readonly onPointerUpBound: (e: PointerEvent) => void;
  private readonly onPointerCancelBound: (e: PointerEvent) => void;
  private readonly onBlurBound: () => void;
  private readonly onDoubleClickBound: (e: MouseEvent) => void;
  private readonly onKeyDownBound: (e: KeyboardEvent) => void;
  private activePointerId: number | null = null;

  public constructor(
    viewer: CesiumNS.Viewer,
    cameraController: EnuInputController,
    callbacks: InteractionToolCallbacks
  ) {
    this.viewer = viewer;
    this.cameraController = cameraController;
    this.callbacks = callbacks;

    this.onPointerDownBound = (e) => this.handlePointerDown(e);
    this.onPointerMoveBound = (e) => this.handlePointerMove(e);
    this.onPointerUpBound = (e) => this.handlePointerUp(e);
    this.onPointerCancelBound = (e) => this.handlePointerCancel(e);
    this.onBlurBound = () => this.handleBlur();
    this.onDoubleClickBound = (e) => this.handleDoubleClick(e);
    this.onKeyDownBound = (e) => this.handleKeyDown(e);

    const canvas = this.viewer.scene?.canvas;
    if (canvas && typeof canvas.addEventListener === 'function') {
      canvas.addEventListener('pointerdown', this.onPointerDownBound);
      canvas.addEventListener('dblclick', this.onDoubleClickBound);
    }
    if (typeof window !== 'undefined' && typeof window.addEventListener === 'function') {
      window.addEventListener('pointermove', this.onPointerMoveBound);
      window.addEventListener('pointerup', this.onPointerUpBound);
      window.addEventListener('pointercancel', this.onPointerCancelBound);
      window.addEventListener('blur', this.onBlurBound);
      window.addEventListener('keydown', this.onKeyDownBound);
    }
  }

  public get mode(): InteractionMode {
    return this._mode;
  }

  public get isDraggingModel(): boolean {
    return this.activeDrag !== null;
  }

  public get drawVertexCount(): number {
    return this.drawVertices.length;
  }

  public setCaptureLocked(locked: boolean): void {
    this.captureLocked = locked;
  }

  public setMode(nextMode: InteractionMode): void {
    if (this.disposed || this._mode === nextMode) {
      return;
    }

    if (this.activeDrag) {
      const drag = this.activeDrag;
      this.activeDrag = null;
      if (drag.hasMoved) {
        this.callbacks.onModelMoved(drag.lastDeltaEastMeters, drag.lastDeltaNorthMeters, true);
      }
    }

    if (this._mode === 'drawLotBoundary') {
      this.clearDrawState();
    }

    this._mode = nextMode;
    this.cameraController.setPrimaryDragEnabled(nextMode === 'navigate');
    this.cameraController.setRightDragThresholdPx(
      nextMode === 'drawLotBoundary' ? RIGHT_CLICK_FINISH_MAX_MOVE_PX : 0
    );
    this.updateCursor();
    this.callbacks.onModeChanged(nextMode);
  }

  public finishDrawing(): boolean {
    if (this.disposed || this._mode !== 'drawLotBoundary' || this.drawVertices.length < 3) {
      return false;
    }

    const completed = this.drawVertices.map((v) => ({ east: v.east, north: v.north }));
    this.clearDrawState();
    this._mode = 'navigate';
    this.activePointerId = null;
    this.cameraController.setPrimaryDragEnabled(true);
    this.cameraController.setRightDragThresholdPx(0);
    this.updateCursor();
    this.callbacks.onLotBoundaryDrawn?.(completed);
    this.callbacks.onModeChanged('navigate');
    return true;
  }

  public cancelDrawing(): void {
    if (this.disposed || this._mode !== 'drawLotBoundary') {
      return;
    }
    this.setMode('navigate');
  }

  public dispose(): void {
    if (this.disposed) {
      return;
    }
    this.disposed = true;
    this.activeDrag = null;
    this.activePointerId = null;
    this.clearDrawState();
    this.cameraController.setPrimaryDragEnabled(true);
    this.cameraController.setRightDragThresholdPx(0);
    this.setCanvasCursor('');

    const canvas = this.viewer.scene?.canvas;
    if (canvas && typeof canvas.removeEventListener === 'function') {
      canvas.removeEventListener('pointerdown', this.onPointerDownBound);
      canvas.removeEventListener('dblclick', this.onDoubleClickBound);
    }
    if (typeof window !== 'undefined' && typeof window.removeEventListener === 'function') {
      window.removeEventListener('pointermove', this.onPointerMoveBound);
      window.removeEventListener('pointerup', this.onPointerUpBound);
      window.removeEventListener('pointercancel', this.onPointerCancelBound);
      window.removeEventListener('blur', this.onBlurBound);
      window.removeEventListener('keydown', this.onKeyDownBound);
    }
  }

  private handlePointerDown(e: PointerEvent): void {
    if (this.disposed || this.captureLocked || e.pointerType === 'touch') {
      return;
    }

    if (this._mode === 'drawLotBoundary') {
      if (e.button === 2) {
        this.rightDownPos = { x: e.clientX, y: e.clientY };
        return;
      }

      if (e.button === 0 && (typeof e.detail !== 'number' || e.detail < 2)) {
        const pt = this.pickEnu2DPoint(e);
        if (pt && !this.isDuplicateOfLastDrawVertex(pt)) {
          this.drawVertices.push(pt);
          this.callbacks.onDrawPreviewChanged?.(this.drawVertices, null);
        }
      }
      return;
    }

    if (e.button !== 0) {
      return;
    }

    if (this._mode === 'pickStreetGrade') {
      this.handleStreetGradeMouseDown(e);
      return;
    }

    if (this._mode !== 'moveModel') {
      return;
    }

    const windowPos = this.toCanvasPosition(e);
    const placement = this.callbacks.getPlacement();
    const fixedToEnu = this.createFixedToEnuTransform(placement);

    const enuRay = this.getPickRayInEnu(windowPos, fixedToEnu);
    if (!enuRay) {
      return;
    }

    const pickedEnu = this.pickEnuPointFromDepthBuffer(windowPos, fixedToEnu);
    const planeUpMeters =
      pickedEnu && Number.isFinite(pickedEnu.up)
        ? pickedEnu.up
        : (placement?.originOffsetEnuMeters.up ?? 0);

    const startPoint = intersectRayWithHorizontalEnuPlane(enuRay, planeUpMeters);
    if (!startPoint) {
      return;
    }

    this.activePointerId = typeof e.pointerId === 'number' ? e.pointerId : null;
    this.activeDrag = {
      fixedToEnu,
      startPoint,
      lastDeltaEastMeters: 0,
      lastDeltaNorthMeters: 0,
      hasMoved: false
    };
    this.updateCursor();
  }

  private handleStreetGradeMouseDown(e: MouseEvent): void {
    const scene = this.viewer.scene;
    if (!scene || scene.pickPositionSupported === false || typeof scene.pickPosition !== 'function') {
      return;
    }

    const windowPos = this.toCanvasPosition(e);
    const activeModel = this.callbacks.getActiveModel?.() ?? null;
    const wasShown = activeModel ? activeModel.show : false;
    let didRender = false;

    if (activeModel && wasShown) {
      activeModel.show = false;
      if (typeof scene.render === 'function') {
        scene.render();
        didRender = true;
      }
    }

    try {
      const pickedEcef = scene.pickPosition(windowPos);
      if (!pickedEcef) {
        return;
      }

      const cartographic = Cesium.Cartographic.fromCartesian(pickedEcef);
      if (!cartographic || !Number.isFinite(cartographic.height)) {
        return;
      }

      this.callbacks.onStreetGradePicked?.(cartographic.height);
    } catch {
      // Ignore pick failures when depth buffer picking is unavailable.
    } finally {
      if (activeModel && wasShown) {
        activeModel.show = true;
        if (didRender && typeof scene.render === 'function') {
          scene.render();
        }
      }
    }
  }

  private handlePointerMove(e: PointerEvent): void {
    if (this.disposed || this.captureLocked || e.pointerType === 'touch') {
      return;
    }

    if (this._mode === 'drawLotBoundary') {
      if (this.drawVertices.length > 0 && this.callbacks.onDrawPreviewChanged) {
        const hover = this.pickEnu2DPoint(e);
        this.callbacks.onDrawPreviewChanged(this.drawVertices, hover);
      }
      return;
    }

    if (!this.activeDrag || this._mode !== 'moveModel') {
      return;
    }
    if (this.isMismatchedPointer(e)) {
      return;
    }

    const windowPos = this.toCanvasPosition(e);
    const enuRay = this.getPickRayInEnu(windowPos, this.activeDrag.fixedToEnu);
    if (!enuRay) {
      return;
    }

    const delta = computeDragDeltaOnHorizontalPlane(this.activeDrag.startPoint, enuRay);
    if (!delta) {
      return;
    }

    this.activeDrag.lastDeltaEastMeters = delta.deltaEastMeters;
    this.activeDrag.lastDeltaNorthMeters = delta.deltaNorthMeters;
    if (Math.abs(delta.deltaEastMeters) > 0 || Math.abs(delta.deltaNorthMeters) > 0) {
      this.activeDrag.hasMoved = true;
    }

    if (this.activeDrag.hasMoved) {
      this.callbacks.onModelMoved(delta.deltaEastMeters, delta.deltaNorthMeters, false);
    }
  }

  private handlePointerUp(e: PointerEvent): void {
    if (this.disposed || this.captureLocked || e.pointerType === 'touch') {
      return;
    }

    if (this._mode === 'drawLotBoundary' && e.button === 2) {
      const start = this.rightDownPos;
      this.rightDownPos = null;
      if (start) {
        const movePx = Math.hypot(e.clientX - start.x, e.clientY - start.y);
        if (movePx <= RIGHT_CLICK_FINISH_MAX_MOVE_PX && this.drawVertices.length >= 3) {
          this.finishDrawing();
        }
      }
      return;
    }

    if (!this.activeDrag) {
      return;
    }
    if (this.isMismatchedPointer(e)) {
      return;
    }
    if (typeof e.button === 'number' && e.button !== 0) {
      return;
    }

    const drag = this.activeDrag;
    this.activeDrag = null;
    this.activePointerId = null;
    this.updateCursor();

    if (drag.hasMoved) {
      this.callbacks.onModelMoved(drag.lastDeltaEastMeters, drag.lastDeltaNorthMeters, true);
    }
  }

  private handlePointerCancel(e: PointerEvent): void {
    if (this.disposed || e.pointerType === 'touch' || this.isMismatchedPointer(e)) {
      return;
    }
    this.clearActivePointerState();
  }

  private handleBlur(): void {
    if (this.disposed) {
      return;
    }
    this.clearActivePointerState();
  }

  private clearActivePointerState(): void {
    this.rightDownPos = null;
    this.activePointerId = null;
    if (!this.activeDrag) {
      return;
    }
    const drag = this.activeDrag;
    this.activeDrag = null;
    this.updateCursor();
    if (drag.hasMoved) {
      this.callbacks.onModelMoved(drag.lastDeltaEastMeters, drag.lastDeltaNorthMeters, true);
    }
  }

  private handleDoubleClick(e: MouseEvent): void {
    if (this.disposed || this.captureLocked || this._mode !== 'drawLotBoundary') {
      return;
    }
    if (typeof e.button === 'number' && e.button !== 0) {
      return;
    }
    if (this.drawVertices.length >= 3) {
      this.finishDrawing();
    }
  }

  private handleKeyDown(e: KeyboardEvent): void {
    if (this.disposed || this.captureLocked || this._mode === 'navigate') {
      return;
    }
    if (e.code !== 'Escape' && e.key !== 'Escape') {
      return;
    }

    const drag = this.activeDrag;
    this.activeDrag = null;
    if (this._mode === 'drawLotBoundary') {
      this.clearDrawState();
    }
    this._mode = 'navigate';
    this.activePointerId = null;
    this.cameraController.setPrimaryDragEnabled(true);
    this.cameraController.setRightDragThresholdPx(0);
    this.updateCursor();

    if (drag && drag.hasMoved) {
      this.callbacks.onModelMoved(0, 0, true);
    }
    this.callbacks.onModeChanged('navigate');
  }

  private isMismatchedPointer(e: PointerEvent): boolean {
    return (
      this.activePointerId !== null &&
      typeof e.pointerId === 'number' &&
      e.pointerId !== this.activePointerId
    );
  }

  private toCanvasPosition(e: MouseEvent): CesiumNS.Cartesian2 {
    const canvas = this.viewer.scene?.canvas;
    const rect =
      canvas && typeof canvas.getBoundingClientRect === 'function'
        ? canvas.getBoundingClientRect()
        : { left: 0, top: 0 };
    return new Cesium.Cartesian2(e.clientX - rect.left, e.clientY - rect.top);
  }

  private getPickRayInEnu(
    windowPos: CesiumNS.Cartesian2,
    fixedToEnu: CesiumNS.Matrix4
  ): EnuRay | null {
    const camera = this.viewer.camera;
    if (!camera || typeof camera.getPickRay !== 'function') {
      return null;
    }
    const ray = camera.getPickRay(windowPos);
    if (!ray) {
      return null;
    }

    const originEnu = Cesium.Matrix4.multiplyByPoint(
      fixedToEnu,
      ray.origin,
      new Cesium.Cartesian3()
    );
    const dirEnu = Cesium.Matrix4.multiplyByPointAsVector(
      fixedToEnu,
      ray.direction,
      new Cesium.Cartesian3()
    );
    Cesium.Cartesian3.normalize(dirEnu, dirEnu);

    return {
      origin: { east: originEnu.x, north: originEnu.y, up: originEnu.z },
      direction: { east: dirEnu.x, north: dirEnu.y, up: dirEnu.z }
    };
  }

  private clearDrawState(): void {
    this.rightDownPos = null;
    if (this.drawVertices.length > 0) {
      this.drawVertices = [];
    }
    this.callbacks.onDrawPreviewChanged?.([], null);
  }

  private isDuplicateOfLastDrawVertex(pt: EnuPoint2D): boolean {
    if (this.drawVertices.length === 0) {
      return false;
    }
    const last = this.drawVertices[this.drawVertices.length - 1];
    return (
      Math.hypot(pt.east - last.east, pt.north - last.north) <= DUPLICATE_VERTEX_TOLERANCE_METERS
    );
  }

  private createFixedToEnuTransform(placement: ModelPlacement | null): CesiumNS.Matrix4 {
    const origin = placement?.origin ?? DEFAULT_ORIGIN;
    const originEcef = Cesium.Cartesian3.fromDegrees(
      origin.lonDeg,
      origin.latDeg,
      origin.ellipsoidHeightMeters
    );
    const enuToFixed = Cesium.Transforms.eastNorthUpToFixedFrame(originEcef);
    return Cesium.Matrix4.inverseTransformation(enuToFixed, new Cesium.Matrix4());
  }

  private pickEnuPointFromDepthBuffer(
    windowPos: CesiumNS.Cartesian2,
    fixedToEnu: CesiumNS.Matrix4
  ): EnuVec3 | null {
    const scene = this.viewer.scene;
    if (!scene || scene.pickPositionSupported === false || typeof scene.pickPosition !== 'function') {
      return null;
    }

    try {
      const pickedEcef = scene.pickPosition(windowPos);
      if (!pickedEcef) {
        return null;
      }

      const pickedEnu = Cesium.Matrix4.multiplyByPoint(
        fixedToEnu,
        pickedEcef,
        new Cesium.Cartesian3()
      );
      return { east: pickedEnu.x, north: pickedEnu.y, up: pickedEnu.z };
    } catch {
      return null;
    }
  }

  private pickEnu2DPoint(e: MouseEvent): EnuPoint2D | null {
    const windowPos = this.toCanvasPosition(e);
    const placement = this.callbacks.getPlacement();
    const fixedToEnu = this.createFixedToEnuTransform(placement);

    const pickedEnu = this.pickEnuPointFromDepthBuffer(windowPos, fixedToEnu);
    if (pickedEnu && Number.isFinite(pickedEnu.east) && Number.isFinite(pickedEnu.north)) {
      return { east: pickedEnu.east, north: pickedEnu.north };
    }

    const enuRay = this.getPickRayInEnu(windowPos, fixedToEnu);
    if (!enuRay) {
      return null;
    }
    const planeUpMeters = placement?.originOffsetEnuMeters.up ?? 0;
    const hit = intersectRayWithHorizontalEnuPlane(enuRay, planeUpMeters);
    return hit ? { east: hit.east, north: hit.north } : null;
  }

  private updateCursor(): void {
    if (this._mode === 'moveModel') {
      this.setCanvasCursor(this.activeDrag ? 'grabbing' : 'grab');
    } else if (this._mode === 'drawLotBoundary' || this._mode === 'pickStreetGrade') {
      this.setCanvasCursor('crosshair');
    } else {
      this.setCanvasCursor('');
    }
  }

  private setCanvasCursor(cursor: string): void {
    const canvas = this.viewer.scene?.canvas as { style?: { cursor?: string } } | undefined;
    if (canvas?.style) {
      canvas.style.cursor = cursor;
    }
  }
}
