using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevitView = Autodesk.Revit.DB.View;

using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;

namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Translator governing the extraction and injection of Revit View elements, scoped to ViewPlan and ViewDrafting.
    /// Manages viewrange, underlays, graphical overrides, filters, crop boxes, and parameter controls.
    /// </summary>
    internal class ViewTranslator : IModelTranslator<RevitView, ViewModel>
    {
        private readonly IIdentityService _identityService;

        private static readonly HashSet<long> ViewOwnedBuiltInParameterIds = new HashSet<long>
        {
            (long)BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP,
            (long)BuiltInParameter.VIEW_PHASE,
            (long)BuiltInParameter.VIEW_PHASE_FILTER,
            (long)BuiltInParameter.VIEW_TEMPLATE,
            (long)BuiltInParameter.VIEW_SCALE,
            (long)BuiltInParameter.VIEW_DETAIL_LEVEL,
            (long)BuiltInParameter.VIEW_DISCIPLINE,
            (long)BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE,
            (long)BuiltInParameter.VIEWER_BOUND_ACTIVE_FAR,
            (long)BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING,
            (long)BuiltInParameter.VIEWER_BOUND_OFFSET_FAR,
            (long)BuiltInParameter.VIEW_PARTS_VISIBILITY,
            (long)BuiltInParameter.VIEW_NAME,
            (long)BuiltInParameter.SHEET_NAME,
            (long)BuiltInParameter.SHEET_NUMBER
        };

        internal static bool IsViewOwnedBuiltInParameter(long paramId) => ViewOwnedBuiltInParameterIds.Contains(paramId);

        private static readonly Lazy<HashSet<string>> ViewOwnedBuiltInParameterNames = new Lazy<HashSet<string>>(BuildViewOwnedBuiltInParameterNames);

        private static HashSet<string> BuildViewOwnedBuiltInParameterNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (long id in ViewOwnedBuiltInParameterIds)
            {
                try
                {
                    string label = LabelUtils.GetLabelFor((BuiltInParameter)id);
                    if (!string.IsNullOrEmpty(label))
                    {
                        names.Add(label);
                    }
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to resolve localized label for BuiltInParameter {id}: {ex.Message}");
                }
            }
            return names;
        }

        internal static bool IsViewOwnedParameterName(string? name) =>
            !string.IsNullOrEmpty(name) && ViewOwnedBuiltInParameterNames.Value.Contains(name!);

        public ViewTranslator(IIdentityService identityService)
        {
            _identityService = identityService ?? throw new ArgumentNullException(nameof(identityService));
        }

        /// <summary>
        /// Extracts a live Revit <see cref="RevitView"/> into a <see cref="ViewModel"/> for comparison
        /// without mutating the document or re-extracting generic parameters.
        /// </summary>
        internal static ViewModel ExtractLiveViewModel(
            RevitView view,
            Document doc,
            IIdentityService identityService,
            bool isStandardsTemplate)
        {
            if (view == null) throw new ArgumentNullException(nameof(view));
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (identityService == null) throw new ArgumentNullException(nameof(identityService));

            var model = new ViewModel
            {
                IsTemplate = isStandardsTemplate,
                Name = view.Name ?? string.Empty,
                Class = view.GetType().FullName ?? typeof(RevitView).FullName ?? "Autodesk.Revit.DB.View",
                Category = view.Category?.Name ?? string.Empty
            };
            new ViewTranslator(identityService).ExtractSpecifics(view, model, doc);
            return model;
        }

        public static bool IsGraphicalView(ViewType type)
        {
            return type != ViewType.Schedule &&
                   type != ViewType.DrawingSheet &&
                   type != ViewType.ProjectBrowser &&
                   type != ViewType.SystemBrowser &&
                   type != ViewType.Undefined &&
                   type != ViewType.CostReport &&
                   type != ViewType.LoadsReport &&
#if REVIT2023 || REVIT2024 || REVIT2025 || REVIT2026
                   type != ViewType.PresureLossReport;
#else
                   type != ViewType.PressureLossReport;
#endif
        }

        private static bool HasModelDisplayAndLightingProperties(ViewType type)
        {
            return IsGraphicalView(type) &&
                   type != ViewType.DraftingView &&
                   type != ViewType.Legend;
        }

        public void ExtractSpecifics(RevitView view, ViewModel model, Document doc)
        {
            if (view == null) throw new ArgumentNullException(nameof(view));
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            bool isStandardsTemplate = model.IsTemplate;
            model.IsViewTemplate = view.IsTemplate;
            model.ViewType = new EnumModel(typeof(ViewType), view.ViewType);

            if (!view.IsTemplate && view.ViewTemplateId != ElementId.InvalidElementId)
            {
                model.ViewTemplateId = _identityService.ToModel(view.ViewTemplateId, doc, isStandardsTemplate);
            }
            else
            {
                model.ViewTemplateId = null;
            }

            if (IsGraphicalView(view.ViewType))
            {
                bool hasModelDisplay = HasModelDisplayAndLightingProperties(view.ViewType);
                if (hasModelDisplay)
                {
                    model.DisplayStyle = TryExtractViewEnum<DisplayStyle>(view, v => v.DisplayStyle, nameof(view.DisplayStyle));
                    model.SunlightIntensity = TryExtractViewInt(view, v => v.SunlightIntensity, nameof(view.SunlightIntensity));
                    model.ShadowIntensity = TryExtractViewInt(view, v => v.ShadowIntensity, nameof(view.ShadowIntensity));
                    model.Discipline = TryExtractViewEnum<ViewDiscipline>(view, v => v.Discipline, nameof(view.Discipline));
                    model.PartsVisibility = TryExtractViewEnum<PartsVisibility>(view, v => v.PartsVisibility, nameof(view.PartsVisibility));

                    Parameter? farClipActiveParam = view.get_Parameter(BuiltInParameter.VIEWER_BOUND_ACTIVE_FAR)
                                                    ?? view.get_Parameter(BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
                    if (farClipActiveParam != null && farClipActiveParam.HasValue)
                    {
                        model.FarClipSettings = farClipActiveParam.AsInteger();
                    }

                    Parameter? farClipOffsetParam = view.get_Parameter(BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
                    if (farClipOffsetParam != null && farClipOffsetParam.HasValue)
                    {
                        model.FarClipOffset = farClipOffsetParam.AsDouble();
                    }
                }

                model.Scale = TryExtractViewInt(view, v => v.Scale, nameof(view.Scale));
                model.DetailLevel = TryExtractViewEnum<ViewDetailLevel>(view, v => v.DetailLevel, nameof(view.DetailLevel));

                if (!view.IsTemplate && view.ViewType != ViewType.Legend)
                {
                    try
                    {
                        model.CropBox = view.CropBox.ToModel();
                        model.CropBoxActive = view.CropBoxActive;
                        model.CropBoxVisible = view.CropBoxVisible;
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to extract CropBox for view '{view.Name}': {ex.Message}");
                    }

                    Parameter annotationCropParam = view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
                    if (annotationCropParam != null && annotationCropParam.HasValue)
                    {
                        model.AnnotationCropActive = annotationCropParam.AsInteger() == 1;
                    }
                }

                model.CategoryGraphicOverrides = CategoryGraphicOverrideTranslator.GetCategoryGraphicOverrides(view, _identityService, isStandardsTemplate);

                var filters = view.GetOrderedFilters();
                if (filters != null && filters.Count > 0)
                {
                    model.ViewFilterOverrides = new List<ViewFilterOverrideModel>();
                    foreach (ElementId filterId in filters)
                    {
                        ParameterFilterElement? filter = doc.GetElement(filterId) as ParameterFilterElement;
                        if (filter != null)
                        {
                            OverrideGraphicSettings ogs = view.GetFilterOverrides(filterId);
                            var filterOverride = filter.ToModel(ogs, doc, _identityService, isStandardsTemplate);
                            filterOverride.IsVisible = view.GetFilterVisibility(filterId);
                            filterOverride.IsEnabled = view.GetIsFilterEnabled(filterId);
                            model.ViewFilterOverrides.Add(filterOverride);
                        }
                    }
                }
            }

            model.ViewFamilyTypeId = _identityService.ToModel(view.GetTypeId(), doc, isStandardsTemplate);

            Parameter phaseParam = view.get_Parameter(BuiltInParameter.VIEW_PHASE);
            if (phaseParam != null && phaseParam.HasValue)
            {
                model.Phase = _identityService.ToModel(phaseParam.AsElementId(), doc, isStandardsTemplate);
            }

            Parameter phaseFilterParam = view.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER);
            if (phaseFilterParam != null && phaseFilterParam.HasValue)
            {
                model.PhaseFilter = _identityService.ToModel(phaseFilterParam.AsElementId(), doc, isStandardsTemplate);
            }

            if (view is ViewPlan viewPlan)
            {
                model.LevelId = _identityService.ToModel(viewPlan.GenLevel?.Id, doc, isStandardsTemplate);
                model.PlanSettings = ExtractPlanSettings(viewPlan, doc, isStandardsTemplate);
            }
            else if (view is View3D view3D)
            {
                model.ThreeDSettings = ExtractThreeDSettings(view3D);
            }
            else if (view is ViewSheet viewSheet)
            {
                model.SheetSettings = ExtractSheetSettings(viewSheet, doc, isStandardsTemplate);
            }
            else if (view is ViewSchedule viewSchedule)
            {
                model.ScheduleSettings = ScheduleTranslationHelper.ExtractScheduleSettings(viewSchedule, doc, _identityService, isStandardsTemplate);
            }

            if (view.IsTemplate)
            {
                model.NonControlledParameterIds.Clear();
                ICollection<ElementId> nonControlledIds = view.GetNonControlledTemplateParameterIds();
                foreach (ElementId id in nonControlledIds)
                {
                    ElementIdModel? idModel = ExtractNonControlledParameterId(id, doc, isStandardsTemplate);
                    if (idModel != null)
                    {
                        model.NonControlledParameterIds.Add(idModel);
                    }
                }

                model.NonControlledParameterIds = model.NonControlledParameterIds
                    .OrderBy(id => id.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(id => id.Id)
                    .ToList();
            }

            // Extract Scope Box
            try
            {
                Parameter scopeBoxParam = view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
                if (scopeBoxParam != null && scopeBoxParam.HasValue)
                {
                    model.ScopeBoxId = _identityService.ToModel(scopeBoxParam.AsElementId(), doc, isStandardsTemplate);
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract Scope Box for view '{view.Name}': {ex.Message}");
            }

            // Purge View-owned BuiltInParameters from generic parameters
            if (model.Parameters != null)
            {
                model.Parameters.RemoveAll(p => IsViewOwnedBuiltInParameter(p.Id));
            }
        }

        public RevitView? InjectSpecifics(ViewModel model, RevitView? revitElement, Document doc)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            bool wasCreated = revitElement == null;
            if (revitElement == null)
            {
                if (model.IsViewTemplate)
                {
                    revitElement = CreateViewTemplateFromModel(model, doc);
                }
                else
                {
                    string className = model.Class ?? string.Empty;
                    if (string.Equals(model.ViewType?.Value, "Legend", StringComparison.OrdinalIgnoreCase))
                    {
                        RevitView? legendSeed = new FilteredElementCollector(doc)
                            .OfClass(typeof(RevitView))
                            .Cast<RevitView>()
                            .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.Legend);

                        if (legendSeed == null)
                        {
                            SerializationResultModel.LogWarning($"Skipped Legend '{model.Name}': target document has no existing Legend to duplicate.");
                            return null;
                        }

                        ElementId duplicatedLegendId = legendSeed.Duplicate(ViewDuplicateOption.Duplicate);
                        revitElement = doc.GetElement(duplicatedLegendId) as RevitView;
                    }
                    else if (string.Equals(className, "Autodesk.Revit.DB.ViewSheet", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(model.ViewType?.Value, "DrawingSheet", StringComparison.OrdinalIgnoreCase))
                    {
                        revitElement = CreateViewSheet(model, doc);
                    }
                    else if (string.Equals(className, "Autodesk.Revit.DB.ViewSchedule", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(model.ViewType?.Value, "Schedule", StringComparison.OrdinalIgnoreCase))
                    {
                        revitElement = ScheduleTranslationHelper.CreateScheduleByKind(doc, model.ScheduleSettings, _identityService);
                    }
                    else
                    {
                        // Physical View Creation
                        bool expectsDrafting = string.Equals(model.ViewType?.Value, "DraftingView", StringComparison.OrdinalIgnoreCase) ||
                                             string.Equals(className, "Autodesk.Revit.DB.ViewDrafting", StringComparison.OrdinalIgnoreCase);

                        ElementId viewFamilyTypeId = _identityService.ResolveElementId(model.ViewFamilyTypeId, doc);
                        ViewFamilyType? vft = doc.GetElement(viewFamilyTypeId) as ViewFamilyType;
                        if (expectsDrafting && (vft == null || vft.ViewFamily != ViewFamily.Drafting))
                        {
                            vft = ResolveViewFamilyTypeForFamily(doc, ViewFamily.Drafting, model.ViewFamilyTypeId?.Name, model.Name);
                            viewFamilyTypeId = vft?.Id ?? ElementId.InvalidElementId;
                        }
                        else if (viewFamilyTypeId == ElementId.InvalidElementId)
                        {
                            viewFamilyTypeId = GetDefaultViewFamilyTypeId(doc, model);
                            vft = doc.GetElement(viewFamilyTypeId) as ViewFamilyType;
                        }

                        // Determine view type from the ViewFamilyType
                        bool isPlan = false;
                        bool isDrafting = false;
                        bool isSection = false;
                        bool isDetail = false;
                        bool isElevation = false;

                        if (vft != null)
                        {
                            isPlan = vft.ViewFamily == ViewFamily.FloorPlan || vft.ViewFamily == ViewFamily.CeilingPlan || vft.ViewFamily == ViewFamily.AreaPlan;
                            isDrafting = vft.ViewFamily == ViewFamily.Drafting;
                            isSection = vft.ViewFamily == ViewFamily.Section;
                            isDetail = vft.ViewFamily == ViewFamily.Detail;
                            isElevation = vft.ViewFamily == ViewFamily.Elevation;
                        }
                        else
                        {
                            isPlan = className.Contains("ViewPlan");
                            isDrafting = className.Contains("ViewDrafting");
                            isSection = className.Contains("ViewSection") && !className.Contains("Detail") && !className.Contains("Elevation");
                        }

                        if (isPlan)
                        {
                            var levelId = _identityService.ResolveElementId(model.LevelId, doc);
                            if (levelId == ElementId.InvalidElementId)
                            {
                                throw new InvalidOperationException($"Cannot create plan view '{model.Name}' because Level ID is missing or unresolved.");
                            }

                            revitElement = ViewPlan.Create(doc, viewFamilyTypeId, levelId);
                        }
                        else if (isDrafting)
                        {
                            if (viewFamilyTypeId == ElementId.InvalidElementId)
                            {
                                SerializationResultModel.LogWarning($"Skipped Drafting View '{model.Name}': target document has no Drafting ViewFamilyType.");
                                return null;
                            }
                            revitElement = ViewDrafting.Create(doc, viewFamilyTypeId);
                        }
                        else if (isSection || isDetail)
                        {
                            BoundingBoxXYZ sectionBox;
                            if (model.CropBox != null)
                            {
                                sectionBox = model.CropBox.ToNative();
                            }
                            else
                            {
                                sectionBox = new BoundingBoxXYZ();
                                sectionBox.Min = new XYZ(-10, -10, -10);
                                sectionBox.Max = new XYZ(10, 10, 10);
                            }

                            if (isDetail)
                            {
                                revitElement = ViewSection.CreateDetail(doc, viewFamilyTypeId, sectionBox);
                            }
                            else
                            {
                                revitElement = ViewSection.CreateSection(doc, viewFamilyTypeId, sectionBox);
                            }
                        }
                        else if (isElevation)
                        {
                            RevitView? planView = new FilteredElementCollector(doc)
                                .OfClass(typeof(ViewPlan))
                                .Cast<ViewPlan>()
                                .FirstOrDefault(v => !v.IsTemplate);

                            if (planView == null)
                            {
                                throw new InvalidOperationException($"Cannot create elevation view '{model.Name}' because no non-template plan view was found to host the marker.");
                            }

                            XYZ origin = XYZ.Zero;
                            if (model.CropBox != null && model.CropBox.Transform != null && model.CropBox.Transform.Origin != null)
                            {
                                origin = model.CropBox.Transform.Origin.ToNative();
                            }

                            int scale = (model.Scale.HasValue && model.Scale.Value > 0) ? model.Scale.Value : 100;

                            ElevationMarker marker = ElevationMarker.CreateElevationMarker(doc, viewFamilyTypeId, origin, scale);
                            revitElement = marker.CreateElevation(doc, planView.Id, 0);
                        }
                        else
                        {
                            throw new NotSupportedException($"Creating view type '{model.Class}' is not supported by ViewTranslator.");
                        }
                    }
                }
            }

            if (revitElement != null && !revitElement.IsTemplate && revitElement.ViewTemplateId != ElementId.InvalidElementId)
            {
                try
                {
                    revitElement.ViewTemplateId = ElementId.InvalidElementId;
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to detach ViewTemplateId before injecting properties on view '{model.Name}': {ex.Message}");
                }
            }

            if (revitElement != null && !string.IsNullOrWhiteSpace(model.Name) && revitElement.Name != model.Name)
            {
                try
                {
                    revitElement.Name = model.Name;
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to set Name '{model.Name}' on view: {ex.Message}");
                }
            }

            // Apply view modifications
            if (IsGraphicalView(revitElement.ViewType))
            {
                bool hasModelDisplay = HasModelDisplayAndLightingProperties(revitElement.ViewType);

                if (hasModelDisplay)
                {
                    if (model.DisplayStyle != null && !string.IsNullOrEmpty(model.DisplayStyle.Type))
                    {
                        try
                        {
                            revitElement.DisplayStyle = (DisplayStyle)model.DisplayStyle.ToEnum();
                        }
                        catch (Exception ex)
                        {
                            SerializationResultModel.LogWarning($"Failed to set DisplayStyle on view '{model.Name}': {ex.Message}");
                        }
                    }

                    if (model.SunlightIntensity.HasValue)
                    {
                        try
                        {
                            revitElement.SunlightIntensity = model.SunlightIntensity.Value;
                        }
                        catch (Exception ex)
                        {
                            SerializationResultModel.LogWarning($"Failed to set SunlightIntensity on view '{model.Name}': {ex.Message}");
                        }
                    }

                    if (model.ShadowIntensity.HasValue)
                    {
                        try
                        {
                            revitElement.ShadowIntensity = model.ShadowIntensity.Value;
                        }
                        catch (Exception ex)
                        {
                            SerializationResultModel.LogWarning($"Failed to set ShadowIntensity on view '{model.Name}': {ex.Message}");
                        }
                    }
                }

                // Scale (skip on Perspective 3D views where Scale is not applicable)
                bool isPerspective3D = revitElement is View3D v3dScale && !v3dScale.IsTemplate && IsView3DPerspective(v3dScale);
                if (!isPerspective3D && model.Scale.HasValue && model.Scale.Value > 0 && revitElement.Scale != model.Scale.Value)
                {
                    try
                    {
                        revitElement.Scale = model.Scale.Value;
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to set Scale {model.Scale.Value} on view '{model.Name}': {ex.Message}");
                    }
                }

                // DetailLevel
                Parameter detailParam = revitElement.get_Parameter(BuiltInParameter.VIEW_DETAIL_LEVEL);
                if (detailParam != null && !detailParam.IsReadOnly && model.DetailLevel != null && !string.IsNullOrEmpty(model.DetailLevel.Type))
                {
                    revitElement.DetailLevel = (ViewDetailLevel)model.DetailLevel.ToEnum();
                }

                if (hasModelDisplay)
                {
                    // Discipline
                    Parameter disciplineParam = revitElement.get_Parameter(BuiltInParameter.VIEW_DISCIPLINE);
                    if (disciplineParam != null && !disciplineParam.IsReadOnly && model.Discipline != null && !string.IsNullOrEmpty(model.Discipline.Type))
                    {
                        try
                        {
                            revitElement.Discipline = (ViewDiscipline)model.Discipline.ToEnum();
                        }
                        catch (Exception ex)
                        {
                            SerializationResultModel.LogWarning($"Failed to set Discipline on view '{model.Name}': {ex.Message}");
                        }
                    }

                    // Depth / Far Clipping (applies to both live views and View Templates)
                    try
                    {
                        Parameter? farClipActiveParam = revitElement.get_Parameter(BuiltInParameter.VIEWER_BOUND_ACTIVE_FAR)
                                                        ?? revitElement.get_Parameter(BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
                        if (farClipActiveParam != null && !farClipActiveParam.IsReadOnly && model.FarClipSettings.HasValue)
                        {
                            farClipActiveParam.Set(model.FarClipSettings.Value);
                        }
                        Parameter? farClipOffsetParam = revitElement.get_Parameter(BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
                        if (farClipOffsetParam != null && !farClipOffsetParam.IsReadOnly && model.FarClipOffset.HasValue)
                        {
                            farClipOffsetParam.Set(model.FarClipOffset.Value);
                        }
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to apply FarClip settings on view '{model.Name}': {ex.Message}");
                    }
                }

                if (revitElement.AreGraphicsOverridesAllowed())
                {
                    var appliedCategoryIds = new HashSet<ElementId>();
                    if (model.CategoryGraphicOverrides != null)
                    {
                        foreach (CategoryGraphicOverridesModel catOverride in model.CategoryGraphicOverrides)
                        {
                            Category? resolvedCat = catOverride.Category?.GetCategory(doc, catOverride.ParentCategory);
                            if (resolvedCat != null)
                            {
                                appliedCategoryIds.Add(resolvedCat.Id);
                            }
                            GraphicOverrideUtility.ModifyOverrideGraphicSettings(catOverride, revitElement, _identityService);
                        }
                    }

                    ResetAbsentCategoryOverrides(revitElement, doc, appliedCategoryIds);

                    var appliedFilterIds = new HashSet<ElementId>();
                    if (model.ViewFilterOverrides != null)
                    {
                        foreach (ViewFilterOverrideModel filterOverride in model.ViewFilterOverrides)
                        {
                            if (filterOverride.FilterId != null)
                            {
                                ElementId filterId = _identityService.ResolveElementId(filterOverride.FilterId, doc);
                                if (filterId != ElementId.InvalidElementId)
                                {
                                    appliedFilterIds.Add(filterId);
                                    if (!revitElement.GetFilters().Contains(filterId))
                                    {
                                        try
                                        {
                                            revitElement.AddFilter(filterId);
                                        }
                                        catch (Exception ex)
                                        {
                                            SerializationResultModel.LogWarning($"Failed to add filter '{filterOverride.FilterId.Name}' to view '{model.Name}': {ex.Message}");
                                        }
                                    }

                                    if (revitElement.GetFilters().Contains(filterId))
                                    {
                                        try
                                        {
                                            revitElement.SetFilterVisibility(filterId, filterOverride.IsVisible);
                                            revitElement.SetIsFilterEnabled(filterId, filterOverride.IsEnabled);
                                            revitElement.SetFilterOverrides(filterId, GraphicOverrideUtility.ToOverrideGraphicSettings(filterOverride, doc, _identityService));
                                        }
                                        catch (Exception ex)
                                        {
                                            SerializationResultModel.LogWarning($"Failed to apply filter overrides '{filterOverride.FilterId.Name}' on view '{model.Name}': {ex.Message}");
                                        }
                                    }
                                }
                            }
                        }
                    }

                    foreach (ElementId existingFilterId in revitElement.GetFilters().ToList())
                    {
                        if (!appliedFilterIds.Contains(existingFilterId))
                        {
                            try
                            {
                                revitElement.RemoveFilter(existingFilterId);
                            }
                            catch (Exception ex)
                            {
                                SerializationResultModel.LogWarning($"Failed to remove absent filter '{existingFilterId}' from view '{model.Name}': {ex.Message}");
                            }
                        }
                    }
                }

                // Parts Visibility
                Parameter partsParam = revitElement.get_Parameter(BuiltInParameter.VIEW_PARTS_VISIBILITY);
                if (hasModelDisplay && partsParam != null && !partsParam.IsReadOnly && model.PartsVisibility != null && !string.IsNullOrEmpty(model.PartsVisibility.Type))
                {
                    try
                    {
                        revitElement.PartsVisibility = (PartsVisibility)model.PartsVisibility.ToEnum();
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to set PartsVisibility on view '{model.Name}': {ex.Message}");
                    }
                }

                // Crop Box
                if (!revitElement.IsTemplate && revitElement.ViewType != ViewType.Legend)
                {
                    try
                    {
                        if (model.CropBox != null)
                        {
                            BoundingBoxXYZ nativeCropBox = model.CropBox.ToNative();
                            if (nativeCropBox != null)
                            {
                                revitElement.CropBox = nativeCropBox;
                            }
                        }
                        if (model.CropBoxActive.HasValue)
                        {
                            revitElement.CropBoxActive = model.CropBoxActive.Value;
                        }
                        if (model.CropBoxVisible.HasValue)
                        {
                            revitElement.CropBoxVisible = model.CropBoxVisible.Value;
                        }
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to apply CropBox on view '{model.Name}': {ex.Message}");
                    }

                    try
                    {
                        var annotationCropParam = revitElement.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
                        if (annotationCropParam != null && !annotationCropParam.IsReadOnly)
                        {
                            if (model.AnnotationCropActive.HasValue)
                            {
                                annotationCropParam.Set(model.AnnotationCropActive.Value ? 1 : 0);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to apply AnnotationCropActive on view '{model.Name}': {ex.Message}");
                    }
                }
            }

            try
            {
                // Phase
                Parameter phaseParam = revitElement.get_Parameter(BuiltInParameter.VIEW_PHASE);
                if (phaseParam != null && !phaseParam.IsReadOnly && model.Phase != null)
                {
                    phaseParam.Set(_identityService.ResolveElementId(model.Phase, doc));
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to apply Phase on view '{model.Name}': {ex.Message}");
            }

            try
            {
                // PhaseFilter
                Parameter phaseFilterParam = revitElement.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER);
                if (phaseFilterParam != null && !phaseFilterParam.IsReadOnly && model.PhaseFilter != null)
                {
                    phaseFilterParam.Set(_identityService.ResolveElementId(model.PhaseFilter, doc));
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to apply PhaseFilter on view '{model.Name}': {ex.Message}");
            }



            // Scope Box assignment
            if (model.ScopeBoxId != null)
            {
                try
                {
                    ElementId scopeBoxId = _identityService.ResolveElementId(model.ScopeBoxId, doc);
                    if (scopeBoxId != ElementId.InvalidElementId)
                    {
                        Parameter scopeBoxParam = revitElement.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
                        if (scopeBoxParam != null && !scopeBoxParam.IsReadOnly)
                        {
                            scopeBoxParam.Set(scopeBoxId);
                        }
                    }
                    else
                    {
                        SerializationResultModel.LogWarning($"Scope Box '{model.ScopeBoxId.Name}' for view '{model.Name}' was missing or unresolved. Skipping assignment and relying on native crop box.");
                    }
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to apply Scope Box to view '{model.Name}': {ex.Message}");
                }
            }

            if (revitElement is ViewPlan targetPlan && model.PlanSettings != null)
            {
                InjectPlanSettings(targetPlan, model.PlanSettings, doc, model.Name);
            }
            else if (revitElement is View3D target3D && model.ThreeDSettings != null)
            {
                InjectThreeDSettings(target3D, model.ThreeDSettings, model.Name);
            }
            else if (revitElement is ViewSheet targetSheet && model.SheetSettings != null)
            {
                InjectSheetSettings(targetSheet, model.SheetSettings, doc, wasCreated);
            }
            else if (revitElement is ViewSchedule targetSchedule && model.ScheduleSettings != null)
            {
                ScheduleTranslationHelper.InjectScheduleSettings(targetSchedule, model.ScheduleSettings, doc, _identityService, model.Name);
            }

            // ViewTemplate specific properties
            if (model.IsViewTemplate && revitElement.IsTemplate)
            {
                InjectNonControlledParameterIds(model, revitElement, doc);
            }

            return revitElement;
        }

        internal static void RebindViewTemplate(ViewModel model, RevitView revitView, Document doc, IIdentityService identityService)
        {
            if (model == null || revitView == null || doc == null || identityService == null) return;
            if (revitView.IsTemplate || model.ViewTemplateId == null) return;

            ElementId templateId = identityService.ResolveViewTemplate(model.ViewTemplateId, doc, revitView.ViewType);
            if (templateId == ElementId.InvalidElementId)
            {
                SerializationResultModel.LogWarning($"ViewTemplate '{model.ViewTemplateId.Name}' for view '{model.Name}' was missing or unresolved. Skipping template assignment.");
                return;
            }

            if (!(doc.GetElement(templateId) is RevitView templateView) || !templateView.IsTemplate || templateView.ViewType != revitView.ViewType)
            {
                SerializationResultModel.LogWarning($"Resolved element '{model.ViewTemplateId.Name}' for view '{model.Name}' is not a valid View Template for ViewType '{revitView.ViewType}'. Skipping template assignment.");
                return;
            }

            try
            {
                revitView.ViewTemplateId = templateId;
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to rebind ViewTemplate '{model.ViewTemplateId.Name}' on view '{model.Name}': {ex.Message}");
            }
        }

        private RevitView? CreateViewTemplateFromModel(ViewModel model, Document doc)
        {
            ViewType matchingViewType = GetMatchingViewType(model, doc);
            bool wantPerspective = model.ThreeDSettings?.IsPerspective == true;

            // 1. Search for an existing duplicable template of the matching ViewType (matching IsPerspective for View3D and seed kind for Schedule)
            RevitView? templateSource = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitView))
                .Cast<RevitView>()
                .FirstOrDefault(v => v.IsTemplate && v.ViewType == matchingViewType &&
                    v.CanViewBeDuplicated(ViewDuplicateOption.Duplicate) &&
                    (matchingViewType != ViewType.ThreeD || (v is View3D v3d && IsView3DPerspective(v3d) == wantPerspective)) &&
                    (matchingViewType != ViewType.Schedule || (v is ViewSchedule vs && ScheduleTranslationHelper.MatchesScheduleSeed(vs, model.ScheduleSettings, doc, _identityService))));

            if (templateSource != null)
            {
                ElementId newViewId = templateSource.Duplicate(ViewDuplicateOption.Duplicate);
                return doc.GetElement(newViewId) as RevitView;
            }

            // 2. Search for a standard view of the matching ViewType
            RevitView? standardSource = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitView))
                .Cast<RevitView>()
                .FirstOrDefault(v => !v.IsTemplate && v.ViewType == matchingViewType &&
                    (matchingViewType != ViewType.ThreeD || (v is View3D v3d && IsView3DPerspective(v3d) == wantPerspective)) &&
                    (matchingViewType != ViewType.Schedule || (v is ViewSchedule vs && !vs.IsTitleblockRevisionSchedule && ScheduleTranslationHelper.MatchesScheduleSeed(vs, model.ScheduleSettings, doc, _identityService))));

            if (standardSource != null)
            {
                return standardSource.CreateViewTemplate();
            }

            // 3. Seed-and-clean fallback inside a SubTransaction so all temporary elements are committed as cleaned
            using (var subTx = new SubTransaction(doc))
            {
                subTx.Start();
                try
                {
                    RevitView? tempView = null;
                    ElevationMarker? tempMarker = null;
                    ViewPlan? tempHostPlan = null;
                    Level? tempLevel = null;

                    if (matchingViewType == ViewType.DraftingView)
                    {
                        ElementId defaultDraftingType = GetDefaultViewFamilyTypeId(doc, model, matchingViewType);
                        if (defaultDraftingType != ElementId.InvalidElementId)
                        {
                            tempView = ViewDrafting.Create(doc, defaultDraftingType);
                        }
                    }
                    else if (matchingViewType == ViewType.Section || matchingViewType == ViewType.Detail)
                    {
                        ElementId defaultSectionType = GetDefaultViewFamilyTypeId(doc, model, matchingViewType);
                        if (defaultSectionType != ElementId.InvalidElementId)
                        {
                            BoundingBoxXYZ tempBox = new BoundingBoxXYZ { Min = new XYZ(-10, -10, -10), Max = new XYZ(10, 10, 10) };
                            tempView = matchingViewType == ViewType.Detail
                                ? ViewSection.CreateDetail(doc, defaultSectionType, tempBox)
                                : ViewSection.CreateSection(doc, defaultSectionType, tempBox);
                        }
                    }
                    else if (matchingViewType == ViewType.Elevation)
                    {
                        ElementId defaultElevationType = GetDefaultViewFamilyTypeId(doc, model, matchingViewType);
                        if (defaultElevationType != ElementId.InvalidElementId)
                        {
                            ViewPlan? hostPlan = new FilteredElementCollector(doc)
                                .OfClass(typeof(ViewPlan))
                                .Cast<ViewPlan>()
                                .FirstOrDefault(v => !v.IsTemplate);

                            if (hostPlan == null)
                            {
                                ElementId floorPlanType = GetDefaultViewFamilyTypeIdByFamily(doc, ViewFamily.FloorPlan);
                                Level? hostLevel = GetOrCreateTempLevel(doc, ref tempLevel);
                                if (floorPlanType != ElementId.InvalidElementId && hostLevel != null)
                                {
                                    tempHostPlan = ViewPlan.Create(doc, floorPlanType, hostLevel.Id);
                                    hostPlan = tempHostPlan;
                                }
                            }

                            if (hostPlan != null)
                            {
                                tempMarker = ElevationMarker.CreateElevationMarker(doc, defaultElevationType, XYZ.Zero, 100);
                                tempView = tempMarker.CreateElevation(doc, hostPlan.Id, 0);
                            }
                        }
                    }
                    else if (matchingViewType == ViewType.ThreeD)
                    {
                        ElementId default3DType = GetDefaultViewFamilyTypeId(doc, model, matchingViewType);
                        if (default3DType != ElementId.InvalidElementId)
                        {
                            tempView = wantPerspective
                                ? View3D.CreatePerspective(doc, default3DType)
                                : View3D.CreateIsometric(doc, default3DType);
                        }
                    }
                    else if (matchingViewType == ViewType.AreaPlan)
                    {
                        AreaScheme? areaScheme = new FilteredElementCollector(doc)
                            .OfClass(typeof(AreaScheme))
                            .Cast<AreaScheme>()
                            .FirstOrDefault();
                        Level? areaLevel = GetOrCreateTempLevel(doc, ref tempLevel);
                        if (areaScheme != null && areaLevel != null)
                        {
                            tempView = ViewPlan.CreateAreaPlan(doc, areaScheme.Id, areaLevel.Id);
                        }
                    }
                    else if (matchingViewType == ViewType.Schedule)
                    {
                        tempView = ScheduleTranslationHelper.CreateScheduleByKind(doc, model.ScheduleSettings, _identityService);
                    }
                    else
                    {
                        // FloorPlan, CeilingPlan, EngineeringPlan, or general plan fallback
                        ElementId defaultPlanType = GetDefaultViewFamilyTypeId(doc, model, matchingViewType);
                        Level? planLevel = GetOrCreateTempLevel(doc, ref tempLevel);
                        if (defaultPlanType != ElementId.InvalidElementId && planLevel != null)
                        {
                            tempView = ViewPlan.Create(doc, defaultPlanType, planLevel.Id);
                        }
                    }

                    if (tempView == null)
                    {
                        throw new InvalidOperationException($"Could not instantiate a temporary view of type {matchingViewType} to create template '{model.Name}'.");
                    }

                    RevitView? createdTemplate = tempView.CreateViewTemplate();

                    if (tempView.IsValidObject)
                    {
                        doc.Delete(tempView.Id);
                    }
                    if (tempMarker != null && tempMarker.IsValidObject)
                    {
                        doc.Delete(tempMarker.Id);
                    }
                    if (tempHostPlan != null && tempHostPlan.IsValidObject)
                    {
                        doc.Delete(tempHostPlan.Id);
                    }
                    if (tempLevel != null && tempLevel.IsValidObject)
                    {
                        doc.Delete(tempLevel.Id);
                    }

                    subTx.Commit();
                    return createdTemplate;
                }
                catch
                {
                    if (subTx.HasStarted())
                    {
                        subTx.RollBack();
                    }
                    throw;
                }
            }
        }

        private static Level? GetOrCreateTempLevel(Document doc, ref Level? createdTempLevel)
        {
            Level? existing = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .FirstOrDefault();
            if (existing != null)
            {
                return existing;
            }

            createdTempLevel = Level.Create(doc, 0.0);
            return createdTempLevel;
        }

        private static ElementId GetDefaultViewFamilyTypeIdByFamily(Document doc, ViewFamily family)
        {
            var defaultType = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == family);

            return defaultType?.Id ?? ElementId.InvalidElementId;
        }

        private ViewType GetMatchingViewType(ViewModel model, Document doc)
        {
            // 1. Prefer explicit ViewModel.ViewType
            if (model.ViewType != null && !string.IsNullOrWhiteSpace(model.ViewType.Value) &&
                Enum.TryParse<ViewType>(model.ViewType.Value, ignoreCase: true, out ViewType parsedViewType) &&
                parsedViewType != ViewType.Undefined)
            {
                return parsedViewType;
            }

            if (model.ScheduleSettings != null ||
                string.Equals(model.Class, "Autodesk.Revit.DB.ViewSchedule", StringComparison.OrdinalIgnoreCase))
            {
                return ViewType.Schedule;
            }

            // 2. Fallback to ViewFamilyType
            ElementId vftId = _identityService.ResolveElementId(model.ViewFamilyTypeId, doc);
            if (vftId != ElementId.InvalidElementId)
            {
                ViewFamilyType? vft = doc.GetElement(vftId) as ViewFamilyType;
                if (vft != null)
                {
                    switch (vft.ViewFamily)
                    {
                        case ViewFamily.FloorPlan:
                            return ViewType.FloorPlan;
                        case ViewFamily.CeilingPlan:
                            return ViewType.CeilingPlan;
                        case ViewFamily.StructuralPlan:
                            return ViewType.EngineeringPlan;
                        case ViewFamily.AreaPlan:
                            return ViewType.AreaPlan;
                        case ViewFamily.Drafting:
                            return ViewType.DraftingView;
                        case ViewFamily.Section:
                            return ViewType.Section;
                        case ViewFamily.Detail:
                            return ViewType.Detail;
                        case ViewFamily.Elevation:
                            return ViewType.Elevation;
                        case ViewFamily.ThreeDimensional:
                            return ViewType.ThreeD;
                        case ViewFamily.Schedule:
                            return ViewType.Schedule;
                    }
                }
            }

            // 3. Fallback to Class or ViewFamilyTypeId name for legacy JSON
            string className = model.Class ?? string.Empty;
            string typeName = model.ViewFamilyTypeId?.Name ?? string.Empty;

            if (typeName.Contains("Ceiling"))
            {
                return ViewType.CeilingPlan;
            }
            if (typeName.Contains("Structural") || typeName.Contains("Engineering"))
            {
                return ViewType.EngineeringPlan;
            }
            if (typeName.Contains("Area"))
            {
                return ViewType.AreaPlan;
            }
            if (className.Contains("ViewPlan") || typeName.Contains("Floor"))
            {
                return ViewType.FloorPlan;
            }
            if (className.Contains("ViewDrafting") || typeName.Contains("Drafting"))
            {
                return ViewType.DraftingView;
            }
            if (className.Contains("View3D") || typeName.Contains("3D"))
            {
                return ViewType.ThreeD;
            }
            if (className.Contains("ViewSchedule") || typeName.Contains("Schedule"))
            {
                return ViewType.Schedule;
            }
            if (className.Contains("ViewSection"))
            {
                if (typeName.Contains("Detail"))
                {
                    return ViewType.Detail;
                }
                if (typeName.Contains("Elevation"))
                {
                    return ViewType.Elevation;
                }
                return ViewType.Section;
            }

            return ViewType.FloorPlan; // ultimate fallback
        }

        private ElementId GetDefaultViewFamilyTypeId(Document doc, ViewModel model, ViewType? targetViewType = null)
        {
            ViewFamily family = ViewFamily.FloorPlan;

            if (targetViewType.HasValue)
            {
                switch (targetViewType.Value)
                {
                    case ViewType.FloorPlan:
                        family = ViewFamily.FloorPlan;
                        break;
                    case ViewType.CeilingPlan:
                        family = ViewFamily.CeilingPlan;
                        break;
                    case ViewType.EngineeringPlan:
                        family = ViewFamily.StructuralPlan;
                        break;
                    case ViewType.AreaPlan:
                        family = ViewFamily.AreaPlan;
                        break;
                    case ViewType.DraftingView:
                        family = ViewFamily.Drafting;
                        break;
                    case ViewType.Section:
                        family = ViewFamily.Section;
                        break;
                    case ViewType.Detail:
                        family = ViewFamily.Detail;
                        break;
                    case ViewType.Elevation:
                        family = ViewFamily.Elevation;
                        break;
                    case ViewType.ThreeD:
                        family = ViewFamily.ThreeDimensional;
                        break;
                    case ViewType.Schedule:
                        family = ViewFamily.Schedule;
                        break;
                }
            }
            else
            {
                string className = model.Class ?? string.Empty;
                string typeName = model.ViewFamilyTypeId?.Name ?? string.Empty;

                if (className.Contains("ViewDrafting") || typeName.Contains("Drafting"))
                {
                    family = ViewFamily.Drafting;
                }
                else if (typeName.Contains("Ceiling"))
                {
                    family = ViewFamily.CeilingPlan;
                }
                else if (typeName.Contains("Structural") || typeName.Contains("Engineering"))
                {
                    family = ViewFamily.StructuralPlan;
                }
                else if (typeName.Contains("Area"))
                {
                    family = ViewFamily.AreaPlan;
                }
                else if (className.Contains("View3D") || typeName.Contains("3D"))
                {
                    family = ViewFamily.ThreeDimensional;
                }
                else if (typeName.Contains("Floor"))
                {
                    family = ViewFamily.FloorPlan;
                }
                else if (className.Contains("ViewSection") || typeName.Contains("Section"))
                {
                    if (typeName.Contains("Detail"))
                    {
                        family = ViewFamily.Detail;
                    }
                    else if (typeName.Contains("Elevation"))
                    {
                        family = ViewFamily.Elevation;
                    }
                    else
                    {
                        family = ViewFamily.Section;
                    }
                }
            }

            var defaultType = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == family);

            if (defaultType != null)
            {
                SerializationResultModel.LogWarning($"ViewFamilyType for view '{model.Name}' was missing or unresolved. Degraded to default system type '{defaultType.Name}' of family '{family}'.");
                return defaultType.Id;
            }

            return ElementId.InvalidElementId;
        }

        private static ViewFamilyType? ResolveViewFamilyTypeForFamily(Document doc, ViewFamily targetFamily, string? preferredName, string viewName)
        {
            var candidates = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .Where(t => t.ViewFamily == targetFamily)
                .ToList();

            if (candidates.Count == 0)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(preferredName))
            {
                var exact = candidates.FirstOrDefault(t => string.Equals(t.Name, preferredName, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    return exact;
                }
            }

            var fallback = candidates[0];
            SerializationResultModel.LogWarning($"ViewFamilyType for view '{viewName}' was missing or unresolved. Degraded to default system type '{fallback.Name}' of family '{targetFamily}'.");
            return fallback;
        }

        private static EnumModel? TryExtractViewEnum<TEnum>(RevitView view, Func<RevitView, TEnum> getter, string propertyName)
            where TEnum : Enum
        {
            try
            {
                return new EnumModel(typeof(TEnum), getter(view));
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract {propertyName} for view '{view.Name}': {ex.Message}");
                return null;
            }
        }

        private static int? TryExtractViewInt(RevitView view, Func<RevitView, int> getter, string propertyName)
        {
            try
            {
                return getter(view);
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract {propertyName} for view '{view.Name}': {ex.Message}");
                return null;
            }
        }

        private static bool IsView3DPerspective(View3D view3D)
        {
            try
            {
                return view3D.IsPerspective;
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to read IsPerspective for 3D view '{view3D.Name}': {ex.Message}");
                Parameter perspParam = view3D.get_Parameter(BuiltInParameter.VIEWER_PERSPECTIVE);
                return perspParam != null && perspParam.HasValue && perspParam.AsInteger() == 1;
            }
        }

        private static ThreeDSettingsModel ExtractThreeDSettings(View3D view3D)
        {
            var settings = new ThreeDSettingsModel
            {
                IsPerspective = IsView3DPerspective(view3D)
            };

            if (!view3D.IsTemplate && !view3D.IsPerspective)
            {
                try
                {
                    settings.IsLocked = view3D.IsLocked;
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to extract IsLocked for 3D view '{view3D.Name}': {ex.Message}");
                }

                try
                {
                    settings.SectionBox = view3D.GetSectionBox().ToModel();
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to extract SectionBox for 3D view '{view3D.Name}': {ex.Message}");
                }
            }

            try
            {
                if (!view3D.IsTemplate)
                {
                    settings.IsSectionBoxActive = view3D.IsSectionBoxActive;
                }
                else
                {
                    Parameter sectionBoxParam = view3D.get_Parameter(BuiltInParameter.VIEWER_MODEL_CLIP_BOX_ACTIVE);
                    if (sectionBoxParam != null && sectionBoxParam.HasValue)
                    {
                        settings.IsSectionBoxActive = sectionBoxParam.AsInteger() == 1;
                    }
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract IsSectionBoxActive for 3D view '{view3D.Name}': {ex.Message}");
            }

            return settings;
        }

        private static void InjectThreeDSettings(View3D target3D, ThreeDSettingsModel settings, string viewName)
        {
            try
            {
                if (!target3D.IsTemplate)
                {
                    if (target3D.IsSectionBoxActive != settings.IsSectionBoxActive)
                    {
                        target3D.IsSectionBoxActive = settings.IsSectionBoxActive;
                    }
                }
                else
                {
                    Parameter sectionBoxParam = target3D.get_Parameter(BuiltInParameter.VIEWER_MODEL_CLIP_BOX_ACTIVE);
                    if (sectionBoxParam != null && !sectionBoxParam.IsReadOnly)
                    {
                        sectionBoxParam.Set(settings.IsSectionBoxActive ? 1 : 0);
                    }
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to set IsSectionBoxActive on 3D view '{viewName}': {ex.Message}");
            }

            if (!target3D.IsTemplate && !target3D.IsPerspective)
            {
                if (settings.SectionBox != null)
                {
                    try
                    {
                        BoundingBoxXYZ? nativeBox = settings.SectionBox.ToNative();
                        if (nativeBox != null)
                        {
                            target3D.SetSectionBox(nativeBox);
                        }
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to set SectionBox on 3D view '{viewName}': {ex.Message}");
                    }
                }

                try
                {
                    if (settings.IsLocked && !target3D.IsLocked)
                    {
                        target3D.SaveOrientationAndLock();
                    }
                    else if (!settings.IsLocked && target3D.IsLocked)
                    {
                        target3D.Unlock();
                    }
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to update lock state on 3D view '{viewName}': {ex.Message}");
                }
            }
        }

        private PlanSettingsModel ExtractPlanSettings(ViewPlan viewPlan, Document doc, bool isStandardsTemplate)
        {
            var settings = new PlanSettingsModel
            {
                UnderlayBaseLevelId = _identityService.ToModel(viewPlan.GetUnderlayBaseLevel(), doc, isStandardsTemplate)
            };

            try
            {
                settings.UnderlayTopLevelId = _identityService.ToModel(viewPlan.GetUnderlayTopLevel(), doc, isStandardsTemplate);
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract UnderlayTopLevel for plan '{viewPlan.Name}': {ex.Message}");
            }

            try
            {
                settings.UnderlayOrientation = new EnumModel(typeof(UnderlayOrientation), viewPlan.GetUnderlayOrientation());
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract UnderlayOrientation for plan '{viewPlan.Name}': {ex.Message}");
            }

            try
            {
                PlanViewRange viewRange = viewPlan.GetViewRange();
                if (viewRange != null)
                {
                    bool includeBottomClipPlane = viewPlan.ViewType != ViewType.CeilingPlan;
                    settings.ViewRange = ExtractViewRange(viewRange, doc, isStandardsTemplate, includeBottomClipPlane);
                }
            }
            catch (Exception ex)
            {
                settings.ViewRange = null;
                SerializationResultModel.LogWarning($"Failed to extract ViewRange for plan '{viewPlan.Name}': {ex.Message}");
            }

            return settings;
        }

        private SheetSettingsModel ExtractSheetSettings(ViewSheet viewSheet, Document doc, bool isStandardsTemplate)
        {
            ElementIdModel? titleBlockTypeId = null;
            Element? placedTitleBlock = new FilteredElementCollector(doc, viewSheet.Id)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsNotElementType()
                .FirstOrDefault();

            if (placedTitleBlock != null && placedTitleBlock.GetTypeId() != ElementId.InvalidElementId)
            {
                titleBlockTypeId = _identityService.ToModel(placedTitleBlock.GetTypeId(), doc, isStandardsTemplate);
            }

            return new SheetSettingsModel
            {
                SheetNumber = viewSheet.SheetNumber,
                TitleBlockTypeId = titleBlockTypeId
            };
        }

        private ViewSheet CreateViewSheet(ViewModel model, Document doc)
        {
            string? targetSheetNumber = model.SheetSettings?.SheetNumber;
            if (!string.IsNullOrWhiteSpace(targetSheetNumber) && HasDuplicateSheetNumber(doc, targetSheetNumber!, excludeSheetId: null))
            {
                throw new InvalidOperationException($"Cannot create ViewSheet with duplicate SheetNumber '{targetSheetNumber}'.");
            }

            ElementId titleBlockTypeId = ResolveTitleBlockTypeId(model.SheetSettings, doc, isCreate: true);
            return ViewSheet.Create(doc, titleBlockTypeId);
        }

        private void InjectSheetSettings(ViewSheet targetSheet, SheetSettingsModel settings, Document doc, bool wasCreated)
        {
            if (!string.IsNullOrWhiteSpace(settings.SheetNumber) &&
                !string.Equals(targetSheet.SheetNumber, settings.SheetNumber, StringComparison.Ordinal))
            {
                if (HasDuplicateSheetNumber(doc, settings.SheetNumber!, excludeSheetId: targetSheet.Id))
                {
                    throw new InvalidOperationException($"Cannot assign duplicate SheetNumber '{settings.SheetNumber}' to sheet '{targetSheet.Name}'.");
                }

                targetSheet.SheetNumber = settings.SheetNumber;
            }

            if (!wasCreated && settings.TitleBlockTypeId != null)
            {
                ElementId desiredTbId = ResolveTitleBlockTypeId(settings, doc, isCreate: false);
                if (desiredTbId != ElementId.InvalidElementId)
                {
                    Element? existingTb = new FilteredElementCollector(doc, targetSheet.Id)
                        .OfCategory(BuiltInCategory.OST_TitleBlocks)
                        .WhereElementIsNotElementType()
                        .FirstOrDefault();

                    if (existingTb != null)
                    {
                        if (existingTb.GetTypeId() != desiredTbId)
                        {
                            existingTb.ChangeTypeId(desiredTbId);
                        }
                    }
                    else if (doc.GetElement(desiredTbId) is FamilySymbol tbSymbol)
                    {
                        if (!tbSymbol.IsActive)
                        {
                            tbSymbol.Activate();
                        }
                        doc.Create.NewFamilyInstance(XYZ.Zero, tbSymbol, targetSheet);
                    }
                }
            }
        }

        private ElementId ResolveTitleBlockTypeId(SheetSettingsModel? settings, Document doc, bool isCreate)
        {
            if (settings?.TitleBlockTypeId == null)
            {
                return ElementId.InvalidElementId;
            }

            ElementId resolvedId = _identityService.ResolveElementId(settings.TitleBlockTypeId, doc);
            if (resolvedId != ElementId.InvalidElementId &&
                doc.GetElement(resolvedId) is FamilySymbol tbSymbol &&
                IsTitleBlockCategory(tbSymbol))
            {
                return resolvedId;
            }

            SerializationResultModel.LogWarning(
                $"TitleBlock type '{settings.TitleBlockTypeId.Name}' for sheet '{settings.SheetNumber ?? string.Empty}' was missing or unresolved. " +
                (isCreate ? "Falling back to InvalidElementId." : "Keeping existing titleblock."));
            return ElementId.InvalidElementId;
        }

        private static bool HasDuplicateSheetNumber(Document doc, string sheetNumber, ElementId? excludeSheetId)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSheet))
                .Cast<ViewSheet>()
                .Any(s => (excludeSheetId == null || s.Id != excludeSheetId) &&
                          string.Equals(s.SheetNumber, sheetNumber, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsTitleBlockCategory(FamilySymbol symbol)
        {
            Category? cat = symbol.Category ?? symbol.Family?.FamilyCategory;
            if (cat == null) return false;
#if REVIT2023
            return cat.Id.IntegerValue == (int)BuiltInCategory.OST_TitleBlocks;
#else
            return cat.Id.Value == (long)BuiltInCategory.OST_TitleBlocks;
#endif
        }

        private void InjectPlanSettings(ViewPlan viewPlan, PlanSettingsModel settings, Document doc, string viewName)
        {
            if (settings.UnderlayBaseLevelId != null)
            {
                try
                {
                    bool isExplicitNone = IsExplicitUnlimitedOrNone(settings.UnderlayBaseLevelId);
                    ElementId resolvedUnderlayId = isExplicitNone
                        ? ElementId.InvalidElementId
                        : _identityService.ResolveElementId(settings.UnderlayBaseLevelId, doc);

                    if (!isExplicitNone && resolvedUnderlayId == ElementId.InvalidElementId)
                    {
                        SerializationResultModel.LogWarning(
                            $"Could not resolve Underlay base level '{settings.UnderlayBaseLevelId.Name}' for plan '{viewName}'. Skipping Underlay update.");
                    }
                    else
                    {
                        viewPlan.SetUnderlayBaseLevel(resolvedUnderlayId);
                        if (resolvedUnderlayId != ElementId.InvalidElementId &&
                            settings.UnderlayOrientation != null &&
                            !string.IsNullOrEmpty(settings.UnderlayOrientation.Type))
                        {
                            viewPlan.SetUnderlayOrientation((UnderlayOrientation)settings.UnderlayOrientation.ToEnum());
                        }
                    }
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to apply Underlay settings on plan '{viewName}': {ex.Message}");
                }
            }

            if (settings.UnderlayTopLevelId != null)
            {
                try
                {
                    bool isExplicitNone = IsExplicitUnlimitedOrNone(settings.UnderlayTopLevelId);
                    ElementId currentBaseLevelId = viewPlan.GetUnderlayBaseLevel();
                    if (currentBaseLevelId == ElementId.InvalidElementId)
                    {
                        if (!isExplicitNone)
                        {
                            SerializationResultModel.LogWarning(
                                $"Cannot set Underlay top level '{settings.UnderlayTopLevelId.Name}' for plan '{viewName}' because Underlay base level is not set.");
                        }
                    }
                    else
                    {
                        ElementId resolvedTopLevelId = isExplicitNone
                            ? ElementId.InvalidElementId
                            : _identityService.ResolveElementId(settings.UnderlayTopLevelId, doc);

                        if (!isExplicitNone && resolvedTopLevelId == ElementId.InvalidElementId)
                        {
                            SerializationResultModel.LogWarning(
                                $"Could not resolve Underlay top level '{settings.UnderlayTopLevelId.Name}' for plan '{viewName}'. Skipping UnderlayTopLevel update.");
                        }
                        else
                        {
                            viewPlan.SetUnderlayRange(currentBaseLevelId, resolvedTopLevelId);
                        }
                    }
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to apply UnderlayTopLevel on plan '{viewName}': {ex.Message}");
                }
            }

            if (settings.ViewRange != null)
            {
                try
                {
                    PlanViewRange vr = viewPlan.GetViewRange();
                    if (vr != null)
                    {
                        ApplyViewRangePlane(vr, PlanViewPlane.TopClipPlane, settings.ViewRange.TopLevelId, settings.ViewRange.TopOffset, doc, viewName);
                        ApplyViewRangePlane(vr, PlanViewPlane.CutPlane, settings.ViewRange.CutPlaneLevelId, settings.ViewRange.CutPlaneOffset, doc, viewName);

                        if (viewPlan.ViewType != ViewType.CeilingPlan)
                        {
                            ApplyViewRangePlane(vr, PlanViewPlane.BottomClipPlane, settings.ViewRange.BottomLevelId, settings.ViewRange.BottomOffset, doc, viewName);
                        }

                        ApplyViewRangePlane(vr, PlanViewPlane.ViewDepthPlane, settings.ViewRange.ViewDepthLevelId, settings.ViewRange.ViewDepthOffset, doc, viewName);

                        viewPlan.SetViewRange(vr);
                    }
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to apply ViewRange on plan '{viewName}': {ex.Message}");
                }
            }
        }

        private static bool IsExplicitUnlimitedOrNone(ElementIdModel model)
        {
            return model.Id == -1 &&
                   string.IsNullOrEmpty(model.Name) &&
                   string.IsNullOrEmpty(model.Class);
        }

        private void ApplyViewRangePlane(
            PlanViewRange vr,
            PlanViewPlane plane,
            ElementIdModel? levelModel,
            double offset,
            Document doc,
            string viewName)
        {
            if (levelModel == null) return;

            if (IsExplicitUnlimitedOrNone(levelModel))
            {
                try
                {
                    vr.SetLevelId(plane, PlanViewRange.Unlimited);
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to set {plane} to Unlimited on plan '{viewName}': {ex.Message}");
                }
                return;
            }

            ElementId lvlId = _identityService.ResolveElementId(levelModel, doc);
            if (lvlId == ElementId.InvalidElementId)
            {
                SerializationResultModel.LogWarning(
                    $"Could not resolve level '{levelModel.Name}' for {plane} on plan '{viewName}'. Applying offset independently.");
            }
            else
            {
                try
                {
                    vr.SetLevelId(plane, lvlId);
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to set {plane} level on plan '{viewName}': {ex.Message}");
                }
            }

            try
            {
                vr.SetOffset(plane, offset);
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to set {plane} offset ({offset}) on plan '{viewName}': {ex.Message}");
            }
        }

        protected PlanViewRangeModel ExtractViewRange(PlanViewRange viewRange, Document doc, bool isStandardsTemplate)
        {
            return ExtractViewRange(viewRange, doc, isStandardsTemplate, includeBottomClipPlane: true);
        }

        protected PlanViewRangeModel ExtractViewRange(PlanViewRange viewRange, Document doc, bool isStandardsTemplate, bool includeBottomClipPlane)
        {
            if (viewRange == null) throw new ArgumentNullException(nameof(viewRange));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            var model = new PlanViewRangeModel();
            model.TopLevelId = _identityService.ToModel(viewRange.GetLevelId(PlanViewPlane.TopClipPlane), doc, isStandardsTemplate);
            model.TopOffset = viewRange.GetOffset(PlanViewPlane.TopClipPlane);

            model.CutPlaneLevelId = _identityService.ToModel(viewRange.GetLevelId(PlanViewPlane.CutPlane), doc, isStandardsTemplate);
            model.CutPlaneOffset = viewRange.GetOffset(PlanViewPlane.CutPlane);

            if (includeBottomClipPlane)
            {
                model.BottomLevelId = _identityService.ToModel(viewRange.GetLevelId(PlanViewPlane.BottomClipPlane), doc, isStandardsTemplate);
                model.BottomOffset = viewRange.GetOffset(PlanViewPlane.BottomClipPlane);
            }

            model.ViewDepthLevelId = _identityService.ToModel(viewRange.GetLevelId(PlanViewPlane.ViewDepthPlane), doc, isStandardsTemplate);
            model.ViewDepthOffset = viewRange.GetOffset(PlanViewPlane.ViewDepthPlane);

            return model;
        }

        private static void ResetAbsentCategoryOverrides(RevitView view, Document doc, HashSet<ElementId> appliedCategoryIds)
        {
            foreach (Category category in doc.Settings.Categories)
            {
                if (!category.IsVisibleInUI) continue;

                ResetCategoryIfAbsent(view, category, appliedCategoryIds);
                foreach (Category subCategory in category.SubCategories)
                {
                    ResetCategoryIfAbsent(view, subCategory, appliedCategoryIds);
                }
            }
        }

        private static void ResetCategoryIfAbsent(RevitView view, Category category, HashSet<ElementId> appliedCategoryIds)
        {
            if (appliedCategoryIds.Contains(category.Id)) return;

            if (view.CanCategoryBeHidden(category.Id) && view.GetCategoryHidden(category.Id))
            {
                try
                {
                    view.SetCategoryHidden(category.Id, false);
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to reset hidden state for category '{category.Name}' on view '{view.Name}': {ex.Message}");
                }
            }

            try
            {
                OverrideGraphicSettings existing = view.GetCategoryOverrides(category.Id);
                if (CategoryGraphicOverrideTranslator.IsModified(existing))
                {
                    view.SetCategoryOverrides(category.Id, new OverrideGraphicSettings());
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to reset graphic overrides for category '{category.Name}' on view '{view.Name}': {ex.Message}");
            }
        }

        private ElementIdModel? ExtractNonControlledParameterId(ElementId id, Document doc, bool isStandardsTemplate)
        {
            if (id == null || id == ElementId.InvalidElementId) return null;

            long idVal;
#if REVIT2023
            idVal = id.IntegerValue;
#else
            idVal = id.Value;
#endif

            if (idVal < 0)
            {
                string name = string.Empty;
#if REVIT2023
                if (idVal >= int.MinValue && idVal <= int.MaxValue && Enum.IsDefined(typeof(BuiltInParameter), (int)idVal))
                {
                    name = "BuiltInParameter." + ((BuiltInParameter)(int)idVal).ToString();
                }
#else
                if (Enum.IsDefined(typeof(BuiltInParameter), idVal))
                {
                    name = "BuiltInParameter." + ((BuiltInParameter)idVal).ToString();
                }
#endif

                return new ElementIdModel
                {
                    Id = idVal,
                    Name = name,
                    Class = "Autodesk.Revit.DB.ParameterElement",
                    IsTemplate = isStandardsTemplate
                };
            }

            Element? paramElem = doc.GetElement(id);
            if (paramElem is SharedParameterElement spe)
            {
                return new ElementIdModel
                {
                    Id = idVal,
                    Name = spe.Name,
                    Class = "Autodesk.Revit.DB.SharedParameterElement",
                    UniqueId = spe.GuidValue.ToString(),
                    IsTemplate = isStandardsTemplate
                };
            }

            return _identityService.ToModel(id, doc, isStandardsTemplate);
        }

        private void InjectNonControlledParameterIds(ViewModel model, RevitView revitElement, Document doc)
        {
            List<ElementId> nonControlledIds = new List<ElementId>();
            ICollection<ElementId> validTemplateParamIds = revitElement.GetTemplateParameterIds();
            var validParamSet = new HashSet<ElementId>(validTemplateParamIds);

            if (model.NonControlledParameterIds != null)
            {
                foreach (ElementIdModel idModel in model.NonControlledParameterIds)
                {
                    if (idModel == null) continue;

                    ElementId resolvedId = _identityService.ResolveElementId(idModel, doc);
                    if (resolvedId == ElementId.InvalidElementId && idModel.Id < -1)
                    {
#if REVIT2023
                        resolvedId = new ElementId((int)idModel.Id);
#else
                        resolvedId = new ElementId(idModel.Id);
#endif
                    }

                    if (resolvedId == ElementId.InvalidElementId)
                    {
                        SerializationResultModel.LogWarning(
                            $"Could not resolve NonControlledParameterId '{idModel.Name}' (Id={idModel.Id}) on view template '{model.Name}'. Skipping.");
                        continue;
                    }

                    if (!validParamSet.Contains(resolvedId))
                    {
                        SerializationResultModel.LogWarning(
                            $"Parameter '{idModel.Name}' (Id={idModel.Id}) is not a valid template parameter for view template '{model.Name}'. Skipping.");
                        continue;
                    }

                    nonControlledIds.Add(resolvedId);
                }
            }

            try
            {
                revitElement.SetNonControlledTemplateParameterIds(nonControlledIds);
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to set NonControlledTemplateParameterIds on template '{model.Name}': {ex.Message}");
            }
        }

        #region Explicit IModelTranslator implementations

        void IModelTranslator.ExtractSpecifics(object revitElement, ObjectModel model, Document doc)
        {
            ExtractSpecifics((RevitView)revitElement, (ViewModel)model, doc);
        }

        object? IModelTranslator.InjectSpecifics(ObjectModel model, object? revitElement, Document doc)
        {
            return InjectSpecifics((ViewModel)model, (RevitView?)revitElement, doc);
        }

        #endregion
    }
}
