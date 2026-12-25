namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Outcome status for an individual redirection audit entry.
    /// </summary>
    public enum RedirectionItemStatus
    {
        /// <summary>
        /// Reference redirection succeeded and committed.
        /// </summary>
        Swapped,

        /// <summary>
        /// Reference redirection encountered a non-fatal warning.
        /// </summary>
        Warning,

        /// <summary>
        /// Reference redirection failed and was not committed.
        /// </summary>
        Failed
    }
}
