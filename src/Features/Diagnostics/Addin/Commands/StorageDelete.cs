using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using Autodesk.Revit.DB.ExtensibleStorage;

using Synthetic.Platform.UI;

using Synthetic.Platform.Revit;

namespace Synthetic.Features.Diagnostics.Commands
{
    /// <summary>
    /// Deletes selected extensible storage schemas across all writable open documents.
    /// The documents must be saved after the storage is deleted to commit the deletion.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.Manual)]
    [Autodesk.Revit.Attributes.Regeneration(Autodesk.Revit.Attributes.RegenerationOption.Manual)]
    public class StorageDelete : IExternalCommand
    {
        /// <summary>
        /// Executes the extensible storage deletion command.
        /// </summary>
        /// <param name="commandData">Revit external command data.</param>
        /// <param name="message">A message returning errors if any.</param>
        /// <param name="elements">Revit elements set.</param>
        /// <returns>Result code of the execution.</returns>
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            Document? activeDoc = uiapp.ActiveUIDocument?.Document;
            IList<Schema> schemas = Schema.ListSchemas();

            if (schemas.Count == 0)
            {
                message = "No extensible storage schemas are registered in this Revit session.";
                TaskDialog.Show("ExtensibleStorageUtility", message);
                return Result.Succeeded;
            }

            HashSet<Guid> activeDocSchemaGuids = new HashSet<Guid>();
            if (activeDoc != null)
            {
                List<Schema>? activeDocSchemas = StorageUtil.GetDocumentSchemas(activeDoc);
                if (activeDocSchemas != null)
                {
                    foreach (Schema activeSchema in activeDocSchemas)
                    {
                        activeDocSchemaGuids.Add(activeSchema.GUID);
                    }
                }
            }

            List<Schema> orderedSchemas = schemas
                .OrderByDescending(s => activeDocSchemaGuids.Contains(s.GUID))
                .ThenBy(s => s.SchemaName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var schemaByLabel = new Dictionary<string, Schema>(StringComparer.Ordinal);
            List<string> itemList = new List<string>(orderedSchemas.Count);

            foreach (Schema schema in orderedSchemas)
            {
                string label = activeDocSchemaGuids.Contains(schema.GUID)
                    ? $"{schema.SchemaName} | {schema.GUID} [Active Doc]"
                    : $"{schema.SchemaName} | {schema.GUID}";

                if (!schemaByLabel.ContainsKey(label))
                {
                    schemaByLabel[label] = schema;
                    itemList.Add(label);
                }
            }

            ListByCheckboxViewModel viewModel = new ListByCheckboxViewModel
            {
                Title = "Select Extensible Storage Schemas to Delete",
                Instruction = "Choose which Extensible Storage Schemas to delete across all writable open documents.",
                IsSingleSelection = false
            };
            viewModel.SetItems(itemList, false);

            ListByCheckboxView dialog = new ListByCheckboxView(uiapp.MainWindowHandle) { DataContext = viewModel };
            bool? dResult = dialog.ShowDialog();
            if (dResult != true)
            {
                return Result.Cancelled;
            }

            List<Schema> filteredSchemas = new List<Schema>();
            foreach (string checkedItem in viewModel.CheckedItems)
            {
                if (schemaByLabel.TryGetValue(checkedItem, out Schema? schema))
                {
                    filteredSchemas.Add(schema);
                }
            }

            if (filteredSchemas.Count == 0)
            {
                message = "No Schema selected. No action taken.";
                TaskDialog.Show("ExtensibleStorageUtility", message);
                return Result.Succeeded;
            }

            StoragePurgeOutcome aggregatedOutcome = new StoragePurgeOutcome();
            int processedDocuments = 0;
            int skippedReadOnlyDocuments = 0;

            foreach (Document openDoc in uiapp.Application.Documents)
            {
                if (openDoc == null || !openDoc.IsValidObject)
                {
                    continue;
                }

                if (openDoc.IsReadOnly)
                {
                    skippedReadOnlyDocuments++;
                    continue;
                }

                if (openDoc.IsModifiable)
                {
                    aggregatedOutcome.Errors.Add($"Skipped '{openDoc.Title}': document has an active open transaction.");
                    continue;
                }

                StoragePurgeOutcome docOutcome = StorageUtil.PurgeSchema(
                    filteredSchemas,
                    openDoc,
                    eraseSchemaFromDocument: true);
                aggregatedOutcome.Merge(docOutcome);
                processedDocuments++;
            }

            message = FormatSummary(aggregatedOutcome, processedDocuments, skippedReadOnlyDocuments);
            TaskDialog.Show("ExtensibleStorageUtility", message);
            return Result.Succeeded;
        }

        private static string FormatSummary(
            StoragePurgeOutcome outcome,
            int processedDocuments,
            int skippedReadOnlyDocuments)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Processed {processedDocuments} writable open document(s).");
            if (skippedReadOnlyDocuments > 0)
            {
                sb.AppendLine($"Skipped {skippedReadOnlyDocuments} read-only document(s).");
            }

            sb.AppendLine($"Deleted entities: {outcome.DeletedEntityCount}");
            sb.AppendLine($"Deleted empty DataStorage elements: {outcome.DeletedDataStorageCount}");

            if (outcome.PurgedSchemas.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Purged schemas:");
                foreach (string schemaName in outcome.PurgedSchemas)
                {
                    sb.AppendLine($"- {schemaName}");
                }
            }

            if (outcome.Errors.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Errors:");
                foreach (string error in outcome.Errors)
                {
                    sb.AppendLine($"- {error}");
                }
            }

            return sb.ToString().TrimEnd();
        }
    }
}
