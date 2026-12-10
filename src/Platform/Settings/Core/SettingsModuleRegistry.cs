using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Synthetic.Platform.Settings
{
    /// <summary>
    /// Describes a settings module that participates in Settings Dashboard export, import, defaults, and sync drift detection.
    /// </summary>
    public sealed class SettingsModuleDescriptor
    {
        private readonly Func<ISettingModule> _createDefault;

        /// <summary>
        /// Initializes a new instance of the <see cref="SettingsModuleDescriptor"/> class.
        /// </summary>
        /// <param name="moduleKey">The unique JSON and Extensible Storage key for the module.</param>
        /// <param name="settingsType">The concrete settings class type implementing <see cref="ISettingModule"/>.</param>
        /// <param name="createDefault">Delegate that creates a default instance of the settings module.</param>
        public SettingsModuleDescriptor(
            string moduleKey,
            Type settingsType,
            Func<ISettingModule> createDefault)
        {
            if (string.IsNullOrEmpty(moduleKey)) throw new ArgumentException("Module key cannot be null or empty.", nameof(moduleKey));
            ModuleKey = moduleKey;
            SettingsType = settingsType ?? throw new ArgumentNullException(nameof(settingsType));
            _createDefault = createDefault ?? throw new ArgumentNullException(nameof(createDefault));
        }

        /// <summary>
        /// Gets the unique settings module key.
        /// </summary>
        public string ModuleKey { get; }

        /// <summary>
        /// Gets the concrete settings class type.
        /// </summary>
        public Type SettingsType { get; }

        /// <summary>
        /// Creates a default instance of the settings module.
        /// </summary>
        /// <returns>A default settings module instance.</returns>
        public ISettingModule CreateDefault()
        {
            return _createDefault();
        }
    }

    /// <summary>
    /// Host-populated registry of synchronized settings modules.
    /// </summary>
    public static class SettingsModuleRegistry
    {
        private static readonly object _syncLock = new object();
        private static readonly List<SettingsModuleDescriptor> _syncedModules = new List<SettingsModuleDescriptor>();
        private static readonly HashSet<string> _registeredKeys = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Gets all settings modules participating in firmwide sync, import/export, and default config generation (excluding <see cref="SyncSettings"/>).
        /// </summary>
        public static IReadOnlyList<SettingsModuleDescriptor> SyncedModules
        {
            get
            {
                lock (_syncLock)
                {
                    return new ReadOnlyCollection<SettingsModuleDescriptor>(_syncedModules.ToList());
                }
            }
        }

        /// <summary>
        /// Idempotently registers a synchronized settings module descriptor by its <see cref="SettingsModuleDescriptor.ModuleKey"/>.
        /// </summary>
        public static void Register(SettingsModuleDescriptor descriptor)
        {
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));

            lock (_syncLock)
            {
                if (_registeredKeys.Add(descriptor.ModuleKey))
                {
                    _syncedModules.Add(descriptor);
                }
            }
        }

        /// <summary>
        /// Idempotently creates and registers a <see cref="SettingsModuleDescriptor"/> for <typeparamref name="T"/>.
        /// </summary>
        public static void Register<T>(string moduleKey, Func<T> createDefault)
            where T : class, ISettingModule, new()
        {
            if (createDefault == null) throw new ArgumentNullException(nameof(createDefault));
            Register(CreateDescriptor(moduleKey, createDefault));
        }

        /// <summary>
        /// Builds a pure <see cref="SettingsModuleDescriptor"/> for <typeparamref name="T"/>.
        /// </summary>
        public static SettingsModuleDescriptor CreateDescriptor<T>(string moduleKey, Func<T> createDefault)
            where T : class, ISettingModule, new()
        {
            if (createDefault == null) throw new ArgumentNullException(nameof(createDefault));

            return new SettingsModuleDescriptor(
                moduleKey,
                typeof(T),
                () => createDefault());
        }

        /// <summary>
        /// Compares an external linked settings JSON payload against active document settings while tolerating legacy files missing newer module keys.
        /// </summary>
        public static bool HasSyncDrift(string externalJson, IReadOnlyDictionary<string, object> documentSettings)
        {
            return SyncDriftComparer.HasSyncDrift(externalJson, documentSettings);
        }
    }

    /// <summary>
    /// Extension helpers connecting <see cref="Config"/> to the host-registered <see cref="SettingsModuleRegistry"/>.
    /// </summary>
    public static class ConfigExtensions
    {
        /// <summary>
        /// Populates <paramref name="config"/> with default instances from <see cref="SettingsModuleRegistry.SyncedModules"/>.
        /// </summary>
        public static Config Defaults(this Config config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            return config.Defaults(
                SettingsModuleRegistry.SyncedModules.Select(
                    descriptor => new KeyValuePair<string, Func<ISettingModule>>(descriptor.ModuleKey, descriptor.CreateDefault)));
        }
    }
}
