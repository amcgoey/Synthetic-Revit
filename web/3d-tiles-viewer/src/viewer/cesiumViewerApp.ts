import type * as CesiumNS from 'cesium';
import type { HostMessage, InitPayload, LoadModelPayload } from '../contracts/ipc';
import type { HostBridge } from '../host/hostBridge';
import { EnuInputController } from '../camera/enuInputController';
import { ModelRevisionState } from './modelRevisionState';

declare const Cesium: typeof CesiumNS & { VERSION?: string };

export interface ViewerUiElements {
  container: HTMLElement;
  copyrightText: HTMLElement;
  tilesBanner: HTMLElement;
  planViewButton: HTMLButtonElement;
  resetNorthButton: HTMLButtonElement;
}

export class CesiumViewerApp {
  private readonly bridge: HostBridge;
  private readonly ui: ViewerUiElements;
  private readonly revisionState = new ModelRevisionState();

  private viewer: CesiumNS.Viewer | null = null;
  private tileset: CesiumNS.Cesium3DTileset | null = null;
  private activeModel: CesiumNS.Model | null = null;
  private cameraController: EnuInputController | null = null;
  private creditPollTimer: number | null = null;

  public constructor(bridge: HostBridge, ui: ViewerUiElements) {
    this.bridge = bridge;
    this.ui = ui;

    this.ui.planViewButton.addEventListener('click', () => this.cameraController?.setPlanView());
    this.ui.resetNorthButton.addEventListener('click', () => this.cameraController?.resetNorth());

    this.bridge.onMessage((msg) => {
      void this.handleMessage(msg);
    });
    this.bridge.sendReady();
  }

  private async handleMessage(msg: HostMessage): Promise<void> {
    switch (msg.type) {
      case 'init':
        await this.initialize(msg.payload, msg.requestId);
        break;
      case 'loadModel':
        await this.loadModel(msg.payload, msg.requestId);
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
        msaaSamples: 4
      });

      this.viewer.scene.highDynamicRange = true;
      this.viewer.scene.postProcessStages.tonemapper = Cesium.Tonemapper.PBR_NEUTRAL;

      this.cameraController = new EnuInputController(this.viewer);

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

    this.revisionState.setTilesStatus('loading');
    this.bridge.sendTilesStatus('loading');
    this.ui.tilesBanner.style.display = 'none';

    try {
      const tilesetUrl = `https://tile.googleapis.com/v1/3dtiles/root.json?key=${encodeURIComponent(payload.apiKey)}`;
      const tileset = await Cesium.Cesium3DTileset.fromUrl(tilesetUrl, {
        showCreditsOnScreen: true,
        cacheBytes: payload.cacheBytes,
        maximumCacheOverflowBytes: payload.cacheOverflowBytes
      });

      this.tileset = tileset;
      this.viewer.scene.primitives.add(tileset);

      tileset.allTilesLoaded.addEventListener(() => {
        if (this.revisionState.tilesStatus !== 'loaded') {
          this.revisionState.setTilesStatus('loaded');
          this.bridge.sendTilesStatus('loaded');
          this.ui.tilesBanner.style.display = 'none';
          this.updateAttribution();
        }
      });

      tileset.tileFailed.addEventListener(() => {
        if (this.revisionState.tilesStatus !== 'error') {
          const msg = 'Google Photorealistic 3D Tiles reported a tile load failure.';
          this.revisionState.setTilesStatus('error', msg);
          this.bridge.sendTilesStatus('error', msg);
          this.showTilesErrorBanner(msg);
        }
      });

      this.revisionState.setTilesStatus('loaded');
      this.bridge.sendTilesStatus('loaded');
      this.updateAttribution();
    } catch (err) {
      const rawMsg = err instanceof Error ? err.message : String(err);
      const safeMsg = rawMsg.replace(/key=[^&\s]+/gi, 'key=REDACTED');
      this.revisionState.setTilesStatus('error', safeMsg);
      this.bridge.sendTilesStatus('error', safeMsg);
      this.showTilesErrorBanner(safeMsg);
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

    try {
      const { origin, internalToEnuYawRad, originOffsetEnuMeters } = payload.placement;
      this.cameraController?.setEnuOrigin(origin.latDeg, origin.lonDeg, origin.ellipsoidHeightMeters);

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
      const modelMatrix = Cesium.Matrix4.multiply(enuToFixed, localMatrix, new Cesium.Matrix4());

      const nextModel = await Cesium.Model.fromGltfAsync({
        url: payload.modelUrl,
        modelMatrix,
        upAxis: Cesium.Axis.Y,
        forwardAxis: Cesium.Axis.X
      });

      if (this.activeModel) {
        this.viewer.scene.primitives.remove(this.activeModel);
        this.activeModel.destroy();
        this.activeModel = null;
      }

      this.activeModel = nextModel;
      this.activeModel.show = true;
      this.viewer.scene.primitives.add(nextModel);
      this.revisionState.markModelLoaded(payload.revision);

      nextModel.readyEvent.addEventListener(() => {
        this.flyToModel();
      });

      this.bridge.sendLog('info', `Loaded glTF model revision ${payload.revision}.`, requestId);
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      this.bridge.sendError('MODEL_LOAD_FAILED', message, requestId);
    }
  }

  private flyToModel(): void {
    if (!this.activeModel || !this.cameraController) return;
    const sphere = this.activeModel.boundingSphere;
    if (sphere && sphere.radius > 0) {
      this.cameraController.flyToBoundingSphere(sphere.center, sphere.radius);
    }
  }

  private showTilesErrorBanner(message: string): void {
    this.ui.tilesBanner.textContent = `3D Tiles unavailable (${message}). Revit model remains visible.`;
    this.ui.tilesBanner.style.display = 'block';
  }

  private updateAttribution(): void {
    const copyright = this.tileset?.asset?.copyright;
    const trimmed = typeof copyright === 'string' ? copyright.trim() : '';
    this.ui.copyrightText.textContent = trimmed.length > 0 ? trimmed : 'Map data © Google';
  }

  public dispose(): void {
    if (this.creditPollTimer !== null) {
      clearInterval(this.creditPollTimer);
      this.creditPollTimer = null;
    }
    this.cameraController?.dispose();
    if (this.activeModel) {
      this.activeModel.destroy();
      this.activeModel = null;
    }
    this.viewer?.destroy();
    this.viewer = null;
    this.bridge.dispose();
  }
}
