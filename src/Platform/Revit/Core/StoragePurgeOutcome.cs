using System;
using System.Collections.Generic;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Typed outcome returned by <c>StorageUtil.PurgeSchema</c> summarizing purged schemas,
    /// deleted entities, deleted empty <c>DataStorage</c> containers, document-level schema erasures,
    /// and any non-fatal errors encountered.
    /// </summary>
    public sealed class StoragePurgeOutcome
    {
        /// <summary>
        /// Gets the names of schemas that had entities deleted or were erased from the document.
        /// </summary>
        public List<string> PurgedSchemas { get; } = new List<string>();

        /// <summary>
        /// Gets or sets the total number of extensible storage entities deleted from elements.
        /// </summary>
        public int DeletedEntityCount { get; set; }

        /// <summary>
        /// Gets or sets the total number of now-empty <c>DataStorage</c> elements deleted.
        /// </summary>
        public int DeletedDataStorageCount { get; set; }

        /// <summary>
        /// Gets the names of schemas for which <c>Document.EraseSchemaAndAllEntities</c> was executed.
        /// </summary>
        public List<string> ErasedDocumentSchemas { get; } = new List<string>();

        /// <summary>
        /// Gets the list of error messages recorded during the purge operation.
        /// </summary>
        public List<string> Errors { get; } = new List<string>();

        /// <summary>
        /// Aggregates counts, unique schema names, and errors from another <see cref="StoragePurgeOutcome"/>
        /// into this instance.
        /// </summary>
        /// <param name="other">The outcome to merge into this instance.</param>
        public void Merge(StoragePurgeOutcome? other)
        {
            if (other == null)
            {
                return;
            }

            DeletedEntityCount += other.DeletedEntityCount;
            DeletedDataStorageCount += other.DeletedDataStorageCount;

            AddUniqueRange(PurgedSchemas, other.PurgedSchemas);
            AddUniqueRange(ErasedDocumentSchemas, other.ErasedDocumentSchemas);
            Errors.AddRange(other.Errors);
        }

        private static void AddUniqueRange(List<string> target, IEnumerable<string> source)
        {
            foreach (string item in source)
            {
                if (!string.IsNullOrEmpty(item) && !target.Contains(item))
                {
                    target.Add(item);
                }
            }
        }
    }
}
