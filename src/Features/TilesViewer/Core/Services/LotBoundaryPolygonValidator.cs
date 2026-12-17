using System;
using System.Collections.Generic;
using Synthetic.Features.TilesViewer.Contracts;

namespace Synthetic.Features.TilesViewer.Services
{
    public sealed class LotBoundaryPolygonValidationResult
    {
        private LotBoundaryPolygonValidationResult(
            bool isValid,
            IReadOnlyList<EnuPoint2DPayload> normalizedVerticesEnu,
            string? errorMessage)
        {
            IsValid = isValid;
            NormalizedVerticesEnu = normalizedVerticesEnu;
            ErrorMessage = errorMessage;
        }

        public bool IsValid { get; }
        public IReadOnlyList<EnuPoint2DPayload> NormalizedVerticesEnu { get; }
        public string? ErrorMessage { get; }

        public static LotBoundaryPolygonValidationResult Valid(IReadOnlyList<EnuPoint2DPayload> normalizedVerticesEnu) =>
            new LotBoundaryPolygonValidationResult(true, normalizedVerticesEnu, null);

        public static LotBoundaryPolygonValidationResult Invalid(string errorMessage) =>
            new LotBoundaryPolygonValidationResult(false, Array.Empty<EnuPoint2DPayload>(), errorMessage);
    }

    /// <summary>
    /// Validates interactive drawn lot boundary rings for finite coordinates, non-degeneracy,
    /// non-self-intersection, and counter-clockwise (<c>CCW</c>) winding in local ENU meters.
    /// </summary>
    public static class LotBoundaryPolygonValidator
    {
        private const double DuplicateVertexToleranceMeters = 1e-3;
        private const double MinimumAreaSquareMeters = 1e-3;
        private const double CollinearEpsilon = 1e-9;

        public static LotBoundaryPolygonValidationResult ValidateAndNormalizeEnuRing(
            IReadOnlyList<EnuPoint2DPayload>? verticesEnu)
        {
            if (verticesEnu == null || verticesEnu.Count < 3)
            {
                return LotBoundaryPolygonValidationResult.Invalid(
                    "Drawn lot boundary requires at least 3 distinct vertices.");
            }

            var cleaned = new List<EnuPoint2DPayload>(verticesEnu.Count);
            for (int i = 0; i < verticesEnu.Count; i++)
            {
                EnuPoint2DPayload pt = verticesEnu[i];
                if (pt == null ||
                    double.IsNaN(pt.East) || double.IsInfinity(pt.East) ||
                    double.IsNaN(pt.North) || double.IsInfinity(pt.North))
                {
                    return LotBoundaryPolygonValidationResult.Invalid(
                        "Drawn lot boundary contains non-finite coordinates.");
                }

                if (cleaned.Count == 0 || !AreClose(cleaned[cleaned.Count - 1], pt))
                {
                    cleaned.Add(new EnuPoint2DPayload { East = pt.East, North = pt.North });
                }
            }

            if (cleaned.Count >= 2 && AreClose(cleaned[0], cleaned[cleaned.Count - 1]))
            {
                cleaned.RemoveAt(cleaned.Count - 1);
            }

            if (cleaned.Count < 3)
            {
                return LotBoundaryPolygonValidationResult.Invalid(
                    "Drawn lot boundary requires at least 3 distinct vertices.");
            }

            if (HasSelfIntersection(cleaned))
            {
                return LotBoundaryPolygonValidationResult.Invalid(
                    "Drawn lot boundary edges must not self-intersect.");
            }

            double signedArea = ComputeSignedArea(cleaned);
            if (Math.Abs(signedArea) < MinimumAreaSquareMeters)
            {
                return LotBoundaryPolygonValidationResult.Invalid(
                    "Drawn lot boundary has zero area or collinear vertices.");
            }

            if (signedArea < 0.0)
            {
                cleaned.Reverse(1, cleaned.Count - 1);
            }

            return LotBoundaryPolygonValidationResult.Valid(cleaned);
        }

        private static bool AreClose(EnuPoint2DPayload a, EnuPoint2DPayload b)
        {
            double de = a.East - b.East;
            double dn = a.North - b.North;
            return ((de * de) + (dn * dn)) <= (DuplicateVertexToleranceMeters * DuplicateVertexToleranceMeters);
        }

        private static double ComputeSignedArea(IReadOnlyList<EnuPoint2DPayload> ring)
        {
            double sum = 0.0;
            for (int i = 0; i < ring.Count; i++)
            {
                EnuPoint2DPayload a = ring[i];
                EnuPoint2DPayload b = ring[(i + 1) % ring.Count];
                sum += (a.East * b.North) - (b.East * a.North);
            }

            return 0.5 * sum;
        }

        private static bool HasSelfIntersection(IReadOnlyList<EnuPoint2DPayload> ring)
        {
            int n = ring.Count;
            for (int i = 0; i < n; i++)
            {
                EnuPoint2DPayload a1 = ring[i];
                EnuPoint2DPayload a2 = ring[(i + 1) % n];

                for (int j = i + 1; j < n; j++)
                {
                    bool isAdjacent = j == i + 1 || (i == 0 && j == n - 1);
                    EnuPoint2DPayload b1 = ring[j];
                    EnuPoint2DPayload b2 = ring[(j + 1) % n];

                    if (isAdjacent)
                    {
                        if (AreAdjacentEdgesOverlapping(a1, a2, b1, b2, i == 0 && j == n - 1))
                        {
                            return true;
                        }

                        continue;
                    }

                    if (SegmentsIntersect(a1, a2, b1, b2))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool AreAdjacentEdgesOverlapping(
            EnuPoint2DPayload a1,
            EnuPoint2DPayload a2,
            EnuPoint2DPayload b1,
            EnuPoint2DPayload b2,
            bool wrapAround)
        {
            // Shared vertex is a2==b1 (normal) or a1==b2 (wrap-around).
            EnuPoint2DPayload shared = wrapAround ? a1 : a2;
            EnuPoint2DPayload otherA = wrapAround ? a2 : a1;
            EnuPoint2DPayload otherB = wrapAround ? b1 : b2;

            double cross = Cross(shared, otherA, otherB);
            if (Math.Abs(cross) > CollinearEpsilon)
            {
                return false;
            }

            double dot = ((otherA.East - shared.East) * (otherB.East - shared.East))
                       + ((otherA.North - shared.North) * (otherB.North - shared.North));
            return dot > 0.0;
        }

        private static bool SegmentsIntersect(
            EnuPoint2DPayload a1,
            EnuPoint2DPayload a2,
            EnuPoint2DPayload b1,
            EnuPoint2DPayload b2)
        {
            if (Math.Max(a1.East, a2.East) + CollinearEpsilon < Math.Min(b1.East, b2.East) ||
                Math.Max(b1.East, b2.East) + CollinearEpsilon < Math.Min(a1.East, a2.East) ||
                Math.Max(a1.North, a2.North) + CollinearEpsilon < Math.Min(b1.North, b2.North) ||
                Math.Max(b1.North, b2.North) + CollinearEpsilon < Math.Min(a1.North, a2.North))
            {
                return false;
            }

            double o1 = Cross(a1, a2, b1);
            double o2 = Cross(a1, a2, b2);
            double o3 = Cross(b1, b2, a1);
            double o4 = Cross(b1, b2, a2);

            int s1 = Sign(o1);
            int s2 = Sign(o2);
            int s3 = Sign(o3);
            int s4 = Sign(o4);

            if (s1 != s2 && s3 != s4)
            {
                return true;
            }

            if (s1 == 0 && OnSegment(a1, b1, a2)) return true;
            if (s2 == 0 && OnSegment(a1, b2, a2)) return true;
            if (s3 == 0 && OnSegment(b1, a1, b2)) return true;
            if (s4 == 0 && OnSegment(b1, a2, b2)) return true;

            return false;
        }

        private static double Cross(EnuPoint2DPayload a, EnuPoint2DPayload b, EnuPoint2DPayload c)
        {
            return ((b.East - a.East) * (c.North - a.North))
                 - ((b.North - a.North) * (c.East - a.East));
        }

        private static int Sign(double value)
        {
            if (value > CollinearEpsilon) return 1;
            if (value < -CollinearEpsilon) return -1;
            return 0;
        }

        private static bool OnSegment(EnuPoint2DPayload p, EnuPoint2DPayload q, EnuPoint2DPayload r)
        {
            return q.East <= Math.Max(p.East, r.East) + CollinearEpsilon &&
                   q.East >= Math.Min(p.East, r.East) - CollinearEpsilon &&
                   q.North <= Math.Max(p.North, r.North) + CollinearEpsilon &&
                   q.North >= Math.Min(p.North, r.North) - CollinearEpsilon;
        }
    }
}
