import { describe, expect, it } from 'vitest';
import {
  computeCumulativeHorizontalDelta,
  computeDragDeltaOnHorizontalPlane,
  intersectRayWithHorizontalEnuPlane
} from '../../src/viewer/enuDragMath';

describe('enuDragMath', () => {
  it('intersects a downward ray with a horizontal ENU plane at fixed planeUpMeters', () => {
    const ray = {
      origin: { east: 0, north: -50, up: 100 },
      direction: { east: 0.2, north: 0.4, up: -0.8 }
    };

    // t = (20 - 100) / -0.8 = 100
    const hit = intersectRayWithHorizontalEnuPlane(ray, 20);
    expect(hit).not.toBeNull();
    expect(hit!.east).toBeCloseTo(20, 6);
    expect(hit!.north).toBeCloseTo(-10, 6);
    expect(hit!.up).toBeCloseTo(20, 6);
  });

  it('returns null when ray is parallel to the horizontal plane or intersects behind the camera', () => {
    const parallel = {
      origin: { east: 0, north: 0, up: 50 },
      direction: { east: 1, north: 0, up: 0 }
    };
    expect(intersectRayWithHorizontalEnuPlane(parallel, 10)).toBeNull();

    const lookingUp = {
      origin: { east: 0, north: 0, up: 50 },
      direction: { east: 0, north: 0.8, up: 0.6 }
    };
    expect(intersectRayWithHorizontalEnuPlane(lookingUp, 10)).toBeNull();
  });

  it('computes cumulative East/North deltas from drag-start point independent of intermediate height changes', () => {
    const startPoint = { east: 10, north: 25, up: 12 };
    const movedRay = {
      origin: { east: 10, north: -15, up: 92 },
      direction: { east: 0.3, north: 0.5, up: -1.0 }
    };

    // t = (12 - 92) / -1.0 = 80 -> hit = (34, 25, 12) -> delta = (24, 0)
    const delta = computeDragDeltaOnHorizontalPlane(startPoint, movedRay);
    expect(delta).not.toBeNull();
    expect(delta!.deltaEastMeters).toBeCloseTo(24, 6);
    expect(delta!.deltaNorthMeters).toBeCloseTo(0, 6);

    const direct = computeCumulativeHorizontalDelta(startPoint, { east: 15.5, north: 21.25, up: 12 });
    expect(direct.deltaEastMeters).toBeCloseTo(5.5, 6);
    expect(direct.deltaNorthMeters).toBeCloseTo(-3.75, 6);
  });
});
