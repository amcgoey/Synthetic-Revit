using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Autodesk.Revit.DB;
using View = Autodesk.Revit.DB.View;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;


namespace Synthetic.RevitDOM.Translation
{
    public static class CategoryGraphicOverrideTranslator
    {
        public static CategoryGraphicOverridesModel? ToModel(this Category category, View view)
        {
            return ToModel(category, view, new RevitIdentityService(), false);
        }

        public static CategoryGraphicOverridesModel? ToModel(this Category category, View view, IIdentityService identityService, bool isTemplate = false)
        {
            if (category == null || view == null) return null;
            Document document = view.Document;
            var model = new CategoryGraphicOverridesModel();
            model.Category = category.ToCategoryIdModel(document, isTemplate);
            model.IsHidden = view.GetCategoryHidden(category.Id);

            if (category.Parent != null)
            {
                model.ParentCategory = category.Parent.ToCategoryIdModel(document, isTemplate);
            }

            OverrideGraphicSettings overrideSettings = view.GetCategoryOverrides(category.Id);
            OverrideGraphicSettingsModel? serialOverride = ToModel(overrideSettings, category, document, identityService, isTemplate);

            if (serialOverride != null && serialOverride.IsModified)
            {
                model.GraphicOverride = serialOverride;
            }

            return model;
        }

        public static OverrideGraphicSettingsModel? ToModel(this OverrideGraphicSettings ogs, Category category, Document document)
        {
            return ToModel(ogs, category, document, new RevitIdentityService(), false);
        }

        public static OverrideGraphicSettingsModel? ToModel(this OverrideGraphicSettings ogs, Category category, Document document, IIdentityService identityService, bool isTemplate = false)
        {
            if (ogs == null) return null;
            var model = new OverrideGraphicSettingsModel();
            model.IsModified = IsModified(ogs);
            if (model.IsModified)
            {
                PopulateProperties(model, ogs, document, identityService, isTemplate);
            }
            return model;
        }

        public static OverrideGraphicSettingsModel? ToModel(this OverrideGraphicSettings ogs, Document document)
        {
            return ToModel(ogs, document, new RevitIdentityService(), false);
        }

        public static OverrideGraphicSettingsModel? ToModel(this OverrideGraphicSettings ogs, Document document, IIdentityService identityService, bool isTemplate = false)
        {
            if (ogs == null) return null;
            var model = new OverrideGraphicSettingsModel();
            PopulateProperties(model, ogs, document, identityService, isTemplate);
            model.IsModified = IsModified(ogs);
            return model;
        }

        private static void PopulateProperties(OverrideGraphicSettingsModel model, OverrideGraphicSettings ogs, Document document, IIdentityService identityService, bool isTemplate)
        {
            model.IsSurfaceBackgroundPatternVisible = ogs.IsSurfaceBackgroundPatternVisible;
            model.SurfaceBackgroundPatternColor = ogs.SurfaceBackgroundPatternColor.ToModel();
            model.SurfaceBackgroundPatternId = identityService.ToModel(ogs.SurfaceBackgroundPatternId, document, isTemplate);

            model.IsSurfaceForegroundPatternVisible = ogs.IsSurfaceForegroundPatternVisible;
            model.SurfaceForegroundPatternColor = ogs.SurfaceForegroundPatternColor.ToModel();
            model.SurfaceForegroundPatternId = identityService.ToModel(ogs.SurfaceForegroundPatternId, document, isTemplate);

            model.ProjectionLineColor = ogs.ProjectionLineColor.ToModel();
            model.ProjectionLinePatternId = identityService.ToModel(ogs.ProjectionLinePatternId, document, isTemplate);
            model.ProjectionLineWeight = ogs.ProjectionLineWeight;

            model.IsCutBackgroundPatternVisible = ogs.IsCutBackgroundPatternVisible;
            model.CutBackgroundPatternColor = ogs.CutBackgroundPatternColor.ToModel();
            model.CutBackgroundPatternId = identityService.ToModel(ogs.CutBackgroundPatternId, document, isTemplate);

            model.IsCutForegroundPatternVisible = ogs.IsCutForegroundPatternVisible;
            model.CutForegroundPatternColor = ogs.CutForegroundPatternColor.ToModel();
            model.CutForegroundPatternId = identityService.ToModel(ogs.CutForegroundPatternId, document, isTemplate);

            model.CutLineColor = ogs.CutLineColor.ToModel();
            model.CutLinePatternId = identityService.ToModel(ogs.CutLinePatternId, document, isTemplate);
            model.CutLineWeight = ogs.CutLineWeight;

            model.Transparency = ogs.Transparency;
            model.Halftone = ogs.Halftone;
            model.DetailLevel = new EnumModel(typeof(ViewDetailLevel), ogs.DetailLevel);
        }

        internal static bool IsModified(OverrideGraphicSettings ogs)
        {
            bool isMod = false;
            if (!ogs.IsSurfaceBackgroundPatternVisible) isMod = true;
            if (ogs.SurfaceBackgroundPatternColor.IsValid) isMod = true;
#if REVIT2023
            if (ogs.SurfaceBackgroundPatternId.IntegerValue != -1) isMod = true;
#else
            if (ogs.SurfaceBackgroundPatternId.Value != -1) isMod = true;
#endif

            if (!ogs.IsSurfaceForegroundPatternVisible) isMod = true;
            if (ogs.SurfaceForegroundPatternColor.IsValid) isMod = true;
#if REVIT2023
            if (ogs.SurfaceForegroundPatternId.IntegerValue != -1) isMod = true;
#else
            if (ogs.SurfaceForegroundPatternId.Value != -1) isMod = true;
#endif

            if (ogs.ProjectionLineColor.IsValid) isMod = true;
#if REVIT2023
            if (ogs.ProjectionLinePatternId.IntegerValue != -1) isMod = true;
#else
            if (ogs.ProjectionLinePatternId.Value != -1) isMod = true;
#endif
            if (ogs.ProjectionLineWeight != -1) isMod = true;

            if (!ogs.IsCutBackgroundPatternVisible) isMod = true;
            if (ogs.CutBackgroundPatternColor.IsValid) isMod = true;
#if REVIT2023
            if (ogs.CutBackgroundPatternId.IntegerValue != -1) isMod = true;
#else
            if (ogs.CutBackgroundPatternId.Value != -1) isMod = true;
#endif

            if (!ogs.IsCutForegroundPatternVisible) isMod = true;
            if (ogs.CutForegroundPatternColor.IsValid) isMod = true;
#if REVIT2023
            if (ogs.CutForegroundPatternId.IntegerValue != -1) isMod = true;
#else
            if (ogs.CutForegroundPatternId.Value != -1) isMod = true;
#endif

            if (ogs.CutLineColor.IsValid) isMod = true;
#if REVIT2023
            if (ogs.CutLinePatternId.IntegerValue != -1) isMod = true;
#else
            if (ogs.CutLinePatternId.Value != -1) isMod = true;
#endif
            if (ogs.CutLineWeight != -1) isMod = true;

            if (ogs.Transparency != 0) isMod = true;
            if (ogs.Halftone) isMod = true;
            if (ogs.DetailLevel != ViewDetailLevel.Undefined) isMod = true;

            return isMod;
        }

        public static List<CategoryGraphicOverridesModel> GetCategoryGraphicOverrides(View view)
        {
            return GetCategoryGraphicOverrides(view, new RevitIdentityService(), false);
        }

        public static List<CategoryGraphicOverridesModel> GetCategoryGraphicOverrides(View view, IIdentityService identityService, bool isTemplate = false)
        {
            List<CategoryGraphicOverridesModel> overrides = new List<CategoryGraphicOverridesModel>();
            Document document = view.Document;
            Categories categories = document.Settings.Categories;

            foreach (Category category in categories)
            {
                if (!category.IsVisibleInUI) continue;

                CategoryGraphicOverridesModel? catOverride = category.ToModel(view, identityService, isTemplate);
                if (catOverride != null && catOverride.IsModified())
                {
                    overrides.Add(catOverride);
                }

                CategoryNameMap subcategories = category.SubCategories;
                foreach (Category subCategory in subcategories)
                {
                    CategoryGraphicOverridesModel? subCatOverride = subCategory.ToModel(view, identityService, isTemplate);
                    if (subCatOverride != null && subCatOverride.IsModified())
                    {
                        overrides.Add(subCatOverride);
                    }
                }
            }

            return overrides
                .OrderBy(o => o.ParentCategory?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(o => o.Category?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(o => o.Category?.Id ?? 0)
                .ToList();
        }
    
        public static void ApplyOverridesToView(this CategoryGraphicOverridesModel serialOverride, View view, IIdentityService identityService)
        {
            GraphicOverrideUtility.ModifyOverrideGraphicSettings(serialOverride, view, identityService);
        }

        public static void ApplyOverridesToView(this CategoryGraphicOverridesModel serialOverride, View view)
        {
            GraphicOverrideUtility.ModifyOverrideGraphicSettings(serialOverride, view);
        }
}
}