using System;
using System.Collections.Generic;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;

namespace Synthetic.Features.Worksets.Commands
{
    /// <summary>
    /// Typed summary of updating <c>ProjectInfo</c> workset parameters.
    /// </summary>
    public sealed class WorksetStartViewOutcome
    {
        /// <summary>
        /// Gets a value indicating whether a <see cref="ProjectInfo"/> element was found in the document.
        /// </summary>
        public bool ProjectInfoFound { get; }

        /// <summary>
        /// Gets the number of worksets formatted into the parameters.
        /// </summary>
        public int WorksetCount { get; }

        /// <summary>
        /// Gets the names of <c>ProjectInfo</c> parameters that were updated.
        /// </summary>
        public IReadOnlyList<string> UpdatedParameters { get; }

        /// <summary>
        /// Gets the names of <c>ProjectInfo</c> parameters that were missing from the element.
        /// </summary>
        public IReadOnlyList<string> MissingParameters { get; }

        /// <summary>
        /// Gets the names of <c>ProjectInfo</c> parameters that were read-only.
        /// </summary>
        public IReadOnlyList<string> ReadOnlyParameters { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetStartViewOutcome"/> class.
        /// </summary>
        public WorksetStartViewOutcome(
            bool projectInfoFound,
            int worksetCount,
            IReadOnlyList<string> updatedParameters,
            IReadOnlyList<string> missingParameters,
            IReadOnlyList<string> readOnlyParameters)
        {
            ProjectInfoFound = projectInfoFound;
            WorksetCount = worksetCount;
            UpdatedParameters = updatedParameters ?? Array.Empty<string>();
            MissingParameters = missingParameters ?? Array.Empty<string>();
            ReadOnlyParameters = readOnlyParameters ?? Array.Empty<string>();
        }
    }

    /// <summary>
    /// Revit external command to set project info (such as starting view) based on workset Excel configuration settings.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class WorksetStartView : IExternalCommand
    {
        internal const string NamesParameter = "Workset Names";
        internal const string VisibilityParameter = "Workset Visibility";
        internal const string DescriptionsParameter = "Workset Descriptions";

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

            WorksetSettings settings = SettingsManager.Get<WorksetSettings>(doc);
            WorksetSettings? firmwideDefaults = settings != null && string.IsNullOrWhiteSpace(settings.WorksetPath)
                ? SettingsManager.GetFirmwideDefault<WorksetSettings>()
                : null;
            string? fullPath = settings?.FullPath(firmwideDefaults);

            if (settings == null || settings.IsSettingsEmpty() || string.IsNullOrWhiteSpace(fullPath))
            {
                ShowDialog("Synthetic Workset Settings", "Path to Workset File not set.", "Run the Set Workset File command.");
                return Result.Succeeded;
            }

            if (string.IsNullOrWhiteSpace(settings.WorksetGroup))
            {
                ShowDialog("Synthetic Workset Settings", "Workset Group is not set.", "Run the Set Workset File command to select a workset group.");
                return Result.Succeeded;
            }

            IWorksetWorkbookReader reader = new ExcelWorksetWorkbookReader();
            WorksetWorkbookReadResult readResult = reader.ReadWorksheet(fullPath!, settings.WorksetGroup);
            if (!readResult.IsSuccess)
            {
                switch (readResult.Status)
                {
                    case WorksetWorkbookReadStatus.FileNotFound:
                        ShowDialog("Synthetic Workset Settings", "Workset File does not exist", "Run the Set Workset File command to change the file.");
                        break;
                    case WorksetWorkbookReadStatus.WorksheetNotFound:
                        ShowDialog("Synthetic Workset Settings", $"Workset Group '{settings.WorksetGroup}' not found", readResult.ErrorMessage ?? "Select a valid worksheet in Set Workset File.");
                        break;
                    default:
                        ShowDialog("Synthetic Workset Settings", "Failed to read Workset File", readResult.ErrorMessage ?? "An Excel COM error occurred.");
                        break;
                }

                return Result.Succeeded;
            }

            WorksetCatalogParseResult parsed = WorksetCatalogEngine.Parse(readResult.Cells);
            WorksetStartViewOutcome outcome = ExecuteCore(doc, parsed.Worksets);
            string summary = BuildSummaryMessage(outcome, parsed.Warnings);
            ShowDialog("Workset Start View", $"Updated Project Info for {outcome.WorksetCount} workset(s).", summary);

            return Result.Succeeded;
        }

        internal static WorksetStartViewOutcome ExecuteCore(Document doc, IReadOnlyList<WorksetModel> worksets)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (worksets == null) throw new ArgumentNullException(nameof(worksets));

            var updated = new List<string>();
            var missing = new List<string>();
            var readOnly = new List<string>();

            ProjectInfo? projectInfo = new FilteredElementCollector(doc)
                .OfClass(typeof(ProjectInfo))
                .FirstElement() as ProjectInfo;

            if (projectInfo == null)
            {
                missing.Add(NamesParameter);
                missing.Add(VisibilityParameter);
                missing.Add(DescriptionsParameter);
                return new WorksetStartViewOutcome(false, worksets.Count, updated, missing, readOnly);
            }

            WorksetProjectInfoText formatted = WorksetCatalogEngine.FormatProjectInfo(worksets);
            var targetValues = new[]
            {
                new KeyValuePair<string, string>(NamesParameter, formatted.Names),
                new KeyValuePair<string, string>(VisibilityParameter, formatted.Visibilities),
                new KeyValuePair<string, string>(DescriptionsParameter, formatted.Descriptions)
            };

            doc.ExecuteCommittedBatchGroup("Set ProjectInfo Workset Descriptions", () =>
            {
                doc.ExecuteTransaction("Set ProjectInfo Workset Descriptions", FailurePipelines.ObserveOnly(), () =>
                {
                    foreach (KeyValuePair<string, string> entry in targetValues)
                    {
                        Parameter? param = projectInfo.LookupParameter(entry.Key);
                        if (param == null)
                        {
                            missing.Add(entry.Key);
                        }
                        else if (param.IsReadOnly)
                        {
                            readOnly.Add(entry.Key);
                        }
                        else
                        {
                            param.Set(entry.Value);
                            updated.Add(entry.Key);
                        }
                    }
                });
            });

            return new WorksetStartViewOutcome(true, worksets.Count, updated, missing, readOnly);
        }

        internal static string BuildSummaryMessage(WorksetStartViewOutcome outcome, IReadOnlyList<string>? warnings = null)
        {
            if (outcome == null) throw new ArgumentNullException(nameof(outcome));

            var sb = new StringBuilder();
            if (!outcome.ProjectInfoFound)
            {
                sb.AppendLine("ProjectInfo element was not found in the document.");
            }
            else
            {
                sb.AppendLine($"Updated parameters ({outcome.UpdatedParameters.Count}): " +
                    (outcome.UpdatedParameters.Count > 0 ? string.Join(", ", outcome.UpdatedParameters) : "None"));

                if (outcome.MissingParameters.Count > 0)
                {
                    sb.AppendLine($"Missing parameters ({outcome.MissingParameters.Count}): {string.Join(", ", outcome.MissingParameters)}");
                }

                if (outcome.ReadOnlyParameters.Count > 0)
                {
                    sb.AppendLine($"Read-only parameters ({outcome.ReadOnlyParameters.Count}): {string.Join(", ", outcome.ReadOnlyParameters)}");
                }
            }

            if (warnings != null && warnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Warnings:");
                foreach (string warning in warnings)
                {
                    sb.AppendLine($"- {warning}");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static Autodesk.Revit.UI.TaskDialogResult ShowDialog(string title, string instruction, string content)
        {
            using (var taskDialog = new Autodesk.Revit.UI.TaskDialog(title))
            {
                taskDialog.MainInstruction = instruction;
                taskDialog.MainContent = content;
                taskDialog.CommonButtons = Autodesk.Revit.UI.TaskDialogCommonButtons.Close;
                taskDialog.DefaultButton = Autodesk.Revit.UI.TaskDialogResult.Close;
                return taskDialog.Show();
            }
        }
    }
}
