import type * as CesiumNS from 'cesium';
import type { CameraFovMode, CameraProjectionMode, SetCameraPayload } from '../contracts/ipc';
import {
  computeCesiumPerspectiveFovRad,
  computeFlyToBoundingSphere,
  computeHeadingPitchFromEnuVectors,
  computePlanViewPose,
  computeResetNorthPose,
  dollyAlongView,
  flyStepEnu,
  forwardFromHeadingPitch,
  freeLook,
  orbitAroundTarget,
  panInCameraPlane,
  type CameraPoseEnu,
  type EnuVec3
} from './enuCameraMath';

declare const Cesium: typeof CesiumNS;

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
  private lastX = 0;
  private lastY = 0;
  private readonly keysPressed = new Set<string>();
  private rafId: number | null = null;
  private lastFrameMs = 0;

  private activeHfovDeg = 70;
  private activeVfovDeg = 45;
  private activeFovMode: CameraFovMode = 'hfov';
  private activeProjection: CameraProjectionMode = 'threePoint';
  private hasExplicitFov = false;

  private readonly onMouseDownBound: (e: MouseEvent) => void;
  private readonly onMouseMoveBound: (e: MouseEvent) => void;
  private readonly onMouseUpBound: () => void;
  private readonly onWheelBound: (e: WheelEvent) => void;
  private readonly onContextMenuBound: (e: MouseEvent) => void;
  private readonly onKeyDownBound: (e: KeyboardEvent) => void;
  private readonly onKeyUpBound: (e: KeyboardEvent) => void;
  private readonly onResizeBound: () => void;

  public constructor(viewer: CesiumNS.Viewer, originLatDeg = 42.3600825, originLonDeg = -71.0588801, originHeightMeters = 0) {
    this.viewer = viewer;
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
      const dirEcef = Cesium.Matrix4.multiplyByPointAsVector(
        this.enuToFixed,
        new Cesium.Cartesian3(fwd.east, fwd.north, fwd.up),
        new Cesium.Cartesian3()
      );

      const nextPosEnu = Cesium.Matrix4.multiplyByPoint(nextFixedToEnu, posEcef, new Cesium.Cartesian3());
      const nextTargetEnu = Cesium.Matrix4.multiplyByPoint(nextFixedToEnu, targetEcef, new Cesium.Cartesian3());
      const nextDirEnu = Cesium.Matrix4.multiplyByPointAsVector(nextFixedToEnu, dirEcef, new Cesium.Cartesian3());
      Cesium.Cartesian3.normalize(nextDirEnu, nextDirEnu);

      this.pose = {
        position: { east: nextPosEnu.x, north: nextPosEnu.y, up: nextPosEnu.z },
        headingRad: Math.atan2(nextDirEnu.x, nextDirEnu.y),
        pitchRad: Math.asin(Math.max(-1, Math.min(1, nextDirEnu.z)))
      };
      this.targetEnu = { east: nextTargetEnu.x, north: nextTargetEnu.y, up: nextTargetEnu.z };
    }

    this.enuToFixed = nextEnuToFixed;
    this.fixedToEnu = nextFixedToEnu;
    this.applyPoseToCesium();
  }

  public flyToBoundingSphere(centerWorld: CesiumNS.Cartesian3, radiusMeters: number): void {
    const centerEnuCart = Cesium.Matrix4.multiplyByPoint(
      this.fixedToEnu,
      centerWorld,
      new Cesium.Cartesian3()
    );
    this.targetEnu = { east: centerEnuCart.x, north: centerEnuCart.y, up: centerEnuCart.z };

    const frustum = this.viewer.camera.frustum;
    const fovRad = frustum instanceof Cesium.PerspectiveFrustum && typeof frustum.fov === 'number'
      ? frustum.fov
      : Cesium.Math.toRadians(60);

    this.pose = computeFlyToBoundingSphere(this.targetEnu, radiusMeters, fovRad);
    this.rangeMeters = Math.hypot(
      this.targetEnu.east - this.pose.position.east,
      this.targetEnu.north - this.pose.position.north,
      this.targetEnu.up - this.pose.position.up
    );
    this.applyPoseToCesium();
  }

  public setPlanView(): void {
    this.syncTargetFromPose();
    this.pose = computePlanViewPose(this.targetEnu, this.pose.headingRad, this.rangeMeters);
    this.applyPoseToCesium();
  }

  public resetNorth(): void {
    this.syncTargetFromPose();
    this.pose = computeResetNorthPose(this.targetEnu, this.pose.pitchRad, this.rangeMeters);
    this.applyPoseToCesium();
  }

  public setPrimaryDragEnabled(enabled: boolean): void {
    this.leftDragEnabled = enabled;
    if (!enabled && this.dragMode === 'orbit') {
      this.dragMode = 'none';
    }
  }

  public applySetCamera(payload: SetCameraPayload): void {
    this.activeHfovDeg = payload.hfovDeg;
    this.activeVfovDeg = payload.vfovDeg;
    this.activeFovMode = payload.fovMode;
    this.activeProjection = payload.projection;
    this.hasExplicitFov = true;

    this.updateViewportAspect();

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
        pitchRad
      };
      this.syncTargetFromPose();
      this.applyPoseToCesium();
    }
  }

  public updateViewportAspect(): void {
    if (!this.hasExplicitFov) {
      return;
    }

    const canvas = this.viewer.scene.canvas;
    const width = canvas.clientWidth > 0 ? canvas.clientWidth : canvas.width;
    const height = canvas.clientHeight > 0 ? canvas.clientHeight : canvas.height;
    const aspect = width > 0 && height > 0 ? width / height : 16 / 9;

    const fovRad = computeCesiumPerspectiveFovRad(
      this.activeHfovDeg,
      this.activeVfovDeg,
      this.activeFovMode,
      aspect
    );

    const frustum = this.viewer.camera.frustum as Partial<CesiumNS.PerspectiveFrustum> | undefined;
    if (frustum && typeof frustum.fov === 'number') {
      frustum.fov = fovRad;
      frustum.aspectRatio = aspect;
      if (typeof frustum.near === 'number') {
        frustum.near = 0.1;
      }
    }
  }

  public getActiveProjection(): CameraProjectionMode {
    return this.activeProjection;
  }

  public dispose(): void {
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

  private syncTargetFromPose(): void {
    const fwd = forwardFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
    this.targetEnu = {
      east: this.pose.position.east + fwd.east * this.rangeMeters,
      north: this.pose.position.north + fwd.north * this.rangeMeters,
      up: this.pose.position.up + fwd.up * this.rangeMeters
    };
  }

  private applyPoseToCesium(): void {
    const posEnu = new Cesium.Cartesian3(this.pose.position.east, this.pose.position.north, this.pose.position.up);
    const posEcef = Cesium.Matrix4.multiplyByPoint(this.enuToFixed, posEnu, new Cesium.Cartesian3());

    const fwd = forwardFromHeadingPitch(this.pose.headingRad, this.pose.pitchRad);
    const dirEcef = Cesium.Matrix4.multiplyByPointAsVector(
      this.enuToFixed,
      new Cesium.Cartesian3(fwd.east, fwd.north, fwd.up),
      new Cesium.Cartesian3()
    );
    Cesium.Cartesian3.normalize(dirEcef, dirEcef);

    // Compute ENU camera up vector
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
    if (this.dragMode === 'none') return;
    const dx = e.clientX - this.lastX;
    const dy = e.clientY - this.lastY;
    this.lastX = e.clientX;
    this.lastY = e.clientY;

    if (this.dragMode === 'orbit') {
      this.pose = orbitAroundTarget(this.targetEnu, this.pose.headingRad, this.pose.pitchRad, this.rangeMeters, dx, dy);
    } else if (this.dragMode === 'look') {
      this.pose = freeLook(this.pose, dx, dy);
    } else if (this.dragMode === 'pan') {
      const panScale = Math.max(0.05, this.rangeMeters * 0.0015);
      this.pose = panInCameraPlane(this.pose, dx, dy, panScale);
      this.syncTargetFromPose();
    }
    this.applyPoseToCesium();
  }

  private handleMouseUp(): void {
    this.dragMode = 'none';
  }

  private handleWheel(e: WheelEvent): void {
    e.preventDefault();
    const step = Math.max(1.0, this.rangeMeters * 0.08);
    const delta = e.deltaY < 0 ? 1 : -1;
    this.pose = dollyAlongView(this.pose, delta, step);
    this.rangeMeters = Math.max(1.0, this.rangeMeters - delta * step);
    this.applyPoseToCesium();
  }

  private handleKeyDown(e: KeyboardEvent): void {
    this.keysPressed.add(e.code);
  }

  private handleKeyUp(e: KeyboardEvent): void {
    this.keysPressed.delete(e.code);
  }

  private startLoop(): void {
    const tick = (nowMs: number) => {
      if (this.lastFrameMs === 0) this.lastFrameMs = nowMs;
      const dt = Math.min(0.1, (nowMs - this.lastFrameMs) / 1000);
      this.lastFrameMs = nowMs;

      const forward = (this.keysPressed.has('KeyW') ? 1 : 0) - (this.keysPressed.has('KeyS') ? 1 : 0);
      const right = (this.keysPressed.has('KeyD') ? 1 : 0) - (this.keysPressed.has('KeyA') ? 1 : 0);
      const up = (this.keysPressed.has('KeyE') ? 1 : 0) - (this.keysPressed.has('KeyQ') ? 1 : 0);

      if (forward !== 0 || right !== 0 || up !== 0) {
        const shift = this.keysPressed.has('ShiftLeft') || this.keysPressed.has('ShiftRight');
        this.pose = flyStepEnu(this.pose, { forward, right, up, shift }, dt, Math.max(15, this.rangeMeters * 0.25));
        this.syncTargetFromPose();
        this.applyPoseToCesium();
      }

      this.rafId = requestAnimationFrame(tick);
    };
    this.rafId = requestAnimationFrame(tick);
  }
}
