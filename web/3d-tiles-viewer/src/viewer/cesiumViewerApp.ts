import type * as CesiumNS from 'cesium';
import type {
  CameraProjectionMode,
  CaptureImagePayload,
  GeoOrigin,
  HostMessage,
  InitPayload,
  InteractionMode,
  LoadModelPayload,
  ModelPlacement,
  SetCameraPayload,
  SetLotBoundariesPayload,
  SetSafeFramePayload,
  SetSunPayload,
  UpdatePlacementPayload
} from '../contracts/ipc';
import type { HostBridge } from '../host/hostBridge';
import { EnuInputController } from '../camera/enuInputController';
import { extractAttributionText } from './attribution';
import { CaptureController, CaptureError } from './captureController';
import { InteractionToolController } from './interactionToolController';
import { LotBoundaryClipper } from './lotBoundaryClipper';
import { ModelRevisionState } from './modelRevisionState';
import { computeSafeFrameLayout } from './safeFrameLayout';

declare const Cesium: typeof CesiumNS & { VERSION?: string };

const DEFAULT_ORIGIN: GeoOrigin = {
  latDeg: 42.3600825,
  lonDeg: -71.0588801,
  ellipsoidHeightMeters: 0
};

export interface SafeFrameUiElements {
  overlay: HTMLElement;
  topBar: HTMLElement;
  bottomBar: HTMLElement;
  leftBar: HTMLElement;
  rightBar: HTMLElement;
  frameBox: HTMLElement;
  badge: HTMLElement;
}

export interface ViewerUiElements {
  container: HTMLElement;
  copyrightText: HTMLElement;
  tilesBanner: HTMLElement;
  planViewButton: HTMLButtonElement;
  resetNorthButton: HTMLButtonElement;
  projectionPill?: HTMLElement;
  sunPill?: HTMLElement;
  drawBanner?: HTMLElement;
  finishDrawButton?: HTMLButtonElement;
  cancelDrawButton?: HTMLButtonElement;
  safeFrame?: SafeFrameUiElements;
  captureOverlay?: HTMLElement;
}

export interface ResizeObserverLike {
  observe(target: Element): void;
  disconnect(): void;
}

export type ResizeObserverFactory = (callback: () => void) => ResizeObserverLike;

export interface CesiumViewerAppOptions {
  createResizeObserver?: ResizeObserverFactory;
}

export class CesiumViewerApp {
  private readonly bridge: HostBridge;
  private readonly ui: ViewerUiElements;
  private readonly revisionState = new ModelRevisionState();

  private viewer: CesiumNS.Viewer | null = null;
  private tileset: CesiumNS.Cesium3DTileset | null = null;
  private hasPermanentTilesetError = false;
  private activeModel: CesiumNS.Model | null = null;
  private cameraController: EnuInputController | null = null;
  private toolController: InteractionToolController | null = null;
  private lotBoundaryClipper: LotBoundaryClipper | null = null;
  private captureController: CaptureController | null = null;
  private captureIpcLocked = false;
  private deferredCaptureMessages: HostMessage[] = [];
  private creditPollTimer: number | null = null;
  private latestPlacement: ModelPlacement | null = null;
  private pendingInteractionMode: InteractionMode | null = null;
  private pendingLotBoundaries: SetLotBoundariesPayload | null = null;
  private pendingSetCamera: SetCameraPayload | null = null;
  private pendingSetSun: SetSunPayload | null = null;
  private currentSafeFrame: SetSafeFramePayload | null = null;
  private resizeObserver: ResizeObserverLike | null = null;
  private readonly handleResize = (): void => {
    this.renderSafeFrame();
  };
  private hasReceivedSetCamera = false;
  private pendingFinalMovePlacement = false;
  private removePendingFlyToReadyListener: (() => void) | null = null;
  private pendingFlyToReadyModel: CesiumNS.Model | null = null;

  public constructor(bridge: HostBridge, ui: ViewerUiElements, options?: CesiumViewerAppOptions) {
    this.bridge = bridge;
    this.ui = ui;

    if (typeof window !== 'undefined' && typeof window.addEventListener === 'function') {
      window.addEventListener('resize', this.handleResize);
    }

    const createResizeObserver =
      options?.createResizeObserver ??
      (typeof ResizeObserver !== 'undefined'
        ? (callback: () => void) => new ResizeObserver(callback)
        : undefined);
    if (createResizeObserver) {
      this.resizeObserver = createResizeObserver(this.handleResize);
      this.resizeObserver.observe(this.ui.container);
    }

    this.ui.planViewButton.addEventListener('click', () => this.cameraController?.setPlanView());
    this.ui.resetNorthButton.addEventListener('click', () => this.cameraController?.resetNorth());
    this.ui.finishDrawButton?.addEventListener('click', () => this.toolController?.finishDrawing());
    this.ui.cancelDrawButton?.addEventListener('click', () => this.toolController?.cancelDrawing());

    this.bridge.onMessage((msg) => {
      void this.handleMessage(msg);
    });
    this.bridge.sendReady();
  }

  private async handleMessage(msg: HostMessage): Promise<void> {
    if (
      this.captureIpcLocked &&
      msg.type !== 'captureImage' &&
      msg.type !== 'requestCameraState' &&
      msg.type !== 'setSafeFrame'
    ) {
      this.deferredCaptureMessages.push(msg);
      return;
    }

    switch (msg.type) {
      case 'init':
        await this.initialize(msg.payload, msg.requestId);
        break;
      case 'loadModel':
        await this.loadModel(msg.payload, msg.requestId);
        break;
      case 'updatePlacement':
        this.updatePlacement(msg.payload);
        break;
      case 'flyToModel':
        this.flyToModel();
        break;
      case 'setPlanView':
        this.cameraController?.setPlanView();
        break;
      case 'resetNorth':
        this.cameraController?.resetNorth();
        break;
      case 'setInteractionMode':
        this.setInteractionMode(msg.payload.mode);
        break;
      case 'setLotBoundaries':
        this.setLotBoundaries(msg.payload);
        break;
      case 'setCamera':
        this.setCamera(msg.payload);
        break;
      case 'requestCameraState':
        this.handleRequestCameraState(msg.requestId);
        break;
      case 'setSun':
        this.setSun(msg.payload);
        break;
      case 'setSafeFrame':
        this.setSafeFrame(msg.payload);
        break;
      case 'captureImage':
        await this.handleCaptureImage(msg.payload, msg.requestId);
        break;
    }
  }

  private async initialize(payload: InitPayload, requestId?: string): Promise<void> {
    if (this.viewer) {
      this.bridge.sendInitialized(Cesium.VERSION ?? '1.148.1', requestId);
      return;
    }

    try {
      this.viewer = new Cesium.Viewer(this.ui.container, {
        globe: false,
        skyAtmosphere: new Cesium.SkyAtmosphere(),
        animation: false,
        timeline: false,
        fullscreenButton: false,
        vrButton: false,
        geocoder: false,
        homeButton: false,
        infoBox: false,
        sceneModePicker: false,
        selectionIndicator: false,
        navigationHelpButton: false,
        baseLayerPicker: false,
        shadows: true,
        msaaSamples: 4,
        contextOptions: {
          webgl: {
            preserveDrawingBuffer: true
          }
        }
      });

      this.viewer.scene.highDynamicRange = true;
      this.viewer.scene.postProcessStages.tonemapper = Cesium.Tonemapper.PBR_NEUTRAL;

      this.cameraController = new EnuInputController(
        this.viewer,
        undefined,
        undefined,
        undefined,
        {
          onUserCameraChanged: (cameraPayload) => this.bridge.sendCameraChanged(cameraPayload),
          hasActiveModel: () => this.activeModel !== null
        }
      );
      this.lotBoundaryClipper = new LotBoundaryClipper(this.viewer);
      this.toolController = new InteractionToolController(this.viewer, this.cameraController, {
        getPlacement: () => this.latestPlacement,
        getActiveModel: () => this.activeModel,
        onModelMoved: (deltaEastMeters, deltaNorthMeters, final) => {
          if (final) {
            this.pendingFinalMovePlacement = true;
          }
          this.bridge.sendModelMoved(deltaEastMeters, deltaNorthMeters, final);
          if (final) {
            this.lotBoundaryClipper?.flush();
          }
        },
        onStreetGradePicked: (wgs84EllipsoidHeightMeters) => {
          this.bridge.sendStreetGradePicked(wgs84EllipsoidHeightMeters);
        },
        onModeChanged: (mode) => {
          this.updateDrawHud(mode, this.toolController?.drawVertexCount ?? 0);
          this.bridge.sendInteractionModeChanged(mode);
        },
        onLotBoundaryDrawn: (verticesEnu) => {
          this.bridge.sendLotBoundaryDrawn(verticesEnu);
        },
        onDrawPreviewChanged: (verticesEnu, hoverPointEnu) => {
          this.updateDrawHud(this.toolController?.mode ?? 'navigate', verticesEnu.length);
          this.lotBoundaryClipper?.setDrawPreview(
            verticesEnu,
            hoverPointEnu,
            this.latestPlacement?.origin ?? DEFAULT_ORIGIN
          );
        }
      });

      this.captureController = new CaptureController({
        viewer: this.viewer,
        container: this.ui.container,
        captureOverlay: this.ui.captureOverlay,
        cameraController: this.cameraController,
        toolController: this.toolController,
        getAttributionText: () => this.getAttributionText(),
        setIpcLocked: (locked) => this.setCaptureIpcLocked(locked),
        getTileset: () => this.tileset,
        isTilesetLoadError: () => this.hasPermanentTilesetError
      });

      if (this.pendingLotBoundaries) {
        this.lotBoundaryClipper.applyNow(
          this.pendingLotBoundaries,
          this.latestPlacement?.origin ?? DEFAULT_ORIGIN
        );
        this.pendingLotBoundaries = null;
      }

      if (this.pendingInteractionMode) {
        this.toolController.setMode(this.pendingInteractionMode);
        this.pendingInteractionMode = null;
      }

      if (this.pendingSetCamera) {
        this.cameraController.applySetCamera(this.pendingSetCamera);
        this.updateProjectionHud(
          this.pendingSetCamera.projection,
          this.pendingSetCamera.isProjectionOverride === true
        );
        this.pendingSetCamera = null;
      }

      if (this.pendingSetSun) {
        this.applySunToClock(this.pendingSetSun);
        this.updateSunHud(this.pendingSetSun);
        this.pendingSetSun = null;
      }

      this.creditPollTimer = window.setInterval(() => this.updateAttribution(), 1000);
      this.bridge.sendInitialized(Cesium.VERSION ?? '1.148.1', requestId);

      await this.loadGoogleTileset(payload);
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      this.bridge.sendError('INIT_FAILED', message, requestId);
    }
  }

  private async loadGoogleTileset(payload: InitPayload): Promise<void> {
    if (!this.viewer) return;

    this.hasPermanentTilesetError = false;
    this.updateTilesStatus('loading');

    try {
      const tilesetUrl = `https://tile.googleapis.com/v1/3dtiles/root.json?key=${encodeURIComponent(payload.apiKey)}`;
      const tileset = await Cesium.Cesium3DTileset.fromUrl(tilesetUrl, {
        showCreditsOnScreen: true,
        cacheBytes: payload.cacheBytes,
        maximumCacheOverflowBytes: payload.cacheOverflowBytes
      });

      this.tileset = tileset;
      this.viewer.scene.primitives.add(tileset);
      this.lotBoundaryClipper?.setTileset(tileset);

      tileset.allTilesLoaded.addEventListener(() => {
        if (this.revisionState.tilesStatus !== 'loaded') {
          this.updateTilesStatus('loaded');
        }
      });

      tileset.tileFailed.addEventListener(() => {
        if (this.revisionState.tilesStatus !== 'error') {
          this.updateTilesStatus('error', 'Google Photorealistic 3D Tiles reported a tile load failure.');
        }
      });

      this.updateTilesStatus('loaded');
    } catch (err) {
      this.hasPermanentTilesetError = true;
      const rawMsg = err instanceof Error ? err.message : String(err);
      const safeMsg = rawMsg.replace(/key=[^&\s]+/gi, 'key=REDACTED');
      this.updateTilesStatus('error', safeMsg);
    }
  }

  private async loadModel(payload: LoadModelPayload, requestId?: string): Promise<void> {
    if (!this.viewer) {
      this.bridge.sendError('NOT_INITIALIZED', 'Viewer must be initialized before loadModel.', requestId);
      return;
    }

    if (!this.revisionState.acceptRevision(payload.revision)) {
      this.bridge.sendLog('warn', `Ignored stale loadModel revision ${payload.revision}.`, requestId);
      return;
    }

    this.pendingFinalMovePlacement = false;

    try {
      this.latestPlacement = payload.placement;
      const { origin } = payload.placement;
      this.cameraController?.setEnuOrigin(origin.latDeg, origin.lonDeg, origin.ellipsoidHeightMeters);
      this.lotBoundaryClipper?.updateOriginIfActive(origin, false);

      const modelMatrix = this.buildModelMatrix(payload.placement);

      const nextModel = await Cesium.Model.fromGltfAsync({
        url: payload.modelUrl,
        modelMatrix,
        upAxis: Cesium.Axis.Y,
        forwardAxis: Cesium.Axis.X
      });

      const hadLoadedModel = this.activeModel !== null;

      this.clearPendingFlyToReadyListener();
      if (this.activeModel) {
        this.viewer.scene.primitives.remove(this.activeModel);
        this.activeModel.destroy();
        this.activeModel = null;
      }

      this.activeModel = nextModel;
      this.activeModel.show = true;
      this.viewer.scene.primitives.add(nextModel);
      this.revisionState.markModelLoaded(payload.revision);

      if (this.latestPlacement) {
        if (this.hasReceivedSetCamera && this.latestPlacement === payload.placement) {
          this.activeModel.modelMatrix = this.buildModelMatrix(this.latestPlacement);
        } else {
          this.applyPlacementToActiveModel(this.latestPlacement, false, this.latestPlacement);
        }
      }

      if (!hadLoadedModel && !this.hasReceivedSetCamera) {
        const targetModel = nextModel;
        this.removePendingFlyToReadyListener = targetModel.readyEvent.addEventListener(() => {
          this.clearPendingFlyToReadyListener();
          if (this.activeModel === targetModel && !this.hasReceivedSetCamera) {
            this.flyToModel();
          }
        });
      }

      this.bridge.sendLog('info', `Loaded glTF model revision ${payload.revision}.`, requestId);
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      this.bridge.sendError('MODEL_LOAD_FAILED', message, requestId);
    }
  }

  private updatePlacement(payload: UpdatePlacementPayload): void {
    const prevPlacement = this.latestPlacement;
    this.latestPlacement = payload.placement;
    if (!this.viewer) return;

    const isFinalMovePlacement = this.pendingFinalMovePlacement && payload.flyTo !== true;
    const forceImmediateClip = payload.flyTo === true || isFinalMovePlacement;
    this.pendingFinalMovePlacement = false;

    this.applyPlacementToActiveModel(
      payload.placement,
      payload.flyTo === true,
      prevPlacement,
      isFinalMovePlacement
    );
    if (payload.lotBoundaries) {
      const hasActivePolygons =
        payload.lotBoundaries.enabled &&
        payload.lotBoundaries.polygons.some((p) => p.enabled && p.verticesEnu.length >= 3);
      if (forceImmediateClip || !hasActivePolygons) {
        this.lotBoundaryClipper?.applyNow(payload.lotBoundaries, payload.placement.origin);
      } else {
        this.lotBoundaryClipper?.scheduleThrottled(payload.lotBoundaries, payload.placement.origin);
      }
    } else {
      this.lotBoundaryClipper?.updateOriginIfActive(payload.placement.origin, !forceImmediateClip);
    }
  }

  private setLotBoundaries(payload: SetLotBoundariesPayload): void {
    if (!this.lotBoundaryClipper) {
      this.pendingLotBoundaries = payload;
      return;
    }
    this.lotBoundaryClipper.applyNow(payload, this.latestPlacement?.origin ?? DEFAULT_ORIGIN);
  }

  private setCamera(payload: SetCameraPayload): void {
    this.hasReceivedSetCamera = true;
    this.updateProjectionHud(payload.projection, payload.isProjectionOverride === true);
    if (!this.cameraController) {
      this.pendingSetCamera = payload;
      return;
    }
    this.cameraController.applySetCamera(payload);
  }

  private handleRequestCameraState(requestId?: string): void {
    if (!requestId) {
      this.bridge.sendError('INVALID_MESSAGE', 'requestCameraState requires a top-level requestId.');
      return;
    }

    if (!this.cameraController) {
      this.bridge.sendError(
        'NOT_INITIALIZED',
        'Viewer must be initialized before requestCameraState.',
        requestId
      );
      return;
    }

    const state = this.cameraController.getCameraState();
    this.bridge.sendCameraState(state, requestId);
  }

  private setSun(payload: SetSunPayload): void {
    this.updateSunHud(payload);
    if (!this.viewer) {
      this.pendingSetSun = payload;
      return;
    }
    this.applySunToClock(payload);
  }

  private applySunToClock(payload: SetSunPayload): void {
    if (!this.viewer) {
      return;
    }
    this.viewer.clock.currentTime = Cesium.JulianDate.fromIso8601(payload.isoUtc);
    this.viewer.clock.shouldAnimate = false;
  }

  private updateSunHud(payload: SetSunPayload): void {
    if (!this.ui.sunPill) {
      return;
    }

    const trimmed = payload.sourceLabel.trim();
    this.ui.sunPill.textContent = trimmed.startsWith('Sun:') ? trimmed : `Sun: ${trimmed}`;
    if (this.ui.sunPill.classList) {
      this.ui.sunPill.classList.toggle('hud-pill-override', payload.isOverride);
    }
  }

  private updateProjectionHud(projection: CameraProjectionMode, isOverride = false): void {
    if (!this.ui.projectionPill) {
      return;
    }

    let label: string;
    switch (projection) {
      case 'twoPoint':
        label = '2-Point';
        break;
      case 'orthographic':
        label = 'Orthographic';
        break;
      case 'threePoint':
      default:
        label = '3-Point';
        break;
    }

    this.ui.projectionPill.textContent = isOverride ? `${label} (Override)` : label;
    this.ui.projectionPill.classList?.toggle('hud-pill-override', isOverride);
  }

  private updateDrawHud(mode: InteractionMode, vertexCount: number): void {
    if (this.ui.drawBanner) {
      this.ui.drawBanner.style.display = mode === 'drawLotBoundary' ? 'flex' : 'none';
    }
    if (this.ui.finishDrawButton) {
      this.ui.finishDrawButton.disabled = vertexCount < 3;
    }
  }

  private setInteractionMode(mode: InteractionMode): void {
    if (!this.toolController) {
      this.pendingInteractionMode = mode;
      return;
    }
    this.toolController.setMode(mode);
  }

  private applyPlacementToActiveModel(
    placement: ModelPlacement,
    flyTo: boolean,
    prevPlacement: ModelPlacement | null = null,
    isFinalMovePlacement = false
  ): void {
    const { origin } = placement;
    if (!this.toolController?.isDraggingModel) {
      if (isFinalMovePlacement) {
        this.cameraController?.setEnuOrigin(
          origin.latDeg,
          origin.lonDeg,
          origin.ellipsoidHeightMeters,
          true
        );
      } else if (prevPlacement) {
        const offsetDelta = {
          east: placement.originOffsetEnuMeters.east - prevPlacement.originOffsetEnuMeters.east,
          north: placement.originOffsetEnuMeters.north - prevPlacement.originOffsetEnuMeters.north,
          up: placement.originOffsetEnuMeters.up - prevPlacement.originOffsetEnuMeters.up
        };
        const hasOffsetDelta =
          Math.abs(offsetDelta.east) > 0 ||
          Math.abs(offsetDelta.north) > 0 ||
          Math.abs(offsetDelta.up) > 0;
        if (hasOffsetDelta) {
          this.cameraController?.setEnuOrigin(
            origin.latDeg,
            origin.lonDeg,
            origin.ellipsoidHeightMeters,
            false,
            offsetDelta
          );
        } else {
          this.cameraController?.setEnuOrigin(
            origin.latDeg,
            origin.lonDeg,
            origin.ellipsoidHeightMeters,
            false
          );
        }
      } else {
        this.cameraController?.setEnuOrigin(
          origin.latDeg,
          origin.lonDeg,
          origin.ellipsoidHeightMeters,
          false
        );
      }
    }

    if (this.activeModel) {
      this.activeModel.modelMatrix = this.buildModelMatrix(placement);
    }

    if (flyTo) {
      if (this.activeModel) {
        this.flyToModel();
      } else if (this.cameraController) {
        const originEcef = Cesium.Cartesian3.fromDegrees(
          origin.lonDeg,
          origin.latDeg,
          origin.ellipsoidHeightMeters
        );
        this.cameraController.flyToBoundingSphere(originEcef, 60);
      }
    }
  }

  private buildModelMatrix(placement: ModelPlacement): CesiumNS.Matrix4 {
    const { origin, internalToEnuYawRad, originOffsetEnuMeters } = placement;
    const originEcef = Cesium.Cartesian3.fromDegrees(
      origin.lonDeg,
      origin.latDeg,
      origin.ellipsoidHeightMeters
    );
    const enuToFixed = Cesium.Transforms.eastNorthUpToFixedFrame(originEcef);
    const translation = Cesium.Matrix4.fromTranslation(
      new Cesium.Cartesian3(
        originOffsetEnuMeters.east,
        originOffsetEnuMeters.north,
        originOffsetEnuMeters.up
      )
    );
    const rotationZ = Cesium.Matrix4.fromRotationTranslation(
      Cesium.Matrix3.fromRotationZ(internalToEnuYawRad)
    );

    const localMatrix = Cesium.Matrix4.multiply(translation, rotationZ, new Cesium.Matrix4());
    return Cesium.Matrix4.multiply(enuToFixed, localMatrix, new Cesium.Matrix4());
  }

  private clearPendingFlyToReadyListener(): void {
    const remove = this.removePendingFlyToReadyListener;
    this.removePendingFlyToReadyListener = null;
    this.pendingFlyToReadyModel = null;
    remove?.();
  }

  private flyToModel(): void {
    if (!this.activeModel || !this.cameraController) return;
    if (!this.activeModel.ready) {
      const targetModel = this.activeModel;
      if (this.pendingFlyToReadyModel === targetModel && this.removePendingFlyToReadyListener !== null) {
        return;
      }
      this.clearPendingFlyToReadyListener();
      this.pendingFlyToReadyModel = targetModel;
      this.removePendingFlyToReadyListener = targetModel.readyEvent.addEventListener(() => {
        this.clearPendingFlyToReadyListener();
        if (this.activeModel === targetModel) {
          this.flyToModel();
        }
      });
      return;
    }
    const sphere = this.activeModel.boundingSphere;
    if (sphere && sphere.radius > 0) {
      this.cameraController.flyToBoundingSphere(sphere.center, sphere.radius);
    }
  }

  private updateTilesStatus(status: 'loading' | 'loaded' | 'error', message?: string): void {
    this.revisionState.setTilesStatus(status, message);
    this.bridge.sendTilesStatus(status, message);

    if (status === 'error') {
      this.showTilesErrorBanner(message ?? 'Google Photorealistic 3D Tiles error.');
      return;
    }

    this.ui.tilesBanner.style.display = 'none';
    if (status === 'loaded') {
      this.updateAttribution();
    }
  }

  private showTilesErrorBanner(message: string): void {
    this.ui.tilesBanner.textContent = `3D Tiles unavailable (${message}). Revit model remains visible.`;
    this.ui.tilesBanner.style.display = 'block';
  }

  private setSafeFrame(payload: SetSafeFramePayload): void {
    this.currentSafeFrame = payload;
    this.renderSafeFrame();
  }

  private renderSafeFrame(): void {
    const sf = this.ui.safeFrame;
    if (!sf) {
      return;
    }

    const viewportWidth =
      this.ui.container.clientWidth || (typeof window !== 'undefined' ? window.innerWidth : 0);
    const viewportHeight =
      this.ui.container.clientHeight || (typeof window !== 'undefined' ? window.innerHeight : 0);
    const layout = computeSafeFrameLayout(viewportWidth, viewportHeight, this.currentSafeFrame);

    if (!layout.visible) {
      sf.overlay.style.display = 'none';
      return;
    }

    sf.overlay.style.display = 'block';
    sf.topBar.style.height = `${layout.barTopHeightPx}px`;
    sf.bottomBar.style.height = `${layout.barBottomHeightPx}px`;
    sf.leftBar.style.width = `${layout.barLeftWidthPx}px`;
    sf.rightBar.style.width = `${layout.barRightWidthPx}px`;
    sf.frameBox.style.left = `${layout.frameLeftPx}px`;
    sf.frameBox.style.top = `${layout.frameTopPx}px`;
    sf.frameBox.style.width = `${layout.frameWidthPx}px`;
    sf.frameBox.style.height = `${layout.frameHeightPx}px`;
    sf.badge.textContent = layout.badgeText;
  }

  private setCaptureIpcLocked(locked: boolean): void {
    this.captureIpcLocked = locked;
    if (!locked && this.deferredCaptureMessages.length > 0) {
      const pending = this.deferredCaptureMessages.splice(0, this.deferredCaptureMessages.length);
      for (const msg of pending) {
        void this.handleMessage(msg);
      }
    }
  }

  private async handleCaptureImage(payload: CaptureImagePayload, requestId?: string): Promise<void> {
    if (!requestId) {
      this.bridge.sendError('INVALID_MESSAGE', 'captureImage requires a top-level requestId.');
      return;
    }

    if (!this.captureController) {
      this.bridge.sendError(
        'CAPTURE_FAILED',
        'Viewer must be initialized before captureImage.',
        requestId
      );
      return;
    }

    try {
      const result = await this.captureController.capture(payload);
      this.bridge.sendCaptureResult(result, requestId);
    } catch (err) {
      const code = err instanceof CaptureError ? err.code : 'CAPTURE_FAILED';
      const message = err instanceof Error ? err.message : String(err);
      this.bridge.sendError(code, message, requestId);
    }
  }

  private getAttributionText(): string {
    const creditDisplay = (
      this.viewer as unknown as {
        creditDisplay?: { container?: { innerHTML?: string; textContent?: string } };
      } | null
    )?.creditDisplay;
    return extractAttributionText(creditDisplay?.container, this.tileset?.asset?.copyright);
  }

  private updateAttribution(): void {
    this.ui.copyrightText.textContent = this.getAttributionText();
  }

  public dispose(): void {
    this.resizeObserver?.disconnect();
    this.resizeObserver = null;
    if (typeof window !== 'undefined' && typeof window.removeEventListener === 'function') {
      window.removeEventListener('resize', this.handleResize);
    }
    this.pendingFinalMovePlacement = false;
    if (this.creditPollTimer !== null) {
      clearInterval(this.creditPollTimer);
      this.creditPollTimer = null;
    }
    this.toolController?.dispose();
    this.toolController = null;
    this.lotBoundaryClipper?.dispose();
    this.lotBoundaryClipper = null;
    this.cameraController?.dispose();
    this.clearPendingFlyToReadyListener();
    if (this.activeModel) {
      this.activeModel.destroy();
      this.activeModel = null;
    }
    this.viewer?.destroy();
    this.viewer = null;
    this.bridge.dispose();
  }
}
