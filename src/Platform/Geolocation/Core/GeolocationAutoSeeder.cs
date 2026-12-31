using System;
using System.Collections.Generic;
using System.Linq;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Provenance classification for an auto-seeded geolocation draft.
    /// </summary>
    public enum AutoSeedProvenance
    {
        Unlocated = 0,
        BostonDefaultFiltered = 1,
        NativeSiteLocation = 2,
        LinkedModelAnchor = 3
    }

    /// <summary>
    /// Result of offline Smart Auto-Seeding from a read-only native Revit context snapshot.
    /// </summary>
    public sealed class GeolocationAutoSeedResult
    {
        public GeolocationAnchor DraftAnchor { get; set; } = new GeolocationAnchor();
        public AutoSeedProvenance Provenance { get; set; }
        public bool WasBostonDefaultFiltered { get; set; }
        public string ProvenanceSummary { get; set; } = string.Empty;
    }

    /// <summary>
    /// Pure offline Smart Auto-Seed and Boston-default filtering engine.
    /// </summary>
    public static class GeolocationAutoSeeder
    {
        public const double SurveyedTerrainMatchToleranceMeters = 50.0;

        private const double BostonDefaultLatitudeDegrees = 42.36;
        private const double BostonDefaultLongitudeDegrees = -71.06;
        private const double BostonMatchToleranceDegrees = 0.05;
        private const double SharedCoordinateToleranceFeet = 0.01;
        private const double TrueNorthToleranceDegrees = 0.01;
        private const double CoordinateZeroToleranceDegrees = 1e-6;

        /// <summary>
        /// Deterministically builds an unsaved <see cref="GeolocationAnchor"/> draft from a native Revit context snapshot.
        /// </summary>
        public static GeolocationAutoSeedResult SeedFromNativeContext(GeolocationReadContextOutcome context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));

            GeolocationAcquireCandidate? preferredLink = FindPreferredLinkedCandidate(context.AcquireCandidates);
            if (preferredLink != null)
            {
                GeolocationAcquireOutcome acquired = GeolocationAcquireEngine.AcquireFromCandidate(context, preferredLink);
                if (acquired.Succeeded && acquired.AcquiredAnchor != null)
                {
                    acquired.AcquiredAnchor.Provenance = AutoSeedProvenance.LinkedModelAnchor.ToString();
                    string linkKind = preferredLink.IsSharedCoordinates ? "shared link" : "unshared link";
                    return new GeolocationAutoSeedResult
                    {
                        DraftAnchor = acquired.AcquiredAnchor,
                        Provenance = AutoSeedProvenance.LinkedModelAnchor,
                        WasBostonDefaultFiltered = false,
                        ProvenanceSummary = $"Seeded from {linkKind} '{preferredLink.DocumentTitle}'"
                    };
                }
            }

            bool hasGcs = !string.IsNullOrWhiteSpace(context.GeoCoordinateSystemId);
            bool hasNonZeroShared = HasNonZeroSharedCoordinates(context);
            bool isBostonDefault = IsNearBostonDefault(context.NativeLatitudeDegrees, context.NativeLongitudeDegrees);
            bool hasNativeLatLon = Math.Abs(context.NativeLatitudeDegrees) > CoordinateZeroToleranceDegrees ||
                                   Math.Abs(context.NativeLongitudeDegrees) > CoordinateZeroToleranceDegrees;

            bool filterBoston = isBostonDefault && !hasNonZeroShared && !hasGcs;

            double seedLat = filterBoston ? 0.0 : context.NativeLatitudeDegrees;
            double seedLon = filterBoston ? 0.0 : context.NativeLongitudeDegrees;

            AutoSeedProvenance provenance;
            string provenanceSummary;
            if (filterBoston)
            {
                provenance = AutoSeedProvenance.BostonDefaultFiltered;
                provenanceSummary = "Default Boston coordinates filtered (unlocated template)";
            }
            else if (hasNativeLatLon)
            {
                provenance = AutoSeedProvenance.NativeSiteLocation;
                provenanceSummary = "Seeded from native Revit SiteLocation";
            }
            else
            {
                provenance = AutoSeedProvenance.Unlocated;
                provenanceSummary = "Unlocated (no native coordinates)";
            }

            VerticalDatumMode datumMode = InferVerticalDatumMode(context, hasGcs);
            RevitLevelInfo? closestLevel = FindClosestLevelToInternalZero(context.Levels);

            var draft = new GeolocationAnchor
            {
                SchemaVersion = GeolocationAnchor.CurrentSchemaVersion,
                LatitudeDegrees = seedLat,
                LongitudeDegrees = seedLon,
                AnchorSharedEastFeet = context.SurveyPointSharedEastFeet,
                AnchorSharedNorthFeet = context.SurveyPointSharedNorthFeet,
                TrueNorthAngleDegrees = context.NativeTrueNorthDegrees,
                VerticalDatumMode = datumMode,
                ReferenceLevelName = closestLevel?.Name,
                ReferenceLevelInternalZFeet = closestLevel?.InternalElevationFeet ?? 0.0,
                GroundElevationAslMeters = 0.0,
                VerticalNudgeMeters = 0.0,
                Provenance = provenance.ToString()
            };

            return new GeolocationAutoSeedResult
            {
                DraftAnchor = draft,
                Provenance = provenance,
                WasBostonDefaultFiltered = filterBoston,
                ProvenanceSummary = provenanceSummary
            };
        }

        /// <summary>
        /// Always returns <see cref="VerticalDatumMode.LocalReference"/> offline per ADR-0032's global default policy
        /// (including offline callers such as <c>ProjectGeolocationViewModel</c> and <c>TilesViewerPlacementBuilder</c>).
        /// Parameter signature is retained for source compatibility. Online auto-seed upgrades to
        /// <see cref="VerticalDatumMode.SurveyedAsl"/> only via <see cref="ShouldUpgradeToSurveyedAsl"/>.
        /// </summary>
        public static VerticalDatumMode InferVerticalDatumMode(GeolocationReadContextOutcome context, bool hasGeoCoordinateSystemId)
        {
            return VerticalDatumMode.LocalReference;
        }

        /// <summary>
        /// Returns true when the project's ActiveProjectLocation elevation is meaningfully non-zero (&gt; 0.01 ft)
        /// and (including optional <paramref name="referenceLevelInternalZFeet"/>) agrees with Google terrain
        /// elevation within <paramref name="maxDeltaMeters"/>. Evaluates
        /// <see cref="GeolocationReadContextOutcome.ActiveLocationElevationFeet"/> exclusively because an unclipped
        /// Survey Point moves only the marker icon (ADR-0032).
        /// </summary>
        public static bool ShouldUpgradeToSurveyedAsl(
            GeolocationReadContextOutcome context,
            double terrainElevationAslMeters,
            double referenceLevelInternalZFeet = 0.0,
            double maxDeltaMeters = SurveyedTerrainMatchToleranceMeters)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));

            if (Math.Abs(context.ActiveLocationElevationFeet) <= SharedCoordinateToleranceFeet)
            {
                return false;
            }

            double effectiveElevationMeters = GeolocationFrame.InternationalFeetToMeters(
                context.ActiveLocationElevationFeet + referenceLevelInternalZFeet);
            return Math.Abs(effectiveElevationMeters - terrainElevationAslMeters) <= maxDeltaMeters;
        }

        /// <summary>
        /// Returns the project level closest to internal Z = 0, breaking ties deterministically by name.
        /// </summary>
        public static RevitLevelInfo? FindClosestLevelToInternalZero(IReadOnlyList<RevitLevelInfo>? levels)
        {
            if (levels == null || levels.Count == 0)
            {
                return null;
            }

            return levels
                .OrderBy(l => Math.Abs(l.InternalElevationFeet))
                .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }

        private static GeolocationAcquireCandidate? FindPreferredLinkedCandidate(
            IReadOnlyList<GeolocationAcquireCandidate>? candidates)
        {
            if (candidates == null || candidates.Count == 0)
            {
                return null;
            }

            return candidates
                .Where(c => c != null &&
                            c.SourceKind == GeolocationSourceKind.LinkedModel &&
                            c.HasValidAnchor &&
                            !c.HasReflection &&
                            !c.LinkInstanceTransform.HasReflection)
                .OrderByDescending(c => c.IsSharedCoordinates)
                .ThenBy(c => c.DocumentTitle, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.LinkInstanceName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.DocumentUniqueId ?? string.Empty, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        private static bool IsNearBostonDefault(double latitudeDegrees, double longitudeDegrees)
        {
            return Math.Abs(latitudeDegrees - BostonDefaultLatitudeDegrees) <= BostonMatchToleranceDegrees &&
                   Math.Abs(longitudeDegrees - BostonDefaultLongitudeDegrees) <= BostonMatchToleranceDegrees;
        }

        private static bool HasNonZeroSharedCoordinates(GeolocationReadContextOutcome context)
        {
            return Math.Abs(context.SurveyPointSharedEastFeet) > SharedCoordinateToleranceFeet ||
                   Math.Abs(context.SurveyPointSharedNorthFeet) > SharedCoordinateToleranceFeet ||
                   Math.Abs(context.SurveyPointSharedElevationFeet) > SharedCoordinateToleranceFeet ||
                   Math.Abs(context.ActiveLocationEastWestFeet) > SharedCoordinateToleranceFeet ||
                   Math.Abs(context.ActiveLocationNorthSouthFeet) > SharedCoordinateToleranceFeet ||
                   Math.Abs(context.ActiveLocationElevationFeet) > SharedCoordinateToleranceFeet ||
                   Math.Abs(context.NativeTrueNorthDegrees) > TrueNorthToleranceDegrees;
        }
    }
}
