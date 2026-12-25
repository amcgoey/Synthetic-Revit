namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Controls the level of itemized audit detail captured during element reference redirection.
    /// </summary>
    public enum RedirectionDetailLevel
    {
        /// <summary>
        /// Captures aggregate counts, phase timings, and warning/failure audit entries only.
        /// </summary>
        SummaryOnly = 0,

        /// <summary>
        /// Captures aggregate counts, phase timings, all warning/failure entries, and bounded swapped audit entries.
        /// </summary>
        Itemized = 1
    }
}
