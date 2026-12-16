using System;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.Revit;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class TilesViewerPlacementBuilderTests
    {
        [Test]
        public void BuildPlacement_ValidSavedAnchor_UsesGeolocationFrameOriginOffsetAndYaw()
        {
            var anchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3600825,
                LongitudeDegrees = -71.0588801,
                TrueNorthAngleDegrees = 15.0,
                AnchorSharedEastFeet = 0.0,
                AnchorSharedNorthFeet = 0.0,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                GroundElevationAslMeters = 5.0
            };

            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.Valid,
                StoredSchemaVersion = 1,
                StoredAnchor = anchor,
                ActiveLocationEastWestFeet = 100.0,
                ActiveLocationNorthSouthFeet = 50.0,
                ActiveLocationElevationFeet = 10.0,
                NativeTrueNorthDegrees = 15.0
            };

            TilesViewerPlacementOutcome outcome = TilesViewerPlacementBuilder.Build(context);

            Assert.IsTrue(outcome.CanLoadModel);
            Assert.IsFalse(outcome.IsUnsavedTransientPlacement);
            Assert.IsNotNull(outcome.Placement);

            var expectedFrame = new GeolocationFrame(
                anchor,
                internalOriginSharedEastFeet: 100.0,
                internalOriginSharedNorthFeet: 50.0,
                internalOriginSharedElevationFeet: 10.0,
                nativeTrueNorthDegrees: 15.0);

            EnuPointMeters expectedOriginEnu = expectedFrame.RevitInternalToEnu(new GeoPoint3D(0, 0, 0));
            EnuPointMeters expectedXEnu = expectedFrame.RevitInternalToEnu(new GeoPoint3D(1, 0, 0));
            double expectedYaw = Math.Atan2(
                expectedXEnu.NorthMeters - expectedOriginEnu.NorthMeters,
                expectedXEnu.EastMeters - expectedOriginEnu.EastMeters);

            ModelPlacementPayload p = outcome.Placement!;
            Assert.AreEqual(expectedFrame.OriginLatitudeDegrees, p.Origin.LatDeg, 1e-9);
            Assert.AreEqual(expectedFrame.OriginLongitudeDegrees, p.Origin.LonDeg, 1e-9);
            Assert.AreEqual(expectedFrame.OriginWgs84HeightMeters, p.Origin.EllipsoidHeightMeters, 1e-9);
            Assert.AreEqual(expectedOriginEnu.EastMeters, p.OriginOffsetEnuMeters.East, 1e-9);
            Assert.AreEqual(expectedOriginEnu.NorthMeters, p.OriginOffsetEnuMeters.North, 1e-9);
            Assert.AreEqual(expectedOriginEnu.UpMeters, p.OriginOffsetEnuMeters.Up, 1e-9);
            Assert.AreEqual(expectedYaw, p.InternalToEnuYawRad, 1e-9);
        }

        [TestCase(GeolocationStorageState.CorruptAnchor, 1)]
        [TestCase(GeolocationStorageState.NewerSchemaVersion, 2)]
        [TestCase(GeolocationStorageState.Valid, 2)]
        public void BuildPlacement_CorruptOrNewerSchemaAnchor_BlocksLoadWithGuidance(
            GeolocationStorageState state,
            int schemaVersion)
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = state,
                StoredSchemaVersion = schemaVersion,
                StoredAnchor = state == GeolocationStorageState.Valid ? new GeolocationAnchor { SchemaVersion = schemaVersion } : null
            };

            TilesViewerPlacementOutcome outcome = TilesViewerPlacementBuilder.Build(context);

            Assert.IsFalse(outcome.CanLoadModel);
            Assert.IsNull(outcome.Placement);
            StringAssert.Contains("Project Geolocation", outcome.DiagnosticMessage);
        }

        [Test]
        public void BuildPlacement_UnsavedUnlocated_FallsBackToBostonWithTransientWarning()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 0.0,
                NativeLongitudeDegrees = 0.0
            };

            TilesViewerPlacementOutcome outcome = TilesViewerPlacementBuilder.Build(context);

            Assert.IsTrue(outcome.CanLoadModel);
            Assert.IsTrue(outcome.IsUnsavedTransientPlacement);
            Assert.IsNotNull(outcome.Placement);
            Assert.AreEqual(42.36, outcome.Placement!.Origin.LatDeg, 1e-3);
            Assert.AreEqual(-71.06, outcome.Placement.Origin.LonDeg, 1e-3);
        }
    }
}
