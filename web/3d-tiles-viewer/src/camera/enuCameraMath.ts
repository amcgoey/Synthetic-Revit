export interface EnuVec3 {
  east: number;
  north: number;
  up: number;
}

export interface CameraPoseEnu {
  position: EnuVec3;
  headingRad: number;
  pitchRad: number;
}

export interface FlyStepInput {
  forward: number;
  right: number;
  up: number;
  shift: boolean;
}

const DEG_TO_RAD = Math.PI / 180;

/** -89.5 degrees in radians to avoid ENU gimbal lock at -90 degrees. */
export const PLAN_VIEW_PITCH_RAD = -89.5 * DEG_TO_RAD;
export const MIN_PITCH_RAD = PLAN_VIEW_PITCH_RAD;
export const MAX_PITCH_RAD = 89.5 * DEG_TO_RAD;
export const SHIFT_SPEED_MULTIPLIER = 3.0;

export function clampPitch(pitchRad: number): number {
  return Math.max(MIN_PITCH_RAD, Math.min(MAX_PITCH_RAD, pitchRad));
}

export function normalizeHeading(headingRad: number): number {
  const twoPi = Math.PI * 2;
  let wrapped = headingRad % twoPi;
  if (wrapped < 0) wrapped += twoPi;
  return wrapped;
}

export function forwardFromHeadingPitch(headingRad: number, pitchRad: number): EnuVec3 {
  const cosPitch = Math.cos(pitchRad);
  return {
    east: cosPitch * Math.sin(headingRad),
    north: cosPitch * Math.cos(headingRad),
    up: Math.sin(pitchRad)
  };
}

export function rightFromHeading(headingRad: number): EnuVec3 {
  return {
    east: Math.cos(headingRad),
    north: -Math.sin(headingRad),
    up: 0
  };
}

export function cameraUpFromHeadingPitch(headingRad: number, pitchRad: number): EnuVec3 {
  const fwd = forwardFromHeadingPitch(headingRad, pitchRad);
  const right = rightFromHeading(headingRad);
  // up = right x fwd in right-handed ENU
  return {
    east: right.north * fwd.up - right.up * fwd.north,
    north: right.up * fwd.east - right.east * fwd.up,
    up: right.east * fwd.north - right.north * fwd.east
  };
}

export function positionFromTarget(
  target: EnuVec3,
  headingRad: number,
  pitchRad: number,
  rangeMeters: number
): EnuVec3 {
  const fwd = forwardFromHeadingPitch(headingRad, pitchRad);
  const safeRange = Math.max(0.5, rangeMeters);
  return {
    east: target.east - fwd.east * safeRange,
    north: target.north - fwd.north * safeRange,
    up: target.up - fwd.up * safeRange
  };
}

export function orbitAroundTarget(
  target: EnuVec3,
  currentHeadingRad: number,
  currentPitchRad: number,
  rangeMeters: number,
  deltaX: number,
  deltaY: number,
  sensitivity = 0.005
): CameraPoseEnu {
  const headingRad = normalizeHeading(currentHeadingRad + deltaX * sensitivity);
  const pitchRad = clampPitch(currentPitchRad - deltaY * sensitivity);
  return {
    position: positionFromTarget(target, headingRad, pitchRad, rangeMeters),
    headingRad,
    pitchRad
  };
}

export function freeLook(
  pose: CameraPoseEnu,
  deltaX: number,
  deltaY: number,
  sensitivity = 0.004
): CameraPoseEnu {
  return {
    position: { ...pose.position },
    headingRad: normalizeHeading(pose.headingRad + deltaX * sensitivity),
    pitchRad: clampPitch(pose.pitchRad - deltaY * sensitivity)
  };
}

export function panInCameraPlane(
  pose: CameraPoseEnu,
  deltaX: number,
  deltaY: number,
  panSpeed = 0.1
): CameraPoseEnu {
  const right = rightFromHeading(pose.headingRad);
  const up = cameraUpFromHeadingPitch(pose.headingRad, pose.pitchRad);
  return {
    position: {
      east: pose.position.east - right.east * deltaX * panSpeed + up.east * deltaY * panSpeed,
      north: pose.position.north - right.north * deltaX * panSpeed + up.north * deltaY * panSpeed,
      up: pose.position.up - right.up * deltaX * panSpeed + up.up * deltaY * panSpeed
    },
    headingRad: pose.headingRad,
    pitchRad: pose.pitchRad
  };
}

export function dollyAlongView(
  pose: CameraPoseEnu,
  wheelDelta: number,
  stepScale = 1.0
): CameraPoseEnu {
  const fwd = forwardFromHeadingPitch(pose.headingRad, pose.pitchRad);
  const step = wheelDelta * stepScale;
  return {
    position: {
      east: pose.position.east + fwd.east * step,
      north: pose.position.north + fwd.north * step,
      up: pose.position.up + fwd.up * step
    },
    headingRad: pose.headingRad,
    pitchRad: pose.pitchRad
  };
}

export function flyStepEnu(
  pose: CameraPoseEnu,
  input: FlyStepInput,
  dtSeconds: number,
  baseSpeedMps = 20
): CameraPoseEnu {
  const speed = baseSpeedMps * (input.shift ? SHIFT_SPEED_MULTIPLIER : 1) * dtSeconds;
  const fwd = forwardFromHeadingPitch(pose.headingRad, pose.pitchRad);
  const right = rightFromHeading(pose.headingRad);

  return {
    position: {
      east: pose.position.east + (fwd.east * input.forward + right.east * input.right) * speed,
      north: pose.position.north + (fwd.north * input.forward + right.north * input.right) * speed,
      up: pose.position.up + (fwd.up * input.forward + input.up) * speed
    },
    headingRad: pose.headingRad,
    pitchRad: pose.pitchRad
  };
}

export function computePlanViewPose(
  target: EnuVec3,
  currentHeadingRad: number,
  rangeMeters: number
): CameraPoseEnu {
  const headingRad = normalizeHeading(currentHeadingRad);
  const pitchRad = PLAN_VIEW_PITCH_RAD;
  return {
    position: positionFromTarget(target, headingRad, pitchRad, rangeMeters),
    headingRad,
    pitchRad
  };
}

export function computeResetNorthPose(
  target: EnuVec3,
  currentPitchRad: number,
  rangeMeters: number
): CameraPoseEnu {
  const headingRad = 0;
  const pitchRad = clampPitch(currentPitchRad);
  return {
    position: positionFromTarget(target, headingRad, pitchRad, rangeMeters),
    headingRad,
    pitchRad
  };
}

export function computeFlyToBoundingSphere(
  centerEnu: EnuVec3,
  radiusMeters: number,
  fovRad = 60 * DEG_TO_RAD
): CameraPoseEnu {
  const safeRadius = Math.max(radiusMeters, 5);
  const halfFov = Math.max(0.1, Math.min(fovRad / 2, Math.PI / 2 - 0.05));
  const range = (safeRadius / Math.sin(halfFov)) * 1.15;
  const headingRad = 35 * DEG_TO_RAD;
  const pitchRad = -30 * DEG_TO_RAD;
  return {
    position: positionFromTarget(centerEnu, headingRad, pitchRad, range),
    headingRad,
    pitchRad
  };
}

const NADIR_ZENITH_EPSILON = 1e-6;
const MIN_CESIUM_FOV_RAD = 5 * DEG_TO_RAD;
const MAX_CESIUM_FOV_RAD = 170 * DEG_TO_RAD;

export const DEFAULT_ORTHO_WIDTH_METERS = 50;
export const MIN_ORTHO_WIDTH_METERS = 1;
export const MAX_ORTHO_WIDTH_METERS = 50000;

export function clampOrthoWidthMeters(widthMeters: number): number {
  if (!Number.isFinite(widthMeters) || widthMeters <= 0) {
    return DEFAULT_ORTHO_WIDTH_METERS;
  }
  return Math.max(MIN_ORTHO_WIDTH_METERS, Math.min(MAX_ORTHO_WIDTH_METERS, widthMeters));
}

export function computeOrthoFlyToWidthMeters(radiusMeters: number, aspectRatio: number): number {
  const safeRadius = Math.max(radiusMeters, 5);
  const safeAspect = Number.isFinite(aspectRatio) && aspectRatio > 0 ? aspectRatio : 16 / 9;
  const diameter = safeRadius * 2 * 1.15;
  const requiredWidth = safeAspect >= 1 ? diameter * safeAspect : diameter;
  return clampOrthoWidthMeters(requiredWidth);
}

export function computeHeadingPitchFromEnuVectors(
  forwardEnu: EnuVec3,
  upEnu: EnuVec3
): { headingRad: number; pitchRad: number } {
  const fwdMag = Math.hypot(forwardEnu.east, forwardEnu.north, forwardEnu.up);
  const fwd: EnuVec3 =
    fwdMag > 1e-12
      ? { east: forwardEnu.east / fwdMag, north: forwardEnu.north / fwdMag, up: forwardEnu.up / fwdMag }
      : { east: 0, north: 1, up: 0 };

  const upMag = Math.hypot(upEnu.east, upEnu.north, upEnu.up);
  const up: EnuVec3 =
    upMag > 1e-12
      ? { east: upEnu.east / upMag, north: upEnu.north / upMag, up: upEnu.up / upMag }
      : { east: 0, north: 0, up: 1 };

  const pitchRad = clampPitch(Math.asin(Math.max(-1, Math.min(1, fwd.up))));
  const horizMag = Math.hypot(fwd.east, fwd.north);

  let headingRad: number;
  if (horizMag < NADIR_ZENITH_EPSILON) {
    const sign = fwd.up < 0 ? 1 : -1;
    const refEast = up.east * sign;
    const refNorth = up.north * sign;
    const refMag = Math.hypot(refEast, refNorth);
    headingRad = refMag < NADIR_ZENITH_EPSILON ? 0 : normalizeHeading(Math.atan2(refEast, refNorth));
  } else {
    headingRad = normalizeHeading(Math.atan2(fwd.east, fwd.north));
  }

  return { headingRad, pitchRad };
}

export function computeCesiumPerspectiveFovRad(
  hfovDeg: number,
  vfovDeg: number,
  fovMode: 'hfov' | 'vfov',
  aspectRatio: number
): number {
  const safeAspect = Number.isFinite(aspectRatio) && aspectRatio > 0 ? aspectRatio : 16 / 9;
  const safeHfovRad = Math.max(1, Math.min(179, Number.isFinite(hfovDeg) ? hfovDeg : 70)) * DEG_TO_RAD;
  const safeVfovRad = Math.max(1, Math.min(179, Number.isFinite(vfovDeg) ? vfovDeg : 45)) * DEG_TO_RAD;

  let rawFovRad: number;
  if (fovMode === 'vfov') {
    rawFovRad =
      safeAspect >= 1 ? 2 * Math.atan(Math.tan(safeVfovRad / 2) * safeAspect) : safeVfovRad;
  } else {
    rawFovRad =
      safeAspect >= 1 ? safeHfovRad : 2 * Math.atan(Math.tan(safeHfovRad / 2) / safeAspect);
  }

  if (!Number.isFinite(rawFovRad)) {
    return 70 * DEG_TO_RAD;
  }

  return Math.max(MIN_CESIUM_FOV_RAD, Math.min(MAX_CESIUM_FOV_RAD, rawFovRad));
}
