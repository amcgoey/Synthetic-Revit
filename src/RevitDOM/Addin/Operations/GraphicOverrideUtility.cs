using System;
using Autodesk.Revit.DB;
using RevitView = Autodesk.Revit.DB.View;

using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM;

namespace Synthetic.RevitDOM.Operations
{
    /// <summary>
    /// Stateless utility class for resolving pattern element IDs and modifying Revit View graphics and filters overrides.
    /// </summary>
    public static class GraphicOverrideUtility
    {
        /// <summary>
        /// Applies Category Graphic Overrides to a specific Revit View using the injected IIdentityService.
        /// </summary>
        public static void ModifyOverrideGraphicSettings(CategoryGraphicOverridesModel serialOverride, RevitView view, IIdentityService identityService)
        {
            if (serialOverride == null) return;
            if (view == null) return;

            Document document = view.Document;
            Category? category = serialOverride.Category.GetCategory(document, serialOverride.ParentCategory);

            if (category != null)
            {
                if (view.CanCategoryBeHidden(category.Id))
                {
                    try
                    {
                        view.SetCategoryHidden(category.Id, serialOverride.IsHidden);
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to set category hidden for '{serialOverride.Category.Name}' on view '{view.Name}': {ex.Message}");
                    }
                }

                if (serialOverride.GraphicOverride != null)
                {
                    try
                    {
                        OverrideGraphicSettings ogs = ToOverrideGraphicSettings(serialOverride.GraphicOverride, document, identityService);
                        view.SetCategoryOverrides(category.Id, ogs);
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to set category overrides for '{serialOverride.Category.Name}' on view '{view.Name}': {ex.Message}");
                    }
                }
                else
                {
                    try
                    {
                        if (CategoryGraphicOverrideTranslator.IsModified(view.GetCategoryOverrides(category.Id)))
                        {
                            view.SetCategoryOverrides(category.Id, new OverrideGraphicSettings());
                        }
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to clear category overrides for '{serialOverride.Category.Name}' on view '{view.Name}': {ex.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Legacy overload using default RevitIdentityService.
        /// </summary>
        public static void ModifyOverrideGraphicSettings(CategoryGraphicOverridesModel serialOverride, RevitView view)
        {
            ModifyOverrideGraphicSettings(serialOverride, view, new RevitIdentityService());
        }

        /// <summary>
        /// Converts the model representation back to a Revit OverrideGraphicSettings object using the injected IIdentityService.
        /// </summary>
        public static OverrideGraphicSettings ToOverrideGraphicSettings(OverrideGraphicSettingsModel model, Document document, IIdentityService identityService)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (document == null) throw new ArgumentNullException(nameof(document));

            return BuildOverrideGraphicSettings(
                document,
                identityService,
                model.IsSurfaceBackgroundPatternVisible,
                model.SurfaceBackgroundPatternColor,
                model.SurfaceBackgroundPatternId,
                model.IsSurfaceForegroundPatternVisible,
                model.SurfaceForegroundPatternColor,
                model.SurfaceForegroundPatternId,
                model.ProjectionLineColor,
                model.ProjectionLinePatternId,
                model.ProjectionLineWeight,
                model.IsCutBackgroundPatternVisible,
                model.CutBackgroundPatternColor,
                model.CutBackgroundPatternId,
                model.IsCutForegroundPatternVisible,
                model.CutForegroundPatternColor,
                model.CutForegroundPatternId,
                model.CutLineColor,
                model.CutLinePatternId,
                model.CutLineWeight,
                model.Transparency,
                model.Halftone,
                model.DetailLevel);
        }

        /// <summary>
        /// Legacy overload using default RevitIdentityService.
        /// </summary>
        public static OverrideGraphicSettings ToOverrideGraphicSettings(OverrideGraphicSettingsModel model, Document document)
        {
            return ToOverrideGraphicSettings(model, document, new RevitIdentityService());
        }

        /// <summary>
        /// Converts the ViewFilterOverrideModel back to a Revit OverrideGraphicSettings object using the injected IIdentityService.
        /// </summary>
        public static OverrideGraphicSettings ToOverrideGraphicSettings(ViewFilterOverrideModel model, Document document, IIdentityService identityService)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (document == null) throw new ArgumentNullException(nameof(document));

            return BuildOverrideGraphicSettings(
                document,
                identityService,
                model.IsSurfaceBackgroundPatternVisible,
                model.SurfaceBackgroundPatternColor,
                model.SurfaceBackgroundPatternId,
                model.IsSurfaceForegroundPatternVisible,
                model.SurfaceForegroundPatternColor,
                model.SurfaceForegroundPatternId,
                model.ProjectionLineColor,
                model.ProjectionLinePatternId,
                model.ProjectionLineWeight,
                model.IsCutBackgroundPatternVisible,
                model.CutBackgroundPatternColor,
                model.CutBackgroundPatternId,
                model.IsCutForegroundPatternVisible,
                model.CutForegroundPatternColor,
                model.CutForegroundPatternId,
                model.CutLineColor,
                model.CutLinePatternId,
                model.CutLineWeight,
                model.Transparency,
                model.Halftone,
                model.DetailLevel);
        }

        private static OverrideGraphicSettings BuildOverrideGraphicSettings(
            Document document,
            IIdentityService identityService,
            bool isSurfaceBgVisible,
            ColorModel? surfaceBgColor,
            ElementIdModel? surfaceBgPatternId,
            bool isSurfaceFgVisible,
            ColorModel? surfaceFgColor,
            ElementIdModel? surfaceFgPatternId,
            ColorModel? projLineColor,
            ElementIdModel? projLinePatternId,
            int projLineWeight,
            bool isCutBgVisible,
            ColorModel? cutBgColor,
            ElementIdModel? cutBgPatternId,
            bool isCutFgVisible,
            ColorModel? cutFgColor,
            ElementIdModel? cutFgPatternId,
            ColorModel? cutLineColor,
            ElementIdModel? cutLinePatternId,
            int cutLineWeight,
            int transparency,
            bool halftone,
            EnumModel? detailLevel)
        {
            OverrideGraphicSettings ogs = new OverrideGraphicSettings();

            ogs.SetSurfaceBackgroundPatternVisible(isSurfaceBgVisible);
            if (surfaceBgColor != null)
            {
                ogs.SetSurfaceBackgroundPatternColor(surfaceBgColor.ToColor());
            }
            ogs.SetSurfaceBackgroundPatternId(ResolveFillPatternId(surfaceBgPatternId, document, identityService));

            ogs.SetSurfaceForegroundPatternVisible(isSurfaceFgVisible);
            if (surfaceFgColor != null)
            {
                ogs.SetSurfaceForegroundPatternColor(surfaceFgColor.ToColor());
            }
            ogs.SetSurfaceForegroundPatternId(ResolveFillPatternId(surfaceFgPatternId, document, identityService));

            if (projLineColor != null)
            {
                ogs.SetProjectionLineColor(projLineColor.ToColor());
            }
            ogs.SetProjectionLinePatternId(ResolveLinePatternId(projLinePatternId, document, identityService));
            ogs.SetProjectionLineWeight(projLineWeight);

            ogs.SetCutBackgroundPatternVisible(isCutBgVisible);
            if (cutBgColor != null)
            {
                ogs.SetCutBackgroundPatternColor(cutBgColor.ToColor());
            }
            ogs.SetCutBackgroundPatternId(ResolveFillPatternId(cutBgPatternId, document, identityService));

            ogs.SetCutForegroundPatternVisible(isCutFgVisible);
            if (cutFgColor != null)
            {
                ogs.SetCutForegroundPatternColor(cutFgColor.ToColor());
            }
            ogs.SetCutForegroundPatternId(ResolveFillPatternId(cutFgPatternId, document, identityService));

            if (cutLineColor != null)
            {
                ogs.SetCutLineColor(cutLineColor.ToColor());
            }
            ogs.SetCutLinePatternId(ResolveLinePatternId(cutLinePatternId, document, identityService));
            ogs.SetCutLineWeight(cutLineWeight);

            ogs.SetSurfaceTransparency(transparency);
            ogs.SetHalftone(halftone);
            if (detailLevel != null)
            {
                ogs.SetDetailLevel((ViewDetailLevel)detailLevel.ToEnum());
            }

            return ogs;
        }

        /// <summary>
        /// Legacy overload using default RevitIdentityService.
        /// </summary>
        public static OverrideGraphicSettings ToOverrideGraphicSettings(ViewFilterOverrideModel model, Document document)
        {
            return ToOverrideGraphicSettings(model, document, new RevitIdentityService());
        }

        private static bool IsUnsetPatternReference(ElementIdModel? patternModel)
        {
            return patternModel == null ||
                   patternModel.Id == -1 ||
                   (patternModel.Id == 0 &&
                    string.IsNullOrWhiteSpace(patternModel.Name) &&
                    string.IsNullOrWhiteSpace(patternModel.UniqueId));
        }

        /// <summary>
        /// Resolves a FillPatternElement ID from an ElementIdModel using the injected IIdentityService.
        /// </summary>
        public static ElementId ResolveFillPatternId(ElementIdModel? patternModel, Document? document, IIdentityService identityService)
        {
            if (IsUnsetPatternReference(patternModel)) return ElementId.InvalidElementId;
            if (document != null)
            {
                var elem = identityService.ResolveElement(patternModel!, document);
                if (elem is FillPatternElement fpe)
                {
                    return fpe.Id;
                }
            }

            SerializationResultModel.LogWarning($"Unresolved FillPatternElement '{patternModel!.Name}' (Id={patternModel.Id}); leaving pattern un-overridden.");
            return ElementId.InvalidElementId;
        }

        /// <summary>
        /// Legacy overload.
        /// </summary>
        public static ElementId ResolveFillPatternId(ElementIdModel? patternModel, Document? document)
        {
            return ResolveFillPatternId(patternModel, document, new RevitIdentityService());
        }

        /// <summary>
        /// Resolves a LinePatternElement ID from an ElementIdModel using the injected IIdentityService, supporting built-in Solid pattern.
        /// </summary>
        public static ElementId ResolveLinePatternId(ElementIdModel? patternModel, Document? document, IIdentityService identityService)
        {
            if (IsUnsetPatternReference(patternModel)) return ElementId.InvalidElementId;
            long solidIdVal;
#if REVIT2023
            solidIdVal = LinePatternElement.GetSolidPatternId().IntegerValue;
#else
            solidIdVal = LinePatternElement.GetSolidPatternId().Value;
#endif
            if (patternModel!.Id == solidIdVal || string.Equals(patternModel.Name, "Solid", StringComparison.OrdinalIgnoreCase))
            {
                return LinePatternElement.GetSolidPatternId();
            }
            if (document != null)
            {
                var elem = identityService.ResolveElement(patternModel, document);
                if (elem is LinePatternElement lpe)
                {
                    return lpe.Id;
                }
            }

            SerializationResultModel.LogWarning($"Unresolved LinePatternElement '{patternModel.Name}' (Id={patternModel.Id}); leaving pattern un-overridden.");
            return ElementId.InvalidElementId;
        }

        /// <summary>
        /// Legacy overload.
        /// </summary>
        public static ElementId ResolveLinePatternId(ElementIdModel? patternModel, Document? document)
        {
            return ResolveLinePatternId(patternModel, document, new RevitIdentityService());
        }
    }
}
