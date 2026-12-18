using System;
using System.Collections.Generic;
using System.Globalization;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Detailed result of comparing live native Revit geolocation state against a saved <see cref="NativeRevitBaseline"/>.
    /// </summary>
    public sealed class GeolocationDriftReport
    {
        /// <summary>
        /// Gets a non-drifted report.
        /// </summary>
        public static GeolocationDriftReport None { get; } = new GeolocationDriftReport();

        public bool NativeDrifted { get; set; }
        public bool SiteLocationDrifted { get; set; }
        public bool TrueNorthDrifted { get; set; }
        public bool SurveyPointSharedDrifted { get; set; }
        public bool InternalOriginSharedDrifted { get; set; }
        public bool GeoCoordinateSystemIdChanged { get; set; }
        public string Summary { get; set; } = string.Empty;
    }

    /// <summary>
    /// Pure drift detector comparing live Revit site/coordinate state against a saved <see cref="NativeRevitBaseline"/>.
    /// </summary>
    public static class GeolocationDriftDetector
    {
        public const double LatitudeLongitudeToleranceDegrees = 1e-5;
        public const double TrueNorthToleranceDegrees = 0.01;
        public const double SharedCoordinateToleranceFeet = 0.05;

        /// <summary>
        /// Captures a <see cref="NativeRevitBaseline"/> snapshot from a <see cref="GeolocationReadContextOutcome"/>.
        /// </summary>
        public static NativeRevitBaseline CreateBaseline(GeolocationReadContextOutcome context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));

            return new NativeRevitBaseline
            {
                LatitudeDegrees = context.NativeLatitudeDegrees,
                LongitudeDegrees = context.NativeLongitudeDegrees,
                TrueNorthAngleDegrees = context.NativeTrueNorthDegrees,
                SurveyPointSharedEastFeet = context.SurveyPointSharedEastFeet,
                SurveyPointSharedNorthFeet = context.SurveyPointSharedNorthFeet,
                SurveyPointSharedElevationFeet = context.SurveyPointSharedElevationFeet,
                InternalOriginSharedEastFeet = context.ActiveLocationEastWestFeet,
                InternalOriginSharedNorthFeet = context.ActiveLocationNorthSouthFeet,
                InternalOriginSharedElevationFeet = context.ActiveLocationElevationFeet,
                ActiveSiteName = context.ActiveSiteName,
                GeoCoordinateSystemId = context.GeoCoordinateSystemId
            };
        }

        /// <summary>
        /// Detects whether live native Revit coordinates or coordinate system drifted from the stored anchor baseline.
        /// </summary>
        public static GeolocationDriftReport DetectRevitDrift(GeolocationReadContextOutcome? context)
        {
            if (context == null ||
                !context.Succeeded ||
                context.IsUnsupportedDocument ||
                context.StorageState != GeolocationStorageState.Valid ||
                context.StoredAnchor == null ||
                context.StoredAnchor.NativeBaseline == null)
            {
                return GeolocationDriftReport.None;
            }

            return DetectRevitDrift(context.StoredAnchor.NativeBaseline, context);
        }

        /// <summary>
        /// Detects whether live native Revit coordinates or coordinate system drifted from <paramref name="baseline"/>.
        /// </summary>
        public static GeolocationDriftReport DetectRevitDrift(
            NativeRevitBaseline? baseline,
            GeolocationReadContextOutcome? context)
        {
            if (baseline == null || context == null || !context.Succeeded || context.IsUnsupportedDocument)
            {
                return GeolocationDriftReport.None;
            }

            double latDiff = Math.Abs(context.NativeLatitudeDegrees - baseline.LatitudeDegrees);
            double lonDiff = Math.Abs(context.NativeLongitudeDegrees - baseline.LongitudeDegrees);
            bool siteLocationDrifted =
                latDiff > LatitudeLongitudeToleranceDegrees ||
                lonDiff > LatitudeLongitudeToleranceDegrees;

            double trueNorthDiff = Math.Abs(
                ShortestSignedAngleDiffDegrees(context.NativeTrueNorthDegrees, baseline.TrueNorthAngleDegrees));
            bool trueNorthDrifted = trueNorthDiff > TrueNorthToleranceDegrees;

            double surveyPointDistanceFeet = Distance3D(
                context.SurveyPointSharedEastFeet - baseline.SurveyPointSharedEastFeet,
                context.SurveyPointSharedNorthFeet - baseline.SurveyPointSharedNorthFeet,
                context.SurveyPointSharedElevationFeet - baseline.SurveyPointSharedElevationFeet);
            bool surveyPointDrifted = surveyPointDistanceFeet > SharedCoordinateToleranceFeet;

            double internalOriginDistanceFeet = Distance3D(
                context.ActiveLocationEastWestFeet - baseline.InternalOriginSharedEastFeet,
                context.ActiveLocationNorthSouthFeet - baseline.InternalOriginSharedNorthFeet,
                context.ActiveLocationElevationFeet - baseline.InternalOriginSharedElevationFeet);
            bool internalOriginDrifted = internalOriginDistanceFeet > SharedCoordinateToleranceFeet;

            string normalizedBaselineCrs = baseline.GeoCoordinateSystemId ?? string.Empty;
            string normalizedLiveCrs = context.GeoCoordinateSystemId ?? string.Empty;
            bool crsChanged = !string.Equals(normalizedLiveCrs, normalizedBaselineCrs, StringComparison.Ordinal);

            bool nativeDrifted =
                siteLocationDrifted ||
                trueNorthDrifted ||
                surveyPointDrifted ||
                internalOriginDrifted ||
                crsChanged;

            if (!nativeDrifted)
            {
                return GeolocationDriftReport.None;
            }

            var reasons = new List<string>();
            if (siteLocationDrifted)
            {
                reasons.Add("Site Lat/Lon");
            }
            if (trueNorthDrifted)
            {
                reasons.Add(string.Format(CultureInfo.InvariantCulture, "True North ({0:F2}°)", trueNorthDiff));
            }
            if (surveyPointDrifted)
            {
                reasons.Add(string.Format(CultureInfo.InvariantCulture, "Survey Point Shared ({0:F2} ft)", surveyPointDistanceFeet));
            }
            if (internalOriginDrifted)
            {
                reasons.Add(string.Format(CultureInfo.InvariantCulture, "Internal Origin Shared ({0:F2} ft)", internalOriginDistanceFeet));
            }
            if (crsChanged)
            {
                reasons.Add("GeoCoordinateSystemId");
            }

            return new GeolocationDriftReport
            {
                NativeDrifted = true,
                SiteLocationDrifted = siteLocationDrifted,
                TrueNorthDrifted = trueNorthDrifted,
                SurveyPointSharedDrifted = surveyPointDrifted,
                InternalOriginSharedDrifted = internalOriginDrifted,
                GeoCoordinateSystemIdChanged = crsChanged,
                Summary = $"Native Revit state drifted from saved anchor: {string.Join(", ", reasons)}."
            };
        }

        /// <summary>
        /// Computes the shortest signed angular difference (target - source) wrapped into (-180, 180] degrees.
        /// </summary>
        public static double ShortestSignedAngleDiffDegrees(double targetDegrees, double sourceDegrees)
        {
            double diff = (targetDegrees - sourceDegrees) % 360.0;
            if (diff > 180.0)
            {
                diff -= 360.0;
            }
            if (diff <= -180.0)
            {
                diff += 360.0;
            }
            return diff;
        }

        private static double Distance3D(double dx, double dy, double dz)
        {
            return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        }
    }
}
