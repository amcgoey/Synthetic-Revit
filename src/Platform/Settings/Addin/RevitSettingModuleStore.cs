using System;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Settings
{
    /// <summary>
    /// Revit <see cref="Document"/>-backed implementation of <see cref="ISettingModuleStore"/>
    /// delegating to <see cref="SettingsManager"/>.
    /// </summary>
    public sealed class RevitSettingModuleStore : ISettingModuleStore
    {
        private readonly Document _doc;

        /// <summary>
        /// Initializes a new instance of the <see cref="RevitSettingModuleStore"/> class for <paramref name="doc"/>.
        /// </summary>
        public RevitSettingModuleStore(Document doc)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        }

        /// <inheritdoc />
        public bool IsOverridden(string moduleKey)
        {
            return SettingsManager.IsOverridden(_doc, moduleKey);
        }

        /// <inheritdoc />
        public T Get<T>() where T : ISettingModule, new()
        {
            return SettingsManager.Get<T>(_doc);
        }

        /// <inheritdoc />
        public void Save<T>(T setting) where T : ISettingModule
        {
            SettingsManager.Save(_doc, setting);
        }

        /// <inheritdoc />
        public void Delete(string moduleKey)
        {
            SettingsManager.Delete(_doc, moduleKey);
        }

        /// <inheritdoc />
        public T GetFirmwideDefault<T>() where T : ISettingModule, new()
        {
            return SettingsManager.GetFirmwideDefault<T>();
        }

        /// <inheritdoc />
        public void ExportAllToFile(string filePath)
        {
            SettingsManager.ExportAllToFile(_doc, filePath);
        }

        /// <inheritdoc />
        public void ImportAllFromFile(string filePath)
        {
            SettingsManager.ImportAllFromFile(_doc, filePath);
        }
    }
}
