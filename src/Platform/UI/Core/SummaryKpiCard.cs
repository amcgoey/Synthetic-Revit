namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Revit-free DTO representing a single KPI card displayed in <c>ExecutionSummaryWindow</c>.
    /// </summary>
    public class SummaryKpiCard
    {
        /// <summary>
        /// Gets or sets the short label rendered beneath the KPI value.
        /// </summary>
        public string Label { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the numeric value rendered on the KPI card.
        /// </summary>
        public int Value { get; set; }

        /// <summary>
        /// Gets or sets the semantic styling hint (<c>"Neutral"</c>, <c>"Success"</c>,
        /// <c>"Warning"</c>, <c>"Error"</c>, or <c>"Info"</c>).
        /// </summary>
        public string SemanticKind { get; set; } = "Neutral";
    }
}
