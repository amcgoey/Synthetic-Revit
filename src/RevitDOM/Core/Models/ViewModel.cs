using System.Collections.Generic;
using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Represents a model representation of a Revit View, inheriting from ElementModel.
    /// </summary>
    public class ViewModel : ElementModel
    {
        #region Public Properties

        /// <summary>
        /// Key name for Category overrides.
        /// </summary>
        public const string CategoryKey = "Category";

        /// <summary>
        /// Key name for Hidden status.
        /// </summary>
        public const string HiddenKey = "Hidden";

        /// <summary>
        /// Key name for Override Graphic Settings.
        /// </summary>
        public const string OverrideKey = "OverrideGraphicSettings";
        

        /// <summary>
        /// Gets or sets a value indicating whether this Revit View is a View Template.
        /// Distinct from <see cref="ElementModel.IsTemplate"/> which governs standards-mode serialization.
        /// </summary>
        public bool IsViewTemplate { get; set; }

        /// <summary>
        /// Gets or sets the Revit ViewType enum value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? ViewType { get; set; }

        /// <summary>
        /// Gets or sets the View Template ID assigned to this live view.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? ViewTemplateId { get; set; }

        /// <summary>
        /// Gets or sets the plan-specific capability settings for plan views and plan templates.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public PlanSettingsModel? PlanSettings { get; set; }

        /// <summary>
        /// Gets or sets the 3D-specific capability settings for 3D views and 3D view templates.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ThreeDSettingsModel? ThreeDSettings { get; set; }

        /// <summary>
        /// Gets or sets the sheet-specific capability settings for drawing sheets.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public SheetSettingsModel? SheetSettings { get; set; }

        /// <summary>
        /// Gets or sets the schedule-specific capability settings for schedules and schedule templates.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ScheduleSettingsModel? ScheduleSettings { get; set; }

        /// <summary>
        /// Gets or sets the list of parameter IDs that are not controlled by this template.
        /// </summary>
        public List<ParameterIdModel> NonControlledParameterIds { get; set; } = new List<ParameterIdModel>();

        /// <summary>
        /// Serializes <see cref="NonControlledParameterIds"/> only for View Templates when non-empty.
        /// </summary>
        public bool ShouldSerializeNonControlledParameterIds()
        {
            return IsViewTemplate && NonControlledParameterIds != null && NonControlledParameterIds.Count > 0;
        }

        /// <summary>
        /// Gets or sets the associated Revit View Template object. Ignored in JSON.
        /// </summary>
        [JsonIgnoreAttribute]
        public object? ViewTemplate
        {
            get => this.View;
            set => this.View = value;
        }

        /// <summary>
        /// Gets or sets the display style of the view.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? DisplayStyle { get; set; }
        
        /// <summary>
        /// Gets or sets the shadow intensity.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? ShadowIntensity { get; set; }

        /// <summary>
        /// Gets or sets the sunlight intensity.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? SunlightIntensity { get; set; }

        /// <summary>
        /// Gets or sets the view scale.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? Scale { get; set; }

        /// <summary>
        /// Gets or sets the view detail level.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? DetailLevel { get; set; }

        /// <summary>
        /// Gets or sets the view discipline.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? Discipline { get; set; }

        /// <summary>
        /// Gets or sets the view phase.
        /// </summary>
        public ElementIdModel? Phase { get; set; }

        /// <summary>
        /// Gets or sets the view phase filter.
        /// </summary>
        public ElementIdModel? PhaseFilter { get; set; }

        /// <summary>
        /// Gets or sets the list of view filter overrides applied to this view.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<ViewFilterOverrideModel>? ViewFilterOverrides { get; set; }

        /// <summary>
        /// Gets or sets the list of graphic overrides applied to categories in this view.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<CategoryGraphicOverridesModel>? CategoryGraphicOverrides { get; set; }



        /// <summary>
        /// Gets or sets the associated Level ID (only applies to plan views).
        /// </summary>
        public ElementIdModel? LevelId { get; set; }

        /// <summary>
        /// Gets or sets the associated ViewFamilyType ID.
        /// </summary>
        public ElementIdModel? ViewFamilyTypeId { get; set; }

        /// <summary>
        /// Gets or sets the view crop box (only applies to section, elevation, and plan views).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public BoundingBoxXYZModel? CropBox { get; set; }

        /// <summary>
        /// Gets or sets the associated Scope Box ID.
        /// </summary>
        public ElementIdModel? ScopeBoxId { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the crop box is active.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public bool? CropBoxActive { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the crop box is visible.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public bool? CropBoxVisible { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the annotation crop is active.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public bool? AnnotationCropActive { get; set; }

        /// <summary>
        /// Gets or sets far clip active status.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? FarClipSettings { get; set; }

        /// <summary>
        /// Gets or sets far clip offset value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? FarClipOffset { get; set; }



        /// <summary>
        /// Gets or sets the parts visibility enum value.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public EnumModel? PartsVisibility { get; set; }

        /// <summary>
        /// Gets or sets the associated Revit View. Ignored in JSON.
        /// </summary>
        [JsonIgnoreAttribute]
        public object? View { get; set; }

        /// <summary>
        /// Gets or sets the underlying Revit Element. Ignored in JSON.
        /// </summary>
        [JsonIgnoreAttribute]
        public override object? Element
        {
            get => this.View;
            set => this.View = value;
        }

        #endregion
        #region Public Constructors

        /// <summary>
        /// Initializes a new instance of the ViewModel class.
        /// </summary>
        public ViewModel () { }

        #endregion
    }
}

