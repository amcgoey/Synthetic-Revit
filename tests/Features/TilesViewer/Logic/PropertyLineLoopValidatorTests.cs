using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Platform.Geolocation;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class PropertyLineLoopValidatorTests
    {
        [Test]
        public void ValidateAndNormalize_UnorderedCwSegmentsWithZAndTinyGaps_FlattensStitchesDeduplicatesAndNormalizesCcw()
        {
            // Unordered, CW-oriented segments with non-zero Z, consecutive duplicate vertices,
            // and 0.005 ft endpoint gaps (within 0.01 ft stitch tolerance).
            var segments = new[]
            {
                new PropertyLineSegment(new GeoPoint3D(100.0, 80.0, 12.5), new GeoPoint3D(100.0, 0.0, 8.0)),
                new PropertyLineSegment(new GeoPoint3D(0.0, 0.0, 3.0), new GeoPoint3D(0.0, 40.0, 4.0)),
                new PropertyLineSegment(new GeoPoint3D(0.0, 40.004, 5.0), new GeoPoint3D(0.0, 40.008, 5.0)), // < 0.01 ft duplicate sliver
                new PropertyLineSegment(new GeoPoint3D(0.0, 80.0, 7.0), new GeoPoint3D(0.0, 40.005, 6.0)),   // reversed segment + <0.01 ft gap
                new PropertyLineSegment(new GeoPoint3D(100.005, 0.0, 2.0), new GeoPoint3D(0.003, -0.002, 1.0)),
                new PropertyLineSegment(new GeoPoint3D(0.0, 80.0, 10.0), new GeoPoint3D(100.0, 80.0, 11.0))
            };

            PropertyLineValidationResult result = PropertyLineLoopValidator.ValidateAndNormalize(
                segments,
                propertyLineName: "Lot A Boundary",
                elementIdLabel: "4201");

            Assert.IsTrue(result.IsValid, result.WarningMessage);
            Assert.IsNull(result.WarningMessage);
            Assert.AreEqual(1, result.Polygons.Count);

            LotBoundaryPolygon polygon = result.Polygons[0];
            Assert.AreEqual("Lot A Boundary", polygon.Name);
            Assert.IsTrue(polygon.IsEnabled);
            Assert.AreEqual(5, polygon.Vertices.Count);
            Assert.Greater(ComputeSignedArea(polygon.Vertices), 0.0, "Normalized ring must be CCW.");
        }

        [Test]
        public void ValidateAndNormalize_MultipleDisjointLoopsWithBlankName_UsesFallbackNamingAndDeterministicOrder()
        {
            // Loop B placed first in input (East 200..250), Loop A placed second (East 0..50, CW).
            var segments = new[]
            {
                // Loop B (CCW)
                new PropertyLineSegment(200.0, 0.0, 250.0, 0.0),
                new PropertyLineSegment(250.0, 0.0, 250.0, 50.0),
                new PropertyLineSegment(250.0, 50.0, 200.0, 50.0),
                new PropertyLineSegment(200.0, 50.0, 200.0, 0.0),
                // Loop A (CW)
                new PropertyLineSegment(0.0, 0.0, 0.0, 40.0),
                new PropertyLineSegment(0.0, 40.0, 50.0, 40.0),
                new PropertyLineSegment(50.0, 40.0, 50.0, 0.0),
                new PropertyLineSegment(50.0, 0.0, 0.0, 0.0)
            };

            PropertyLineValidationResult result = PropertyLineLoopValidator.ValidateAndNormalize(
                segments,
                propertyLineName: "   ",
                elementIdLabel: "9876");

            Assert.IsTrue(result.IsValid, result.WarningMessage);
            Assert.AreEqual(2, result.Polygons.Count);

            // Sorted deterministically by minimum vertex (East 0 before East 200), both CCW.
            Assert.AreEqual("Property Line 9876 (1)", result.Polygons[0].Name);
            Assert.AreEqual(0.0, result.Polygons[0].Vertices[0].EastFeet, 1e-9);
            Assert.Greater(ComputeSignedArea(result.Polygons[0].Vertices), 0.0);

            Assert.AreEqual("Property Line 9876 (2)", result.Polygons[1].Name);
            Assert.AreEqual(200.0, result.Polygons[1].Vertices[0].EastFeet, 1e-9);
            Assert.Greater(ComputeSignedArea(result.Polygons[1].Vertices), 0.0);
        }

        [Test]
        public void ValidateAndNormalize_LargeStatePlaneSharedCoordinates_PreservesPrecisionAndNormalizesCcw()
        {
            const double baseEast = 2_350_000.0;
            const double baseNorth = 1_450_000.0;

            var segments = new[]
            {
                // CW rectangle at ~2.35M ft East, ~1.45M ft North
                new PropertyLineSegment(baseEast, baseNorth, baseEast, baseNorth + 100.0),
                new PropertyLineSegment(baseEast, baseNorth + 100.0, baseEast + 120.0, baseNorth + 100.0),
                new PropertyLineSegment(baseEast + 120.0, baseNorth + 100.0, baseEast + 120.0, baseNorth),
                new PropertyLineSegment(baseEast + 120.0, baseNorth, baseEast, baseNorth)
            };

            PropertyLineValidationResult result = PropertyLineLoopValidator.ValidateAndNormalize(
                segments,
                propertyLineName: "StatePlane Parcel",
                elementIdLabel: "101");

            Assert.IsTrue(result.IsValid, result.WarningMessage);
            Assert.AreEqual(1, result.Polygons.Count);
            Assert.AreEqual(4, result.Polygons[0].Vertices.Count);
            Assert.AreEqual(baseEast, result.Polygons[0].Vertices[0].EastFeet, 1e-9);
            Assert.AreEqual(baseNorth, result.Polygons[0].Vertices[0].NorthFeet, 1e-9);
            Assert.AreEqual(baseEast + 120.0, result.Polygons[0].Vertices[1].EastFeet, 1e-9);
            Assert.AreEqual(baseNorth, result.Polygons[0].Vertices[1].NorthFeet, 1e-9);
        }

        [Test]
        public void ValidateAndNormalize_OpenLoopExceedingTolerance_RejectsWithoutSilentlyClosing()
        {
            // Gap of 0.05 ft (> 0.01 ft tolerance) between end (0, 0.05) and start (0, 0)
            var segments = new[]
            {
                new PropertyLineSegment(0.0, 0.0, 100.0, 0.0),
                new PropertyLineSegment(100.0, 0.0, 100.0, 100.0),
                new PropertyLineSegment(100.0, 100.0, 0.0, 100.0),
                new PropertyLineSegment(0.0, 100.0, 0.0, 0.05)
            };

            PropertyLineValidationResult result = PropertyLineLoopValidator.ValidateAndNormalize(
                segments,
                propertyLineName: "Open Parcel",
                elementIdLabel: "501");

            Assert.IsFalse(result.IsValid);
            Assert.IsEmpty(result.Polygons);
            StringAssert.Contains("Open Parcel", result.WarningMessage);
            StringAssert.Contains("501", result.WarningMessage);
            StringAssert.Contains("open", result.WarningMessage!.ToLowerInvariant());
        }

        [Test]
        public void ValidateAndNormalize_TJunctionAndBranchingGraph_RejectsWithWarning()
        {
            var tJunction = new[]
            {
                new PropertyLineSegment(0.0, 0.0, 100.0, 0.0),
                new PropertyLineSegment(100.0, 0.0, 100.0, 100.0),
                new PropertyLineSegment(100.0, 100.0, 0.0, 100.0),
                new PropertyLineSegment(0.0, 100.0, 0.0, 0.0),
                // Branching spur from (100, 0)
                new PropertyLineSegment(100.0, 0.0, 150.0, 0.0)
            };

            PropertyLineValidationResult result = PropertyLineLoopValidator.ValidateAndNormalize(
                tJunction,
                propertyLineName: null,
                elementIdLabel: "502");

            Assert.IsFalse(result.IsValid);
            Assert.IsEmpty(result.Polygons);
            StringAssert.Contains("502", result.WarningMessage);
            StringAssert.Contains("branch", result.WarningMessage!.ToLowerInvariant());
        }

        [Test]
        public void ValidateAndNormalize_FigureEightSharingVertex_RejectsAsBranching()
        {
            var figureEight = new[]
            {
                new PropertyLineSegment(0.0, 0.0, 20.0, 0.0),
                new PropertyLineSegment(20.0, 0.0, 20.0, 20.0),
                new PropertyLineSegment(20.0, 20.0, 0.0, 0.0),
                new PropertyLineSegment(0.0, 0.0, -20.0, 0.0),
                new PropertyLineSegment(-20.0, 0.0, -20.0, -20.0),
                new PropertyLineSegment(-20.0, -20.0, 0.0, 0.0)
            };

            PropertyLineValidationResult result = PropertyLineLoopValidator.ValidateAndNormalize(
                figureEight,
                propertyLineName: "Figure Eight",
                elementIdLabel: "503");

            Assert.IsFalse(result.IsValid);
            Assert.IsEmpty(result.Polygons);
            StringAssert.Contains("Figure Eight", result.WarningMessage);
        }

        [Test]
        public void ValidateAndNormalize_SelfIntersectingBowtie_RejectsWithWarning()
        {
            var bowtie = new[]
            {
                new PropertyLineSegment(0.0, 0.0, 50.0, 50.0),
                new PropertyLineSegment(50.0, 50.0, 50.0, 0.0),
                new PropertyLineSegment(50.0, 0.0, 0.0, 50.0),
                new PropertyLineSegment(0.0, 50.0, 0.0, 0.0)
            };

            PropertyLineValidationResult result = PropertyLineLoopValidator.ValidateAndNormalize(
                bowtie,
                propertyLineName: "Bowtie",
                elementIdLabel: "504");

            Assert.IsFalse(result.IsValid);
            Assert.IsEmpty(result.Polygons);
            StringAssert.Contains("self-intersect", result.WarningMessage!.ToLowerInvariant());
        }

        [Test]
        public void ValidateAndNormalize_FewerThanThreeVerticesCollinearEmptyOrNonFinite_RejectsWithWarning()
        {
            // Fewer than 3 distinct vertices (2-segment back-and-forth)
            PropertyLineValidationResult twoVertices = PropertyLineLoopValidator.ValidateAndNormalize(
                new[]
                {
                    new PropertyLineSegment(0.0, 0.0, 20.0, 0.0),
                    new PropertyLineSegment(20.0, 0.0, 0.0, 0.0)
                },
                "TwoVerts",
                "505");
            Assert.IsFalse(twoVertices.IsValid);
            StringAssert.Contains("3 distinct vertices", twoVertices.WarningMessage);

            // Collinear / zero-area 3-vertex degenerate (folded segment with zero area)
            PropertyLineValidationResult collinear = PropertyLineLoopValidator.ValidateAndNormalize(
                new[]
                {
                    new PropertyLineSegment(0.0, 0.0, 50.0, 0.0),
                    new PropertyLineSegment(50.0, 0.0, 100.0, 0.0),
                    new PropertyLineSegment(100.0, 0.0, 0.0, 0.0)
                },
                "Collinear",
                "506");
            Assert.IsFalse(collinear.IsValid);
            StringAssert.Contains("Collinear", collinear.WarningMessage);

            // Near-zero area triangle (< 1e-3 sq ft)
            PropertyLineValidationResult nearZeroArea = PropertyLineLoopValidator.ValidateAndNormalize(
                new[]
                {
                    new PropertyLineSegment(0.0, 0.0, 10.0, 0.0),
                    new PropertyLineSegment(10.0, 0.0, 5.0, 0.0001),
                    new PropertyLineSegment(5.0, 0.0001, 0.0, 0.0)
                },
                "Sliver",
                "506b");
            Assert.IsFalse(nearZeroArea.IsValid);
            StringAssert.Contains("zero area", nearZeroArea.WarningMessage!.ToLowerInvariant());

            // Empty segments
            PropertyLineValidationResult empty = PropertyLineLoopValidator.ValidateAndNormalize(
                Array.Empty<PropertyLineSegment>(),
                "Empty",
                "507");
            Assert.IsFalse(empty.IsValid);
            StringAssert.Contains("Empty", empty.WarningMessage);

            // Non-finite coordinate
            PropertyLineValidationResult nonFinite = PropertyLineLoopValidator.ValidateAndNormalize(
                new[]
                {
                    new PropertyLineSegment(0.0, 0.0, double.NaN, 0.0),
                    new PropertyLineSegment(double.NaN, 0.0, 10.0, 10.0),
                    new PropertyLineSegment(10.0, 10.0, 0.0, 0.0)
                },
                "NonFinite",
                "508");
            Assert.IsFalse(nonFinite.IsValid);
            StringAssert.Contains("non-finite", nonFinite.WarningMessage!.ToLowerInvariant());
        }

        private static double ComputeSignedArea(IReadOnlyList<LotBoundaryVertex> vertices)
        {
            double sum = 0.0;
            for (int i = 0; i < vertices.Count; i++)
            {
                LotBoundaryVertex a = vertices[i];
                LotBoundaryVertex b = vertices[(i + 1) % vertices.Count];
                sum += (a.EastFeet * b.NorthFeet) - (b.EastFeet * a.NorthFeet);
            }

            return 0.5 * sum;
        }
    }
}
