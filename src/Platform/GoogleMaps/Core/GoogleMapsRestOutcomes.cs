using System;
using System.Collections.Generic;
using System.Linq;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Typed error categories for Google Maps Geocoding and Elevation REST operations.
    /// </summary>
    public enum GoogleMapsApiErrorKind
    {
        /// <summary>
        /// Request succeeded.
        /// </summary>
        None = 0,

        /// <summary>
        /// No workstation Google Maps API key is configured.
        /// </summary>
        NotConfigured = 1,

        /// <summary>
        /// Blocked by local per-endpoint cooldown throttling.
        /// </summary>
        Throttled = 2,

        /// <summary>
        /// Blocked by per-Revit-session request cap.
        /// </summary>
        QuotaExceeded = 3,

        /// <summary>
        /// Google API returned <c>REQUEST_DENIED</c> or HTTP <c>403</c>.
        /// </summary>
        RequestDenied = 4,

        /// <summary>
        /// Google API returned <c>OVER_QUERY_LIMIT</c>, <c>OVER_DAILY_LIMIT</c>, or HTTP <c>429</c>.
        /// </summary>
        OverQueryLimit = 5,

        /// <summary>
        /// Google API returned <c>ZERO_RESULTS</c>.
        /// </summary>
        ZeroResults = 6,

        /// <summary>
        /// Network transport failure, DNS failure, or request timeout.
        /// </summary>
        OfflineOrTimeout = 7,

        /// <summary>
        /// Malformed response, invalid request, or unhandled server error.
        /// </summary>
        UnexpectedError = 8
    }

    /// <summary>
    /// Immutable geocoding match candidate returned by the Google Maps Geocoding API.
    /// </summary>
    public sealed class GoogleMapsGeocodeCandidate
    {
        /// <summary>
        /// Initializes a new instance of <see cref="GoogleMapsGeocodeCandidate"/>.
        /// </summary>
        public GoogleMapsGeocodeCandidate(
            string formattedAddress,
            double latitudeDegrees,
            double longitudeDegrees,
            string? placeId = null)
        {
            FormattedAddress = formattedAddress ?? string.Empty;
            LatitudeDegrees = latitudeDegrees;
            LongitudeDegrees = longitudeDegrees;
            PlaceId = placeId ?? string.Empty;
        }

        /// <summary>
        /// Gets the human-readable formatted address.
        /// </summary>
        public string FormattedAddress { get; }

        /// <summary>
        /// Gets the WGS84 latitude in degrees.
        /// </summary>
        public double LatitudeDegrees { get; }

        /// <summary>
        /// Gets the WGS84 longitude in degrees.
        /// </summary>
        public double LongitudeDegrees { get; }

        /// <summary>
        /// Gets the Google Place ID, or <see cref="string.Empty"/> when unavailable.
        /// </summary>
        public string PlaceId { get; }
    }

    /// <summary>
    /// Typed immutable outcome of a Google Maps Geocoding lookup.
    /// </summary>
    public sealed class GoogleMapsGeocodeOutcome
    {
        private static readonly IReadOnlyList<GoogleMapsGeocodeCandidate> EmptyCandidates =
            Array.Empty<GoogleMapsGeocodeCandidate>();

        private GoogleMapsGeocodeOutcome(
            GoogleMapsApiErrorKind errorKind,
            IReadOnlyList<GoogleMapsGeocodeCandidate> candidates,
            string? errorMessage,
            bool fromCache)
        {
            ErrorKind = errorKind;
            Candidates = candidates;
            ErrorMessage = errorMessage ?? string.Empty;
            FromCache = fromCache;
        }

        /// <summary>
        /// Gets the error category (<see cref="GoogleMapsApiErrorKind.None"/> on success).
        /// </summary>
        public GoogleMapsApiErrorKind ErrorKind { get; }

        /// <summary>
        /// Gets a value indicating whether the lookup succeeded.
        /// </summary>
        public bool IsSuccess => ErrorKind == GoogleMapsApiErrorKind.None;

        /// <summary>
        /// Gets the ordered list of geocoding candidates.
        /// </summary>
        public IReadOnlyList<GoogleMapsGeocodeCandidate> Candidates { get; }

        /// <summary>
        /// Gets the redacted diagnostic or error message, or <see cref="string.Empty"/> on success.
        /// </summary>
        public string ErrorMessage { get; }

        /// <summary>
        /// Gets a value indicating whether this outcome was served from the session cache.
        /// </summary>
        public bool FromCache { get; }

        /// <summary>
        /// Creates a successful geocoding outcome.
        /// </summary>
        public static GoogleMapsGeocodeOutcome Success(
            IEnumerable<GoogleMapsGeocodeCandidate> candidates,
            bool fromCache = false)
        {
            if (candidates == null)
            {
                throw new ArgumentNullException(nameof(candidates));
            }

            IReadOnlyList<GoogleMapsGeocodeCandidate> list = candidates as IReadOnlyList<GoogleMapsGeocodeCandidate>
                ?? candidates.ToList().AsReadOnly();

            return new GoogleMapsGeocodeOutcome(
                GoogleMapsApiErrorKind.None,
                list,
                string.Empty,
                fromCache);
        }

        /// <summary>
        /// Creates a failed geocoding outcome.
        /// </summary>
        public static GoogleMapsGeocodeOutcome Failure(
            GoogleMapsApiErrorKind errorKind,
            string? errorMessage = null)
        {
            if (errorKind == GoogleMapsApiErrorKind.None)
            {
                throw new ArgumentOutOfRangeException(nameof(errorKind), "Failure outcome must specify a non-None error kind.");
            }

            return new GoogleMapsGeocodeOutcome(
                errorKind,
                EmptyCandidates,
                errorMessage,
                fromCache: false);
        }

        /// <summary>
        /// Returns a copy of this outcome marked as served from the session cache.
        /// </summary>
        public GoogleMapsGeocodeOutcome AsCached()
        {
            return FromCache
                ? this
                : new GoogleMapsGeocodeOutcome(ErrorKind, Candidates, ErrorMessage, fromCache: true);
        }
    }

    /// <summary>
    /// Typed immutable outcome of a Google Maps Elevation lookup.
    /// </summary>
    public sealed class GoogleMapsElevationOutcome
    {
        private GoogleMapsElevationOutcome(
            GoogleMapsApiErrorKind errorKind,
            double? elevationMeters,
            double? resolutionMeters,
            string? errorMessage,
            bool fromCache)
        {
            ErrorKind = errorKind;
            ElevationMeters = elevationMeters;
            ResolutionMeters = resolutionMeters;
            ErrorMessage = errorMessage ?? string.Empty;
            FromCache = fromCache;
        }

        /// <summary>
        /// Gets the error category (<see cref="GoogleMapsApiErrorKind.None"/> on success).
        /// </summary>
        public GoogleMapsApiErrorKind ErrorKind { get; }

        /// <summary>
        /// Gets a value indicating whether the lookup succeeded.
        /// </summary>
        public bool IsSuccess => ErrorKind == GoogleMapsApiErrorKind.None && ElevationMeters.HasValue;

        /// <summary>
        /// Gets the orthometric elevation in meters above mean sea level when successful.
        /// </summary>
        public double? ElevationMeters { get; }

        /// <summary>
        /// Gets the horizontal sampling resolution in meters when provided by the API.
        /// </summary>
        public double? ResolutionMeters { get; }

        /// <summary>
        /// Gets the redacted diagnostic or error message, or <see cref="string.Empty"/> on success.
        /// </summary>
        public string ErrorMessage { get; }

        /// <summary>
        /// Gets a value indicating whether this outcome was served from the session cache.
        /// </summary>
        public bool FromCache { get; }

        /// <summary>
        /// Creates a successful elevation outcome.
        /// </summary>
        public static GoogleMapsElevationOutcome Success(
            double elevationMeters,
            double? resolutionMeters = null,
            bool fromCache = false)
        {
            return new GoogleMapsElevationOutcome(
                GoogleMapsApiErrorKind.None,
                elevationMeters,
                resolutionMeters,
                string.Empty,
                fromCache);
        }

        /// <summary>
        /// Creates a failed elevation outcome.
        /// </summary>
        public static GoogleMapsElevationOutcome Failure(
            GoogleMapsApiErrorKind errorKind,
            string? errorMessage = null)
        {
            if (errorKind == GoogleMapsApiErrorKind.None)
            {
                throw new ArgumentOutOfRangeException(nameof(errorKind), "Failure outcome must specify a non-None error kind.");
            }

            return new GoogleMapsElevationOutcome(
                errorKind,
                elevationMeters: null,
                resolutionMeters: null,
                errorMessage,
                fromCache: false);
        }

        /// <summary>
        /// Returns a copy of this outcome marked as served from the session cache.
        /// </summary>
        public GoogleMapsElevationOutcome AsCached()
        {
            return FromCache
                ? this
                : new GoogleMapsElevationOutcome(ErrorKind, ElevationMeters, ResolutionMeters, ErrorMessage, fromCache: true);
        }
    }
}
