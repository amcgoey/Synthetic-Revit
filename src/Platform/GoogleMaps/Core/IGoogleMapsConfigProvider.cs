namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Narrow Band-4 seam providing workstation Google Maps runtime configuration without exposing
    /// registry or environment implementation details to <c>Core/</c> or <c>Features/</c>.
    /// </summary>
    public interface IGoogleMapsConfigProvider
    {
        /// <summary>
        /// Returns the current workstation <see cref="GoogleMapsRuntimeConfig"/>.
        /// </summary>
        GoogleMapsRuntimeConfig GetConfig();

        /// <summary>
        /// Clears any cached configuration so the next <see cref="GetConfig"/> call re-reads workstation sources.
        /// </summary>
        void InvalidateCache();
    }
}
