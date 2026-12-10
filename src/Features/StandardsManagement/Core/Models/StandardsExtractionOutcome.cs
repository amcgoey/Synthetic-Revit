using System;
using System.Collections.Generic;

namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Typed outcome returned by <see cref="Adapters.IStandardsManagementAdapter.ExtractStandards"/>.
    /// </summary>
    public sealed class StandardsExtractionOutcome
    {
        /// <summary>
        /// Gets or sets the extracted sources for each resolved document.
        /// </summary>
        public IReadOnlyList<StandardsExtractedSource> Sources { get; set; } = Array.Empty<StandardsExtractedSource>();

        /// <summary>
        /// Gets or sets per-document warnings for requested document keys that were closed or unavailable.
        /// </summary>
        public IReadOnlyList<string> SkippedDocumentWarnings { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the active document context observed during extraction.
        /// </summary>
        public ActiveDocumentContext ActiveDocument { get; set; } = new ActiveDocumentContext();
    }
}
