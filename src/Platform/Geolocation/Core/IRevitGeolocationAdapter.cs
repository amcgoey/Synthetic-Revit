namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// UI-free Revit geolocation seam for reading context and persisting/purging project-only anchors.
    /// </summary>
    public interface IRevitGeolocationAdapter
    {
        /// <summary>
        /// Reads the active document's stored geolocation anchor and native site context without mutating Revit.
        /// </summary>
        GeolocationReadContextOutcome ReadContext();

        /// <summary>
        /// Saves the given <see cref="GeolocationAnchor"/> to dedicated project-only Revit DataStorage.
        /// </summary>
        GeolocationMutationOutcome SaveAnchor(GeolocationAnchor anchor);

        /// <summary>
        /// Purges the active document's project-only geolocation DataStorage without affecting other open documents.
        /// </summary>
        GeolocationMutationOutcome DeleteAnchor();

        /// <summary>
        /// Pushes a saved <see cref="GeolocationAnchor"/> to native Revit SiteLocation and ActiveProjectLocation,
        /// recomputing post-sync shared coordinates and native baseline atomically.
        /// </summary>
        GeolocationSyncOutcome SyncToRevit(GeolocationAnchor anchor);
    }
}
