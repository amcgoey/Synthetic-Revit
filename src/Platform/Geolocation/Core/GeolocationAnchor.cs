using System;
using System.Collections.Generic;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Vertical datum mode governing how Revit elevations map to orthometric ASL and WGS84 ellipsoidal heights.
    /// </summary>
    public enum VerticalDatumMode
    {
        /// <summary>
        /// Revit Shared Z is already orthometric mean sea level (ASL).
        /// </summary>
        SurveyedAsl = 0,

        /// <summary>
        /// A chosen Revit level's internal elevation maps to a specified ground ASL elevation plus fine vertical nudge.
        /// </summary>
        LocalReference = 1
    }

    /// <summary>
    /// Represents a 2D vertex of a lot boundary polygon in Revit Shared Coordinates (feet).
    /// </summary>
    public sealed class LotBoundaryVertex
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="LotBoundaryVertex"/> class.
        /// </summary>
        public LotBoundaryVertex()
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="LotBoundaryVertex"/> class.
        /// </summary>
        public LotBoundaryVertex(double eastFeet, double northFeet)
        {
            EastFeet = eastFeet;
            NorthFeet = northFeet;
        }

        /// <summary>
        /// Gets or sets the East/West shared coordinate in feet.
        /// </summary>
        public double EastFeet { get; set; }

        /// <summary>
        /// Gets or sets the North/South shared coordinate in feet.
        /// </summary>
        public double NorthFeet { get; set; }
    }

    /// <summary>
    /// Represents a closed 2D parcel/lot boundary polygon associated with a project geolocation anchor.
    /// </summary>
    public sealed class LotBoundaryPolygon
    {
        /// <summary>
        /// Gets or sets the unique identifier for this polygon.
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the display name for this polygon.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets whether this lot boundary polygon is enabled for 3D Tiles clipping.
        /// </summary>
        public bool IsEnabled { get; set; } = true;

        /// <summary>
        /// Gets or sets the ordered vertices of the closed boundary polygon.
        /// </summary>
        public IReadOnlyList<LotBoundaryVertex> Vertices { get; set; } = Array.Empty<LotBoundaryVertex>();
    }

    /// <summary>
    /// Snapshot of native Revit site/coordinate state recorded when an anchor is saved or synced.
    /// </summary>
    public sealed class NativeRevitBaseline
    {
        public double LatitudeDegrees { get; set; }
        public double LongitudeDegrees { get; set; }
        public double TrueNorthAngleDegrees { get; set; }
        public double SurveyPointSharedEastFeet { get; set; }
        public double SurveyPointSharedNorthFeet { get; set; }
        public double SurveyPointSharedElevationFeet { get; set; }
        public double InternalOriginSharedEastFeet { get; set; }
        public double InternalOriginSharedNorthFeet { get; set; }
        public double InternalOriginSharedElevationFeet { get; set; }
        public string? ActiveSiteName { get; set; }
        public string? GeoCoordinateSystemId { get; set; }

        /// <summary>
        /// Creates a deep copy of this <see cref="NativeRevitBaseline"/>.
        /// </summary>
        public NativeRevitBaseline Clone()
        {
            return new NativeRevitBaseline
            {
                LatitudeDegrees = LatitudeDegrees,
                LongitudeDegrees = LongitudeDegrees,
                TrueNorthAngleDegrees = TrueNorthAngleDegrees,
                SurveyPointSharedEastFeet = SurveyPointSharedEastFeet,
                SurveyPointSharedNorthFeet = SurveyPointSharedNorthFeet,
                SurveyPointSharedElevationFeet = SurveyPointSharedElevationFeet,
                InternalOriginSharedEastFeet = InternalOriginSharedEastFeet,
                InternalOriginSharedNorthFeet = InternalOriginSharedNorthFeet,
                InternalOriginSharedElevationFeet = InternalOriginSharedElevationFeet,
                ActiveSiteName = ActiveSiteName,
                GeoCoordinateSystemId = GeoCoordinateSystemId
            };
        }
    }

    /// <summary>
    /// Canonical project-only geolocation anchor persisted in Revit DataStorage.
    /// </summary>
    public sealed class GeolocationAnchor
    {
        /// <summary>
        /// Current supported schema version.
        /// </summary>
        public const int CurrentSchemaVersion = 1;

        /// <summary>
        /// Gets or sets the schema version of this anchor payload.
        /// </summary>
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        /// <summary>
        /// Gets or sets the WGS84 latitude in decimal degrees.
        /// </summary>
        public double LatitudeDegrees { get; set; }

        /// <summary>
        /// Gets or sets the WGS84 longitude in decimal degrees.
        /// </summary>
        public double LongitudeDegrees { get; set; }

        /// <summary>
        /// Gets or sets the bound Revit Shared East/West coordinate in feet.
        /// </summary>
        public double AnchorSharedEastFeet { get; set; }

        /// <summary>
        /// Gets or sets the bound Revit Shared North/South coordinate in feet.
        /// </summary>
        public double AnchorSharedNorthFeet { get; set; }

        /// <summary>
        /// Gets or sets the True North angle in decimal degrees.
        /// </summary>
        public double TrueNorthAngleDegrees { get; set; }

        /// <summary>
        /// Gets or sets the optional manual heading override in decimal degrees.
        /// </summary>
        public double? HeadingOverrideDegrees { get; set; }

        /// <summary>
        /// Gets or sets the optional CRS grid convergence angle in decimal degrees.
        /// </summary>
        public double? GridConvergenceDegrees { get; set; }

        /// <summary>
        /// Gets or sets the vertical datum mode.
        /// </summary>
        public VerticalDatumMode VerticalDatumMode { get; set; } = VerticalDatumMode.LocalReference;

        /// <summary>
        /// Gets or sets the reference level name used when <see cref="VerticalDatumMode"/> is <see cref="VerticalDatumMode.LocalReference"/>.
        /// </summary>
        public string? ReferenceLevelName { get; set; }

        /// <summary>
        /// Gets or sets the internal Z elevation (feet) of the reference level.
        /// </summary>
        public double ReferenceLevelInternalZFeet { get; set; }

        /// <summary>
        /// Gets or sets the orthometric ground elevation above sea level (meters) at the reference level.
        /// </summary>
        public double GroundElevationAslMeters { get; set; }

        /// <summary>
        /// Gets or sets the optional fine vertical nudge in meters.
        /// </summary>
        public double VerticalNudgeMeters { get; set; }

        /// <summary>
        /// Gets or sets whether lot boundary clipping is globally enabled for this anchor.
        /// </summary>
        public bool LotBoundariesEnabled { get; set; } = true;

        /// <summary>
        /// Gets or sets the associated lot boundary polygons.
        /// </summary>
        public IReadOnlyList<LotBoundaryPolygon> LotBoundaries { get; set; } = Array.Empty<LotBoundaryPolygon>();

        /// <summary>
        /// Gets or sets whether the anchor was acquired from an unshared or unlinked source and needs refinement.
        /// </summary>
        public bool NeedsRefinement { get; set; }

        /// <summary>
        /// Gets or sets the provenance classification describing how this anchor was created or acquired.
        /// </summary>
        public string? Provenance { get; set; }

        /// <summary>
        /// Gets or sets the title of the source model when acquired from another model.
        /// </summary>
        public string? SourceModelTitle { get; set; }

        /// <summary>
        /// Gets or sets the unique document identifier of the source model when acquired.
        /// </summary>
        public string? SourceDocumentUniqueId { get; set; }

        /// <summary>
        /// Gets or sets the UTC timestamp when this anchor was saved.
        /// </summary>
        public DateTime? SavedUtc { get; set; }

        /// <summary>
        /// Gets or sets the native Revit baseline snapshot for drift detection.
        /// </summary>
        public NativeRevitBaseline? NativeBaseline { get; set; }

        /// <summary>
        /// Creates a deep copy of this <see cref="GeolocationAnchor"/>, including <see cref="LotBoundaries"/> and <see cref="NativeBaseline"/>.
        /// </summary>
        public GeolocationAnchor Clone()
        {
            LotBoundaryPolygon[] clonedLots;
            if (LotBoundaries == null || LotBoundaries.Count == 0)
            {
                clonedLots = Array.Empty<LotBoundaryPolygon>();
            }
            else
            {
                var lotList = new List<LotBoundaryPolygon>(LotBoundaries.Count);
                foreach (LotBoundaryPolygon poly in LotBoundaries)
                {
                    if (poly == null) continue;
                    IReadOnlyList<LotBoundaryVertex> sourceVertices = poly.Vertices ?? Array.Empty<LotBoundaryVertex>();
                    var vertices = new LotBoundaryVertex[sourceVertices.Count];
                    for (int i = 0; i < sourceVertices.Count; i++)
                    {
                        LotBoundaryVertex v = sourceVertices[i];
                        vertices[i] = new LotBoundaryVertex(v.EastFeet, v.NorthFeet);
                    }

                    lotList.Add(new LotBoundaryPolygon
                    {
                        Id = poly.Id,
                        Name = poly.Name,
                        IsEnabled = poly.IsEnabled,
                        Vertices = vertices
                    });
                }

                clonedLots = lotList.ToArray();
            }

            return new GeolocationAnchor
            {
                SchemaVersion = SchemaVersion,
                LatitudeDegrees = LatitudeDegrees,
                LongitudeDegrees = LongitudeDegrees,
                AnchorSharedEastFeet = AnchorSharedEastFeet,
                AnchorSharedNorthFeet = AnchorSharedNorthFeet,
                TrueNorthAngleDegrees = TrueNorthAngleDegrees,
                HeadingOverrideDegrees = HeadingOverrideDegrees,
                GridConvergenceDegrees = GridConvergenceDegrees,
                VerticalDatumMode = VerticalDatumMode,
                ReferenceLevelName = ReferenceLevelName,
                ReferenceLevelInternalZFeet = ReferenceLevelInternalZFeet,
                GroundElevationAslMeters = GroundElevationAslMeters,
                VerticalNudgeMeters = VerticalNudgeMeters,
                LotBoundariesEnabled = LotBoundariesEnabled,
                LotBoundaries = clonedLots,
                NeedsRefinement = NeedsRefinement,
                Provenance = Provenance,
                SourceModelTitle = SourceModelTitle,
                SourceDocumentUniqueId = SourceDocumentUniqueId,
                SavedUtc = SavedUtc,
                NativeBaseline = NativeBaseline?.Clone()
            };
        }
    }
}
