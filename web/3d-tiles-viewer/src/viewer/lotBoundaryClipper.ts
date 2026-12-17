import type * as CesiumNS from 'cesium';
import type { EnuPoint2D, GeoOrigin, SetLotBoundariesPayload } from '../contracts/ipc';

declare const Cesium: typeof CesiumNS;

const DEFAULT_THROTTLE_INTERVAL_MS = 75;
const OUTLINE_UP_METERS = 0.25;
const DRAW_PREVIEW_UP_METERS = 0.35;

export class LotBoundaryClipper {
  private readonly viewer: CesiumNS.Viewer;
  private readonly throttleIntervalMs: number;

  private tileset: CesiumNS.Cesium3DTileset | null = null;
  private latestBoundaries: SetLotBoundariesPayload | null = null;
  private latestOrigin: GeoOrigin | null = null;
  private outlinesVisible = true;

  private outlineEntities: CesiumNS.Entity[] = [];
  private previewEntities: CesiumNS.Entity[] = [];
  private drawVerticesEnu: EnuPoint2D[] = [];
  private drawHoverEnu: EnuPoint2D | null = null;

  private lastRebuildMs = Number.NEGATIVE_INFINITY;
  private throttleTimer: ReturnType<typeof setTimeout> | null = null;
  private pendingRebuild = false;
  private disposed = false;

  public constructor(viewer: CesiumNS.Viewer, throttleIntervalMs = DEFAULT_THROTTLE_INTERVAL_MS) {
    this.viewer = viewer;
    this.throttleIntervalMs = Math.max(0, throttleIntervalMs);
  }

  public get hasBoundaries(): boolean {
    return this.latestBoundaries !== null;
  }

  public setTileset(tileset: CesiumNS.Cesium3DTileset | null): void {
    this.tileset = tileset;
    if (tileset && this.latestBoundaries && this.latestOrigin) {
      this.applyClipAndOutlinesNow();
    }
  }

  public setOutlinesVisible(visible: boolean): void {
    if (this.outlinesVisible === visible) {
      return;
    }
    this.outlinesVisible = visible;
    this.renderOutlines();
  }

  public applyNow(boundaries: SetLotBoundariesPayload, origin: GeoOrigin): void {
    if (this.disposed) return;
    this.cancelThrottleTimer();
    this.latestBoundaries = boundaries;
    this.latestOrigin = origin;
    this.applyClipAndOutlinesNow();
  }

  public scheduleThrottled(boundaries: SetLotBoundariesPayload, origin: GeoOrigin): void {
    if (this.disposed) return;
    this.latestBoundaries = boundaries;
    this.latestOrigin = origin;

    // Keep lightweight outlines responsive even when clipping rebuilds are throttled.
    this.renderOutlines();
    if (this.drawVerticesEnu.length > 0) {
      this.renderDrawPreview();
    }

    const now = Date.now();
    const elapsed = now - this.lastRebuildMs;
    if (this.throttleIntervalMs <= 0 || elapsed >= this.throttleIntervalMs) {
      this.cancelThrottleTimer();
      this.rebuildTilesetClipping();
      return;
    }

    this.pendingRebuild = true;
    if (this.throttleTimer === null) {
      const remaining = Math.max(0, this.throttleIntervalMs - elapsed);
      this.throttleTimer = setTimeout(() => {
        this.throttleTimer = null;
        if (!this.disposed && this.pendingRebuild) {
          this.pendingRebuild = false;
          this.rebuildTilesetClipping();
        }
      }, remaining);
    }
  }

  public updateOriginIfActive(origin: GeoOrigin, throttled: boolean): void {
    if (this.disposed) return;
    if (!this.latestBoundaries) {
      this.latestOrigin = origin;
      if (this.drawVerticesEnu.length > 0) {
        this.renderDrawPreview();
      }
      return;
    }

    if (throttled) {
      this.scheduleThrottled(this.latestBoundaries, origin);
    } else {
      this.applyNow(this.latestBoundaries, origin);
    }
  }

  public flush(): void {
    if (this.disposed) return;
    this.cancelThrottleTimer();
    if (this.pendingRebuild) {
      this.pendingRebuild = false;
      this.rebuildTilesetClipping();
    }
  }

  public setDrawPreview(
    verticesEnu: EnuPoint2D[],
    hoverPointEnu: EnuPoint2D | null = null,
    originOverride?: GeoOrigin | null
  ): void {
    if (this.disposed) return;
    this.drawVerticesEnu = verticesEnu.map((v) => ({ east: v.east, north: v.north }));
    this.drawHoverEnu = hoverPointEnu ? { east: hoverPointEnu.east, north: hoverPointEnu.north } : null;
    if (originOverride) {
      this.latestOrigin = originOverride;
    }
    this.renderDrawPreview();
  }

  public dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    this.cancelThrottleTimer();
    this.clearEntities(this.outlineEntities);
    this.clearEntities(this.previewEntities);
    if (this.tileset) {
      this.tileset.clippingPolygons = undefined as unknown as CesiumNS.ClippingPolygonCollection;
      this.tileset = null;
    }
  }

  private cancelThrottleTimer(): void {
    if (this.throttleTimer !== null) {
      clearTimeout(this.throttleTimer);
      this.throttleTimer = null;
    }
  }

  private applyClipAndOutlinesNow(): void {
    this.pendingRebuild = false;
    this.rebuildTilesetClipping();
    this.renderOutlines();
    if (this.drawVerticesEnu.length > 0) {
      this.renderDrawPreview();
    }
  }

  private rebuildTilesetClipping(): void {
    this.lastRebuildMs = Date.now();
    if (!this.tileset || !this.latestBoundaries || !this.latestOrigin) {
      return;
    }

    const activePolygons = this.latestBoundaries.enabled
      ? this.latestBoundaries.polygons.filter((p) => p.enabled && p.verticesEnu.length >= 3)
      : [];

    if (activePolygons.length === 0) {
      this.tileset.clippingPolygons = undefined as unknown as CesiumNS.ClippingPolygonCollection;
      return;
    }

    const enuToFixed = this.buildEnuToFixed(this.latestOrigin);
    const clippingPolygons = activePolygons.map((poly) => {
      const positions = poly.verticesEnu.map((v) => this.enuToEcef(enuToFixed, v.east, v.north, 0));
      return new Cesium.ClippingPolygon({ positions });
    });

    this.tileset.clippingPolygons = new Cesium.ClippingPolygonCollection({
      polygons: clippingPolygons,
      inverse: false
    });
  }

  private renderOutlines(): void {
    this.clearEntities(this.outlineEntities);
    if (!this.outlinesVisible || !this.latestBoundaries || !this.latestOrigin) {
      return;
    }

    const entities = this.viewer.entities;
    if (!entities || typeof entities.add !== 'function') {
      return;
    }

    const enuToFixed = this.buildEnuToFixed(this.latestOrigin);
    for (const poly of this.latestBoundaries.polygons) {
      if (poly.verticesEnu.length < 3) continue;
      const positions = poly.verticesEnu.map((v) =>
        this.enuToEcef(enuToFixed, v.east, v.north, OUTLINE_UP_METERS)
      );
      positions.push(positions[0]);

      const isActive = this.latestBoundaries.enabled && poly.enabled;
      const material = isActive
        ? Cesium.Color.fromCssColorString('#38BDF8').withAlpha(0.95)
        : Cesium.Color.fromCssColorString('#94A3B8').withAlpha(0.45);

      this.outlineEntities.push(
        entities.add({
          polyline: {
            positions,
            width: isActive ? 2.5 : 1.5,
            material
          }
        })
      );
    }
  }

  private renderDrawPreview(): void {
    this.clearEntities(this.previewEntities);
    if (this.drawVerticesEnu.length === 0 || !this.latestOrigin) {
      return;
    }

    const entities = this.viewer.entities;
    if (!entities || typeof entities.add !== 'function') {
      return;
    }

    const enuToFixed = this.buildEnuToFixed(this.latestOrigin);
    const linePoints = this.drawVerticesEnu.map((v) =>
      this.enuToEcef(enuToFixed, v.east, v.north, DRAW_PREVIEW_UP_METERS)
    );
    if (this.drawHoverEnu) {
      linePoints.push(
        this.enuToEcef(enuToFixed, this.drawHoverEnu.east, this.drawHoverEnu.north, DRAW_PREVIEW_UP_METERS)
      );
    }

    if (linePoints.length >= 2) {
      this.previewEntities.push(
        entities.add({
          polyline: {
            positions: linePoints,
            width: 2.5,
            material: Cesium.Color.CYAN
          }
        })
      );
    }

    for (const v of this.drawVerticesEnu) {
      this.previewEntities.push(
        entities.add({
          position: this.enuToEcef(enuToFixed, v.east, v.north, DRAW_PREVIEW_UP_METERS),
          point: {
            pixelSize: 7,
            color: Cesium.Color.CYAN,
            outlineColor: Cesium.Color.BLACK,
            outlineWidth: 1
          }
        })
      );
    }
  }

  private clearEntities(list: CesiumNS.Entity[]): void {
    const entities = this.viewer.entities;
    if (entities && typeof entities.remove === 'function') {
      for (const entity of list) {
        entities.remove(entity);
      }
    }
    list.length = 0;
  }

  private buildEnuToFixed(origin: GeoOrigin): CesiumNS.Matrix4 {
    const originEcef = Cesium.Cartesian3.fromDegrees(
      origin.lonDeg,
      origin.latDeg,
      origin.ellipsoidHeightMeters
    );
    return Cesium.Transforms.eastNorthUpToFixedFrame(originEcef);
  }

  private enuToEcef(
    enuToFixed: CesiumNS.Matrix4,
    east: number,
    north: number,
    up: number
  ): CesiumNS.Cartesian3 {
    return Cesium.Matrix4.multiplyByPoint(
      enuToFixed,
      new Cesium.Cartesian3(east, north, up),
      new Cesium.Cartesian3()
    );
  }
}
