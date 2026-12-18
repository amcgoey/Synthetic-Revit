using NUnit.Framework;
using Synthetic.Platform.Geolocation;

namespace SyntheticTests.Platform.Geolocation
{
    [TestFixture]
    [UnitTest]
    public class GeolocationSyncGuardTests
    {
        [Test]
        public void EvaluatePreflight_WhenDirtyOrUnsaved_BlocksWithSaveAnchorReason()
        {
            var anchor = new GeolocationAnchor { LatitudeDegrees = 37.7749, LongitudeDegrees = -122.4194 };
            var context = CreateContext();

            GeolocationSyncPreflight unsaved = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                context,
                hasSavedAnchor: false,
                isDirty: false,
                storedSchemaVersion: 0);

            Assert.IsFalse(unsaved.CanSync);
            Assert.AreEqual("Save Anchor before syncing to Revit", unsaved.BlockReason);

            GeolocationSyncPreflight dirty = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                context,
                hasSavedAnchor: true,
                isDirty: true,
                storedSchemaVersion: 1);

            Assert.IsFalse(dirty.CanSync);
            Assert.AreEqual("Save Anchor before syncing to Revit", dirty.BlockReason);
        }

        [Test]
        public void EvaluatePreflight_WhenNewerSchemaOrUnsupportedOrReadOnly_BlocksSync()
        {
            var anchor = new GeolocationAnchor { LatitudeDegrees = 37.7749, LongitudeDegrees = -122.4194 };

            GeolocationSyncPreflight newerSchema = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                CreateContext(),
                hasSavedAnchor: true,
                isDirty: false,
                storedSchemaVersion: 2);
            Assert.IsFalse(newerSchema.CanSync);
            StringAssert.Contains("Schema", newerSchema.BlockReason);

            GeolocationReadContextOutcome familyCtx = CreateContext();
            familyCtx.IsUnsupportedDocument = true;
            GeolocationSyncPreflight unsupported = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                familyCtx,
                hasSavedAnchor: true,
                isDirty: false,
                storedSchemaVersion: 1);
            Assert.IsFalse(unsupported.CanSync);

            GeolocationReadContextOutcome readOnlyCtx = CreateContext();
            readOnlyCtx.IsReadOnly = true;
            GeolocationSyncPreflight readOnly = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                readOnlyCtx,
                hasSavedAnchor: true,
                isDirty: false,
                storedSchemaVersion: 1);
            Assert.IsFalse(readOnly.CanSync);
        }

        [Test]
        public void EvaluatePreflight_ComputesNativeChangeSummarySiblingSitesAndGeoCoordinateSystemWarning()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                TrueNorthAngleDegrees = 355.0
            };

            GeolocationReadContextOutcome context = CreateContext();
            context.NativeLatitudeDegrees = 42.3601;
            context.NativeLongitudeDegrees = -71.0589;
            context.NativeTrueNorthDegrees = 5.0; // Shortest signed diff is -10.0 deg
            context.SiblingSiteCount = 3;
            context.GeoCoordinateSystemId = "EPSG:2227";

            GeolocationSyncPreflight preflight = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                context,
                hasSavedAnchor: true,
                isDirty: false,
                storedSchemaVersion: 1);

            Assert.IsTrue(preflight.CanSync);
            Assert.IsTrue(preflight.HasNativeChanges);
            Assert.IsTrue(preflight.LatitudeLongitudeChanged);
            Assert.IsTrue(preflight.TrueNorthChanged);
            Assert.AreEqual(3, preflight.SiblingSiteCount);
            Assert.IsTrue(preflight.HasGeoCoordinateSystemWarning);
            Assert.AreEqual("EPSG:2227", preflight.GeoCoordinateSystemId);
            StringAssert.Contains("EPSG:2227", preflight.GeoCoordinateSystemWarning);
            StringAssert.Contains("37.7749", preflight.ConfirmationMessage);
            StringAssert.Contains("-122.4194", preflight.ConfirmationMessage);
            StringAssert.Contains("355.00", preflight.ConfirmationMessage);
            StringAssert.Contains("Sibling Shared Sites: 3", preflight.ConfirmationMessage);
            StringAssert.Contains("EPSG:2227", preflight.ConfirmationMessage);
        }

        [Test]
        public void EvaluatePreflight_WhenWithinTolerancesAndNoCrs_ReportsNoNativeChangesAndNoWarning()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                TrueNorthAngleDegrees = 12.0
            };

            GeolocationReadContextOutcome context = CreateContext();
            context.NativeLatitudeDegrees = 37.7749;
            context.NativeLongitudeDegrees = -122.4194;
            context.NativeTrueNorthDegrees = 12.0;
            context.SiblingSiteCount = 0;
            context.GeoCoordinateSystemId = "   ";

            GeolocationSyncPreflight preflight = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                context,
                hasSavedAnchor: true,
                isDirty: false,
                storedSchemaVersion: 1);

            Assert.IsTrue(preflight.CanSync);
            Assert.IsFalse(preflight.HasNativeChanges);
            Assert.IsFalse(preflight.LatitudeLongitudeChanged);
            Assert.IsFalse(preflight.TrueNorthChanged);
            Assert.AreEqual(0, preflight.SiblingSiteCount);
            Assert.IsFalse(preflight.HasGeoCoordinateSystemWarning);
            Assert.IsNull(preflight.GeoCoordinateSystemWarning);
            StringAssert.Contains("No native Revit changes", preflight.ConfirmationMessage);
        }

        private static GeolocationReadContextOutcome CreateContext()
        {
            return new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.Valid,
                NativeLatitudeDegrees = 42.3601,
                NativeLongitudeDegrees = -71.0589,
                NativeTrueNorthDegrees = 0.0,
                ActiveSiteName = "Internal"
            };
        }
    }
}
