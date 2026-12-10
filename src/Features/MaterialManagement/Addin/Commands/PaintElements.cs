using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.MaterialManagement.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;

namespace Synthetic.Features.MaterialManagement.Commands
{
    /// <summary>
    /// Paints all direct faces of selected elements with a material.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class PaintElements : IExternalCommand
    {
        /// <summary>
        /// Executes the Paint Elements external command.
        /// </summary>
        /// <param name="commandData">Revit external command data.</param>
        /// <param name="message">Failure message surfaced to Revit when returning <see cref="Result.Failed"/>.</param>
        /// <param name="elementSet">Failing elements highlighted by Revit when returning <see cref="Result.Failed"/>.</param>
        /// <returns>An <see cref="Autodesk.Revit.UI.Result"/>.</returns>
        public Result Execute(
          ExternalCommandData commandData,
          ref string message,
          ElementSet elementSet)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument? uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "No active Revit document.";
                return Result.Failed;
            }

            Document document = uidoc.Document;
            ICollection<ElementId> elemIds = uidoc.Selection.GetElementIds();
            if (elemIds.Count == 0)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Paint Elements",
                    "Please select one or more elements before running Paint Elements.");
                return Result.Cancelled;
            }

            FilteredElementCollector collector = new FilteredElementCollector(document)
                .OfClass(typeof(Material));

            List<string> names = collector.Select(x => x.Name).ToList();
            string? selectedMaterial = SelectMaterial(names, uiapp.MainWindowHandle);

            if (string.IsNullOrEmpty(selectedMaterial))
            {
                return Result.Cancelled;
            }

            Material? material = MaterialUtil.GetByNameDocument(selectedMaterial!, document);
            if (material == null)
            {
                message = $"Material '{selectedMaterial}' could not be found in the active document.";
                return Result.Failed;
            }

            PaintElementsBatchOutcome outcome = ExecutePaintBatch(
                document,
                elemIds,
                material.Id,
                selectedMaterial!);

            if (outcome.PaintedCount == 0)
            {
                foreach (PaintElementFailure failure in outcome.Failures)
                {
                    Element? elem = document.GetElement(failure.ElementId);
                    if (elem != null && elem.IsValidObject)
                    {
                        elementSet.Insert(elem);
                    }
                }

                message = outcome.BuildTotalFailureMessage();
                return Result.Failed;
            }

            if (outcome.FailedCount > 0)
            {
                Autodesk.Revit.UI.TaskDialog summaryDialog = new Autodesk.Revit.UI.TaskDialog("Paint Elements")
                {
                    Title = "Paint Elements",
                    MainInstruction = $"Painted {outcome.PaintedCount} of {outcome.TotalRequestedCount} elements ({outcome.FailedCount} failed).",
                    MainIcon = Autodesk.Revit.UI.TaskDialogIcon.TaskDialogIconWarning,
                    MainContent = outcome.BuildPartialFailureMainContent(15)
                };

                if (outcome.FailedCount > 15)
                {
                    summaryDialog.ExpandedContent = outcome.BuildFullFailureDetails();
                }

                summaryDialog.Show();
            }

            return Result.Succeeded;
        }

        internal static PaintElementsBatchOutcome ExecutePaintBatch(
            Document document,
            IEnumerable<ElementId> elementIds,
            ElementId materialId,
            string materialName)
        {
            return ExecutePaintBatch(document, elementIds, materialId, materialName, paintElement: null);
        }

        internal static PaintElementsBatchOutcome ExecutePaintBatch(
            Document document,
            IEnumerable<ElementId> elementIds,
            ElementId materialId,
            string materialName,
            Func<Element, ElementId, ElementFacePaintOutcome>? paintElement)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (elementIds == null) throw new ArgumentNullException(nameof(elementIds));
            if (materialId == null) throw new ArgumentNullException(nameof(materialId));
            if (materialId == ElementId.InvalidElementId || !(document.GetElement(materialId) is Material))
            {
                throw new ArgumentException(
                    "Material ID must refer to a valid Material in the target document.",
                    nameof(materialId));
            }

            Func<Element, ElementId, ElementFacePaintOutcome> paintAction =
                paintElement ?? ElementUtil.PaintElementFaces;

            var uniqueIds = new List<ElementId>();
            var seenIds = new HashSet<ElementId>();
            foreach (ElementId id in elementIds)
            {
                if (id != null && seenIds.Add(id))
                {
                    uniqueIds.Add(id);
                }
            }

            if (uniqueIds.Count == 0)
            {
                return new PaintElementsBatchOutcome(
                    paintedElementIds: null,
                    failures: null,
                    totalRequestedCount: 0,
                    batchCommitted: false);
            }

            string resolvedMaterialName = string.IsNullOrWhiteSpace(materialName)
                ? "Selected Material"
                : materialName;

            var paintedIds = new List<ElementId>();
            var failures = new List<PaintElementFailure>();

            bool batchCommitted = document.ExecuteCommittedBatchGroup(
                $"Paint Elements with material {resolvedMaterialName}",
                () =>
                {
                    foreach (ElementId id in uniqueIds)
                    {
                        long idValue = GetElementIdNumericValue(id);
                        Element? element = document.GetElement(id);
                        if (element == null || !element.IsValidObject)
                        {
                            failures.Add(new PaintElementFailure(
                                id,
                                idValue,
                                "(Missing Element)",
                                "Element no longer exists in the active document."));
                            continue;
                        }

                        string elementName = ResolveElementDisplayName(element);

                        using (Transaction tx = document.CreateTransaction($"Paint Element {idValue}", FailurePipelines.ObserveOnly()))
                        {
                            try
                            {
                                tx.Start();
                                ElementFacePaintOutcome paintOutcome = paintAction(element, materialId);
                                TransactionStatus status = tx.Commit();

                                if (status != TransactionStatus.Committed)
                                {
                                    failures.Add(new PaintElementFailure(
                                        id,
                                        idValue,
                                        elementName,
                                        "Revit rolled back the paint transaction."));
                                }
                                else if (paintOutcome.AppliedFaceCount == 0)
                                {
                                    failures.Add(new PaintElementFailure(
                                        id,
                                        idValue,
                                        elementName,
                                        "No directly paintable faces found."));
                                }
                                else
                                {
                                    paintedIds.Add(id);
                                }
                            }
                            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                            {
                                if (tx.GetStatus() == TransactionStatus.Started)
                                {
                                    tx.RollBack();
                                }

                                throw;
                            }
                            catch (Exception ex)
                            {
                                if (tx.GetStatus() == TransactionStatus.Started)
                                {
                                    tx.RollBack();
                                }

                                failures.Add(new PaintElementFailure(
                                    id,
                                    idValue,
                                    elementName,
                                    ex.Message));
                            }
                        }
                    }

                    return paintedIds.Count > 0;
                });

            return new PaintElementsBatchOutcome(
                paintedIds,
                failures,
                uniqueIds.Count,
                batchCommitted);
        }

        internal string? SelectMaterial(List<string> materialNames, IntPtr mainWindowHandle)
        {
            DropdownSelectionViewModel viewModel = new DropdownSelectionViewModel();
            viewModel.Title = "Select a single material";
            viewModel.Instruction = "Elements will be painted with selected material";
            viewModel.ItemLabel = "Materials";
            viewModel.Items = materialNames;
            viewModel.IsSorted = true;

            DropdownSelectionView dialog = new DropdownSelectionView(mainWindowHandle) { DataContext = viewModel };
            bool? dResult = dialog.ShowDialog();

            return dResult == true ? viewModel.SelectedItem : null;
        }

        private static string ResolveElementDisplayName(Element element)
        {
            if (!string.IsNullOrWhiteSpace(element.Name))
            {
                return element.Name;
            }

            return element.Category?.Name ?? element.GetType().Name;
        }

        private static long GetElementIdNumericValue(ElementId id)
        {
#if REVIT2023
            return id.IntegerValue;
#else
            return id.Value;
#endif
        }
    }
}
