using System;
using System.Globalization;

namespace Synthetic.Features.TilesViewer
{
    /// <summary>
    /// Normal distribution mode matching Revit <c>DistributionOfNormals</c>.
    /// </summary>
    public enum GlbNormalDistribution
    {
        AtEachPoint,
        OnEachFacet,
        OnePerFace
    }

    /// <summary>
    /// Double-precision 3D vector/point in Revit coordinates (feet) or unit normal space.
    /// </summary>
    public readonly struct GlbVec3
    {
        public GlbVec3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public double LengthSquared => X * X + Y * Y + Z * Z;
        public double Length => Math.Sqrt(LengthSquared);

        public GlbVec3 NormalizeOrDefault(GlbVec3 fallback)
        {
            double len = Length;
            return len > 1e-9 ? new GlbVec3(X / len, Y / len, Z / len) : fallback;
        }

        public static GlbVec3 operator -(GlbVec3 a, GlbVec3 b) =>
            new GlbVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static GlbVec3 Cross(GlbVec3 a, GlbVec3 b) =>
            new GlbVec3(
                a.Y * b.Z - a.Z * b.Y,
                a.Z * b.X - a.X * b.Z,
                a.X * b.Y - a.Y * b.X);
    }

    /// <summary>
    /// Indexed triangle referencing three vertex indices in a polymesh point array.
    /// </summary>
    public readonly struct GlbTriangle
    {
        public GlbTriangle(int v1, int v2, int v3)
        {
            V1 = v1;
            V2 = v2;
            V3 = v3;
        }

        public int V1 { get; }
        public int V2 { get; }
        public int V3 { get; }
    }

    /// <summary>
    /// Affine 3x4 transform matrix (row-major 3x3 linear basis + translation) in Revit feet.
    /// </summary>
    public readonly struct GlbTransform
    {
        public static readonly GlbTransform Identity = new GlbTransform(
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0);

        public GlbTransform(
            double m00, double m01, double m02, double m03,
            double m10, double m11, double m12, double m13,
            double m20, double m21, double m22, double m23)
        {
            M00 = m00; M01 = m01; M02 = m02; M03 = m03;
            M10 = m10; M11 = m11; M12 = m12; M13 = m13;
            M20 = m20; M21 = m21; M22 = m22; M23 = m23;
        }

        public double M00 { get; }
        public double M01 { get; }
        public double M02 { get; }
        public double M03 { get; }
        public double M10 { get; }
        public double M11 { get; }
        public double M12 { get; }
        public double M13 { get; }
        public double M20 { get; }
        public double M21 { get; }
        public double M22 { get; }
        public double M23 { get; }

        public double Determinant =>
            M00 * (M11 * M22 - M12 * M21)
            - M01 * (M10 * M22 - M12 * M20)
            + M02 * (M10 * M21 - M11 * M20);

        public GlbVec3 TransformPoint(GlbVec3 p) => new GlbVec3(
            M00 * p.X + M01 * p.Y + M02 * p.Z + M03,
            M10 * p.X + M11 * p.Y + M12 * p.Z + M13,
            M20 * p.X + M21 * p.Y + M22 * p.Z + M23);

        /// <summary>
        /// Transforms a surface normal by the inverse-transpose of the 3x3 linear matrix and normalizes.
        /// </summary>
        public GlbVec3 TransformNormal(GlbVec3 n)
        {
            double det = Determinant;
            if (Math.Abs(det) <= 1e-12)
            {
                return new GlbVec3(0, 0, 1);
            }

            // Cofactor matrix of 3x3 M is det * (M^-1)^T; dividing by det yields (M^-1)^T.
            double c00 = M11 * M22 - M12 * M21;
            double c01 = -(M10 * M22 - M12 * M20);
            double c02 = M10 * M21 - M11 * M20;

            double c10 = -(M01 * M22 - M02 * M21);
            double c11 = M00 * M22 - M02 * M20;
            double c12 = -(M00 * M21 - M01 * M20);

            double c20 = M01 * M12 - M02 * M11;
            double c21 = -(M00 * M12 - M02 * M10);
            double c22 = M00 * M11 - M01 * M10;

            double invDet = 1.0 / det;
            var transformed = new GlbVec3(
                (c00 * n.X + c01 * n.Y + c02 * n.Z) * invDet,
                (c10 * n.X + c11 * n.Y + c12 * n.Z) * invDet,
                (c20 * n.X + c21 * n.Y + c22 * n.Z) * invDet);

            return transformed.NormalizeOrDefault(new GlbVec3(0, 0, 1));
        }

        public GlbTransform Multiply(GlbTransform right) => new GlbTransform(
            M00 * right.M00 + M01 * right.M10 + M02 * right.M20,
            M00 * right.M01 + M01 * right.M11 + M02 * right.M21,
            M00 * right.M02 + M01 * right.M12 + M02 * right.M22,
            M00 * right.M03 + M01 * right.M13 + M02 * right.M23 + M03,

            M10 * right.M00 + M11 * right.M10 + M12 * right.M20,
            M10 * right.M01 + M11 * right.M11 + M12 * right.M21,
            M10 * right.M02 + M11 * right.M12 + M12 * right.M22,
            M10 * right.M03 + M11 * right.M13 + M12 * right.M23 + M13,

            M20 * right.M00 + M21 * right.M10 + M22 * right.M20,
            M20 * right.M01 + M21 * right.M11 + M22 * right.M21,
            M20 * right.M02 + M21 * right.M12 + M22 * right.M22,
            M20 * right.M03 + M21 * right.M13 + M22 * right.M23 + M23);
    }

    /// <summary>
    /// Shaded PBR material descriptor for glTF 2.0 material bucketing.
    /// </summary>
    public sealed class GlbMaterial
    {
        public static readonly GlbMaterial DefaultFallback = new GlbMaterial(
            0.78f, 0.78f, 0.78f, 1.0f,
            metallicFactor: 0.0f,
            roughnessFactor: 0.85f,
            alphaMode: "OPAQUE");

        public GlbMaterial(
            float baseColorR,
            float baseColorG,
            float baseColorB,
            float baseColorA,
            float metallicFactor = 0.0f,
            float roughnessFactor = 0.85f,
            string alphaMode = "OPAQUE")
        {
            BaseColorR = baseColorR;
            BaseColorG = baseColorG;
            BaseColorB = baseColorB;
            BaseColorA = baseColorA;
            MetallicFactor = metallicFactor;
            RoughnessFactor = roughnessFactor;
            AlphaMode = string.IsNullOrEmpty(alphaMode) ? "OPAQUE" : alphaMode;
            Key = string.Format(
                CultureInfo.InvariantCulture,
                "{0:F4}_{1:F4}_{2:F4}_{3:F4}_{4:F3}_{5:F3}_{6}",
                BaseColorR,
                BaseColorG,
                BaseColorB,
                BaseColorA,
                MetallicFactor,
                RoughnessFactor,
                AlphaMode);
        }

        public float BaseColorR { get; }
        public float BaseColorG { get; }
        public float BaseColorB { get; }
        public float BaseColorA { get; }
        public float MetallicFactor { get; }
        public float RoughnessFactor { get; }
        public string AlphaMode { get; }
        public string Key { get; }
    }
}
