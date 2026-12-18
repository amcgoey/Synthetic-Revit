using System;
using System.Collections.Generic;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Models
{
    /// <summary>
    /// Represents a 3D line segment in Revit Shared Coordinates (feet) extracted from a tessellated
    /// Revit <c>PropertyLine</c> curve prior to 2D loop validation.
    /// </summary>
    public readonly struct PropertyLineSegment
    {
        public PropertyLineSegment(GeoPoint3D startSharedFeet, GeoPoint3D endSharedFeet)
        {
            StartSharedFeet = startSharedFeet;
            EndSharedFeet = endSharedFeet;
        }

        public PropertyLineSegment(
            double startEastFeet,
            double startNorthFeet,
            double endEastFeet,
            double endNorthFeet,
            double startElevationFeet = 0.0,
            double endElevationFeet = 0.0)
        {
            StartSharedFeet = new GeoPoint3D(startEastFeet, startNorthFeet, startElevationFeet);
            EndSharedFeet = new GeoPoint3D(endEastFeet, endNorthFeet, endElevationFeet);
        }

        public GeoPoint3D StartSharedFeet { get; }
        public GeoPoint3D EndSharedFeet { get; }
    }

    /// <summary>
    /// Typed outcome returned by <c>IRevitTilesViewerAdapter.ImportSelectedPropertyLines()</c>.
    /// </summary>
    public sealed class PropertyLineImportOutcome
    {
        public bool Succeeded { get; set; } = true;
        public IReadOnlyList<LotBoundaryPolygon> ImportedPolygons { get; set; } = Array.Empty<LotBoundaryPolygon>();
        public int SelectedCount { get; set; }
        public int IgnoredNonPropertyLineCount { get; set; }
        public IReadOnlyList<string> Warnings { get; set; } = Array.Empty<string>();
        public string? ErrorMessage { get; set; }
    }
}
