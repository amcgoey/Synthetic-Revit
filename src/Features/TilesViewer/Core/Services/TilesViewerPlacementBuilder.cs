using System;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Typed outcome of resolving a <see cref="ModelPlacementPayload"/> from Revit geolocation context.
    /// </summary>
    public sealed class TilesViewerPlacementOutcome
    {
        public bool CanLoadModel { get; set; }
        public bool IsUnsavedTransientPlacement { get; set; }
        public ModelPlacementPayload? Placement { get; set; }
        public string? DiagnosticMessage { get; set; }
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

        public static TilesViewerPlacementOutcome Build(GeolocationReadContextOutcome? context)
        {
            if (context == null || !context.Succeeded)
            {
                return new TilesViewerPlacementOutcome
                {
                    CanLoadModel = false,
                    DiagnosticMessage = context?.ErrorMessage ?? "Unable to read project geolocation context."
                };
            }

            if (context.StorageState == GeolocationStorageState.CorruptAnchor)
            {
                return new TilesViewerPlacementOutcome
                {
                    CanLoadModel = false,
                    DiagnosticMessage = "Saved Geolocation Anchor is corrupt. Open Project Geolocation to repair or reset it."
                };
            }

            if (context.StorageState == GeolocationStorageState.NewerSchemaVersion || context.StoredSchemaVersion > 1)
            {
                return new TilesViewerPlacementOutcome
                {
                    CanLoadModel = false,
                    DiagnosticMessage = "Saved Geolocation Anchor uses a newer schema version. Update Synthetic or open Project Geolocation."
                };
            }

            GeolocationAnchor anchor;
            bool isTransient = false;
            string? diagnostic = null;

            if (context.StorageState == GeolocationStorageState.Valid &&
                context.StoredAnchor != null &&
                context.StoredAnchor.SchemaVersion <= 1)
            {
                anchor = context.StoredAnchor;
            }
            else
            {
                isTransient = true;
                GeolocationAutoSeedResult seed = GeolocationAutoSeeder.SeedFromNativeContext(context);
                anchor = seed.DraftAnchor;
                if (Math.Abs(anchor.LatitudeDegrees) < 1e-6 && Math.Abs(anchor.LongitudeDegrees) < 1e-6)
                {
                    anchor.LatitudeDegrees = BostonFallbackLatitudeDegrees;
                    anchor.LongitudeDegrees = BostonFallbackLongitudeDegrees;
                    diagnostic = "No saved Geolocation Anchor; placed transiently at Boston (42.36, -71.06). Open Project Geolocation to set site coordinates.";
                }
                else
                {
                    diagnostic = $"No saved Geolocation Anchor; placed transiently via {seed.ProvenanceSummary}. Open Project Geolocation to save.";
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
                DiagnosticMessage = diagnostic,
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
    }
}
