using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using View = Autodesk.Revit.DB.View;

namespace Synthetic.Features.ViewManagement.Utilities
{
    /// <summary>
    /// Tracks temporary group types and drafting-view group instances created during
    /// pre-swap so they can be restored and cleaned up after copying to a Legend.
    /// </summary>
    public sealed class DraftingGroupSwapState
    {
        public DraftingGroupSwapState(
            IReadOnlyDictionary<ElementId, ElementId> tempToOriginalTypeMap,
            IReadOnlyList<ElementId> groupsToRestoreInDrafting)
        {
            TempToOriginalTypeMap = tempToOriginalTypeMap ?? throw new ArgumentNullException(nameof(tempToOriginalTypeMap));
            GroupsToRestoreInDrafting = groupsToRestoreInDrafting ?? throw new ArgumentNullException(nameof(groupsToRestoreInDrafting));
        }

        public IReadOnlyDictionary<ElementId, ElementId> TempToOriginalTypeMap { get; }

        public IReadOnlyList<ElementId> GroupsToRestoreInDrafting { get; }
    }

    /// <summary>
    /// Result of duplicating a base Legend and copying elements from a Drafting View.
    /// </summary>
    public sealed class LegendCopyResult
    {
        public LegendCopyResult(View newLegend, IReadOnlyList<ElementId> copiedElementIds)
        {
            NewLegend = newLegend ?? throw new ArgumentNullException(nameof(newLegend));
            CopiedElementIds = copiedElementIds ?? throw new ArgumentNullException(nameof(copiedElementIds));
        }

        public View NewLegend { get; }

        public IReadOnlyList<ElementId> CopiedElementIds { get; }
    }

    /// <summary>
    /// Transaction-agnostic utility functions for converting between Drafting Views and Legends.
    /// </summary>
    public class LegendsUtil
    {
        private static void EnsureModifiable(Document doc, string operationName)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (!doc.IsModifiable)
            {
                throw new InvalidOperationException($"{operationName} requires an active modifiable Revit transaction.");
            }
        }

        /// <summary>
        /// Groups any ungrouped <see cref="ReferencePlane"/> elements in <paramref name="drafting"/>
        /// so they can be copied into a Legend view.
        /// </summary>
        public static Group? GroupUngroupedReferencePlanes(Document doc, View drafting)
        {
            EnsureModifiable(doc, nameof(GroupUngroupedReferencePlanes));
            if (drafting == null) throw new ArgumentNullException(nameof(drafting));
            if (drafting.ViewType != ViewType.DraftingView)
            {
                throw new ArgumentException("Source view must be a Drafting View.", nameof(drafting));
            }

            List<ElementId> ungroupedPlaneIds = new FilteredElementCollector(doc, drafting.Id)
                .OfClass(typeof(ReferencePlane))
                .Cast<ReferencePlane>()
                .Where(rp => rp.GroupId == ElementId.InvalidElementId)
                .Select(rp => rp.Id)
                .ToList();

            if (ungroupedPlaneIds.Count == 0)
            {
                return null;
            }

            Group planesGroup = doc.Create.NewGroup(ungroupedPlaneIds);
            planesGroup.GroupType.Name = "RefPlanes_" + drafting.Name + "_" + Guid.NewGuid().ToString().Substring(0, 8);
            return planesGroup;
        }

        /// <summary>
        /// Temporarily swaps detail <see cref="Group"/> instances in <paramref name="drafting"/>
        /// to unique temporary <see cref="GroupType"/>s so they can be copied cleanly to a Legend.
        /// </summary>
        public static DraftingGroupSwapState PreSwapDraftingGroups(Document doc, View drafting)
        {
            EnsureModifiable(doc, nameof(PreSwapDraftingGroups));
            if (drafting == null) throw new ArgumentNullException(nameof(drafting));
            if (drafting.ViewType != ViewType.DraftingView)
            {
                throw new ArgumentException("Source view must be a Drafting View.", nameof(drafting));
            }

            var tempToOriginalTypeMap = new Dictionary<ElementId, ElementId>();
            var groupsToRestoreInDrafting = new List<ElementId>();

            List<Group> draftingGroups = new FilteredElementCollector(doc, drafting.Id)
                .OfClass(typeof(Group))
                .Cast<Group>()
                .Where(g => g.GroupId == ElementId.InvalidElementId)
                .ToList();

            List<GroupType> distinctGroupTypes = draftingGroups
                .Select(g => g.GroupType)
                .GroupBy(gt => gt.Id)
                .Select(g => g.First())
                .ToList();

            foreach (GroupType origType in distinctGroupTypes)
            {
                Line line = Line.CreateBound(XYZ.Zero, new XYZ(0.1, 0, 0));
                DetailCurve detailLine = doc.Create.NewDetailCurve(drafting, line);

                Group tempGroupInstance = doc.Create.NewGroup(new List<ElementId> { detailLine.Id });
                GroupType tempGroupType = tempGroupInstance.GroupType;
                tempGroupType.Name = "TEMP_SWAP_" + Guid.NewGuid().ToString();

                tempToOriginalTypeMap.Add(tempGroupType.Id, origType.Id);

                foreach (Group g in draftingGroups.Where(g => g.GroupType.Id == origType.Id))
                {
                    g.GroupType = tempGroupType;
                    groupsToRestoreInDrafting.Add(g.Id);
                }

                doc.Delete(tempGroupInstance.Id);
            }

            return new DraftingGroupSwapState(tempToOriginalTypeMap, groupsToRestoreInDrafting);
        }

        /// <summary>
        /// Duplicates <paramref name="baseLegend"/>, copies top-level elements (excluding group members)
        /// from <paramref name="drafting"/>, preserves element graphic overrides, and assigns <paramref name="targetLegendName"/>.
        /// </summary>
        public static LegendCopyResult CopyDraftingElementsToNewLegend(
            Document doc,
            View drafting,
            View baseLegend,
            string targetLegendName)
        {
            EnsureModifiable(doc, nameof(CopyDraftingElementsToNewLegend));
            if (drafting == null) throw new ArgumentNullException(nameof(drafting));
            if (baseLegend == null) throw new ArgumentNullException(nameof(baseLegend));
            if (string.IsNullOrWhiteSpace(targetLegendName))
            {
                throw new ArgumentException("Target legend name cannot be null or whitespace.", nameof(targetLegendName));
            }
            if (baseLegend.IsTemplate || baseLegend.ViewType != ViewType.Legend || !baseLegend.CanViewBeDuplicated(ViewDuplicateOption.Duplicate))
            {
                throw new ArgumentException("Base legend must be a non-template duplicable Legend view.", nameof(baseLegend));
            }

            View newLegend = (View)doc.GetElement(baseLegend.Duplicate(ViewDuplicateOption.Duplicate));
            newLegend.Scale = drafting.Scale;

            IReadOnlyList<ElementId> copiedElementIds = CopyTopLevelElementsWithOverrides(doc, drafting, newLegend);

            newLegend.Name = targetLegendName;
            return new LegendCopyResult(newLegend, copiedElementIds);
        }

        /// <summary>
        /// Restores original <see cref="GroupType"/>s on both the newly copied Legend groups and
        /// the source Drafting View groups, then deletes all temporary swap <see cref="GroupType"/>s.
        /// </summary>
        public static void RestoreSwappedGroupsAndCleanup(
            Document doc,
            DraftingGroupSwapState swapState,
            IReadOnlyList<ElementId> copiedElementIds)
        {
            EnsureModifiable(doc, nameof(RestoreSwappedGroupsAndCleanup));
            if (swapState == null) throw new ArgumentNullException(nameof(swapState));
            if (copiedElementIds == null) throw new ArgumentNullException(nameof(copiedElementIds));

            if (swapState.TempToOriginalTypeMap.Count == 0 && swapState.GroupsToRestoreInDrafting.Count == 0)
            {
                return;
            }

            List<Group> legendGroups = copiedElementIds
                .Select(id => doc.GetElement(id))
                .OfType<Group>()
                .ToList();

            foreach (Group lg in legendGroups)
            {
                if (swapState.TempToOriginalTypeMap.TryGetValue(lg.GroupType.Id, out ElementId? originalTypeId) && originalTypeId != null)
                {
                    lg.GroupType = (GroupType)doc.GetElement(originalTypeId);
                }
            }

            foreach (ElementId dgId in swapState.GroupsToRestoreInDrafting)
            {
                Group? dg = doc.GetElement(dgId) as Group;
                if (dg != null && swapState.TempToOriginalTypeMap.TryGetValue(dg.GroupType.Id, out ElementId? originalTypeId) && originalTypeId != null)
                {
                    dg.GroupType = (GroupType)doc.GetElement(originalTypeId);
                }
            }

            foreach (ElementId tempTypeId in swapState.TempToOriginalTypeMap.Keys)
            {
                doc.Delete(tempTypeId);
            }
        }

        /// <summary>
        /// Replaces a sheet viewport referencing <paramref name="drafting"/> with <paramref name="newLegend"/>.
        /// Throws <see cref="InvalidOperationException"/> if the Legend cannot be placed on the sheet or creation returns null.
        /// </summary>
        public static void ReplaceDraftingViewportOnSheet(Document doc, View drafting, View newLegend)
        {
            EnsureModifiable(doc, nameof(ReplaceDraftingViewportOnSheet));
            if (drafting == null) throw new ArgumentNullException(nameof(drafting));
            if (newLegend == null) throw new ArgumentNullException(nameof(newLegend));

            Viewport? oldViewport = new FilteredElementCollector(doc)
                .OfClass(typeof(Viewport))
                .Cast<Viewport>()
                .FirstOrDefault(vp => vp.ViewId == drafting.Id);

            if (oldViewport == null)
            {
                return;
            }

            ElementId sheetId = oldViewport.SheetId;
            XYZ boxCenter = oldViewport.GetBoxCenter();
            ElementId typeId = oldViewport.GetTypeId();

            if (!Viewport.CanAddViewToSheet(doc, sheetId, newLegend.Id))
            {
                throw new InvalidOperationException($"Legend '{newLegend.Name}' cannot be placed on sheet '{sheetId}'.");
            }

            doc.Delete(oldViewport.Id);

            Viewport? newViewport = Viewport.Create(doc, sheetId, newLegend.Id, boxCenter);
            if (newViewport == null)
            {
                throw new InvalidOperationException($"Viewport.Create returned null for Legend '{newLegend.Name}'.");
            }

            if (typeId != ElementId.InvalidElementId)
            {
                newViewport.ChangeTypeId(typeId);
            }
        }

        /// <summary>
        /// Creates a new Drafting View from <paramref name="legend"/>, copying top-level elements
        /// (excluding group members and <see cref="BuiltInCategory.OST_LegendComponents"/>),
        /// preserving element graphic overrides, and assigning <paramref name="targetDraftingName"/> and scale.
        /// </summary>
        public static View ConvertLegendToDraftingView(
            Document doc,
            View legend,
            ViewFamilyType draftingViewFamilyType,
            string targetDraftingName)
        {
            EnsureModifiable(doc, nameof(ConvertLegendToDraftingView));
            if (legend == null) throw new ArgumentNullException(nameof(legend));
            if (legend.ViewType != ViewType.Legend || legend.IsTemplate)
            {
                throw new ArgumentException("Source view must be a non-template Legend view.", nameof(legend));
            }
            if (draftingViewFamilyType == null) throw new ArgumentNullException(nameof(draftingViewFamilyType));
            if (draftingViewFamilyType.ViewFamily != ViewFamily.Drafting)
            {
                throw new ArgumentException("ViewFamilyType must be a Drafting ViewFamilyType.", nameof(draftingViewFamilyType));
            }
            if (string.IsNullOrWhiteSpace(targetDraftingName))
            {
                throw new ArgumentException("Target drafting view name cannot be null or whitespace.", nameof(targetDraftingName));
            }

            ElementId legendComponentCategoryId = BuiltInCategory.OST_LegendComponents.ToElementId();

            ViewDrafting newDrafting = ViewDrafting.Create(doc, draftingViewFamilyType.Id);
            newDrafting.Scale = legend.Scale;

            CopyTopLevelElementsWithOverrides(doc, legend, newDrafting, legendComponentCategoryId);

            newDrafting.Name = targetDraftingName;
            return newDrafting;
        }

        private static IReadOnlyList<ElementId> CopyTopLevelElementsWithOverrides(
            Document doc,
            View sourceView,
            View destinationView,
            ElementId? excludedCategoryId = null)
        {
            List<ElementId> elementsToCopy = new FilteredElementCollector(doc, sourceView.Id)
                .ToElements()
                .Where(element =>
                    element != null &&
                    element.Category != null &&
                    element.Id != sourceView.Id &&
                    !(element is View) &&
                    element.GroupId == ElementId.InvalidElementId &&
                    (excludedCategoryId == null || !element.Category.Id.Equals(excludedCategoryId)))
                .Select(element => element.Id)
                .ToList();

            if (elementsToCopy.Count == 0)
            {
                return Array.Empty<ElementId>();
            }

            CopyPasteOptions copyPasteOptions = new CopyPasteOptions();
            copyPasteOptions.SetDuplicateTypeNamesHandler(new CopyUseDestination());

            IReadOnlyList<ElementId> copiedElementIds = ElementTransformUtils.CopyElements(
                    sourceView,
                    elementsToCopy,
                    destinationView,
                    null,
                    copyPasteOptions)
                .ToList();

            if (copiedElementIds.Count == elementsToCopy.Count)
            {
                for (int i = 0; i < elementsToCopy.Count; i++)
                {
                    destinationView.SetElementOverrides(
                        copiedElementIds[i],
                        sourceView.GetElementOverrides(elementsToCopy[i]));
                }
            }

            return copiedElementIds;
        }

        /// <summary>
        /// Displays a checkbox selection dialog allowing the user to choose views for batch conversion.
        /// </summary>
        public static IList<View> SelectViews(
            IList<View> views,
            string title,
            string instruction,
            IntPtr mainWindowHandle)
        {
            if (views == null) throw new ArgumentNullException(nameof(views));

            List<View> selectedViews = new List<View>();
            ListByCheckboxViewModel viewModel = new ListByCheckboxViewModel
            {
                Title = title,
                Instruction = instruction,
                IsSingleSelection = false,
            };

            viewModel.SetItems(views.Select(view => view.Name).ToList(), false);

            ListByCheckboxView viewWindow = new ListByCheckboxView(mainWindowHandle) { DataContext = viewModel };
            if (viewWindow.ShowDialog() == true)
            {
                foreach (string selectedItem in viewModel.CheckedItems)
                {
                    View? view = views.FirstOrDefault(v => v.Name == selectedItem);
                    if (view != null)
                    {
                        selectedViews.Add(view);
                    }
                }
            }

            return selectedViews;
        }
    }

    /// <summary>
    /// Overrides IDuplicateTypeNamsHandler for use in converting Drafting Views to Legends.
    /// </summary>
    public class CopyUseDestination : IDuplicateTypeNamesHandler
    {
        DuplicateTypeAction IDuplicateTypeNamesHandler.OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
        {
            return DuplicateTypeAction.UseDestinationTypes;
        }
    }
}

