using System.IO;
using Newtonsoft.Json;
using Synthetic.Platform.Settings;

namespace Synthetic.Features.MaterialManagement.Settings
{
    /// <summary>
    /// Configuration settings for project-specific material paths.
    /// </summary>
    public class ProjectMaterialSettings : ISettingModule
    {
        /// <summary>
        /// Gets the settings module key.
        /// </summary>
        [JsonIgnore]
        public string ModuleKey => Name;

        /// <summary>
        /// The name of this settings module key.
        /// </summary>
        [JsonIgnore]
        public const string Name = "ProjectMaterials";

        /// <summary>
        /// Gets or sets the default relative path.
        /// </summary>
        public string DefaultRelativePath { get; set; } = ".\\Materials\\";

        /// <summary>
        /// Gets or sets the override folder path.
        /// </summary>
        public string OverrideFolderPath { get; set; } = "";

        /// <summary>
        /// Initializes a new instance of the <see cref="ProjectMaterialSettings"/> class.
        /// </summary>
        public ProjectMaterialSettings() { }

        /// <summary>
        /// Populates default values.
        /// </summary>
        /// <returns>This settings instance.</returns>
        public ProjectMaterialSettings Defaults()
        {
            DefaultRelativePath = ".\\Materials\\";
            OverrideFolderPath = "";
            return this;
        }

        /// <summary>
        /// Validates that either an existing override folder path or a non-empty relative path is configured.
        /// </summary>
        public bool IsValid()
        {
            if (!string.IsNullOrEmpty(OverrideFolderPath))
            {
                return Directory.Exists(OverrideFolderPath);
            }

            return !string.IsNullOrWhiteSpace(DefaultRelativePath);
        }
    }
}
