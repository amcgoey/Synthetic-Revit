using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.Platform.Revit;
using RevitDB = Autodesk.Revit.DB;
using RevitDoc = Autodesk.Revit.DB.Document;
using RevitElem = Autodesk.Revit.DB.Element;

namespace Synthetic.Features.Worksets.Utilities
{
    /// <summary>
    /// Transaction-agnostic utility methods for querying and modifying Revit Scope Box elements.
    /// </summary>
    public static class ScopeBoxUtil
    {
        /// <summary>
        /// Retrieves all Scope Boxes from the document.
        /// </summary>
        /// <param name="doc">Revit Document</param>
        /// <returns>List of Scope Box elements</returns>
        public static IList<RevitElem> GetAllScopeBoxes(RevitDoc doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            RevitDB.FilteredElementCollector collector = new RevitDB.FilteredElementCollector(doc);
            return collector.OfCategory(RevitDB.BuiltInCategory.OST_VolumeOfInterest).ToElements();
        }

        /// <summary>
        /// Moves a list of Scope Boxes to a specific workset within an active Revit transaction.
        /// </summary>
        /// <param name="doc">Revit Document (must have an active writable transaction).</param>
        /// <param name="scopeBoxes">List of Scope Boxes.</param>
        /// <param name="workset">Destination Workset.</param>
        /// <returns>Counts of moved, already-assigned, and skipped read-only scope boxes.</returns>
        public static (int MovedCount, int AlreadyOnWorksetCount, int SkippedReadOnlyCount) MoveToWorkset(
            RevitDoc doc,
            IList<RevitElem> scopeBoxes,
            RevitDB.Workset workset)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (scopeBoxes == null) throw new ArgumentNullException(nameof(scopeBoxes));
            if (workset == null) throw new ArgumentNullException(nameof(workset));
            if (!doc.IsModifiable)
            {
                throw new InvalidOperationException("ScopeBoxUtil.MoveToWorkset must be called inside an active Revit transaction.");
            }

            int movedCount = 0;
            int alreadyOnWorksetCount = 0;
            int skippedReadOnlyCount = 0;
            int targetWorksetId = workset.Id.IntegerValue;

            foreach (RevitElem elem in scopeBoxes)
            {
                if (elem == null)
                {
                    skippedReadOnlyCount++;
                    continue;
                }

                RevitDB.Parameter? worksetParam = elem.get_Parameter(RevitDB.BuiltInParameter.ELEM_PARTITION_PARAM);
                if (worksetParam != null && worksetParam.AsInteger() == targetWorksetId)
                {
                    alreadyOnWorksetCount++;
                    continue;
                }

                if (worksetParam == null || worksetParam.IsReadOnly)
                {
                    skippedReadOnlyCount++;
                    continue;
                }

                worksetParam.Set(targetWorksetId);
                movedCount++;
            }

            return (movedCount, alreadyOnWorksetCount, skippedReadOnlyCount);
        }

        /// <summary>
        /// Finds all non-template graphical workset-capable views with "Scope Boxes" in their name.
        /// </summary>
        /// <param name="doc">Revit Document</param>
        /// <returns>List of eligible views</returns>
        public static IList<RevitDB.View> GetScopeBoxViews(RevitDoc doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            RevitDB.FilteredElementCollector collector = new RevitDB.FilteredElementCollector(doc);
            return collector.OfClass(typeof(RevitDB.View))
                            .Cast<RevitDB.View>()
                            .Where(v => !v.IsTemplate
                                        && ViewWorksetUtil.IsGraphicalWorksetView(v)
                                        && v.Name.IndexOf("Scope Boxes", StringComparison.OrdinalIgnoreCase) >= 0)
                            .ToList();
        }
    }
}
