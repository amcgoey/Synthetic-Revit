using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Immutable snapshot of raw values read from 64-bit <c>HKLM\SOFTWARE\Synthetic\GoogleMaps</c>.
    /// </summary>
    internal sealed class WorkstationRegistrySnapshot
    {
        public WorkstationRegistrySnapshot(
            string? apiKey,
            int tileCacheMaxMb = GoogleMapsGuardrails.DefaultTileCacheMaxMb,
            int tileCacheOverflowMb = GoogleMapsGuardrails.DefaultTileCacheOverflowMb,
            int maxGeocodingRequestsPerSession = GoogleMapsGuardrails.DefaultMaxGeocodingRequestsPerSession,
            int maxElevationRequestsPerSession = GoogleMapsGuardrails.DefaultMaxElevationRequestsPerSession,
            int geocodingMinIntervalMs = GoogleMapsGuardrails.DefaultGeocodingMinIntervalMs)
        {
            ApiKey = apiKey;
            TileCacheMaxMb = tileCacheMaxMb;
            TileCacheOverflowMb = tileCacheOverflowMb;
            MaxGeocodingRequestsPerSession = maxGeocodingRequestsPerSession;
            MaxElevationRequestsPerSession = maxElevationRequestsPerSession;
            GeocodingMinIntervalMs = geocodingMinIntervalMs;
        }

        public string? ApiKey { get; }
        public int TileCacheMaxMb { get; }
        public int TileCacheOverflowMb { get; }
        public int MaxGeocodingRequestsPerSession { get; }
        public int MaxElevationRequestsPerSession { get; }
        public int GeocodingMinIntervalMs { get; }
    }

    /// <summary>
    /// Thread-safe workstation <see cref="IGoogleMapsConfigProvider"/> resolving
    /// <c>SYNTHETIC_GOOGLE_MAPS_API_KEY</c> then 64-bit <c>HKLM\SOFTWARE\Synthetic\GoogleMaps</c>
    /// (zero <c>HKCU</c> fallback) behind a shared 10-second TTL cache.
    /// </summary>
    public sealed class WorkstationGoogleMapsConfigProvider : IGoogleMapsConfigProvider
    {
        /// <summary>
        /// Environment variable name checked ahead of machine registry configuration.
        /// </summary>
        public const string EnvironmentVariableName = "SYNTHETIC_GOOGLE_MAPS_API_KEY";

        /// <summary>
        /// 64-bit HKLM subkey path storing studio Google Maps credentials and guardrail overrides.
        /// </summary>
        public const string RegistrySubKeyPath = @"SOFTWARE\Synthetic\GoogleMaps";

        /// <summary>
        /// Registry value name for the Google Maps API key (<c>REG_SZ</c>).
        /// </summary>
        public const string ApiKeyValueName = "ApiKey";

        /// <summary>
        /// Default TTL for cached workstation configuration reads (10 seconds).
        /// </summary>
        public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Gets the process-wide shared provider instance for fast <c>IExternalCommandAvailability</c> checks.
        /// </summary>
        public static WorkstationGoogleMapsConfigProvider Shared { get; } = new WorkstationGoogleMapsConfigProvider();

        private readonly object _cacheLock = new object();
        private readonly Func<DateTime> _utcNowProvider;
        private readonly TimeSpan _cacheTtl;
        private readonly Func<string?> _envApiKeyReader;
        private readonly Func<WorkstationRegistrySnapshot> _registryReader;

        private GoogleMapsRuntimeConfig? _cachedConfig;
        private DateTime _cachedAtUtc = DateTime.MinValue;

        /// <summary>
        /// Initializes a new instance of <see cref="WorkstationGoogleMapsConfigProvider"/> using live
        /// environment variables, 64-bit <c>HKLM</c> registry, UTC clock, and a 10-second TTL.
        /// </summary>
        public WorkstationGoogleMapsConfigProvider()
            : this(
                utcNowProvider: null,
                cacheTtl: null,
                envApiKeyReader: null,
                registryReader: null)
        {
        }

        internal WorkstationGoogleMapsConfigProvider(
            Func<DateTime>? utcNowProvider,
            TimeSpan? cacheTtl,
            Func<string?>? envApiKeyReader,
            Func<WorkstationRegistrySnapshot>? registryReader)
        {
            _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
            _cacheTtl = cacheTtl.HasValue && cacheTtl.Value >= TimeSpan.Zero
                ? cacheTtl.Value
                : DefaultCacheTtl;
            _envApiKeyReader = envApiKeyReader ?? ReadEnvironmentVariable;
            _registryReader = registryReader ?? ReadMachineRegistry;
        }

        /// <inheritdoc />
        public GoogleMapsRuntimeConfig GetConfig()
        {
            lock (_cacheLock)
            {
                DateTime now = _utcNowProvider();
                if (_cachedConfig != null && (now - _cachedAtUtc) < _cacheTtl)
                {
                    return _cachedConfig;
                }

                string? envKey = _envApiKeyReader();
                WorkstationRegistrySnapshot reg = _registryReader();

                var guardrails = new GoogleMapsGuardrails(
                    reg.TileCacheMaxMb,
                    reg.TileCacheOverflowMb,
                    reg.MaxGeocodingRequestsPerSession,
                    reg.MaxElevationRequestsPerSession,
                    reg.GeocodingMinIntervalMs);

                GoogleMapsRuntimeConfig resolved = GoogleMapsConfigResolver.Resolve(
                    envKey,
                    reg.ApiKey,
                    guardrails);

                _cachedConfig = resolved;
                _cachedAtUtc = now;
                return resolved;
            }
        }

        /// <inheritdoc />
        public void InvalidateCache()
        {
            lock (_cacheLock)
            {
                _cachedConfig = null;
                _cachedAtUtc = DateTime.MinValue;
            }
        }

        private static string? ReadEnvironmentVariable()
        {
            return Environment.GetEnvironmentVariable(EnvironmentVariableName);
        }

        private static WorkstationRegistrySnapshot ReadMachineRegistry()
        {
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using RegistryKey? subKey = baseKey.OpenSubKey(RegistrySubKeyPath, writable: false);
                if (subKey == null)
                {
                    return new WorkstationRegistrySnapshot(null);
                }

                string? apiKey = subKey.GetValue(ApiKeyValueName) as string;
                int tileMax = ReadDword(subKey, "TileCacheMaxMb", GoogleMapsGuardrails.DefaultTileCacheMaxMb);
                int tileOverflow = ReadDword(subKey, "TileCacheOverflowMb", GoogleMapsGuardrails.DefaultTileCacheOverflowMb);
                int maxGeo = ReadDword(subKey, "MaxGeocodingRequestsPerSession", GoogleMapsGuardrails.DefaultMaxGeocodingRequestsPerSession);
                int maxElev = ReadDword(subKey, "MaxElevationRequestsPerSession", GoogleMapsGuardrails.DefaultMaxElevationRequestsPerSession);
                int minInterval = ReadDword(subKey, "GeocodingMinIntervalMs", GoogleMapsGuardrails.DefaultGeocodingMinIntervalMs);

                return new WorkstationRegistrySnapshot(
                    apiKey,
                    tileMax,
                    tileOverflow,
                    maxGeo,
                    maxElev,
                    minInterval);
            }
            catch (SecurityException ex)
            {
                TraceRegistryReadFailure(ex);
                return new WorkstationRegistrySnapshot(null);
            }
            catch (UnauthorizedAccessException ex)
            {
                TraceRegistryReadFailure(ex);
                return new WorkstationRegistrySnapshot(null);
            }
            catch (IOException ex)
            {
                TraceRegistryReadFailure(ex);
                return new WorkstationRegistrySnapshot(null);
            }
        }

        private static void TraceRegistryReadFailure(Exception ex)
        {
            Trace.TraceWarning(
                "WorkstationGoogleMapsConfigProvider failed to read machine registry ({0}): {1}",
                ex.GetType().Name,
                ex.Message);
        }

        private static int ReadDword(RegistryKey subKey, string valueName, int fallback)
        {
            object? raw = subKey.GetValue(valueName);
            if (raw is int intValue)
            {
                return intValue;
            }

            if (raw is long longValue && longValue >= int.MinValue && longValue <= int.MaxValue)
            {
                return (int)longValue;
            }

            return fallback;
        }
    }
}
