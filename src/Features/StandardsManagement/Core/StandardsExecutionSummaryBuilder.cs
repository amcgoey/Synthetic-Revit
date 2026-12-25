using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.StandardsManagement
{
    /// <summary>
    /// Pure-POCO builder projecting Standards Management execution outcomes, itemized alias-swapping
    /// redirection telemetry, and failure reports into a shared <see cref="ExecutionSummaryViewModel"/>.
    /// </summary>
    public static class StandardsExecutionSummaryBuilder
    {
        private const string StandardsExecutionLogGroup = "Standards Execution Log";

        private static readonly RedirectionPhase[] CanonicalPhases =
        {
            RedirectionPhase.InstanceAndTypeRemapping,
            RedirectionPhase.Parameters,
            RedirectionPhase.CategoryDefaultStyles,
            RedirectionPhase.CompoundStructures,
            RedirectionPhase.ViewCategoryOverrides,
            RedirectionPhase.ViewFilterAndElementOverrides
        };

        /// <summary>
        /// Builds a Revit-free <see cref="ExecutionSummaryViewModel"/> with exactly 5 KPI cards,
        /// grouped redirection rows, aggregated 6-phase metrics (when redirection telemetry is present),
        /// projected failure notices, and the preserved Standards Markdown export override.
        /// </summary>
        /// <param name="logItems">Mapped import log entries.</param>
        /// <param name="serializationResults">Raw serialization results supplying optional redirection telemetry.</param>
        /// <param name="failureReport">Optional failure processing report captured during execution.</param>
        /// <param name="fileDialogService">Optional file dialog service enabling Markdown export.</param>
        /// <returns>A configured <see cref="ExecutionSummaryViewModel"/>.</returns>
        public static ExecutionSummaryViewModel Build(
            IReadOnlyList<ImportLogItem> logItems,
            IReadOnlyList<SerializationResultModel> serializationResults,
            FailureProcessingReport? failureReport,
            IFileDialogService? fileDialogService)
        {
            if (logItems == null) throw new ArgumentNullException(nameof(logItems));
            if (serializationResults == null) throw new ArgumentNullException(nameof(serializationResults));

            IReadOnlyList<SummaryKpiCard> kpiCards = BuildKpiCards(logItems);
            List<ExecutionSummaryRow> rows = BuildRows(logItems, serializationResults, out int truncatedItemCount, out int totalRedirectsCount);
            List<ExecutionPhaseMetric> phaseMetrics = BuildPhaseMetrics(serializationResults);
            List<ExecutionFailureNotice> failureNotices = BuildFailureNotices(failureReport);
            string summaryText = BuildSummaryText(logItems.Count, totalRedirectsCount, failureNotices.Count);

            return new ExecutionSummaryViewModel(
                windowTitle: "Project Standards Execution Summary",
                headerTitle: "Project Standards Consolidation Summary",
                summaryText: summaryText,
                kpiCards: kpiCards,
                rows: rows,
                phaseMetrics: phaseMetrics,
                failureNotices: failureNotices,
                fileDialogService: fileDialogService,
                defaultFileName: ExecutionSummaryViewModel.DefaultExportFileName,
                markdownFormatter: _ => StandardsReportGenerator.GenerateMarkdown(logItems, failureReport),
                truncatedItemCount: truncatedItemCount);
        }

        private static IReadOnlyList<SummaryKpiCard> BuildKpiCards(IReadOnlyList<ImportLogItem> logItems)
        {
            int createdCount = 0;
            int updatedCount = 0;
            int unchangedCount = 0;
            int mergedAliasCount = 0;
            int errorsCount = 0;

            for (int i = 0; i < logItems.Count; i++)
            {
                string action = logItems[i].Action ?? string.Empty;
                if (action == StandardsPipelineConstants.ActionCreated)
                {
                    createdCount++;
                }
                else if (action == StandardsPipelineConstants.ActionUpdated)
                {
                    updatedCount++;
                }
                else if (action == StandardsPipelineConstants.ActionUnchanged)
                {
                    unchangedCount++;
                }
                else if (action == StandardsPipelineConstants.ActionMergedAlias ||
                         action == StandardsPipelineConstants.ActionLegacyRenamed)
                {
                    mergedAliasCount++;
                }
                else if (action == StandardsPipelineConstants.ActionFailed ||
                         action == StandardsPipelineConstants.ActionRolledBack ||
                         action == StandardsPipelineConstants.ActionSaveFailed ||
                         action == StandardsPipelineConstants.ActionAliasFail)
                {
                    errorsCount++;
                }
            }

            return new List<SummaryKpiCard>(5)
            {
                new SummaryKpiCard { Label = "Created", Value = createdCount, SemanticKind = "Success" },
                new SummaryKpiCard { Label = "Updated", Value = updatedCount, SemanticKind = "Info" },
                new SummaryKpiCard { Label = "Unchanged", Value = unchangedCount, SemanticKind = "Neutral" },
                new SummaryKpiCard { Label = "Merged Alias", Value = mergedAliasCount, SemanticKind = "Warning" },
                new SummaryKpiCard { Label = "Errors", Value = errorsCount, SemanticKind = "Error" }
            };
        }

        private static List<ExecutionSummaryRow> BuildRows(
            IReadOnlyList<ImportLogItem> logItems,
            IReadOnlyList<SerializationResultModel> serializationResults,
            out int truncatedItemCount,
            out int totalRedirectsCount)
        {
            var rows = new List<ExecutionSummaryRow>(logItems.Count);
            for (int i = 0; i < logItems.Count; i++)
            {
                ImportLogItem item = logItems[i];
                rows.Add(new ExecutionSummaryRow
                {
                    GroupKey = StandardsExecutionLogGroup,
                    Category = item.Class ?? string.Empty,
                    ItemName = item.ElementName ?? string.Empty,
                    ActionOrStatus = item.Action ?? string.Empty,
                    Details = item.Message ?? string.Empty,
                    ReferenceSummary = string.Empty
                });
            }

            truncatedItemCount = 0;
            totalRedirectsCount = 0;

            for (int i = 0; i < serializationResults.Count; i++)
            {
                RedirectionResultModel? redirection = serializationResults[i]?.RedirectionResult;
                if (redirection == null)
                {
                    continue;
                }

                truncatedItemCount += Math.Max(0, redirection.TruncatedItemCount);
                totalRedirectsCount += Math.Max(0, redirection.TotalRedirectsCount);

                if (redirection.Items == null)
                {
                    continue;
                }

                for (int j = 0; j < redirection.Items.Count; j++)
                {
                    RedirectionAuditItem auditItem = redirection.Items[j];
                    if (auditItem == null)
                    {
                        continue;
                    }

                    rows.Add(new ExecutionSummaryRow
                    {
                        GroupKey = $"Alias Swapping — {FormatPhaseName(auditItem.Phase)}",
                        Category = auditItem.TargetCategory ?? string.Empty,
                        ItemName = FormatAuditItemName(auditItem),
                        ActionOrStatus = auditItem.Status.ToString(),
                        Details = auditItem.Message ?? string.Empty,
                        ReferenceSummary = FormatReferenceSummary(auditItem)
                    });
                }
            }

            return rows;
        }

        private static List<ExecutionPhaseMetric> BuildPhaseMetrics(
            IReadOnlyList<SerializationResultModel> serializationResults)
        {
            bool hasRedirection = false;
            var swappedCounts = new int[CanonicalPhases.Length];
            var durationTicks = new long[CanonicalPhases.Length];

            for (int i = 0; i < serializationResults.Count; i++)
            {
                RedirectionResultModel? redirection = serializationResults[i]?.RedirectionResult;
                if (redirection == null)
                {
                    continue;
                }

                hasRedirection = true;
                if (redirection.PhaseMetrics == null)
                {
                    continue;
                }

                for (int j = 0; j < redirection.PhaseMetrics.Count; j++)
                {
                    RedirectionPhaseMetric metric = redirection.PhaseMetrics[j];
                    if (metric == null)
                    {
                        continue;
                    }

                    int phaseIndex = Array.IndexOf(CanonicalPhases, metric.Phase);
                    if (phaseIndex >= 0)
                    {
                        swappedCounts[phaseIndex] += metric.SwappedCount;
                        durationTicks[phaseIndex] += metric.Duration.Ticks;
                    }
                }
            }

            if (!hasRedirection)
            {
                return new List<ExecutionPhaseMetric>();
            }

            var aggregated = new List<ExecutionPhaseMetric>(CanonicalPhases.Length);
            for (int i = 0; i < CanonicalPhases.Length; i++)
            {
                aggregated.Add(new ExecutionPhaseMetric
                {
                    PhaseName = FormatPhaseName(CanonicalPhases[i]),
                    SwappedCount = swappedCounts[i],
                    Duration = TimeSpan.FromTicks(durationTicks[i])
                });
            }

            return aggregated;
        }

        private static List<ExecutionFailureNotice> BuildFailureNotices(FailureProcessingReport? failureReport)
        {
            var notices = new List<ExecutionFailureNotice>();
            if (failureReport?.Records == null)
            {
                return notices;
            }

            for (int i = 0; i < failureReport.Records.Count; i++)
            {
                FailureRecord record = failureReport.Records[i];
                if (record == null)
                {
                    continue;
                }

                string description = string.IsNullOrWhiteSpace(record.ContextTag)
                    ? (record.DescriptionText ?? string.Empty)
                    : $"[{record.ContextTag}] {record.DescriptionText}";

                string elementIdsDisplay = record.FailingElementIds != null && record.FailingElementIds.Count > 0
                    ? string.Join(", ", record.FailingElementIds)
                    : string.Empty;

                notices.Add(new ExecutionFailureNotice
                {
                    Severity = record.Severity.ToString(),
                    Description = description,
                    ActionTaken = record.ActionTaken.ToString(),
                    ElementIdsDisplay = elementIdsDisplay
                });
            }

            return notices;
        }

        private static string BuildSummaryText(int logItemCount, int totalRedirectsCount, int warningCount)
        {
            var parts = new List<string>
            {
                $"{logItemCount} item(s) processed"
            };

            if (totalRedirectsCount > 0)
            {
                parts.Add($"{totalRedirectsCount} alias reference(s) redirected");
            }

            if (warningCount > 0)
            {
                parts.Add($"{warningCount} warning/failure notice(s) captured");
            }

            return string.Join(" · ", parts);
        }

        private static string FormatAuditItemName(RedirectionAuditItem auditItem)
        {
            if (!string.IsNullOrWhiteSpace(auditItem.ReferenceLocation))
            {
                return auditItem.ReferenceLocation;
            }

            return auditItem.TargetElementId ?? string.Empty;
        }

        private static string FormatReferenceSummary(RedirectionAuditItem auditItem)
        {
            string target = string.IsNullOrWhiteSpace(auditItem.TargetElementId)
                ? string.Empty
                : $"#{auditItem.TargetElementId}";

            string mapping = (!string.IsNullOrWhiteSpace(auditItem.OldId) || !string.IsNullOrWhiteSpace(auditItem.NewId))
                ? $"{auditItem.OldId} -> {auditItem.NewId}"
                : string.Empty;

            if (target.Length > 0 && mapping.Length > 0)
            {
                return $"{target}: {mapping}";
            }

            return target.Length > 0 ? target : mapping;
        }

        private static string FormatPhaseName(RedirectionPhase phase)
        {
            switch (phase)
            {
                case RedirectionPhase.InstanceAndTypeRemapping:
                    return "Instance & Type Remapping";
                case RedirectionPhase.Parameters:
                    return "Parameters";
                case RedirectionPhase.CategoryDefaultStyles:
                    return "Category Default Styles";
                case RedirectionPhase.CompoundStructures:
                    return "Compound Structures";
                case RedirectionPhase.ViewCategoryOverrides:
                    return "View Category Overrides";
                case RedirectionPhase.ViewFilterAndElementOverrides:
                    return "View Filter & Element Overrides";
                default:
                    return phase.ToString();
            }
        }
    }
}
