using System;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Immutable WebGL memory and session quota guardrails governing Google Maps 3D Tiles and REST API usage.
    /// Enforces positive tile cache budgets whose sum never exceeds <see cref="MaxCombinedTileCacheMb"/> (4095 MB).
    /// </summary>
    public sealed class GoogleMapsGuardrails
    {
        /// <summary>
        /// Default primary CesiumJS 3D Tiles cache budget in megabytes.
        /// </summary>
        public const int DefaultTileCacheMaxMb = 2800;

        /// <summary>
        /// Default overflow CesiumJS 3D Tiles cache budget in megabytes.
        /// </summary>
        public const int DefaultTileCacheOverflowMb = 512;

        /// <summary>
        /// Maximum combined tile cache budget in megabytes (4095 MB) to stay within WebGL/process limits.
        /// </summary>
        public const int MaxCombinedTileCacheMb = 4095;

        /// <summary>
        /// Default maximum Geocoding API requests permitted per Revit session.
        /// </summary>
        public const int DefaultMaxGeocodingRequestsPerSession = 50;

        /// <summary>
        /// Default maximum Elevation API requests permitted per Revit session.
        /// </summary>
        public const int DefaultMaxElevationRequestsPerSession = 50;

        /// <summary>
        /// Default minimum interval in milliseconds between consecutive Geocoding requests.
        /// </summary>
        public const int DefaultGeocodingMinIntervalMs = 500;

        /// <summary>
        /// Gets the default guardrail configuration.
        /// </summary>
        public static GoogleMapsGuardrails Default { get; } = new GoogleMapsGuardrails();

        /// <summary>
        /// Initializes a new instance of <see cref="GoogleMapsGuardrails"/>, clamping values so
        /// <see cref="TileCacheMaxMb"/> and <see cref="TileCacheOverflowMb"/> are both positive
        /// and their sum is at most <see cref="MaxCombinedTileCacheMb"/>.
        /// </summary>
        public GoogleMapsGuardrails(
            int tileCacheMaxMb = DefaultTileCacheMaxMb,
            int tileCacheOverflowMb = DefaultTileCacheOverflowMb,
            int maxGeocodingRequestsPerSession = DefaultMaxGeocodingRequestsPerSession,
            int maxElevationRequestsPerSession = DefaultMaxElevationRequestsPerSession,
            int geocodingMinIntervalMs = DefaultGeocodingMinIntervalMs)
        {
            int rawMax = tileCacheMaxMb > 0 ? tileCacheMaxMb : DefaultTileCacheMaxMb;
            int rawOverflow = tileCacheOverflowMb > 0 ? tileCacheOverflowMb : DefaultTileCacheOverflowMb;

            int clampedMax = Math.Min(rawMax, MaxCombinedTileCacheMb - 1);
            int remainingBudget = MaxCombinedTileCacheMb - clampedMax;
            int clampedOverflow = Math.Min(rawOverflow, remainingBudget);

            TileCacheMaxMb = clampedMax;
            TileCacheOverflowMb = clampedOverflow;
            MaxGeocodingRequestsPerSession = maxGeocodingRequestsPerSession > 0
                ? maxGeocodingRequestsPerSession
                : DefaultMaxGeocodingRequestsPerSession;
            MaxElevationRequestsPerSession = maxElevationRequestsPerSession > 0
                ? maxElevationRequestsPerSession
                : DefaultMaxElevationRequestsPerSession;
            GeocodingMinIntervalMs = geocodingMinIntervalMs >= DefaultGeocodingMinIntervalMs
                ? geocodingMinIntervalMs
                : DefaultGeocodingMinIntervalMs;
        }

        /// <summary>
        /// Gets the primary 3D Tiles cache budget in megabytes.
        /// </summary>
        public int TileCacheMaxMb { get; }

        /// <summary>
        /// Gets the overflow 3D Tiles cache budget in megabytes.
        /// </summary>
        public int TileCacheOverflowMb { get; }

        /// <summary>
        /// Gets the maximum Geocoding requests permitted per session.
        /// </summary>
        public int MaxGeocodingRequestsPerSession { get; }

        /// <summary>
        /// Gets the maximum Elevation requests permitted per session.
        /// </summary>
        public int MaxElevationRequestsPerSession { get; }

        /// <summary>
        /// Gets the minimum interval in milliseconds between Geocoding requests.
        /// </summary>
        public int GeocodingMinIntervalMs { get; }
    }
}
