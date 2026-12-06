using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Capability bag holding sheet-specific settings for a unified <see cref="ViewModel"/>.
    /// </summary>
    public class SheetSettingsModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets the sheet number.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? SheetNumber { get; set; }

        /// <summary>
        /// Gets or sets the titleblock FamilySymbol ID placed on this sheet.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? TitleBlockTypeId { get; set; }
    }
}
