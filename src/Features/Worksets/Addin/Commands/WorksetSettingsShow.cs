using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Settings;

namespace Synthetic.Features.Worksets.Commands
{
    /// <summary>
    /// Displays the current path, worksheet and list of Worksets based on the current settings.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class WorksetSettingsShow : IExternalCommand
    {
        internal const string DialogTitle = "Workset Settings";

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
                ShowDialog("Path to Workset File not set.", "Run the Set Workset File command.");
                return Result.Succeeded;
            }

            if (string.IsNullOrWhiteSpace(settings.WorksetGroup))
            {
                ShowDialog("Workset Group is not set.", "Run the Set Workset File command to select a workset group.");
                return Result.Succeeded;
            }

            IWorksetWorkbookReader reader = new ExcelWorksetWorkbookReader();
            WorksetWorkbookReadResult readResult = reader.ReadWorksheet(fullPath!, settings.WorksetGroup);
            if (!readResult.IsSuccess)
            {
                switch (readResult.Status)
                {
                    case WorksetWorkbookReadStatus.FileNotFound:
                        ShowDialog("Workset File does not exist", "Run the Set Workset File command to change the file.");
                        break;
                    case WorksetWorkbookReadStatus.WorksheetNotFound:
                        ShowDialog($"Workset Group '{settings.WorksetGroup}' not found", readResult.ErrorMessage ?? "Select a valid worksheet in Set Workset File.");
                        break;
                    default:
                        ShowDialog("Failed to read Workset File", readResult.ErrorMessage ?? "An Excel COM error occurred.");
                        break;
                }

                return Result.Succeeded;
            }

            WorksetCatalogParseResult parsed = WorksetCatalogEngine.Parse(readResult.Cells);
            string instructions = $"WorksetPath: {fullPath}\n\nWorksetGroup: {settings.WorksetGroup}";
            string content = WorksetCatalogEngine.FormatNames(parsed.Worksets);
            if (parsed.Warnings.Count > 0)
            {
                content = string.IsNullOrEmpty(content)
                    ? string.Join("\n", parsed.Warnings)
                    : content + "\n\nWarnings:\n" + string.Join("\n", parsed.Warnings);
            }

            ShowDialog(instructions, content);
            return Result.Succeeded;
        }

        internal static Autodesk.Revit.UI.TaskDialogResult ShowDialog(string instructions, string content)
        {
            using (var resultDialog = new Autodesk.Revit.UI.TaskDialog(DialogTitle))
            {
                resultDialog.MainInstruction = instructions;
                resultDialog.MainContent = content;
                resultDialog.CommonButtons = Autodesk.Revit.UI.TaskDialogCommonButtons.Close;
                resultDialog.DefaultButton = Autodesk.Revit.UI.TaskDialogResult.Close;
                return resultDialog.Show();
            }
        }
    }
}
