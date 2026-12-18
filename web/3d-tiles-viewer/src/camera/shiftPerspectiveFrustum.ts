import type * as CesiumNS from 'cesium';

declare const Cesium: typeof CesiumNS;

export const MAX_VERTICAL_SHIFT_RAD = Math.PI / 4;

export function clampVerticalShiftRad(value: number): number {
  if (!Number.isFinite(value)) {
    return 0;
  }
  return Math.max(-MAX_VERTICAL_SHIFT_RAD, Math.min(MAX_VERTICAL_SHIFT_RAD, value));
}

export interface ShiftPerspectiveFrustumOptions {
  fov?: number;
  aspectRatio?: number;
  near?: number;
  far?: number;
  xOffset?: number;
  yOffset?: number;
  verticalShiftRad?: number;
}

export interface ShiftPerspectiveFrustum extends CesiumNS.PerspectiveFrustum {
  verticalShiftRad: number;
  readonly offCenterFrustum: CesiumNS.PerspectiveOffCenterFrustum;
  clone(result?: CesiumNS.PerspectiveFrustum): ShiftPerspectiveFrustum;
}

export interface ShiftPerspectiveFrustumConstructor {
  new (options?: ShiftPerspectiveFrustumOptions): ShiftPerspectiveFrustum;
  readonly prototype: ShiftPerspectiveFrustum;
  [Symbol.hasInstance](instance: unknown): instance is ShiftPerspectiveFrustum;
}

const SHIFT_FRUSTUM_BRAND = Symbol('ShiftPerspectiveFrustum');

type InternalFrustumFields = {
  _aspectRatio?: number;
  _fov?: number;
  _near?: number;
  _far?: number;
  _xOffset?: number;
  _yOffset?: number;
  _offCenterFrustum?: CesiumNS.PerspectiveOffCenterFrustum;
};

type CachedSubclass = new (options?: ShiftPerspectiveFrustumOptions) => ShiftPerspectiveFrustum;
const subclassCache = new WeakMap<typeof CesiumNS.PerspectiveFrustum, CachedSubclass>();

function getShiftPerspectiveFrustumClass(): CachedSubclass {
  const Base = Cesium.PerspectiveFrustum;
  const cached = subclassCache.get(Base);
  if (cached) {
    return cached;
  }

  class ShiftPerspectiveFrustumImpl extends Base {
    public readonly [SHIFT_FRUSTUM_BRAND] = true;
    private _verticalShiftRad: number;

    public constructor(options?: ShiftPerspectiveFrustumOptions) {
      super(options);
      this._verticalShiftRad = clampVerticalShiftRad(options?.verticalShiftRad ?? 0);
      this.syncYOffset();
    }

    public get verticalShiftRad(): number {
      return this._verticalShiftRad;
    }

    public set verticalShiftRad(value: number) {
      this._verticalShiftRad = clampVerticalShiftRad(value);
      this.syncYOffset();
    }

    public syncYOffset(): void {
      const near = Number.isFinite(this.near) ? this.near : 1.0;
      this.yOffset = near * Math.tan(this._verticalShiftRad);
    }

    public override computeCullingVolume(
      position: CesiumNS.Cartesian3,
      direction: CesiumNS.Cartesian3,
      up: CesiumNS.Cartesian3
    ): CesiumNS.CullingVolume {
      this.syncYOffset();
      return super.computeCullingVolume(position, direction, up);
    }

    public override getPixelDimensions(
      drawingBufferWidth: number,
      drawingBufferHeight: number,
      distance: number,
      pixelRatio: number,
      result: CesiumNS.Cartesian2
    ): CesiumNS.Cartesian2 {
      this.syncYOffset();
      return super.getPixelDimensions(
        drawingBufferWidth,
        drawingBufferHeight,
        distance,
        pixelRatio,
        result
      );
    }

    public override clone(result?: CesiumNS.PerspectiveFrustum): ShiftPerspectiveFrustum {
      this.syncYOffset();
      const target: ShiftPerspectiveFrustumImpl =
        result instanceof ShiftPerspectiveFrustumImpl
          ? result
          : new ShiftPerspectiveFrustumImpl({ verticalShiftRad: this._verticalShiftRad });

      target._verticalShiftRad = this._verticalShiftRad;
      target.aspectRatio = this.aspectRatio;
      target.fov = this.fov;
      target.near = this.near;
      target.far = this.far;
      target.xOffset = this.xOffset;
      target.syncYOffset();

      // Force recomputation on next matrix/offCenter access (mirrors PerspectiveFrustum.clone)
      const rawTarget = target as unknown as InternalFrustumFields;
      const rawSelf = this as unknown as InternalFrustumFields;
      rawTarget._aspectRatio = undefined;
      rawTarget._fov = undefined;
      rawTarget._near = undefined;
      rawTarget._far = undefined;
      rawTarget._xOffset = undefined;
      rawTarget._yOffset = undefined;

      if (rawSelf._offCenterFrustum && rawTarget._offCenterFrustum) {
        rawSelf._offCenterFrustum.clone(rawTarget._offCenterFrustum);
      }

      return target as unknown as ShiftPerspectiveFrustum;
    }

    public override equals(other?: CesiumNS.PerspectiveFrustum): boolean {
      this.syncYOffset();
      if (other instanceof ShiftPerspectiveFrustumImpl) {
        other.syncYOffset();
      }
      return super.equals(other);
    }

    public override equalsEpsilon(
      other: CesiumNS.PerspectiveFrustum,
      relativeEpsilon: number,
      absoluteEpsilon?: number
    ): boolean {
      this.syncYOffset();
      if (other instanceof ShiftPerspectiveFrustumImpl) {
        other.syncYOffset();
      }
      return super.equalsEpsilon(other, relativeEpsilon, absoluteEpsilon);
    }
  }

  // Wrap PerspectiveFrustum prototype getters so yOffset = near * tan(verticalShiftRad)
  // is always recomputed before Cesium's internal update(frustum) runs on any depth bin.
  for (const propName of [
    'projectionMatrix',
    'infiniteProjectionMatrix',
    'fovy',
    'sseDenominator',
    'offCenterFrustum'
  ] as const) {
    const baseDescriptor = Object.getOwnPropertyDescriptor(Base.prototype, propName);
    if (baseDescriptor?.get) {
      const baseGetter = baseDescriptor.get;
      Object.defineProperty(ShiftPerspectiveFrustumImpl.prototype, propName, {
        configurable: true,
        enumerable: baseDescriptor.enumerable ?? false,
        get(this: ShiftPerspectiveFrustumImpl) {
          this.syncYOffset();
          return baseGetter.call(this);
        }
      });
    }
  }

  const typedClass = ShiftPerspectiveFrustumImpl as unknown as CachedSubclass;
  subclassCache.set(Base, typedClass);
  return typedClass;
}

function ShiftPerspectiveFrustumCtor(
  this: unknown,
  options?: ShiftPerspectiveFrustumOptions
): ShiftPerspectiveFrustum {
  const Impl = getShiftPerspectiveFrustumClass();
  return new Impl(options);
}

Object.defineProperty(ShiftPerspectiveFrustumCtor, Symbol.hasInstance, {
  value(instance: unknown): boolean {
    return typeof instance === 'object' && instance !== null && SHIFT_FRUSTUM_BRAND in instance;
  }
});

export const ShiftPerspectiveFrustum =
  ShiftPerspectiveFrustumCtor as unknown as ShiftPerspectiveFrustumConstructor;
