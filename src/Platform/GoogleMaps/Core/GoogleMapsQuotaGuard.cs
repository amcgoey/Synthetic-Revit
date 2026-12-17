using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Thread-safe, session-scoped quota and cache guard for Google Maps Geocoding and Elevation REST calls.
    /// Synchronizes access with <see cref="SemaphoreSlim"/>, re-reads runtime configuration on each call,
    /// enforces independent per-endpoint cooldowns and session caps, caches terminal successes, and scrubs
    /// every diagnostic message with <see cref="SecretRedactor"/>.
    /// </summary>
    public sealed class GoogleMapsQuotaGuard : IDisposable
    {
        private static readonly Regex WhitespaceCollapsePattern = new Regex(
            @"\s+",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly IGoogleMapsRestClient _restClient;
        private readonly IGoogleMapsConfigProvider _configProvider;
        private readonly Func<DateTimeOffset> _utcNowProvider;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        private readonly Dictionary<string, GoogleMapsGeocodeOutcome> _geocodeCache =
            new Dictionary<string, GoogleMapsGeocodeOutcome>(StringComparer.Ordinal);

        private readonly Dictionary<string, GoogleMapsElevationOutcome> _elevationCache =
            new Dictionary<string, GoogleMapsElevationOutcome>(StringComparer.Ordinal);

        private DateTimeOffset? _lastGeocodeDispatchUtc;
        private DateTimeOffset? _lastElevationDispatchUtc;
        private int _geocodeRequestsUsed;
        private int _elevationRequestsUsed;
        private bool _disposed;

        /// <summary>
        /// Initializes a new instance of <see cref="GoogleMapsQuotaGuard"/>.
        /// </summary>
        public GoogleMapsQuotaGuard(
            IGoogleMapsRestClient restClient,
            IGoogleMapsConfigProvider configProvider,
            Func<DateTimeOffset>? utcNowProvider = null)
        {
            _restClient = restClient ?? throw new ArgumentNullException(nameof(restClient));
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>
        /// Resolves <paramref name="address"/> through the session cache and quota guard.
        /// </summary>
        public async Task<GoogleMapsGeocodeOutcome> GeocodeAddressAsync(
            string address,
            CancellationToken cancellationToken = default)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GoogleMapsQuotaGuard));
            }

            string normalized = NormalizeAddress(address);
            if (normalized.Length == 0)
            {
                return GoogleMapsGeocodeOutcome.Failure(
                    GoogleMapsApiErrorKind.ZeroResults,
                    "Address query is empty.");
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                GoogleMapsRuntimeConfig config = _configProvider.GetConfig();
                if (!config.IsConfigured)
                {
                    return GoogleMapsGeocodeOutcome.Failure(
                        GoogleMapsApiErrorKind.NotConfigured,
                        "Google Maps API key is not configured.");
                }

                if (_geocodeCache.TryGetValue(normalized, out GoogleMapsGeocodeOutcome? cached))
                {
                    return cached.AsCached();
                }

                if (_geocodeRequestsUsed >= config.Guardrails.MaxGeocodingRequestsPerSession)
                {
                    return GoogleMapsGeocodeOutcome.Failure(
                        GoogleMapsApiErrorKind.QuotaExceeded,
                        $"Session Geocoding quota ({config.Guardrails.MaxGeocodingRequestsPerSession}) reached.");
                }

                DateTimeOffset now = _utcNowProvider();
                if (_lastGeocodeDispatchUtc.HasValue)
                {
                    double elapsedMs = (now - _lastGeocodeDispatchUtc.Value).TotalMilliseconds;
                    if (elapsedMs < config.Guardrails.GeocodingMinIntervalMs)
                    {
                        return GoogleMapsGeocodeOutcome.Failure(
                            GoogleMapsApiErrorKind.Throttled,
                            "Geocoding requests are throttled; please wait a moment and try again.");
                    }
                }

                _lastGeocodeDispatchUtc = now;
                _geocodeRequestsUsed++;

                GoogleMapsGeocodeOutcome outcome;
                try
                {
                    outcome = await _restClient
                        .GeocodeAddressAsync(address.Trim(), config.ApiKey, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    string redacted = SecretRedactor.Redact(ex.Message, config.ApiKey);
                    return GoogleMapsGeocodeOutcome.Failure(
                        GoogleMapsApiErrorKind.UnexpectedError,
                        redacted);
                }

                if (outcome.IsSuccess)
                {
                    _geocodeCache[normalized] = outcome;
                    return outcome;
                }

                return GoogleMapsGeocodeOutcome.Failure(
                    outcome.ErrorKind,
                    SecretRedactor.Redact(outcome.ErrorMessage, config.ApiKey));
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Resolves terrain elevation for (<paramref name="latitudeDegrees"/>, <paramref name="longitudeDegrees"/>)
        /// through the session cache and quota guard.
        /// </summary>
        public async Task<GoogleMapsElevationOutcome> GetElevationAsync(
            double latitudeDegrees,
            double longitudeDegrees,
            CancellationToken cancellationToken = default)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GoogleMapsQuotaGuard));
            }

            if (double.IsNaN(latitudeDegrees) || double.IsInfinity(latitudeDegrees) ||
                double.IsNaN(longitudeDegrees) || double.IsInfinity(longitudeDegrees))
            {
                return GoogleMapsElevationOutcome.Failure(
                    GoogleMapsApiErrorKind.UnexpectedError,
                    "Elevation coordinates must be finite numbers.");
            }

            string cacheKey = BuildElevationCacheKey(latitudeDegrees, longitudeDegrees);

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                GoogleMapsRuntimeConfig config = _configProvider.GetConfig();
                if (!config.IsConfigured)
                {
                    return GoogleMapsElevationOutcome.Failure(
                        GoogleMapsApiErrorKind.NotConfigured,
                        "Google Maps API key is not configured.");
                }

                if (_elevationCache.TryGetValue(cacheKey, out GoogleMapsElevationOutcome? cached))
                {
                    return cached.AsCached();
                }

                if (_elevationRequestsUsed >= config.Guardrails.MaxElevationRequestsPerSession)
                {
                    return GoogleMapsElevationOutcome.Failure(
                        GoogleMapsApiErrorKind.QuotaExceeded,
                        $"Session Elevation quota ({config.Guardrails.MaxElevationRequestsPerSession}) reached.");
                }

                DateTimeOffset now = _utcNowProvider();
                if (_lastElevationDispatchUtc.HasValue)
                {
                    double elapsedMs = (now - _lastElevationDispatchUtc.Value).TotalMilliseconds;
                    if (elapsedMs < config.Guardrails.GeocodingMinIntervalMs)
                    {
                        return GoogleMapsElevationOutcome.Failure(
                            GoogleMapsApiErrorKind.Throttled,
                            "Elevation requests are throttled; please wait a moment and try again.");
                    }
                }

                _lastElevationDispatchUtc = now;
                _elevationRequestsUsed++;

                GoogleMapsElevationOutcome outcome;
                try
                {
                    outcome = await _restClient
                        .GetElevationAsync(latitudeDegrees, longitudeDegrees, config.ApiKey, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    string redacted = SecretRedactor.Redact(ex.Message, config.ApiKey);
                    return GoogleMapsElevationOutcome.Failure(
                        GoogleMapsApiErrorKind.UnexpectedError,
                        redacted);
                }

                if (outcome.IsSuccess)
                {
                    _elevationCache[cacheKey] = outcome;
                    return outcome;
                }

                return GoogleMapsElevationOutcome.Failure(
                    outcome.ErrorKind,
                    SecretRedactor.Redact(outcome.ErrorMessage, config.ApiKey));
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Normalizes an address string for session caching (trimmed, lowercased, collapsed whitespace).
        /// </summary>
        internal static string NormalizeAddress(string? address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                return string.Empty;
            }

            return WhitespaceCollapsePattern.Replace(address!.Trim(), " ").ToLowerInvariant();
        }

        /// <summary>
        /// Builds the <c>1e-5°</c>-rounded coordinate cache key for Elevation lookups.
        /// </summary>
        internal static string BuildElevationCacheKey(double latitudeDegrees, double longitudeDegrees)
        {
            double roundedLat = Math.Round(latitudeDegrees, 5, MidpointRounding.AwayFromZero);
            double roundedLon = Math.Round(longitudeDegrees, 5, MidpointRounding.AwayFromZero);
            return string.Format(CultureInfo.InvariantCulture, "{0:F5},{1:F5}", roundedLat, roundedLon);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _gate.Dispose();
        }
    }
}
