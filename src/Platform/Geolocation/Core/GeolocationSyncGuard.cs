using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Pre-flight evaluation summary produced before syncing a saved <see cref="GeolocationAnchor"/> to Revit.
    /// </summary>
    public sealed class GeolocationSyncPreflight
    {
        public bool CanSync { get; set; }
        public string? BlockReason { get; set; }
        public bool HasNativeChanges { get; set; }
        public bool LatitudeLongitudeChanged { get; set; }
        public bool TrueNorthChanged { get; set; }
        public int SiblingSiteCount { get; set; }
        public string? GeoCoordinateSystemId { get; set; }
        public bool HasGeoCoordinateSystemWarning { get; set; }
        public string? GeoCoordinateSystemWarning { get; set; }
        public IReadOnlyList<string> ChangeSummaryLines { get; set; } = Array.Empty<string>();
        public string ConfirmationMessage { get; set; } = string.Empty;
    }

    /// <summary>
    /// Pure pre-flight guard evaluator for <see cref="IRevitGeolocationAdapter.SyncToRevit"/>.
    /// </summary>
    public static class GeolocationSyncGuard
    {
        /// <summary>
        /// Evaluates whether the anchor can be synced to Revit and summarizes native changes, sibling sites, and coordinate system warnings.
        /// </summary>
        public static GeolocationSyncPreflight EvaluatePreflight(
            GeolocationAnchor? anchor,
            GeolocationReadContextOutcome? context,
            bool hasSavedAnchor,
            bool isDirty,
            int storedSchemaVersion)
        {
            if (context == null || !context.Succeeded)
            {
                return Blocked(context?.ErrorMessage ?? "Revit geolocation context is unavailable.");
            }

            if (context.IsUnsupportedDocument)
            {
                return Blocked(context.ErrorMessage ?? "Project Geolocation is only supported in Revit project documents (.rvt).");
            }

            if (storedSchemaVersion > GeolocationAnchor.CurrentSchemaVersion ||
                (anchor != null && anchor.SchemaVersion > GeolocationAnchor.CurrentSchemaVersion))
            {
                return Blocked($"Cannot sync a newer-schema Geolocation Anchor (Schema v{storedSchemaVersion} > v{GeolocationAnchor.CurrentSchemaVersion}).");
            }

            if (isDirty || !hasSavedAnchor || anchor == null)
            {
                return Blocked("Save Anchor before syncing to Revit");
            }

            if (context.IsReadOnly)
            {
                return Blocked($"Document '{context.DocumentTitle}' is read-only and cannot sync to Revit.");
            }

            double latDiff = Math.Abs(anchor.LatitudeDegrees - context.NativeLatitudeDegrees);
            double lonDiff = Math.Abs(anchor.LongitudeDegrees - context.NativeLongitudeDegrees);
            bool latLonChanged =
                latDiff > GeolocationDriftDetector.LatitudeLongitudeToleranceDegrees ||
                lonDiff > GeolocationDriftDetector.LatitudeLongitudeToleranceDegrees;

            double trueNorthDiff = Math.Abs(
                GeolocationDriftDetector.ShortestSignedAngleDiffDegrees(
                    anchor.TrueNorthAngleDegrees,
                    context.NativeTrueNorthDegrees));
            bool trueNorthChanged = trueNorthDiff > GeolocationDriftDetector.TrueNorthToleranceDegrees;

            bool hasNativeChanges = latLonChanged || trueNorthChanged;
            var changeLines = new List<string>();

            if (latLonChanged)
            {
                changeLines.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "SiteLocation Lat/Lon: ({0:F6}°, {1:F6}°) -> ({2:F6}°, {3:F6}°)",
                    context.NativeLatitudeDegrees,
                    context.NativeLongitudeDegrees,
                    anchor.LatitudeDegrees,
                    anchor.LongitudeDegrees));
            }

            if (trueNorthChanged)
            {
                changeLines.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "ActiveProjectLocation True North (at XYZ.Zero): {0:F2}° -> {1:F2}°",
                    context.NativeTrueNorthDegrees,
                    anchor.TrueNorthAngleDegrees));
            }

            if (!hasNativeChanges)
            {
                changeLines.Add("No native Revit changes detected (SiteLocation and True North already match within tolerance).");
            }

            int siblingSiteCount = Math.Max(0, context.SiblingSiteCount);
            string? crsId = string.IsNullOrWhiteSpace(context.GeoCoordinateSystemId)
                ? null
                : context.GeoCoordinateSystemId!.Trim();
            bool hasCrsWarning = crsId != null;
            string? crsWarning = hasCrsWarning
                ? $"Warning: Native Revit GeoCoordinateSystemId '{crsId}' is active. Syncing will update SiteLocation Lat/Lon and ActiveProjectLocation True North without calling ResetSharedCoordinates()."
                : null;

            var sb = new StringBuilder();
            sb.AppendLine("Sync saved Geolocation Anchor to native Revit?");
            sb.AppendLine();
            sb.AppendLine("Native Revit changes:");
            foreach (string line in changeLines)
            {
                sb.AppendLine($"• {line}");
            }

            sb.AppendLine();
            sb.AppendLine($"Sibling Shared Sites: {siblingSiteCount} (will not be modified)");
            sb.AppendLine("PlaceName and TimeZone will be preserved.");

            if (crsWarning != null)
            {
                sb.AppendLine();
                sb.AppendLine(crsWarning);
            }

            return new GeolocationSyncPreflight
            {
                CanSync = true,
                HasNativeChanges = hasNativeChanges,
                LatitudeLongitudeChanged = latLonChanged,
                TrueNorthChanged = trueNorthChanged,
                SiblingSiteCount = siblingSiteCount,
                GeoCoordinateSystemId = crsId,
                HasGeoCoordinateSystemWarning = hasCrsWarning,
                GeoCoordinateSystemWarning = crsWarning,
                ChangeSummaryLines = changeLines,
                ConfirmationMessage = sb.ToString().TrimEnd()
            };
        }

        private static GeolocationSyncPreflight Blocked(string reason)
        {
            return new GeolocationSyncPreflight
            {
                CanSync = false,
                BlockReason = reason
            };
        }
    }
}
