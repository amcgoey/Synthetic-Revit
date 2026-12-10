using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Capability bag holding plan-specific settings for a unified <see cref="ViewModel"/>.
    /// </summary>
    public class PlanSettingsModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets the plan view range.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public PlanViewRangeModel? ViewRange { get; set; }

        /// <summary>
        /// Gets or sets the underlay base level ID.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? UnderlayBaseLevelId { get; set; }

        /// <summary>
        /// Gets or sets the underlay top level ID.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? UnderlayTopLevelId { get; set; }

        /// <summary>
        /// Gets or sets the underlay orientation enum value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? UnderlayOrientation { get; set; }
    }
}
