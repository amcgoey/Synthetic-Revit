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
            Assert.AreEqual(VerticalDatumMode.LocalReference, result.DraftAnchor.VerticalDatumMode);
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
        [TestCase(0.011, 0.0, null)]
        [TestCase(-0.011, 0.0, null)]
        [TestCase(0.01, 0.0, null)]
        [TestCase(-0.01, 0.0, null)]
        [TestCase(0.0, 0.011, null)]
        [TestCase(0.0, -0.011, null)]
        [TestCase(0.0, 0.01, null)]
        [TestCase(0.0, 0.0, "EPSG:2227")]
        [TestCase(0.0, 0.0, "   ")]
        public void SeedFromNativeContext_VerticalDatumInference_RespectsExactBoundaryTolerances(
            double activeLocationElevationFeet,
            double surveyPointSharedElevationFeet,
            string? geoCoordinateSystemId)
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

            Assert.AreEqual(VerticalDatumMode.LocalReference, result.DraftAnchor.VerticalDatumMode);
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

        [Test]
        public void SeedFromNativeContext_LoadedSharedLinkWithAnchor_PrioritizesLinkedModelOverNativeSiteLocation()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                NativeLatitudeDegrees = 40.7128,
                NativeLongitudeDegrees = -74.0060,
                AcquireCandidates = new[]
                {
                    new GeolocationAcquireCandidate
                    {
                        SourceKind = GeolocationSourceKind.LinkedModel,
                        DocumentTitle = "Site.rvt",
                        DocumentUniqueId = "site-1",
                        IsSharedCoordinates = true,
                        StorageState = GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new GeolocationAnchor
                        {
                            LatitudeDegrees = 37.7749,
                            LongitudeDegrees = -122.4194,
                            AnchorSharedEastFeet = 250.0,
                            AnchorSharedNorthFeet = 500.0
                        }
                    }
                }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.AreEqual(AutoSeedProvenance.LinkedModelAnchor, result.Provenance);
            Assert.AreEqual(37.7749, result.DraftAnchor.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4194, result.DraftAnchor.LongitudeDegrees, 1e-9);
            Assert.IsFalse(result.DraftAnchor.NeedsRefinement);
            Assert.AreEqual("Site.rvt", result.DraftAnchor.SourceModelTitle);
        }

        [Test]
        public void SeedFromNativeContext_MultipleCandidates_UsesDeterministicMultiLinkPrecedence()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                AcquireCandidates = new[]
                {
                    new GeolocationAcquireCandidate
                    {
                        SourceKind = GeolocationSourceKind.OpenUnlinkedDocument,
                        DocumentTitle = "A_Open.rvt",
                        StorageState = GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 10.0, LongitudeDegrees = 10.0 }
                    },
                    new GeolocationAcquireCandidate
                    {
                        SourceKind = GeolocationSourceKind.LinkedModel,
                        DocumentTitle = "A_Mirrored.rvt",
                        IsSharedCoordinates = true,
                        HasReflection = true,
                        StorageState = GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 20.0, LongitudeDegrees = 20.0 }
                    },
                    new GeolocationAcquireCandidate
                    {
                        SourceKind = GeolocationSourceKind.LinkedModel,
                        DocumentTitle = "A_Unshared.rvt",
                        IsSharedCoordinates = false,
                        StorageState = GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 30.0, LongitudeDegrees = 30.0 }
                    },
                    new GeolocationAcquireCandidate
                    {
                        SourceKind = GeolocationSourceKind.LinkedModel,
                        DocumentTitle = "Z_Site.rvt",
                        IsSharedCoordinates = true,
                        StorageState = GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 40.0, LongitudeDegrees = 40.0 }
                    },
                    new GeolocationAcquireCandidate
                    {
                        SourceKind = GeolocationSourceKind.LinkedModel,
                        DocumentTitle = "B_Site.rvt",
                        IsSharedCoordinates = true,
                        StorageState = GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 50.0, LongitudeDegrees = 50.0 }
                    }
                }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.AreEqual(AutoSeedProvenance.LinkedModelAnchor, result.Provenance);
            Assert.AreEqual("B_Site.rvt", result.DraftAnchor.SourceModelTitle);
            Assert.AreEqual(50.0, result.DraftAnchor.LatitudeDegrees, 1e-9);
            Assert.IsFalse(result.DraftAnchor.NeedsRefinement);
        }

        [Test]
        public void SeedFromNativeContext_OnlyUnsharedLinkWithAnchor_SeedsWithNeedsRefinementTrue()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                AcquireCandidates = new[]
                {
                    new GeolocationAcquireCandidate
                    {
                        SourceKind = GeolocationSourceKind.LinkedModel,
                        DocumentTitle = "Unshared.rvt",
                        IsSharedCoordinates = false,
                        StorageState = GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new GeolocationAnchor
                        {
                            LatitudeDegrees = 34.0522,
                            LongitudeDegrees = -118.2437
                        }
                    }
                }
            };

            GeolocationAutoSeedResult result = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.AreEqual(AutoSeedProvenance.LinkedModelAnchor, result.Provenance);
            Assert.IsTrue(result.DraftAnchor.NeedsRefinement);
            Assert.AreEqual("Unshared.rvt", result.DraftAnchor.SourceModelTitle);
        }

        [Test]
        public void ShouldUpgradeToSurveyedAsl_NullContext_ThrowsArgumentNullException()
        {
            Assert.Throws<System.ArgumentNullException>(() =>
                GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(null!, 2200.0));
        }

        [Test]
        public void ShouldUpgradeToSurveyedAsl_DeerValleySurveyedElevationMatchingTerrain_ReturnsTrue()
        {
            var context = new GeolocationReadContextOutcome
            {
                ActiveLocationElevationFeet = 7218.0
            };

            Assert.IsTrue(GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(context, 2200.0));
        }

        [Test]
        public void ShouldUpgradeToSurveyedAsl_UnclippedSurveyPointOnly_ReturnsFalse()
        {
            var context = new GeolocationReadContextOutcome
            {
                ActiveLocationElevationFeet = 0.0,
                SurveyPointSharedElevationFeet = 7218.0
            };

            Assert.IsFalse(GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(context, 2200.0));
        }

        [Test]
        public void ShouldUpgradeToSurveyedAsl_ActiveLocationSurveyedWithDivergentSurveyPoint_ReturnsTrue()
        {
            var context = new GeolocationReadContextOutcome
            {
                ActiveLocationElevationFeet = 7218.0,
                SurveyPointSharedElevationFeet = 100.0
            };

            Assert.IsTrue(GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(context, 2200.0));
        }

        [Test]
        [TestCase(0.0, -10.0, 0.0)]
        [TestCase(0.0, 7218.0, 2200.0)]
        [TestCase(0.01, 0.0, 0.003048)]
        [TestCase(-0.01, 0.0, -0.003048)]
        public void ShouldUpgradeToSurveyedAsl_ActiveLocationWithinZeroTolerance_ReturnsFalseBeforeAddingLevelZ(
            double activeLocationElevationFeet,
            double referenceLevelInternalZFeet,
            double terrainElevationAslMeters)
        {
            var context = new GeolocationReadContextOutcome
            {
                ActiveLocationElevationFeet = activeLocationElevationFeet
            };

            Assert.IsFalse(GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(
                context,
                terrainElevationAslMeters,
                referenceLevelInternalZFeet));
        }

        [Test]
        [TestCase(0.0, null)]
        [TestCase(100.0, null)]
        [TestCase(0.0, "UT83-NF")]
        public void ShouldUpgradeToSurveyedAsl_DeerValleyZeroOrHundredFootOrGisZero_ReturnsFalse(
            double activeLocationElevationFeet,
            string? geoCoordinateSystemId)
        {
            var context = new GeolocationReadContextOutcome
            {
                ActiveLocationElevationFeet = activeLocationElevationFeet,
                GeoCoordinateSystemId = geoCoordinateSystemId
            };

            Assert.IsFalse(GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(context, 2200.0));
        }

        [Test]
        [TestCase(-200.0, false)]
        [TestCase(-100.0, true)]
        public void ShouldUpgradeToSurveyedAsl_WithReferenceLevelInternalZFeet_AppliesOffsetWhenActiveLocationNonZero(
            double referenceLevelInternalZFeet,
            bool expected)
        {
            var context = new GeolocationReadContextOutcome
            {
                ActiveLocationElevationFeet = 7218.0
            };

            Assert.AreEqual(
                expected,
                GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(context, 2200.0, referenceLevelInternalZFeet));
        }

        [Test]
        [TestCase(2235.9, false)]
        [TestCase(2236.0, true)]
        [TestCase(2236.1, true)]
        [TestCase(2335.9, true)]
        [TestCase(2336.0, true)]
        [TestCase(2336.1, false)]
        public void ShouldUpgradeToSurveyedAsl_DeltaToleranceBoundary_RespectsExactFiftyMeters(
            double terrainElevationAslMeters,
            bool expected)
        {
            // 7500 International Feet = 2286.0 meters exactly.
            var context = new GeolocationReadContextOutcome
            {
                ActiveLocationElevationFeet = 7500.0
            };

            Assert.AreEqual(
                expected,
                GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(context, terrainElevationAslMeters));
        }
    }
}
