using NUnit.Framework;
using Synthetic.Platform.Geolocation;

namespace SyntheticTests.Platform.Geolocation
{
    [TestFixture]
    [UnitTest]
    public class GeolocationDriftDetectorTests
    {
        [Test]
        public void DetectRevitDrift_WhenNoSavedAnchorOrMissingBaseline_ReturnsNotDrifted()
        {
            var noAnchorContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 37.7749,
                NativeLongitudeDegrees = -122.4194
            };

            Assert.IsFalse(GeolocationDriftDetector.DetectRevitDrift(noAnchorContext).NativeDrifted);

            var missingBaselineContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.Valid,
                StoredAnchor = new GeolocationAnchor { NativeBaseline = null },
                NativeLatitudeDegrees = 37.7749
            };

            Assert.IsFalse(GeolocationDriftDetector.DetectRevitDrift(missingBaselineContext).NativeDrifted);
        }

        [Test]
        public void DetectRevitDrift_LatitudeAndLongitudeTolerances_FlagOnlyBeyondOneEMinusFiveDegrees()
        {
            GeolocationReadContextOutcome atBoundary = CreateMatchingContext();
            atBoundary.NativeLatitudeDegrees += 0.9e-5;
            atBoundary.NativeLongitudeDegrees -= 0.9e-5;

            Assert.IsFalse(GeolocationDriftDetector.DetectRevitDrift(atBoundary).NativeDrifted);

            GeolocationReadContextOutcome latExceeded = CreateMatchingContext();
            latExceeded.NativeLatitudeDegrees += 1.1e-5;
            GeolocationDriftReport latReport = GeolocationDriftDetector.DetectRevitDrift(latExceeded);

            Assert.IsTrue(latReport.NativeDrifted);
            Assert.IsTrue(latReport.SiteLocationDrifted);

            GeolocationReadContextOutcome lonExceeded = CreateMatchingContext();
            lonExceeded.NativeLongitudeDegrees -= 1.1e-5;
            GeolocationDriftReport lonReport = GeolocationDriftDetector.DetectRevitDrift(lonExceeded);

            Assert.IsTrue(lonReport.NativeDrifted);
            Assert.IsTrue(lonReport.SiteLocationDrifted);
        }

        [TestCase(359.995, 0.005, false)]
        [TestCase(359.99, 0.01, true)]
        [TestCase(-179.995, 179.995, false)]
        [TestCase(-179.99, 179.99, true)]
        [TestCase(180.0, -180.0, false)]
        [TestCase(45.009, 45.0, false)]
        [TestCase(45.011, 45.0, true)]
        public void DetectRevitDrift_TrueNorthModulo360WrapAround_EvaluatesShortestSignedDiff(
            double baselineTrueNorth,
            double liveTrueNorth,
            bool expectedDrifted)
        {
            GeolocationReadContextOutcome context = CreateMatchingContext();
            context.StoredAnchor!.NativeBaseline!.TrueNorthAngleDegrees = baselineTrueNorth;
            context.NativeTrueNorthDegrees = liveTrueNorth;

            GeolocationDriftReport report = GeolocationDriftDetector.DetectRevitDrift(context);

            Assert.AreEqual(expectedDrifted, report.NativeDrifted);
            Assert.AreEqual(expectedDrifted, report.TrueNorthDrifted);
        }

        [Test]
        public void DetectRevitDrift_SurveyPointSharedAndInternalOriginShared_FlagBeyondPointZeroFiveFeet()
        {
            GeolocationReadContextOutcome withinSurveyTolerance = CreateMatchingContext();
            withinSurveyTolerance.SurveyPointSharedEastFeet += 0.049;
            withinSurveyTolerance.ActiveLocationNorthSouthFeet -= 0.049;

            Assert.IsFalse(GeolocationDriftDetector.DetectRevitDrift(withinSurveyTolerance).NativeDrifted);

            GeolocationReadContextOutcome surveyExceeded = CreateMatchingContext();
            surveyExceeded.SurveyPointSharedEastFeet += 0.051;
            GeolocationDriftReport surveyReport = GeolocationDriftDetector.DetectRevitDrift(surveyExceeded);

            Assert.IsTrue(surveyReport.NativeDrifted);
            Assert.IsTrue(surveyReport.SurveyPointSharedDrifted);
            Assert.IsFalse(surveyReport.InternalOriginSharedDrifted);

            GeolocationReadContextOutcome internalOriginExceeded = CreateMatchingContext();
            internalOriginExceeded.ActiveLocationNorthSouthFeet += 0.051;
            GeolocationDriftReport originReport = GeolocationDriftDetector.DetectRevitDrift(internalOriginExceeded);

            Assert.IsTrue(originReport.NativeDrifted);
            Assert.IsFalse(originReport.SurveyPointSharedDrifted);
            Assert.IsTrue(originReport.InternalOriginSharedDrifted);
        }

        [Test]
        public void DetectRevitDrift_GeoCoordinateSystemId_NormalizesNullToEmpty()
        {
            GeolocationReadContextOutcome nullVsEmpty = CreateMatchingContext();
            nullVsEmpty.StoredAnchor!.NativeBaseline!.GeoCoordinateSystemId = null;
            nullVsEmpty.GeoCoordinateSystemId = string.Empty;

            GeolocationDriftReport nullEmptyReport = GeolocationDriftDetector.DetectRevitDrift(nullVsEmpty);
            Assert.IsFalse(nullEmptyReport.NativeDrifted);
            Assert.IsFalse(nullEmptyReport.GeoCoordinateSystemIdChanged);

            GeolocationReadContextOutcome changed = CreateMatchingContext();
            changed.StoredAnchor!.NativeBaseline!.GeoCoordinateSystemId = null;
            changed.GeoCoordinateSystemId = "EPSG:2227";

            GeolocationDriftReport changedReport = GeolocationDriftDetector.DetectRevitDrift(changed);
            Assert.IsTrue(changedReport.NativeDrifted);
            Assert.IsTrue(changedReport.GeoCoordinateSystemIdChanged);
        }

        [Test]
        public void CreateBaseline_CapturesAllNativeFieldsIncludingActiveSiteName()
        {
            var context = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                NativeLatitudeDegrees = 37.7749,
                NativeLongitudeDegrees = -122.4194,
                NativeTrueNorthDegrees = 12.25,
                SurveyPointSharedEastFeet = 100.0,
                SurveyPointSharedNorthFeet = 200.0,
                SurveyPointSharedElevationFeet = 30.0,
                ActiveLocationEastWestFeet = 10.0,
                ActiveLocationNorthSouthFeet = 20.0,
                ActiveLocationElevationFeet = 5.0,
                ActiveSiteName = "Shared Site A",
                GeoCoordinateSystemId = "EPSG:2227"
            };

            NativeRevitBaseline baseline = GeolocationDriftDetector.CreateBaseline(context);

            Assert.AreEqual(37.7749, baseline.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4194, baseline.LongitudeDegrees, 1e-9);
            Assert.AreEqual(12.25, baseline.TrueNorthAngleDegrees, 1e-9);
            Assert.AreEqual(100.0, baseline.SurveyPointSharedEastFeet, 1e-9);
            Assert.AreEqual(200.0, baseline.SurveyPointSharedNorthFeet, 1e-9);
            Assert.AreEqual(30.0, baseline.SurveyPointSharedElevationFeet, 1e-9);
            Assert.AreEqual(10.0, baseline.InternalOriginSharedEastFeet, 1e-9);
            Assert.AreEqual(20.0, baseline.InternalOriginSharedNorthFeet, 1e-9);
            Assert.AreEqual(5.0, baseline.InternalOriginSharedElevationFeet, 1e-9);
            Assert.AreEqual("Shared Site A", baseline.ActiveSiteName);
            Assert.AreEqual("EPSG:2227", baseline.GeoCoordinateSystemId);
        }

        private static GeolocationReadContextOutcome CreateMatchingContext()
        {
            var baseline = new NativeRevitBaseline
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                TrueNorthAngleDegrees = 15.0,
                SurveyPointSharedEastFeet = 100.0,
                SurveyPointSharedNorthFeet = 200.0,
                SurveyPointSharedElevationFeet = 10.0,
                InternalOriginSharedEastFeet = 50.0,
                InternalOriginSharedNorthFeet = 60.0,
                InternalOriginSharedElevationFeet = 5.0,
                ActiveSiteName = "Internal",
                GeoCoordinateSystemId = "EPSG:2227"
            };

            return new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.Valid,
                StoredAnchor = new GeolocationAnchor
                {
                    LatitudeDegrees = 37.7749,
                    LongitudeDegrees = -122.4194,
                    TrueNorthAngleDegrees = 15.0,
                    NativeBaseline = baseline
                },
                NativeLatitudeDegrees = 37.7749,
                NativeLongitudeDegrees = -122.4194,
                NativeTrueNorthDegrees = 15.0,
                SurveyPointSharedEastFeet = 100.0,
                SurveyPointSharedNorthFeet = 200.0,
                SurveyPointSharedElevationFeet = 10.0,
                ActiveLocationEastWestFeet = 50.0,
                ActiveLocationNorthSouthFeet = 60.0,
                ActiveLocationElevationFeet = 5.0,
                ActiveSiteName = "Internal",
                GeoCoordinateSystemId = "EPSG:2227"
            };
        }
    }
}
