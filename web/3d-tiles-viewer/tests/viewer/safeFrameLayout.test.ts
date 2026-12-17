import { describe, expect, it } from 'vitest';
import { computeSafeFrameLayout } from '../../src/viewer/safeFrameLayout';

describe('computeSafeFrameLayout', () => {
  it('returns hidden layout when disabled, null, viewport preset, or non-positive viewport', () => {
    expect(computeSafeFrameLayout(1200, 800, null).visible).toBe(false);
    expect(
      computeSafeFrameLayout(1200, 800, {
        enabled: false,
        targetWidthPx: 1920,
        targetHeightPx: 1080,
        preset: 'fullHd'
      }).visible
    ).toBe(false);
    expect(
      computeSafeFrameLayout(1200, 800, {
        enabled: true,
        targetWidthPx: 1920,
        targetHeightPx: 1080,
        preset: 'viewport'
      }).visible
    ).toBe(false);
    expect(
      computeSafeFrameLayout(0, 800, {
        enabled: true,
        targetWidthPx: 1920,
        targetHeightPx: 1080,
        preset: 'fullHd'
      }).visible
    ).toBe(false);
  });

  it('computes edge-to-edge top/bottom letterbox bars for wider target in narrower viewport', () => {
    // 16:9 target inside 800x600 (4:3) viewport -> frame width 800, height 450, top/bottom 75px each
    const layout = computeSafeFrameLayout(800, 600, {
      enabled: true,
      targetWidthPx: 1920,
      targetHeightPx: 1080,
      preset: 'fullHd'
    });

    expect(layout.visible).toBe(true);
    expect(layout.frameLeftPx).toBeCloseTo(0);
    expect(layout.frameWidthPx).toBeCloseTo(800);
    expect(layout.frameHeightPx).toBeCloseTo(450);
    expect(layout.frameTopPx).toBeCloseTo(75);
    expect(layout.barTopHeightPx).toBeCloseTo(75);
    expect(layout.barBottomHeightPx).toBeCloseTo(75);
    expect(layout.barLeftWidthPx).toBe(0);
    expect(layout.barRightWidthPx).toBe(0);
    expect(layout.badgeText).toBe('1920×1080');
  });

  it('computes edge-to-edge left/right pillarbox bars for taller target in wider viewport', () => {
    // 1:1 target (1000x1000) inside 1600x800 (2:1) viewport -> frame height 800, width 800, left/right 400px each
    const layout = computeSafeFrameLayout(1600, 800, {
      enabled: true,
      targetWidthPx: 1000,
      targetHeightPx: 1000,
      preset: 'custom'
    });

    expect(layout.visible).toBe(true);
    expect(layout.frameTopPx).toBeCloseTo(0);
    expect(layout.frameHeightPx).toBeCloseTo(800);
    expect(layout.frameWidthPx).toBeCloseTo(800);
    expect(layout.frameLeftPx).toBeCloseTo(400);
    expect(layout.barLeftWidthPx).toBeCloseTo(400);
    expect(layout.barRightWidthPx).toBeCloseTo(400);
    expect(layout.barTopHeightPx).toBe(0);
    expect(layout.barBottomHeightPx).toBe(0);
    expect(layout.badgeText).toBe('1000×1000');
  });
});
