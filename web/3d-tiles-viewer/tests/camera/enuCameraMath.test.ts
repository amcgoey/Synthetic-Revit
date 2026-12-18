import { describe, expect, it } from 'vitest';
import {
  PLAN_VIEW_PITCH_RAD,
  computeFlyToBoundingSphere,
  computePlanViewPose,
  computeResetNorthPose,
  computeSpeedMultiplier,
  computeTeleportPose,
  dollyAlongView,
  flyStepEnu,
  forwardFromHeadingPitch,
  freeLook,
  orbitAroundTarget,
  orbitPoseAroundPivot,
  panInCameraPlane
} from '../../src/camera/enuCameraMath';

const DEG_TO_RAD = Math.PI / 180;

describe('enuCameraMath', () => {
  it('maps heading 0 pitch 0 to ENU North (0, 1, 0) and heading 90° to East (1, 0, 0)', () => {
    const north = forwardFromHeadingPitch(0, 0);
    expect(north.east).toBeCloseTo(0, 6);
    expect(north.north).toBeCloseTo(1, 6);
    expect(north.up).toBeCloseTo(0, 6);

    const east = forwardFromHeadingPitch(90 * DEG_TO_RAD, 0);
    expect(east.east).toBeCloseTo(1, 6);
    expect(east.north).toBeCloseTo(0, 6);
    expect(east.up).toBeCloseTo(0, 6);
  });

  it('clamps setPlanView pitch to -89.5° while preserving target, heading, and range', () => {
    const target = { east: 10, north: 20, up: 5 };
    const heading = 42 * DEG_TO_RAD;
    const range = 100;

    const pose = computePlanViewPose(target, heading, range);

    expect(pose.pitchRad).toBeCloseTo(-89.5 * DEG_TO_RAD, 6);
    expect(pose.pitchRad).toBe(PLAN_VIEW_PITCH_RAD);
    expect(pose.headingRad).toBeCloseTo(heading, 6);

    const dx = target.east - pose.position.east;
    const dy = target.north - pose.position.north;
    const dz = target.up - pose.position.up;
    expect(Math.hypot(dx, dy, dz)).toBeCloseTo(range, 5);
  });

  it('resets heading to 0 (North) while preserving target, pitch, and range', () => {
    const target = { east: -15, north: 30, up: 12 };
    const pitch = -35 * DEG_TO_RAD;
    const range = 80;

    const pose = computeResetNorthPose(target, pitch, range);

    expect(pose.headingRad).toBe(0);
    expect(pose.pitchRad).toBeCloseTo(pitch, 6);
    const dx = target.east - pose.position.east;
    const dy = target.north - pose.position.north;
    const dz = target.up - pose.position.up;
    expect(Math.hypot(dx, dy, dz)).toBeCloseTo(range, 5);
    // Camera is South of target looking North when heading == 0
    expect(pose.position.north).toBeLessThan(target.north);
  });

  it('orbits around target and clamps pitch at -89.5° / +89.5°', () => {
    const target = { east: 0, north: 0, up: 0 };
    const orbited = orbitAroundTarget(target, 0, -30 * DEG_TO_RAD, 50, 100, 10000, 0.01);
    expect(orbited.pitchRad).toBeCloseTo(PLAN_VIEW_PITCH_RAD, 6);
    expect(Math.hypot(orbited.position.east, orbited.position.north, orbited.position.up)).toBeCloseTo(50, 5);
  });

  it('performs free-look in place without moving camera position', () => {
    const start = { position: { east: 5, north: 6, up: 7 }, headingRad: 0, pitchRad: 0 };
    const next = freeLook(start, 50, -25, 0.005);
    expect(next.position).toEqual(start.position);
    expect(next.headingRad).toBeGreaterThan(0);
    expect(next.pitchRad).toBeGreaterThan(0);
  });

  it('pans in camera plane and dollies along view direction', () => {
    const start = { position: { east: 0, north: 0, up: 10 }, headingRad: 0, pitchRad: 0 };
    const panned = panInCameraPlane(start, 10, 0, 1);
    expect(panned.position.east).toBeCloseTo(-10, 6);

    const dollied = dollyAlongView(start, 5, 2);
    expect(dollied.position.north).toBeCloseTo(10, 6);
  });

  it('applies WASD/QE movement with Shift speed multiplier', () => {
    const start = { position: { east: 0, north: 0, up: 10 }, headingRad: 0, pitchRad: 0 };
    const normal = flyStepEnu(start, { forward: 1, right: 0, up: 1, shift: false }, 1, 10);
    const fast = flyStepEnu(start, { forward: 1, right: 0, up: 1, shift: true }, 1, 10);

    expect(normal.position.north).toBeCloseTo(10, 6);
    expect(normal.position.up).toBeCloseTo(20, 6);
    expect(fast.position.north).toBeGreaterThan(normal.position.north);
    expect(fast.position.up).toBeGreaterThan(normal.position.up);
  });

  it('frames bounding sphere in computeFlyToBoundingSphere', () => {
    const center = { east: 10, north: 20, up: 5 };
    const pose = computeFlyToBoundingSphere(center, 25, 60 * DEG_TO_RAD);
    const dist = Math.hypot(
      center.east - pose.position.east,
      center.north - pose.position.north,
      center.up - pose.position.up
    );
    expect(dist).toBeGreaterThan(25);
    expect(pose.pitchRad).toBeLessThan(0);
  });

  it('orbits smoothly around an off-axis pivot without jumping on zero delta and preserves pivot distance', () => {
    const start = { position: { east: 0, north: -20, up: 10 }, headingRad: 0, pitchRad: -0.2 };
    const pivot = { east: 12, north: 8, up: 4 };
    const distBefore = Math.hypot(
      start.position.east - pivot.east,
      start.position.north - pivot.north,
      start.position.up - pivot.up
    );

    const zeroMove = orbitPoseAroundPivot(start, pivot, 0, 0, 0.005, false);
    expect(zeroMove.position.east).toBeCloseTo(start.position.east, 9);
    expect(zeroMove.position.north).toBeCloseTo(start.position.north, 9);
    expect(zeroMove.position.up).toBeCloseTo(start.position.up, 9);

    const orbited = orbitPoseAroundPivot(start, pivot, 80, -40, 0.005, false);
    const distAfter = Math.hypot(
      orbited.position.east - pivot.east,
      orbited.position.north - pivot.north,
      orbited.position.up - pivot.up
    );
    expect(distAfter).toBeCloseTo(distBefore, 6);
    expect(orbited.headingRad).toBeGreaterThan(start.headingRad);
    expect(orbited.pitchRad).toBeGreaterThan(start.pitchRad);

    const twoPoint = orbitPoseAroundPivot(start, pivot, 80, -40, 0.005, true);
    expect(twoPoint.pitchRad).toBe(0);
  });

  it('computes tiered Enscape speed multipliers and teleport pose along ray', () => {
    expect(computeSpeedMultiplier(false, false)).toBe(1.0);
    expect(computeSpeedMultiplier(true, false)).toBe(2.5);
    expect(computeSpeedMultiplier(false, true)).toBe(6.0);
    expect(computeSpeedMultiplier(true, true)).toBe(15.0);

    const start = { position: { east: 0, north: 0, up: 0 }, headingRad: 0, pitchRad: 0 };
    const picked = { east: 0, north: 100, up: 0 };
    const teleport = computeTeleportPose(start, picked, 4.0, 0.25);
    expect(teleport.pose.position.north).toBeCloseTo(75, 6);
    expect(teleport.rangeMeters).toBeCloseTo(25, 6);
  });
});
