using System;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates.Models
{
    /// <summary>
    /// Tracks the summary results of a merge cluster execution for Step 6 JSON reporting.
    /// </summary>
    public class MergeExecutionReport
    {
        /// <summary>
        /// Gets or sets the name of the merge cluster.
        /// </summary>
        public string ClusterName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the count of instances swapped during the merge.
        /// </summary>
        public int InstancesSwappedCount { get; set; }

        /// <summary>
        /// Gets or sets the count of duplicate types purged.
        /// </summary>
        public int DuplicateTypesPurged { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the merge execution succeeded.
        /// </summary>
        public bool ExecutionSuccessStatus { get; set; }

        /// <summary>
        /// Gets or sets the error message if the execution failed.
        /// </summary>
        public string? ErrorMessage { get; set; }

        /// <summary>
        /// Gets or sets the itemized redirection telemetry captured during Alias Swapping for this cluster, if executed.
        /// </summary>
        public RedirectionResultModel? RedirectionResult { get; set; }

        /// <summary>
        /// Gets or sets the elapsed execution duration for this cluster.
        /// </summary>
        public TimeSpan Duration { get; set; }
    }
}
