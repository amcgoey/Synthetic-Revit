import {
  createViewerMessage,
  parseHostMessage,
  type CameraChangedPayload,
  type CameraStatePayload,
  type CaptureResultPayload,
  type EnuPoint2D,
  type HostMessage,
  type InteractionMode,
  type LogLevel,
  type TilesStatusValue,
  type ViewerMessage
} from '../contracts/ipc';

export interface HostTransport {
  postMessage(message: ViewerMessage): void;
  subscribe(listener: (raw: unknown) => void): () => void;
}

interface ChromeWebView {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
  removeEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
}

declare global {
  interface Window {
    chrome?: {
      webview?: ChromeWebView;
    };
  }
}

export function createBrowserHostTransport(): HostTransport {
  const webview = typeof window !== 'undefined' ? window.chrome?.webview : undefined;
  if (webview) {
    return {
      postMessage(message: ViewerMessage) {
        webview.postMessage(message);
      },
      subscribe(listener: (raw: unknown) => void) {
        const handler = (event: { data: unknown }) => listener(event.data);
        webview.addEventListener('message', handler);
        return () => webview.removeEventListener('message', handler);
      }
    };
  }

  return {
    postMessage(message: ViewerMessage) {
      if (typeof window !== 'undefined') {
        const target = window.parent !== window ? window.parent : window;
        target.postMessage(message, '*');
      }
    },
    subscribe(listener: (raw: unknown) => void) {
      if (typeof window === 'undefined') {
        return () => undefined;
      }
      const handler = (event: MessageEvent) => {
        // Ignore viewer's own outbound messages echoed on same window
        const data = event.data as Record<string, unknown> | null;
        if (
          data &&
          typeof data === 'object' &&
          (data.type === 'ready' ||
            data.type === 'initialized' ||
            data.type === 'tilesStatus' ||
            data.type === 'interactionModeChanged' ||
            data.type === 'modelMoved' ||
            data.type === 'streetGradePicked' ||
            data.type === 'lotBoundaryDrawn' ||
            data.type === 'cameraState' ||
            data.type === 'cameraChanged' ||
            data.type === 'captureResult' ||
            data.type === 'error' ||
            data.type === 'log')
        ) {
          return;
        }
        listener(event.data);
      };
      window.addEventListener('message', handler);
      return () => window.removeEventListener('message', handler);
    }
  };
}

export class HostBridge {
  private readonly transport: HostTransport;
  private readonly handlers = new Set<(message: HostMessage) => void>();
  private readonly unsubscribeTransport: () => void;

  public constructor(transport: HostTransport = createBrowserHostTransport()) {
    this.transport = transport;
    this.unsubscribeTransport = this.transport.subscribe((raw) => {
      const parsed = parseHostMessage(raw);
      if (!parsed) {
        this.sendError('INVALID_MESSAGE', 'Received malformed or unsupported host IPC message.');
        return;
      }
      for (const handler of this.handlers) {
        handler(parsed);
      }
    });
  }

  public onMessage(handler: (message: HostMessage) => void): () => void {
    this.handlers.add(handler);
    return () => {
      this.handlers.delete(handler);
    };
  }

  public sendReady(requestId?: string): void {
    this.transport.postMessage(createViewerMessage('ready', {}, requestId));
  }

  public sendInitialized(cesiumVersion: string, requestId?: string): void {
    this.transport.postMessage(createViewerMessage('initialized', { cesiumVersion }, requestId));
  }

  public sendTilesStatus(status: TilesStatusValue, message?: string, requestId?: string): void {
    const payload = message !== undefined ? { status, message } : { status };
    this.transport.postMessage(createViewerMessage('tilesStatus', payload, requestId));
  }

  public sendError(code: string, message: string, requestId?: string): void {
    this.transport.postMessage(createViewerMessage('error', { code, message }, requestId));
  }

  public sendLog(level: LogLevel, message: string, requestId?: string): void {
    this.transport.postMessage(createViewerMessage('log', { level, message }, requestId));
  }

  public sendInteractionModeChanged(mode: InteractionMode, requestId?: string): void {
    this.transport.postMessage(createViewerMessage('interactionModeChanged', { mode }, requestId));
  }

  public sendModelMoved(
    deltaEastMeters: number,
    deltaNorthMeters: number,
    final: boolean,
    requestId?: string
  ): void {
    this.transport.postMessage(
      createViewerMessage('modelMoved', { deltaEastMeters, deltaNorthMeters, final }, requestId)
    );
  }

  public sendStreetGradePicked(wgs84EllipsoidHeightMeters: number, requestId?: string): void {
    this.transport.postMessage(
      createViewerMessage('streetGradePicked', { wgs84EllipsoidHeightMeters }, requestId)
    );
  }

  public sendLotBoundaryDrawn(verticesEnu: EnuPoint2D[], requestId?: string): void {
    this.transport.postMessage(
      createViewerMessage('lotBoundaryDrawn', { verticesEnu }, requestId)
    );
  }

  public sendCameraChanged(payload: CameraChangedPayload, requestId?: string): void {
    this.transport.postMessage(createViewerMessage('cameraChanged', payload, requestId));
  }

  public sendCameraState(payload: CameraStatePayload, requestId: string): void {
    this.transport.postMessage(createViewerMessage('cameraState', payload, requestId));
  }

  public sendCaptureResult(payload: CaptureResultPayload, requestId: string): void {
    this.transport.postMessage(createViewerMessage('captureResult', payload, requestId));
  }

  public dispose(): void {
    this.unsubscribeTransport();
    this.handlers.clear();
  }
}
