using System;
using Autodesk.Revit.DB;
using RevitView = Autodesk.Revit.DB.View;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Shared view and workset visibility helpers across feature slices.
    /// </summary>
    public static class ViewWorksetUtil
    {
        /// <summary>
        /// Determines whether <paramref name="view"/> is a non-template graphical view type
        /// that supports per-view workset visibility overrides.
        /// </summary>
        public static bool IsGraphicalWorksetView(RevitView? view)
        {
            if (view == null || view.IsTemplate)
            {
                return false;
            }

            switch (view.ViewType)
            {
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.EngineeringPlan:
                case ViewType.AreaPlan:
                case ViewType.Elevation:
                case ViewType.Section:
                case ViewType.Detail:
                case ViewType.ThreeD:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Sets a workset to visible in a specific graphical view when the view is not controlled by a view template
        /// and supports workset visibility overrides.
        /// </summary>
        /// <param name="view">The Revit view.</param>
        /// <param name="workset">The workset to make visible.</param>
        /// <returns><c>true</c> if successful; <c>false</c> if skipped due to an applied view template or unsupported view.</returns>
        public static bool SetWorksetVisibilityInView(RevitView? view, Workset? workset)
        {
            if (view == null || workset == null || !IsGraphicalWorksetView(view))
            {
                return false;
            }

            if (view.ViewTemplateId != ElementId.InvalidElementId)
            {
                return false;
            }

            try
            {
                view.SetWorksetVisibility(workset.Id, WorksetVisibility.Visible);
                return true;
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.InvalidOperationException || ex is InvalidOperationException)
            {
                return false;
            }
        }
    }
}
