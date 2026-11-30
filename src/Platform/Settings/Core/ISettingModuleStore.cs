namespace Synthetic.Platform.Settings
{
    /// <summary>
    /// Document-scoped persistence seam for <see cref="ISettingModule"/> instances,
    /// isolating override detection, typed persistence, firmwide default resolution, and project export/import.
    /// </summary>
    public interface ISettingModuleStore
    {
        /// <summary>
        /// Returns <c>true</c> if the given module has an explicit document-level override.
        /// </summary>
        bool IsOverridden(string moduleKey);

        /// <summary>
        /// Retrieves the effective settings module for <typeparamref name="T"/>
        /// (document override -> firmwide default -> in-memory defaults).
        /// </summary>
        T Get<T>() where T : ISettingModule, new();

        /// <summary>
        /// Persists <paramref name="setting"/> as a document-level override.
        /// </summary>
        void Save<T>(T setting) where T : ISettingModule;

        /// <summary>
        /// Deletes the document-level override for <paramref name="moduleKey"/>, reverting to firmwide defaults.
        /// </summary>
        void Delete(string moduleKey);

        /// <summary>
        /// Retrieves the firmwide default for <typeparamref name="T"/>, honoring
        /// <see cref="SettingsRuntimeOptions.SuppressFirmwideDiskFallback"/>.
        /// </summary>
        T GetFirmwideDefault<T>() where T : ISettingModule, new();

        /// <summary>
        /// Exports all synchronized settings modules (excluding <see cref="SyncSettings"/>) to <paramref name="filePath"/>.
        /// </summary>
        void ExportAllToFile(string filePath);

        /// <summary>
        /// Imports synchronized settings modules from <paramref name="filePath"/> into document overrides.
        /// </summary>
        void ImportAllFromFile(string filePath);
    }
}
