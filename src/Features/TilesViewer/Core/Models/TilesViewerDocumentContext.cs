using System;
using System.Collections.Generic;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Models
{
    /// <summary>
    /// Read-only snapshot of the pinned Revit project's 3D views, camera sidecars, and geolocation context.
    /// </summary>
    public sealed class TilesViewerDocumentContext
    {
        public string DocumentTitle { get; set; } = string.Empty;
        public IReadOnlyList<TilesViewerViewOption> EligibleViews { get; set; } = Array.Empty<TilesViewerViewOption>();
        public string? ActiveViewUniqueId { get; set; }
        public ViewerDisplayUnit DefaultDisplayUnit { get; set; } = ViewerDisplayUnit.ArchitecturalFeetInches;
        public GeolocationReadContextOutcome GeolocationContext { get; set; } = new GeolocationReadContextOutcome();
        public CameraViewsAndSidecarsOutcome? CameraContext { get; set; }
    }
}
