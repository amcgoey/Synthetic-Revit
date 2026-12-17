using System;
using System.Collections.Generic;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Services
{
    public sealed class PropertyLineValidationResult
    {
        private PropertyLineValidationResult(
            bool isValid,
            IReadOnlyList<LotBoundaryPolygon> polygons,
            string? warningMessage)
        {
            IsValid = isValid;
            Polygons = polygons;
            WarningMessage = warningMessage;
        }

        public bool IsValid { get; }
        public IReadOnlyList<LotBoundaryPolygon> Polygons { get; }
        public string? WarningMessage { get; }

        public static PropertyLineValidationResult Valid(IReadOnlyList<LotBoundaryPolygon> polygons) =>
            new PropertyLineValidationResult(true, polygons, null);

        public static PropertyLineValidationResult Invalid(string warningMessage) =>
            new PropertyLineValidationResult(false, Array.Empty<LotBoundaryPolygon>(), warningMessage);
    }

    /// <summary>
    /// Pure <c>Core/</c> validator that flattens Revit <c>PropertyLine</c> segments in Shared Feet to <c>Z = 0</c>,
    /// deduplicates consecutive vertices and stitches unordered segment chains within <c>0.01 ft</c>,
    /// extracts deterministic closed loops normalized to counter-clockwise (<c>CCW</c>) winding,
    /// and rejects open, branching, self-intersecting, or degenerate geometry with per-element warnings.
    /// </summary>
    public static class PropertyLineLoopValidator
    {
        public const double StitchToleranceFeet = 0.01;
        public const double MinimumAreaSquareFeet = 1e-3;
        private const double CollinearAngleSinEpsilon = 1e-7;
        private const double IntersectionEpsilon = 1e-7;

        private readonly struct Vertex2D
        {
            public Vertex2D(double east, double north)
            {
                East = east;
                North = north;
            }

            public double East { get; }
            public double North { get; }
        }

        private readonly struct Edge
        {
            public Edge(int u, int v)
            {
                U = u;
                V = v;
            }

            public int U { get; }
            public int V { get; }
        }

        public static PropertyLineValidationResult ValidateAndNormalize(
            IReadOnlyList<PropertyLineSegment>? segments,
            string? propertyLineName,
            string elementIdLabel,
            Func<string>? idFactory = null)
        {
            string elementLabel = FormatElementLabel(propertyLineName, elementIdLabel);
            string basePolygonName = ResolvePolygonBaseName(propertyLineName, elementIdLabel);
            Func<string> createId = idFactory ?? (() => Guid.NewGuid().ToString("N"));

            if (segments == null || segments.Count == 0)
            {
                return PropertyLineValidationResult.Invalid(
                    $"Skipped Property Line {elementLabel}: no curve geometry found.");
            }

            var canonicalVertices = new List<Vertex2D>();
            var edges = new List<Edge>(segments.Count);
            double toleranceSq = StitchToleranceFeet * StitchToleranceFeet;

            for (int i = 0; i < segments.Count; i++)
            {
                PropertyLineSegment seg = segments[i];
                if (!IsFinite(seg.StartSharedFeet.X) || !IsFinite(seg.StartSharedFeet.Y) ||
                    !IsFinite(seg.EndSharedFeet.X) || !IsFinite(seg.EndSharedFeet.Y))
                {
                    return PropertyLineValidationResult.Invalid(
                        $"Skipped Property Line {elementLabel}: contains non-finite coordinates.");
                }

                // Flatten to Z = 0 in Revit Shared Feet and cluster/deduplicate endpoints within 0.01 ft.
                int u = GetOrAddVertex(canonicalVertices, seg.StartSharedFeet.X, seg.StartSharedFeet.Y, toleranceSq);
                int v = GetOrAddVertex(canonicalVertices, seg.EndSharedFeet.X, seg.EndSharedFeet.Y, toleranceSq);
                if (u == v)
                {
                    continue;
                }

                edges.Add(new Edge(u, v));
            }

            if (edges.Count == 0 || canonicalVertices.Count < 3)
            {
                return PropertyLineValidationResult.Invalid(
                    $"Skipped Property Line {elementLabel}: requires at least 3 distinct vertices forming a closed loop.");
            }

            var adjacency = new List<int>[canonicalVertices.Count];
            for (int i = 0; i < canonicalVertices.Count; i++)
            {
                adjacency[i] = new List<int>(2);
            }

            for (int i = 0; i < edges.Count; i++)
            {
                Edge e = edges[i];
                adjacency[e.U].Add(e.V);
                adjacency[e.V].Add(e.U);
            }

            // Classify graph topology errors across active vertices before extracting loops.
            bool hasBranching = false;
            bool hasOpenEnd = false;
            for (int i = 0; i < canonicalVertices.Count; i++)
            {
                int degree = adjacency[i].Count;
                if (degree == 0)
                {
                    continue;
                }

                if (degree > 2)
                {
                    hasBranching = true;
                }
                else if (degree < 2)
                {
                    hasOpenEnd = true;
                }
            }

            if (hasBranching)
            {
                return PropertyLineValidationResult.Invalid(
                    $"Skipped Property Line {elementLabel}: contains T-junctions or branching segments.");
            }

            if (hasOpenEnd)
            {
                return PropertyLineValidationResult.Invalid(
                    $"Skipped Property Line {elementLabel}: loop is open or unclosed (gap exceeds {StitchToleranceFeet:0.00} ft).");
            }

            var visited = new bool[canonicalVertices.Count];
            var extractedRings = new List<List<LotBoundaryVertex>>();

            for (int start = 0; start < canonicalVertices.Count; start++)
            {
                if (visited[start] || adjacency[start].Count == 0)
                {
                    continue;
                }

                var loopIndices = new List<int>();
                int prev = -1;
                int curr = start;
                bool closed = false;

                while (true)
                {
                    visited[curr] = true;
                    loopIndices.Add(curr);

                    List<int> neighbors = adjacency[curr];
                    int next = -1;
                    if (prev == -1)
                    {
                        next = neighbors[0];
                    }
                    else
                    {
                        next = neighbors[0] == prev ? neighbors[1] : neighbors[0];
                    }

                    if (next == start)
                    {
                        closed = true;
                        break;
                    }

                    if (visited[next])
                    {
                        break;
                    }

                    prev = curr;
                    curr = next;
                }

                if (!closed)
                {
                    return PropertyLineValidationResult.Invalid(
                        $"Skipped Property Line {elementLabel}: loop is open or unclosed.");
                }

                if (loopIndices.Count < 3)
                {
                    return PropertyLineValidationResult.Invalid(
                        $"Skipped Property Line {elementLabel}: loop has fewer than 3 distinct vertices.");
                }

                var ring = new List<LotBoundaryVertex>(loopIndices.Count);
                for (int i = 0; i < loopIndices.Count; i++)
                {
                    Vertex2D v = canonicalVertices[loopIndices[i]];
                    ring.Add(new LotBoundaryVertex(v.East, v.North));
                }

                // Translate locally around ring[0] for full IEEE-754 precision on State Plane Shared Coordinates.
                var localRing = TranslateToLocalOrigin(ring);

                if (HasSelfIntersection(localRing))
                {
                    return PropertyLineValidationResult.Invalid(
                        $"Skipped Property Line {elementLabel}: polygon edges must not self-intersect.");
                }

                double signedArea = ComputeSignedArea(localRing);
                if (Math.Abs(signedArea) < MinimumAreaSquareFeet)
                {
                    return PropertyLineValidationResult.Invalid(
                        $"Skipped Property Line {elementLabel}: polygon has zero area or collinear vertices.");
                }

                if (signedArea < 0.0)
                {
                    ring.Reverse(1, ring.Count - 1);
                }

                RotateToMinimumVertex(ring);
                extractedRings.Add(ring);
            }

            if (extractedRings.Count == 0)
            {
                return PropertyLineValidationResult.Invalid(
                    $"Skipped Property Line {elementLabel}: no valid closed loops found.");
            }

            extractedRings.Sort(CompareRingsDeterministically);

            var polygons = new LotBoundaryPolygon[extractedRings.Count];
            for (int i = 0; i < extractedRings.Count; i++)
            {
                polygons[i] = new LotBoundaryPolygon
                {
                    Id = createId(),
                    Name = extractedRings.Count == 1 ? basePolygonName : $"{basePolygonName} ({i + 1})",
                    IsEnabled = true,
                    Vertices = extractedRings[i].ToArray()
                };
            }

            return PropertyLineValidationResult.Valid(polygons);
        }

        private static int GetOrAddVertex(List<Vertex2D> vertices, double east, double north, double toleranceSq)
        {
            int bestIndex = -1;
            double bestDistSq = toleranceSq;

            for (int i = 0; i < vertices.Count; i++)
            {
                double de = vertices[i].East - east;
                double dn = vertices[i].North - north;
                double distSq = (de * de) + (dn * dn);
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    bestIndex = i;
                }
            }

            if (bestIndex >= 0)
            {
                return bestIndex;
            }

            vertices.Add(new Vertex2D(east, north));
            return vertices.Count - 1;
        }

        private static Vertex2D[] TranslateToLocalOrigin(IReadOnlyList<LotBoundaryVertex> ring)
        {
            double ox = ring[0].EastFeet;
            double oy = ring[0].NorthFeet;
            var local = new Vertex2D[ring.Count];
            for (int i = 0; i < ring.Count; i++)
            {
                local[i] = new Vertex2D(ring[i].EastFeet - ox, ring[i].NorthFeet - oy);
            }

            return local;
        }

        private static double ComputeSignedArea(Vertex2D[] ring)
        {
            double sum = 0.0;
            for (int i = 0; i < ring.Length; i++)
            {
                Vertex2D a = ring[i];
                Vertex2D b = ring[(i + 1) % ring.Length];
                sum += (a.East * b.North) - (b.East * a.North);
            }

            return 0.5 * sum;
        }

        private static bool HasSelfIntersection(Vertex2D[] ring)
        {
            int n = ring.Length;
            for (int i = 0; i < n; i++)
            {
                Vertex2D a1 = ring[i];
                Vertex2D a2 = ring[(i + 1) % n];

                for (int j = i + 1; j < n; j++)
                {
                    bool isAdjacent = j == i + 1 || (i == 0 && j == n - 1);
                    Vertex2D b1 = ring[j];
                    Vertex2D b2 = ring[(j + 1) % n];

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
            Vertex2D a1,
            Vertex2D a2,
            Vertex2D b1,
            Vertex2D b2,
            bool wrapAround)
        {
            Vertex2D shared = wrapAround ? a1 : a2;
            Vertex2D otherA = wrapAround ? a2 : a1;
            Vertex2D otherB = wrapAround ? b1 : b2;

            double ax = otherA.East - shared.East;
            double ay = otherA.North - shared.North;
            double bx = otherB.East - shared.East;
            double by = otherB.North - shared.North;

            double lenSqA = (ax * ax) + (ay * ay);
            double lenSqB = (bx * bx) + (by * by);
            double scale = Math.Sqrt(lenSqA * lenSqB);
            if (scale <= 0.0)
            {
                return true;
            }

            double cross = (ax * by) - (ay * bx);
            if (Math.Abs(cross) > CollinearAngleSinEpsilon * scale)
            {
                return false;
            }

            double dot = (ax * bx) + (ay * by);
            return dot > 0.0;
        }

        private static bool SegmentsIntersect(Vertex2D a1, Vertex2D a2, Vertex2D b1, Vertex2D b2)
        {
            if (Math.Max(a1.East, a2.East) + IntersectionEpsilon < Math.Min(b1.East, b2.East) ||
                Math.Max(b1.East, b2.East) + IntersectionEpsilon < Math.Min(a1.East, a2.East) ||
                Math.Max(a1.North, a2.North) + IntersectionEpsilon < Math.Min(b1.North, b2.North) ||
                Math.Max(b1.North, b2.North) + IntersectionEpsilon < Math.Min(a1.North, a2.North))
            {
                return false;
            }

            double lenA = Math.Sqrt(((a2.East - a1.East) * (a2.East - a1.East)) + ((a2.North - a1.North) * (a2.North - a1.North)));
            double lenB = Math.Sqrt(((b2.East - b1.East) * (b2.East - b1.East)) + ((b2.North - b1.North) * (b2.North - b1.North)));
            double epsA = IntersectionEpsilon * Math.Max(1.0, lenA);
            double epsB = IntersectionEpsilon * Math.Max(1.0, lenB);

            double o1 = Cross(a1, a2, b1);
            double o2 = Cross(a1, a2, b2);
            double o3 = Cross(b1, b2, a1);
            double o4 = Cross(b1, b2, a2);

            int s1 = Sign(o1, epsA);
            int s2 = Sign(o2, epsA);
            int s3 = Sign(o3, epsB);
            int s4 = Sign(o4, epsB);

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

        private static double Cross(Vertex2D a, Vertex2D b, Vertex2D c)
        {
            return ((b.East - a.East) * (c.North - a.North))
                 - ((b.North - a.North) * (c.East - a.East));
        }

        private static int Sign(double value, double epsilon)
        {
            if (value > epsilon) return 1;
            if (value < -epsilon) return -1;
            return 0;
        }

        private static bool OnSegment(Vertex2D p, Vertex2D q, Vertex2D r)
        {
            return q.East <= Math.Max(p.East, r.East) + IntersectionEpsilon &&
                   q.East >= Math.Min(p.East, r.East) - IntersectionEpsilon &&
                   q.North <= Math.Max(p.North, r.North) + IntersectionEpsilon &&
                   q.North >= Math.Min(p.North, r.North) - IntersectionEpsilon;
        }

        private static void RotateToMinimumVertex(List<LotBoundaryVertex> ring)
        {
            if (ring.Count <= 1)
            {
                return;
            }

            int minIndex = 0;
            for (int i = 1; i < ring.Count; i++)
            {
                if (CompareVertices(ring[i], ring[minIndex]) < 0)
                {
                    minIndex = i;
                }
            }

            if (minIndex == 0)
            {
                return;
            }

            var rotated = new LotBoundaryVertex[ring.Count];
            for (int i = 0; i < ring.Count; i++)
            {
                rotated[i] = ring[(minIndex + i) % ring.Count];
            }

            for (int i = 0; i < ring.Count; i++)
            {
                ring[i] = rotated[i];
            }
        }

        private static int CompareRingsDeterministically(List<LotBoundaryVertex> a, List<LotBoundaryVertex> b)
        {
            int vertexCompare = CompareVertices(a[0], b[0]);
            if (vertexCompare != 0)
            {
                return vertexCompare;
            }

            return a.Count.CompareTo(b.Count);
        }

        private static int CompareVertices(LotBoundaryVertex a, LotBoundaryVertex b)
        {
            int eastCmp = a.EastFeet.CompareTo(b.EastFeet);
            return eastCmp != 0 ? eastCmp : a.NorthFeet.CompareTo(b.NorthFeet);
        }

        private static string ResolvePolygonBaseName(string? propertyLineName, string elementIdLabel)
        {
            if (!string.IsNullOrWhiteSpace(propertyLineName))
            {
                return propertyLineName!.Trim();
            }

            return string.IsNullOrWhiteSpace(elementIdLabel)
                ? "Property Line"
                : $"Property Line {elementIdLabel.Trim()}";
        }

        private static string FormatElementLabel(string? propertyLineName, string elementIdLabel)
        {
            bool hasName = !string.IsNullOrWhiteSpace(propertyLineName);
            bool hasId = !string.IsNullOrWhiteSpace(elementIdLabel);
            if (hasName && hasId)
            {
                return $"'{propertyLineName!.Trim()}' (ID {elementIdLabel.Trim()})";
            }

            if (hasName)
            {
                return $"'{propertyLineName!.Trim()}'";
            }

            return hasId ? $"ID {elementIdLabel.Trim()}" : "(unknown)";
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
