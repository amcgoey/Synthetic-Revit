using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.ViewManagement.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using View = Autodesk.Revit.DB.View;

namespace Synthetic.Features.ViewManagement.Commands
{
    /// <summary>
    /// Converts Drafting Views to Legends.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ConvertDraftingToLegend : IExternalCommand
    {
        private const string CollisionTag = "Converted from Drafting";

        /// <summary>
        /// Execute a Revit Command.
        /// </summary>
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;

            List<View> draftingViews = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .OfCategory(BuiltInCategory.OST_Views)
                .OfType<View>()
                .Where(v => v.ViewType == ViewType.DraftingView && !v.IsTemplate)
                .ToList();

            if (draftingViews.Count == 0)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Convert Drafting to Legend",
                    "No Drafting Views were found in the active document.");
                return Result.Cancelled;
            }

            if (FindBaseLegend(doc) == null)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Convert Drafting to Legend",
                    "No duplicable Legend view exists in the document to use as a base Legend.");
                return Result.Failed;
            }

            IList<View> views = SelectViews(draftingViews, uiapp.MainWindowHandle);
            if (views == null || views.Count == 0)
            {
                return Result.Cancelled;
            }

            LegendConversionOutcome outcome;
            ProgressCoordinator.Initialize("Convert Drafting to Legend", "Starting conversion...", views.Count);
            try
            {
                outcome = ExecuteConversion(
                    doc,
                    views.ToList(),
                    () => ProgressCoordinator.IsCancelled(),
                    status => ProgressCoordinator.UpdateStatus(status),
                    name => ProgressCoordinator.UpdateProgress(name));
            }
            catch (Exception ex)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Error",
                    $"An error occurred during conversion:\n{ex.Message}\n\nAll changes have been rolled back.");
                return Result.Failed;
            }
            finally
            {
                ProgressCoordinator.Close();
            }

            if (outcome.Status == LegendConversionStatus.Cancelled)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Cancelled",
                    "The conversion process was cancelled. All modifications have been rolled back.");
                return Result.Cancelled;
            }

            if (outcome.Status != LegendConversionStatus.Succeeded)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Convert Drafting to Legend",
                    outcome.ErrorMessage ?? "Conversion could not be completed.");
                return Result.Failed;
            }

            string successMsg = $"Successfully converted {outcome.ConvertedCount} Drafting Views to Legends.";
            if (outcome.FailureReport.WarningTripped)
            {
                successMsg += "\n\nNote: Dimension/Constraint deletion warnings were encountered and suppressed when grouping reference planes.";
            }

            if (outcome.ViewportSwapWarnings.Count > 0)
            {
                successMsg += "\n\nViewport replacement warnings:\n" + string.Join("\n", outcome.ViewportSwapWarnings);
            }

            Autodesk.Revit.UI.TaskDialog.Show("Success", successMsg);
            return Result.Succeeded;
        }

        internal LegendConversionOutcome ExecuteConversion(
            Document doc,
            IReadOnlyList<View> views,
            Func<bool>? isCancelled = null,
            Action<string>? onStatus = null,
            Action<string>? onProgress = null)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            if (views == null || views.Count == 0)
            {
                return new LegendConversionOutcome(
                    LegendConversionStatus.NoSourceViewsSelected,
                    errorMessage: "No Drafting Views were selected.");
            }

            View? baseLegend = FindBaseLegend(doc);
            if (baseLegend == null)
            {
                return new LegendConversionOutcome(
                    LegendConversionStatus.MissingBaseLegend,
                    errorMessage: "No duplicable Legend view found in the document.");
            }

            IEnumerable<string> existingLegendNames = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .OfCategory(BuiltInCategory.OST_Views)
                .OfType<View>()
                .Where(v => v.ViewType == ViewType.Legend)
                .Select(v => v.Name);
            var nameResolver = new ViewConversionNameResolver(existingLegendNames);

            var sharedReport = new FailureProcessingReport();
            var createdViewIds = new List<ElementId>();
            var viewportSwapWarnings = new List<string>();

            bool committed = doc.ExecuteCommittedBatchGroup("Convert Drafting Views to Legends", () =>
            {
                foreach (View view in views)
                {
                    if (isCancelled?.Invoke() == true)
                    {
                        return false;
                    }

                    onStatus?.Invoke($"[{view.Name}] Grouping loose reference planes...");
                    doc.ExecuteTransaction(
                        "Group Reference Planes",
                        FailurePipelines.SuppressConstraints(sharedReport),
                        () => LegendsUtil.GroupUngroupedReferencePlanes(doc, view));

                    if (isCancelled?.Invoke() == true)
                    {
                        return false;
                    }

                    onStatus?.Invoke($"[{view.Name}] Generating temporary swap groups...");
                    DraftingGroupSwapState? swapState = null;
                    doc.ExecuteTransaction(
                        "Pre-Swap Groups",
                        FailurePipelines.ObserveOnly(sharedReport),
                        () => swapState = LegendsUtil.PreSwapDraftingGroups(doc, view));

                    if (isCancelled?.Invoke() == true)
                    {
                        return false;
                    }

                    onStatus?.Invoke($"[{view.Name}] Copying elements to Legend view...");
                    string targetName = nameResolver.ResolveUniqueName(view.Name, CollisionTag);
                    LegendCopyResult? copyResult = null;
                    doc.ExecuteTransaction(
                        "Copy Elements to Legend",
                        FailurePipelines.ObserveOnly(sharedReport),
                        () => copyResult = LegendsUtil.CopyDraftingElementsToNewLegend(doc, view, baseLegend, targetName));

                    if (isCancelled?.Invoke() == true)
                    {
                        return false;
                    }

                    onStatus?.Invoke($"[{view.Name}] Reverting group types and cleaning up...");
                    doc.ExecuteTransaction(
                        "Restore Group Types and Cleanup",
                        FailurePipelines.ObserveOnly(sharedReport),
                        () => LegendsUtil.RestoreSwappedGroupsAndCleanup(doc, swapState!, copyResult!.CopiedElementIds));

                    if (isCancelled?.Invoke() == true)
                    {
                        return false;
                    }

                    onStatus?.Invoke($"[{view.Name}] Swapping view on sheet...");
                    try
                    {
                        doc.ExecuteTransaction(
                            "Replace Viewport on Sheet",
                            FailurePipelines.ObserveOnly(sharedReport),
                            () => LegendsUtil.ReplaceDraftingViewportOnSheet(doc, view, copyResult!.NewLegend));
                    }
                    catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException || ex is InvalidOperationException)
                    {
                        viewportSwapWarnings.Add($"[{view.Name}] {ex.Message}");
                    }

                    createdViewIds.Add(copyResult!.NewLegend.Id);
                    onProgress?.Invoke(view.Name);
                }

                return true;
            });

            if (!committed)
            {
                return new LegendConversionOutcome(
                    LegendConversionStatus.Cancelled,
                    failureReport: sharedReport);
            }

            return new LegendConversionOutcome(
                LegendConversionStatus.Succeeded,
                createdViewIds,
                viewportSwapWarnings,
                sharedReport);
        }

        private static View? FindBaseLegend(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .OfCategory(BuiltInCategory.OST_Views)
                .OfType<View>()
                .FirstOrDefault(v =>
                    v.ViewType == ViewType.Legend &&
                    !v.IsTemplate &&
                    v.CanViewBeDuplicated(ViewDuplicateOption.Duplicate));
        }

        /// <summary>
        /// Displays a checkbox selection dialog allowing the user to choose views for batch conversion.
        /// </summary>
        internal IList<View> SelectViews(IList<View> views, IntPtr mainWindowHandle)
        {
            List<string> itemList = new List<string>();
            List<View> selectedViews = new List<View>();

            ListByCheckboxViewModel viewModel = new ListByCheckboxViewModel();
            viewModel.Title = "Select Drafting Views";
            viewModel.Instruction = "The selected Drafting Views will be converted to Legends";
            viewModel.IsSingleSelection = false;

            foreach (View view in views)
            {
                itemList.Add(view.Name);
            }
            viewModel.SetItems(itemList, false);

            ListByCheckboxView viewWindow = new ListByCheckboxView(mainWindowHandle) { DataContext = viewModel };

            bool? dialogResult = viewWindow.ShowDialog();

            if (dialogResult == true)
            {
                List<string> selectedList = viewModel.CheckedItems;
                foreach (string selectedItem in selectedList)
                {
                    View v = views.First(s => s.Name == selectedItem);
                    selectedViews.Add(v);
                }
            }
            return selectedViews;
        }
    }
}
