// Throwaway Wayfinder #343 Prototype Viewer (CesiumJS 1.145+)
(function () {
  'use strict';

  const state = {
    viewer: null,
    tileset: null,
    revitModel: null,
    anchor: {
      lat: 40.758,
      lon: -73.9855,
      heightEllipsoid: -14.5,
      trueNorthRad: 0
    },
    enuToFixed: null,
    fixedToEnu: null,
    clipMode: 'customShader', // 'customShader' | 'clippingPolygon' | 'clippingPlane' | 'off'
    polygons: [], // [{ pointsEnu: [[e,n],...], baseZMeters: number }]
    activeDrawPoints: [],
    isDrawing: false,
    drawHandler: null,
    drawEntities: [],
    hfovDeg: 70,
    vfovDeg: 45,
    fovMode: 'hfov', // 'hfov' | 'vfov'
    safeFrameRatio: 0, // 0 = off, else width/height
    ssaoStage: null,
    sunLight: null,
    latestCreditsText: 'Google'
  };

  function postToHost(type, payload) {
    const msg = { type, payload: payload || {} };
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(msg);
    } else {
      console.log('[HostMessage]', msg);
    }
  }

  function log(message) {
    postToHost('log', { message });
  }

  function updateAnchorTransforms() {
    const origin = Cesium.Cartesian3.fromDegrees(
      state.anchor.lon,
      state.anchor.lat,
      state.anchor.heightEllipsoid
    );
    state.enuToFixed = Cesium.Transforms.eastNorthUpToFixedFrame(origin);
    state.fixedToEnu = Cesium.Matrix4.inverseTransformation(
      state.enuToFixed,
      new Cesium.Matrix4()
    );
  }

  function enuToEcef(e, n, u) {
    return Cesium.Matrix4.multiplyByPoint(
      state.enuToFixed,
      new Cesium.Cartesian3(e, n, u),
      new Cesium.Cartesian3()
    );
  }

  function ecefToEnu(ecef) {
    return Cesium.Matrix4.multiplyByPoint(
      state.fixedToEnu,
      ecef,
      new Cesium.Cartesian3()
    );
  }

  function enuDirToEcef(e, n, u) {
    return Cesium.Matrix4.multiplyByPointAsVector(
      state.enuToFixed,
      new Cesium.Cartesian3(e, n, u),
      new Cesium.Cartesian3()
    );
  }

  function ecefDirToEnu(ecefDir) {
    return Cesium.Matrix4.multiplyByPointAsVector(
      state.fixedToEnu,
      ecefDir,
      new Cesium.Cartesian3()
    );
  }

  function applyFovToCamera(aspectOverride) {
    if (!state.viewer) return;
    const frustum = state.viewer.camera.frustum;
    if (!(frustum instanceof Cesium.PerspectiveFrustum)) return;

    const canvas = state.viewer.scene.canvas;
    const aspect = (typeof aspectOverride === 'number' && aspectOverride > 0)
      ? aspectOverride
      : (canvas.clientWidth > 0 && canvas.clientHeight > 0
          ? canvas.clientWidth / canvas.clientHeight
          : 16 / 9);

    let cesiumFovRad;
    if (state.fovMode === 'vfov') {
      const vfovRad = Cesium.Math.toRadians(Cesium.Math.clamp(state.vfovDeg, 5, 140));
      cesiumFovRad = aspect >= 1
        ? 2 * Math.atan(Math.tan(vfovRad / 2) * aspect)
        : vfovRad;
    } else {
      const hfovRad = Cesium.Math.toRadians(Cesium.Math.clamp(state.hfovDeg, 10, 140));
      cesiumFovRad = aspect >= 1
        ? hfovRad
        : 2 * Math.atan(Math.tan(hfovRad / 2) / aspect);
    }

    frustum.fov = Cesium.Math.clamp(cesiumFovRad, Cesium.Math.toRadians(5), Cesium.Math.toRadians(170));
    updateSafeFrameOverlay();
  }

  function updateSafeFrameOverlay() {
    const overlay = document.getElementById('safeFrameOverlay');
    if (!state.safeFrameRatio || state.safeFrameRatio <= 0) {
      overlay.style.display = 'none';
      return;
    }

    const vw = window.innerWidth;
    const vh = window.innerHeight;
    if (vw <= 0 || vh <= 0) return;

    const viewRatio = vw / vh;
    let frameW, frameH;
    if (viewRatio > state.safeFrameRatio) {
      frameH = vh;
      frameW = Math.round(vh * state.safeFrameRatio);
    } else {
      frameW = vw;
      frameH = Math.round(vw / state.safeFrameRatio);
    }

    const left = Math.round((vw - frameW) / 2);
    const top = Math.round((vh - frameH) / 2);
    const right = vw - left - frameW;
    const bottom = vh - top - frameH;

    overlay.style.display = 'block';
    const sfTop = document.getElementById('sfTop');
    const sfBottom = document.getElementById('sfBottom');
    const sfLeft = document.getElementById('sfLeft');
    const sfRight = document.getElementById('sfRight');
    const sfBorder = document.getElementById('sfBorder');

    sfTop.style.cssText = `top:0;left:0;right:0;height:${top}px;`;
    sfBottom.style.cssText = `bottom:0;left:0;right:0;height:${bottom}px;`;
    sfLeft.style.cssText = `top:${top}px;bottom:${bottom}px;left:0;width:${left}px;`;
    sfRight.style.cssText = `top:${top}px;bottom:${bottom}px;right:0;width:${right}px;`;
    sfBorder.style.cssText = `top:${top}px;left:${left}px;width:${frameW}px;height:${frameH}px;`;
  }

  function updateAttribution() {
    if (!state.viewer) return;
    const credits = new Set();
    try {
      const display = state.viewer.scene.frameState && state.viewer.scene.frameState.creditDisplay;
      const activeCredits = display && display._currentFrameCredits && display._currentFrameCredits.screenCredits;
      if (activeCredits) {
        for (const entry of activeCredits) {
          const text = entry && entry.credit && entry.credit.html
            ? entry.credit.html.replace(/<[^>]*>/g, ' ').replace(/\s+/g, ' ').trim()
            : '';
          if (text) credits.add(text);
        }
      }
      if (credits.size === 0 && state.tileset && state.tileset.asset && state.tileset.asset.copyright) {
        credits.add(String(state.tileset.asset.copyright));
      }
    } catch (_) {
      // ignore transient frameState read
    }

    const joined = credits.size > 0 ? Array.from(credits).join(' | ') : 'Map data © Google';
    state.latestCreditsText = joined;
    document.getElementById('copyrightText').textContent = joined;
  }

  function clearClipping() {
    if (!state.tileset) return;
    state.tileset.customShader = undefined;
    state.tileset.clippingPolygons = undefined;
    state.tileset.clippingPlanes = undefined;
  }

  function buildCustomShaderClip(polygons) {
    // Generate valid WebGL2 GLSL directly from polygon ENU vertices (avoids IVEC4/uniform-array limitations)
    const f = (n) => Number.isFinite(n) ? n.toFixed(4) : '0.0';
    const checks = [];
    for (let p = 0; p < polygons.length; p++) {
      const poly = polygons[p];
      const pts = poly.pointsEnu || [];
      if (pts.length < 3) continue;
      const baseZ = typeof poly.baseZMeters === 'number' ? poly.baseZMeters : 1.0;

      const edgeLines = [];
      for (let i = 0; i < pts.length; i++) {
        const j = (i + pts.length - 1) % pts.length;
        const xi = f(pts[i][0]);
        const yi = f(pts[i][1]);
        const xj = f(pts[j][0]);
        const yj = f(pts[j][1]);
        edgeLines.push(
          `if (((${yi} > pt.y) != (${yj} > pt.y)) && (pt.x < (${xj} - ${xi}) * (pt.y - ${yi}) / ((${yj} - ${yi}) + 1e-9) + ${xi})) inside = !inside;`
        );
      }

      checks.push(`
        if (enuPos.z > ${f(baseZ)}) {
          bool inside = false;
          ${edgeLines.join('\n          ')}
          if (inside) discard;
        }
      `);
    }

    return new Cesium.CustomShader({
      uniforms: {
        u_fixedToEnu: {
          type: Cesium.UniformType.MAT4,
          value: state.fixedToEnu
        }
      },
      fragmentShaderText: `
        void fragmentMain(FragmentInput fsInput, inout czm_modelMaterial material) {
          vec4 enuPos = u_fixedToEnu * vec4(fsInput.attributes.positionWC, 1.0);
          vec2 pt = enuPos.xy;
          ${checks.join('\n          ')}
        }
      `
    });
  }

  function applyClipping() {
    if (!state.tileset) return;
    clearClipping();

    const validPolys = state.polygons.filter(p => Array.isArray(p.pointsEnu) && p.pointsEnu.length >= 3);
    if (state.clipMode === 'off' || validPolys.length === 0) {
      log(`Clipping: ${state.clipMode} (${validPolys.length} polygons)`);
      return;
    }

    try {
      if (state.clipMode === 'customShader') {
        state.tileset.customShader = buildCustomShaderClip(validPolys);
        log(`Applied CustomShader multi-polygon clip (${validPolys.length} polygons).`);
      } else if (state.clipMode === 'clippingPolygon') {
        const clippingPolygons = validPolys.map(poly => {
          const positions = poly.pointsEnu.map(([e, n]) => enuToEcef(e, n, poly.baseZMeters || 0));
          return new Cesium.ClippingPolygon({ positions });
        });
        state.tileset.clippingPolygons = new Cesium.ClippingPolygonCollection({
          polygons: clippingPolygons,
          inverse: false
        });
        log(`Applied ClippingPolygonCollection (${clippingPolygons.length} polygons).`);
      } else if (state.clipMode === 'clippingPlane') {
        const poly = validPolys[0];
        const pts = poly.pointsEnu;
        const baseZ = typeof poly.baseZMeters === 'number' ? poly.baseZMeters : 1.0;

        let cx = 0, cy = 0;
        for (const [e, n] of pts) {
          cx += e;
          cy += n;
        }
        cx /= pts.length;
        cy /= pts.length;

        const upLocal = new Cesium.Cartesian3(0, 0, 1);
        const planes = [];
        for (let i = 0; i < pts.length; i++) {
          const p0 = new Cesium.Cartesian3(pts[i][0] - cx, pts[i][1] - cy, 0);
          const p1 = new Cesium.Cartesian3(pts[(i + 1) % pts.length][0] - cx, pts[(i + 1) % pts.length][1] - cy, 0);
          const edge = Cesium.Cartesian3.subtract(p1, p0, new Cesium.Cartesian3());
          let normal = Cesium.Cartesian3.cross(upLocal, edge, new Cesium.Cartesian3());
          normal = Cesium.Cartesian3.normalize(normal, normal);
          if (Cesium.Cartesian3.dot(normal, p0) < 0) {
            Cesium.Cartesian3.negate(normal, normal);
          }
          const plane = Cesium.Plane.fromPointNormal(p0, normal);
          planes.push(Cesium.ClippingPlane.fromPlane(plane));
        }
        planes.push(new Cesium.ClippingPlane(new Cesium.Cartesian3(0, 0, -1), 0.0));

        const localOrigin = enuToEcef(cx, cy, baseZ);
        const localEnu = Cesium.Transforms.eastNorthUpToFixedFrame(localOrigin);
        const invTilesetOrigin = Cesium.Matrix4.inverse(
          state.tileset.clippingPlanesOriginMatrix,
          new Cesium.Matrix4()
        );
        const collectionModelMatrix = Cesium.Matrix4.multiply(
          invTilesetOrigin,
          localEnu,
          new Cesium.Matrix4()
        );

        state.tileset.clippingPlanes = new Cesium.ClippingPlaneCollection({
          planes,
          modelMatrix: collectionModelMatrix,
          unionClippingRegions: false,
          edgeWidth: 0.0
        });
        log(`Applied ClippingPlaneCollection (5+ planes on polygon 0, baseZ=${baseZ}m).`);
      }
    } catch (err) {
      log(`Clipping error (${state.clipMode}): ${err.message || err}`);
    }
  }

  function refreshDrawVisuals() {
    if (!state.viewer) return;
    for (const ent of state.drawEntities) {
      state.viewer.entities.remove(ent);
    }
    state.drawEntities = [];

    for (const poly of state.polygons) {
      if (!poly.pointsEnu || poly.pointsEnu.length < 3) continue;
      const positions = poly.pointsEnu.map(([e, n]) => enuToEcef(e, n, (poly.baseZMeters || 0) + 0.5));
      positions.push(positions[0]);
      state.drawEntities.push(state.viewer.entities.add({
        polyline: {
          positions,
          width: 2.5,
          material: Cesium.Color.LIME.withAlpha(0.85)
        }
      }));
    }

    if (state.activeDrawPoints.length > 0) {
      const pts = state.activeDrawPoints.map(([e, n, u]) => enuToEcef(e, n, u + 0.3));
      state.drawEntities.push(state.viewer.entities.add({
        polyline: {
          positions: pts,
          width: 2.5,
          material: Cesium.Color.CYAN
        }
      }));
    }
  }

  function setDrawingMode(enabled, baseZMeters) {
    if (!state.viewer) return;
    state.isDrawing = enabled;
    document.getElementById('drawBanner').style.display = enabled ? 'block' : 'none';

    if (state.drawHandler) {
      state.drawHandler.destroy();
      state.drawHandler = null;
    }

    if (!enabled) {
      state.activeDrawPoints = [];
      refreshDrawVisuals();
      return;
    }

    state.activeDrawPoints = [];
    const handler = new Cesium.ScreenSpaceEventHandler(state.viewer.scene.canvas);
    state.drawHandler = handler;

    handler.setInputAction((movement) => {
      const picked = state.viewer.scene.pickPosition(movement.position);
      if (!picked) {
        log('Pick missed 3D Tiles surface.');
        return;
      }
      const enu = ecefToEnu(picked);
      state.activeDrawPoints.push([enu.x, enu.y, enu.z]);
      refreshDrawVisuals();
    }, Cesium.ScreenSpaceEventType.LEFT_CLICK);

    const finishPoly = () => {
      if (state.activeDrawPoints.length >= 3) {
        const pts2d = state.activeDrawPoints.map(([e, n]) => [e, n]);
        state.polygons.push({
          pointsEnu: pts2d,
          baseZMeters: typeof baseZMeters === 'number' ? baseZMeters : 1.0
        });
        log(`Added lot polygon #${state.polygons.length} (${pts2d.length} vertices).`);
        applyClipping();
        postToHost('polygonsChanged', { count: state.polygons.length });
      }
      setDrawingMode(false);
    };

    handler.setInputAction(finishPoly, Cesium.ScreenSpaceEventType.RIGHT_CLICK);
    handler.setInputAction(finishPoly, Cesium.ScreenSpaceEventType.LEFT_DOUBLE_CLICK);
  }

  async function initViewer(payload) {
    const apiKey = payload.apiKey;
    if (!apiKey) {
      log('ERROR: No Google Maps API key provided to viewer.');
      return;
    }

    if (payload.anchor) {
      state.anchor = { ...state.anchor, ...payload.anchor };
    }
    updateAnchorTransforms();

    Cesium.Ion.defaultAccessToken = '';
    Cesium.RequestScheduler.throttleRequests = true;
    Cesium.RequestScheduler.maximumRequests = 96;
    Cesium.RequestScheduler.maximumRequestsPerServer = 96;
    Cesium.RequestScheduler.priorityHeapLength = 250;

    const viewer = new Cesium.Viewer('cesiumContainer', {
      imageryProvider: false,
      baseLayerPicker: false,
      geocoder: false,
      homeButton: false,
      sceneModePicker: false,
      navigationHelpButton: false,
      animation: false,
      timeline: false,
      fullscreenButton: false,
      infoBox: false,
      selectionIndicator: false,
      skyBox: false,
      globe: false,
      shadows: true,
      requestRenderMode: false,
      contextOptions: {
        webgl: {
          preserveDrawingBuffer: true,
          antialias: true,
          powerPreference: 'high-performance'
        }
      }
    });

    state.viewer = viewer;
    const scene = viewer.scene;
    scene.skyAtmosphere = new Cesium.SkyAtmosphere();
    scene.backgroundColor = Cesium.Color.fromCssColorString('#5b8bd9');
    scene.highDynamicRange = false;
    scene.msaaSamples = 4;
    scene.postProcessStages.fxaa.enabled = true;
    scene.fog.enabled = false;

    // Khronos PBR Neutral tone mapping (ADR 0033)
    if (Cesium.Tonemapper && Cesium.Tonemapper.PBR_NEUTRAL !== undefined) {
      scene.postProcessStages.tonemapper = Cesium.Tonemapper.PBR_NEUTRAL;
      log('Tone mapping: Khronos PBR Neutral enabled.');
    } else {
      log('Tone mapping: Tonemapper.PBR_NEUTRAL unavailable in this build.');
    }

    // Sun DirectionalLight + IBL + SSAO
    state.sunLight = new Cesium.DirectionalLight({
      direction: new Cesium.Cartesian3(0.45, -0.55, -0.70),
      intensity: 2.2
    });
    scene.light = state.sunLight;

    if (scene.postProcessStages.ambientOcclusion) {
      state.ssaoStage = scene.postProcessStages.ambientOcclusion;
      state.ssaoStage.enabled = true;
    }

    const rootUrl = `https://tile.googleapis.com/v1/3dtiles/root.json?key=${encodeURIComponent(apiKey)}`;
    const tileset = await Cesium.Cesium3DTileset.fromUrl(rootUrl, {
      showCreditsOnScreen: false,
      maximumScreenSpaceError: 2.5,
      cacheBytes: 2800 * 1024 * 1024,
      maximumCacheOverflowBytes: 512 * 1024 * 1024,
      dynamicScreenSpaceError: false,
      foveatedScreenSpaceError: false,
      cullRequestsWhileMoving: false,
      preloadWhenHidden: false,
      skipLevelOfDetail: false,
      loadSiblings: true
    });

    state.tileset = tileset;
    scene.primitives.add(tileset);
    scene.postRender.addEventListener(updateAttribution);
    window.addEventListener('resize', applyFovToCamera);

    setupNavigation(viewer);
    applyFovToCamera();
    flyToAnchor();
    log(`CesiumJS ${Cesium.VERSION || '1.145+'} initialized with Google 3D Tiles.`);
    postToHost('initialized', { cesiumVersion: Cesium.VERSION || 'unknown' });
  }

  function setupNavigation(viewer) {
    const scene = viewer.scene;
    const canvas = scene.canvas;
    scene.screenSpaceCameraController.enableInputs = false;

    const nav = {
      mode: null, // 'orbit' | 'look' | 'pan'
      pivotEcef: null,
      lastX: 0,
      lastY: 0,
      keys: new Set(),
      lastTickMs: performance.now()
    };

    function getAnchorUpEcef() {
      return Cesium.Cartesian3.normalize(enuDirToEcef(0, 0, 1), new Cesium.Cartesian3());
    }

    function getPivotOrAnchor(screenPos) {
      if (screenPos) {
        try {
          const picked = scene.pickPosition(screenPos);
          if (picked && Cesium.Cartesian3.magnitude(picked) > 1000) {
            return picked;
          }
        } catch (_) {
          // ignore pick failure
        }
      }
      return enuToEcef(0, 0, 0);
    }

    function rotateVectorAroundAxis(vec, axis, angleRad) {
      const q = Cesium.Quaternion.fromAxisAngle(axis, angleRad);
      const m = Cesium.Matrix3.fromQuaternion(q);
      return Cesium.Matrix3.multiplyByVector(m, vec, new Cesium.Cartesian3());
    }

    function rotateCameraAngles(cam, yawRad, pitchRad, pivotOrNull) {
      const worldUp = getAnchorUpEcef();
      let dir = Cesium.Cartesian3.clone(cam.directionWC);
      let up = Cesium.Cartesian3.clone(cam.upWC);
      let pos = Cesium.Cartesian3.clone(cam.positionWC);

      // Yaw around local ENU +Z
      if (Math.abs(yawRad) > 1e-7) {
        dir = rotateVectorAroundAxis(dir, worldUp, yawRad);
        up = rotateVectorAroundAxis(up, worldUp, yawRad);
        if (pivotOrNull) {
          const offset = Cesium.Cartesian3.subtract(pos, pivotOrNull, new Cesium.Cartesian3());
          const rotOffset = rotateVectorAroundAxis(offset, worldUp, yawRad);
          pos = Cesium.Cartesian3.add(pivotOrNull, rotOffset, new Cesium.Cartesian3());
        }
      }

      // Pitch around camera right, clamped away from vertical poles
      if (Math.abs(pitchRad) > 1e-7) {
        const right = Cesium.Cartesian3.normalize(
          Cesium.Cartesian3.cross(dir, up, new Cesium.Cartesian3()),
          new Cesium.Cartesian3()
        );
        const newDir = rotateVectorAroundAxis(dir, right, pitchRad);
        const dotUp = Cesium.Cartesian3.dot(Cesium.Cartesian3.normalize(newDir, new Cesium.Cartesian3()), worldUp);
        if (Math.abs(dotUp) < 0.992) {
          dir = newDir;
          up = Cesium.Cartesian3.normalize(
            Cesium.Cartesian3.cross(right, dir, new Cesium.Cartesian3()),
            new Cesium.Cartesian3()
          );
          if (pivotOrNull) {
            const offset = Cesium.Cartesian3.subtract(pos, pivotOrNull, new Cesium.Cartesian3());
            const rotOffset = rotateVectorAroundAxis(offset, right, pitchRad);
            pos = Cesium.Cartesian3.add(pivotOrNull, rotOffset, new Cesium.Cartesian3());
          }
        }
      }

      cam.setView({
        destination: pos,
        orientation: {
          direction: Cesium.Cartesian3.normalize(dir, new Cesium.Cartesian3()),
          up: Cesium.Cartesian3.normalize(up, new Cesium.Cartesian3())
        }
      });
    }

    const handler = new Cesium.ScreenSpaceEventHandler(canvas);

    function startDrag(mode, pos) {
      if (state.isDrawing) return;
      nav.mode = mode;
      nav.lastX = pos.x;
      nav.lastY = pos.y;
      nav.pivotEcef = getPivotOrAnchor(pos);
    }

    function endDrag() {
      nav.mode = null;
      nav.pivotEcef = null;
    }

    handler.setInputAction((e) => startDrag('orbit', e.position), Cesium.ScreenSpaceEventType.LEFT_DOWN);
    handler.setInputAction((e) => startDrag('pan', e.position), Cesium.ScreenSpaceEventType.LEFT_DOWN, Cesium.KeyboardEventModifier.SHIFT);
    handler.setInputAction((e) => startDrag('look', e.position), Cesium.ScreenSpaceEventType.RIGHT_DOWN);
    handler.setInputAction((e) => startDrag('pan', e.position), Cesium.ScreenSpaceEventType.MIDDLE_DOWN);

    handler.setInputAction(endDrag, Cesium.ScreenSpaceEventType.LEFT_UP);
    handler.setInputAction(endDrag, Cesium.ScreenSpaceEventType.LEFT_UP, Cesium.KeyboardEventModifier.SHIFT);
    handler.setInputAction(endDrag, Cesium.ScreenSpaceEventType.RIGHT_UP);
    handler.setInputAction(endDrag, Cesium.ScreenSpaceEventType.MIDDLE_UP);

    handler.setInputAction((movement) => {
      if (!nav.mode || state.isDrawing) return;
      const dx = movement.endPosition.x - nav.lastX;
      const dy = movement.endPosition.y - nav.lastY;
      nav.lastX = movement.endPosition.x;
      nav.lastY = movement.endPosition.y;

      const cam = viewer.camera;
      if (nav.mode === 'orbit') {
        rotateCameraAngles(cam, -dx * 0.005, -dy * 0.005, nav.pivotEcef);
      } else if (nav.mode === 'look') {
        rotateCameraAngles(cam, -dx * 0.004, -dy * 0.004, null);
      } else if (nav.mode === 'pan') {
        const pivot = nav.pivotEcef || enuToEcef(0, 0, 0);
        const dist = Math.max(10, Cesium.Cartesian3.distance(cam.positionWC, pivot));
        const scale = dist * 0.0015;
        const right = cam.rightWC;
        const up = cam.upWC;
        const delta = Cesium.Cartesian3.add(
          Cesium.Cartesian3.multiplyByScalar(right, -dx * scale, new Cesium.Cartesian3()),
          Cesium.Cartesian3.multiplyByScalar(up, dy * scale, new Cesium.Cartesian3()),
          new Cesium.Cartesian3()
        );
        cam.setView({
          destination: Cesium.Cartesian3.add(cam.positionWC, delta, new Cesium.Cartesian3()),
          orientation: { direction: cam.directionWC, up: cam.upWC }
        });
      }
    }, Cesium.ScreenSpaceEventType.MOUSE_MOVE);

    handler.setInputAction((wheelDelta) => {
      if (state.isDrawing) return;
      const cam = viewer.camera;
      const pivot = getPivotOrAnchor(null);
      const dist = Math.max(5, Cesium.Cartesian3.distance(cam.positionWC, pivot));
      const notch = Math.sign(wheelDelta) * Math.min(400, Math.max(1.5, dist * 0.14));
      const move = Cesium.Cartesian3.multiplyByScalar(cam.directionWC, notch, new Cesium.Cartesian3());
      cam.setView({
        destination: Cesium.Cartesian3.add(cam.positionWC, move, new Cesium.Cartesian3()),
        orientation: { direction: cam.directionWC, up: cam.upWC }
      });
    }, Cesium.ScreenSpaceEventType.WHEEL);

    window.addEventListener('keydown', (e) => {
      if (e.target && (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA')) return;
      nav.keys.add(e.code);
    });
    window.addEventListener('keyup', (e) => {
      nav.keys.delete(e.code);
    });
    window.addEventListener('blur', () => nav.keys.clear());

    scene.preRender.addEventListener(() => {
      const now = performance.now();
      const dt = Math.min(0.1, (now - nav.lastTickMs) / 1000.0);
      nav.lastTickMs = now;
      if (nav.keys.size === 0 || state.isDrawing) return;

      const cam = viewer.camera;
      const speed = (nav.keys.has('ShiftLeft') || nav.keys.has('ShiftRight')) ? 120.0 : 30.0;
      const step = speed * dt;
      let move = new Cesium.Cartesian3(0, 0, 0);

      if (nav.keys.has('KeyW') || nav.keys.has('ArrowUp')) {
        move = Cesium.Cartesian3.add(move, Cesium.Cartesian3.multiplyByScalar(cam.directionWC, step, new Cesium.Cartesian3()), new Cesium.Cartesian3());
      }
      if (nav.keys.has('KeyS') || nav.keys.has('ArrowDown')) {
        move = Cesium.Cartesian3.add(move, Cesium.Cartesian3.multiplyByScalar(cam.directionWC, -step, new Cesium.Cartesian3()), new Cesium.Cartesian3());
      }
      if (nav.keys.has('KeyD') || nav.keys.has('ArrowRight')) {
        move = Cesium.Cartesian3.add(move, Cesium.Cartesian3.multiplyByScalar(cam.rightWC, step, new Cesium.Cartesian3()), new Cesium.Cartesian3());
      }
      if (nav.keys.has('KeyA') || nav.keys.has('ArrowLeft')) {
        move = Cesium.Cartesian3.add(move, Cesium.Cartesian3.multiplyByScalar(cam.rightWC, -step, new Cesium.Cartesian3()), new Cesium.Cartesian3());
      }
      if (nav.keys.has('KeyE')) {
        move = Cesium.Cartesian3.add(move, Cesium.Cartesian3.multiplyByScalar(getAnchorUpEcef(), step, new Cesium.Cartesian3()), new Cesium.Cartesian3());
      }
      if (nav.keys.has('KeyQ')) {
        move = Cesium.Cartesian3.add(move, Cesium.Cartesian3.multiplyByScalar(getAnchorUpEcef(), -step, new Cesium.Cartesian3()), new Cesium.Cartesian3());
      }

      if (Cesium.Cartesian3.magnitudeSquared(move) > 0) {
        cam.setView({
          destination: Cesium.Cartesian3.add(cam.positionWC, move, new Cesium.Cartesian3()),
          orientation: { direction: cam.directionWC, up: cam.upWC }
        });
      }
    });
  }

  function flyToAnchor() {
    if (!state.viewer) return;
    const dest = enuToEcef(-120, -160, 180);
    const target = enuToEcef(0, 0, 15);
    const dir = Cesium.Cartesian3.normalize(
      Cesium.Cartesian3.subtract(target, dest, new Cesium.Cartesian3()),
      new Cesium.Cartesian3()
    );
    const up = enuDirToEcef(0, 0, 1);
    state.viewer.camera.setView({
      destination: dest,
      orientation: { direction: dir, up }
    });
  }

  async function snapHeightToTiles() {
    if (!state.viewer || !state.tileset) {
      log('Tileset not ready for height snap.');
      return;
    }

    const probe = Cesium.Cartesian3.fromDegrees(
      state.anchor.lon,
      state.anchor.lat,
      state.anchor.heightEllipsoid + 500
    );

    let clamped = null;
    if (typeof state.viewer.scene.clampToHeightMostDetailed === 'function') {
      const res = await state.viewer.scene.clampToHeightMostDetailed([probe]);
      if (res && res[0]) clamped = res[0];
    }

    if (!clamped && typeof state.viewer.scene.sampleHeightMostDetailed === 'function') {
      const carto = Cesium.Cartographic.fromDegrees(state.anchor.lon, state.anchor.lat);
      const res = await state.viewer.scene.sampleHeightMostDetailed([carto]);
      if (res && res[0] && typeof res[0].height === 'number') {
        clamped = Cesium.Cartesian3.fromRadians(res[0].longitude, res[0].latitude, res[0].height);
      }
    }

    if (!clamped) {
      log('Height snap could not sample 3D Tiles at anchor (ensure tiles at anchor are visible).');
      return;
    }

    const carto = Cesium.Cartographic.fromCartesian(clamped);
    state.anchor.heightEllipsoid = carto.height;
    updateAnchorTransforms();
    refreshDrawVisuals();
    applyClipping();

    if (state.revitModel) {
      const rot = Cesium.Matrix3.fromRotationZ(state.anchor.trueNorthRad || 0);
      const rotMat = Cesium.Matrix4.fromRotationTranslation(rot);
      state.revitModel.modelMatrix = Cesium.Matrix4.multiply(
        state.enuToFixed,
        rotMat,
        new Cesium.Matrix4()
      );
    }

    log(`Snapped anchor height to 3D Tiles surface: ${carto.height.toFixed(2)} m (WGS84 ellipsoid).`);
    postToHost('heightSnapped', { heightEllipsoid: carto.height });
  }

  async function loadModel(payload) {
    if (!state.viewer) return;
    if (payload.anchor) {
      state.anchor = { ...state.anchor, ...payload.anchor };
      updateAnchorTransforms();
      refreshDrawVisuals();
      applyClipping();
    }

    if (state.revitModel) {
      state.viewer.scene.primitives.remove(state.revitModel);
      state.revitModel = null;
    }

    const rot = Cesium.Matrix3.fromRotationZ(state.anchor.trueNorthRad || 0);
    const rotMat = Cesium.Matrix4.fromRotationTranslation(rot);
    const modelMatrix = Cesium.Matrix4.multiply(
      state.enuToFixed,
      rotMat,
      new Cesium.Matrix4()
    );

    const model = await Cesium.Model.fromGltfAsync({
      url: payload.url,
      modelMatrix,
      upAxis: Cesium.Axis.Y,
      forwardAxis: Cesium.Axis.X,
      shadows: Cesium.ShadowMode.ENABLED
    });
    state.revitModel = model;
    state.viewer.scene.primitives.add(model);
    log(`Loaded Revit GLB: ${payload.url}`);
  }

  function setCameraFromRevit(payload) {
    if (!state.viewer) return;
    const eye = enuToEcef(payload.eyeEnu[0], payload.eyeEnu[1], payload.eyeEnu[2]);
    const dir = Cesium.Cartesian3.normalize(
      enuDirToEcef(payload.forwardEnu[0], payload.forwardEnu[1], payload.forwardEnu[2]),
      new Cesium.Cartesian3()
    );
    const up = Cesium.Cartesian3.normalize(
      enuDirToEcef(payload.upEnu[0], payload.upEnu[1], payload.upEnu[2]),
      new Cesium.Cartesian3()
    );

    if (typeof payload.hfovDeg === 'number') state.hfovDeg = payload.hfovDeg;
    if (typeof payload.vfovDeg === 'number') state.vfovDeg = payload.vfovDeg;
    if (payload.fovMode) state.fovMode = payload.fovMode;

    applyFovToCamera();
    state.viewer.camera.setView({
      destination: eye,
      orientation: { direction: dir, up }
    });
    log(`Camera synced from Revit View3D (HFOV=${state.hfovDeg.toFixed(1)}°, mode=${state.fovMode}).`);
  }

  function sendCameraStateToHost() {
    if (!state.viewer) return;
    const cam = state.viewer.camera;
    const eyeEnu = ecefToEnu(cam.positionWC);
    const fwdEnu = Cesium.Cartesian3.normalize(ecefDirToEnu(cam.directionWC), new Cesium.Cartesian3());
    const upEnu = Cesium.Cartesian3.normalize(ecefDirToEnu(cam.upWC), new Cesium.Cartesian3());

    const canvas = state.viewer.scene.canvas;
    const aspect = canvas.clientWidth > 0 && canvas.clientHeight > 0
      ? canvas.clientWidth / canvas.clientHeight
      : 16 / 9;

    const frustum = cam.frustum;
    let hfovDeg = state.hfovDeg;
    let vfovDeg = state.vfovDeg;
    if (frustum instanceof Cesium.PerspectiveFrustum) {
      const fov = frustum.fov;
      if (aspect >= 1) {
        hfovDeg = Cesium.Math.toDegrees(fov);
        vfovDeg = Cesium.Math.toDegrees(2 * Math.atan(Math.tan(fov / 2) / aspect));
      } else {
        vfovDeg = Cesium.Math.toDegrees(fov);
        hfovDeg = Cesium.Math.toDegrees(2 * Math.atan(Math.tan(fov / 2) * aspect));
      }
    }

    postToHost('cameraState', {
      eyeEnu: [eyeEnu.x, eyeEnu.y, eyeEnu.z],
      forwardEnu: [fwdEnu.x, fwdEnu.y, fwdEnu.z],
      upEnu: [upEnu.x, upEnu.y, upEnu.z],
      hfovDeg,
      vfovDeg,
      aspectRatio: aspect
    });
  }

  function waitForTilesSettled(timeoutMs = 15000) {
    return new Promise((resolve) => {
      if (!state.viewer || !state.tileset) {
        resolve();
        return;
      }
      const start = performance.now();
      let stable = 0;
      const removeListener = state.viewer.scene.postRender.addEventListener(() => {
        const elapsed = performance.now() - start;
        const stats = state.tileset._statistics || {};
        const pending = (stats.numberOfPendingRequests || 0) + (stats.numberOfTilesProcessing || 0);
        if (pending === 0 && state.tileset.tilesLoaded) {
          stable++;
        } else {
          stable = 0;
        }
        if (stable >= 10 || elapsed >= timeoutMs) {
          removeListener();
          resolve();
        }
      });
    });
  }

  async function captureImage(payload) {
    if (!state.viewer) return;
    const start = performance.now();
    const container = document.getElementById('cesiumContainer');
    const prevWidth = container.style.width;
    const prevHeight = container.style.height;

    const gl = state.viewer.scene.context._gl;
    const maxRb = gl ? gl.getParameter(gl.MAX_RENDERBUFFER_SIZE) : 4096;
    const maxDim = Math.min(maxRb || 4096, 4096);

    const targetW = payload.width > 0 ? Math.min(payload.width, maxDim) : container.clientWidth;
    const targetH = payload.height > 0 ? Math.min(payload.height, maxDim) : container.clientHeight;

    const captureVeil = document.getElementById('captureOverlay');
    captureVeil.style.display = 'flex';

    try {
      if (payload.width > 0 && payload.height > 0) {
        container.style.width = `${targetW}px`;
        container.style.height = `${targetH}px`;
        state.viewer.resize();
        applyFovToCamera(targetW / targetH);
      }

      await waitForTilesSettled(12000);
      state.viewer.scene.render();

      const webglCanvas = state.viewer.scene.canvas;
      const outCanvas = document.createElement('canvas');
      outCanvas.width = webglCanvas.width;
      outCanvas.height = webglCanvas.height;
      const ctx = outCanvas.getContext('2d');
      ctx.drawImage(webglCanvas, 0, 0);

      // Composite compliant Google Maps badge + copyright bar
      const pad = 14;
      const badgeFontSize = Math.max(17, Math.round(outCanvas.height * 0.018));
      const creditFontSize = Math.max(11, Math.round(outCanvas.height * 0.011));
      ctx.font = `700 ${badgeFontSize}px "Segoe UI", Arial, sans-serif`;
      ctx.textBaseline = 'bottom';
      ctx.shadowColor = 'rgba(0,0,0,0.85)';
      ctx.shadowBlur = 4;
      ctx.fillStyle = '#ffffff';
      const yBottom = outCanvas.height - pad;
      ctx.fillText('Google Maps', pad, yBottom);

      const badgeWidth = ctx.measureText('Google Maps').width;
      ctx.shadowBlur = 0;
      ctx.font = `400 ${creditFontSize}px "Segoe UI", Arial, sans-serif`;
      const creditX = pad + badgeWidth + 12;
      const creditText = state.latestCreditsText || 'Map data © Google';
      const maxCreditW = Math.max(100, outCanvas.width - creditX - pad - 12);
      ctx.fillStyle = 'rgba(0,0,0,0.55)';
      const textW = Math.min(ctx.measureText(creditText).width + 12, maxCreditW);
      ctx.fillRect(creditX - 6, yBottom - creditFontSize - 6, textW, creditFontSize + 8);
      ctx.fillStyle = '#f2f2f2';
      ctx.fillText(creditText, creditX, yBottom - 2, maxCreditW - 12);

      const dataUrl = outCanvas.toDataURL('image/png');
      const elapsedMs = Math.round(performance.now() - start);
      postToHost('captureResult', {
        dataUrl,
        width: outCanvas.width,
        height: outCanvas.height,
        elapsedMs,
        credits: creditText
      });
    } finally {
      captureVeil.style.display = 'none';
      container.style.width = prevWidth;
      container.style.height = prevHeight;
      state.viewer.resize();
      applyFovToCamera();
    }
  }

  function handleHostMessage(event) {
    const msg = typeof event.data === 'string' ? JSON.parse(event.data) : event.data;
    if (!msg || !msg.type) return;
    const p = msg.payload || {};

    switch (msg.type) {
      case 'init':
        initViewer(p).catch(err => log(`Init error: ${err.message || err}`));
        break;
      case 'updateAnchor':
        state.anchor = { ...state.anchor, ...p };
        updateAnchorTransforms();
        refreshDrawVisuals();
        applyClipping();
        flyToAnchor();
        break;
      case 'flyToAnchor':
        flyToAnchor();
        break;
      case 'snapHeightToTiles':
        snapHeightToTiles().catch(err => log(`Height snap error: ${err.message || err}`));
        break;
      case 'loadModel':
        loadModel(p).catch(err => log(`LoadModel error: ${err.message || err}`));
        break;
      case 'setClipMode':
        state.clipMode = p.mode || 'customShader';
        if (typeof p.baseZMeters === 'number') {
          for (const poly of state.polygons) {
            poly.baseZMeters = p.baseZMeters;
          }
        }
        applyClipping();
        break;
      case 'startDrawPolygon':
        setDrawingMode(true, p.baseZMeters);
        break;
      case 'clearPolygons':
        state.polygons = [];
        setDrawingMode(false);
        applyClipping();
        postToHost('polygonsChanged', { count: 0 });
        break;
      case 'setFov':
        if (typeof p.hfovDeg === 'number') state.hfovDeg = p.hfovDeg;
        if (typeof p.fovMode === 'string') state.fovMode = p.fovMode;
        applyFovToCamera();
        break;
      case 'setSafeFrame':
        state.safeFrameRatio = typeof p.ratio === 'number' ? p.ratio : 0;
        updateSafeFrameOverlay();
        break;
      case 'setRenderOptions':
        if (state.viewer) {
          state.viewer.shadows = Boolean(p.shadows);
          if (state.ssaoStage) state.ssaoStage.enabled = Boolean(p.ssao);
        }
        break;
      case 'setCameraFromRevit':
        setCameraFromRevit(p);
        break;
      case 'getCamera':
        sendCameraStateToHost();
        break;
      case 'captureImage':
        captureImage(p).catch(err => log(`Capture error: ${err.message || err}`));
        break;
    }
  }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', handleHostMessage);
    postToHost('ready', {});
  } else {
    window.addEventListener('message', handleHostMessage);
  }
})();
