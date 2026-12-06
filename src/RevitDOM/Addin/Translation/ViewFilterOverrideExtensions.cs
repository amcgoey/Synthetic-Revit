using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;

namespace Synthetic.RevitDOM.Translation
{
    public static class ViewFilterOverrideExtensions
    {
        public static ViewFilterOverrideModel ToModel(this ParameterFilterElement filter, OverrideGraphicSettings ogs, Document doc)
        {
            return ToModel(filter, ogs, doc, new RevitIdentityService(), false);
        }

        public static ViewFilterOverrideModel ToModel(this ParameterFilterElement filter, OverrideGraphicSettings ogs, Document doc, IIdentityService identityService, bool isTemplate = false)
        {
            if (filter == null || ogs == null) return null!;
            var model = new ViewFilterOverrideModel();
            model.FilterId = identityService.ToModel(filter.Id, doc, isTemplate);
            model.IsVisible = true; // default

            model.Halftone = ogs.Halftone;
            model.Transparency = ogs.Transparency;
            model.DetailLevel = new EnumModel(typeof(ViewDetailLevel), ogs.DetailLevel);

            model.ProjectionLineColor = ogs.ProjectionLineColor.ToModel();
            model.ProjectionLinePatternId = identityService.ToModel(ogs.ProjectionLinePatternId, doc, isTemplate);
            model.ProjectionLineWeight = ogs.ProjectionLineWeight;

            model.IsSurfaceBackgroundPatternVisible = ogs.IsSurfaceBackgroundPatternVisible;
            model.SurfaceBackgroundPatternColor = ogs.SurfaceBackgroundPatternColor.ToModel();
            model.SurfaceBackgroundPatternId = identityService.ToModel(ogs.SurfaceBackgroundPatternId, doc, isTemplate);

            model.IsSurfaceForegroundPatternVisible = ogs.IsSurfaceForegroundPatternVisible;
            model.SurfaceForegroundPatternColor = ogs.SurfaceForegroundPatternColor.ToModel();
            model.SurfaceForegroundPatternId = identityService.ToModel(ogs.SurfaceForegroundPatternId, doc, isTemplate);

            model.IsCutBackgroundPatternVisible = ogs.IsCutBackgroundPatternVisible;
            model.CutBackgroundPatternColor = ogs.CutBackgroundPatternColor.ToModel();
            model.CutBackgroundPatternId = identityService.ToModel(ogs.CutBackgroundPatternId, doc, isTemplate);

            model.IsCutForegroundPatternVisible = ogs.IsCutForegroundPatternVisible;
            model.CutForegroundPatternColor = ogs.CutForegroundPatternColor.ToModel();
            model.CutForegroundPatternId = identityService.ToModel(ogs.CutForegroundPatternId, doc, isTemplate);

            model.CutLineColor = ogs.CutLineColor.ToModel();
            model.CutLinePatternId = identityService.ToModel(ogs.CutLinePatternId, doc, isTemplate);
            model.CutLineWeight = ogs.CutLineWeight;

            return model;
        }
    }
}
