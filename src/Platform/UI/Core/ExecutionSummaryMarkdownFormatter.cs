using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Default Markdown report formatter for <see cref="ExecutionSummaryViewModel"/>.
    /// </summary>
    public static class ExecutionSummaryMarkdownFormatter
    {
        /// <summary>
        /// Formats the execution summary ViewModel into a structured Markdown report.
        /// </summary>
        /// <param name="viewModel">The execution summary ViewModel to format.</param>
        /// <returns>A Markdown document string.</returns>
        public static string Format(ExecutionSummaryViewModel viewModel)
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            var sb = new StringBuilder();
            string title = !string.IsNullOrWhiteSpace(viewModel.HeaderTitle)
                ? viewModel.HeaderTitle
                : (!string.IsNullOrWhiteSpace(viewModel.WindowTitle) ? viewModel.WindowTitle : "Execution Summary");

            sb.AppendLine($"# {title}");
            sb.AppendLine();

            if (!string.IsNullOrWhiteSpace(viewModel.SummaryText))
            {
                sb.AppendLine(viewModel.SummaryText);
                sb.AppendLine();
            }

            if (viewModel.HasTruncatedNotice)
            {
                sb.AppendLine($"> **Note:** {EscapeCell(viewModel.TruncatedNotice)}");
                sb.AppendLine();
            }

            if (viewModel.KpiCards.Count > 0)
            {
                sb.AppendLine("## Summary");
                sb.AppendLine();
                sb.AppendLine("| Metric | Value |");
                sb.AppendLine("| :--- | ---: |");
                foreach (SummaryKpiCard card in viewModel.KpiCards)
                {
                    sb.AppendLine($"| {EscapeCell(card.Label)} | {card.Value} |");
                }
                sb.AppendLine();
            }

            if (viewModel.PhaseMetrics.Count > 0)
            {
                sb.AppendLine("## Phase Timings");
                sb.AppendLine();
                sb.AppendLine("| Phase | Swapped | Duration |");
                sb.AppendLine("| :--- | ---: | ---: |");
                foreach (ExecutionPhaseMetric metric in viewModel.PhaseMetrics)
                {
                    sb.AppendLine($"| {EscapeCell(metric.PhaseName)} | {metric.SwappedCount} | {FormatDuration(metric.Duration)} |");
                }
                sb.AppendLine();
            }

            if (viewModel.Rows.Count > 0)
            {
                sb.AppendLine("## Details");
                sb.AppendLine();
                foreach (IGrouping<string, ExecutionSummaryRow> group in viewModel.Rows.GroupBy(
                    r => r.GroupKey ?? string.Empty,
                    StringComparer.OrdinalIgnoreCase))
                {
                    string heading = string.IsNullOrWhiteSpace(group.Key) ? "General" : group.Key;
                    sb.AppendLine($"### {heading}");
                    sb.AppendLine();
                    sb.AppendLine("| Category | Item | Action / Status | Details | References |");
                    sb.AppendLine("| :--- | :--- | :--- | :--- | :--- |");
                    foreach (ExecutionSummaryRow row in group)
                    {
                        sb.AppendLine(
                            $"| {EscapeCell(row.Category)} | {EscapeCell(row.ItemName)} | {EscapeCell(row.ActionOrStatus)} | {EscapeCell(row.Details)} | {EscapeCell(row.ReferenceSummary)} |");
                    }
                    sb.AppendLine();
                }
            }

            if (viewModel.FailureNotices.Count > 0)
            {
                sb.AppendLine("## Warnings & Failures");
                sb.AppendLine();
                sb.AppendLine("| Severity | Action Taken | Element IDs | Description |");
                sb.AppendLine("| :--- | :--- | :--- | :--- |");
                foreach (ExecutionFailureNotice notice in viewModel.FailureNotices)
                {
                    sb.AppendLine(
                        $"| {EscapeCell(notice.Severity)} | {EscapeCell(notice.ActionTaken)} | {EscapeCell(notice.ElementIdsDisplay)} | {EscapeCell(notice.Description)} |");
                }
                sb.AppendLine();
            }

            if (viewModel.Rows.Count == 0 && viewModel.PhaseMetrics.Count == 0 && viewModel.FailureNotices.Count == 0)
            {
                sb.AppendLine("_No items recorded._");
                sb.AppendLine();
            }

            return sb.ToString();
        }

        internal static string FormatDuration(TimeSpan duration)
        {
            if (duration.TotalMilliseconds >= 1000.0)
            {
                return $"{duration.TotalSeconds:F2} s";
            }

            return $"{duration.TotalMilliseconds:F1} ms";
        }

        private static string EscapeCell(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value!
                .Replace("\r\n", " ")
                .Replace("\n", " ")
                .Replace("\r", " ")
                .Replace("|", "\\|");
        }
    }
}
