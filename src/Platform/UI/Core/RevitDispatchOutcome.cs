namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Immutable outcome envelope returned by <see cref="ICoalescedRevitDispatcher{TAdapter}"/>.
    /// </summary>
    /// <typeparam name="TOutcome">The result payload type on success.</typeparam>
    public sealed class RevitDispatchOutcome<TOutcome>
    {
        private RevitDispatchOutcome(DispatchStatus status, TOutcome? value, string? errorMessage)
        {
            Status = status;
            Value = value;
            ErrorMessage = errorMessage;
        }

        /// <summary>
        /// Gets the terminal status of the dispatch.
        /// </summary>
        public DispatchStatus Status { get; }

        /// <summary>
        /// Gets the result value when <see cref="Status"/> is <see cref="DispatchStatus.Succeeded"/>; otherwise default.
        /// </summary>
        public TOutcome? Value { get; }

        /// <summary>
        /// Gets the diagnostic error message for non-success outcomes, if available.
        /// </summary>
        public string? ErrorMessage { get; }

        /// <summary>
        /// Gets a value indicating whether the dispatch succeeded.
        /// </summary>
        public bool IsSuccess => Status == DispatchStatus.Succeeded;

        /// <summary>
        /// Creates a successful dispatch outcome.
        /// </summary>
        /// <param name="value">The operation result.</param>
        /// <returns>An immutable outcome with <see cref="DispatchStatus.Succeeded"/>.</returns>
        public static RevitDispatchOutcome<TOutcome> Succeeded(TOutcome value)
        {
            return new RevitDispatchOutcome<TOutcome>(DispatchStatus.Succeeded, value, null);
        }

        /// <summary>
        /// Creates a non-success dispatch outcome.
        /// </summary>
        /// <param name="status">The non-success terminal status.</param>
        /// <param name="errorMessage">Optional diagnostic error message.</param>
        /// <returns>An immutable outcome with the specified <paramref name="status"/>.</returns>
        public static RevitDispatchOutcome<TOutcome> Failed(DispatchStatus status, string? errorMessage = null)
        {
            return new RevitDispatchOutcome<TOutcome>(status, default, errorMessage);
        }
    }
}
