using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.MergeDuplicates.Models
{
    /// <summary>
    /// Typed outcome object returned by <c>IMergeDuplicatesAdapter.ExecuteMergePlan</c>.
    /// </summary>
    public sealed class MergeBatchOutcome
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="MergeBatchOutcome"/> class.
        /// </summary>
        public MergeBatchOutcome(
            bool succeeded,
            bool wasCancelled,
            IReadOnlyList<string> succeededClusterKeys,
            IReadOnlyList<MergeExecutionReport> clusterReports,
            IReadOnlyList<FailureRecord> failureRecords,
            string? step6LogPath,
            string? deletionErrorLogPath,
            string? errorMessage = null)
        {
            Succeeded = succeeded;
            WasCancelled = wasCancelled;
            SucceededClusterKeys = (succeededClusterKeys ?? Array.Empty<string>()).ToList().AsReadOnly();
            ClusterReports = (clusterReports ?? Array.Empty<MergeExecutionReport>()).ToList().AsReadOnly();
            FailureRecords = (failureRecords ?? Array.Empty<FailureRecord>()).ToList().AsReadOnly();
            Step6LogPath = step6LogPath;
            DeletionErrorLogPath = deletionErrorLogPath;
            ErrorMessage = errorMessage;
        }

        /// <summary>
        /// Gets a value indicating whether the batch completed without cancellation or cluster errors.
        /// </summary>
        public bool Succeeded { get; }

        /// <summary>
        /// Gets a value indicating whether the batch was cancelled and rolled back.
        /// </summary>
        public bool WasCancelled { get; }

        /// <summary>
        /// Gets the keys of clusters that committed cleanly and may be removed from the caller's queue.
        /// Empty when the batch was cancelled or rolled back.
        /// </summary>
        public IReadOnlyList<string> SucceededClusterKeys { get; }

        /// <summary>
        /// Gets the per-cluster execution reports.
        /// </summary>
        public IReadOnlyList<MergeExecutionReport> ClusterReports { get; }

        /// <summary>
        /// Gets the Revit failure records captured during the batch.
        /// </summary>
        public IReadOnlyList<FailureRecord> FailureRecords { get; }

        /// <summary>
        /// Gets the path to the written Step 6 JSON report file, if written.
        /// </summary>
        public string? Step6LogPath { get; }

        /// <summary>
        /// Gets the path to the deletion error log file, if any deletion error was logged.
        /// </summary>
        public string? DeletionErrorLogPath { get; }

        /// <summary>
        /// Gets the batch-level error message, if any.
        /// </summary>
        public string? ErrorMessage { get; }
    }
}
