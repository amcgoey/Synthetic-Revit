using System;
using System.Collections.Generic;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Snapshot of active-document reference lists and default category overrides
    /// for parameter and nested data editing in <c>Synthetic.Core</c>.
    /// </summary>
    public sealed class StandardsEditorCatalogSnapshot
    {
        /// <summary>
        /// Gets or sets the active document context at the time of harvest.
        /// </summary>
        public ActiveDocumentContext ActiveDocument { get; set; } = new ActiveDocumentContext();

        /// <summary>
        /// Gets or sets the distinct material names available in the active document.
        /// </summary>
        public IReadOnlyList<string> AvailableMaterials { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the distinct fill pattern names available in the active document.
        /// </summary>
        public IReadOnlyList<string> AvailablePatterns { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the distinct line pattern names available in the active document.
        /// </summary>
        public IReadOnlyList<string> AvailableLinePatterns { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets the default visibility-graphics override descriptors for UI-visible categories and subcategories.
        /// </summary>
        public IReadOnlyList<CategoryGraphicOverridesModel> DefaultCategoryOverrides { get; set; } = Array.Empty<CategoryGraphicOverridesModel>();

        /// <summary>
        /// Gets or sets active-document element reference names keyed by Revit class full name.
        /// </summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> ElementReferenceNamesByClass { get; set; } =
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
    }
}
