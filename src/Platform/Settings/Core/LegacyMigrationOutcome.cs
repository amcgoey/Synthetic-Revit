using System;
using System.Collections.Generic;

namespace Synthetic.Platform.Settings
{
    /// <summary>
    /// Structured outcome returned by <c>LegacySettingsMigration.PurgeLegacySchemas</c>.
    /// </summary>
    public sealed class LegacyMigrationOutcome
    {
        /// <summary>
        /// Gets an empty outcome representing a no-op purge (for example when the document is null).
        /// </summary>
        public static LegacyMigrationOutcome Empty { get; } = new LegacyMigrationOutcome(0, 0, 0, 0, 0, false);

        /// <summary>
        /// Initializes a new instance of the <see cref="LegacyMigrationOutcome"/> class.
        /// </summary>
        public LegacyMigrationOutcome(
            int scannedDataStorageCount,
            int purgedElementCount,
            int legacyStorageIdMatches,
            int legacyConfigMatches,
            int legacyMaterialsNameMatches,
            bool executedTransaction,
            IReadOnlyList<string> errors = null,
            IReadOnlyList<string> warnings = null)
        {
            ScannedDataStorageCount = scannedDataStorageCount;
            PurgedElementCount = purgedElementCount;
            LegacyStorageIdMatches = legacyStorageIdMatches;
            LegacyConfigMatches = legacyConfigMatches;
            LegacyMaterialsNameMatches = legacyMaterialsNameMatches;
            ExecutedTransaction = executedTransaction;
            Errors = errors ?? Array.Empty<string>();
            Warnings = warnings ?? Array.Empty<string>();
        }

        /// <summary>
        /// Gets the total number of <c>DataStorage</c> elements inspected.
        /// </summary>
        public int ScannedDataStorageCount { get; }

        /// <summary>
        /// Gets the number of legacy <c>DataStorage</c> elements deleted.
        /// </summary>
        public int PurgedElementCount { get; }

        /// <summary>
        /// Gets the count of elements matched by the legacy <c>SyntheticStorageId</c> schema.
        /// </summary>
        public int LegacyStorageIdMatches { get; }

        /// <summary>
        /// Gets the count of elements matched by the legacy <c>SyntheticConfig</c> schema.
        /// </summary>
        public int LegacyConfigMatches { get; }

        /// <summary>
        /// Gets the count of elements matched by the legacy <c>Synthetic_Materials</c> name.
        /// </summary>
        public int LegacyMaterialsNameMatches { get; }

        /// <summary>
        /// Gets a value indicating whether a Revit transaction was executed to purge legacy elements.
        /// </summary>
        public bool ExecutedTransaction { get; }

        /// <summary>
        /// Gets any per-element inspection or deletion errors encountered during migration.
        /// </summary>
        public IReadOnlyList<string> Errors { get; }

        /// <summary>
        /// Gets any <c>[SETTINGS_WARNING]</c> diagnostic messages recorded during migration.
        /// </summary>
        public IReadOnlyList<string> Warnings { get; }
    }
}
