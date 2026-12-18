using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Narrow Band-4 REST client port for Google Maps Geocoding and Maps Elevation lookups.
    /// Implemented in <c>Addin/</c> over <c>HttpClient</c> and consumed by <see cref="GoogleMapsQuotaGuard"/> in <c>Core/</c>.
    /// </summary>
    public interface IGoogleMapsRestClient
    {
        /// <summary>
        /// Queries the Google Maps Geocoding API for <paramref name="address"/>.
        /// </summary>
        Task<GoogleMapsGeocodeOutcome> GeocodeAddressAsync(
            string address,
            string apiKey,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Queries the Google Maps Elevation API for (<paramref name="latitudeDegrees"/>, <paramref name="longitudeDegrees"/>).
        /// </summary>
        Task<GoogleMapsElevationOutcome> GetElevationAsync(
            double latitudeDegrees,
            double longitudeDegrees,
            string apiKey,
            CancellationToken cancellationToken = default);
    }
}
