using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Synthetic.Features.Worksets.Models;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.Worksets.Utilities
{
    /// <summary>
    /// Transaction-agnostic workset element capture and assignment utilities.
    /// </summary>
    public static class WorksetElementUtility
    {
        /// <summary>
        /// Captures all elements currently assigned to <paramref name="workset"/> into a headless <see cref="ElementsOnWorkset"/> snapshot.
        /// </summary>
        /// <param name="workset">The source Revit workset.</param>
        /// <param name="document">The Revit document.</param>
        /// <returns>A populated <see cref="ElementsOnWorkset"/> snapshot.</returns>
        public static ElementsOnWorkset CaptureElementsOnWorkset(Workset workset, Document document)
        {
            if (workset == null) throw new ArgumentNullException(nameof(workset));
            if (document == null) throw new ArgumentNullException(nameof(document));

            IList<Element> elements = WorksetUtil.GetElementsOnWorkset(workset, document);
            var uniqueIds = new List<string>(elements?.Count ?? 0);

            if (elements != null)
            {
                foreach (Element element in elements)
                {
                    if (element != null && !string.IsNullOrEmpty(element.UniqueId))
                    {
                        uniqueIds.Add(element.UniqueId);
                    }
                }
            }

            return new ElementsOnWorkset(workset.Name, workset.UniqueId, uniqueIds);
        }

        /// <summary>
        /// Assigns each element in <paramref name="elements"/> to <paramref name="workset"/> within an active transaction,
        /// isolating per-element failures into <see cref="WorksetElementMoveResult.MovedUniqueIds"/>,
        /// <see cref="WorksetElementMoveResult.AlreadyOnWorksetUniqueIds"/>, and
        /// <see cref="WorksetElementMoveResult.UnmodifiableUniqueIds"/>.
        /// </summary>
        /// <param name="elements">Elements to assign.</param>
        /// <param name="workset">Target Revit workset.</param>
        /// <param name="document">Active Revit document with an open transaction.</param>
        /// <returns>Categorized per-element move results.</returns>
        public static WorksetElementMoveResult SetWorkset(IEnumerable<Element> elements, Workset workset, Document document)
        {
            if (elements == null) throw new ArgumentNullException(nameof(elements));
            if (workset == null) throw new ArgumentNullException(nameof(workset));
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (!document.IsModifiable)
            {
                throw new InvalidOperationException("WorksetElementUtility.SetWorkset requires an active Revit transaction.");
            }

            var result = new WorksetElementMoveResult();
            int targetWorksetId = workset.Id.ToInt();

            foreach (Element element in elements)
            {
                if (element == null)
                {
                    continue;
                }

                string uniqueId = element.UniqueId;
                if (!element.IsModifiable)
                {
                    result.UnmodifiableUniqueIds.Add(uniqueId);
                    continue;
                }

                Parameter? worksetParam = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                if (worksetParam == null)
                {
                    result.UnmodifiableUniqueIds.Add(uniqueId);
                    continue;
                }

                if (worksetParam.AsInteger() == targetWorksetId)
                {
                    result.AlreadyOnWorksetUniqueIds.Add(uniqueId);
                    continue;
                }

                if (worksetParam.IsReadOnly)
                {
                    result.UnmodifiableUniqueIds.Add(uniqueId);
                    continue;
                }

                try
                {
                    bool updated = worksetParam.Set(targetWorksetId);
                    if (updated)
                    {
                        result.MovedUniqueIds.Add(uniqueId);
                    }
                    else
                    {
                        result.UnmodifiableUniqueIds.Add(uniqueId);
                    }
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    result.UnmodifiableUniqueIds.Add(uniqueId);
                }
                catch (InvalidOperationException)
                {
                    result.UnmodifiableUniqueIds.Add(uniqueId);
                }
            }

            return result;
        }
    }
}
