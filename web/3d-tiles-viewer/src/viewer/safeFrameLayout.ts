import type { SetSafeFramePayload } from '../contracts/ipc';

export interface SafeFrameLayout {
  visible: boolean;
  frameLeftPx: number;
  frameTopPx: number;
  frameWidthPx: number;
  frameHeightPx: number;
  barTopHeightPx: number;
  barBottomHeightPx: number;
  barLeftWidthPx: number;
  barRightWidthPx: number;
  badgeText: string;
}

const HIDDEN_LAYOUT: SafeFrameLayout = {
  visible: false,
  frameLeftPx: 0,
  frameTopPx: 0,
  frameWidthPx: 0,
  frameHeightPx: 0,
  barTopHeightPx: 0,
  barBottomHeightPx: 0,
  barLeftWidthPx: 0,
  barRightWidthPx: 0,
  badgeText: ''
};

export function computeSafeFrameLayout(
  viewportWidth: number,
  viewportHeight: number,
  safeFrame: SetSafeFramePayload | null
): SafeFrameLayout {
  if (
    !safeFrame ||
    !safeFrame.enabled ||
    safeFrame.preset === 'viewport' ||
    !Number.isFinite(viewportWidth) ||
    !Number.isFinite(viewportHeight) ||
    viewportWidth <= 0 ||
    viewportHeight <= 0 ||
    safeFrame.targetWidthPx <= 0 ||
    safeFrame.targetHeightPx <= 0
  ) {
    return HIDDEN_LAYOUT;
  }

  const viewportAspect = viewportWidth / viewportHeight;
  const targetAspect = safeFrame.targetWidthPx / safeFrame.targetHeightPx;

  let frameLeftPx = 0;
  let frameTopPx = 0;
  let frameWidthPx = viewportWidth;
  let frameHeightPx = viewportHeight;
  let barTopHeightPx = 0;
  let barBottomHeightPx = 0;
  let barLeftWidthPx = 0;
  let barRightWidthPx = 0;

  if (targetAspect >= viewportAspect) {
    frameWidthPx = viewportWidth;
    frameHeightPx = viewportWidth / targetAspect;
    frameLeftPx = 0;
    frameTopPx = Math.max(0, (viewportHeight - frameHeightPx) / 2);
    barTopHeightPx = frameTopPx;
    barBottomHeightPx = Math.max(0, viewportHeight - frameTopPx - frameHeightPx);
  } else {
    frameHeightPx = viewportHeight;
    frameWidthPx = viewportHeight * targetAspect;
    frameTopPx = 0;
    frameLeftPx = Math.max(0, (viewportWidth - frameWidthPx) / 2);
    barLeftWidthPx = frameLeftPx;
    barRightWidthPx = Math.max(0, viewportWidth - frameLeftPx - frameWidthPx);
  }

  return {
    visible: true,
    frameLeftPx,
    frameTopPx,
    frameWidthPx,
    frameHeightPx,
    barTopHeightPx,
    barBottomHeightPx,
    barLeftWidthPx,
    barRightWidthPx,
    badgeText: `${safeFrame.targetWidthPx}\u00D7${safeFrame.targetHeightPx}`
  };
}
