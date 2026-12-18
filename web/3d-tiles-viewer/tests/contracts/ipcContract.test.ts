import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import Ajv from 'ajv';
import { describe, expect, it } from 'vitest';
import {
  IPC_SCHEMA_VERSION,
  createViewerMessage,
  parseHostMessage
} from '../../src/contracts/ipc';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const contractsDir = path.resolve(__dirname, '../../contracts');
const schemaPath = path.join(contractsDir, '3d-tiles-viewer-v1.schema.json');
const fixturesDir = path.join(contractsDir, 'fixtures');

describe('v1 IPC contract schema and fixtures', () => {
  const schema = JSON.parse(fs.readFileSync(schemaPath, 'utf-8'));
  const ajv = new Ajv({ allErrors: true, strict: false });
  const validate = ajv.compile(schema);

  const fixtureFiles = fs
    .readdirSync(fixturesDir)
    .filter((f) => f.endsWith('.json'))
    .sort();

  it('includes all required host and viewer golden fixtures', () => {
    expect(fixtureFiles).toEqual([
      'host.captureImage.json',
      'host.flyToModel.json',
      'host.init.json',
      'host.loadModel.json',
      'host.requestCameraState.json',
      'host.resetNorth.json',
      'host.setCamera.json',
      'host.setInteractionMode.json',
      'host.setLotBoundaries.json',
      'host.setPlanView.json',
      'host.setSafeFrame.json',
      'host.setSun.json',
      'host.updatePlacement.json',
      'viewer.cameraChanged.json',
      'viewer.cameraState.json',
      'viewer.captureResult.json',
      'viewer.error.json',
      'viewer.initialized.json',
      'viewer.interactionModeChanged.json',
      'viewer.log.json',
      'viewer.lotBoundaryDrawn.json',
      'viewer.modelMoved.json',
      'viewer.ready.json',
      'viewer.streetGradePicked.json',
      'viewer.tilesStatus.error.json',
      'viewer.tilesStatus.loaded.json',
      'viewer.tilesStatus.loading.json'
    ]);
  });

  it.each(fixtureFiles)('validates golden fixture %s against v1 JSON schema', (fileName) => {
    const raw = JSON.parse(fs.readFileSync(path.join(fixturesDir, fileName), 'utf-8'));
    const valid = validate(raw);
    expect(validate.errors).toBeNull();
    expect(valid).toBe(true);
  });

  it('parses all host.* golden fixtures via parseHostMessage', () => {
    const hostFiles = fixtureFiles.filter((f) => f.startsWith('host.'));
    for (const fileName of hostFiles) {
      const raw = JSON.parse(fs.readFileSync(path.join(fixturesDir, fileName), 'utf-8'));
      const parsed = parseHostMessage(raw);
      expect(parsed).not.toBeNull();
      expect(parsed?.schemaVersion).toBe(IPC_SCHEMA_VERSION);
    }
  });

  it('rejects host messages with wrong schemaVersion or unknown type', () => {
    expect(parseHostMessage({ schemaVersion: 2, type: 'flyToModel', payload: {} })).toBeNull();
    expect(parseHostMessage({ schemaVersion: 1, type: 'unknownCommand', payload: {} })).toBeNull();
    expect(parseHostMessage({ schemaVersion: 1, type: 'init', payload: { apiKey: '' } })).toBeNull();
    expect(parseHostMessage({ schemaVersion: 1, type: 'setInteractionMode', payload: { mode: 'invalidMode' } })).toBeNull();
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setLotBoundaries',
        payload: {
          enabled: true,
          polygons: [
            {
              id: 'lot-bad',
              name: 'Too Few',
              enabled: true,
              verticesEnu: [
                { east: 0, north: 0 },
                { east: 10, north: 0 }
              ]
            }
          ]
        }
      })
    ).toBeNull();
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setInteractionMode',
        payload: { mode: 'drawLotBoundary' }
      })
    ).not.toBeNull();
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setInteractionMode',
        payload: { mode: 'pickStreetGrade' }
      })
    ).toEqual({
      schemaVersion: 1,
      type: 'setInteractionMode',
      payload: { mode: 'pickStreetGrade' }
    });

    const bundledUpdate = {
      schemaVersion: 1,
      type: 'updatePlacement',
      payload: {
        placement: {
          origin: { latDeg: 42.36, lonDeg: -71.06, ellipsoidHeightMeters: 0 },
          internalToEnuYawRad: 0,
          originOffsetEnuMeters: { east: 0, north: 0, up: 0 }
        },
        flyTo: false,
        lotBoundaries: {
          enabled: true,
          polygons: [
            {
              id: 'lot-1',
              name: 'Parcel 1',
              enabled: true,
              verticesEnu: [
                { east: 0, north: 0 },
                { east: 10, north: 0 },
                { east: 10, north: 10 }
              ]
            }
          ]
        }
      }
    };
    expect(parseHostMessage(bundledUpdate)).not.toBeNull();
    expect(validate(bundledUpdate)).toBe(true);

    // Invalid setCamera payloads rejected by parseHostMessage
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setCamera',
        payload: {
          pose: {
            positionEnu: { east: 0, north: 0, up: 10 },
            forwardEnu: { east: 0, north: 1, up: 0 },
            upEnu: { east: 0, north: 0, up: 1 }
          },
          hfovDeg: 180,
          vfovDeg: 45,
          fovMode: 'hfov',
          projection: 'threePoint',
          verticalShiftRad: 0,
          orthoWidthMeters: 50
        }
      })
    ).toBeNull();

    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setCamera',
        payload: {
          pose: {
            positionEnu: { east: 0, north: 0, up: 10 },
            forwardEnu: { east: 0, north: 1, up: 0 },
            upEnu: { east: 0, north: 0, up: 1 }
          },
          hfovDeg: 70,
          vfovDeg: 45,
          fovMode: 'invalid',
          projection: 'threePoint',
          verticalShiftRad: 0,
          orthoWidthMeters: 50
        }
      })
    ).toBeNull();

    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setCamera',
        payload: {
          pose: {
            positionEnu: { east: 0, north: 0, up: 10 },
            forwardEnu: { east: 0, north: 1, up: 0 },
            upEnu: { east: 0, north: 0, up: 1 }
          },
          hfovDeg: 70,
          vfovDeg: 45,
          fovMode: 'vfov',
          projection: 'threePoint',
          verticalShiftRad: 0,
          orthoWidthMeters: 50,
          preservePosition: true,
          isProjectionOverride: true
        }
      })
    ).not.toBeNull();

    // Invalid setSun payloads rejected by parseHostMessage
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setSun',
        payload: {
          isoUtc: '',
          sourceLabel: 'Jun 21, 14:00',
          isOverride: false
        }
      })
    ).toBeNull();

    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setSun',
        payload: {
          isoUtc: 'not-a-timestamp',
          sourceLabel: 'Jun 21, 14:00',
          isOverride: false
        }
      })
    ).toBeNull();

    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setSun',
        payload: {
          isoUtc: '2026-06-21T18:00:00Z',
          sourceLabel: '',
          isOverride: false
        }
      })
    ).toBeNull();

    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setSun',
        payload: {
          isoUtc: '2026-06-21T19:30:00Z',
          sourceLabel: 'Manual 15:30',
          isOverride: true
        }
      })
    ).toEqual({
      schemaVersion: 1,
      type: 'setSun',
      payload: {
        isoUtc: '2026-06-21T19:30:00Z',
        sourceLabel: 'Manual 15:30',
        isOverride: true
      }
    });

    const overrideCameraMsg = {
      schemaVersion: 1,
      type: 'setCamera',
      payload: {
        pose: {
          positionEnu: { east: 0, north: 0, up: 10 },
          forwardEnu: { east: 0, north: 1, up: 0 },
          upEnu: { east: 0, north: 0, up: 1 }
        },
        hfovDeg: 70,
        vfovDeg: 45,
        fovMode: 'hfov',
        projection: 'twoPoint',
        verticalShiftRad: 0.25,
        orthoWidthMeters: 50,
        preservePosition: true,
        isProjectionOverride: true
      }
    };
    expect(validate(overrideCameraMsg)).toBe(true);
    expect(
      parseHostMessage({
        ...overrideCameraMsg,
        payload: { ...overrideCameraMsg.payload, isProjectionOverride: 'yes' }
      })
    ).toBeNull();

    // requestCameraState requires top-level requestId and empty payload
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'requestCameraState',
        payload: {}
      })
    ).toBeNull();

    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'requestCameraState',
        requestId: 'req-cam-state-1',
        payload: { extra: true }
      })
    ).toBeNull();

    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'requestCameraState',
        requestId: 'req-cam-state-1',
        payload: {}
      })
    ).toEqual({
      schemaVersion: 1,
      type: 'requestCameraState',
      requestId: 'req-cam-state-1',
      payload: {}
    });
  });

  it('creates schema-valid viewer messages', () => {
    const msg = createViewerMessage('tilesStatus', { status: 'loaded' }, 'req-123');
    expect(msg).toEqual({
      schemaVersion: 1,
      type: 'tilesStatus',
      requestId: 'req-123',
      payload: { status: 'loaded' }
    });
    expect(validate(msg)).toBe(true);

    const movedMsg = createViewerMessage('modelMoved', {
      deltaEastMeters: 3.5,
      deltaNorthMeters: -1.25,
      final: false
    });
    expect(validate(movedMsg)).toBe(true);

    const modeMsg = createViewerMessage('interactionModeChanged', { mode: 'drawLotBoundary' });
    expect(validate(modeMsg)).toBe(true);

    const pickModeMsg = createViewerMessage('interactionModeChanged', { mode: 'pickStreetGrade' });
    expect(validate(pickModeMsg)).toBe(true);

    const gradeMsg = createViewerMessage('streetGradePicked', { wgs84EllipsoidHeightMeters: -18.75 });
    expect(validate(gradeMsg)).toBe(true);

    const drawnMsg = createViewerMessage('lotBoundaryDrawn', {
      verticesEnu: [
        { east: 0, north: 0 },
        { east: 10, north: 0 },
        { east: 10, north: 10 }
      ]
    });
    expect(validate(drawnMsg)).toBe(true);

    const cameraChangedMsg = createViewerMessage('cameraChanged', {
      pose: {
        positionEnu: { east: 21.5, north: -28.0, up: 14.25 },
        forwardEnu: { east: 0.25881904510252074, north: 0.9330127018922193, up: -0.25 },
        upEnu: { east: 0.06698729810778066, north: 0.24148145657226705, up: 0.9682458365518543 }
      },
      verticalShiftRad: 0.0,
      orthoWidthMeters: 50.0
    });
    expect(validate(cameraChangedMsg)).toBe(true);

    const cameraStateMsg = createViewerMessage(
      'cameraState',
      {
        pose: {
          positionEnu: { east: 21.5, north: -28.0, up: 14.25 },
          forwardEnu: { east: 0.25881904510252074, north: 0.9330127018922193, up: -0.25 },
          upEnu: { east: 0.06698729810778066, north: 0.24148145657226705, up: 0.9682458365518543 }
        },
        hfovDeg: 70.0,
        vfovDeg: 43.6,
        projection: 'twoPoint',
        verticalShiftRad: 0.25,
        orthoWidthMeters: 50.0
      },
      'req-state-echo'
    );
    expect(validate(cameraStateMsg)).toBe(true);
  });

  it('validates and rejects setSafeFrame payloads for 0x0 and non-viewport presets', () => {
    const viewportZero = {
      schemaVersion: 1,
      type: 'setSafeFrame',
      payload: { enabled: true, targetWidthPx: 0, targetHeightPx: 0, preset: 'viewport' }
    };
    expect(validate(viewportZero)).toBe(true);
    expect(parseHostMessage(viewportZero)).not.toBeNull();

    const disabledZero = {
      schemaVersion: 1,
      type: 'setSafeFrame',
      payload: { enabled: false, targetWidthPx: 0, targetHeightPx: 0, preset: 'custom' }
    };
    expect(validate(disabledZero)).toBe(true);
    expect(parseHostMessage(disabledZero)).not.toBeNull();

    for (const preset of ['custom', 'fullHd', 'ultraHd'] as const) {
      const enabledZero = {
        schemaVersion: 1,
        type: 'setSafeFrame',
        payload: { enabled: true, targetWidthPx: 0, targetHeightPx: 0, preset }
      };
      expect(validate(enabledZero)).toBe(false);
      expect(parseHostMessage(enabledZero)).toBeNull();
    }

    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setSafeFrame',
        payload: { enabled: true, targetWidthPx: 100, targetHeightPx: 1080, preset: 'custom' }
      })
    ).toBeNull();
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'setSafeFrame',
        payload: { enabled: true, targetWidthPx: 1920, targetHeightPx: 1080, preset: 'invalidPreset' }
      })
    ).toBeNull();
  });

  it('validates captureImage and captureResult payloads and rejects invalid captureImage bounds', () => {
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'captureImage',
        payload: { widthPx: 1920, heightPx: 1080, useViewportSize: false, timeoutMs: 15000 }
      })
    ).toBeNull();
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'captureImage',
        requestId: 'req-cap-bad-w',
        payload: { widthPx: 100, heightPx: 1080, useViewportSize: false, timeoutMs: 15000 }
      })
    ).toBeNull();
    expect(
      parseHostMessage({
        schemaVersion: 1,
        type: 'captureImage',
        requestId: 'req-cap-viewport',
        payload: { widthPx: 0, heightPx: 0, useViewportSize: true, timeoutMs: 15000 }
      })
    ).not.toBeNull();

    const captureResultWithWarning = createViewerMessage(
      'captureResult',
      {
        pngBase64: 'iVBORw0KGgo=',
        widthPx: 1920,
        heightPx: 1080,
        tilesTimedOut: true,
        tilesDegraded: false,
        attributionText: 'Map data © Google',
        warningMessage: '3D Tiles timed out; saved best-effort capture.'
      },
      'req-cap-warn'
    );
    expect(validate(captureResultWithWarning)).toBe(true);
  });
});
