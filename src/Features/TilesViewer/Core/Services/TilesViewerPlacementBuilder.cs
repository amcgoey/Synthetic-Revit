using System;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Classifies how a model's placement was resolved for viewer banner messaging.
    /// </summary>
    public enum TilesViewerPlacementSource
    {
        None = 0,
        SavedAnchor = 1,
        AutoSeeded = 2,
        BostonDefaultFiltered = 3,
        UnlocatedBostonPreview = 4,
        CorruptAnchorFallback = 5,
        NewerSchemaFallback = 6
    }

    /// <summary>
    /// Typed outcome of resolving a <see cref="ModelPlacementPayload"/> from Revit geolocation context.
    /// </summary>
    public sealed class TilesViewerPlacementOutcome
    {
        public bool CanLoadModel { get; set; }
        public bool IsUnsavedTransientPlacement { get; set; }
        public TilesViewerPlacementSource PlacementSource { get; set; }
        public ModelPlacementPayload? Placement { get; set; }
        public GeolocationFrame? ResolvedFrame { get; set; }
        public string? DiagnosticMessage { get; set; }
        public string? UnsavedBannerMessage { get; set; }
        public string? DefaultPreviewBannerMessage { get; set; }
    }

    /// <summary>
    /// Resolves <see cref="ModelPlacementPayload"/> from <see cref="GeolocationReadContextOutcome"/>
    /// using <see cref="GeolocationFrame"/> for saved anchors (<c>SchemaVersion &lt;= 1</c>)
    /// or transient Smart Auto-Seed (Boston-inclusive) when no anchor is saved.
    /// </summary>
    public static class TilesViewerPlacementBuilder
    {
        private const double BostonFallbackLatitudeDegrees = 42.36;
        private const double BostonFallbackLongitudeDegrees = -71.06;
        private const string UnsavedAutoSeedBannerText = "Unsaved auto-seeded location — save in Project Geolocation";
        private const string UnlocatedBostonPreviewBannerText =
            "Model has no site coordinates (0, 0) — Boston (42.36, -71.06) is shown as a default preview. Set site coordinates in Project Geolocation.";

        public static TilesViewerPlacementOutcome Build(GeolocationReadContextOutcome? context)
        {
            return BuildForAnchor(context, draftAnchorOverride: null);
        }

        public static TilesViewerPlacementOutcome BuildForAnchor(
            GeolocationReadContextOutcome? context,
            GeolocationAnchor? draftAnchorOverride)
        {
            if (context == null || !context.Succeeded)
            {
                return new TilesViewerPlacementOutcome
                {
                    CanLoadModel = false,
                    PlacementSource = TilesViewerPlacementSource.None,
                    DiagnosticMessage = context?.ErrorMessage ?? "Unable to read project geolocation context."
                };
            }

            GeolocationAnchor anchor;
            bool isTransient = false;
            TilesViewerPlacementSource placementSource;
            string? diagnostic = null;
            string? unsavedBanner = null;
            string? defaultPreviewBanner = null;

            if (context.StorageState == GeolocationStorageState.CorruptAnchor)
            {
                anchor = CreateBostonFallbackAnchor(context);
                placementSource = TilesViewerPlacementSource.CorruptAnchorFallback;
                diagnostic = "Saved Geolocation Anchor is corrupt. Previewing at Boston fallback — clear saved location in the Locate drawer to locate and save a new anchor.";
            }
            else if (context.StorageState == GeolocationStorageState.NewerSchemaVersion ||
                     context.StoredSchemaVersion > GeolocationAnchor.CurrentSchemaVersion)
            {
                int version = context.StoredSchemaVersion > 0
                    ? context.StoredSchemaVersion
                    : context.StoredAnchor?.SchemaVersion ?? (GeolocationAnchor.CurrentSchemaVersion + 1);
                anchor = CreateBostonFallbackAnchor(context);
                placementSource = TilesViewerPlacementSource.NewerSchemaFallback;
                diagnostic = $"Saved Geolocation Anchor uses a newer schema version (v{version} > v{GeolocationAnchor.CurrentSchemaVersion}). Previewing read-only at Boston fallback — update Synthetic to edit, or clear saved location.";
            }
            else if (draftAnchorOverride != null)
            {
                anchor = draftAnchorOverride;
                bool hasSaved = context.StorageState == GeolocationStorageState.Valid &&
                                context.StoredAnchor != null &&
                                context.StoredAnchor.SchemaVersion <= 1;
                isTransient = !hasSaved;
                if (hasSaved)
                {
                    placementSource = TilesViewerPlacementSource.SavedAnchor;
                }
                else if (string.Equals(draftAnchorOverride.Provenance, AutoSeedProvenance.Unlocated.ToString(), StringComparison.Ordinal))
                {
                    placementSource = TilesViewerPlacementSource.UnlocatedBostonPreview;
                    defaultPreviewBanner = UnlocatedBostonPreviewBannerText;
                }
                else if (string.Equals(draftAnchorOverride.Provenance, AutoSeedProvenance.BostonDefaultFiltered.ToString(), StringComparison.Ordinal))
                {
                    placementSource = TilesViewerPlacementSource.BostonDefaultFiltered;
                }
                else
                {
                    placementSource = TilesViewerPlacementSource.AutoSeeded;
                }

                if (isTransient)
                {
                    unsavedBanner = UnsavedAutoSeedBannerText;
                }
            }
            else if (context.StorageState == GeolocationStorageState.Valid &&
                context.StoredAnchor != null &&
                context.StoredAnchor.SchemaVersion <= 1)
            {
                anchor = context.StoredAnchor;
                placementSource = TilesViewerPlacementSource.SavedAnchor;
            }
            else
            {
                isTransient = true;
                unsavedBanner = UnsavedAutoSeedBannerText;

                GeolocationAutoSeedResult seed = GeolocationAutoSeeder.SeedFromNativeContext(context);
                anchor = seed.DraftAnchor.Clone();

                if (seed.Provenance == AutoSeedProvenance.BostonDefaultFiltered)
                {
                    bool hasNativeLatLon = Math.Abs(context.NativeLatitudeDegrees) > 1e-6 ||
                                           Math.Abs(context.NativeLongitudeDegrees) > 1e-6;
                    anchor.LatitudeDegrees = hasNativeLatLon ? context.NativeLatitudeDegrees : BostonFallbackLatitudeDegrees;
                    anchor.LongitudeDegrees = hasNativeLatLon ? context.NativeLongitudeDegrees : BostonFallbackLongitudeDegrees;
                    placementSource = TilesViewerPlacementSource.BostonDefaultFiltered;
                }
                else if (seed.Provenance == AutoSeedProvenance.Unlocated ||
                         (Math.Abs(anchor.LatitudeDegrees) < 1e-6 && Math.Abs(anchor.LongitudeDegrees) < 1e-6))
                {
                    anchor.LatitudeDegrees = BostonFallbackLatitudeDegrees;
                    anchor.LongitudeDegrees = BostonFallbackLongitudeDegrees;
                    placementSource = TilesViewerPlacementSource.UnlocatedBostonPreview;
                    defaultPreviewBanner = UnlocatedBostonPreviewBannerText;
                }
                else
                {
                    placementSource = TilesViewerPlacementSource.AutoSeeded;
                }
            }

            var frame = new GeolocationFrame(
                anchor,
                internalOriginSharedEastFeet: context.ActiveLocationEastWestFeet,
                internalOriginSharedNorthFeet: context.ActiveLocationNorthSouthFeet,
                internalOriginSharedElevationFeet: context.ActiveLocationElevationFeet,
                nativeTrueNorthDegrees: context.NativeTrueNorthDegrees);

            EnuPointMeters originEnu = frame.RevitInternalToEnu(new GeoPoint3D(0.0, 0.0, 0.0));
            EnuPointMeters xAxisEnu = frame.RevitInternalToEnu(new GeoPoint3D(1.0, 0.0, 0.0));
            double yawRad = Math.Atan2(
                xAxisEnu.NorthMeters - originEnu.NorthMeters,
                xAxisEnu.EastMeters - originEnu.EastMeters);

            return new TilesViewerPlacementOutcome
            {
                CanLoadModel = true,
                IsUnsavedTransientPlacement = isTransient,
                PlacementSource = placementSource,
                DiagnosticMessage = diagnostic,
                UnsavedBannerMessage = unsavedBanner,
                DefaultPreviewBannerMessage = defaultPreviewBanner,
                ResolvedFrame = frame,
                Placement = new ModelPlacementPayload
                {
                    Origin = new GeoOriginPayload
                    {
                        LatDeg = frame.OriginLatitudeDegrees,
                        LonDeg = frame.OriginLongitudeDegrees,
                        EllipsoidHeightMeters = frame.OriginWgs84HeightMeters
                    },
                    InternalToEnuYawRad = yawRad,
                    OriginOffsetEnuMeters = new EnuOffsetMetersPayload
                    {
                        East = originEnu.EastMeters,
                        North = originEnu.NorthMeters,
                        Up = originEnu.UpMeters
                    }
                }
            };
        }

        internal static GeolocationAnchor CreateBostonFallbackAnchor(GeolocationReadContextOutcome context)
        {
            RevitLevelInfo? refLevel = null;
            if (context.Levels != null && context.Levels.Count > 0)
            {
                double bestDistance = double.MaxValue;
                foreach (RevitLevelInfo level in context.Levels)
                {
                    double distance = Math.Abs(level.InternalElevationFeet);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        refLevel = level;
                    }
                }
            }

            return new GeolocationAnchor
            {
                SchemaVersion = GeolocationAnchor.CurrentSchemaVersion,
                LatitudeDegrees = BostonFallbackLatitudeDegrees,
                LongitudeDegrees = BostonFallbackLongitudeDegrees,
                AnchorSharedEastFeet = context.SurveyPointSharedEastFeet,
                AnchorSharedNorthFeet = context.SurveyPointSharedNorthFeet,
                TrueNorthAngleDegrees = context.NativeTrueNorthDegrees,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = refLevel?.Name,
                ReferenceLevelInternalZFeet = refLevel?.InternalElevationFeet ?? 0.0,
                GroundElevationAslMeters = 0.0,
                VerticalNudgeMeters = 0.0
            };
        }
    }
}
