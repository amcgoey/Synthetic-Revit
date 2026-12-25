using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Revit-free DTO capturing timing and item count for a named execution phase.
    /// </summary>
    public class ExecutionPhaseMetric
    {
        /// <summary>
        /// Gets or sets the display name of the execution phase.
        /// </summary>
        public string PhaseName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the number of items processed or swapped in this phase.
        /// </summary>
        public int SwappedCount { get; set; }

        /// <summary>
        /// Gets or sets the elapsed execution duration for this phase.
        /// </summary>
        public TimeSpan Duration { get; set; }
    }
}
