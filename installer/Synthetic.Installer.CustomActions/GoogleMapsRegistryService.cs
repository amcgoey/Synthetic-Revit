using System;
using Microsoft.Win32;

namespace Synthetic.Installer.CustomActions
{
    /// <summary>
    /// Testable 64-bit Windows Registry service for provisioning, preserving,
    /// and uninstalling the studio Google Maps API key under HKLM\SOFTWARE\Synthetic\GoogleMaps.
    /// </summary>
    public static class GoogleMapsRegistryService
    {
        public const string DefaultSubKeyPath = @"SOFTWARE\Synthetic\GoogleMaps";
        public const string ApiKeyValueName = "ApiKey";

        /// <summary>
        /// Normalizes a raw API key by trimming leading and trailing whitespace.
        /// Returns an empty string for null or whitespace-only input.
        /// </summary>
        public static string NormalizeApiKey(string? rawApiKey)
        {
            return (rawApiKey ?? string.Empty).Trim();
        }

        /// <summary>
        /// Writes a non-empty, trimmed API key to the 64-bit registry view, preserving
        /// any existing guardrail values under the key. Returns false without modifying
        /// the registry when the normalized key is empty.
        /// </summary>
        public static bool WriteApiKey(
            string? rawApiKey,
            RegistryHive hive = RegistryHive.LocalMachine,
            string subKeyPath = DefaultSubKeyPath)
        {
            var normalized = NormalizeApiKey(rawApiKey);
            if (string.IsNullOrEmpty(normalized))
            {
                return false;
            }

            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var subKey = baseKey.CreateSubKey(subKeyPath, writable: true);
            if (subKey == null)
            {
                throw new InvalidOperationException($"Failed to open or create 64-bit registry key '{hive}\\{subKeyPath}'.");
            }

            subKey.SetValue(ApiKeyValueName, normalized, RegistryValueKind.String);
            return true;
        }

        /// <summary>
        /// Deletes the 64-bit GoogleMaps registry key tree and removes its parent
        /// Synthetic key if it becomes empty.
        /// </summary>
        public static void RemoveGoogleMapsKey(
            RegistryHive hive = RegistryHive.LocalMachine,
            string subKeyPath = DefaultSubKeyPath)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            baseKey.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);

            var lastSlash = subKeyPath.LastIndexOf('\\');
            if (lastSlash > 0)
            {
                var parentPath = subKeyPath.Substring(0, lastSlash);
                using var parentKey = baseKey.OpenSubKey(parentPath, writable: false);
                if (parentKey != null && parentKey.SubKeyCount == 0 && parentKey.ValueCount == 0)
                {
                    parentKey.Dispose();
                    baseKey.DeleteSubKey(parentPath, throwOnMissingSubKey: false);
                }
            }
        }
    }
}
