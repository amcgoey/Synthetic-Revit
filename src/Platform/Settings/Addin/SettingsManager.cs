using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Synthetic.Platform.Revit;

namespace Synthetic.Platform.Settings
{
    /// <summary>
    /// Manager class responsible for lazy-loading, caching, retrieving, and saving in-document settings modules.
    /// </summary>
    public static class SettingsManager
    {
        private static readonly Dictionary<string, object> _cache = new Dictionary<string, object>();
        private static readonly object _lock = new object();

        private static string GetCacheKey(Document doc, string moduleKey)
        {
            return doc.GetHashCode() + "_" + moduleKey;
        }

        private static object CloneSetting(object source, Type settingsType)
        {
            string json = JsonConvert.SerializeObject(source);
            return JsonConvert.DeserializeObject(json, settingsType)!;
        }

        private static T CloneSetting<T>(T source) where T : ISettingModule
        {
            return (T)CloneSetting(source, typeof(T));
        }

        internal static void WriteSettingsWarning(Document? doc, string context, Exception ex)
        {
            if (doc == null || !doc.IsValidObject)
            {
                return;
            }

            try
            {
                string sanitizedMessage = (ex.Message ?? string.Empty)
                    .Replace('\r', ' ')
                    .Replace('\n', ' ')
                    .Trim();

                string line = $"[SETTINGS_WARNING] {context} ({ex.GetType().FullName}): {sanitizedMessage}";
                doc.Application.WriteJournalComment(line, false);
            }
            catch
            {
                // Journal telemetry must never mask graceful fallback.
            }
        }

        /// <summary>
        /// Clears cached settings entries for the specified document, or all cached entries when <paramref name="doc"/> is null.
        /// </summary>
        /// <param name="doc">Optional Revit Document whose cached entries should be removed.</param>
        public static void ClearCache(Document? doc = null)
        {
            lock (_lock)
            {
                if (doc == null)
                {
                    _cache.Clear();
                    return;
                }

                string prefix = doc.GetHashCode() + "_";
                List<string> keysToRemove = _cache.Keys
                    .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                    .ToList();

                foreach (string key in keysToRemove)
                {
                    _cache.Remove(key);
                }
            }
        }

        /// <summary>
        /// Determines whether the specified settings module has an explicit document-level override
        /// stored in Revit Extensible Storage.
        /// </summary>
        public static bool IsOverridden(Document doc, string moduleKey)
        {
            if (doc == null || !doc.IsValidObject || string.IsNullOrEmpty(moduleKey))
            {
                return false;
            }

            string storageName = "Synthetic_" + moduleKey;
            return new FilteredElementCollector(doc)
                .OfClass(typeof(DataStorage))
                .Cast<DataStorage>()
                .Any(ds => ds.Name.Equals(storageName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Retrieves the firmwide default for <typeparamref name="T"/>, honoring
        /// <see cref="SettingsRuntimeOptions.SuppressFirmwideDiskFallback"/>.
        /// </summary>
        public static T GetFirmwideDefault<T>() where T : ISettingModule, new()
        {
            T instance = new T();
            string moduleKey = instance.ModuleKey;

            if (!SettingsRuntimeOptions.SuppressFirmwideDiskFallback)
            {
                try
                {
                    string defaultPath = Config.defaultSettingsPath;
                    if (File.Exists(defaultPath))
                    {
                        Config? defaultConfig = Config.ReadFromFile(defaultPath);
                        if (defaultConfig != null && defaultConfig.Contains(moduleKey))
                        {
                            return CloneSetting(defaultConfig.GetSettings<T>(moduleKey));
                        }
                    }
                }
                catch
                {
                    // Fall back to in-memory Defaults() if firmwide disk config is unreadable.
                }
            }

            return CreateDefaultWithReflection<T>();
        }

        private static T CreateDefaultWithReflection<T>() where T : ISettingModule, new()
        {
            T created = new T();
            var defaultsMethod = typeof(T).GetMethod("Defaults");
            if (defaultsMethod != null)
            {
                defaultsMethod.Invoke(created, null);
            }
            return created;
        }

        /// <summary>
        /// Retrieves the settings module of type T, checking the cache, document Extensible Storage, and firmwide defaults.
        /// </summary>
        /// <typeparam name="T">The type implementing ISettingModule.</typeparam>
        /// <param name="doc">The Revit Document context.</param>
        /// <returns>The populated settings module.</returns>
        public static T Get<T>(Document doc) where T : ISettingModule, new()
        {
            T instance = new T();
            return (T)GetCore(doc, typeof(T), instance.ModuleKey, () => CreateDefaultWithReflection<T>());
        }

        private static ISettingModule GetCore(
            Document doc,
            Type settingsType,
            string moduleKey,
            Func<ISettingModule> createDefault)
        {
            string cacheKey = GetCacheKey(doc, moduleKey);

            lock (_lock)
            {
                if (_cache.TryGetValue(cacheKey, out object? cached))
                {
                    return (ISettingModule)CloneSetting(cached, settingsType);
                }
            }

            ISettingModule? settings = null;

            // 1. Query DataStorage elements in doc
            try
            {
                var dataStorages = new FilteredElementCollector(doc)
                    .OfClass(typeof(DataStorage))
                    .Cast<DataStorage>()
                    .ToList();

                string storageName = "Synthetic_" + moduleKey;
                DataStorage? targetStorage = dataStorages.FirstOrDefault(ds => ds.Name.Equals(storageName, StringComparison.OrdinalIgnoreCase));

                if (targetStorage != null)
                {
                    Schema schema = SyntheticSettingsJsonSchema.GetSchema();
                    Entity entity = targetStorage.GetEntity(schema);
                    if (entity != null && entity.IsValid())
                    {
                        string jsonData = entity.Get<string>(SyntheticSettingsJsonSchema.JsonDataFieldName);
                        if (!string.IsNullOrEmpty(jsonData))
                        {
                            settings = JsonConvert.DeserializeObject(jsonData, settingsType) as ISettingModule;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WriteSettingsWarning(doc, $"Get<{moduleKey}> failed reading document storage", ex);
            }

            // 2. Deserialize the firmwide default from SyntheticSettings.json on local disk
            if (settings == null)
            {
                if (SettingsRuntimeOptions.SuppressFirmwideDiskFallback)
                {
                    settings = (ISettingModule)Activator.CreateInstance(settingsType)!;
                }
                else
                {
                    try
                    {
                        string defaultPath = Path.Combine(Config.addinPath, "SyntheticSettings.json");
                        if (File.Exists(defaultPath))
                        {
                            Config? defaultConfig = Config.ReadFromFile(defaultPath);
                            if (defaultConfig != null && defaultConfig.Contains(moduleKey))
                            {
                                settings = defaultConfig.GetSettings(
                                    moduleKey,
                                    settingsType,
                                    () => Activator.CreateInstance(settingsType)!) as ISettingModule;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        WriteSettingsWarning(doc, $"Get<{moduleKey}> failed reading firmwide default file", ex);
                    }
                }
            }

            // 3. Fallback to fresh instantiation if not loaded yet
            if (settings == null)
            {
                settings = createDefault();
            }

            lock (_lock)
            {
                _cache[cacheKey] = CloneSetting(settings!, settingsType);
            }

            return settings!;
        }

        internal static void SaveInTransaction<T>(Document doc, T setting) where T : ISettingModule
        {
            string moduleKey = setting.ModuleKey;
            string jsonData = JsonConvert.SerializeObject(setting, Formatting.Indented);
            string storageName = "Synthetic_" + moduleKey;

            DataStorage? targetStorage = new FilteredElementCollector(doc)
                .OfClass(typeof(DataStorage))
                .Cast<DataStorage>()
                .FirstOrDefault(ds => ds.Name.Equals(storageName, StringComparison.OrdinalIgnoreCase));

            if (targetStorage == null)
            {
                targetStorage = DataStorage.Create(doc);
                targetStorage.Name = storageName;
            }

            Schema schema = SyntheticSettingsJsonSchema.GetSchema();
            Entity entity = new Entity(schema);
            entity.Set(SyntheticSettingsJsonSchema.ModuleKeyFieldName, moduleKey);
            entity.Set(SyntheticSettingsJsonSchema.JsonDataFieldName, jsonData);
            targetStorage.SetEntity(entity);
        }

        internal static void DeleteInTransaction(Document doc, string moduleKey)
        {
            string storageName = "Synthetic_" + moduleKey;
            DataStorage? targetStorage = new FilteredElementCollector(doc)
                .OfClass(typeof(DataStorage))
                .Cast<DataStorage>()
                .FirstOrDefault(ds => ds.Name.Equals(storageName, StringComparison.OrdinalIgnoreCase));

            if (targetStorage != null)
            {
                doc.Delete(targetStorage.Id);
            }
        }

        /// <summary>
        /// Serializes and writes settings module of type T to the Revit document's extensible storage.
        /// </summary>
        /// <typeparam name="T">The type implementing ISettingModule.</typeparam>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="setting">The settings module instance.</param>
        public static void Save<T>(Document doc, T setting) where T : ISettingModule
        {
            if (doc == null || setting == null) return;

            string moduleKey = setting.ModuleKey;
            string cacheKey = GetCacheKey(doc, moduleKey);

            doc.ExecuteTransaction(
                $"Save Synthetic {moduleKey} Settings",
                FailurePipelines.ObserveOnly(),
                () => SaveInTransaction(doc, setting));

            lock (_lock)
            {
                _cache[cacheKey] = CloneSetting(setting);
            }
        }

        /// <summary>
        /// Deletes the extensible storage element for the given settings module in the Revit document.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="moduleKey">The key of the settings module.</param>
        public static void Delete(Document doc, string moduleKey)
        {
            if (doc == null || string.IsNullOrEmpty(moduleKey)) return;

            string cacheKey = GetCacheKey(doc, moduleKey);

            doc.ExecuteTransaction(
                $"Delete Synthetic {moduleKey} Settings",
                FailurePipelines.ObserveOnly(),
                () => DeleteInTransaction(doc, moduleKey));

            lock (_lock)
            {
                _cache.Remove(cacheKey);
            }
        }

        internal static ISettingModule LoadFromDocument(Document doc, SettingsModuleDescriptor descriptor)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            return GetCore(doc, descriptor.SettingsType, descriptor.ModuleKey, descriptor.CreateDefault);
        }

        internal static bool ImportFromToken(Document doc, SettingsModuleDescriptor descriptor, JToken token)
        {
            if (doc == null || descriptor == null || token == null) return false;
            if (token.ToObject(descriptor.SettingsType) is ISettingModule settings)
            {
                SaveInTransaction(doc, settings);
                return true;
            }
            return false;
        }

        private static Dictionary<string, object> BuildSyncedDocumentSettings(Document doc)
        {
            var docSettings = new Dictionary<string, object>();
            foreach (SettingsModuleDescriptor descriptor in SettingsModuleRegistry.SyncedModules)
            {
                docSettings[descriptor.ModuleKey] = LoadFromDocument(doc, descriptor);
            }
            return docSettings;
        }

        private static void ImportModulesFromDictionary(Document doc, Dictionary<string, JToken> dict)
        {
            foreach (SettingsModuleDescriptor descriptor in SettingsModuleRegistry.SyncedModules)
            {
                if (dict.TryGetValue(descriptor.ModuleKey, out JToken? token) && token != null)
                {
                    ImportFromToken(doc, descriptor, token);
                }
            }
        }

        /// <summary>
        /// Checks if there is a sync drift between the document settings and the linked external JSON file.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="linkedFilePath">Output containing the linked file path if drift exists.</param>
        /// <returns>True if drift is detected; otherwise, false.</returns>
        public static bool CheckSyncDrift(Document doc, out string linkedFilePath)
        {
            linkedFilePath = string.Empty;
            if (doc == null || SettingsRuntimeOptions.SuppressSyncDriftNotifications) return false;

            try
            {
                var syncSettings = Get<SyncSettings>(doc);
                if (syncSettings == null || string.IsNullOrEmpty(syncSettings.LinkedFilePath) || !File.Exists(syncSettings.LinkedFilePath))
                {
                    return false;
                }

                linkedFilePath = syncSettings.LinkedFilePath;

                string externalJson = File.ReadAllText(linkedFilePath);
                Dictionary<string, object> docSettings = BuildSyncedDocumentSettings(doc);

                return SyncDriftComparer.HasSyncDrift(externalJson, docSettings);
            }
            catch (Exception ex)
            {
                WriteSettingsWarning(doc, $"CheckSyncDrift failed for '{linkedFilePath}'", ex);
                return false;
            }
        }

        /// <summary>
        /// Exports all active settings from the Document Extensible Storage (excluding SyncSettings) to a JSON file.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="filePath">The path of the destination JSON file.</param>
        public static void ExportAllToFile(Document doc, string filePath)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("File path cannot be null or empty.", nameof(filePath));

            try
            {
                Dictionary<string, object> docSettings = BuildSyncedDocumentSettings(doc);

                string jsonText = JsonConvert.SerializeObject(docSettings, Formatting.Indented);
                File.WriteAllText(filePath, jsonText);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to export settings: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Imports settings from a JSON file and overwrites the Revit document's Extensible Storage.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="filePath">The path of the source JSON file.</param>
        public static void ImportAllFromFile(Document doc, string filePath)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("File path cannot be null or empty.", nameof(filePath));
            if (!File.Exists(filePath)) throw new FileNotFoundException("Settings file not found.", filePath);

            try
            {
                string jsonText = File.ReadAllText(filePath);
                var dict = JsonConvert.DeserializeObject<Dictionary<string, JToken>>(jsonText);

                if (dict == null)
                {
                    throw new InvalidOperationException("Failed to deserialize settings from the file.");
                }

                doc.ExecuteTransaction(
                    "Import Synthetic Settings",
                    FailurePipelines.ObserveOnly(),
                    () => ImportModulesFromDictionary(doc, dict));

                ClearCache(doc);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to import settings: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Pushes all synchronized settings modules plus <see cref="SyncSettings"/> from the document to the linked JSON file.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="filePath">The path of the linked destination JSON file.</param>
        public static void PushToLinkedFile(Document doc, string filePath)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("File path cannot be null or empty.", nameof(filePath));

            Dictionary<string, object> docSettings = BuildSyncedDocumentSettings(doc);
            docSettings[SyncSettings.Name] = Get<SyncSettings>(doc);

            string jsonText = JsonConvert.SerializeObject(docSettings, Formatting.Indented);
            File.WriteAllText(filePath, jsonText);
        }

        /// <summary>
        /// Pulls all present synchronized settings modules from a linked JSON file into the document in a single transaction.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="filePath">The path of the linked source JSON file.</param>
        public static void PullFromLinkedFile(Document doc, string filePath)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentException("File path cannot be null or empty.", nameof(filePath));
            if (!File.Exists(filePath)) throw new FileNotFoundException("The linked settings file no longer exists.", filePath);

            string jsonText = File.ReadAllText(filePath);
            var dict = JsonConvert.DeserializeObject<Dictionary<string, JToken>>(jsonText);
            if (dict == null)
            {
                throw new InvalidOperationException("Failed to deserialize settings from the linked file.");
            }

            doc.ExecuteTransaction(
                "Pull Settings from File",
                FailurePipelines.ObserveOnly(),
                () => ImportModulesFromDictionary(doc, dict));

            ClearCache(doc);
        }
    }
}
