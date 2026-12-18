namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Process-wide Revit-session-scoped Google Maps services shared across viewer sessions and document switches.
    /// </summary>
    public static class WorkstationGoogleMapsServices
    {
        /// <summary>
        /// Gets the process-wide <see cref="GoogleMapsQuotaGuard"/> backed by
        /// <see cref="HttpGoogleMapsRestClient"/> and <see cref="WorkstationGoogleMapsConfigProvider.Shared"/>.
        /// </summary>
        public static GoogleMapsQuotaGuard SharedQuotaGuard { get; } = new GoogleMapsQuotaGuard(
            new HttpGoogleMapsRestClient(),
            WorkstationGoogleMapsConfigProvider.Shared);
    }
}
