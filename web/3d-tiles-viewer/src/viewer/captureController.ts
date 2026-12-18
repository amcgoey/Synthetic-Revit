import type * as CesiumNS from 'cesium';
import {
  MAX_EXPORT_EDGE_PX,
  type CaptureImagePayload,
  type CaptureResultPayload
} from '../contracts/ipc';
import type { EnuInputController } from '../camera/enuInputController';
import {
  computeCaptureFrustumParams,
  scaleTargetToMaxEdge
} from '../camera/captureFrustumMath';
import type { InteractionToolController } from './interactionToolController';

const DEG_TO_RAD = Math.PI / 180;
const PNG_DATA_URL_PREFIX = 'data:image/png;base64,';
const MAX_BASE64_LENGTH = 64 * 1024 * 1024;
const REQUIRED_SETTLED_FRAMES = 10;

export class CaptureError extends Error {
  public readonly code: string;

  public constructor(code: string, message: string) {
    super(message);
    this.name = 'CaptureError';
    this.code = code;
  }
}

export interface CaptureControllerDeps {
  viewer: CesiumNS.Viewer;
  container: HTMLElement;
  captureOverlay?: HTMLElement;
  cameraController: EnuInputController;
  toolController?: InteractionToolController | null;
  getAttributionText: () => string;
  setIpcLocked: (locked: boolean) => void;
  getTileset?: () => CesiumNS.Cesium3DTileset | null;
  isTilesetLoadError?: () => boolean;
  now?: () => number;
  nextFrame?: () => Promise<void>;
  createOffscreenCanvas?: (width: number, height: number) => HTMLCanvasElement | null;
}

function defaultNextFrame(): Promise<void> {
  if (typeof requestAnimationFrame === 'function') {
    return new Promise((resolve) => {
      requestAnimationFrame(() => resolve());
    });
  }
  return new Promise((resolve) => {
    setTimeout(resolve, 0);
  });
}

function defaultCreateOffscreenCanvas(width: number, height: number): HTMLCanvasElement | null {
  if (typeof document === 'undefined' || typeof document.createElement !== 'function') {
    return null;
  }
  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  return canvas;
}

export class CaptureController {
  private readonly deps: CaptureControllerDeps;
  private isCapturing = false;

  public constructor(deps: CaptureControllerDeps) {
    this.deps = deps;
  }

  public get capturing(): boolean {
    return this.isCapturing;
  }

  public async capture(payload: CaptureImagePayload): Promise<CaptureResultPayload> {
    if (this.isCapturing) {
      throw new CaptureError('CAPTURE_FAILED', 'A capture is already in progress.');
    }

    const liveWidth = this.deps.container.clientWidth;
    const liveHeight = this.deps.container.clientHeight;
    if (liveWidth <= 0 || liveHeight <= 0) {
      throw new CaptureError('CAPTURE_FAILED', 'Viewport dimensions must be greater than zero.');
    }

    this.isCapturing = true;

    const prevStyleWidth = this.deps.container.style.width;
    const prevStyleHeight = this.deps.container.style.height;
    const prevResolutionScale = this.deps.viewer.resolutionScale;
    const cameraState = this.deps.cameraController.getCameraState();
    const viewportAspect = liveWidth / liveHeight;

    try {
      const requestedW = payload.useViewportSize ? liveWidth : payload.widthPx;
      const requestedH = payload.useViewportSize ? liveHeight : payload.heightPx;
      if (requestedW <= 0 || requestedH <= 0) {
        throw new CaptureError('CAPTURE_FAILED', 'Target capture dimensions must be positive.');
      }

      const gl = this.getWebGlContext();
      if (gl && typeof gl.isContextLost === 'function' && gl.isContextLost()) {
        throw new CaptureError('CAPTURE_FAILED', 'WebGL context is lost.');
      }

      const maxEdge = this.resolveMaxWebGlEdge(gl);
      const { widthPx, heightPx } = scaleTargetToMaxEdge(requestedW, requestedH, maxEdge);

      if (this.deps.captureOverlay) {
        this.deps.captureOverlay.textContent = `Exporting ${widthPx}\u00D7${heightPx} PNG\u2026`;
        this.deps.captureOverlay.style.display = 'flex';
      }

      this.deps.cameraController.setCaptureLocked(true);
      this.deps.toolController?.setCaptureLocked(true);
      this.deps.setIpcLocked(true);

      this.deps.viewer.resolutionScale = 1.0;
      this.deps.container.style.width = `${widthPx}px`;
      this.deps.container.style.height = `${heightPx}px`;
      this.deps.viewer.resize();

      const frustum = this.deps.viewer.camera?.frustum as
        | {
            fov?: number;
            aspectRatio?: number;
            width?: number;
            verticalShiftRad?: number;
            syncYOffset?: () => void;
          }
        | undefined;
      if (frustum) {
        const targetAspect = widthPx / heightPx;
        const frustumParams = computeCaptureFrustumParams({
          projection: cameraState.projection,
          liveHfovRad: cameraState.hfovDeg * DEG_TO_RAD,
          liveVfovRad: cameraState.vfovDeg * DEG_TO_RAD,
          verticalShiftRad: cameraState.verticalShiftRad,
          orthoWidthMeters: cameraState.orthoWidthMeters,
          targetAspect,
          viewportAspect
        });

        frustum.aspectRatio = frustumParams.aspectRatio;
        if (frustumParams.projection === 'orthographic') {
          if (typeof frustum.width === 'number' && frustumParams.orthoWidthMeters !== undefined) {
            frustum.width = frustumParams.orthoWidthMeters;
          }
        } else {
          if (typeof frustum.fov === 'number' && frustumParams.fovRad !== undefined) {
            frustum.fov = frustumParams.fovRad;
          }
          if (
            typeof frustum.verticalShiftRad === 'number' &&
            frustumParams.verticalShiftRad !== undefined
          ) {
            frustum.verticalShiftRad = frustumParams.verticalShiftRad;
          }
          if (typeof frustum.syncYOffset === 'function') {
            frustum.syncYOffset();
          }
        }
      }

      const { tilesTimedOut, tilesDegraded } = await this.settleTileset(payload.timeoutMs, gl);

      if (gl && typeof gl.isContextLost === 'function' && gl.isContextLost()) {
        throw new CaptureError('CAPTURE_FAILED', 'WebGL context lost during capture render.');
      }

      const createCanvas = this.deps.createOffscreenCanvas ?? defaultCreateOffscreenCanvas;
      const exportCanvas = createCanvas(widthPx, heightPx);
      if (!exportCanvas) {
        throw new CaptureError('CAPTURE_FAILED', 'Unable to allocate offscreen 2D export canvas.');
      }

      const ctx2d = exportCanvas.getContext('2d');
      if (!ctx2d) {
        throw new CaptureError('CAPTURE_FAILED', 'Unable to acquire 2D context for PNG export.');
      }

      ctx2d.drawImage(this.deps.viewer.canvas, 0, 0, widthPx, heightPx);
      const attributionText = this.deps.getAttributionText();
      this.compositeAttributionOverlay(ctx2d, widthPx, heightPx, attributionText);

      const dataUrl = exportCanvas.toDataURL('image/png');
      if (!dataUrl || !dataUrl.startsWith(PNG_DATA_URL_PREFIX)) {
        throw new CaptureError('CAPTURE_FAILED', 'Canvas did not produce a valid PNG data URL.');
      }

      const pngBase64 = dataUrl.slice(PNG_DATA_URL_PREFIX.length);
      if (pngBase64.length === 0 || pngBase64.length > MAX_BASE64_LENGTH) {
        throw new CaptureError(
          'CAPTURE_FAILED',
          'Captured PNG payload was empty or exceeded the 64 MB ceiling.'
        );
      }

      const warningMessage = this.buildWarningMessage(tilesTimedOut, tilesDegraded);

      return {
        pngBase64,
        widthPx,
        heightPx,
        tilesTimedOut,
        tilesDegraded,
        attributionText,
        ...(warningMessage ? { warningMessage } : {})
      };
    } catch (err) {
      if (err instanceof CaptureError) {
        throw err;
      }
      const message = err instanceof Error ? err.message : String(err);
      throw new CaptureError('CAPTURE_FAILED', message);
    } finally {
      this.deps.container.style.width = prevStyleWidth;
      this.deps.container.style.height = prevStyleHeight;
      this.deps.viewer.resolutionScale = prevResolutionScale;
      this.deps.cameraController.restoreAfterCapture();
      this.deps.viewer.resize();
      this.deps.setIpcLocked(false);
      this.deps.toolController?.setCaptureLocked(false);
      this.deps.cameraController.setCaptureLocked(false);
      if (this.deps.captureOverlay) {
        this.deps.captureOverlay.style.display = 'none';
      }
      this.isCapturing = false;
    }
  }

  private async settleTileset(
    timeoutMs: number,
    gl: WebGLRenderingContext | null
  ): Promise<{ tilesTimedOut: boolean; tilesDegraded: boolean }> {
    if (!this.deps.getTileset) {
      this.deps.viewer.scene.render();
      return { tilesTimedOut: false, tilesDegraded: false };
    }

    const now = this.deps.now ?? (() => Date.now());
    const nextFrame = this.deps.nextFrame ?? defaultNextFrame;
    const effectiveTimeoutMs = Number.isFinite(timeoutMs) && timeoutMs > 0 ? timeoutMs : 0;
    const startMs = now();

    let tilesDegraded = false;
    let tilesTimedOut = false;
    let consecutiveSettledFrames = 0;
    let pendingRequests = 0;
    let tilesProcessing = 0;
    let attachedTileset: CesiumNS.Cesium3DTileset | null = null;
    let tileFailedUnsubscribe: (() => void) | null = null;
    let loadProgressUnsubscribe: (() => void) | null = null;

    const attachTileset = (tileset: CesiumNS.Cesium3DTileset): void => {
      if (tileset === attachedTileset) {
        return;
      }
      tileFailedUnsubscribe?.();
      tileFailedUnsubscribe = null;
      loadProgressUnsubscribe?.();
      loadProgressUnsubscribe = null;
      attachedTileset = tileset;
      pendingRequests = 0;
      tilesProcessing = 0;

      const tileFailedEvent = tileset.tileFailed as
        | {
            addEventListener?: (cb: () => void) => (() => void) | void;
            removeEventListener?: (cb: () => void) => void;
          }
        | undefined;
      if (tileFailedEvent && typeof tileFailedEvent.addEventListener === 'function') {
        const onTileFailed = (): void => {
          tilesDegraded = true;
        };
        const unsub = tileFailedEvent.addEventListener(onTileFailed);
        tileFailedUnsubscribe =
          typeof unsub === 'function'
            ? unsub
            : () => tileFailedEvent.removeEventListener?.(onTileFailed);
      }

      const loadProgressEvent = tileset.loadProgress as
        | {
            addEventListener?: (
              cb: (numberOfPendingRequests: number, numberOfTilesProcessing: number) => void
            ) => (() => void) | void;
            removeEventListener?: (
              cb: (numberOfPendingRequests: number, numberOfTilesProcessing: number) => void
            ) => void;
          }
        | undefined;
      if (loadProgressEvent && typeof loadProgressEvent.addEventListener === 'function') {
        const onLoadProgress = (
          numberOfPendingRequests: number,
          numberOfTilesProcessing: number
        ): void => {
          pendingRequests = numberOfPendingRequests;
          tilesProcessing = numberOfTilesProcessing;
        };
        const unsub = loadProgressEvent.addEventListener(onLoadProgress);
        loadProgressUnsubscribe =
          typeof unsub === 'function'
            ? unsub
            : () => loadProgressEvent.removeEventListener?.(onLoadProgress);
      }
    };

    try {
      while (true) {
        if (gl && typeof gl.isContextLost === 'function' && gl.isContextLost()) {
          throw new CaptureError('CAPTURE_FAILED', 'WebGL context lost during capture render.');
        }

        const currentTileset = this.deps.getTileset();
        if (!currentTileset && this.deps.isTilesetLoadError?.()) {
          this.deps.viewer.scene.render();
          return { tilesTimedOut: false, tilesDegraded: true };
        }

        if (currentTileset) {
          attachTileset(currentTileset);
        }

        await this.renderSinglePostRenderFrame();

        const postRenderTileset = this.deps.getTileset();
        if (postRenderTileset) {
          attachTileset(postRenderTileset);
          const isSettled =
            postRenderTileset.tilesLoaded === true &&
            pendingRequests === 0 &&
            tilesProcessing === 0;
          consecutiveSettledFrames = isSettled ? consecutiveSettledFrames + 1 : 0;
        } else {
          consecutiveSettledFrames = 0;
        }

        if (consecutiveSettledFrames >= REQUIRED_SETTLED_FRAMES) {
          break;
        }

        if (now() - startMs >= effectiveTimeoutMs) {
          tilesTimedOut = true;
          break;
        }

        await nextFrame();
      }
    } finally {
      const cleanupTileFailed = tileFailedUnsubscribe as (() => void) | null;
      cleanupTileFailed?.();
      const cleanupLoadProgress = loadProgressUnsubscribe as (() => void) | null;
      cleanupLoadProgress?.();
    }

    return { tilesTimedOut, tilesDegraded };
  }

  private renderSinglePostRenderFrame(): Promise<void> {
    const postRender = (
      this.deps.viewer.scene as unknown as {
        postRender?: {
          addEventListener?: (cb: () => void) => (() => void) | void;
          removeEventListener?: (cb: () => void) => void;
        };
      }
    ).postRender;

    if (!postRender || typeof postRender.addEventListener !== 'function') {
      this.deps.viewer.scene.render();
      return Promise.resolve();
    }

    const onPostRender = (): void => {};

    const unsub = postRender.addEventListener(onPostRender);
    try {
      this.deps.viewer.scene.render();
    } finally {
      if (typeof unsub === 'function') {
        unsub();
      } else if (typeof postRender.removeEventListener === 'function') {
        postRender.removeEventListener(onPostRender);
      }
    }

    return Promise.resolve();
  }

  private compositeAttributionOverlay(
    ctx2d: CanvasRenderingContext2D,
    widthPx: number,
    heightPx: number,
    attributionText: string
  ): void {
    if (typeof ctx2d.fillRect !== 'function' || typeof ctx2d.fillText !== 'function') {
      return;
    }

    const scale = Math.max(0.85, Math.min(2, widthPx / 1280));
    const marginX = Math.round(12 * scale);
    const marginY = Math.round(10 * scale);
    const barHeight = Math.round(24 * scale);
    const padX = Math.round(8 * scale);
    const gap = Math.round(8 * scale);
    const wordmarkFontSize = Math.round(14 * scale);
    const copyrightFontSize = Math.round(11 * scale);

    ctx2d.save?.();
    ctx2d.textBaseline = 'middle';

    const wordmarkText = 'Google Maps';
    ctx2d.font = `700 ${wordmarkFontSize}px "Segoe UI", system-ui, sans-serif`;
    const wordmarkWidth =
      typeof ctx2d.measureText === 'function'
        ? ctx2d.measureText(wordmarkText).width
        : wordmarkText.length * wordmarkFontSize * 0.6;

    ctx2d.font = `400 ${copyrightFontSize}px "Segoe UI", system-ui, sans-serif`;
    const maxCopyWidth = Math.max(
      40,
      widthPx - marginX * 2 - wordmarkWidth - gap - padX * 2
    );
    let displayText = attributionText;
    if (typeof ctx2d.measureText === 'function') {
      while (
        displayText.length > 1 &&
        ctx2d.measureText(displayText).width > maxCopyWidth
      ) {
        displayText = `${displayText.slice(0, -2)}\u2026`;
      }
    }
    const copyWidth =
      typeof ctx2d.measureText === 'function'
        ? Math.min(maxCopyWidth, ctx2d.measureText(displayText).width)
        : displayText.length * copyrightFontSize * 0.55;

    const totalBarWidth = Math.min(
      widthPx - marginX * 2,
      Math.round(wordmarkWidth + gap + copyWidth + padX * 2)
    );
    const barY = Math.max(0, heightPx - marginY - barHeight);
    const textCenterY = barY + barHeight / 2;

    ctx2d.fillStyle = 'rgba(0, 0, 0, 0.62)';
    ctx2d.fillRect(marginX, barY, totalBarWidth, barHeight);

    ctx2d.fillStyle = '#ffffff';
    ctx2d.font = `700 ${wordmarkFontSize}px "Segoe UI", system-ui, sans-serif`;
    ctx2d.fillText(wordmarkText, marginX + padX, textCenterY);

    ctx2d.fillStyle = 'rgba(255, 255, 255, 0.92)';
    ctx2d.font = `400 ${copyrightFontSize}px "Segoe UI", system-ui, sans-serif`;
    ctx2d.fillText(displayText, marginX + padX + wordmarkWidth + gap, textCenterY);

    ctx2d.restore?.();
  }

  private buildWarningMessage(tilesTimedOut: boolean, tilesDegraded: boolean): string | undefined {
    if (tilesTimedOut && tilesDegraded) {
      return '3D Tiles timed out and some tiles failed to load; saved best-effort capture.';
    }
    if (tilesTimedOut) {
      return '3D Tiles timed out before settling; saved best-effort capture.';
    }
    if (tilesDegraded) {
      return 'Some 3D Tiles failed to load; saved best-effort capture.';
    }
    return undefined;
  }

  private getWebGlContext(): WebGLRenderingContext | null {
    const canvas = this.deps.viewer.canvas;
    if (!canvas || typeof canvas.getContext !== 'function') {
      return null;
    }
    return (
      (canvas.getContext('webgl2') as WebGLRenderingContext | null) ??
      (canvas.getContext('webgl') as WebGLRenderingContext | null)
    );
  }

  private resolveMaxWebGlEdge(gl: WebGLRenderingContext | null): number {
    if (!gl || typeof gl.getParameter !== 'function') {
      return MAX_EXPORT_EDGE_PX;
    }

    const maxRenderbuffer = Number(gl.getParameter(gl.MAX_RENDERBUFFER_SIZE)) || MAX_EXPORT_EDGE_PX;
    const maxTexture = Number(gl.getParameter(gl.MAX_TEXTURE_SIZE)) || MAX_EXPORT_EDGE_PX;
    const maxViewportDims = gl.getParameter(gl.MAX_VIEWPORT_DIMS) as ArrayLike<number> | null;
    const maxViewportW = maxViewportDims && maxViewportDims.length >= 1 ? Number(maxViewportDims[0]) || MAX_EXPORT_EDGE_PX : MAX_EXPORT_EDGE_PX;
    const maxViewportH = maxViewportDims && maxViewportDims.length >= 2 ? Number(maxViewportDims[1]) || MAX_EXPORT_EDGE_PX : MAX_EXPORT_EDGE_PX;

    return Math.min(maxRenderbuffer, maxTexture, maxViewportW, maxViewportH, MAX_EXPORT_EDGE_PX);
  }
}
