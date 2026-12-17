export const IPC_SCHEMA_VERSION = 1 as const;
export const MIN_EXPORT_WIDTH_PX = 320;
export const MIN_EXPORT_HEIGHT_PX = 240;
export const MAX_EXPORT_EDGE_PX = 4096;

export interface GeoOrigin {
  latDeg: number;
  lonDeg: number;
  ellipsoidHeightMeters: number;
}

export interface EnuOffsetMeters {
  east: number;
  north: number;
  up: number;
}

export interface ModelPlacement {
  origin: GeoOrigin;
  internalToEnuYawRad: number;
  originOffsetEnuMeters: EnuOffsetMeters;
}

export interface InitPayload {
  apiKey: string;
  cacheBytes: number;
  cacheOverflowBytes: number;
}

export interface LoadModelPayload {
  revision: number;
  modelUrl: string;
  placement: ModelPlacement;
}

export interface EnuPoint2D {
  east: number;
  north: number;
}

export interface LotBoundaryPolygonPayload {
  id: string;
  name: string;
  enabled: boolean;
  verticesEnu: EnuPoint2D[];
}

export interface SetLotBoundariesPayload {
  enabled: boolean;
  polygons: LotBoundaryPolygonPayload[];
}

export interface UpdatePlacementPayload {
  placement: ModelPlacement;
  flyTo?: boolean;
  lotBoundaries?: SetLotBoundariesPayload;
}

export type EmptyPayload = Record<string, never>;
export type InteractionMode = 'navigate' | 'moveModel' | 'pickStreetGrade' | 'drawLotBoundary';

export interface SetInteractionModePayload {
  mode: InteractionMode;
}

export type CameraFovMode = 'hfov' | 'vfov';
export type CameraProjectionMode = 'threePoint' | 'twoPoint' | 'orthographic';

export interface CameraPoseEnuPayload {
  positionEnu: EnuOffsetMeters;
  forwardEnu: EnuOffsetMeters;
  upEnu: EnuOffsetMeters;
}

export interface SetCameraPayload {
  pose: CameraPoseEnuPayload;
  hfovDeg: number;
  vfovDeg: number;
  fovMode: CameraFovMode;
  projection: CameraProjectionMode;
  verticalShiftRad: number;
  orthoWidthMeters: number;
  preservePosition?: boolean;
  isProjectionOverride?: boolean;
}

export interface SetSunPayload {
  isoUtc: string;
  sourceLabel: string;
  isOverride: boolean;
}

export type SafeFramePreset = 'viewport' | 'fullHd' | 'ultraHd' | 'custom';

export interface SetSafeFramePayload {
  enabled: boolean;
  targetWidthPx: number;
  targetHeightPx: number;
  preset: SafeFramePreset;
}

export interface CaptureImagePayload {
  widthPx: number;
  heightPx: number;
  useViewportSize: boolean;
  timeoutMs: number;
}

export interface CaptureResultPayload {
  pngBase64: string;
  widthPx: number;
  heightPx: number;
  tilesTimedOut: boolean;
  tilesDegraded: boolean;
  attributionText: string;
  warningMessage?: string;
}

export interface CameraChangedPayload {
  pose: CameraPoseEnuPayload;
  verticalShiftRad: number;
  orthoWidthMeters: number;
}

export interface CameraStatePayload {
  pose: CameraPoseEnuPayload;
  hfovDeg: number;
  vfovDeg: number;
  projection: CameraProjectionMode;
  verticalShiftRad: number;
  orthoWidthMeters: number;
}

export interface HostMessagePayloads {
  init: InitPayload;
  loadModel: LoadModelPayload;
  updatePlacement: UpdatePlacementPayload;
  flyToModel: EmptyPayload;
  setPlanView: EmptyPayload;
  resetNorth: EmptyPayload;
  setInteractionMode: SetInteractionModePayload;
  setLotBoundaries: SetLotBoundariesPayload;
  setCamera: SetCameraPayload;
  requestCameraState: EmptyPayload;
  setSun: SetSunPayload;
  setSafeFrame: SetSafeFramePayload;
  captureImage: CaptureImagePayload;
}

export type HostMessageType = keyof HostMessagePayloads;

export type HostMessage = {
  [K in HostMessageType]: {
    schemaVersion: typeof IPC_SCHEMA_VERSION;
    type: K;
    requestId?: string;
    payload: HostMessagePayloads[K];
  };
}[HostMessageType];

export type TilesStatusValue = 'loading' | 'loaded' | 'error';
export type LogLevel = 'info' | 'warn' | 'error';

export interface ViewerMessagePayloads {
  ready: EmptyPayload;
  initialized: { cesiumVersion: string };
  tilesStatus: { status: TilesStatusValue; message?: string };
  interactionModeChanged: { mode: InteractionMode };
  modelMoved: { deltaEastMeters: number; deltaNorthMeters: number; final: boolean };
  streetGradePicked: { wgs84EllipsoidHeightMeters: number };
  lotBoundaryDrawn: { verticesEnu: EnuPoint2D[] };
  cameraState: CameraStatePayload;
  cameraChanged: CameraChangedPayload;
  captureResult: CaptureResultPayload;
  error: { code: string; message: string };
  log: { level: LogLevel; message: string };
}

export type ViewerMessageType = keyof ViewerMessagePayloads;

export type ViewerMessage = {
  [K in ViewerMessageType]: {
    schemaVersion: typeof IPC_SCHEMA_VERSION;
    type: K;
    requestId?: string;
    payload: ViewerMessagePayloads[K];
  };
}[ViewerMessageType];

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isFiniteNumber(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value);
}

function isInteractionMode(value: unknown): value is InteractionMode {
  return (
    value === 'navigate' ||
    value === 'moveModel' ||
    value === 'pickStreetGrade' ||
    value === 'drawLotBoundary'
  );
}

function isCameraFovMode(value: unknown): value is CameraFovMode {
  return value === 'hfov' || value === 'vfov';
}

function isCameraProjectionMode(value: unknown): value is CameraProjectionMode {
  return value === 'threePoint' || value === 'twoPoint' || value === 'orthographic';
}

function isCameraPoseEnuPayload(value: unknown): value is CameraPoseEnuPayload {
  if (!isRecord(value)) return false;
  return (
    isEnuOffset(value.positionEnu) &&
    isEnuOffset(value.forwardEnu) &&
    isEnuOffset(value.upEnu)
  );
}

function isEnuPoint2D(value: unknown): value is EnuPoint2D {
  if (!isRecord(value)) return false;
  return isFiniteNumber(value.east) && isFiniteNumber(value.north);
}

function isLotBoundaryPolygon(value: unknown): value is LotBoundaryPolygonPayload {
  if (!isRecord(value)) return false;
  return (
    typeof value.id === 'string' &&
    value.id.length > 0 &&
    typeof value.name === 'string' &&
    typeof value.enabled === 'boolean' &&
    Array.isArray(value.verticesEnu) &&
    value.verticesEnu.length >= 3 &&
    value.verticesEnu.every(isEnuPoint2D)
  );
}

function isLotBoundariesPayload(value: unknown): value is SetLotBoundariesPayload {
  if (!isRecord(value)) return false;
  return (
    typeof value.enabled === 'boolean' &&
    Array.isArray(value.polygons) &&
    value.polygons.every(isLotBoundaryPolygon)
  );
}

function isEmptyRecord(value: unknown): value is EmptyPayload {
  return isRecord(value) && Object.keys(value).length === 0;
}

function isGeoOrigin(value: unknown): value is GeoOrigin {
  if (!isRecord(value)) return false;
  return (
    isFiniteNumber(value.latDeg) &&
    value.latDeg >= -90 &&
    value.latDeg <= 90 &&
    isFiniteNumber(value.lonDeg) &&
    value.lonDeg >= -180 &&
    value.lonDeg <= 180 &&
    isFiniteNumber(value.ellipsoidHeightMeters)
  );
}

function isEnuOffset(value: unknown): value is EnuOffsetMeters {
  if (!isRecord(value)) return false;
  return (
    isFiniteNumber(value.east) &&
    isFiniteNumber(value.north) &&
    isFiniteNumber(value.up)
  );
}

function isPlacement(value: unknown): value is ModelPlacement {
  if (!isRecord(value)) return false;
  return (
    isGeoOrigin(value.origin) &&
    isFiniteNumber(value.internalToEnuYawRad) &&
    isEnuOffset(value.originOffsetEnuMeters)
  );
}

export function createViewerMessage<K extends ViewerMessageType>(
  type: K,
  payload: ViewerMessagePayloads[K],
  requestId?: string
): Extract<ViewerMessage, { type: K }> {
  const base = {
    schemaVersion: IPC_SCHEMA_VERSION,
    type,
    payload
  } as Extract<ViewerMessage, { type: K }>;

  if (typeof requestId === 'string' && requestId.length > 0) {
    base.requestId = requestId;
  }

  return base;
}

export function parseHostMessage(raw: unknown): HostMessage | null {
  let candidate: unknown = raw;
  if (typeof raw === 'string') {
    try {
      candidate = JSON.parse(raw);
    } catch {
      return null;
    }
  }

  if (!isRecord(candidate)) return null;
  if (candidate.schemaVersion !== IPC_SCHEMA_VERSION) return null;
  if (typeof candidate.type !== 'string') return null;
  if (candidate.requestId !== undefined && (typeof candidate.requestId !== 'string' || candidate.requestId.length === 0)) {
    return null;
  }

  const requestId = candidate.requestId;
  const payload = candidate.payload;

  switch (candidate.type) {
    case 'init': {
      if (!isRecord(payload)) return null;
      if (
        typeof payload.apiKey !== 'string' ||
        payload.apiKey.length === 0 ||
        !Number.isInteger(payload.cacheBytes) ||
        (payload.cacheBytes as number) <= 0 ||
        !Number.isInteger(payload.cacheOverflowBytes) ||
        (payload.cacheOverflowBytes as number) <= 0
      ) {
        return null;
      }
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'init',
        ...(requestId ? { requestId } : {}),
        payload: {
          apiKey: payload.apiKey,
          cacheBytes: payload.cacheBytes as number,
          cacheOverflowBytes: payload.cacheOverflowBytes as number
        }
      };
    }
    case 'loadModel': {
      if (!isRecord(payload)) return null;
      if (
        !Number.isInteger(payload.revision) ||
        (payload.revision as number) < 1 ||
        typeof payload.modelUrl !== 'string' ||
        payload.modelUrl.length === 0 ||
        !isPlacement(payload.placement)
      ) {
        return null;
      }
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'loadModel',
        ...(requestId ? { requestId } : {}),
        payload: {
          revision: payload.revision as number,
          modelUrl: payload.modelUrl,
          placement: payload.placement
        }
      };
    }
    case 'updatePlacement': {
      if (!isRecord(payload)) return null;
      if (!isPlacement(payload.placement)) return null;
      if (payload.flyTo !== undefined && typeof payload.flyTo !== 'boolean') return null;
      if (payload.lotBoundaries !== undefined && !isLotBoundariesPayload(payload.lotBoundaries)) return null;
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'updatePlacement',
        ...(requestId ? { requestId } : {}),
        payload: {
          placement: payload.placement,
          ...(payload.flyTo !== undefined ? { flyTo: payload.flyTo } : {}),
          ...(payload.lotBoundaries !== undefined ? { lotBoundaries: payload.lotBoundaries } : {})
        }
      };
    }
    case 'flyToModel':
    case 'setPlanView':
    case 'resetNorth': {
      if (!isEmptyRecord(payload)) return null;
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: candidate.type,
        ...(requestId ? { requestId } : {}),
        payload: {}
      };
    }
    case 'requestCameraState': {
      if (!requestId || !isEmptyRecord(payload)) return null;
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'requestCameraState',
        requestId,
        payload: {}
      };
    }
    case 'setInteractionMode': {
      if (!isRecord(payload) || !isInteractionMode(payload.mode)) return null;
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'setInteractionMode',
        ...(requestId ? { requestId } : {}),
        payload: {
          mode: payload.mode
        }
      };
    }
    case 'setLotBoundaries': {
      if (!isLotBoundariesPayload(payload)) return null;
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'setLotBoundaries',
        ...(requestId ? { requestId } : {}),
        payload
      };
    }
    case 'setCamera': {
      if (!isRecord(payload)) return null;
      if (
        !isCameraPoseEnuPayload(payload.pose) ||
        !isFiniteNumber(payload.hfovDeg) ||
        payload.hfovDeg <= 0 ||
        payload.hfovDeg >= 180 ||
        !isFiniteNumber(payload.vfovDeg) ||
        payload.vfovDeg <= 0 ||
        payload.vfovDeg >= 180 ||
        !isCameraFovMode(payload.fovMode) ||
        !isCameraProjectionMode(payload.projection) ||
        !isFiniteNumber(payload.verticalShiftRad) ||
        !isFiniteNumber(payload.orthoWidthMeters) ||
        payload.orthoWidthMeters <= 0 ||
        (payload.preservePosition !== undefined && typeof payload.preservePosition !== 'boolean') ||
        (payload.isProjectionOverride !== undefined && typeof payload.isProjectionOverride !== 'boolean')
      ) {
        return null;
      }
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'setCamera',
        ...(requestId ? { requestId } : {}),
        payload: {
          pose: payload.pose,
          hfovDeg: payload.hfovDeg,
          vfovDeg: payload.vfovDeg,
          fovMode: payload.fovMode,
          projection: payload.projection,
          verticalShiftRad: payload.verticalShiftRad,
          orthoWidthMeters: payload.orthoWidthMeters,
          ...(payload.preservePosition !== undefined ? { preservePosition: payload.preservePosition } : {}),
          ...(payload.isProjectionOverride !== undefined
            ? { isProjectionOverride: payload.isProjectionOverride }
            : {})
        }
      };
    }
    case 'setSun': {
      if (!isRecord(payload)) return null;
      if (
        typeof payload.isoUtc !== 'string' ||
        payload.isoUtc.trim().length === 0 ||
        Number.isNaN(Date.parse(payload.isoUtc)) ||
        typeof payload.sourceLabel !== 'string' ||
        payload.sourceLabel.trim().length === 0 ||
        typeof payload.isOverride !== 'boolean'
      ) {
        return null;
      }
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'setSun',
        ...(requestId ? { requestId } : {}),
        payload: {
          isoUtc: payload.isoUtc,
          sourceLabel: payload.sourceLabel,
          isOverride: payload.isOverride
        }
      };
    }
    case 'setSafeFrame': {
      if (!isRecord(payload)) return null;
      if (
        typeof payload.enabled !== 'boolean' ||
        typeof payload.targetWidthPx !== 'number' ||
        !Number.isInteger(payload.targetWidthPx) ||
        typeof payload.targetHeightPx !== 'number' ||
        !Number.isInteger(payload.targetHeightPx) ||
        (payload.preset !== 'viewport' &&
          payload.preset !== 'fullHd' &&
          payload.preset !== 'ultraHd' &&
          payload.preset !== 'custom')
      ) {
        return null;
      }
      const allowZeroDimensions = payload.preset === 'viewport' || payload.enabled === false;
      const validWidth =
        (allowZeroDimensions && payload.targetWidthPx === 0) ||
        (payload.targetWidthPx >= MIN_EXPORT_WIDTH_PX && payload.targetWidthPx <= MAX_EXPORT_EDGE_PX);
      const validHeight =
        (allowZeroDimensions && payload.targetHeightPx === 0) ||
        (payload.targetHeightPx >= MIN_EXPORT_HEIGHT_PX && payload.targetHeightPx <= MAX_EXPORT_EDGE_PX);
      if (!validWidth || !validHeight) {
        return null;
      }
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'setSafeFrame',
        ...(requestId ? { requestId } : {}),
        payload: {
          enabled: payload.enabled,
          targetWidthPx: payload.targetWidthPx,
          targetHeightPx: payload.targetHeightPx,
          preset: payload.preset
        }
      };
    }
    case 'captureImage': {
      if (!requestId || !isRecord(payload)) return null;
      if (
        typeof payload.useViewportSize !== 'boolean' ||
        typeof payload.widthPx !== 'number' ||
        !Number.isInteger(payload.widthPx) ||
        typeof payload.heightPx !== 'number' ||
        !Number.isInteger(payload.heightPx) ||
        typeof payload.timeoutMs !== 'number' ||
        !Number.isInteger(payload.timeoutMs) ||
        payload.timeoutMs < 1000 ||
        payload.timeoutMs > 120000
      ) {
        return null;
      }
      if (payload.useViewportSize) {
        if (
          payload.widthPx < 0 ||
          payload.widthPx > MAX_EXPORT_EDGE_PX ||
          payload.heightPx < 0 ||
          payload.heightPx > MAX_EXPORT_EDGE_PX
        ) {
          return null;
        }
      } else if (
        payload.widthPx < MIN_EXPORT_WIDTH_PX ||
        payload.widthPx > MAX_EXPORT_EDGE_PX ||
        payload.heightPx < MIN_EXPORT_HEIGHT_PX ||
        payload.heightPx > MAX_EXPORT_EDGE_PX
      ) {
        return null;
      }
      return {
        schemaVersion: IPC_SCHEMA_VERSION,
        type: 'captureImage',
        requestId,
        payload: {
          widthPx: payload.widthPx,
          heightPx: payload.heightPx,
          useViewportSize: payload.useViewportSize,
          timeoutMs: payload.timeoutMs
        }
      };
    }
    default:
      return null;
  }
}
