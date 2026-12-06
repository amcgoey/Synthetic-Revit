using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Capability bag holding 3D-specific settings for a unified <see cref="ViewModel"/>.
    /// </summary>
    public class ThreeDSettingsModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets a value indicating whether the 3D view is perspective rather than isometric.
        /// </summary>
        public bool IsPerspective { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the 3D view orientation is saved and locked.
        /// </summary>
        public bool IsLocked { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the 3D section box is active.
        /// </summary>
        public bool IsSectionBoxActive { get; set; }

        /// <summary>
        /// Gets or sets the 3D section box bounds when applicable (non-template, non-perspective).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public BoundingBoxXYZModel? SectionBox { get; set; }
    }
}
