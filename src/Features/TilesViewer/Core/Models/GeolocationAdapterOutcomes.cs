using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Models
{
    /// <summary>
    /// Pairs a geolocation persistence mutation outcome with the refreshed viewer document context.
    /// </summary>
    public sealed class TilesViewerGeolocationMutationOutcome
    {
        public GeolocationMutationOutcome Mutation { get; set; } = new GeolocationMutationOutcome();
        public TilesViewerDocumentContext? RefreshedContext { get; set; }
    }

    /// <summary>
    /// Pairs a geolocation Revit site-sync outcome with the refreshed viewer document context.
    /// </summary>
    public sealed class TilesViewerGeolocationSyncOutcome
    {
        public GeolocationSyncOutcome Sync { get; set; } = new GeolocationSyncOutcome();
        public TilesViewerDocumentContext? RefreshedContext { get; set; }
    }
}
