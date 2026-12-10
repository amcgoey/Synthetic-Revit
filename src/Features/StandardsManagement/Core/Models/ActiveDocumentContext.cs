using System;
using System.Collections.Generic;
using Synthetic.Features.StandardsManagement.Settings;

namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Pure POCO snapshot of the active Revit document's standards settings, protected paths, and default save location.
    /// </summary>
    public sealed class ActiveDocumentContext
    {
        /// <summary>
        /// Gets or sets the session-scoped key of the active document, or empty if no document is active.
        /// </summary>
        public string DocumentKey { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the active document's <see cref="StandardsSettings"/>, if available.
        /// </summary>
        public StandardsSettings? StandardsSettings { get; set; }

        /// <summary>
        /// Gets or sets the list of protected standards file paths requiring overwrite guardrails.
        /// </summary>
        public IReadOnlyList<string> ProtectedPaths { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the resolved default JSON save file path for the active document or session.
        /// </summary>
        public string DefaultSaveFilePath { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether an active Revit document is present.
        /// </summary>
        public bool HasActiveDocument { get; set; }
    }
}
