import { HostBridge } from './host/hostBridge';
import { CesiumViewerApp } from './viewer/cesiumViewerApp';

function getElement<T extends HTMLElement>(id: string): T {
  const el = document.getElementById(id);
  if (!el) {
    throw new Error(`Missing required viewer DOM element #${id}.`);
  }
  return el as T;
}

const bridge = new HostBridge();
const app = new CesiumViewerApp(bridge, {
  container: getElement<HTMLDivElement>('cesiumContainer'),
  copyrightText: getElement<HTMLDivElement>('copyrightText'),
  tilesBanner: getElement<HTMLDivElement>('tilesBanner'),
  planViewButton: getElement<HTMLButtonElement>('btnPlanView'),
  resetNorthButton: getElement<HTMLButtonElement>('btnResetNorth'),
  projectionPill: getElement<HTMLSpanElement>('projectionPill'),
  sunPill: getElement<HTMLSpanElement>('sunPill'),
  drawBanner: getElement<HTMLDivElement>('drawBanner'),
  finishDrawButton: getElement<HTMLButtonElement>('btnFinishDraw'),
  cancelDrawButton: getElement<HTMLButtonElement>('btnCancelDraw'),
  safeFrame: {
    overlay: getElement<HTMLDivElement>('safeFrameOverlay'),
    topBar: getElement<HTMLDivElement>('safeFrameTopBar'),
    bottomBar: getElement<HTMLDivElement>('safeFrameBottomBar'),
    leftBar: getElement<HTMLDivElement>('safeFrameLeftBar'),
    rightBar: getElement<HTMLDivElement>('safeFrameRightBar'),
    frameBox: getElement<HTMLDivElement>('safeFrameBox'),
    badge: getElement<HTMLSpanElement>('safeFrameBadge')
  },
  captureOverlay: getElement<HTMLDivElement>('captureOverlay')
});

window.addEventListener('beforeunload', () => {
  app.dispose();
});
