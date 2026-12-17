import type * as CesiumNS from 'cesium';
import type {
  CameraChangedPayload,
  CameraFovMode,
  CameraProjectionMode,
  CameraStatePayload,
  SetCameraPayload
} from '../contracts/ipc';
import {
  DEFAULT_ORTHO_WIDTH_METERS,
  SHIFT_SPEED_MULTIPLIER,
  cameraUpFromHeadingPitch,
  clampOrthoWidthMeters,
  computeCesiumPerspectiveFovRad,
  computeFlyToBoundingSphere,
  computeHeadingPitchFromEnuVectors,
  computeOrthoFlyToWidthMeters,
  computePlanViewPose,
  computeResetNorthPose,
  dollyAlongView,
  flyStepEnu,
  forwardFromHeadingPitch,
  freeLook,
  normalizeHeading,
  orbitAroundTarget,
  panInCameraPlane,
  positionFromTarget,
  type CameraPoseEnu,
  type EnuVec3
} from './enuCameraMath';
import {
  ShiftPerspectiveFrustum,
  clampVerticalShiftRad
} from './shiftPerspectiveFrustum';

declare const Cesium: typeof CesiumNS;

const PERSPECTIVE_NEAR_METERS = 0.1;
const PERSPECTIVE_FAR_METERS = 500000000;
const ORTHO_NEAR_METERS = 0.1;
const ORTHO_FAR_METERS = 500000000;
const ORTHO_WHEEL_ZOOM_FACTOR = 0.9;
const ORTHO_KEY_ZOOM_RATE_PER_SEC = 1.0;
const LOOK_SENSITIVITY_RAD_PER_PX = 0.004;
const DEFAULT_CAMERA_CHANGED_DEBOUNCE_MS = 150;

export interface EnuInputControllerOptions {
  onUserCameraChanged?: (payload: CameraChangedPayload) => void;
  cameraChangedDebounceMs?: number;
}

export class EnuInputController {
  private readonly viewer: CesiumNS.Viewer;
  private enuToFixed: CesiumNS.Matrix4;
  private fixedToEnu: CesiumNS.Matrix4;
  private targetEnu: EnuVec3 = { east: 0, north: 0, up: 0 };
  private rangeMeters = 120;
  private pose: CameraPoseEnu = {
    position: { east: -60, north: -80, up: 60 },
    headingRad: 35 * (Math.PI / 180),
    pitchRad: -30 * (Math.PI / 180)
  };

  private dragMode: 'none' | 'orbit' | 'look' | 'pan' = 'none';
  private leftDragEnabled = true;
  private captureLocked = false;
  private lastX = 0;
  private lastY = 0;
  private readonly keysPressed = new Set<string>();
  private rafId: number | null = null;
  private lastFrameMs = 0;

  private activeHfovDeg = 70;
  private activeVfovDeg = 45;
  private activeFovMode: CameraFovMode = 'hfov';
  private activeProjection: CameraProjectionMode = 'threePoint';
  private verticalShiftRad = 0;
  private orthoWidthMeters = DEFAULT_ORTHO_WIDTH_METERS;
  private hasExplicitFov = false;

  private readonly onMouseDownBound: (e: MouseEvent) => void;
  private readonly onMouseMoveBound: (e: MouseEvent) => void;
  private readonly onMouseUpBound: () => void;
  private readonly onWheelBound: (e: WheelEvent) => void;
  private readonly onContextMenuBound: (e: MouseEvent) => void;
  private readonly onKeyDownBound: (e: KeyboardEvent) => void;
  private readonly onKeyUpBound: (e: KeyboardEvent) => void;
  private readonly onResizeBound: () => void;
  private readonly onUserCameraChanged?: (payload: CameraChangedPayload) => void;
  private readonly cameraChangedDebounceMs: number;
  private cameraChangedTimer: ReturnType<typeof setTimeout> | null = null;

  public constructor(
    viewer: CesiumNS.Viewer,
    originLatDeg = 42.3600825,
    originLonDeg = -71.0588801,
    originHeightMeters = 0,
    options?: EnuInputControllerOptions
  ) {
    this.viewer = viewer;
    this.onUserCameraChanged = options?.onUserCameraChanged;
    this.cameraChangedDebounceMs = options?.cameraChangedDebounceMs ?? DEFAULT_CAMERA_CHANGED_DEBOUNCE_MS;
    this.viewer.scene.screenSpaceCameraController.enableInputs = false;

    const origin = Cesium.Cartesian3.fromDegrees(originLonDeg, originLatDeg, originHeightMeters);
    this.enuToFixed = Cesium.Transforms.eastNorthUpToFixedFrame(origin);
    this.fixedToEnu = Cesium.Matrix4.inverseTransformation(this.enuToFixed, new Cesium.Matrix4());

    const canvas = this.viewer.scene.canvas;
    this.onMouseDownBound = (e) => this.handleMouseDown(e);
    this.onMouseMoveBound = (e) => this.handleMouseMove(e);
    this.onMouseUpBound = () => this.handleMouseUp();
    this.onWheelBound = (e) => this.handleWheel(e);
    this.onContextMenuBound = (e) => e.preventDefault();
    this.onKeyDownBound = (e) => this.handleKeyDown(e);
    this.onKeyUpBound = (e) => this.handleKeyUp(e);
    this.onResizeBound = () => this.updateViewportAspect();

    canvas.addEventListener('mousedown', this.onMouseDownBound);
    window.addEventListener('mousemove', this.onMouseMoveBound);
    window.addEventListener('mouseup', this.onMouseUpBound);
    canvas.addEventListener('wheel', this.onWheelBound, { passive: false });
    canvas.addEventListener('contextmenu', this.onContextMenuBound);
    window.addEventListener('keydown', this.onKeyDownBound);
    window.addEventListener('keyup', this.onKeyUpBound);
    window.addEventListener('resize', this.onResizeBound);

    this.syncFrustumForProjection();
    this.applyPoseToCesium();
    this.startLoop();
  }

  public setEnuOrigin(
    latDeg: number,
    lonDeg: number,
    ellipsoidHeightMeters: number,
    preserveWorldPose = false
  ): void {
    const origin = Cesium.Cartesian3.fromDegrees(lonDeg, latDeg, ellipsoidHeightMeters);
    const nextEnuToFixed = Cesium.Transforms.eastNorthUpToFixedFrame(origin);
    const nextFixedToEnu = Cesium.Matrix4.inverseTransformation(nextEnuToFixed, new Cesium.Matrix4());

    if (preserveWorldPose) {
      const posEcef = Cesium.Matrix4.multiplyByPoint(
        this.enuToFixed,
        new Cesium.Cartesian3(this.pose.position.east, this.pose.position.north, this.pose.position.up),
        new Cesium.Cartesian3()
      );
      const targetEcef = Cesium.Matrix4.multiplyByPoint(
        this.enuToFixed,
        new Cesium.Cartesian3(this.targetEnu.east, this.targetEnu.north, this.targetEnu.up),
        new Cesium.Cartesian3()
      );
      const fwd = forwardFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
      const up = cameraUpFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
      const dirEcef = Cesium.Matrix4.multiplyByPointAsVector(
        this.enuToFixed,
        new Cesium.Cartesian3(fwd.east, fwd.north, fwd.up),
        new Cesium.Cartesian3()
      );
      const upEcef = Cesium.Matrix4.multiplyByPointAsVector(
        this.enuToFixed,
        new Cesium.Cartesian3(up.east, up.north, up.up),
        new Cesium.Cartesian3()
      );

      const nextPosEnu = Cesium.Matrix4.multiplyByPoint(nextFixedToEnu, posEcef, new Cesium.Cartesian3());
      const nextTargetEnu = Cesium.Matrix4.multiplyByPoint(nextFixedToEnu, targetEcef, new Cesium.Cartesian3());
      const nextDirEnu = Cesium.Matrix4.multiplyByPointAsVector(nextFixedToEnu, dirEcef, new Cesium.Cartesian3());
      const nextUpEnu = Cesium.Matrix4.multiplyByPointAsVector(nextFixedToEnu, upEcef, new Cesium.Cartesian3());
      Cesium.Cartesian3.normalize(nextDirEnu, nextDirEnu);
      Cesium.Cartesian3.normalize(nextUpEnu, nextUpEnu);

      const { headingRad, pitchRad } = computeHeadingPitchFromEnuVectors(
        { east: nextDirEnu.x, north: nextDirEnu.y, up: nextDirEnu.z },
        { east: nextUpEnu.x, north: nextUpEnu.y, up: nextUpEnu.z }
      );

      this.pose = {
        position: { east: nextPosEnu.x, north: nextPosEnu.y, up: nextPosEnu.z },
        headingRad,
        pitchRad: this.activeProjection === 'twoPoint' ? 0 : pitchRad
      };
      this.targetEnu = { east: nextTargetEnu.x, north: nextTargetEnu.y, up: nextTargetEnu.z };
    }

    this.enuToFixed = nextEnuToFixed;
    this.fixedToEnu = nextFixedToEnu;
    this.cancelPendingCameraChanged();
    this.syncFrustumForProjection();
    this.applyPoseToCesium();
  }

  public flyToBoundingSphere(centerWorld: CesiumNS.Cartesian3, radiusMeters: number): void {
    this.cancelPendingCameraChanged();
    const centerEnuCart = Cesium.Matrix4.multiplyByPoint(
      this.fixedToEnu,
      centerWorld,
      new Cesium.Cartesian3()
    );
    this.targetEnu = { east: centerEnuCart.x, north: centerEnuCart.y, up: centerEnuCart.z };

    if (this.activeProjection === 'orthographic') {
      const safeRadius = Math.max(radiusMeters, 5);
      const aspect = this.getViewportAspect();
      this.orthoWidthMeters = computeOrthoFlyToWidthMeters(safeRadius, aspect);
      const headingRad = 35 * (Math.PI / 180);
      const pitchRad = -30 * (Math.PI / 180);
      const safeRange = Math.max(safeRadius * 3.0, 50);
      this.pose = {
        position: positionFromTarget(this.targetEnu, headingRad, pitchRad, safeRange),
        headingRad,
        pitchRad
      };
      this.rangeMeters = safeRange;
      this.syncFrustumForProjection();
      this.applyPoseToCesium();
      return;
    }

    const frustum = this.viewer.camera.frustum;
    const fovRad =
      frustum instanceof Cesium.PerspectiveFrustum && typeof frustum.fov === 'number'
        ? frustum.fov
        : Cesium.Math.toRadians(60);

    const computed = computeFlyToBoundingSphere(this.targetEnu, radiusMeters, fovRad);
    if (this.activeProjection === 'twoPoint') {
      const range = Math.hypot(
        this.targetEnu.east - computed.position.east,
        this.targetEnu.north - computed.position.north,
        this.targetEnu.up - computed.position.up
      );
      this.pose = {
        position: positionFromTarget(this.targetEnu, computed.headingRad, 0, range),
        headingRad: computed.headingRad,
        pitchRad: 0
      };
      this.rangeMeters = range;
    } else {
      this.pose = computed;
      this.rangeMeters = Math.hypot(
        this.targetEnu.east - this.pose.position.east,
        this.targetEnu.north - this.pose.position.north,
        this.targetEnu.up - this.pose.position.up
      );
    }

    this.applyPoseToCesium();
  }

  public setPlanView(): void {
    this.cancelPendingCameraChanged();
    this.syncTargetFromPose();
    if (this.activeProjection === 'twoPoint') {
      // Two-Point mode enforces a strictly level horizon (pitch = 0 deg).
      this.pose = {
        position: { ...this.pose.position },
        headingRad: this.pose.headingRad,
        pitchRad: 0
      };
      this.applyPoseToCesium();
      return;
    }

    this.pose = computePlanViewPose(this.targetEnu, this.pose.headingRad, this.rangeMeters);
    this.applyPoseToCesium();
  }

  public resetNorth(): void {
    this.cancelPendingCameraChanged();
    this.syncTargetFromPose();
    const targetPitch = this.activeProjection === 'twoPoint' ? 0 : this.pose.pitchRad;
    this.pose = computeResetNorthPose(this.targetEnu, targetPitch, this.rangeMeters);
    this.applyPoseToCesium();
  }

  public setPrimaryDragEnabled(enabled: boolean): void {
    this.leftDragEnabled = enabled;
    if (!enabled && this.dragMode === 'orbit') {
      this.dragMode = 'none';
    }
  }

  public applySetCamera(payload: SetCameraPayload): void {
    this.cancelPendingCameraChanged();
    const previousProjection = this.activeProjection;
    const previousPitchRad = this.pose.pitchRad;

    this.activeHfovDeg = payload.hfovDeg;
    this.activeVfovDeg = payload.vfovDeg;
    this.activeFovMode = payload.fovMode;
    this.activeProjection = payload.projection;
    this.hasExplicitFov = true;

    let poseChanged = false;

    if (payload.preservePosition !== true) {
      const { headingRad, pitchRad } = computeHeadingPitchFromEnuVectors(
        payload.pose.forwardEnu,
        payload.pose.upEnu
      );
      this.pose = {
        position: {
          east: payload.pose.positionEnu.east,
          north: payload.pose.positionEnu.north,
          up: payload.pose.positionEnu.up
        },
        headingRad,
        pitchRad: payload.projection === 'twoPoint' ? 0 : pitchRad
      };
      this.verticalShiftRad =
        payload.projection === 'twoPoint' ? clampVerticalShiftRad(payload.verticalShiftRad) : 0;
      this.orthoWidthMeters = clampOrthoWidthMeters(payload.orthoWidthMeters);
      this.syncTargetFromPose();
      poseChanged = true;
    } else {
      if (payload.projection === 'twoPoint') {
        if (previousProjection !== 'twoPoint') {
          this.verticalShiftRad =
            Math.abs(payload.verticalShiftRad) > 1e-9
              ? clampVerticalShiftRad(payload.verticalShiftRad)
              : clampVerticalShiftRad(previousPitchRad);
        }
        if (this.pose.pitchRad !== 0) {
          this.pose = {
            position: { ...this.pose.position },
            headingRad: this.pose.headingRad,
            pitchRad: 0
          };
          this.syncTargetFromPose();
          poseChanged = true;
        }
      } else if (payload.projection === 'orthographic') {
        if (previousProjection !== 'orthographic') {
          this.orthoWidthMeters = clampOrthoWidthMeters(payload.orthoWidthMeters);
        }
        this.verticalShiftRad = 0;
      } else {
        // threePoint
        this.verticalShiftRad = 0;
      }
    }

    this.syncFrustumForProjection();
    if (poseChanged) {
      this.applyPoseToCesium();
    }
  }

  public updateViewportAspect(): void {
    if (this.captureLocked) {
      return;
    }
    this.syncFrustumForProjection();
  }

  public setCaptureLocked(locked: boolean): void {
    this.captureLocked = locked;
    if (locked) {
      this.keysPressed.clear();
      this.dragMode = 'none';
      this.cancelPendingCameraChanged();
    } else {
      this.lastFrameMs = 0;
    }
  }

  public restoreAfterCapture(): void {
    this.syncFrustumForProjection();
  }

  public getActiveProjection(): CameraProjectionMode {
    return this.activeProjection;
  }

  public getVerticalShiftRad(): number {
    return this.verticalShiftRad;
  }

  public getOrthoWidthMeters(): number {
    return this.orthoWidthMeters;
  }

  public getPose(): CameraPoseEnu {
    return {
      position: { ...this.pose.position },
      headingRad: this.pose.headingRad,
      pitchRad: this.pose.pitchRad
    };
  }

  public getCameraState(): CameraStatePayload {
    const forward = forwardFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
    const up = cameraUpFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
    const aspect = this.getViewportAspect();
    const { hfovDeg, vfovDeg } = this.resolveCurrentFovDegrees(aspect);

    return {
      pose: {
        positionEnu: {
          east: this.pose.position.east,
          north: this.pose.position.north,
          up: this.pose.position.up
        },
        forwardEnu: {
          east: forward.east,
          north: forward.north,
          up: forward.up
        },
        upEnu: {
          east: up.east,
          north: up.north,
          up: up.up
        }
      },
      hfovDeg,
      vfovDeg,
      projection: this.activeProjection,
      verticalShiftRad:
        this.activeProjection === 'twoPoint' ? clampVerticalShiftRad(this.verticalShiftRad) : 0,
      orthoWidthMeters: clampOrthoWidthMeters(this.orthoWidthMeters)
    };
  }

  public dispose(): void {
    this.cancelPendingCameraChanged();
    if (this.rafId !== null) {
      cancelAnimationFrame(this.rafId);
      this.rafId = null;
    }
    const canvas = this.viewer.scene.canvas;
    canvas.removeEventListener('mousedown', this.onMouseDownBound);
    window.removeEventListener('mousemove', this.onMouseMoveBound);
    window.removeEventListener('mouseup', this.onMouseUpBound);
    canvas.removeEventListener('wheel', this.onWheelBound);
    canvas.removeEventListener('contextmenu', this.onContextMenuBound);
    window.removeEventListener('keydown', this.onKeyDownBound);
    window.removeEventListener('keyup', this.onKeyUpBound);
    window.removeEventListener('resize', this.onResizeBound);
  }

  private getViewportAspect(): number {
    const canvas = this.viewer.scene.canvas;
    const width = canvas.clientWidth > 0 ? canvas.clientWidth : canvas.width;
    const height = canvas.clientHeight > 0 ? canvas.clientHeight : canvas.height;
    return width > 0 && height > 0 ? width / height : 16 / 9;
  }

  private resolveCurrentFovDegrees(aspect: number): { hfovDeg: number; vfovDeg: number } {
    const safeAspect = Number.isFinite(aspect) && aspect > 0 ? aspect : 16 / 9;
    const degToRad = Math.PI / 180;
    const radToDeg = 180 / Math.PI;
    const clampDeg = (deg: number, fallback: number): number =>
      Number.isFinite(deg) ? Math.max(1, Math.min(179, deg)) : fallback;

    if (this.activeFovMode === 'vfov') {
      const vfovDeg = clampDeg(this.activeVfovDeg, 45);
      const hfovRad = 2 * Math.atan(Math.tan((vfovDeg * degToRad) / 2) * safeAspect);
      return {
        hfovDeg: clampDeg(hfovRad * radToDeg, 70),
        vfovDeg
      };
    }

    const hfovDeg = clampDeg(this.activeHfovDeg, 70);
    const vfovRad = 2 * Math.atan(Math.tan((hfovDeg * degToRad) / 2) / safeAspect);
    return {
      hfovDeg,
      vfovDeg: clampDeg(vfovRad * radToDeg, 45)
    };
  }

  private syncFrustumForProjection(): void {
    const aspect = this.getViewportAspect();

    if (this.activeProjection === 'orthographic') {
      const clampedWidth = clampOrthoWidthMeters(this.orthoWidthMeters);
      this.orthoWidthMeters = clampedWidth;

      if (this.viewer.camera.frustum instanceof Cesium.OrthographicFrustum) {
        this.viewer.camera.frustum.width = clampedWidth;
        this.viewer.camera.frustum.aspectRatio = aspect;
        this.viewer.camera.frustum.near = ORTHO_NEAR_METERS;
        this.viewer.camera.frustum.far = ORTHO_FAR_METERS;
      } else {
        this.viewer.camera.frustum = new Cesium.OrthographicFrustum({
          width: clampedWidth,
          aspectRatio: aspect,
          near: ORTHO_NEAR_METERS,
          far: ORTHO_FAR_METERS
        });
      }
      return;
    }

    const currentFrustum = this.viewer.camera.frustum;
    const fallbackFovRad =
      currentFrustum instanceof Cesium.PerspectiveFrustum && typeof currentFrustum.fov === 'number'
        ? currentFrustum.fov
        : Cesium.Math.toRadians(60);

    const fovRad = this.hasExplicitFov
      ? computeCesiumPerspectiveFovRad(
          this.activeHfovDeg,
          this.activeVfovDeg,
          this.activeFovMode,
          aspect
        )
      : fallbackFovRad;

    const shiftRad =
      this.activeProjection === 'twoPoint' ? clampVerticalShiftRad(this.verticalShiftRad) : 0;

    if (currentFrustum instanceof ShiftPerspectiveFrustum) {
      currentFrustum.fov = fovRad;
      currentFrustum.aspectRatio = aspect;
      currentFrustum.near = PERSPECTIVE_NEAR_METERS;
      currentFrustum.far = PERSPECTIVE_FAR_METERS;
      currentFrustum.verticalShiftRad = shiftRad;
    } else {
      this.viewer.camera.frustum = new ShiftPerspectiveFrustum({
        fov: fovRad,
        aspectRatio: aspect,
        near: PERSPECTIVE_NEAR_METERS,
        far: PERSPECTIVE_FAR_METERS,
        verticalShiftRad: shiftRad
      });
    }
  }

  private syncTargetFromPose(): void {
    const fwd = forwardFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
    this.targetEnu = {
      east: this.pose.position.east + fwd.east * this.rangeMeters,
      north: this.pose.position.north + fwd.north * this.rangeMeters,
      up: this.pose.position.up + fwd.up * this.rangeMeters
    };
  }

  private applyPoseToCesium(): void {
    const posEnu = new Cesium.Cartesian3(
      this.pose.position.east,
      this.pose.position.north,
      this.pose.position.up
    );
    const posEcef = Cesium.Matrix4.multiplyByPoint(this.enuToFixed, posEnu, new Cesium.Cartesian3());

    const fwd = forwardFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
    const dirEcef = Cesium.Matrix4.multiplyByPointAsVector(
      this.enuToFixed,
      new Cesium.Cartesian3(fwd.east, fwd.north, fwd.up),
      new Cesium.Cartesian3()
    );
    Cesium.Cartesian3.normalize(dirEcef, dirEcef);

    const upEnu = new Cesium.Cartesian3(
      -Math.sin(this.pose.pitchRad) * Math.sin(this.pose.headingRad),
      -Math.sin(this.pose.pitchRad) * Math.cos(this.pose.headingRad),
      Math.cos(this.pose.pitchRad)
    );
    const upEcef = Cesium.Matrix4.multiplyByPointAsVector(this.enuToFixed, upEnu, new Cesium.Cartesian3());
    Cesium.Cartesian3.normalize(upEcef, upEcef);

    this.viewer.camera.setView({
      destination: posEcef,
      orientation: {
        direction: dirEcef,
        up: upEcef
      }
    });
  }

  private handleMouseDown(e: MouseEvent): void {
    if (this.captureLocked) {
      return;
    }
    this.lastX = e.clientX;
    this.lastY = e.clientY;
    if (e.button === 0) {
      if (!this.leftDragEnabled) {
        return;
      }
      this.syncTargetFromPose();
      this.dragMode = 'orbit';
    } else if (e.button === 2) {
      this.dragMode = 'look';
    } else if (e.button === 1) {
      this.dragMode = 'pan';
      e.preventDefault();
    }
  }

  private handleMouseMove(e: MouseEvent): void {
    if (this.captureLocked || this.dragMode === 'none') return;
    const dx = e.clientX - this.lastX;
    const dy = e.clientY - this.lastY;
    this.lastX = e.clientX;
    this.lastY = e.clientY;

    if (this.dragMode === 'orbit') {
      if (this.activeProjection === 'twoPoint') {
        this.pose = orbitAroundTarget(
          this.targetEnu,
          this.pose.headingRad,
          0,
          this.rangeMeters,
          dx,
          0
        );
      } else {
        this.pose = orbitAroundTarget(
          this.targetEnu,
          this.pose.headingRad,
          this.pose.pitchRad,
          this.rangeMeters,
          dx,
          dy
        );
      }
    } else if (this.dragMode === 'look') {
      if (this.activeProjection === 'twoPoint') {
        this.pose = {
          position: { ...this.pose.position },
          headingRad: normalizeHeading(this.pose.headingRad + dx * LOOK_SENSITIVITY_RAD_PER_PX),
          pitchRad: 0
        };
        this.verticalShiftRad = clampVerticalShiftRad(
          this.verticalShiftRad - dy * LOOK_SENSITIVITY_RAD_PER_PX
        );
        this.syncFrustumForProjection();
      } else {
        this.pose = freeLook(this.pose, dx, dy, LOOK_SENSITIVITY_RAD_PER_PX);
      }
    } else if (this.dragMode === 'pan') {
      const panScale =
        this.activeProjection === 'orthographic'
          ? this.orthoWidthMeters / Math.max(this.viewer.scene.canvas.clientWidth || this.viewer.scene.canvas.width || 1000, 1)
          : Math.max(0.05, this.rangeMeters * 0.0015);
      this.pose = panInCameraPlane(this.pose, dx, dy, panScale);
      this.syncTargetFromPose();
    }

    this.applyPoseToCesium();
    if (dx !== 0 || dy !== 0) {
      this.scheduleUserCameraChanged();
    }
  }

  private handleMouseUp(): void {
    this.dragMode = 'none';
  }

  private handleWheel(e: WheelEvent): void {
    e.preventDefault();
    if (this.captureLocked || e.deltaY === 0) {
      return;
    }
    if (this.activeProjection === 'orthographic') {
      const scale = e.deltaY < 0 ? ORTHO_WHEEL_ZOOM_FACTOR : 1 / ORTHO_WHEEL_ZOOM_FACTOR;
      this.orthoWidthMeters = clampOrthoWidthMeters(this.orthoWidthMeters * scale);
      this.syncFrustumForProjection();
      this.scheduleUserCameraChanged();
      return;
    }

    const step = Math.max(1.0, this.rangeMeters * 0.08);
    const delta = e.deltaY < 0 ? 1 : -1;
    this.pose = dollyAlongView(this.pose, delta, step);
    this.rangeMeters = Math.max(1.0, this.rangeMeters - delta * step);
    this.applyPoseToCesium();
    this.scheduleUserCameraChanged();
  }

  private handleKeyDown(e: KeyboardEvent): void {
    if (this.captureLocked) {
      return;
    }
    this.keysPressed.add(e.code);
  }

  private handleKeyUp(e: KeyboardEvent): void {
    this.keysPressed.delete(e.code);
  }

  private startLoop(): void {
    const tick = (nowMs: number) => {
      if (this.captureLocked) {
        this.lastFrameMs = nowMs;
        this.rafId = requestAnimationFrame(tick);
        return;
      }
      if (this.lastFrameMs === 0) this.lastFrameMs = nowMs;
      const dt = Math.min(0.1, Math.max(0, (nowMs - this.lastFrameMs) / 1000));
      this.lastFrameMs = nowMs;

      const forward = (this.keysPressed.has('KeyW') ? 1 : 0) - (this.keysPressed.has('KeyS') ? 1 : 0);
      const right = (this.keysPressed.has('KeyD') ? 1 : 0) - (this.keysPressed.has('KeyA') ? 1 : 0);
      const up = (this.keysPressed.has('KeyE') ? 1 : 0) - (this.keysPressed.has('KeyQ') ? 1 : 0);

      if (forward !== 0 || right !== 0 || up !== 0) {
        const shift = this.keysPressed.has('ShiftLeft') || this.keysPressed.has('ShiftRight');
        let changed = false;

        if (this.activeProjection === 'orthographic') {
          if (forward !== 0 && dt > 0) {
            const zoomRate = ORTHO_KEY_ZOOM_RATE_PER_SEC * (shift ? SHIFT_SPEED_MULTIPLIER : 1);
            const scale = Math.exp(-forward * zoomRate * dt);
            this.orthoWidthMeters = clampOrthoWidthMeters(this.orthoWidthMeters * scale);
            this.syncFrustumForProjection();
            changed = true;
          }

          if ((right !== 0 || up !== 0) && dt > 0) {
            this.pose = flyStepEnu(
              this.pose,
              { forward: 0, right, up, shift },
              dt,
              Math.max(15, this.orthoWidthMeters * 0.4)
            );
            this.syncTargetFromPose();
            this.applyPoseToCesium();
            changed = true;
          }
        } else if (dt > 0) {
          this.pose = flyStepEnu(
            this.pose,
            { forward, right, up, shift },
            dt,
            Math.max(15, this.rangeMeters * 0.25)
          );
          this.syncTargetFromPose();
          this.applyPoseToCesium();
          changed = true;
        }

        if (changed) {
          this.scheduleUserCameraChanged();
        }
      }

      this.rafId = requestAnimationFrame(tick);
    };
    this.rafId = requestAnimationFrame(tick);
  }

  private cancelPendingCameraChanged(): void {
    if (this.cameraChangedTimer !== null) {
      clearTimeout(this.cameraChangedTimer);
      this.cameraChangedTimer = null;
    }
  }

  private scheduleUserCameraChanged(): void {
    if (!this.onUserCameraChanged) {
      return;
    }

    this.cancelPendingCameraChanged();
    this.cameraChangedTimer = setTimeout(() => {
      this.cameraChangedTimer = null;
      this.onUserCameraChanged?.(this.buildCameraChangedPayload());
    }, this.cameraChangedDebounceMs);
  }

  private buildCameraChangedPayload(): CameraChangedPayload {
    const forward = forwardFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
    const up = cameraUpFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);

    return {
      pose: {
        positionEnu: {
          east: this.pose.position.east,
          north: this.pose.position.north,
          up: this.pose.position.up
        },
        forwardEnu: {
          east: forward.east,
          north: forward.north,
          up: forward.up
        },
        upEnu: {
          east: up.east,
          north: up.north,
          up: up.up
        }
      },
      verticalShiftRad:
        this.activeProjection === 'twoPoint' ? clampVerticalShiftRad(this.verticalShiftRad) : 0,
      orthoWidthMeters: clampOrthoWidthMeters(this.orthoWidthMeters)
    };
  }
}
