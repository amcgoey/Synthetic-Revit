using System;
using System.Collections.Generic;
using System.IO;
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
    /// Revit external command to record the elements associated with a user-selected workset to a JSON file.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ElementsOnWorksetRecord : IExternalCommand
    {
        /// <summary>
        /// Executes the Revit command to record elements on a selected user workset.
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

            Document document = uidoc.Document;
            if (!document.IsWorkshared)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Worksets", "Document is not workshared.");
                return Result.Failed;
            }

            List<Workset> userWorksets = new FilteredWorksetCollector(document)
                .OfKind(WorksetKind.UserWorkset)
                .ToList();

            if (userWorksets.Count == 0)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Worksets", "No user worksets were found in this document.");
                return Result.Failed;
            }

            List<string> worksetNames = userWorksets
                .Select(w => w.Name)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            (bool accepted, string? selection) = SelectWorkset(worksetNames, uiapp.MainWindowHandle);
            if (!accepted || string.IsNullOrEmpty(selection))
            {
                return Result.Cancelled;
            }

            Workset? workset = userWorksets.FirstOrDefault(w => w.Name == selection);
            if (workset == null)
            {
                return Result.Failed;
            }

            string? docPath = DocumentUtil.GetFilePath(document);
            string docName = !string.IsNullOrEmpty(docPath) ? Path.GetFileNameWithoutExtension(docPath) : "Document";
            string initialFileName = docName + " - " + selection + ".json";
            string? fullPath = CommandUtil.SaveAsJSON(initialFileName);

            if (string.IsNullOrEmpty(fullPath))
            {
                return Result.Cancelled;
            }

            if (!TryRecordToFile(document, workset, fullPath!, out _, out string? errorMessage))
            {
                Autodesk.Revit.UI.TaskDialog.Show("Worksets", errorMessage ?? "Failed to record elements on workset.");
                return Result.Failed;
            }

            return Result.Succeeded;
        }

        internal static bool TryRecordToFile(
            Document document,
            Workset? workset,
            string outputPath,
            out ElementsOnWorkset? snapshot,
            out string? errorMessage)
        {
            snapshot = null;
            errorMessage = null;

            if (document == null)
            {
                errorMessage = "No active Revit document.";
                return false;
            }

            if (!document.IsWorkshared)
            {
                errorMessage = "Document is not workshared.";
                return false;
            }

            if (workset == null)
            {
                errorMessage = "Target workset could not be resolved.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(outputPath))
            {
                errorMessage = "Output file path cannot be empty.";
                return false;
            }

            snapshot = WorksetElementUtility.CaptureElementsOnWorkset(workset, document);
            File.WriteAllText(outputPath, snapshot.ToJSON());
            return true;
        }

        internal (bool result, string? selection) SelectWorkset(List<string> worksetNames, IntPtr mainWindowHandle)
        {
            var viewModel = new DropdownSelectionViewModel
            {
                Title = "Select a Workset",
                Instruction = "Select a Workset to record all elements on",
                ItemLabel = "Worksets",
                Items = worksetNames
            };

            var dialog = new DropdownSelectionView(mainWindowHandle) { DataContext = viewModel };
            bool? dResult = dialog.ShowDialog();
            return (dResult == true, viewModel.SelectedItem);
        }
    }
}
