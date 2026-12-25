using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates
{
    /// <summary>
    /// Pure POCO builder projecting a <see cref="MergeBatchOutcome"/> into the shared
    /// Revit-free <see cref="ExecutionSummaryViewModel"/>.
    /// </summary>
    public static class MergeExecutionSummaryBuilder
    {
        /// <summary>
        /// Default Markdown export file name for duplicate-merge summaries.
        /// </summary>
        public const string DefaultExportFileName = "MergeDuplicatesSummary.md";

        private static readonly (RedirectionPhase Phase, string DisplayName)[] CanonicalPhases =
        {
            (RedirectionPhase.InstanceAndTypeRemapping, "Instance & Type Remapping"),
            (RedirectionPhase.Parameters, "Parameters"),
            (RedirectionPhase.CategoryDefaultStyles, "Category Default Styles"),
            (RedirectionPhase.CompoundStructures, "Compound Structures"),
            (RedirectionPhase.ViewCategoryOverrides, "View Category Overrides"),
            (RedirectionPhase.ViewFilterAndElementOverrides, "View Filter & Element Overrides")
        };

        /// <summary>
        /// Projects the specified <paramref name="outcome"/> into an <see cref="ExecutionSummaryViewModel"/>
        /// using the default <see cref="ExecutionSummaryMarkdownFormatter"/>.
        /// </summary>
        /// <param name="outcome">The merge batch execution outcome.</param>
        /// <param name="fileDialogService">Optional file dialog service enabling Markdown export.</param>
        /// <param name="writeFileAction">Optional file writer delegate for headless testing.</param>
        /// <returns>A populated <see cref="ExecutionSummaryViewModel"/>.</returns>
        public static ExecutionSummaryViewModel Build(
            MergeBatchOutcome outcome,
            IFileDialogService? fileDialogService = null,
            Action<string, string>? writeFileAction = null)
        {
            if (outcome == null)
            {
                throw new ArgumentNullException(nameof(outcome));
            }

            IReadOnlyList<MergeExecutionReport> reports = outcome.ClusterReports ?? Array.Empty<MergeExecutionReport>();
            int totalClusters = reports.Count;
            int succeededCount = 0;
            int failedCount = 0;
            int totalInstancesSwapped = 0;
            int totalTypesPurged = 0;
            long totalClusterDurationTicks = 0;
            int totalTruncatedCount = 0;
            int remainingSwappedBudget = RedirectionResultModel.DefaultMaxItems;
            bool hasAnyRedirectionResult = false;

            var phaseCounts = new int[CanonicalPhases.Length];
            var phaseDurationTicks = new long[CanonicalPhases.Length];
            var rows = new List<ExecutionSummaryRow>();

            for (int i = 0; i < reports.Count; i++)
            {
                MergeExecutionReport report = reports[i];
                if (report == null)
                {
                    continue;
                }

                if (report.ExecutionSuccessStatus)
                {
                    succeededCount++;
                }
                else
                {
                    failedCount++;
                }

                totalInstancesSwapped += report.InstancesSwappedCount;
                totalTypesPurged += report.DuplicateTypesPurged;

                TimeSpan effectiveDuration = report.Duration > TimeSpan.Zero
                    ? report.Duration
                    : (report.RedirectionResult?.TotalDuration ?? TimeSpan.Zero);
                if (effectiveDuration > TimeSpan.Zero)
                {
                    totalClusterDurationTicks += effectiveDuration.Ticks;
                }

                string groupKey = string.IsNullOrWhiteSpace(report.ClusterName)
                    ? "Unnamed Cluster"
                    : report.ClusterName;

                string clusterDetails = !string.IsNullOrWhiteSpace(report.ErrorMessage)
                    ? report.ErrorMessage!
                    : $"{report.InstancesSwappedCount} instance(s) swapped, {report.DuplicateTypesPurged} type(s) purged.";

                rows.Add(new ExecutionSummaryRow
                {
                    GroupKey = groupKey,
                    Category = "Cluster",
                    ItemName = groupKey,
                    ActionOrStatus = report.ExecutionSuccessStatus ? "Merged" : "Failed",
                    Details = clusterDetails,
                    ReferenceSummary = FormatDuration(effectiveDuration)
                });

                RedirectionResultModel? redirection = report.RedirectionResult;
                if (redirection == null)
                {
                    continue;
                }

                hasAnyRedirectionResult = true;
                if (redirection.TruncatedItemCount > 0)
                {
                    totalTruncatedCount += redirection.TruncatedItemCount;
                }

                AccumulatePhaseMetrics(redirection, phaseCounts, phaseDurationTicks);
                AppendAuditRows(groupKey, redirection, rows, ref remainingSwappedBudget, ref totalTruncatedCount);
            }

            List<ExecutionPhaseMetric>? phaseMetrics = hasAnyRedirectionResult
                ? BuildPhaseMetrics(phaseCounts, phaseDurationTicks)
                : null;

            List<ExecutionFailureNotice> failureNotices = BuildFailureNotices(outcome.FailureRecords);

            var kpiCards = new List<SummaryKpiCard>(5)
            {
                new SummaryKpiCard { Label = "Clusters", Value = totalClusters, SemanticKind = "Neutral" },
                new SummaryKpiCard { Label = "Succeeded", Value = succeededCount, SemanticKind = succeededCount > 0 ? "Success" : "Neutral" },
                new SummaryKpiCard { Label = "Instances", Value = totalInstancesSwapped, SemanticKind = totalInstancesSwapped > 0 ? "Info" : "Neutral" },
                new SummaryKpiCard { Label = "Types Purged", Value = totalTypesPurged, SemanticKind = totalTypesPurged > 0 ? "Success" : "Neutral" },
                new SummaryKpiCard { Label = "Failed", Value = failedCount, SemanticKind = failedCount > 0 ? "Error" : "Neutral" }
            };

            string windowTitle;
            string headerTitle;
            string summaryText;
            TimeSpan totalClusterDuration = TimeSpan.FromTicks(totalClusterDurationTicks);

            if (outcome.WasCancelled)
            {
                windowTitle = "Merge Cancelled";
                headerTitle = "Merge Cancelled & Rolled Back";
                summaryText = !string.IsNullOrWhiteSpace(outcome.ErrorMessage)
                    ? outcome.ErrorMessage!
                    : "Merge was cancelled and all changes were rolled back.";
            }
            else if (outcome.Succeeded)
            {
                windowTitle = "Merge Execution Summary";
                headerTitle = "Merge Complete";
                summaryText = totalClusters == 0
                    ? "No duplicate clusters were processed."
                    : totalClusterDuration > TimeSpan.Zero
                        ? $"Merged {totalClusters} cluster(s) in {FormatDuration(totalClusterDuration)}."
                        : $"Merged {totalClusters} cluster(s).";
            }
            else
            {
                windowTitle = "Merge Execution Summary";
                headerTitle = "Merge Completed with Errors";
                summaryText = $"Merged {succeededCount} of {totalClusters} cluster(s) ({failedCount} failed).";
                if (!string.IsNullOrWhiteSpace(outcome.ErrorMessage))
                {
                    summaryText = $"{summaryText} {outcome.ErrorMessage}";
                }
            }

            if (!string.IsNullOrWhiteSpace(outcome.Step6LogPath))
            {
                summaryText = $"{summaryText} Report: {outcome.Step6LogPath}";
            }

            return new ExecutionSummaryViewModel(
                windowTitle: windowTitle,
                headerTitle: headerTitle,
                summaryText: summaryText,
                kpiCards: kpiCards,
                rows: rows,
                phaseMetrics: phaseMetrics,
                failureNotices: failureNotices,
                fileDialogService: fileDialogService,
                defaultFileName: DefaultExportFileName,
                markdownFormatter: null,
                writeFileAction: writeFileAction,
                truncatedItemCount: totalTruncatedCount);
        }

        private static void AccumulatePhaseMetrics(
            RedirectionResultModel redirection,
            int[] phaseCounts,
            long[] phaseDurationTicks)
        {
            if (redirection.PhaseMetrics == null)
            {
                return;
            }

            for (int i = 0; i < redirection.PhaseMetrics.Count; i++)
            {
                RedirectionPhaseMetric metric = redirection.PhaseMetrics[i];
                if (metric == null)
                {
                    continue;
                }

                int index = GetPhaseIndex(metric.Phase);
                if (index < 0)
                {
                    continue;
                }

                phaseCounts[index] += metric.SwappedCount;
                if (metric.Duration > TimeSpan.Zero)
                {
                    phaseDurationTicks[index] += metric.Duration.Ticks;
                }
            }
        }

        private static List<ExecutionPhaseMetric> BuildPhaseMetrics(int[] phaseCounts, long[] phaseDurationTicks)
        {
            var metrics = new List<ExecutionPhaseMetric>(CanonicalPhases.Length);
            for (int i = 0; i < CanonicalPhases.Length; i++)
            {
                metrics.Add(new ExecutionPhaseMetric
                {
                    PhaseName = CanonicalPhases[i].DisplayName,
                    SwappedCount = phaseCounts[i],
                    Duration = TimeSpan.FromTicks(phaseDurationTicks[i])
                });
            }

            return metrics;
        }

        private static void AppendAuditRows(
            string groupKey,
            RedirectionResultModel redirection,
            List<ExecutionSummaryRow> rows,
            ref int remainingSwappedBudget,
            ref int totalTruncatedCount)
        {
            if (redirection.Items == null || redirection.Items.Count == 0)
            {
                return;
            }

            for (int i = 0; i < redirection.Items.Count; i++)
            {
                RedirectionAuditItem item = redirection.Items[i];
                if (item == null)
                {
                    continue;
                }

                bool isAlert = item.Status == RedirectionItemStatus.Warning ||
                               item.Status == RedirectionItemStatus.Failed;

                if (!isAlert)
                {
                    if (remainingSwappedBudget <= 0)
                    {
                        totalTruncatedCount++;
                        continue;
                    }

                    remainingSwappedBudget--;
                }

                rows.Add(new ExecutionSummaryRow
                {
                    GroupKey = groupKey,
                    Category = item.TargetCategory ?? string.Empty,
                    ItemName = !string.IsNullOrWhiteSpace(item.ReferenceLocation)
                        ? item.ReferenceLocation
                        : (item.TargetElementId ?? string.Empty),
                    ActionOrStatus = item.Status.ToString(),
                    Details = item.Message ?? string.Empty,
                    ReferenceSummary = FormatReferenceSummary(item)
                });
            }
        }

        private static List<ExecutionFailureNotice> BuildFailureNotices(IReadOnlyList<FailureRecord>? records)
        {
            if (records == null || records.Count == 0)
            {
                return new List<ExecutionFailureNotice>();
            }

            var notices = new List<ExecutionFailureNotice>(records.Count);
            for (int i = 0; i < records.Count; i++)
            {
                FailureRecord record = records[i];
                if (record == null)
                {
                    continue;
                }

                string description = string.IsNullOrWhiteSpace(record.ContextTag)
                    ? (record.DescriptionText ?? string.Empty)
                    : $"[{record.ContextTag}] {record.DescriptionText}";

                string elementIds = record.FailingElementIds != null && record.FailingElementIds.Count > 0
                    ? string.Join(", ", record.FailingElementIds)
                    : string.Empty;

                notices.Add(new ExecutionFailureNotice
                {
                    Severity = record.Severity.ToString(),
                    Description = description,
                    ActionTaken = record.ActionTaken.ToString(),
                    ElementIdsDisplay = elementIds
                });
            }

            return notices;
        }

        private static int GetPhaseIndex(RedirectionPhase phase)
        {
            for (int i = 0; i < CanonicalPhases.Length; i++)
            {
                if (CanonicalPhases[i].Phase == phase)
                {
                    return i;
                }
            }

            return -1;
        }

        private static string FormatReferenceSummary(RedirectionAuditItem item)
        {
            bool hasTarget = !string.IsNullOrWhiteSpace(item.TargetElementId);
            bool hasOld = !string.IsNullOrWhiteSpace(item.OldId);
            bool hasNew = !string.IsNullOrWhiteSpace(item.NewId);

            if (hasOld && hasNew && hasTarget)
            {
                return $"El {item.TargetElementId}: {item.OldId} -> {item.NewId}";
            }

            if (hasOld && hasNew)
            {
                return $"{item.OldId} -> {item.NewId}";
            }

            return hasTarget ? $"El {item.TargetElementId}" : string.Empty;
        }

        private static string FormatDuration(TimeSpan duration)
        {
            if (duration.TotalMilliseconds >= 1000.0)
            {
                return $"{duration.TotalSeconds:F2} s";
            }

            return $"{duration.TotalMilliseconds:F1} ms";
        }
    }
}
