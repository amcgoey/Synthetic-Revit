using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Models
{
    /// <summary>
    /// Request payload for synchronously saving dirty <b>Locate</b> and/or <b>Views</b> drafts to
    /// the still-open pinned Revit document prior to switching the 3D Tiles Viewer to another document.
    /// </summary>
    public sealed class TilesViewerPinnedDocumentSaveRequest
    {
        public GeolocationAnchor? GeolocationAnchor { get; set; }
        public ViewCameraSidecarStore? SidecarStore { get; set; }
        public bool HasGeolocationAnchor => GeolocationAnchor != null;
        public bool HasSidecarStore => SidecarStore != null;
    }

    /// <summary>
    /// Structured outcome returned by synchronous pinned-document save execution during document switch.
    /// </summary>
    public sealed class TilesViewerPinnedDocumentSaveOutcome
    {
        public bool Succeeded { get; set; }
        public bool LocateAttempted { get; set; }
        public bool LocateSucceeded { get; set; }
        public string? LocateErrorMessage { get; set; }
        public TilesViewerGeolocationMutationOutcome? LocateOutcome { get; set; }

        public bool ViewsAttempted { get; set; }
        public bool ViewsSucceeded { get; set; }
        public bool ViewsIsReadOnlySchema { get; set; }
        public int ViewsStoredSchemaVersion { get; set; }
        public string? ViewsErrorMessage { get; set; }
        public CameraSidecarSaveOutcome? ViewsOutcome { get; set; }

        public string? ErrorMessage { get; set; }
    }
}
