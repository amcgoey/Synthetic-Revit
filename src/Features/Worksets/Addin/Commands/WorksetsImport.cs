using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using TaskDialogCommonButtons = Autodesk.Revit.UI.TaskDialogCommonButtons;
using TaskDialogResult = Autodesk.Revit.UI.TaskDialogResult;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Features.Worksets.ViewModels;
using Synthetic.Features.Worksets.Views;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;

namespace Synthetic.Features.Worksets.Commands
{
    /// <summary>
    /// Revit command to import worksets from the configured Excel workbook.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class WorksetsImport : IExternalCommand
    {
        /// <summary>
        /// Executes the Import Worksets command.
        /// </summary>
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument? uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null)
            {
                return Result.Failed;
            }

            Document doc = uidoc.Document;
            if (!doc.IsWorkshared)
            {
                ShowNotWorksharedDialog();
                return Result.Failed;
            }

            IWorksetWorkbookReader workbookReader = new ExcelWorksetWorkbookReader();

            while (true)
            {
                WorksetSettings settings = SettingsManager.Get<WorksetSettings>(doc);
                if (settings == null || settings.IsSettingsEmpty())
                {
                    ShowFileNotSetDialog();
                    return Result.Cancelled;
                }

                WorksetSettings? firmwideDefaults = string.IsNullOrWhiteSpace(settings.WorksetPath)
                    ? SettingsManager.GetFirmwideDefault<WorksetSettings>()
                    : null;
                string? fullPath = settings.FullPath(firmwideDefaults);
                if (string.IsNullOrWhiteSpace(fullPath))
                {
                    ShowMissingFileDialog();
                    return Result.Failed;
                }

                if (string.IsNullOrWhiteSpace(settings.WorksetGroup))
                {
                    ShowGroupNotSetDialog();
                    return Result.Cancelled;
                }

                WorksetWorkbookReadResult readResult = workbookReader.ReadWorksheet(fullPath!, settings.WorksetGroup);
                if (!readResult.IsSuccess)
                {
                    ShowReadErrorDialog(readResult.ErrorMessage ?? "Workset file could not be read.");
                    return Result.Failed;
                }

                WorksetCatalogParseResult parsed = WorksetCatalogEngine.Parse(readResult.Cells);
                if (parsed.Worksets.Count == 0)
                {
                    ShowReadErrorDialog($"No worksets were found in group '{settings.WorksetGroup}'.");
                    return Result.Cancelled;
                }

                var viewModel = new WorksetsImportViewModel(
                    parsed.Worksets,
                    settings.WorksetGroup,
                    settings.WorksetFile);

                var dialog = new WorksetsImportWindow(uiapp.MainWindowHandle)
                {
                    DataContext = viewModel
                };

                bool? dialogResult = dialog.ShowDialog();
                if (dialogResult != true ||
                    dialog.Result == null ||
                    dialog.Result.Action == WorksetsImportDialogAction.Cancel)
                {
                    return Result.Cancelled;
                }

                if (dialog.Result.Action == WorksetsImportDialogAction.Configure)
                {
                    WorksetWizardResult wizardResult = WorksetWizardOrchestrator.ShowWizardDialog(
                        doc,
                        uiapp.MainWindowHandle,
                        settings,
                        isDashboardMode: false);

                    if (!wizardResult.Confirmed || wizardResult.Settings == null)
                    {
                        continue;
                    }

                    if (wizardResult.Action == WorksetWizardAction.SaveAndImport)
                    {
                        WorksetImportOutcome wizardOutcome = WorksetWizardOrchestrator.ExecuteSaveAndImport(
                            doc,
                            wizardResult.Settings,
                            wizardResult.SelectedWorksets);
                        ShowOutcomeDialog(wizardOutcome);
                        return Result.Succeeded;
                    }

                    WorksetSetFile.ExecuteSave(doc, wizardResult.Settings);
                    continue;
                }

                if (dialog.Result.SelectedWorksets.Count == 0)
                {
                    return Result.Cancelled;
                }

                WorksetImportOutcome outcome = ExecuteCore(doc, dialog.Result.SelectedWorksets);
                ShowOutcomeDialog(outcome);
                return Result.Succeeded;
            }
        }

        /// <summary>
        /// Executes workset import inside a guarded batch transaction with zero Excel COM or UI dependencies.
        /// </summary>
        internal static WorksetImportOutcome ExecuteCore(Document doc, IEnumerable<WorksetModel> selectedWorksets)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (selectedWorksets == null) throw new ArgumentNullException(nameof(selectedWorksets));
            if (!doc.IsWorkshared)
            {
                throw new InvalidOperationException("Document is not workshared.");
            }

            WorksetImportOutcome? outcome = null;
            doc.ExecuteCommittedBatchGroup("Import Worksets", () =>
            {
                doc.ExecuteTransaction("Import Worksets", FailurePipelines.ObserveOnly(), () =>
                {
                    outcome = WorksetUtil.ApplyImport(doc, selectedWorksets);
                });
            });

            return outcome ?? new WorksetImportOutcome(
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>());
        }

        internal static string BuildSummaryMessage(WorksetImportOutcome outcome)
        {
            if (outcome == null) throw new ArgumentNullException(nameof(outcome));

            var sb = new StringBuilder();
            sb.AppendLine($"Created ({outcome.CreatedWorksets.Count}): {(outcome.CreatedWorksets.Count > 0 ? string.Join(", ", outcome.CreatedWorksets) : "None")}");
            sb.AppendLine($"Renamed via Alias ({outcome.RenamedWorksets.Count}): {(outcome.RenamedWorksets.Count > 0 ? string.Join(", ", outcome.RenamedWorksets) : "None")}");
            sb.AppendLine($"Updated Existing ({outcome.UpdatedWorksets.Count}): {(outcome.UpdatedWorksets.Count > 0 ? string.Join(", ", outcome.UpdatedWorksets) : "None")}");

            if (outcome.SkippedWorksets.Count > 0)
            {
                sb.AppendLine($"Skipped ({outcome.SkippedWorksets.Count}): {string.Join(", ", outcome.SkippedWorksets)}");
            }

            if (outcome.Warnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Warnings:");
                foreach (string warning in outcome.Warnings.Take(5))
                {
                    sb.AppendLine($"- {warning}");
                }

                if (outcome.Warnings.Count > 5)
                {
                    sb.AppendLine($"- (+{outcome.Warnings.Count - 5} more)");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static void ShowNotWorksharedDialog()
        {
            var dialog = new TaskDialog("Import Worksets")
            {
                MainInstruction = "Document is not workshared.",
                MainContent = "Enable worksharing on this model before importing worksets.",
                CommonButtons = TaskDialogCommonButtons.Close,
                DefaultButton = TaskDialogResult.Close
            };
            dialog.Show();
        }

        private static void ShowFileNotSetDialog()
        {
            var dialog = new TaskDialog("Synthetic Workset Settings")
            {
                MainInstruction = "Path to Workset File not set.",
                MainContent = "Run the Set Workset File command.",
                CommonButtons = TaskDialogCommonButtons.Close,
                DefaultButton = TaskDialogResult.Close
            };
            dialog.Show();
        }

        private static void ShowMissingFileDialog()
        {
            var dialog = new TaskDialog("Synthetic Workset Settings")
            {
                MainInstruction = "Workset File does not exist.",
                MainContent = "Run the Set Workset File command to change the file.",
                CommonButtons = TaskDialogCommonButtons.Close,
                DefaultButton = TaskDialogResult.Close
            };
            dialog.Show();
        }

        private static void ShowGroupNotSetDialog()
        {
            var dialog = new TaskDialog("Synthetic Workset Settings")
            {
                MainInstruction = "Workset Group is not set.",
                MainContent = "Run the Set Workset File command to select a workset group.",
                CommonButtons = TaskDialogCommonButtons.Close,
                DefaultButton = TaskDialogResult.Close
            };
            dialog.Show();
        }

        private static void ShowReadErrorDialog(string details)
        {
            var dialog = new TaskDialog("Import Worksets")
            {
                MainInstruction = "Unable to read Workset File.",
                MainContent = details,
                CommonButtons = TaskDialogCommonButtons.Close,
                DefaultButton = TaskDialogResult.Close
            };
            dialog.Show();
        }

        internal static void ShowOutcomeDialog(WorksetImportOutcome outcome)
        {
            var dialog = new TaskDialog("Import Worksets")
            {
                MainInstruction = $"Workset import complete ({outcome.AppliedCount} applied).",
                MainContent = BuildSummaryMessage(outcome),
                CommonButtons = TaskDialogCommonButtons.Close,
                DefaultButton = TaskDialogResult.Close
            };
            dialog.Show();
        }
    }
}
