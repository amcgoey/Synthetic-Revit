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

  it('configures 2-Point ShiftPerspectiveFrustum preserving verticalShiftRad and calls syncYOffset', async () => {
    const deps = createFakeCaptureDeps({ clientWidth: 1600, clientHeight: 900 });
    const shiftFrustum = {
      fov: (70 * Math.PI) / 180,
      aspectRatio: 16 / 9,
      verticalShiftRad: 0.22,
      syncYOffset: vi.fn()
    };
    deps.viewer.camera.frustum = shiftFrustum as never;
    deps.cameraController.getCameraState.mockReturnValue({
      pose: {
        positionEnu: { east: 0, north: 0, up: 10 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 42.98,
      projection: 'twoPoint' as never,
      verticalShiftRad: 0.22,
      orthoWidthMeters: 50
    });

    let capturedFov = 0;
    let capturedAspect = 0;
    let capturedShift = 0;
    deps.viewer.scene.render.mockImplementation(() => {
      capturedFov = shiftFrustum.fov;
      capturedAspect = shiftFrustum.aspectRatio;
      capturedShift = shiftFrustum.verticalShiftRad;
    });

    const result = await deps.controller.capture({
      widthPx: 900,
      heightPx: 1600,
      useViewportSize: false,
      timeoutMs: 15000
    });

    expect(result.widthPx).toBe(900);
    expect(result.heightPx).toBe(1600);
    expect(capturedAspect).toBeCloseTo(9 / 16, 6);
    expect(capturedFov * (180 / Math.PI)).toBeCloseTo(42.98, 2);
    expect(capturedShift).toBeCloseTo(0.22, 6);
    expect(shiftFrustum.syncYOffset).toHaveBeenCalled();
    expect(deps.cameraController.restoreAfterCapture).toHaveBeenCalledTimes(1);
  });

  it('configures OrthographicFrustum width proportionally for portrait targets and preserves it for wider targets', async () => {
    const deps = createFakeCaptureDeps({ clientWidth: 1600, clientHeight: 900 });
    const orthoFrustum = {
      width: 120,
      aspectRatio: 16 / 9
    };
    deps.viewer.camera.frustum = orthoFrustum as never;
    deps.cameraController.getCameraState.mockReturnValue({
      pose: {
        positionEnu: { east: 0, north: 0, up: 10 },
        forwardEnu: { east: 0, north: 1, up: 0 },
        upEnu: { east: 0, north: 0, up: 1 }
      },
      hfovDeg: 70,
      vfovDeg: 42.98,
      projection: 'orthographic' as never,
      verticalShiftRad: 0,
      orthoWidthMeters: 120
    });

    let capturedWidth = 0;
    let capturedAspect = 0;
    deps.viewer.scene.render.mockImplementation(() => {
      capturedWidth = orthoFrustum.width;
      capturedAspect = orthoFrustum.aspectRatio;
    });

    await deps.controller.capture({
      widthPx: 900,
      heightPx: 1600,
      useViewportSize: false,
      timeoutMs: 15000
    });

    expect(capturedAspect).toBeCloseTo(9 / 16, 6);
    expect(capturedWidth).toBeCloseTo(120 * ((9 / 16) / (16 / 9)), 6);

    // Wider target (21:9 >= 16:9): preserves orthoWidthMeters = 120
    await deps.controller.capture({
      widthPx: 2100,
      heightPx: 900,
      useViewportSize: false,
      timeoutMs: 15000
    });
    expect(capturedAspect).toBeCloseTo(21 / 9, 6);
    expect(capturedWidth).toBeCloseTo(120, 6);
  });

  it('waits dynamically for null tileset to attach and settles after 10 consecutive post-render frames', async () => {
    const deps = createFakeCaptureDeps();
    const loadProgressListeners = new Set<(pending: number, processing: number) => void>();
    let tileset: {
      tilesLoaded: boolean;
      loadProgress: {
        addEventListener: (cb: (pending: number, processing: number) => void) => () => void;
      };
      tileFailed: { addEventListener: (cb: () => void) => () => void };
    } | null = null;

    const postRenderListeners = new Set<() => void>();
    (deps.viewer.scene as unknown as Record<string, unknown>).postRender = {
      addEventListener: (cb: () => void) => {
        postRenderListeners.add(cb);
        return () => postRenderListeners.delete(cb);
      }
    };

    let renderCount = 0;
    deps.viewer.scene.render.mockImplementation(() => {
      renderCount += 1;
      if (renderCount === 3) {
        tileset = {
          tilesLoaded: false,
          loadProgress: {
            addEventListener: (cb) => {
              loadProgressListeners.add(cb);
              return () => loadProgressListeners.delete(cb);
            }
          },
          tileFailed: { addEventListener: () => () => {} }
        };
      } else if (renderCount === 4 && tileset) {
        tileset.tilesLoaded = true;
        for (const cb of [...loadProgressListeners]) {
          cb(2, 1);
        }
      } else if (renderCount === 5 && tileset) {
        tileset.tilesLoaded = true;
        for (const cb of [...loadProgressListeners]) {
          cb(0, 0);
        }
      }
      for (const cb of [...postRenderListeners]) {
        cb();
      }
    });

    const controller = new CaptureController({
      viewer: deps.viewer as never,
      container: deps.container,
      captureOverlay: deps.captureOverlay,
      cameraController: deps.cameraController as never,
      toolController: deps.toolController as never,
      getAttributionText: () => 'Map data © Google',
      setIpcLocked: deps.setIpcLocked,
      getTileset: () => tileset as never,
      isTilesetLoadError: () => false,
      nextFrame: () => Promise.resolve(),
      createOffscreenCanvas: (w, h) => {
        deps.offscreenCanvas.width = w;
        deps.offscreenCanvas.height = h;
        return deps.offscreenCanvas;
      }
    });

    const result = await controller.capture({
      widthPx: 1200,
      heightPx: 800,
      useViewportSize: false,
      timeoutMs: 15000
    });

    // Frames 1-4 not settled; frames 5-14 are 10 consecutive settled frames.
    expect(renderCount).toBe(14);
    expect(loadProgressListeners.size).toBe(0);
    expect(result.tilesTimedOut).toBe(false);
    expect(result.tilesDegraded).toBe(false);
  });

  it('resets loadProgress counts and unsubscribes cleanly when the tileset swaps mid-settle', async () => {
    const deps = createFakeCaptureDeps();
    const firstLoadProgressListeners = new Set<(pending: number, processing: number) => void>();
    const firstTileFailedListeners = new Set<() => void>();
    const secondLoadProgressListeners = new Set<(pending: number, processing: number) => void>();
    const secondTileFailedListeners = new Set<() => void>();

    const firstTileset = {
      tilesLoaded: true,
      loadProgress: {
        addEventListener: (cb: (pending: number, processing: number) => void) => {
          firstLoadProgressListeners.add(cb);
          return () => firstLoadProgressListeners.delete(cb);
        }
      },
      tileFailed: {
        addEventListener: (cb: () => void) => {
          firstTileFailedListeners.add(cb);
          return () => firstTileFailedListeners.delete(cb);
        }
      }
    };

    const secondTileset = {
      tilesLoaded: true,
      loadProgress: {
        addEventListener: (cb: (pending: number, processing: number) => void) => {
          secondLoadProgressListeners.add(cb);
          return () => secondLoadProgressListeners.delete(cb);
        }
      },
      tileFailed: {
        addEventListener: (cb: () => void) => {
          secondTileFailedListeners.add(cb);
          return () => secondTileFailedListeners.delete(cb);
        }
      }
    };

    let activeTileset = firstTileset;
    let renderCount = 0;
    deps.viewer.scene.render.mockImplementation(() => {
      renderCount += 1;
      if (renderCount === 1) {
        for (const cb of [...firstLoadProgressListeners]) {
          cb(3, 1);
        }
      } else if (renderCount === 2) {
        activeTileset = secondTileset;
      }
    });

    const controller = new CaptureController({
      viewer: deps.viewer as never,
      container: deps.container,
      captureOverlay: deps.captureOverlay,
      cameraController: deps.cameraController as never,
      toolController: deps.toolController as never,
      getAttributionText: () => 'Map data © Google',
      setIpcLocked: deps.setIpcLocked,
      getTileset: () => activeTileset as never,
      isTilesetLoadError: () => false,
      nextFrame: () => Promise.resolve(),
      createOffscreenCanvas: (w, h) => {
        deps.offscreenCanvas.width = w;
        deps.offscreenCanvas.height = h;
        return deps.offscreenCanvas;
      }
    });

    const result = await controller.capture({
      widthPx: 1200,
      heightPx: 800,
      useViewportSize: false,
      timeoutMs: 15000
    });

    // Frame 1 had pending requests on firstTileset; frame 2 swapped to secondTileset (resetting pending/processing to 0,0) and settled on frames 2-11.
    expect(renderCount).toBe(11);
    expect(firstLoadProgressListeners.size).toBe(0);
    expect(firstTileFailedListeners.size).toBe(0);
    expect(secondLoadProgressListeners.size).toBe(0);
    expect(secondTileFailedListeners.size).toBe(0);
    expect(result.tilesTimedOut).toBe(false);
    expect(result.tilesDegraded).toBe(false);
  });

  it('short-circuits immediately as degraded only on permanent tileset load error', async () => {
    const deps = createFakeCaptureDeps();
    let renderCount = 0;
    deps.viewer.scene.render.mockImplementation(() => {
      renderCount += 1;
    });

    const controller = new CaptureController({
      viewer: deps.viewer as never,
      container: deps.container,
      captureOverlay: deps.captureOverlay,
      cameraController: deps.cameraController as never,
      toolController: deps.toolController as never,
      getAttributionText: () => 'Map data © Google',
      setIpcLocked: deps.setIpcLocked,
      getTileset: () => null,
      isTilesetLoadError: () => true,
      nextFrame: () => Promise.resolve(),
      createOffscreenCanvas: (w, h) => {
        deps.offscreenCanvas.width = w;
        deps.offscreenCanvas.height = h;
        return deps.offscreenCanvas;
      }
    });

    const result = await controller.capture({
      widthPx: 1200,
      heightPx: 800,
      useViewportSize: false,
      timeoutMs: 15000
    });

    expect(renderCount).toBe(1);
    expect(result.tilesDegraded).toBe(true);
    expect(result.tilesTimedOut).toBe(false);
  });

  it('stops cleanly at timeoutMs with tilesTimedOut = true and saves best-effort PNG', async () => {
    const deps = createFakeCaptureDeps();
    const loadProgressListeners = new Set<(pending: number, processing: number) => void>();
    const tileset = {
      tilesLoaded: true,
      loadProgress: {
        addEventListener: (cb: (pending: number, processing: number) => void) => {
          loadProgressListeners.add(cb);
          return () => loadProgressListeners.delete(cb);
        }
      },
      tileFailed: { addEventListener: () => () => {} }
    };

    deps.viewer.scene.render.mockImplementation(() => {
      for (const cb of [...loadProgressListeners]) {
        cb(4, 2);
      }
    });

    let fakeNow = 1000;
    const controller = new CaptureController({
      viewer: deps.viewer as never,
      container: deps.container,
      captureOverlay: deps.captureOverlay,
      cameraController: deps.cameraController as never,
      toolController: deps.toolController as never,
      getAttributionText: () => 'Map data © Google',
      setIpcLocked: deps.setIpcLocked,
      getTileset: () => tileset as never,
      isTilesetLoadError: () => false,
      now: () => fakeNow,
      nextFrame: () => {
        fakeNow += 50;
        return Promise.resolve();
      },
      createOffscreenCanvas: (w, h) => {
        deps.offscreenCanvas.width = w;
        deps.offscreenCanvas.height = h;
        return deps.offscreenCanvas;
      }
    });

    const result = await controller.capture({
      widthPx: 1200,
      heightPx: 800,
      useViewportSize: false,
      timeoutMs: 150
    });

    expect(result.tilesTimedOut).toBe(true);
    expect(result.tilesDegraded).toBe(false);
    expect(loadProgressListeners.size).toBe(0);
    expect(result.pngBase64).toBe('iVBORw0KGgo=');
  });

  it('tracks per-capture tileFailed degradation without poisoning subsequent exports', async () => {
    const deps = createFakeCaptureDeps();
    const tileFailedListeners = new Set<() => void>();
    const tileset = {
      tilesLoaded: true,
      loadProgress: { addEventListener: () => () => {} },
      tileFailed: {
        addEventListener: (cb: () => void) => {
          tileFailedListeners.add(cb);
          return () => tileFailedListeners.delete(cb);
        }
      }
    };

    let failOnFirstCapture = true;
    deps.viewer.scene.render.mockImplementation(() => {
      if (failOnFirstCapture) {
        failOnFirstCapture = false;
        for (const cb of [...tileFailedListeners]) {
          cb();
        }
      }
    });

    const controller = new CaptureController({
      viewer: deps.viewer as never,
      container: deps.container,
      captureOverlay: deps.captureOverlay,
      cameraController: deps.cameraController as never,
      toolController: deps.toolController as never,
      getAttributionText: () => 'Map data © Google',
      setIpcLocked: deps.setIpcLocked,
      getTileset: () => tileset as never,
      isTilesetLoadError: () => false,
      nextFrame: () => Promise.resolve(),
      createOffscreenCanvas: (w, h) => {
        deps.offscreenCanvas.width = w;
        deps.offscreenCanvas.height = h;
        return deps.offscreenCanvas;
      }
    });

    const first = await controller.capture({
      widthPx: 1200,
      heightPx: 800,
      useViewportSize: false,
      timeoutMs: 15000
    });
    expect(first.tilesDegraded).toBe(true);
    expect(first.tilesTimedOut).toBe(false);
    expect(tileFailedListeners.size).toBe(0);

    const second = await controller.capture({
      widthPx: 1200,
      heightPx: 800,
      useViewportSize: false,
      timeoutMs: 15000
    });
    expect(second.tilesDegraded).toBe(false);
    expect(second.tilesTimedOut).toBe(false);
  });

  it('composites Google Maps wordmark and dark copyright bar in the bottom-left corner of exported PNGs', async () => {
    const deps = createFakeCaptureDeps({ clientWidth: 1920, clientHeight: 1080 });
    const fillRect = vi.fn();
    const fillText = vi.fn();
    const save = vi.fn();
    const restore = vi.fn();
    const measureText = vi.fn((text: string) => ({ width: text.length * 7 }));

    const richCtx2d = {
      drawImage: deps.ctx2d.drawImage,
      fillRect,
      fillText,
      save,
      restore,
      measureText,
      fillStyle: '',
      font: '',
      textBaseline: '',
      shadowColor: '',
      shadowBlur: 0,
      shadowOffsetY: 0
    };
    (deps.offscreenCanvas.getContext as ReturnType<typeof vi.fn>).mockReturnValue(richCtx2d);

    const controller = new CaptureController({
      viewer: deps.viewer as never,
      container: deps.container,
      captureOverlay: deps.captureOverlay,
      cameraController: deps.cameraController as never,
      toolController: deps.toolController as never,
      getAttributionText: () => '© Google • Airbus',
      setIpcLocked: deps.setIpcLocked,
      createOffscreenCanvas: (w, h) => {
        deps.offscreenCanvas.width = w;
        deps.offscreenCanvas.height = h;
        return deps.offscreenCanvas;
      }
    });

    const result = await controller.capture({
      widthPx: 1920,
      heightPx: 1080,
      useViewportSize: false,
      timeoutMs: 15000
    });

    expect(result.attributionText).toBe('© Google • Airbus');
    expect(fillRect).toHaveBeenCalled();
    const rectCall = fillRect.mock.calls[0];
    // Bottom-left corner: x near left edge, y near bottom edge (1080)
    expect(rectCall[0]).toBeLessThan(100);
    expect(rectCall[1]).toBeGreaterThan(950);

    const drawnTexts = fillText.mock.calls.map((c) => c[0]);
    expect(drawnTexts).toContain('Google Maps');
    expect(drawnTexts.some((t) => typeof t === 'string' && t.includes('© Google • Airbus'))).toBe(
      true
    );
  });
});
