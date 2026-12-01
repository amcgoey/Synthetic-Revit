using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.Commands
{
    /// <summary>
    /// Revit external command to move all scope boxes in the project to a selected workset
    /// and update their visibility in eligible scope-box views.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ScopeBoxesMoveToWorkset : IExternalCommand
    {
        /// <summary>
        /// Executes the command to move scope boxes.
        /// </summary>
        /// <param name="commandData">Revit external command data.</param>
        /// <param name="message">A message returning errors if any.</param>
        /// <param name="elements">Revit elements set.</param>
        /// <returns>Result code of the execution.</returns>
        public Result Execute(
          ExternalCommandData commandData,
          ref string message,
          ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;

            if (!doc.IsWorkshared)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Error", "Document is not workshared.");
                return Result.Failed;
            }

            IList<Element> scopeBoxes = ScopeBoxUtil.GetAllScopeBoxes(doc);

            if (scopeBoxes.Count == 0)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Scope Boxes", "No scope boxes found in the document.");
                return Result.Succeeded;
            }

            FilteredWorksetCollector worksets = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset);
            List<string> worksetNames = worksets.Select(w => w.Name).OrderBy(n => n).ToList();

            DropdownSelectionViewModel viewModel = new DropdownSelectionViewModel();
            viewModel.Title = "Move Scope Boxes";
            viewModel.Instruction = $"Select a workset to move all {scopeBoxes.Count} scope boxes to.";
            viewModel.ItemLabel = "Worksets";
            viewModel.Items = worksetNames;

            DropdownSelectionView dialog = new DropdownSelectionView(uiapp.MainWindowHandle) { DataContext = viewModel };

            if (dialog.ShowDialog() != true)
            {
                return Result.Cancelled;
            }

            string? selection = viewModel.SelectedItem;
            Workset? destinationWorkset = worksets.FirstOrDefault(w => w.Name == selection);
            if (destinationWorkset == null)
            {
                return Result.Cancelled;
            }

            ScopeBoxesMoveOutcome outcome = ExecuteMove(doc, scopeBoxes, destinationWorkset);
            Autodesk.Revit.UI.TaskDialog.Show("Scope Boxes Moved", outcome.FormatSummary());

            return Result.Succeeded;
        }

        internal static ScopeBoxesMoveOutcome ExecuteMove(
            Document doc,
            IList<Element> scopeBoxes,
            Workset destinationWorkset)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (scopeBoxes == null) throw new ArgumentNullException(nameof(scopeBoxes));
            if (destinationWorkset == null) throw new ArgumentNullException(nameof(destinationWorkset));

            int movedCount = 0;
            int alreadyOnWorksetCount = 0;
            int skippedReadOnlyCount = 0;
            int updatedViewCount = 0;
            var skippedIncompatibleViews = new List<string>();

            doc.ExecuteCommittedBatchGroup($"Move Scope Boxes to Workset {destinationWorkset.Name}", () =>
            {
                doc.ExecuteTransaction(
                    $"Move Scope Boxes to Workset {destinationWorkset.Name}",
                    FailurePipelines.ObserveOnly(),
                    (Transaction _) =>
                    {
                        (movedCount, alreadyOnWorksetCount, skippedReadOnlyCount) =
                            ScopeBoxUtil.MoveToWorkset(doc, scopeBoxes, destinationWorkset);
                    });

                IList<Autodesk.Revit.DB.View> relevantViews = ScopeBoxUtil.GetScopeBoxViews(doc);
                if (relevantViews.Count > 0)
                {
                    doc.ExecuteTransaction(
                        "Update Scope Box View Visibility",
                        FailurePipelines.ObserveOnly(),
                        (Transaction _) =>
                        {
                            foreach (Autodesk.Revit.DB.View view in relevantViews)
                            {
                                if (ViewWorksetUtil.SetWorksetVisibilityInView(view, destinationWorkset))
                                {
                                    updatedViewCount++;
                                }
                                else
                                {
                                    skippedIncompatibleViews.Add(view.Name);
                                }
                            }
                        });
                }
            });

            return new ScopeBoxesMoveOutcome(
                destinationWorkset.Name,
                movedCount,
                alreadyOnWorksetCount,
                skippedReadOnlyCount,
                updatedViewCount,
                skippedIncompatibleViews);
        }
    }
}
