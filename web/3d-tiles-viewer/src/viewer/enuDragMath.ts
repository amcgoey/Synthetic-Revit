import type { EnuVec3 } from '../camera/enuCameraMath';

export interface EnuRay {
  origin: EnuVec3;
  direction: EnuVec3;
}

export interface EnuHorizontalDelta {
  deltaEastMeters: number;
  deltaNorthMeters: number;
}

const MIN_RAY_UP_DENOMINATOR = 1e-6;

export function intersectRayWithHorizontalEnuPlane(ray: EnuRay, planeUpMeters: number): EnuVec3 | null {
  const denom = ray.direction.up;
  if (!Number.isFinite(denom) || Math.abs(denom) < MIN_RAY_UP_DENOMINATOR) {
    return null;
  }

  const t = (planeUpMeters - ray.origin.up) / denom;
  if (!Number.isFinite(t) || t <= 0) {
    return null;
  }

  const east = ray.origin.east + ray.direction.east * t;
  const north = ray.origin.north + ray.direction.north * t;
  if (!Number.isFinite(east) || !Number.isFinite(north)) {
    return null;
  }

  return {
    east,
    north,
    up: planeUpMeters
  };
}

export function computeCumulativeHorizontalDelta(
  startPoint: EnuVec3,
  currentPoint: EnuVec3
): EnuHorizontalDelta {
  return {
    deltaEastMeters: currentPoint.east - startPoint.east,
    deltaNorthMeters: currentPoint.north - startPoint.north
  };
}

export function computeDragDeltaOnHorizontalPlane(
  startPoint: EnuVec3,
  currentRay: EnuRay
): EnuHorizontalDelta | null {
  const hit = intersectRayWithHorizontalEnuPlane(currentRay, startPoint.up);
  if (!hit) {
    return null;
  }
  return computeCumulativeHorizontalDelta(startPoint, hit);
}
