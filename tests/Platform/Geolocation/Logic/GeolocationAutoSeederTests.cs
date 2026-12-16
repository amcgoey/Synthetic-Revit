using NUnit.Framework;
using Synthetic.Platform.Geolocation;

namespace SyntheticTests.Platform.Geolocation
{
    [TestFixture]
    [UnitTest]
    public class GeolocationAutoSeederTests
    {
        [Test]
        public void SeedFromNativeContext_BostonDefaultWithZeroSharedCoordinates_FiltersOutBostonToZero()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                NativeLatitudeDegrees = 42.3583333,
                NativeLongitudeDegrees = -71.0616667,
                Levels = new[]
                {
                    new RevitLevelInfo("Level 1", 0.0),
                    new RevitLevelInfo("Level 2", 12.0)
                }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.IsTrue(result.WasBostonDefaultFiltered);
            Assert.AreEqual(AutoSeedProvenance.BostonDefaultFiltered, result.Provenance);
            Assert.AreEqual(0.0, result.DraftAnchor.LatitudeDegrees, 1e-9);
            Assert.AreEqual(0.0, result.DraftAnchor.LongitudeDegrees, 1e-9);
            Assert.AreEqual(VerticalDatumMode.LocalReference, result.DraftAnchor.VerticalDatumMode);
            Assert.AreEqual("Level 1", result.DraftAnchor.ReferenceLevelName);
            Assert.AreEqual(0.0, result.DraftAnchor.GroundElevationAslMeters, 1e-9);
        }

        [Test]
        public void SeedFromNativeContext_BostonCoordinatesWithNonZeroSharedCoordinates_PreservesBoston()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                NativeLatitudeDegrees = 42.36,
                NativeLongitudeDegrees = -71.06,
                SurveyPointSharedEastFeet = 500.0,
                SurveyPointSharedNorthFeet = 250.0,
                Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.IsFalse(result.WasBostonDefaultFiltered);
            Assert.AreEqual(AutoSeedProvenance.NativeSiteLocation, result.Provenance);
            Assert.AreEqual(42.36, result.DraftAnchor.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-71.06, result.DraftAnchor.LongitudeDegrees, 1e-9);
            Assert.AreEqual(500.0, result.DraftAnchor.AnchorSharedEastFeet, 1e-9);
            Assert.AreEqual(250.0, result.DraftAnchor.AnchorSharedNorthFeet, 1e-9);
        }

        [Test]
        public void SeedFromNativeContext_BostonCoordinatesWithGeoCoordinateSystemId_PreservesBostonAndInfersSurveyedAsl()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                NativeLatitudeDegrees = 42.3583,
                NativeLongitudeDegrees = -71.0617,
                GeoCoordinateSystemId = "EPSG:2249",
                Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.IsFalse(result.WasBostonDefaultFiltered);
            Assert.AreEqual(AutoSeedProvenance.NativeSiteLocation, result.Provenance);
            Assert.AreEqual(42.3583, result.DraftAnchor.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-71.0617, result.DraftAnchor.LongitudeDegrees, 1e-9);
            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, result.DraftAnchor.VerticalDatumMode);
        }

        [Test]
        public void SeedFromNativeContext_NonBostonSiteLocation_PreservesCoordinatesEvenWithZeroShared()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                NativeLatitudeDegrees = 37.7749,
                NativeLongitudeDegrees = -122.4194,
                NativeTrueNorthDegrees = 12.5,
                Levels = new[] { new RevitLevelInfo("Ground", 0.0) }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.IsFalse(result.WasBostonDefaultFiltered);
            Assert.AreEqual(AutoSeedProvenance.NativeSiteLocation, result.Provenance);
            Assert.AreEqual(37.7749, result.DraftAnchor.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4194, result.DraftAnchor.LongitudeDegrees, 1e-9);
            Assert.AreEqual(12.5, result.DraftAnchor.TrueNorthAngleDegrees, 1e-9);
        }

        [Test]
        [TestCase(0.011, 0.0, null, VerticalDatumMode.SurveyedAsl)]
        [TestCase(-0.011, 0.0, null, VerticalDatumMode.SurveyedAsl)]
        [TestCase(0.01, 0.0, null, VerticalDatumMode.LocalReference)]
        [TestCase(-0.01, 0.0, null, VerticalDatumMode.LocalReference)]
        [TestCase(0.0, 0.011, null, VerticalDatumMode.SurveyedAsl)]
        [TestCase(0.0, -0.011, null, VerticalDatumMode.SurveyedAsl)]
        [TestCase(0.0, 0.01, null, VerticalDatumMode.LocalReference)]
        [TestCase(0.0, 0.0, "EPSG:2227", VerticalDatumMode.SurveyedAsl)]
        [TestCase(0.0, 0.0, "   ", VerticalDatumMode.LocalReference)]
        public void SeedFromNativeContext_VerticalDatumInference_RespectsExactBoundaryTolerances(
            double activeLocationElevationFeet,
            double surveyPointSharedElevationFeet,
            string? geoCoordinateSystemId,
            VerticalDatumMode expectedMode)
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                NativeLatitudeDegrees = 40.7128,
                NativeLongitudeDegrees = -74.0060,
                ActiveLocationElevationFeet = activeLocationElevationFeet,
                SurveyPointSharedElevationFeet = surveyPointSharedElevationFeet,
                GeoCoordinateSystemId = geoCoordinateSystemId,
                Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.AreEqual(expectedMode, result.DraftAnchor.VerticalDatumMode);
        }

        [Test]
        public void SeedFromNativeContext_LocalReference_SelectsLevelClosestToInternalZero()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                NativeLatitudeDegrees = 0.0,
                NativeLongitudeDegrees = 0.0,
                Levels = new[]
                {
                    new RevitLevelInfo("Basement", -12.0),
                    new RevitLevelInfo("Podium", -2.5),
                    new RevitLevelInfo("Entry", 4.0),
                    new RevitLevelInfo("Roof", 24.0)
                }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.AreEqual(AutoSeedProvenance.Unlocated, result.Provenance);
            Assert.AreEqual(VerticalDatumMode.LocalReference, result.DraftAnchor.VerticalDatumMode);
            Assert.AreEqual("Podium", result.DraftAnchor.ReferenceLevelName);
            Assert.AreEqual(-2.5, result.DraftAnchor.ReferenceLevelInternalZFeet, 1e-9);
            Assert.AreEqual(0.0, result.DraftAnchor.GroundElevationAslMeters, 1e-9);
        }
    }
}
