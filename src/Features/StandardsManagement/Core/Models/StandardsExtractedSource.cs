using System;
using System.Collections.Generic;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Extracted standards payload for a single Revit source document.
    /// </summary>
    public sealed class StandardsExtractedSource
    {
        /// <summary>
        /// Gets or sets the session-scoped document key.
        /// </summary>
        public string DocumentKey { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the display name for the source tab.
        /// </summary>
        public string DisplayName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the source path or identifier.
        /// </summary>
        public string SourcePath { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the pure POCO element models extracted from the document.
        /// </summary>
        public IReadOnlyList<ElementModel> Elements { get; set; } = Array.Empty<ElementModel>();
    }
}
