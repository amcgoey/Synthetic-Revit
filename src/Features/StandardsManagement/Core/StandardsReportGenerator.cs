using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.StandardsManagement
{
    /// <summary>
    /// Utility class for generating standards reports.
    /// </summary>
    public static class StandardsReportGenerator
    {
        /// <summary>
        /// Generates a formatted markdown report from the summary log items.
        /// </summary>
        /// <param name="logItems">The list of import log items to summarize.</param>
        /// <returns>A markdown formatted string.</returns>
        public static string GenerateMarkdown(IEnumerable<ImportLogItem> logItems)
        {
            return GenerateMarkdown(logItems, null);
        }

        /// <summary>
        /// Generates a formatted markdown report from the summary log items and optional failure telemetry.
        /// </summary>
        /// <param name="logItems">The list of import log items to summarize.</param>
        /// <param name="failureReport">Optional failure processing report containing suppressed warnings and failure telemetry.</param>
        /// <returns>A markdown formatted string.</returns>
        public static string GenerateMarkdown(IEnumerable<ImportLogItem> logItems, FailureProcessingReport? failureReport)
        {
            if (logItems == null) throw new ArgumentNullException(nameof(logItems));

            var logList = logItems.ToList();
            int createdCount = logList.Count(item => item.Action == StandardsPipelineConstants.ActionCreated);
            int updatedCount = logList.Count(item => item.Action == StandardsPipelineConstants.ActionUpdated);
            int mergedAliasCount = logList.Count(item =>
                item.Action == StandardsPipelineConstants.ActionMergedAlias ||
                item.Action == StandardsPipelineConstants.ActionLegacyRenamed);
            int unchangedCount = logList.Count(item => item.Action == StandardsPipelineConstants.ActionUnchanged);
            int errorsCount = logList.Count(item =>
                item.Action == StandardsPipelineConstants.ActionFailed ||
                item.Action == StandardsPipelineConstants.ActionRolledBack ||
                item.Action == StandardsPipelineConstants.ActionSaveFailed ||
                item.Action == StandardsPipelineConstants.ActionAliasFail);

            var sb = new StringBuilder();
            sb.AppendLine("# Project Standards Consolidation Execution Report");
            sb.AppendLine();
            sb.AppendLine($"- **Date:** {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine();
            sb.AppendLine("## Summary Statistics");
            sb.AppendLine();
            sb.AppendLine("| Metric | Count |");
            sb.AppendLine("| :--- | :--- |");
            sb.AppendLine($"| **Elements Created** | {createdCount} |");
            sb.AppendLine($"| **Elements Updated** | {updatedCount} |");
            sb.AppendLine($"| **Elements Unchanged** | {unchangedCount} |");
            sb.AppendLine($"| **Aliases Merged** | {mergedAliasCount} |");
            sb.AppendLine($"| **Errors / Failed** | {errorsCount} |");
            if (failureReport != null && failureReport.Records.Count > 0)
            {
                sb.AppendLine($"| **Warnings / Failures Captured** | {failureReport.Records.Count} |");
            }
            sb.AppendLine();
            sb.AppendLine("## Detailed Execution Log");
            sb.AppendLine();
            sb.AppendLine("| Action | Class | Element Name | Details / Message |");
            sb.AppendLine("| :--- | :--- | :--- | :--- |");
            foreach (var item in logList)
            {
                string action = item.Action ?? string.Empty;
                string cls = item.Class ?? string.Empty;
                string name = (item.ElementName ?? string.Empty).Replace("|", "\\|");
                string msg = (item.Message ?? string.Empty).Replace("|", "\\|");
                sb.AppendLine($"| {action} | {cls} | {name} | {msg} |");
            }

            if (failureReport != null && failureReport.Records.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("## Failure & Warning Telemetry");
                sb.AppendLine();
                sb.AppendLine("| Severity | Action | Context | Description |");
                sb.AppendLine("| :--- | :--- | :--- | :--- |");
                foreach (FailureRecord record in failureReport.Records)
                {
                    string context = (record.ContextTag ?? string.Empty).Replace("|", "\\|");
                    string description = (record.DescriptionText ?? string.Empty).Replace("|", "\\|");
                    sb.AppendLine($"| {record.Severity} | {record.ActionTaken} | {context} | {description} |");
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Writes a markdown log file next to <paramref name="targetFilePath"/> when it exists.
        /// </summary>
        /// <param name="targetFilePath">The target file path alongside which the <c>.log.md</c> file is written.</param>
        /// <param name="generateMarkdown">Factory invoked to generate the markdown content when <paramref name="targetFilePath"/> exists.</param>
        /// <returns>The written log file path on success, or <see langword="null"/> otherwise.</returns>
        public static string? TryWriteMarkdownLog(string? targetFilePath, Func<string> generateMarkdown)
        {
            if (generateMarkdown == null) throw new ArgumentNullException(nameof(generateMarkdown));
            if (string.IsNullOrEmpty(targetFilePath) || !File.Exists(targetFilePath))
            {
                return null;
            }

            try
            {
                string markdown = generateMarkdown();
                string logPath = Path.ChangeExtension(targetFilePath, ".log.md");
                File.WriteAllText(logPath, markdown);
                return logPath;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error writing automatic Markdown log next to target path: {ex.Message}");
                Console.WriteLine($"Error writing automatic Markdown log next to target path: {ex.Message}");
                return null;
            }
        }
    }
}
