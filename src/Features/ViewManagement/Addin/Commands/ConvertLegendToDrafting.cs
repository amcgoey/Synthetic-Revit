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
    /// Converts Legend Views to Drafting Views
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ConvertLegendToDrafting : IExternalCommand
    {
        private const string CollisionTag = "Converted from Legend";

        /// <summary>
        /// Execute a Revit Command
        /// </summary>
        /// <param name="commandData">commandData</param>
        /// <param name="message">message</param>
        /// <param name="elements">Currently selected elements</param>
        /// <returns>A Autodesk.Revit.UI.Result</returns>
        public Result Execute(
          ExternalCommandData commandData,
          ref string message,
          ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;

            List<View> legendViews = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .OfCategory(BuiltInCategory.OST_Views)
                .OfType<View>()
                .Where(v => v.ViewType == ViewType.Legend && !v.IsTemplate)
                .ToList();

            if (legendViews.Count == 0)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Convert Legend to Drafting",
                    "No Legend Views were found in the active document.");
                return Result.Cancelled;
            }

            if (FindDraftingViewFamilyType(doc) == null)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Convert Legend to Drafting",
                    "No Drafting ViewFamilyType was found in the active document.");
                return Result.Failed;
            }

            IList<View> views = SelectViews(legendViews, uiapp.MainWindowHandle);
            if (views == null || views.Count == 0)
            {
                return Result.Cancelled;
            }

            LegendConversionOutcome outcome;
            ProgressCoordinator.Initialize("Convert Legend to Drafting", "Starting conversion...", views.Count);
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
                    "Convert Legend to Drafting",
                    outcome.ErrorMessage ?? "Conversion could not be completed.");
                return Result.Failed;
            }

            Autodesk.Revit.UI.TaskDialog.Show(
                "Success",
                $"Successfully converted {outcome.ConvertedCount} Legend Views to Drafting Views.");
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
                    errorMessage: "No Legend Views were selected.");
            }

            ViewFamilyType? draftingViewFamilyType = FindDraftingViewFamilyType(doc);
            if (draftingViewFamilyType == null)
            {
                return new LegendConversionOutcome(
                    LegendConversionStatus.MissingDraftingViewFamilyType,
                    errorMessage: "No Drafting ViewFamilyType found in the document.");
            }

            IEnumerable<string> existingDraftingNames = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .OfCategory(BuiltInCategory.OST_Views)
                .OfType<View>()
                .Where(v => v.ViewType == ViewType.DraftingView)
                .Select(v => v.Name);
            var nameResolver = new ViewConversionNameResolver(existingDraftingNames);

            var sharedReport = new FailureProcessingReport();
            var createdViewIds = new List<ElementId>();

            bool committed = doc.ExecuteCommittedBatchGroup("Convert Legend Views to Drafting", () =>
            {
                foreach (View view in views)
                {
                    if (isCancelled?.Invoke() == true)
                    {
                        return false;
                    }

                    onStatus?.Invoke($"[{view.Name}] Converting Legend to Drafting View...");
                    string targetName = nameResolver.ResolveUniqueName(view.Name, CollisionTag);
                    View? newDrafting = null;
                    doc.ExecuteTransaction(
                        "Convert Legend to Drafting View",
                        FailurePipelines.ObserveOnly(sharedReport),
                        () => newDrafting = LegendsUtil.ConvertLegendToDraftingView(doc, view, draftingViewFamilyType, targetName));

                    if (isCancelled?.Invoke() == true)
                    {
                        return false;
                    }

                    createdViewIds.Add(newDrafting!.Id);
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
                failureReport: sharedReport);
        }

        private static ViewFamilyType? FindDraftingViewFamilyType(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .OfType<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.Drafting);
        }

        internal IList<View> SelectViews(IList<View> views, IntPtr mainWindowHandle)
        {
            List<string> itemList = new List<string>();
            List<View> selectedViews = new List<View>();

            ListByCheckboxViewModel viewModel = new ListByCheckboxViewModel();
            viewModel.Title = "Select Legend Views";
            viewModel.Instruction = "The selected Legend Views will be converted to Drafting Views";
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
