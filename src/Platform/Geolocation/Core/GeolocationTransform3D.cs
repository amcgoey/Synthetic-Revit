using System;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Immutable 3D vector in double-precision coordinates (feet or meters).
    /// </summary>
    public readonly struct GeolocationVector3D : IEquatable<GeolocationVector3D>
    {
        public static GeolocationVector3D Zero => new GeolocationVector3D(0.0, 0.0, 0.0);
        public static GeolocationVector3D UnitX => new GeolocationVector3D(1.0, 0.0, 0.0);
        public static GeolocationVector3D UnitY => new GeolocationVector3D(0.0, 1.0, 0.0);
        public static GeolocationVector3D UnitZ => new GeolocationVector3D(0.0, 0.0, 1.0);

        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public GeolocationVector3D(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double Dot(GeolocationVector3D other) => (X * other.X) + (Y * other.Y) + (Z * other.Z);

        public GeolocationVector3D Cross(GeolocationVector3D other)
            => new GeolocationVector3D(
                (Y * other.Z) - (Z * other.Y),
                (Z * other.X) - (X * other.Z),
                (X * other.Y) - (Y * other.X));

        public static GeolocationVector3D operator +(GeolocationVector3D a, GeolocationVector3D b)
            => new GeolocationVector3D(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static GeolocationVector3D operator *(GeolocationVector3D v, double scalar)
            => new GeolocationVector3D(v.X * scalar, v.Y * scalar, v.Z * scalar);

        public bool Equals(GeolocationVector3D other)
            => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

        public override bool Equals(object? obj) => obj is GeolocationVector3D other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = X.GetHashCode();
                hash = (hash * 397) ^ Y.GetHashCode();
                hash = (hash * 397) ^ Z.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Immutable 3D rigid-body affine transform snapshot (e.g., Shared-to-Internal from Revit ActiveProjectLocation).
    /// </summary>
    public readonly struct GeolocationTransform3D : IEquatable<GeolocationTransform3D>
    {
        public static GeolocationTransform3D Identity => new GeolocationTransform3D(
            GeolocationVector3D.Zero,
            GeolocationVector3D.UnitX,
            GeolocationVector3D.UnitY,
            GeolocationVector3D.UnitZ);

        public GeolocationVector3D Origin { get; }
        public GeolocationVector3D BasisX { get; }
        public GeolocationVector3D BasisY { get; }
        public GeolocationVector3D BasisZ { get; }

        public GeolocationTransform3D(
            GeolocationVector3D origin,
            GeolocationVector3D basisX,
            GeolocationVector3D basisY,
            GeolocationVector3D basisZ)
        {
            Origin = origin;
            BasisX = basisX;
            BasisY = basisY;
            BasisZ = basisZ;
        }

        public GeolocationVector3D OfPoint(GeolocationVector3D point)
            => Origin + (BasisX * point.X) + (BasisY * point.Y) + (BasisZ * point.Z);

        public GeolocationVector3D OfVector(GeolocationVector3D vector)
            => (BasisX * vector.X) + (BasisY * vector.Y) + (BasisZ * vector.Z);

        /// <summary>
        /// Gets the determinant of the 3x3 basis matrix.
        /// </summary>
        public double Determinant => BasisX.Dot(BasisY.Cross(BasisZ));

        /// <summary>
        /// Gets whether this transform contains a reflection (negative determinant).
        /// </summary>
        public bool HasReflection => Determinant < 0.0;

        /// <summary>
        /// Gets the rigid-body inverse transform assuming orthonormal basis axes.
        /// </summary>
        public GeolocationTransform3D Inverse
        {
            get
            {
                var invBasisX = new GeolocationVector3D(BasisX.X, BasisY.X, BasisZ.X);
                var invBasisY = new GeolocationVector3D(BasisX.Y, BasisY.Y, BasisZ.Y);
                var invBasisZ = new GeolocationVector3D(BasisX.Z, BasisY.Z, BasisZ.Z);
                var invOrigin = new GeolocationVector3D(
                    -BasisX.Dot(Origin),
                    -BasisY.Dot(Origin),
                    -BasisZ.Dot(Origin));

                return new GeolocationTransform3D(invOrigin, invBasisX, invBasisY, invBasisZ);
            }
        }

        /// <summary>
        /// Composes <c>this * right</c> so that <c>(this.Multiply(right)).OfPoint(p) == this.OfPoint(right.OfPoint(p))</c>.
        /// </summary>
        public GeolocationTransform3D Multiply(GeolocationTransform3D right)
            => new GeolocationTransform3D(
                OfPoint(right.Origin),
                OfVector(right.BasisX),
                OfVector(right.BasisY),
                OfVector(right.BasisZ));

        public bool Equals(GeolocationTransform3D other)
            => Origin.Equals(other.Origin) &&
               BasisX.Equals(other.BasisX) &&
               BasisY.Equals(other.BasisY) &&
               BasisZ.Equals(other.BasisZ);

        public override bool Equals(object? obj) => obj is GeolocationTransform3D other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Origin.GetHashCode();
                hash = (hash * 397) ^ BasisX.GetHashCode();
                hash = (hash * 397) ^ BasisY.GetHashCode();
                hash = (hash * 397) ^ BasisZ.GetHashCode();
                return hash;
            }
        }
    }
}
