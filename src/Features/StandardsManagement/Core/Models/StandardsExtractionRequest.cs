using System;
using System.Collections.Generic;

namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Request payload for extracting BIM standards from selected open Revit documents.
    /// </summary>
    public sealed class StandardsExtractionRequest
    {
        /// <summary>
        /// Gets or sets the session-scoped document keys to extract from.
        /// </summary>
        public IReadOnlyList<string> DocumentKeys { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the selected standard class groupings, or <c>null</c> to extract all supported groupings.
        /// </summary>
        public IReadOnlyList<string>? SelectedGroupings { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether loadable families should be scanned.
        /// </summary>
        public bool ScanFamilies { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether nested families should be included when scanning families.
        /// </summary>
        public bool IncludeNestedFamilies { get; set; }
    }
}
