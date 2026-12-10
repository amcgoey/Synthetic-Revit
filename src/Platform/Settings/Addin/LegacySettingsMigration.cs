using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Synthetic.Platform.Revit;

namespace Synthetic.Platform.Settings
{
    /// <summary>
    /// Utility class to find and purge legacy settings storage schemas from the Revit document database.
    /// </summary>
    public static class LegacySettingsMigration
    {
        private static readonly Guid LegacyStorageIdGuid = new Guid("0b5fd0ef-3558-47d2-81b5-d1918952d2b1");
        private static readonly Guid LegacyConfigSettingsGuid = new Guid("5855a6d8-e694-46e5-bd71-c227a305143b");

        private static Schema GetLegacyStorageIdSchema()
        {
            Schema schema = Schema.Lookup(LegacyStorageIdGuid);
            if (schema != null) return schema;

            SchemaBuilder builder = new SchemaBuilder(LegacyStorageIdGuid);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.SetSchemaName("SyntheticStorageId");
            builder.AddSimpleField("Id", typeof(Guid));
            return builder.Finish();
        }

        private static Schema GetLegacyConfigSettingsSchema()
        {
            Schema schema = Schema.Lookup(LegacyConfigSettingsGuid);
            if (schema != null) return schema;

            SchemaBuilder builder = new SchemaBuilder(LegacyConfigSettingsGuid);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.SetSchemaName("SyntheticConfig");
            builder.AddSimpleField("Settings", typeof(string));
            return builder.Finish();
        }

        /// <summary>
        /// Scans the document for DataStorage elements matching the legacy GUIDs and purges them.
        /// </summary>
        /// <param name="doc">The active Revit document.</param>
        /// <returns>A structured <see cref="LegacyMigrationOutcome"/> describing scanned and purged elements.</returns>
        public static LegacyMigrationOutcome PurgeLegacySchemas(Document doc)
        {
            if (doc == null)
            {
                return LegacyMigrationOutcome.Empty;
            }

            Schema legacyStorageIdSchema = GetLegacyStorageIdSchema();
            Schema legacyConfigSchema = GetLegacyConfigSettingsSchema();

            List<DataStorage> dataStorages = new FilteredElementCollector(doc)
                .OfClass(typeof(DataStorage))
                .Cast<DataStorage>()
                .ToList();

            var elementsToDelete = new List<ElementId>();
            var errors = new List<string>();
            var warnings = new List<string>();
            int legacyStorageIdMatches = 0;
            int legacyConfigMatches = 0;
            int legacyMaterialsNameMatches = 0;

            foreach (DataStorage dataStorage in dataStorages)
            {
                try
                {
                    if (string.Equals(dataStorage.Name, "Synthetic_Materials", StringComparison.OrdinalIgnoreCase))
                    {
                        elementsToDelete.Add(dataStorage.Id);
                        legacyMaterialsNameMatches++;
                        continue;
                    }

                    Entity idEntity = dataStorage.GetEntity(legacyStorageIdSchema);
                    if (idEntity != null && idEntity.IsValid())
                    {
                        elementsToDelete.Add(dataStorage.Id);
                        legacyStorageIdMatches++;
                        continue;
                    }

                    Entity configEntity = dataStorage.GetEntity(legacyConfigSchema);
                    if (configEntity != null && configEntity.IsValid())
                    {
                        elementsToDelete.Add(dataStorage.Id);
                        legacyConfigMatches++;
                    }
                }
                catch (Exception ex)
                {
                    RecordFailure(
                        doc,
                        $"LegacySettingsMigration.PurgeLegacySchemas failed inspecting DataStorage '{dataStorage?.Id}'",
                        ex,
                        errors,
                        warnings);
                }
            }

            int purgedCount = 0;
            bool executedTransaction = false;
            if (elementsToDelete.Count > 0)
            {
                doc.ExecuteTransaction(
                    "Purge Legacy Synthetic Settings",
                    FailurePipelines.ObserveOnly(),
                    () =>
                    {
                        foreach (ElementId id in elementsToDelete)
                        {
                            try
                            {
                                doc.Delete(id);
                                purgedCount++;
                            }
                            catch (Exception ex)
                            {
                                RecordFailure(
                                    doc,
                                    $"LegacySettingsMigration.PurgeLegacySchemas failed deleting DataStorage '{id}'",
                                    ex,
                                    errors,
                                    warnings);
                            }
                        }
                    });
                executedTransaction = true;
            }

            return new LegacyMigrationOutcome(
                dataStorages.Count,
                purgedCount,
                legacyStorageIdMatches,
                legacyConfigMatches,
                legacyMaterialsNameMatches,
                executedTransaction,
                errors,
                warnings);
        }

        private static void RecordFailure(
            Document doc,
            string context,
            Exception ex,
            List<string> errors,
            List<string> warnings)
        {
            string sanitizedMessage = (ex.Message ?? string.Empty)
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
            string errorMessage = $"{context} ({ex.GetType().FullName}): {sanitizedMessage}";
            errors.Add(errorMessage);
            warnings.Add($"[SETTINGS_WARNING] {errorMessage}");
            SettingsManager.WriteSettingsWarning(doc, context, ex);
        }
    }
}
