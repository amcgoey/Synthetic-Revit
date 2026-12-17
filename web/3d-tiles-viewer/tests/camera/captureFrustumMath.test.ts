import { describe, expect, it } from 'vitest';
import {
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
});
