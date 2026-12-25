namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Revit-free summary DTO describing a warning or failure captured during an execution run.
    /// </summary>
    public class ExecutionFailureNotice
    {
        /// <summary>
        /// Gets or sets the severity label (for example <c>"Warning"</c> or <c>"Error"</c>).
        /// </summary>
        public string Severity { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the human-readable description of the warning or failure.
        /// </summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the action taken by the failure processor (for example <c>"Deleted"</c> or <c>"RolledBack"</c>).
        /// </summary>
        public string ActionTaken { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a pre-formatted display string of affected element IDs.
        /// </summary>
        public string ElementIdsDisplay { get; set; } = string.Empty;
    }
}
