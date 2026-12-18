using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Platform.Geolocation;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.Geolocation
{
    [TestFixture]
    [UnitTest]
    public class GeolocationFrameTests
    {
        [Test]
        public void FootConversions_DistinguishInternationalAndUsSurveyFoot()
        {
            Assert.AreEqual(0.3048, GeolocationFrame.InternationalFeetToMeters(1.0), 1e-12);
            Assert.AreEqual(1200.0 / 3937.0, GeolocationFrame.UsSurveyFeetToMeters(1.0), 1e-12);

            double oneMillionSurveyFeetInMeters = GeolocationFrame.UsSurveyFeetToMeters(1_000_000.0);
            double oneMillionIntlFeetInMeters = GeolocationFrame.InternationalFeetToMeters(1_000_000.0);
            Assert.AreEqual(0.6096, oneMillionSurveyFeetInMeters - oneMillionIntlFeetInMeters, 1e-3);

            Assert.AreEqual(
                1000.0,
                GeolocationFrame.MetersToUsSurveyFeet(GeolocationFrame.UsSurveyFeetToMeters(1000.0)),
                1e-9);
            Assert.AreEqual(
                1000.0,
                GeolocationFrame.InternationalFeetToUsSurveyFeet(
                    GeolocationFrame.UsSurveyFeetToInternationalFeet(1000.0)),
                1e-9);
        }

        [Test]
        public void OriginDatumHeights_ExposeExplicitUpZeroForSurveyedAslAndLocalReference()
        {
            double lat = 51.5074;
            double lon = -0.1278;
            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(lat, lon);

            var surveyedAnchor = new GeolocationAnchor
            {
                LatitudeDegrees = lat,
                LongitudeDegrees = lon,
                VerticalDatumMode = VerticalDatumMode.SurveyedAsl,
                GroundElevationAslMeters = 999.0, // ignored in SurveyedAsl
                VerticalNudgeMeters = 0.5
            };
            var surveyedFrame = new GeolocationFrame(surveyedAnchor);

            Assert.AreEqual(0.0, surveyedFrame.OriginOrthometricAslMeters, 1e-9);
            Assert.AreEqual(expectedUndulation + 0.5, surveyedFrame.OriginWgs84HeightMeters, 1e-9);

            var localAnchor = new GeolocationAnchor
            {
                LatitudeDegrees = lat,
                LongitudeDegrees = lon,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelInternalZFeet = 10.0,
                GroundElevationAslMeters = 42.0,
                VerticalNudgeMeters = -0.25
            };
            var localFrame = new GeolocationFrame(localAnchor, internalOriginSharedElevationFeet: 100.0);

            Assert.AreEqual(42.0, localFrame.OriginOrthometricAslMeters, 1e-9);
            Assert.AreEqual(42.0 + expectedUndulation - 0.25, localFrame.OriginWgs84HeightMeters, 1e-9);
            Assert.AreEqual(110.0, localFrame.ReferenceLevelSharedZFeet, 1e-9);
        }

        [Test]
        public void RevitInternalAndShared_RoundTripWithNonZeroOriginAndTrueNorth()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                AnchorSharedEastFeet = 1000.0,
                AnchorSharedNorthFeet = 2000.0,
                TrueNorthAngleDegrees = 30.0
            };

            var frame = new GeolocationFrame(
                anchor,
                internalOriginSharedEastFeet: 1000.0,
                internalOriginSharedNorthFeet: 2000.0,
                internalOriginSharedElevationFeet: 50.0,
                nativeTrueNorthDegrees: 30.0);

            var internalPt = new GeoPoint3D(100.0, 200.0, 15.0);
            GeoPoint3D sharedPt = frame.RevitInternalToRevitShared(internalPt);
            GeoPoint3D roundTrip = frame.RevitSharedToRevitInternal(sharedPt);

            Assert.AreEqual(internalPt.X, roundTrip.X, 1e-9);
            Assert.AreEqual(internalPt.Y, roundTrip.Y, 1e-9);
            Assert.AreEqual(internalPt.Z, roundTrip.Z, 1e-9);

            // Origin (0,0,0) in internal maps to (1000, 2000, 50) in shared
            GeoPoint3D originShared = frame.RevitInternalToRevitShared(new GeoPoint3D(0.0, 0.0, 0.0));
            Assert.AreEqual(1000.0, originShared.X, 1e-9);
            Assert.AreEqual(2000.0, originShared.Y, 1e-9);
            Assert.AreEqual(50.0, originShared.Z, 1e-9);
        }

        [Test]
        public void HeadingComposition_PivotsAtAnchorSharedAndComposesDeltaTrueNorthGridConvergenceAndOverride()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060,
                AnchorSharedEastFeet = 500.0,
                AnchorSharedNorthFeet = 800.0,
                TrueNorthAngleDegrees = 40.0, // DeltaTrueNorth = +10 deg
                VerticalDatumMode = VerticalDatumMode.SurveyedAsl
            };

            var frame = new GeolocationFrame(
                anchor,
                internalOriginSharedEastFeet: 500.0,
                internalOriginSharedNorthFeet: 800.0,
                internalOriginSharedElevationFeet: 0.0,
                nativeTrueNorthDegrees: 30.0,
                gridConvergenceDegrees: 20.0,
                headingOverrideDegrees: 60.0);

            Assert.AreEqual(10.0, frame.DeltaTrueNorthDegrees, 1e-9);
            Assert.AreEqual(90.0, frame.NetHeadingOffsetDegrees, 1e-9);

            // Pivot point stays at (0, 0, 0) regardless of heading rotation
            EnuPointMeters pivotEnu = frame.RevitSharedToEnu(new GeoPoint3D(500.0, 800.0, 0.0));
            Assert.AreEqual(0.0, pivotEnu.EastMeters, 1e-9);
            Assert.AreEqual(0.0, pivotEnu.NorthMeters, 1e-9);
            Assert.AreEqual(0.0, pivotEnu.UpMeters, 1e-9);

            // +100 ft North in Shared rotated +90 deg clockwise -> +30.48 m East, 0 m North
            EnuPointMeters rotatedEnu = frame.RevitSharedToEnu(new GeoPoint3D(500.0, 900.0, 0.0));
            Assert.AreEqual(30.48, rotatedEnu.EastMeters, 1e-9);
            Assert.AreEqual(0.0, rotatedEnu.NorthMeters, 1e-9);

            GeoPoint3D roundTripShared = frame.EnuToRevitShared(rotatedEnu);
            Assert.AreEqual(500.0, roundTripShared.X, 1e-9);
            Assert.AreEqual(900.0, roundTripShared.Y, 1e-9);
            Assert.AreEqual(0.0, roundTripShared.Z, 1e-9);
        }

        [Test]
        public void FullChain_RevitInternalToWgs84AndBack_RoundTripsWithSubMillimeterPrecision()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 35.6762,
                LongitudeDegrees = 139.6503,
                AnchorSharedEastFeet = 250.0,
                AnchorSharedNorthFeet = -150.0,
                TrueNorthAngleDegrees = 18.5,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelInternalZFeet = 12.0,
                GroundElevationAslMeters = 38.5,
                VerticalNudgeMeters = 1.25
            };

            var frame = new GeolocationFrame(
                anchor,
                internalOriginSharedEastFeet: 200.0,
                internalOriginSharedNorthFeet: -100.0,
                internalOriginSharedElevationFeet: 20.0,
                nativeTrueNorthDegrees: 15.0,
                gridConvergenceDegrees: -0.4,
                headingOverrideDegrees: 2.1);

            var internalPt = new GeoPoint3D(325.5, -412.25, 42.0);
            Wgs84Coordinate wgs84 = frame.RevitInternalToWgs84(internalPt);
            GeoPoint3D backToInternal = frame.Wgs84ToRevitInternal(
                wgs84.LatitudeDegrees,
                wgs84.LongitudeDegrees,
                wgs84.EllipsoidHeightMeters);

            Assert.AreEqual(internalPt.X, backToInternal.X, 1e-6);
            Assert.AreEqual(internalPt.Y, backToInternal.Y, 1e-6);
            Assert.AreEqual(internalPt.Z, backToInternal.Z, 1e-6);

            // Check reference level internal Z maps to OriginOrthometricAslMeters when at anchor XY
            EnuPointMeters refEnu = frame.RevitSharedToEnu(new GeoPoint3D(250.0, -150.0, 32.0));
            Wgs84Coordinate refWgs84 = frame.EnuToWgs84(refEnu);
            Assert.AreEqual(0.0, refEnu.UpMeters, 1e-9);
            Assert.AreEqual(38.5, refWgs84.OrthometricAslMeters, 1e-6);
            Assert.AreEqual(
                38.5 + Egm96GeoidGrid.GetUndulationMeters(35.6762, 139.6503) + 1.25,
                refWgs84.EllipsoidHeightMeters,
                1e-6);
        }

        [Test]
        public void ProjectLotBoundariesToEnu_ProjectsVerticesInMetersRelativeToAnchor()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                AnchorSharedEastFeet = 100.0,
                AnchorSharedNorthFeet = 200.0,
                TrueNorthAngleDegrees = 0.0,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelInternalZFeet = 0.0,
                GroundElevationAslMeters = 5.0
            };

            var frame = new GeolocationFrame(anchor);
            var polygons = new[]
            {
                new LotBoundaryPolygon
                {
                    Id = "lot-1",
                    Name = "Parcel A",
                    IsEnabled = false,
                    Vertices = new[]
                    {
                        new LotBoundaryVertex(100.0, 200.0),
                        new LotBoundaryVertex(200.0, 200.0),
                        new LotBoundaryVertex(200.0, 300.0)
                    }
                }
            };

            IReadOnlyList<ProjectedLotBoundary> projected = frame.ProjectLotBoundariesToEnu(polygons);

            Assert.AreEqual(1, projected.Count);
            Assert.AreEqual("lot-1", projected[0].Id);
            Assert.AreEqual("Parcel A", projected[0].Name);
            Assert.IsFalse(projected[0].IsEnabled);
            Assert.AreEqual(3, projected[0].Vertices.Count);
            Assert.AreEqual(0.0, projected[0].Vertices[0].EastMeters, 1e-9);
            Assert.AreEqual(0.0, projected[0].Vertices[0].NorthMeters, 1e-9);
            Assert.AreEqual(30.48, projected[0].Vertices[1].EastMeters, 1e-9);
            Assert.AreEqual(0.0, projected[0].Vertices[1].NorthMeters, 1e-9);
            Assert.AreEqual(30.48, projected[0].Vertices[2].EastMeters, 1e-9);
            Assert.AreEqual(30.48, projected[0].Vertices[2].NorthMeters, 1e-9);
        }

        [Test]
        public void HeadingComposition_UsesAnchorGridConvergenceAndHeadingOverrideWhenConstructorArgsOmitted()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060,
                TrueNorthAngleDegrees = 40.0,
                GridConvergenceDegrees = 20.0,
                HeadingOverrideDegrees = 60.0
            };

            var fromAnchor = new GeolocationFrame(anchor, nativeTrueNorthDegrees: 30.0);
            Assert.AreEqual(20.0, fromAnchor.GridConvergenceDegrees, 1e-9);
            Assert.AreEqual(60.0, fromAnchor.HeadingOverrideDegrees, 1e-9);
            Assert.AreEqual(90.0, fromAnchor.NetHeadingOffsetDegrees, 1e-9);

            var overridden = new GeolocationFrame(
                anchor,
                nativeTrueNorthDegrees: 30.0,
                gridConvergenceDegrees: 5.0,
                headingOverrideDegrees: -10.0);
            Assert.AreEqual(5.0, overridden.GridConvergenceDegrees, 1e-9);
            Assert.AreEqual(-10.0, overridden.HeadingOverrideDegrees, 1e-9);
            Assert.AreEqual(5.0, overridden.NetHeadingOffsetDegrees, 1e-9);
        }

        [Test]
        public void DirectionHelpers_RotateUnitVectorsWithoutTranslation_UnderNonZeroAnchorSharedAndDatumOffsets()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 35.6762,
                LongitudeDegrees = 139.6503,
                AnchorSharedEastFeet = 12345.67,
                AnchorSharedNorthFeet = -98765.43,
                TrueNorthAngleDegrees = 40.0,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelInternalZFeet = 250.0,
                GroundElevationAslMeters = 512.5,
                VerticalNudgeMeters = 3.75
            };

            var frame = new GeolocationFrame(
                anchor,
                internalOriginSharedEastFeet: 4321.5,
                internalOriginSharedNorthFeet: -5678.25,
                internalOriginSharedElevationFeet: 888.0,
                nativeTrueNorthDegrees: 30.0,
                gridConvergenceDegrees: 20.0,
                headingOverrideDegrees: 60.0);

            // NetHeadingOffset = (40 - 30) + 20 + 60 = 90 deg; NativeTrueNorth = 30 deg.
            // Internal +X (1, 0, 0) -> Shared (cos 30, sin 30, 0) -> ENU (sin 30, -cos 30, 0).
            EnuDirection enuX = frame.RevitInternalDirectionToEnu(1.0, 0.0, 0.0);
            Assert.AreEqual(0.5, enuX.East, 1e-9);
            Assert.AreEqual(-Math.Sqrt(3.0) / 2.0, enuX.North, 1e-9);
            Assert.AreEqual(0.0, enuX.Up, 1e-9);
            Assert.AreEqual(1.0, enuX.Length, 1e-9);

            // Internal +Z (0, 0, 1) stays vertical ENU +Up (0, 0, 1) regardless of datum elevation offsets.
            EnuDirection enuZ = frame.RevitInternalDirectionToEnu(0.0, 0.0, 1.0);
            Assert.AreEqual(0.0, enuZ.East, 1e-9);
            Assert.AreEqual(0.0, enuZ.North, 1e-9);
            Assert.AreEqual(1.0, enuZ.Up, 1e-9);

            // Arbitrary oblique unit vector round-trips cleanly and matches finite-difference point displacement.
            double invLen = 1.0 / Math.Sqrt(1.0 + 4.0 + 9.0);
            double vx = 1.0 * invLen;
            double vy = -2.0 * invLen;
            double vz = 3.0 * invLen;

            EnuDirection enuDir = frame.RevitInternalDirectionToEnu(vx, vy, vz);
            Assert.AreEqual(1.0, enuDir.Length, 1e-9);

            var eye = new GeoPoint3D(500.0, -300.0, 120.0);
            EnuPointMeters eyeEnu = frame.RevitInternalToEnu(eye);
            EnuPointMeters targetEnu = frame.RevitInternalToEnu(new GeoPoint3D(eye.X + vx, eye.Y + vy, eye.Z + vz));
            Assert.AreEqual((targetEnu.EastMeters - eyeEnu.EastMeters) / GeolocationFrame.InternationalFootMeters, enuDir.East, 1e-9);
            Assert.AreEqual((targetEnu.NorthMeters - eyeEnu.NorthMeters) / GeolocationFrame.InternationalFootMeters, enuDir.North, 1e-9);
            Assert.AreEqual((targetEnu.UpMeters - eyeEnu.UpMeters) / GeolocationFrame.InternationalFootMeters, enuDir.Up, 1e-9);

            GeolocationVector3D backToInternal = frame.EnuDirectionToRevitInternal(enuDir.East, enuDir.North, enuDir.Up);
            Assert.AreEqual(vx, backToInternal.X, 1e-9);
            Assert.AreEqual(vy, backToInternal.Y, 1e-9);
            Assert.AreEqual(vz, backToInternal.Z, 1e-9);
        }

        [Test]
        public void DirectionHelpers_AreInvariantAcrossSurveyedAslAndLocalReferenceDatumModes()
        {
            var baseAnchor = new GeolocationAnchor
            {
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060,
                AnchorSharedEastFeet = 2500.0,
                AnchorSharedNorthFeet = 7500.0,
                TrueNorthAngleDegrees = -22.5,
                VerticalDatumMode = VerticalDatumMode.SurveyedAsl,
                GroundElevationAslMeters = 100.0
            };
            var localAnchor = baseAnchor.Clone();
            localAnchor.VerticalDatumMode = VerticalDatumMode.LocalReference;
            localAnchor.ReferenceLevelInternalZFeet = 45.0;
            localAnchor.VerticalNudgeMeters = -2.5;

            var surveyedFrame = new GeolocationFrame(baseAnchor, 100.0, 200.0, 300.0, nativeTrueNorthDegrees: 12.0);
            var localFrame = new GeolocationFrame(localAnchor, -900.0, 1400.0, -50.0, nativeTrueNorthDegrees: 12.0);

            EnuDirection d1 = surveyedFrame.RevitInternalDirectionToEnu(0.6, -0.8, 0.0);
            EnuDirection d2 = localFrame.RevitInternalDirectionToEnu(0.6, -0.8, 0.0);

            Assert.AreEqual(d1.East, d2.East, 1e-9);
            Assert.AreEqual(d1.North, d2.North, 1e-9);
            Assert.AreEqual(d1.Up, d2.Up, 1e-9);
        }
    }
}
