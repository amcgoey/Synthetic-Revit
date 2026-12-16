namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Pure precedence resolver for workstation Google Maps credentials:
    /// <c>SYNTHETIC_GOOGLE_MAPS_API_KEY</c> environment variable &gt; 64-bit <c>HKLM\SOFTWARE\Synthetic\GoogleMaps</c> &gt; unconfigured.
    /// </summary>
    public static class GoogleMapsConfigResolver
    {
        /// <summary>
        /// Resolves an immutable <see cref="GoogleMapsRuntimeConfig"/> from raw workstation inputs.
        /// </summary>
        public static GoogleMapsRuntimeConfig Resolve(
            string? envApiKey,
            string? registryApiKey,
            GoogleMapsGuardrails? guardrails = null)
        {
            GoogleMapsGuardrails effectiveGuardrails = guardrails ?? GoogleMapsGuardrails.Default;

            if (!string.IsNullOrWhiteSpace(envApiKey))
            {
                return new GoogleMapsRuntimeConfig(
                    envApiKey,
                    GoogleMapsConfigSource.EnvironmentVariable,
                    effectiveGuardrails);
            }

            if (!string.IsNullOrWhiteSpace(registryApiKey))
            {
                return new GoogleMapsRuntimeConfig(
                    registryApiKey,
                    GoogleMapsConfigSource.MachineRegistry,
                    effectiveGuardrails);
            }

            return new GoogleMapsRuntimeConfig(
                string.Empty,
                GoogleMapsConfigSource.None,
                effectiveGuardrails);
        }
    }
}
