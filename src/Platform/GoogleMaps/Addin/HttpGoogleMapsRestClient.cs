using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Thin <see cref="HttpClient"/> adapter implementing <see cref="IGoogleMapsRestClient"/>
    /// with a 10-second timeout, zero Revit API dependencies, and <see cref="SecretRedactor"/>
    /// scrubbing on all transport/timeout diagnostics.
    /// </summary>
    public sealed class HttpGoogleMapsRestClient : IGoogleMapsRestClient
    {
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

        private static readonly HttpClient SharedHttpClient = new HttpClient
        {
            Timeout = DefaultTimeout
        };

        private readonly HttpClient _httpClient;

        /// <summary>
        /// Initializes a new instance of <see cref="HttpGoogleMapsRestClient"/> using the shared <see cref="HttpClient"/>.
        /// </summary>
        public HttpGoogleMapsRestClient()
        {
            _httpClient = SharedHttpClient;
        }

        /// <summary>
        /// Initializes a new instance of <see cref="HttpGoogleMapsRestClient"/> over a custom <see cref="HttpMessageHandler"/>
        /// for deterministic offline testing.
        /// </summary>
        internal HttpGoogleMapsRestClient(HttpMessageHandler messageHandler)
        {
            if (messageHandler == null)
            {
                throw new ArgumentNullException(nameof(messageHandler));
            }

            _httpClient = new HttpClient(messageHandler, disposeHandler: false)
            {
                Timeout = DefaultTimeout
            };
        }

        /// <inheritdoc />
        public async Task<GoogleMapsGeocodeOutcome> GeocodeAddressAsync(
            string address,
            string apiKey,
            CancellationToken cancellationToken = default)
        {
            string url = GoogleMapsRestProtocol.BuildGeocodeUrl(address, apiKey);
            return await SendAndParseAsync(
                url,
                apiKey,
                cancellationToken,
                (statusCode, body) => GoogleMapsRestProtocol.ParseGeocodeResponse(statusCode, body, apiKey),
                (kind, message) => GoogleMapsGeocodeOutcome.Failure(kind, message)).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<GoogleMapsElevationOutcome> GetElevationAsync(
            double latitudeDegrees,
            double longitudeDegrees,
            string apiKey,
            CancellationToken cancellationToken = default)
        {
            string url = GoogleMapsRestProtocol.BuildElevationUrl(latitudeDegrees, longitudeDegrees, apiKey);
            return await SendAndParseAsync(
                url,
                apiKey,
                cancellationToken,
                (statusCode, body) => GoogleMapsRestProtocol.ParseElevationResponse(statusCode, body, apiKey),
                (kind, message) => GoogleMapsElevationOutcome.Failure(kind, message)).ConfigureAwait(false);
        }

        private async Task<TOutcome> SendAndParseAsync<TOutcome>(
            string url,
            string apiKey,
            CancellationToken cancellationToken,
            Func<int, string, TOutcome> parseResponse,
            Func<GoogleMapsApiErrorKind, string, TOutcome> createFailure)
        {
            try
            {
                using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
                using HttpResponseMessage response = await _httpClient
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                    .ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return parseResponse((int)response.StatusCode, body);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                return createFailure(
                    GoogleMapsApiErrorKind.OfflineOrTimeout,
                    SecretRedactor.Redact($"Google Maps request timed out: {ex.Message}", apiKey));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (HttpRequestException ex)
            {
                return createFailure(
                    GoogleMapsApiErrorKind.OfflineOrTimeout,
                    SecretRedactor.Redact($"Google Maps request failed: {ex.Message}", apiKey));
            }
            catch (Exception ex)
            {
                return createFailure(
                    GoogleMapsApiErrorKind.UnexpectedError,
                    SecretRedactor.Redact($"Google Maps request threw unexpected error: {ex.Message}", apiKey));
            }
        }
    }
}
