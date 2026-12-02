using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;

namespace Synthetic.Features.FamilyManagement.Commands
{
    /// <summary>
    /// Revit external command to audit and purge all families loaded in the current project.
    /// Provides options to audit only, purge unused elements, and delete schema options.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class AuditPurgeAllFamilies : IExternalCommand
    {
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
            UIDocument? uidoc = commandData?.Application?.ActiveUIDocument;
            if (uidoc?.Document == null)
            {
                message = "No active Revit document.";
                return Result.Failed;
            }

            Document doc = uidoc.Document;
            TaskDialogResult dialogResult = PurgeOptions();

            bool purge = false;
            bool purgeSchema = false;
            List<string>? schemaExceptions = null;

            switch (dialogResult)
            {
                case TaskDialogResult.Cancel:
                    return Result.Cancelled;
                case TaskDialogResult.CommandLink1:
                    purge = false;
                    purgeSchema = false;
                    break;
                case TaskDialogResult.CommandLink2:
                    purge = true;
                    purgeSchema = false;
                    break;
                case TaskDialogResult.CommandLink3:
                    purge = true;
                    purgeSchema = true;
                    schemaExceptions = new List<string>() { "Enscape", "Kinship", "CTC", "Synthetic" };
                    break;
                case TaskDialogResult.CommandLink4:
                    purge = true;
                    purgeSchema = true;
                    schemaExceptions = null;
                    break;
                default:
                    return Result.Failed;
            }

            int totalFamilies = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Count(f => f.IsEditable && !f.IsInPlace);

            var options = new FamilyAuditPurgeOptions
            {
                PurgeUnused = purge,
                PurgeExtensibleStorage = purgeSchema,
                SchemaExceptions = schemaExceptions
            };

            ProgressCoordinator.Initialize("Audit & Purge Families", "Purging loaded families...", totalFamilies);
            FamilyAuditPurgeOutcome outcome;
            try
            {
                outcome = FamilyAuditPurgeRunner.Run(
                    doc,
                    options,
                    familyName => ProgressCoordinator.UpdateProgress(familyName),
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

            bool hasWorksetCheckoutError = !string.IsNullOrEmpty(outcome.WorksetCheckoutError);
            if (outcome.Results.Count > 0 || outcome.Errors.Count > 0 || hasWorksetCheckoutError)
            {
                var finalResults = new Dictionary<string, object>
                {
                    { "Results", outcome.Results },
                    { "Errors", outcome.Errors }
                };
                if (hasWorksetCheckoutError)
                {
                    finalResults["WorksetCheckoutError"] = outcome.WorksetCheckoutError!;
                }

                _ = CommandUtil.SaveResults(finalResults, doc, "Audit and Purge Family Results");
            }

            if (hasWorksetCheckoutError)
            {
                message = outcome.WorksetCheckoutError!;
                return Result.Failed;
            }

            return Result.Succeeded;
        }

        internal TaskDialogResult PurgeOptions()
        {
            Autodesk.Revit.UI.TaskDialog taskDialog = new Autodesk.Revit.UI.TaskDialog("Audit & Purge Families");
            taskDialog.MainInstruction = "Select Options to Audit and Purge All the Families in the Project";
            taskDialog.MainContent = "Command will open each family in the project, audit it, and based on the options below, purge any unused elements and erase Extensible Storage schemas from each family document. Note that purging unused elements could impact the options available for nested families. Schema erasure is scoped strictly to each family document and does not delete host project Extensible Storage or settings; choose 'Except Typical' to preserve Enscape, Kinship, CTC, and Synthetic schemas inside families.";
            taskDialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Audit All Families Only");
            taskDialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Audit and Purge Unused");
            taskDialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Audit, Purge and Delete Schema Except Typical");
            taskDialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink4, "Audit, Purge and Delete All Schema");

            taskDialog.CommonButtons = TaskDialogCommonButtons.Cancel;
            taskDialog.DefaultButton = TaskDialogResult.CommandLink1;

            TaskDialogResult result = taskDialog.Show();
            taskDialog.Dispose();
            return result;
        }
    }
}
