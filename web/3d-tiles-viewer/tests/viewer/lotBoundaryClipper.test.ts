import * as RealCesium from 'cesium';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { GeoOrigin, SetLotBoundariesPayload } from '../../src/contracts/ipc';
import { LotBoundaryClipper } from '../../src/viewer/lotBoundaryClipper';

function createFakeViewer() {
  const addedEntities: unknown[] = [];
  const removedEntities: unknown[] = [];
  const entities = {
    add: vi.fn((desc: unknown) => {
      const entity = { id: addedEntities.length + 1, desc };
      addedEntities.push(entity);
      return entity;
    }),
    remove: vi.fn((entity: unknown) => {
      removedEntities.push(entity);
      return true;
    })
  };

  return {
    viewer: { entities } as unknown as RealCesium.Viewer,
    entities,
    addedEntities,
    removedEntities
  };
}

function makeOrigin(latDeg = 42.3601, lonDeg = -71.0589, ellipsoidHeightMeters = 10): GeoOrigin {
  return { latDeg, lonDeg, ellipsoidHeightMeters };
}

function makePayload(enabled = true, poly1Enabled = true, poly2Enabled = true): SetLotBoundariesPayload {
  return {
    enabled,
    polygons: [
      {
        id: 'lot-1',
        name: 'Parcel 1',
        enabled: poly1Enabled,
        verticesEnu: [
          { east: 0, north: 0 },
          { east: 20, north: 0 },
          { east: 20, north: 20 },
          { east: 0, north: 20 }
        ]
      },
      {
        id: 'lot-2',
        name: 'Parcel 2',
        enabled: poly2Enabled,
        verticesEnu: [
          { east: 30, north: 0 },
          { east: 50, north: 0 },
          { east: 50, north: 15 },
          { east: 30, north: 15 }
        ]
      }
    ]
  };
}

describe('LotBoundaryClipper', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
    vi.clearAllMocks();
  });

  it('caches latestLotBoundaries until tileset resolves and applies ClippingPolygonCollection without CustomShader', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, entities } = createFakeViewer();
    const clipper = new LotBoundaryClipper(viewer);

    const payload = makePayload(true, true, false);
    const origin = makeOrigin();

    // Arrives before tileset resolves
    clipper.applyNow(payload, origin);
    expect(entities.add).toHaveBeenCalledTimes(2); // outlines rendered for both polygons

    // Tileset resolves -> cached boundaries applied immediately
    const tileset: { clippingPolygons?: RealCesium.ClippingPolygonCollection; customShader?: unknown } = {};
    clipper.setTileset(tileset as unknown as RealCesium.Cesium3DTileset);

    expect(tileset.customShader).toBeUndefined();
    expect(tileset.clippingPolygons).toBeInstanceOf(RealCesium.ClippingPolygonCollection);
    expect(tileset.clippingPolygons!.inverse).toBe(false);
    expect(tileset.clippingPolygons!.length).toBe(1); // only lot-1 is enabled

    const expectedEcef0 = RealCesium.Matrix4.multiplyByPoint(
      RealCesium.Transforms.eastNorthUpToFixedFrame(
        RealCesium.Cartesian3.fromDegrees(origin.lonDeg, origin.latDeg, origin.ellipsoidHeightMeters)
      ),
      new RealCesium.Cartesian3(20, 0, 0),
      new RealCesium.Cartesian3()
    );
    const actualPositions = tileset.clippingPolygons!.get(0).positions;
    expect(RealCesium.Cartesian3.distance(actualPositions[1], expectedEcef0)).toBeLessThan(1e-6);

    clipper.dispose();
  });

  it('clears clippingPolygons when master toggle is disabled, all polygons disabled, or list is empty', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer } = createFakeViewer();
    const clipper = new LotBoundaryClipper(viewer);
    const tileset: { clippingPolygons?: RealCesium.ClippingPolygonCollection } = {};
    clipper.setTileset(tileset as unknown as RealCesium.Cesium3DTileset);

    clipper.applyNow(makePayload(true, true, true), makeOrigin());
    expect(tileset.clippingPolygons?.length).toBe(2);

    // Master disabled -> cleared
    clipper.applyNow(makePayload(false, true, true), makeOrigin());
    expect(tileset.clippingPolygons).toBeUndefined();

    // Re-enabled, then all individual polygons disabled -> cleared
    clipper.applyNow(makePayload(true, true, false), makeOrigin());
    expect(tileset.clippingPolygons?.length).toBe(1);

    clipper.applyNow(makePayload(true, false, false), makeOrigin());
    expect(tileset.clippingPolygons).toBeUndefined();

    // Empty polygons -> cleared
    clipper.applyNow({ enabled: true, polygons: [] }, makeOrigin());
    expect(tileset.clippingPolygons).toBeUndefined();

    clipper.dispose();
  });

  it('throttles rapid updates during drag/scrub to ~13 Hz and guarantees final trailing rebuild', () => {
    vi.useFakeTimers();
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer } = createFakeViewer();
    const clipper = new LotBoundaryClipper(viewer, 75);

    const assignments: Array<RealCesium.ClippingPolygonCollection | undefined> = [];
    const tileset = {};
    Object.defineProperty(tileset, 'clippingPolygons', {
      get() {
        return assignments[assignments.length - 1];
      },
      set(v: RealCesium.ClippingPolygonCollection | undefined) {
        assignments.push(v);
      }
    });
    clipper.setTileset(tileset as unknown as RealCesium.Cesium3DTileset);

    const payload = makePayload(true, true, false);

    // Leading edge at t=0 fires immediately
    vi.setSystemTime(1000);
    clipper.scheduleThrottled(payload, makeOrigin(42.3601, -71.0589, 10));
    expect(assignments).toHaveLength(1);

    // Burst at t=15ms, t=30ms, t=45ms -> throttled, zero immediate rebuilds
    vi.setSystemTime(1015);
    clipper.scheduleThrottled(payload, makeOrigin(42.3602, -71.0588, 10));
    vi.setSystemTime(1030);
    clipper.scheduleThrottled(payload, makeOrigin(42.3603, -71.0587, 10));
    vi.setSystemTime(1045);
    clipper.scheduleThrottled(payload, makeOrigin(42.3604, -71.0586, 10));
    expect(assignments).toHaveLength(1);

    // Advance timer to complete trailing 75ms window -> applies final origin (42.3604, -71.0586)
    vi.advanceTimersByTime(75);
    expect(assignments).toHaveLength(2);

    const finalOriginEcef = RealCesium.Cartesian3.fromDegrees(-71.0586, 42.3604, 10);
    const expectedCorner = RealCesium.Matrix4.multiplyByPoint(
      RealCesium.Transforms.eastNorthUpToFixedFrame(finalOriginEcef),
      new RealCesium.Cartesian3(20, 0, 0),
      new RealCesium.Cartesian3()
    );
    expect(RealCesium.Cartesian3.distance(assignments[1]!.get(0).positions[1], expectedCorner)).toBeLessThan(1e-6);

    // Immediate flush cancels pending timer and applies synchronously
    vi.setSystemTime(1090);
    clipper.scheduleThrottled(payload, makeOrigin(42.3605, -71.0585, 10));
    expect(assignments).toHaveLength(2);
    clipper.flush();
    expect(assignments).toHaveLength(3);

    clipper.dispose();
  });

  it('cleans up previous outline entities on update and draw preview entities on clear', () => {
    vi.stubGlobal('Cesium', RealCesium);
    const { viewer, addedEntities, removedEntities } = createFakeViewer();
    const clipper = new LotBoundaryClipper(viewer);

    clipper.applyNow(makePayload(true, true, true), makeOrigin());
    expect(addedEntities).toHaveLength(2);

    clipper.applyNow(makePayload(true, true, false), makeOrigin());
    expect(removedEntities).toHaveLength(2);
    expect(addedEntities).toHaveLength(4);

    clipper.setDrawPreview(
      [
        { east: 0, north: 0 },
        { east: 5, north: 0 },
        { east: 5, north: 5 }
      ],
      { east: 2, north: 8 }
    );
    expect(addedEntities.length).toBeGreaterThan(4);

    clipper.setDrawPreview([], null);
    clipper.dispose();
    expect(removedEntities.length).toBe(addedEntities.length);
  });
});
