using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Identifies the creation and structural kind of a Revit <c>ViewSchedule</c>.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter))]
    public enum ScheduleKind
    {
        SingleCategory,
        MultiCategory,
        KeySchedule,
        MaterialTakeoff,
        SheetList,
        ViewList
    }

    /// <summary>
    /// Capability bag holding schedule-specific settings for a unified <see cref="ViewModel"/>.
    /// </summary>
    public class ScheduleSettingsModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets the target category ID (<c>BuiltInCategory</c> or null for multi-category).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public CategoryIdModel? CategoryId { get; set; }

        /// <summary>
        /// Gets or sets the schedule kind.
        /// </summary>
        public ScheduleKind Kind { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this schedule is a material takeoff.
        /// </summary>
        public bool IsMaterialTakeoff { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this schedule is a key schedule.
        /// </summary>
        public bool IsKeySchedule { get; set; }

        /// <summary>
        /// Gets or sets the key schedule parameter name when <see cref="IsKeySchedule"/> is true.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? KeyScheduleParameterName { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether every instance is itemized.
        /// </summary>
        public bool IsItemized { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether linked files are included.
        /// </summary>
        public bool IncludeLinkedFiles { get; set; }

        /// <summary>
        /// Gets or sets the ordered list of schedule fields.
        /// </summary>
        public List<ScheduleFieldModel> Fields { get; set; } = new List<ScheduleFieldModel>();

        /// <summary>
        /// Gets or sets the ordered list of schedule sorting/grouping rules.
        /// </summary>
        public List<ScheduleSortGroupFieldModel> SortGroupFields { get; set; } = new List<ScheduleSortGroupFieldModel>();

        /// <summary>
        /// Gets or sets the ordered list of schedule filters.
        /// </summary>
        public List<ScheduleFilterModel> Filters { get; set; } = new List<ScheduleFilterModel>();

        /// <summary>
        /// Gets or sets the schedule appearance and grand total settings.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ScheduleAppearanceModel? Appearance { get; set; }
    }

    /// <summary>
    /// Portable representation of a <c>ScheduleField</c>.
    /// </summary>
    public class ScheduleFieldModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets the Revit <c>ScheduleFieldType</c> enum value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? FieldType { get; set; }

        /// <summary>
        /// Gets or sets the parameter ID for this field.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ParameterIdModel? ParameterId { get; set; }

        /// <summary>
        /// Gets or sets the schedule field name (from <c>ScheduleField.GetName()</c>).
        /// </summary>
        public string FieldName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the column heading text.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? ColumnHeading { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the column is hidden.
        /// </summary>
        public bool IsHidden { get; set; }

        /// <summary>
        /// Gets or sets the horizontal alignment enum value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? HorizontalAlignment { get; set; }

        /// <summary>
        /// Gets or sets the display type enum value (<c>ScheduleFieldDisplayType</c>).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? DisplayType { get; set; }

        /// <summary>
        /// Gets or sets the sheet column width in feet.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? SheetColumnWidth { get; set; }

        /// <summary>
        /// Gets or sets the grid column width in feet.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? GridColumnWidth { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this field is a calculated formula field.
        /// </summary>
        public bool IsCalculatedField { get; set; }
    }

    /// <summary>
    /// Portable representation of a <c>ScheduleSortGroupField</c>.
    /// </summary>
    public class ScheduleSortGroupFieldModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets the zero-based index into <see cref="ScheduleSettingsModel.Fields"/>.
        /// </summary>
        public int FieldIndex { get; set; }

        /// <summary>
        /// Gets or sets the field name for diagnostics.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? FieldName { get; set; }

        /// <summary>
        /// Gets or sets the sort order enum value (<c>ScheduleSortOrder</c>).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? SortOrder { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a group header is shown.
        /// </summary>
        public bool ShowHeader { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a group footer is shown.
        /// </summary>
        public bool ShowFooter { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a blank line is shown after the group.
        /// </summary>
        public bool ShowBlankLine { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the footer title is shown.
        /// </summary>
        public bool ShowFooterTitle { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the footer count is shown.
        /// </summary>
        public bool ShowFooterCount { get; set; }
    }

    /// <summary>
    /// Portable representation of a <c>ScheduleFilter</c>.
    /// </summary>
    public class ScheduleFilterModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets the zero-based index into <see cref="ScheduleSettingsModel.Fields"/>.
        /// </summary>
        public int FieldIndex { get; set; }

        /// <summary>
        /// Gets or sets the field name for diagnostics.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? FieldName { get; set; }

        /// <summary>
        /// Gets or sets the filter type enum value (<c>ScheduleFilterType</c>).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? FilterType { get; set; }

        /// <summary>
        /// Gets or sets the value discriminator (<c>"String"</c>, <c>"Double"</c>, <c>"Integer"</c>, <c>"ElementId"</c>, or <c>"None"</c>).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? ValueType { get; set; }

        /// <summary>
        /// Gets or sets the string filter value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? StringValue { get; set; }

        /// <summary>
        /// Gets or sets the double filter value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? DoubleValue { get; set; }

        /// <summary>
        /// Gets or sets the integer filter value.
        /// </summary>
        [JsonProperty("IntegerValue", NullValueHandling = NullValueHandling.Ignore)]
        public int? IntValue { get; set; }

        /// <summary>
        /// Gets or sets the ElementId filter value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? ElementIdValue { get; set; }
    }

    /// <summary>
    /// Portable representation of schedule appearance, headers, and grand total settings.
    /// </summary>
    public class ScheduleAppearanceModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets a value indicating whether the schedule title is shown.
        /// </summary>
        public bool ShowTitle { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether column headers are shown.
        /// </summary>
        public bool ShowHeaders { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether grid lines are shown.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public bool? ShowGridLines { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the grand total row is shown.
        /// </summary>
        public bool ShowGrandTotal { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the grand total title is shown.
        /// </summary>
        public bool ShowGrandTotalTitle { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the grand total count is shown.
        /// </summary>
        public bool ShowGrandTotalCount { get; set; }

        /// <summary>
        /// Gets or sets the grand total title text.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? GrandTotalTitle { get; set; }

        /// <summary>
        /// Gets or sets the title text type ID.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? TitleTextTypeId { get; set; }

        /// <summary>
        /// Gets or sets the header text type ID.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? HeaderTextTypeId { get; set; }

        /// <summary>
        /// Gets or sets the body text type ID.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? BodyTextTypeId { get; set; }
    }
}
