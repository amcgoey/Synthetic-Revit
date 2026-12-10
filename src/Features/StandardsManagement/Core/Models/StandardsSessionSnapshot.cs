using System;
using System.Collections.Generic;

namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Snapshot of open Revit documents and active document context for a standards session.
    /// </summary>
    public sealed class StandardsSessionSnapshot
    {
        /// <summary>
        /// Gets or sets the open Revit documents available for standards extraction.
        /// </summary>
        public IReadOnlyList<RevitDocumentDescriptor> OpenDocuments { get; set; } = Array.Empty<RevitDocumentDescriptor>();

        /// <summary>
        /// Gets or sets the active document context.
        /// </summary>
        public ActiveDocumentContext ActiveDocument { get; set; } = new ActiveDocumentContext();
    }
}
