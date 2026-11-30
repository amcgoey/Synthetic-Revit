using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Synthetic.Platform.Settings;

namespace SyntheticTests.Fixtures
{
    /// <summary>
    /// In-memory <see cref="ISettingModuleStore"/> test double for headless <c>Core</c> unit tests.
    /// Isolates stored instances via JSON cloning and honors <see cref="SettingsRuntimeOptions.SuppressFirmwideDiskFallback"/>.
    /// </summary>
    public sealed class FakeSettingModuleStore : ISettingModuleStore
    {
        private readonly Dictionary<string, string> _overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _firmwideDefaults = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly string? _firmwideConfigPath;

        public FakeSettingModuleStore(string? firmwideConfigPath = null)
        {
            _firmwideConfigPath = firmwideConfigPath;
        }

        public void SeedFirmwideDefault<T>(T setting) where T : ISettingModule
        {
            if (setting == null) throw new ArgumentNullException(nameof(setting));
            _firmwideDefaults[setting.ModuleKey] = JsonConvert.SerializeObject(setting, Formatting.Indented);
        }

        public bool IsOverridden(string moduleKey)
        {
            return !string.IsNullOrEmpty(moduleKey) && _overrides.ContainsKey(moduleKey);
        }

        public T Get<T>() where T : ISettingModule, new()
        {
            T probe = new T();
            if (_overrides.TryGetValue(probe.ModuleKey, out string? json))
            {
                return JsonConvert.DeserializeObject<T>(json)!;
            }

            return GetFirmwideDefault<T>();
        }

        public void Save<T>(T setting) where T : ISettingModule
        {
            if (setting == null) throw new ArgumentNullException(nameof(setting));
            _overrides[setting.ModuleKey] = JsonConvert.SerializeObject(setting, Formatting.Indented);
        }

        public void Delete(string moduleKey)
        {
            if (string.IsNullOrEmpty(moduleKey)) return;
            _overrides.Remove(moduleKey);
        }

        public T GetFirmwideDefault<T>() where T : ISettingModule, new()
        {
            T probe = new T();
            string moduleKey = probe.ModuleKey;

            if (!SettingsRuntimeOptions.SuppressFirmwideDiskFallback)
            {
                if (_firmwideDefaults.TryGetValue(moduleKey, out string? seededJson))
                {
                    return JsonConvert.DeserializeObject<T>(seededJson)!;
                }

                string? path = _firmwideConfigPath ?? Config.defaultSettingsPath;
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    Config? config = Config.ReadFromFile(path);
                    if (config != null && config.Contains(moduleKey))
                    {
                        return config.GetSettings<T>(moduleKey);
                    }
                }
            }

            return CreateDefault<T>();
        }

        public void ExportAllToFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("File path cannot be null or empty.", nameof(filePath));

            var exported = new Dictionary<string, object>();
            foreach (SettingsModuleDescriptor descriptor in SettingsModuleRegistry.SyncedModules)
            {
                if (_overrides.TryGetValue(descriptor.ModuleKey, out string? json))
                {
                    object? deserialized = JsonConvert.DeserializeObject(json, descriptor.SettingsType);
                    if (deserialized != null)
                    {
                        exported[descriptor.ModuleKey] = deserialized;
                        continue;
                    }
                }

                exported[descriptor.ModuleKey] = descriptor.CreateDefault();
            }

            File.WriteAllText(filePath, JsonConvert.SerializeObject(exported, Formatting.Indented));
        }

        public void ImportAllFromFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("File path cannot be null or empty.", nameof(filePath));
            if (!File.Exists(filePath)) throw new FileNotFoundException("Settings file not found.", filePath);

            string jsonText = File.ReadAllText(filePath);
            Dictionary<string, JToken>? dict = JsonConvert.DeserializeObject<Dictionary<string, JToken>>(jsonText);
            if (dict == null)
            {
                throw new InvalidOperationException("Failed to deserialize settings from the file.");
            }

            foreach (SettingsModuleDescriptor descriptor in SettingsModuleRegistry.SyncedModules)
            {
                if (dict.TryGetValue(descriptor.ModuleKey, out JToken? token) && token != null)
                {
                    if (token.ToObject(descriptor.SettingsType) is ISettingModule module)
                    {
                        _overrides[descriptor.ModuleKey] = JsonConvert.SerializeObject(module, Formatting.Indented);
                    }
                }
            }
        }

        private static T CreateDefault<T>() where T : ISettingModule, new()
        {
            T created = new T();
            MethodInfo? defaultsMethod = typeof(T).GetMethod("Defaults");
            if (defaultsMethod != null)
            {
                defaultsMethod.Invoke(created, null);
            }
            return created;
        }
    }
}
