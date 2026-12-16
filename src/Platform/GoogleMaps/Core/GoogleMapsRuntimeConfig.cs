using System;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Workstation source from which the active Google Maps API configuration was resolved.
    /// </summary>
    public enum GoogleMapsConfigSource
    {
        /// <summary>
        /// No valid API key is configured on this workstation.
        /// </summary>
        None = 0,

        /// <summary>
        /// Resolved from the <c>SYNTHETIC_GOOGLE_MAPS_API_KEY</c> process/machine environment variable.
        /// </summary>
        EnvironmentVariable = 1,

        /// <summary>
        /// Resolved from 64-bit <c>HKLM\SOFTWARE\Synthetic\GoogleMaps</c>.
        /// </summary>
        MachineRegistry = 2
    }

    /// <summary>
    /// Immutable runtime configuration snapshot for Google Maps API access and WebGL/session guardrails.
    /// </summary>
    public sealed class GoogleMapsRuntimeConfig
    {
        /// <summary>
        /// Initializes a new instance of <see cref="GoogleMapsRuntimeConfig"/>.
        /// </summary>
        public GoogleMapsRuntimeConfig(
            string? apiKey,
            GoogleMapsConfigSource source,
            GoogleMapsGuardrails? guardrails = null)
        {
            string normalizedKey = string.IsNullOrWhiteSpace(apiKey) ? string.Empty : apiKey!.Trim();
            if (normalizedKey.Length == 0 || source == GoogleMapsConfigSource.None)
            {
                ApiKey = string.Empty;
                Source = GoogleMapsConfigSource.None;
            }
            else
            {
                ApiKey = normalizedKey;
                Source = source;
            }

            Guardrails = guardrails ?? GoogleMapsGuardrails.Default;
        }

        /// <summary>
        /// Gets the resolved API key, or <see cref="string.Empty"/> when unconfigured.
        /// </summary>
        public string ApiKey { get; }

        /// <summary>
        /// Gets the workstation source that supplied <see cref="ApiKey"/>.
        /// </summary>
        public GoogleMapsConfigSource Source { get; }

        /// <summary>
        /// Gets a value indicating whether a valid API key is available.
        /// </summary>
        public bool IsConfigured => ApiKey.Length > 0 && Source != GoogleMapsConfigSource.None;

        /// <summary>
        /// Gets the WebGL memory and session quota guardrails.
        /// </summary>
        public GoogleMapsGuardrails Guardrails { get; }

        /// <summary>
        /// Gets the status-only display label suitable for UI surfaces without exposing secret values.
        /// </summary>
        public string StatusLabel
        {
            get
            {
                switch (Source)
                {
                    case GoogleMapsConfigSource.EnvironmentVariable:
                        return "Active (Env Override)";
                    case GoogleMapsConfigSource.MachineRegistry:
                        return "Active (Studio Registry)";
                    default:
                        return "Not Configured";
                }
            }
        }
    }
}
