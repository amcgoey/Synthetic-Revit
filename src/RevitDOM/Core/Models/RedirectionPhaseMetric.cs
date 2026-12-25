using System;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Captures aggregate swap count and elapsed duration for a single <see cref="RedirectionPhase"/>.
    /// </summary>
    public class RedirectionPhaseMetric
    {
        /// <summary>
        /// Gets or sets the redirection phase this metric describes.
        /// </summary>
        public RedirectionPhase Phase { get; set; }

        /// <summary>
        /// Gets or sets the number of committed redirections performed during this phase.
        /// </summary>
        public int SwappedCount { get; set; }

        /// <summary>
        /// Gets or sets the elapsed wall-clock duration spent in this phase.
        /// </summary>
        public TimeSpan Duration { get; set; }
    }
}
