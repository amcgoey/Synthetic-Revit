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

        private readonly EndpointState<GoogleMapsGeocodeOutcome> _geocodeState =
            new EndpointState<GoogleMapsGeocodeOutcome>();

        private readonly EndpointState<GoogleMapsElevationOutcome> _elevationState =
            new EndpointState<GoogleMapsElevationOutcome>();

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
        public Task<GoogleMapsGeocodeOutcome> GeocodeAddressAsync(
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
                return Task.FromResult(GoogleMapsGeocodeOutcome.Failure(
                    GoogleMapsApiErrorKind.ZeroResults,
                    "Address query is empty."));
            }

            string trimmedAddress = address.Trim();
            return ExecuteGuardedAsync(
                _geocodeState,
                "Geocoding",
                normalized,
                config => config.Guardrails.MaxGeocodingRequestsPerSession,
                (apiKey, ct) => _restClient.GeocodeAddressAsync(trimmedAddress, apiKey, ct),
                outcome => outcome.IsSuccess,
                outcome => outcome.AsCached(),
                outcome => outcome.ErrorKind,
                outcome => outcome.ErrorMessage,
                (kind, msg) => GoogleMapsGeocodeOutcome.Failure(kind, msg),
                cancellationToken);
        }

        /// <summary>
        /// Resolves terrain elevation for (<paramref name="latitudeDegrees"/>, <paramref name="longitudeDegrees"/>)
        /// through the session cache and quota guard.
        /// </summary>
        public Task<GoogleMapsElevationOutcome> GetElevationAsync(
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
                return Task.FromResult(GoogleMapsElevationOutcome.Failure(
                    GoogleMapsApiErrorKind.UnexpectedError,
                    "Elevation coordinates must be finite numbers."));
            }

            string cacheKey = BuildElevationCacheKey(latitudeDegrees, longitudeDegrees);
            return ExecuteGuardedAsync(
                _elevationState,
                "Elevation",
                cacheKey,
                config => config.Guardrails.MaxElevationRequestsPerSession,
                (apiKey, ct) => _restClient.GetElevationAsync(latitudeDegrees, longitudeDegrees, apiKey, ct),
                outcome => outcome.IsSuccess,
                outcome => outcome.AsCached(),
                outcome => outcome.ErrorKind,
                outcome => outcome.ErrorMessage,
                (kind, msg) => GoogleMapsElevationOutcome.Failure(kind, msg),
                cancellationToken);
        }

        private async Task<TOutcome> ExecuteGuardedAsync<TOutcome>(
            EndpointState<TOutcome> state,
            string endpointName,
            string cacheKey,
            Func<GoogleMapsRuntimeConfig, int> getMaxRequestsPerSession,
            Func<string, CancellationToken, Task<TOutcome>> invokeRestAsync,
            Func<TOutcome, bool> isSuccess,
            Func<TOutcome, TOutcome> asCached,
            Func<TOutcome, GoogleMapsApiErrorKind> getErrorKind,
            Func<TOutcome, string> getErrorMessage,
            Func<GoogleMapsApiErrorKind, string, TOutcome> createFailure,
            CancellationToken cancellationToken)
            where TOutcome : class
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                GoogleMapsRuntimeConfig config = _configProvider.GetConfig();
                if (!config.IsConfigured)
                {
                    return createFailure(
                        GoogleMapsApiErrorKind.NotConfigured,
                        "Google Maps API key is not configured.");
                }

                if (state.Cache.TryGetValue(cacheKey, out TOutcome? cached))
                {
                    return asCached(cached);
                }

                int maxRequests = getMaxRequestsPerSession(config);
                if (state.RequestsUsed >= maxRequests)
                {
                    return createFailure(
                        GoogleMapsApiErrorKind.QuotaExceeded,
                        $"Session {endpointName} quota ({maxRequests}) reached.");
                }

                DateTimeOffset now = _utcNowProvider();
                if (state.LastDispatchUtc.HasValue)
                {
                    double elapsedMs = (now - state.LastDispatchUtc.Value).TotalMilliseconds;
                    if (elapsedMs < config.Guardrails.GeocodingMinIntervalMs)
                    {
                        return createFailure(
                            GoogleMapsApiErrorKind.Throttled,
                            $"{endpointName} requests are throttled; please wait a moment and try again.");
                    }
                }

                state.LastDispatchUtc = now;
                state.RequestsUsed++;

                TOutcome outcome;
                try
                {
                    outcome = await invokeRestAsync(config.ApiKey, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    string redacted = SecretRedactor.Redact(ex.Message, config.ApiKey);
                    return createFailure(GoogleMapsApiErrorKind.UnexpectedError, redacted);
                }

                if (isSuccess(outcome))
                {
                    state.Cache[cacheKey] = outcome;
                    return outcome;
                }

                return createFailure(
                    getErrorKind(outcome),
                    SecretRedactor.Redact(getErrorMessage(outcome), config.ApiKey));
            }
            finally
            {
                _gate.Release();
            }
        }

        private sealed class EndpointState<TOutcome>
        {
            public readonly Dictionary<string, TOutcome> Cache =
                new Dictionary<string, TOutcome>(StringComparer.Ordinal);

            public DateTimeOffset? LastDispatchUtc;
            public int RequestsUsed;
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
