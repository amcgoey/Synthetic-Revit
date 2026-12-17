import type * as CesiumNS from 'cesium';
import type { CaptureImagePayload, CaptureResultPayload } from '../contracts/ipc';
import type { EnuInputController } from '../camera/enuInputController';
import {
  computeThreePointCaptureFovRad,
  scaleTargetToMaxEdge
} from '../camera/captureFrustumMath';
import type { InteractionToolController } from './interactionToolController';

const DEG_TO_RAD = Math.PI / 180;
const PNG_DATA_URL_PREFIX = 'data:image/png;base64,';
const MAX_BASE64_LENGTH = 64 * 1024 * 1024;
const MAX_EXPORT_EDGE_PX = 4096;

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
  createOffscreenCanvas?: (width: number, height: number) => HTMLCanvasElement | null;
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
        | { fov?: number; aspectRatio?: number }
        | undefined;
      if (frustum && typeof frustum.fov === 'number') {
        const targetAspect = widthPx / heightPx;
        frustum.aspectRatio = targetAspect;
        frustum.fov = computeThreePointCaptureFovRad(
          cameraState.hfovDeg * DEG_TO_RAD,
          cameraState.vfovDeg * DEG_TO_RAD,
          targetAspect,
          viewportAspect
        );
      }

      this.deps.viewer.scene.render();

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

      return {
        pngBase64,
        widthPx,
        heightPx,
        tilesTimedOut: false,
        tilesDegraded: false,
        attributionText: this.deps.getAttributionText()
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
