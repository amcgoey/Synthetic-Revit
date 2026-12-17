import { describe, expect, it } from 'vitest';
import {
  computeCaptureFrustumParams,
  computeThreePointCaptureFovRad,
  scaleTargetToMaxEdge
} from '../../src/camera/captureFrustumMath';

const DEG_TO_RAD = Math.PI / 180;
const RAD_TO_DEG = 180 / Math.PI;

describe('captureFrustumMath', () => {
  it('leaves target dimensions unchanged when within maxEdge', () => {
    expect(scaleTargetToMaxEdge(1920, 1080, 4096)).toEqual({ widthPx: 1920, heightPx: 1080 });
    expect(scaleTargetToMaxEdge(3840, 2160, 4096)).toEqual({ widthPx: 3840, heightPx: 2160 });
  });

  it('scales oversized targets proportionally to the WebGL maxEdge ceiling', () => {
    expect(scaleTargetToMaxEdge(3840, 2160, 2048)).toEqual({ widthPx: 2048, heightPx: 1152 });
    expect(scaleTargetToMaxEdge(2000, 4000, 2048)).toEqual({ widthPx: 1024, heightPx: 2048 });
  });

  it('preserves live HFOV when targetAspect >= viewportAspect in 3-Point mode', () => {
    const liveHfovRad = 70 * DEG_TO_RAD;
    const viewportAspect = 4 / 3;
    const targetAspect = 16 / 9;
    const liveVfovRad = 2 * Math.atan(Math.tan(liveHfovRad / 2) / viewportAspect);

    const fovRad = computeThreePointCaptureFovRad(
      liveHfovRad,
      liveVfovRad,
      targetAspect,
      viewportAspect
    );

    // For landscape target (targetAspect >= 1), Cesium PerspectiveFrustum.fov is HFOV.
    expect(fovRad * RAD_TO_DEG).toBeCloseTo(70, 6);
  });

  it('preserves live VFOV when targetAspect < viewportAspect (square/portrait pillarbox)', () => {
    const liveHfovRad = 70 * DEG_TO_RAD;
    const viewportAspect = 16 / 9;
    const liveVfovRad = 2 * Math.atan(Math.tan(liveHfovRad / 2) / viewportAspect);
    const portraitAspect = 9 / 16;

    const fovRad = computeThreePointCaptureFovRad(
      liveHfovRad,
      liveVfovRad,
      portraitAspect,
      viewportAspect
    );

    // For portrait target (targetAspect < 1), Cesium PerspectiveFrustum.fov is VFOV.
    expect(fovRad * RAD_TO_DEG).toBeCloseTo(liveVfovRad * RAD_TO_DEG, 6);
  });

  it('computes 2-Point capture frustum preserving verticalShiftRad across wider, equal, square, and portrait targets (hfov and vfov)', () => {
    const viewportAspect = 16 / 9;
    const shiftRad = 0.25;

    // hfov mode: liveHfov = 70°, liveVfov = 2*atan(tan(35°)/(16/9)) ≈ 42.98°
    const liveHfovRad = 70 * DEG_TO_RAD;
    const liveVfovFromH = 2 * Math.atan(Math.tan(liveHfovRad / 2) / viewportAspect);

    // Wider (21:9 > 16:9): preserves HFOV
    const wider = computeCaptureFrustumParams({
      projection: 'twoPoint',
      liveHfovRad,
      liveVfovRad: liveVfovFromH,
      verticalShiftRad: shiftRad,
      orthoWidthMeters: 100,
      targetAspect: 21 / 9,
      viewportAspect
    });
    expect(wider.projection).toBe('twoPoint');
    expect(wider.aspectRatio).toBeCloseTo(21 / 9, 6);
    expect(wider.fovRad! * RAD_TO_DEG).toBeCloseTo(70, 6);
    expect(wider.verticalShiftRad).toBeCloseTo(shiftRad, 6);

    // Equal (16:9): preserves HFOV
    const equal = computeCaptureFrustumParams({
      projection: 'twoPoint',
      liveHfovRad,
      liveVfovRad: liveVfovFromH,
      verticalShiftRad: shiftRad,
      orthoWidthMeters: 100,
      targetAspect: 16 / 9,
      viewportAspect
    });
    expect(equal.fovRad! * RAD_TO_DEG).toBeCloseTo(70, 6);
    expect(equal.verticalShiftRad).toBeCloseTo(shiftRad, 6);

    // Square (1:1 < 16:9): pillarboxed, so VFOV = liveVfovFromH, and since targetAspect === 1, Cesium fov = hfovEff = vfovEff = liveVfovFromH
    const square = computeCaptureFrustumParams({
      projection: 'twoPoint',
      liveHfovRad,
      liveVfovRad: liveVfovFromH,
      verticalShiftRad: shiftRad,
      orthoWidthMeters: 100,
      targetAspect: 1,
      viewportAspect
    });
    expect(square.aspectRatio).toBeCloseTo(1, 6);
    expect(square.fovRad! * RAD_TO_DEG).toBeCloseTo(liveVfovFromH * RAD_TO_DEG, 6);
    expect(square.verticalShiftRad).toBeCloseTo(shiftRad, 6);

    // vfov mode: liveVfov = 50°, liveHfov = 2*atan(tan(25°)*(16/9))
    const liveVfovRad = 50 * DEG_TO_RAD;
    const liveHfovFromV = 2 * Math.atan(Math.tan(liveVfovRad / 2) * viewportAspect);
    const portrait = computeCaptureFrustumParams({
      projection: 'twoPoint',
      liveHfovRad: liveHfovFromV,
      liveVfovRad,
      verticalShiftRad: -0.18,
      orthoWidthMeters: 100,
      targetAspect: 9 / 16,
      viewportAspect
    });
    expect(portrait.aspectRatio).toBeCloseTo(9 / 16, 6);
    expect(portrait.fovRad! * RAD_TO_DEG).toBeCloseTo(50, 6);
    expect(portrait.verticalShiftRad).toBeCloseTo(-0.18, 6);
  });

  it('zeroes verticalShiftRad for threePoint capture', () => {
    const params = computeCaptureFrustumParams({
      projection: 'threePoint',
      liveHfovRad: 70 * DEG_TO_RAD,
      liveVfovRad: 43 * DEG_TO_RAD,
      verticalShiftRad: 0.3,
      orthoWidthMeters: 100,
      targetAspect: 16 / 9,
      viewportAspect: 16 / 9
    });
    expect(params.verticalShiftRad).toBe(0);
    expect(params.fovRad! * RAD_TO_DEG).toBeCloseTo(70, 6);
  });

  it('computes Orthographic capture width across wider, equal, square, and portrait targets', () => {
    const viewportAspect = 16 / 9;
    const liveWidth = 120;

    // Wider (21:9 >= 16:9): preserves orthoWidthMeters
    const wider = computeCaptureFrustumParams({
      projection: 'orthographic',
      liveHfovRad: 70 * DEG_TO_RAD,
      liveVfovRad: 43 * DEG_TO_RAD,
      verticalShiftRad: 0,
      orthoWidthMeters: liveWidth,
      targetAspect: 21 / 9,
      viewportAspect
    });
    expect(wider.projection).toBe('orthographic');
    expect(wider.aspectRatio).toBeCloseTo(21 / 9, 6);
    expect(wider.orthoWidthMeters).toBeCloseTo(120, 6);

    // Equal (16:9): preserves orthoWidthMeters
    const equal = computeCaptureFrustumParams({
      projection: 'orthographic',
      liveHfovRad: 70 * DEG_TO_RAD,
      liveVfovRad: 43 * DEG_TO_RAD,
      verticalShiftRad: 0,
      orthoWidthMeters: liveWidth,
      targetAspect: 16 / 9,
      viewportAspect
    });
    expect(equal.orthoWidthMeters).toBeCloseTo(120, 6);

    // Square (1:1 < 16:9): scales proportionally by targetAspect / viewportAspect
    const square = computeCaptureFrustumParams({
      projection: 'orthographic',
      liveHfovRad: 70 * DEG_TO_RAD,
      liveVfovRad: 43 * DEG_TO_RAD,
      verticalShiftRad: 0,
      orthoWidthMeters: liveWidth,
      targetAspect: 1,
      viewportAspect
    });
    expect(square.orthoWidthMeters).toBeCloseTo(120 * (1 / (16 / 9)), 6);

    // Portrait (9:16 < 16:9): scales proportionally by targetAspect / viewportAspect
    const portrait = computeCaptureFrustumParams({
      projection: 'orthographic',
      liveHfovRad: 70 * DEG_TO_RAD,
      liveVfovRad: 43 * DEG_TO_RAD,
      verticalShiftRad: 0,
      orthoWidthMeters: liveWidth,
      targetAspect: 9 / 16,
      viewportAspect
    });
    expect(portrait.orthoWidthMeters).toBeCloseTo(120 * ((9 / 16) / (16 / 9)), 6);
  });
});
