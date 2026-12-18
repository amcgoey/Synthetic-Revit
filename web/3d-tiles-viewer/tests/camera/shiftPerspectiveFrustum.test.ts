import * as RealCesium from 'cesium';
import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  MAX_VERTICAL_SHIFT_RAD,
  ShiftPerspectiveFrustum,
  clampVerticalShiftRad
} from '../../src/camera/shiftPerspectiveFrustum';

describe('ShiftPerspectiveFrustum', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.clearAllMocks();
  });

  it('extends Cesium.PerspectiveFrustum, clamps verticalShiftRad to [-pi/4, +pi/4], and computes yOffset = near * tan(shift)', () => {
    vi.stubGlobal('Cesium', RealCesium);

    const frustum = new ShiftPerspectiveFrustum({
      fov: RealCesium.Math.toRadians(70),
      aspectRatio: 16 / 9,
      near: 0.1,
      far: 500000000,
      verticalShiftRad: 0.35
    });

    expect(frustum).toBeInstanceOf(RealCesium.PerspectiveFrustum);
    expect(frustum).toBeInstanceOf(ShiftPerspectiveFrustum);
    expect(frustum.verticalShiftRad).toBeCloseTo(0.35, 12);
    expect(frustum.yOffset).toBeCloseTo(0.1 * Math.tan(0.35), 12);

    // Clamping bounds [-pi/4, +pi/4] and non-finite fallback to 0
    expect(clampVerticalShiftRad(1.5)).toBeCloseTo(MAX_VERTICAL_SHIFT_RAD, 12);
    expect(clampVerticalShiftRad(-1.5)).toBeCloseTo(-MAX_VERTICAL_SHIFT_RAD, 12);
    expect(clampVerticalShiftRad(Number.NaN)).toBe(0);
    expect(clampVerticalShiftRad(Number.POSITIVE_INFINITY)).toBe(0);

    frustum.verticalShiftRad = 2.0;
    expect(frustum.verticalShiftRad).toBeCloseTo(Math.PI / 4, 12);
    expect(frustum.yOffset).toBeCloseTo(0.1 * Math.tan(Math.PI / 4), 12);
  });

  it('preserves verticalShiftRad across clone(new PerspectiveFrustum()) and recomputes offCenterFrustum across near sweeps (0.1, 10.0, 500.0)', () => {
    vi.stubGlobal('Cesium', RealCesium);

    const shiftRad = RealCesium.Math.toRadians(22.5);
    const source = new ShiftPerspectiveFrustum({
      fov: RealCesium.Math.toRadians(70),
      aspectRatio: 16 / 9,
      near: 0.1,
      far: 500000000,
      verticalShiftRad: shiftRad
    });

    // Cesium Scene.executeCommands passes a plain scratch PerspectiveFrustum into clone(result)
    const plainScratch = new RealCesium.PerspectiveFrustum();
    const cloned = source.clone(plainScratch);

    expect(cloned).toBeInstanceOf(RealCesium.PerspectiveFrustum);
    expect(cloned).toBeInstanceOf(ShiftPerspectiveFrustum);
    expect(cloned.verticalShiftRad).toBeCloseTo(shiftRad, 12);

    // Also verify no-arg clone and reusing an existing ShiftPerspectiveFrustum
    const clonedNoArg = source.clone();
    expect(clonedNoArg).toBeInstanceOf(ShiftPerspectiveFrustum);
    expect(clonedNoArg.verticalShiftRad).toBeCloseTo(shiftRad, 12);

    const reusableTarget = new ShiftPerspectiveFrustum({ verticalShiftRad: 0 });
    const reused = source.clone(reusableTarget);
    expect(reused).toBe(reusableTarget);
    expect(reused.verticalShiftRad).toBeCloseTo(shiftRad, 12);

    // Depth-bin near sweep: top + bottom === 2 * near * tan(verticalShiftRad) at every near plane
    for (const near of [0.1, 10.0, 500.0]) {
      cloned.near = near;
      cloned.far = near + 10000.0;

      // Accessing projectionMatrix and offCenterFrustum must recompute yOffset before matrix updates
      const matrix = cloned.projectionMatrix;
      expect(matrix).toBeDefined();

      const offCenter = cloned.offCenterFrustum;
      expect(offCenter.top).toBeDefined();
      expect(offCenter.bottom).toBeDefined();
      const top = offCenter.top!;
      const bottom = offCenter.bottom!;
      const expectedSum = 2 * near * Math.tan(shiftRad);
      expect(top + bottom).toBeCloseTo(expectedSum, 9);
      expect(cloned.yOffset).toBeCloseTo(near * Math.tan(shiftRad), 9);

      // Matrix element [9] (column 2, row 1 in column-major 4x4) encodes (top + bottom) / (top - bottom)
      const expectedM21 = (top + bottom) / (top - bottom);
      expect(matrix[9]).toBeCloseTo(expectedM21, 9);
    }
  });
});
