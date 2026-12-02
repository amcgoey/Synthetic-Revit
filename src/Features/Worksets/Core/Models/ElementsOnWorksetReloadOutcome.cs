using System.Collections.Generic;
using Newtonsoft.Json;

namespace Synthetic.Features.Worksets.Models
{
    /// <summary>
    /// Typed outcome for reloading recorded elements back onto a Revit workset.
    /// </summary>
    public class ElementsOnWorksetReloadOutcome
    {
        /// <summary>
        /// Gets or sets whether the reload operation completed without a fatal validation or transaction error.
        /// </summary>
        public bool Succeeded { get; set; }

        /// <summary>
        /// Gets or sets whether the reload completed as a zero-element no-op.
        /// </summary>
        public bool IsNoOp { get; set; }

        /// <summary>
        /// Gets or sets whether the target workset was newly created during the reload.
        /// </summary>
        public bool CreatedWorkset { get; set; }

        /// <summary>
        /// Gets or sets the resolved target workset name.
        /// </summary>
        public string WorksetName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the fatal error message when <see cref="Succeeded"/> is <c>false</c>.
        /// </summary>
        public string? ErrorMessage { get; set; }

        /// <summary>
        /// Gets or sets the path to the reload log JSON file if one was written.
        /// </summary>
        public string? LogFilePath { get; set; }

        /// <summary>
        /// Gets or sets the unique IDs of elements moved to the target workset.
        /// </summary>
        public List<string> MovedUniqueIds { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the unique IDs of elements that were already on the target workset.
        /// </summary>
        public List<string> AlreadyOnWorksetUniqueIds { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the unique IDs of elements that could not be modified (read-only, grouped, or borrowed).
        /// </summary>
        public List<string> UnmodifiableUniqueIds { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the unique IDs of elements from the snapshot that were missing from the document.
        /// </summary>
        public List<string> MissingUniqueIds { get; set; } = new List<string>();

        /// <summary>
        /// Gets or sets the formatted error entries written to the reload log.
        /// </summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>
        /// Gets whether there are moved elements or error entries to write to a reload log file.
        /// </summary>
        public bool HasLogEntries => MovedUniqueIds.Count > 0 || Errors.Count > 0;

        /// <summary>
        /// Serializes the reload log payload with <c>Elements Moved</c> and <c>Errors</c> keys.
        /// </summary>
        /// <returns>An indented JSON string.</returns>
        public string ToLogJson()
        {
            var log = new Dictionary<string, List<string>>
            {
                { "Elements Moved", MovedUniqueIds },
                { "Errors", Errors }
            };

            return JsonConvert.SerializeObject(log, Formatting.Indented);
        }
    }
}
