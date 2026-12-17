import type { CameraProjectionMode } from '../contracts/ipc';
import { clampVerticalShiftRad } from './shiftPerspectiveFrustum';

const MIN_FOV_RAD = (5 * Math.PI) / 180;
const MAX_FOV_RAD = (170 * Math.PI) / 180;
const MAX_EXPORT_EDGE_PX = 4096;

export interface ScaledDimensions {
  widthPx: number;
  heightPx: number;
}

export interface CaptureFrustumInput {
  projection: CameraProjectionMode;
  liveHfovRad: number;
  liveVfovRad: number;
  verticalShiftRad: number;
  orthoWidthMeters: number;
  targetAspect: number;
  viewportAspect: number;
}

export interface CaptureFrustumParams {
  projection: CameraProjectionMode;
  aspectRatio: number;
  fovRad?: number;
  verticalShiftRad?: number;
  orthoWidthMeters?: number;
}

export function scaleTargetToMaxEdge(
  targetWidthPx: number,
  targetHeightPx: number,
  maxEdge: number
): ScaledDimensions {
  const clampedMax = Math.max(1, Math.min(MAX_EXPORT_EDGE_PX, Math.floor(maxEdge)));
  const maxRequested = Math.max(targetWidthPx, targetHeightPx);
  if (maxRequested <= clampedMax) {
    return { widthPx: targetWidthPx, heightPx: targetHeightPx };
  }

  const scale = clampedMax / maxRequested;
  return {
    widthPx: Math.max(1, Math.round(targetWidthPx * scale)),
    heightPx: Math.max(1, Math.round(targetHeightPx * scale))
  };
}

export function computeThreePointCaptureFovRad(
  liveHfovRad: number,
  liveVfovRad: number,
  targetAspect: number,
  viewportAspect: number
): number {
  const safeTargetAspect = Math.max(1e-6, targetAspect);
  const safeViewportAspect = Math.max(1e-6, viewportAspect);

  let hfovEffRad: number;
  let vfovEffRad: number;

  if (safeTargetAspect >= safeViewportAspect) {
    hfovEffRad = liveHfovRad;
    vfovEffRad = 2 * Math.atan(Math.tan(liveHfovRad / 2) / safeTargetAspect);
  } else {
    vfovEffRad = liveVfovRad;
    hfovEffRad = 2 * Math.atan(Math.tan(liveVfovRad / 2) * safeTargetAspect);
  }

  const frustumFovRad = safeTargetAspect >= 1 ? hfovEffRad : vfovEffRad;
  return Math.max(MIN_FOV_RAD, Math.min(MAX_FOV_RAD, frustumFovRad));
}

export function computeCaptureFrustumParams(input: CaptureFrustumInput): CaptureFrustumParams {
  const safeTargetAspect = Math.max(1e-6, input.targetAspect);
  const safeViewportAspect = Math.max(1e-6, input.viewportAspect);

  if (input.projection === 'orthographic') {
    const safeOrthoWidth =
      Number.isFinite(input.orthoWidthMeters) && input.orthoWidthMeters > 0
        ? input.orthoWidthMeters
        : 100;
    const orthoWidthMeters =
      safeTargetAspect >= safeViewportAspect
        ? safeOrthoWidth
        : Math.max(1e-6, safeOrthoWidth * (safeTargetAspect / safeViewportAspect));

    return {
      projection: 'orthographic',
      aspectRatio: safeTargetAspect,
      orthoWidthMeters
    };
  }

  const fovRad = computeThreePointCaptureFovRad(
    input.liveHfovRad,
    input.liveVfovRad,
    safeTargetAspect,
    safeViewportAspect
  );

  return {
    projection: input.projection,
    aspectRatio: safeTargetAspect,
    fovRad,
    verticalShiftRad:
      input.projection === 'twoPoint' ? clampVerticalShiftRad(input.verticalShiftRad) : 0
  };
}
