using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Synthetic.Features.DetailItemFactory.Settings;
using Synthetic.Features.MaterialManagement.Settings;
using Synthetic.Features.ShadowStudy.Settings;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Platform.Settings;

namespace Synthetic.Platform.Host
{
    /// <summary>
    /// Builds sanitized generic <see cref="Config"/> payloads directly from Core module default factories.
    /// </summary>
    public static class GenericSettingsDefaults
    {
        /// <summary>
        /// Creates a <see cref="Config"/> populated with sanitized Core defaults for all synchronized settings modules.
        /// </summary>
        public static Config CreateDefaultConfig()
        {
            var factories = new KeyValuePair<string, Func<ISettingModule>>[]
            {
                new KeyValuePair<string, Func<ISettingModule>>(WorksetSettings.Name, () => new WorksetSettings().Defaults()),
                new KeyValuePair<string, Func<ISettingModule>>(ViewAutoNumSettings.Name, () => new ViewAutoNumSettings().Defaults()),
                new KeyValuePair<string, Func<ISettingModule>>(MaterialLibrarySettings.Name, () => new MaterialLibrarySettings().Defaults()),
                new KeyValuePair<string, Func<ISettingModule>>(ProjectMaterialSettings.Name, () => new ProjectMaterialSettings().Defaults()),
                new KeyValuePair<string, Func<ISettingModule>>(FileUtilitySettings.Name, () => new FileUtilitySettings().Defaults()),
                new KeyValuePair<string, Func<ISettingModule>>(StandardsSettings.Name, () => new StandardsSettings().Defaults()),
                new KeyValuePair<string, Func<ISettingModule>>(DetailItemFactorySettings.Name, () => new DetailItemFactorySettings().Defaults()),
                new KeyValuePair<string, Func<ISettingModule>>(ShadowStudySettings.Name, () => new ShadowStudySettings().Defaults()),
            };

            return new Config().Defaults(factories);
        }

        /// <summary>
        /// Serializes <see cref="CreateDefaultConfig"/> as indented JSON suitable for generic payload staging.
        /// </summary>
        public static string SerializeDefaultConfig()
        {
            return JsonConvert.SerializeObject(CreateDefaultConfig(), Formatting.Indented);
        }
    }
}
