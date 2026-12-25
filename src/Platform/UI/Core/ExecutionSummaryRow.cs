namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Revit-free DTO representing a single row in the grouped execution summary grid.
    /// </summary>
    public class ExecutionSummaryRow
    {
        /// <summary>
        /// Gets or sets the group header key used to group rows in the summary view.
        /// </summary>
        public string GroupKey { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the category or class label for the item.
        /// </summary>
        public string Category { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the display name of the item.
        /// </summary>
        public string ItemName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the outcome action or status string used for status filtering.
        /// </summary>
        public string ActionOrStatus { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the detailed message or transformation summary.
        /// </summary>
        public string Details { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a concise summary of affected references or target metadata.
        /// </summary>
        public string ReferenceSummary { get; set; } = string.Empty;
    }
}
