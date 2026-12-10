namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Pure POCO descriptor for an open Revit document in the current session.
    /// </summary>
    public sealed class RevitDocumentDescriptor
    {
        /// <summary>
        /// Gets or sets the deterministic session-scoped document key.
        /// </summary>
        public string DocumentKey { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the document title.
        /// </summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the document file path, if saved.
        /// </summary>
        public string PathName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether the document is a family document.
        /// </summary>
        public bool IsFamilyDocument { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the document is the active Revit document.
        /// </summary>
        public bool IsActive { get; set; }
    }
}
