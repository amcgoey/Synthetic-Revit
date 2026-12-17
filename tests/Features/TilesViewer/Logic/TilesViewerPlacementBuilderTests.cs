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

        [TestCase(GeolocationStorageState.CorruptAnchor, 1, TilesViewerPlacementSource.CorruptAnchorFallback, "corrupt")]
        [TestCase(GeolocationStorageState.NewerSchemaVersion, 2, TilesViewerPlacementSource.NewerSchemaFallback, "newer schema")]
        [TestCase(GeolocationStorageState.Valid, 2, TilesViewerPlacementSource.NewerSchemaFallback, "newer schema")]
        public void BuildPlacement_CorruptOrNewerSchemaAnchor_LoadsBostonFallbackPreviewWithGuidance(
            GeolocationStorageState state,
            int schemaVersion,
            TilesViewerPlacementSource expectedSource,
            string expectedDiagnosticSubstring)
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = state,
                StoredSchemaVersion = schemaVersion,
                StoredAnchor = state == GeolocationStorageState.Valid ? new GeolocationAnchor { SchemaVersion = schemaVersion } : null,
                NativeLatitudeDegrees = 37.7749,
                NativeLongitudeDegrees = -122.4194
            };

            TilesViewerPlacementOutcome outcome = TilesViewerPlacementBuilder.Build(context);

            Assert.IsTrue(outcome.CanLoadModel);
            Assert.IsFalse(outcome.IsUnsavedTransientPlacement);
            Assert.AreEqual(expectedSource, outcome.PlacementSource);
            Assert.IsNotNull(outcome.Placement);
            Assert.AreEqual(42.36, outcome.Placement!.Origin.LatDeg, 1e-3);
            Assert.AreEqual(-71.06, outcome.Placement.Origin.LonDeg, 1e-3);
            Assert.IsNull(outcome.UnsavedBannerMessage);
            Assert.IsNull(outcome.DefaultPreviewBannerMessage);
            StringAssert.Contains(expectedDiagnosticSubstring, outcome.DiagnosticMessage!.ToLowerInvariant());
        }

        [Test]
        public void BuildPlacement_UnsavedUnlocated_FallsBackToBostonWithDistinctPreviewAndUnsavedBanners()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 0.0,
                NativeLongitudeDegrees = 0.0,
                ActiveLocationEastWestFeet = 10.0,
                ActiveLocationNorthSouthFeet = 20.0,
                ActiveLocationElevationFeet = 5.0,
                NativeTrueNorthDegrees = 12.0,
                SurveyPointSharedEastFeet = 1.0,
                SurveyPointSharedNorthFeet = 2.0,
                Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
            };

            TilesViewerPlacementOutcome outcome = TilesViewerPlacementBuilder.Build(context);

            Assert.IsTrue(outcome.CanLoadModel);
            Assert.IsTrue(outcome.IsUnsavedTransientPlacement);
            Assert.AreEqual(TilesViewerPlacementSource.UnlocatedBostonPreview, outcome.PlacementSource);
            Assert.AreEqual("Unsaved auto-seeded location — save in Project Geolocation", outcome.UnsavedBannerMessage);
            Assert.IsNotNull(outcome.DefaultPreviewBannerMessage);
            StringAssert.Contains("Boston", outcome.DefaultPreviewBannerMessage);
            StringAssert.Contains("default preview", outcome.DefaultPreviewBannerMessage);
            Assert.IsNotNull(outcome.Placement);
            Assert.AreEqual(42.36, outcome.Placement!.Origin.LatDeg, 1e-3);
            Assert.AreEqual(-71.06, outcome.Placement.Origin.LonDeg, 1e-3);

            // Verify < 1 mm GeolocationFrame alignment against cloned Boston anchor
            GeolocationAutoSeedResult seed = GeolocationAutoSeeder.SeedFromNativeContext(context);
            GeolocationAnchor expectedAnchor = seed.DraftAnchor;
            expectedAnchor.LatitudeDegrees = 42.36;
            expectedAnchor.LongitudeDegrees = -71.06;
            var expectedFrame = new GeolocationFrame(
                expectedAnchor,
                context.ActiveLocationEastWestFeet,
                context.ActiveLocationNorthSouthFeet,
                context.ActiveLocationElevationFeet,
                context.NativeTrueNorthDegrees);
            EnuPointMeters expectedOriginEnu = expectedFrame.RevitInternalToEnu(new GeoPoint3D(0, 0, 0));
            Assert.AreEqual(expectedOriginEnu.EastMeters, outcome.Placement.OriginOffsetEnuMeters.East, 1e-3);
            Assert.AreEqual(expectedOriginEnu.NorthMeters, outcome.Placement.OriginOffsetEnuMeters.North, 1e-3);
            Assert.AreEqual(expectedOriginEnu.UpMeters, outcome.Placement.OriginOffsetEnuMeters.Up, 1e-3);
        }

        [Test]
        public void BuildPlacement_BostonDefaultFiltered_RehydratesBostonWithoutDefaultPreviewWarning()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 42.3585,
                NativeLongitudeDegrees = -71.0592,
                ActiveLocationEastWestFeet = 0.0,
                ActiveLocationNorthSouthFeet = 0.0,
                ActiveLocationElevationFeet = 0.0,
                NativeTrueNorthDegrees = 0.0,
                Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
            };

            TilesViewerPlacementOutcome outcome = TilesViewerPlacementBuilder.Build(context);

            Assert.IsTrue(outcome.CanLoadModel);
            Assert.IsTrue(outcome.IsUnsavedTransientPlacement);
            Assert.AreEqual(TilesViewerPlacementSource.BostonDefaultFiltered, outcome.PlacementSource);
            Assert.AreEqual("Unsaved auto-seeded location — save in Project Geolocation", outcome.UnsavedBannerMessage);
            Assert.IsNull(outcome.DefaultPreviewBannerMessage);
            Assert.IsNotNull(outcome.Placement);
            Assert.AreEqual(42.3585, outcome.Placement!.Origin.LatDeg, 1e-6);
            Assert.AreEqual(-71.0592, outcome.Placement.Origin.LonDeg, 1e-6);
        }

        [Test]
        public void BuildPlacement_SmartAutoSeedFromNativeSiteLocation_PreservesSharedLevelHeadingAndShowsUnsavedBanner()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 37.7749,
                NativeLongitudeDegrees = -122.4194,
                SurveyPointSharedEastFeet = 25.0,
                SurveyPointSharedNorthFeet = 40.0,
                ActiveLocationEastWestFeet = 30.0,
                ActiveLocationNorthSouthFeet = 45.0,
                ActiveLocationElevationFeet = 12.0,
                NativeTrueNorthDegrees = 22.5,
                Levels = new[] { new RevitLevelInfo("Ground Floor", 0.0) }
            };

            TilesViewerPlacementOutcome outcome = TilesViewerPlacementBuilder.Build(context);

            Assert.IsTrue(outcome.CanLoadModel);
            Assert.IsTrue(outcome.IsUnsavedTransientPlacement);
            Assert.AreEqual(TilesViewerPlacementSource.AutoSeeded, outcome.PlacementSource);
            Assert.AreEqual("Unsaved auto-seeded location — save in Project Geolocation", outcome.UnsavedBannerMessage);
            Assert.IsNull(outcome.DefaultPreviewBannerMessage);
            Assert.IsNotNull(outcome.Placement);

            GeolocationAutoSeedResult seed = GeolocationAutoSeeder.SeedFromNativeContext(context);
            var expectedFrame = new GeolocationFrame(
                seed.DraftAnchor,
                context.ActiveLocationEastWestFeet,
                context.ActiveLocationNorthSouthFeet,
                context.ActiveLocationElevationFeet,
                context.NativeTrueNorthDegrees);
            EnuPointMeters expectedOriginEnu = expectedFrame.RevitInternalToEnu(new GeoPoint3D(0, 0, 0));

            Assert.AreEqual(expectedFrame.OriginLatitudeDegrees, outcome.Placement!.Origin.LatDeg, 1e-9);
            Assert.AreEqual(expectedFrame.OriginLongitudeDegrees, outcome.Placement.Origin.LonDeg, 1e-9);
            Assert.AreEqual(expectedOriginEnu.EastMeters, outcome.Placement.OriginOffsetEnuMeters.East, 1e-3);
            Assert.AreEqual(expectedOriginEnu.NorthMeters, outcome.Placement.OriginOffsetEnuMeters.North, 1e-3);
            Assert.AreEqual(expectedOriginEnu.UpMeters, outcome.Placement.OriginOffsetEnuMeters.Up, 1e-3);
        }
    }
}
