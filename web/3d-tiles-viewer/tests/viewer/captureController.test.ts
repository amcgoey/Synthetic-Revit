import { describe, expect, it, vi } from 'vitest';
import { CaptureController, CaptureError } from '../../src/viewer/captureController';

function createFakeCaptureDeps(overrides?: {
  clientWidth?: number;
  clientHeight?: number;
  maxRenderbufferSize?: number;
  maxTextureSize?: number;
  maxViewportDims?: [number, number];
  isContextLost?: () => boolean;
  toDataUrl?: string;
  renderThrows?: boolean;
}) {
  const gl = {
    MAX_RENDERBUFFER_SIZE: 0x84e8,
    MAX_TEXTURE_SIZE: 0x0d33,
    MAX_VIEWPORT_DIMS: 0x0d3a,
    getParameter: vi.fn((param: number) => {
      if (param === 0x84e8) return overrides?.maxRenderbufferSize ?? 4096;
      if (param === 0x0d33) return overrides?.maxTextureSize ?? 4096;
      if (param === 0x0d3a) return overrides?.maxViewportDims ?? [4096, 4096];
      return 4096;
    }),
    isContextLost: overrides?.isContextLost ?? (() => false)
  };

  const webglCanvas = {
    getContext: vi.fn(() => gl)
  } as unknown as HTMLCanvasElement;

  const frustum = {
    fov: (70 * Math.PI) / 180,
    aspectRatio: 1200 / 800
  };

  const viewer = {
    canvas: webglCanvas,
    resolutionScale: 1.5,
    resize: vi.fn(),
    camera: {
      frustum
    },
    scene: {
      canvas: webglCanvas,
      render: vi.fn(() => {
        if (overrides?.renderThrows) {
          throw new Error('WebGL render failed');
        }
      })
    }
  };

  const container = {
    clientWidth: overrides?.clientWidth ?? 1200,
    clientHeight: overrides?.clientHeight ?? 800,
    style: {
      width: '100%',
      height: '100%'
    }
  } as unknown as HTMLElement;

  const captureOverlay = {
    style: { display: 'none' },
    textContent: ''
  } as unknown as HTMLElement;

  const cameraController = {
    setCaptureLocked: vi.fn(),
    restoreAfterCapture: vi.fn(),
    getCameraState: vi.fn(() => ({
      pose: {
        positionEnu: { east: 0, north: 0, up: 10 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 50.23,
      projection: 'threePoint' as const,
      verticalShiftRad: 0,
      orthoWidthMeters: 50
    }))
  };

  const toolController = {
    setCaptureLocked: vi.fn()
  };

  const setIpcLocked = vi.fn();

  const ctx2d = {
    drawImage: vi.fn()
  };

  const offscreenCanvas = {
    width: 0,
    height: 0,
    getContext: vi.fn(() => ctx2d),
    toDataURL: vi.fn(() => overrides?.toDataUrl ?? 'data:image/png;base64,iVBORw0KGgo=')
  } as unknown as HTMLCanvasElement;

  const controller = new CaptureController({
    viewer: viewer as never,
    container,
    captureOverlay,
    cameraController: cameraController as never,
    toolController: toolController as never,
    getAttributionText: () => 'Map data © Google',
    setIpcLocked,
    createOffscreenCanvas: (w, h) => {
      offscreenCanvas.width = w;
      offscreenCanvas.height = h;
      return offscreenCanvas;
    }
  });

  return {
    controller,
    viewer,
    container,
    captureOverlay,
    cameraController,
    toolController,
    setIpcLocked,
    offscreenCanvas,
    ctx2d,
    frustum
  };
}

describe('CaptureController', () => {
  it('rejects 0x0 viewports immediately with CAPTURE_FAILED', async () => {
    const { controller } = createFakeCaptureDeps({ clientWidth: 0, clientHeight: 0 });
    await expect(
      controller.capture({ widthPx: 1920, heightPx: 1080, useViewportSize: false, timeoutMs: 15000 })
    ).rejects.toThrowError(CaptureError);
  });

  it('rejects concurrent captures with CAPTURE_FAILED', async () => {
    const slowDeps = createFakeCaptureDeps();
    let concurrentCapturePromise: Promise<unknown> | null = null;
    slowDeps.ctx2d.drawImage.mockImplementation(() => {
      concurrentCapturePromise = slowDeps.controller.capture({
        widthPx: 1920,
        heightPx: 1080,
        useViewportSize: false,
        timeoutMs: 15000
      });
    });

    const result = await slowDeps.controller.capture({
      widthPx: 1920,
      heightPx: 1080,
      useViewportSize: false,
      timeoutMs: 15000
    });
    expect(result.widthPx).toBe(1920);
    expect(concurrentCapturePromise).not.toBeNull();
    await expect(concurrentCapturePromise!).rejects.toThrowError(CaptureError);
  });

  it('captures live viewport CSS pixels with resolutionScale pinned to 1.0 and restores state', async () => {
    const {
      controller,
      viewer,
      container,
      captureOverlay,
      cameraController,
      toolController,
      setIpcLocked
    } = createFakeCaptureDeps({ clientWidth: 1024, clientHeight: 768 });

    const result = await controller.capture({
      widthPx: 0,
      heightPx: 0,
      useViewportSize: true,
      timeoutMs: 15000
    });

    expect(result).toEqual({
      pngBase64: 'iVBORw0KGgo=',
      widthPx: 1024,
      heightPx: 768,
      tilesTimedOut: false,
      tilesDegraded: false,
      attributionText: 'Map data © Google'
    });

    expect(viewer.resolutionScale).toBe(1.5);
    expect(container.style.width).toBe('100%');
    expect(container.style.height).toBe('100%');
    expect(captureOverlay.style.display).toBe('none');
    expect(cameraController.setCaptureLocked).toHaveBeenNthCalledWith(1, true);
    expect(cameraController.setCaptureLocked).toHaveBeenNthCalledWith(2, false);
    expect(toolController.setCaptureLocked).toHaveBeenNthCalledWith(1, true);
    expect(toolController.setCaptureLocked).toHaveBeenNthCalledWith(2, false);
    expect(setIpcLocked).toHaveBeenNthCalledWith(1, true);
    expect(setIpcLocked).toHaveBeenNthCalledWith(2, false);
    expect(cameraController.restoreAfterCapture).toHaveBeenCalledTimes(1);
    expect(viewer.resize).toHaveBeenCalledTimes(2);
  });

  it('scales oversized targets proportionally to WebGL maxEdge', async () => {
    const { controller, offscreenCanvas } = createFakeCaptureDeps({
      maxRenderbufferSize: 2048,
      maxTextureSize: 4096,
      maxViewportDims: [4096, 4096]
    });

    const result = await controller.capture({
      widthPx: 3840,
      heightPx: 2160,
      useViewportSize: false,
      timeoutMs: 15000
    });

    expect(result.widthPx).toBe(2048);
    expect(result.heightPx).toBe(1152);
    expect(offscreenCanvas.width).toBe(2048);
    expect(offscreenCanvas.height).toBe(1152);
  });

  it('fails with CAPTURE_FAILED on WebGL context loss, empty data URL, or > 64 MB payload and restores locks', async () => {
    const lost = createFakeCaptureDeps({ isContextLost: () => true });
    await expect(
      lost.controller.capture({ widthPx: 1920, heightPx: 1080, useViewportSize: false, timeoutMs: 15000 })
    ).rejects.toThrowError(CaptureError);
    expect(lost.setIpcLocked).toHaveBeenLastCalledWith(false);
    expect(lost.captureOverlay.style.display).toBe('none');

    const empty = createFakeCaptureDeps({ toDataUrl: 'data:,' });
    await expect(
      empty.controller.capture({ widthPx: 1920, heightPx: 1080, useViewportSize: false, timeoutMs: 15000 })
    ).rejects.toThrowError(CaptureError);
    expect(empty.cameraController.setCaptureLocked).toHaveBeenLastCalledWith(false);

    const oversized = createFakeCaptureDeps({
      toDataUrl: 'data:image/png;base64,' + 'A'.repeat(64 * 1024 * 1024 + 1)
    });
    await expect(
      oversized.controller.capture({ widthPx: 1920, heightPx: 1080, useViewportSize: false, timeoutMs: 15000 })
    ).rejects.toThrowError(CaptureError);
    expect(oversized.viewer.resolutionScale).toBe(1.5);
  });
});
