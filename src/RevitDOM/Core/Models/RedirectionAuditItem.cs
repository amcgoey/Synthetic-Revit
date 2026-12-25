namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Revit-free audit log entry describing a single reference redirection attempt.
    /// </summary>
    public class RedirectionAuditItem
    {
        /// <summary>
        /// Gets or sets the target element ID formatted as a string via <c>BuiltInIdHelper.GetIdValue</c>.
        /// </summary>
        public string TargetElementId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the display category name of the target element.
        /// </summary>
        public string TargetCategory { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the location of the redirected reference (for example, parameter, layer, or override slot).
        /// </summary>
        public string ReferenceLocation { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the old element ID formatted as a string.
        /// </summary>
        public string OldId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the new element ID formatted as a string.
        /// </summary>
        public string NewId { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the redirection phase during which the entry was recorded.
        /// </summary>
        public RedirectionPhase Phase { get; set; }

        /// <summary>
        /// Gets or sets the outcome status of the redirection attempt.
        /// </summary>
        public RedirectionItemStatus Status { get; set; }

        /// <summary>
        /// Gets or sets a human-readable message describing the redirection outcome or error.
        /// </summary>
        public string Message { get; set; } = string.Empty;
    }
}
