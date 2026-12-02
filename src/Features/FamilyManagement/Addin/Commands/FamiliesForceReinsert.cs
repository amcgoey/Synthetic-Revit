using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.FamilyManagement.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;

namespace Synthetic.Features.FamilyManagement.Commands
{
    /// <summary>
    /// Forces a reinsert and reload of all editable annotation families in the active document.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class FamiliesForceReinsert : IExternalCommand
    {
        /// <summary>
        /// Executes the Force Reinsert Families command.
        /// </summary>
        /// <param name="commandData">Command data provided by Revit.</param>
        /// <param name="message">Optional failure message returned to Revit.</param>
        /// <param name="elements">Currently selected elements.</param>
        /// <returns>An <see cref="Autodesk.Revit.UI.Result"/> indicating command outcome.</returns>
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            UIDocument? uidoc = commandData?.Application?.ActiveUIDocument;
            if (uidoc == null || uidoc.Document == null)
            {
                return Result.Failed;
            }

            Document doc = uidoc.Document;
            int totalFamilies = AnnotationFamilyReinserter.GetEligibleAnnotationFamilies(doc).Count;

            ProgressCoordinator.Initialize(
                "Force Reinsert Families",
                "Reloading annotation families...",
                totalFamilies);

            AnnotationReinsertOutcome outcome;
            try
            {
                outcome = AnnotationFamilyReinserter.ForceReinsertAnnotation(
                    doc,
                    ProgressCoordinator.UpdateProgress,
                    ProgressCoordinator.Token);
            }
            finally
            {
                ProgressCoordinator.Close();
            }

            if (outcome.WasCancelled)
            {
                return Result.Cancelled;
            }

            string? savedResultsPath = null;
            if (outcome.HasErrors)
            {
                savedResultsPath = CommandUtil.SaveResults(
                    outcome,
                    doc,
                    "Force Reinsert Families Errors");
            }

            if (!ProgressCoordinator.SuppressUI)
            {
                ShowSummaryDialog(outcome, savedResultsPath);
            }

            return Result.Succeeded;
        }

        private static void ShowSummaryDialog(
            AnnotationReinsertOutcome outcome,
            string? savedResultsPath)
        {
            string mainInstruction = outcome.HasErrors
                ? "Force Reinsert Families completed with errors."
                : "Force Reinsert Families completed.";

            string content = $"Reloaded {outcome.ReloadedFamilies.Count} annotation families.";
            if (!string.IsNullOrEmpty(outcome.WorksetCheckoutError))
            {
                content += $"\nWorkset checkout failed: {outcome.WorksetCheckoutError}";
            }
            if (outcome.Errors.Count > 0)
            {
                content += $"\nFailed families: {outcome.Errors.Count}";
            }
            if (!string.IsNullOrEmpty(savedResultsPath))
            {
                content += $"\nError report saved to:\n{savedResultsPath}";
            }

            var dialog = new Autodesk.Revit.UI.TaskDialog("Force Reinsert Families")
            {
                MainInstruction = mainInstruction,
                MainContent = content
            };
            dialog.Show();
        }
    }
}
