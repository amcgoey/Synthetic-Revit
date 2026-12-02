using Newtonsoft.Json;
using Synthetic.Platform.Settings;

namespace Synthetic.Features.ViewManagement.Settings
{
    /// <summary>
    /// Settings for Autonumbering views.
    /// </summary>
    public class ViewAutoNumSettings : ISettingModule
    {
        /// <summary>
        /// Gets the settings module key.
        /// </summary>
        [JsonIgnore]
        public string ModuleKey => Name;

        internal const string DefaultFamily = "Titleblock Grid Location Marker";
        internal const string DefaultFamilyType = "Location Marker INC Titleblock - CD";
        internal const string DefaultXGridName = "Grid Size X Direction";
        internal const string DefaultYGridName = "Grid Size Y Direction";

        /// <summary>
        /// The setting configuration name.
        /// </summary>
        [JsonIgnore]
        public const string Name = "ViewAutoNumber";

        /// <summary>
        /// Gets or sets the family name used for view autonumbering.
        /// </summary>
        [JsonProperty("viewAutoNumFamily")]
        public string ViewAutoNumFamily { get; set; } = DefaultFamily;

        /// <summary>
        /// Gets or sets the family type name used for view autonumbering.
        /// </summary>
        [JsonProperty("viewAutoNumFamilyType")]
        public string ViewAutoNumFamilyType { get; set; } = DefaultFamilyType;

        /// <summary>
        /// Gets or sets the X grid spacing parameter name.
        /// </summary>
        [JsonProperty("viewAutoNumXGridName")]
        public string ViewAutoNumXGridName { get; set; } = DefaultXGridName;

        /// <summary>
        /// Gets or sets the Y grid spacing parameter name.
        /// </summary>
        [JsonProperty("viewAutoNumYGridName")]
        public string ViewAutoNumYGridName { get; set; } = DefaultYGridName;

        /// <summary>
        /// Constructor
        /// </summary>
        public ViewAutoNumSettings() { }

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="family">Name of family to serve as the origin</param>
        /// <param name="familytype">Name of the family type</param>
        /// <param name="xGridName">Name of the parameter to determine the X grid spacing</param>
        /// <param name="yGridName">Name of the parameter to determine the Y grid spacing</param>
        public ViewAutoNumSettings(string family, string familytype, string xGridName, string yGridName)
        {
            this.ViewAutoNumFamily = family;
            this.ViewAutoNumFamilyType = familytype;
            this.ViewAutoNumXGridName = xGridName;
            this.ViewAutoNumYGridName = yGridName;
        }

        /// <summary>
        /// Reset the ViewAutoNumSettings properties to the Defaults
        /// </summary>
        /// <returns>The ViewAutoNumSettings to allow for chaining</returns>
        public ViewAutoNumSettings Defaults()
        {
            this.ViewAutoNumFamily = DefaultFamily;
            this.ViewAutoNumFamilyType = DefaultFamilyType;
            this.ViewAutoNumXGridName = DefaultXGridName;
            this.ViewAutoNumYGridName = DefaultYGridName;

            return this;
        }

        /// <summary>
        /// Checks if all required family, family type, and grid parameter names are non-empty.
        /// </summary>
        /// <returns>True if all setting values are populated; otherwise, false.</returns>
        public bool IsValid()
        {
            return !string.IsNullOrWhiteSpace(this.ViewAutoNumFamily) &&
                   !string.IsNullOrWhiteSpace(this.ViewAutoNumFamilyType) &&
                   !string.IsNullOrWhiteSpace(this.ViewAutoNumXGridName) &&
                   !string.IsNullOrWhiteSpace(this.ViewAutoNumYGridName);
        }
    }
}
