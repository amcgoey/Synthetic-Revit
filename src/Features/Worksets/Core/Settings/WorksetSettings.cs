using System.IO;
using Newtonsoft.Json;
using Synthetic.Platform.Settings;

namespace Synthetic.Features.Worksets.Settings
{
    /// <summary>
    /// Configuration settings for worksets, including excel mapping files and group configurations.
    /// </summary>
    public class WorksetSettings : ISettingModule
    {
        /// <summary>
        /// Gets the settings module key.
        /// </summary>
        [JsonIgnore]
        public string ModuleKey => Name;

        internal string defaultWorksetFile => "SyntheticWorksets.xlsx";
        internal string defaultWorksetGroup => "Worksets";

        /// <summary>
        /// Name of the WorksetSettings type
        /// </summary>
        [JsonIgnore]
        public const string Name = "Worksets";

        /// <summary>
        /// Gets or sets the workset configuration Excel filename.
        /// </summary>
        public string? WorksetFile { get; set; }

        /// <summary>
        /// Gets or sets the path to the workset Excel file.
        /// </summary>
        public string? WorksetPath { get; set; }

        /// <summary>
        /// Gets or sets the workset group name.
        /// </summary>
        public string? WorksetGroup { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetSettings"/> class.
        /// </summary>
        public WorksetSettings() { }

        /// <summary>
        /// Constructor using individual parameters to create
        /// </summary>
        /// <param name="file">File name as a string.</param>
        /// <param name="path">Path to file as a string. If null, app will use the assembly path instead.</param>
        /// <param name="group">Name of workset group as a string.</param>
        public WorksetSettings(string? file, string? path = null, string? group = null)
        {
            this.WorksetFile = file;
            this.WorksetPath = path;
            this.WorksetGroup = group;
        }

        /// <summary>
        /// App default WorksetSettings object
        /// </summary>
        /// <returns>WorksetSettings object with app default settings.</returns>
        public WorksetSettings Defaults()
        {
            this.WorksetFile = defaultWorksetFile;
            this.WorksetPath = null;
            this.WorksetGroup = defaultWorksetGroup;

            return this;
        }

        /// <summary>
        /// If the WorksetPath setting is a path, return the path, otherwise return the addin's path.
        /// </summary>
        /// <returns>Path as a string</returns>
        public string PathOrDefault()
        {
            return this.PathOrDefault(null);
        }

        /// <summary>
        /// If the WorksetPath setting is a path, return the path verbatim; otherwise return the firmwide default
        /// directory when provided, falling back to the add-in's path.
        /// </summary>
        /// <param name="firmwideDefaults">Optional active firmwide default workset settings.</param>
        /// <returns>Resolved directory path as a string.</returns>
        public string PathOrDefault(WorksetSettings? firmwideDefaults)
        {
            if (!string.IsNullOrWhiteSpace(this.WorksetPath))
            {
                return this.WorksetPath!;
            }

            if (!string.IsNullOrWhiteSpace(firmwideDefaults?.WorksetPath))
            {
                return firmwideDefaults!.WorksetPath!.Trim();
            }

            return Config.addinPath;
        }

        /// <summary>
        /// Takes the WorksetPath and WorksetFile to create a path to the file. If the WorksetPath is empty, uses the addin's path.
        /// </summary>
        /// <returns>Full path to the file as a string</returns>
        public string? FullPath()
        {
            return this.FullPath(null);
        }

        /// <summary>
        /// Takes the WorksetPath and WorksetFile to create a path to the file. If the WorksetPath is empty,
        /// uses the firmwide default directory when provided, otherwise the add-in's path.
        /// </summary>
        /// <param name="firmwideDefaults">Optional active firmwide default workset settings.</param>
        /// <returns>Full path to the file as a string, or <c>null</c> when <see cref="WorksetFile"/> is empty.</returns>
        public string? FullPath(WorksetSettings? firmwideDefaults)
        {
            return !string.IsNullOrEmpty(this.WorksetFile)
                ? Path.Combine(this.PathOrDefault(firmwideDefaults), this.WorksetFile)
                : null;
        }

        /// <summary>
        /// Validates the settings module.
        /// </summary>
        /// <returns>True if settings are valid; otherwise, false.</returns>
        public bool IsValid()
        {
            return this.IsValid(null);
        }

        /// <summary>
        /// Validates the settings module using the optional firmwide default directory when
        /// <see cref="WorksetPath"/> is empty.
        /// </summary>
        /// <param name="firmwideDefaults">Optional active firmwide default workset settings.</param>
        /// <returns>True if settings are valid; otherwise, false.</returns>
        public bool IsValid(WorksetSettings? firmwideDefaults)
        {
            return this.FileExists(firmwideDefaults) && !string.IsNullOrEmpty(this.WorksetGroup);
        }

        /// <summary>
        /// Checks if the settings are empty (i.e. no WorksetFile is defined).
        /// </summary>
        /// <returns>True if WorksetFile is null or empty.</returns>
        public bool IsSettingsEmpty()
        {
            return string.IsNullOrEmpty(this.WorksetFile);
        }

        /// <summary>
        /// Checks if the Workset File exists at the path
        /// </summary>
        /// <returns>True if the Workset File exists at the path, false if the Settings aren't valid or the file doesn't exist at the path.</returns>
        public bool FileExists()
        {
            return this.FileExists(null);
        }

        /// <summary>
        /// Checks if the Workset File exists at the resolved path using the optional firmwide default directory
        /// when <see cref="WorksetPath"/> is empty.
        /// </summary>
        /// <param name="firmwideDefaults">Optional active firmwide default workset settings.</param>
        /// <returns>True if the Workset File exists at the resolved path; otherwise, false.</returns>
        public bool FileExists(WorksetSettings? firmwideDefaults)
        {
            string? path = this.FullPath(firmwideDefaults);
            return path != null && File.Exists(path);
        }
    }
}
