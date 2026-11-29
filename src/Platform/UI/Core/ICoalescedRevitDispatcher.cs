using System;
using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Typed, coalescing dispatcher that marshals operations onto Revit's main thread and returns outcomes on the UI thread.
    /// </summary>
    /// <typeparam name="TAdapter">The slice adapter interface bound per Revit turn.</typeparam>
    public interface ICoalescedRevitDispatcher<out TAdapter>
    {
        /// <summary>
        /// Gets a value indicating whether a turn is currently executing or queued.
        /// </summary>
        bool IsBusy { get; }

        /// <summary>
        /// Raised when <see cref="IsBusy"/> changes.
        /// </summary>
        event EventHandler? IsBusyChanged;

        /// <summary>
        /// Cancels the active turn's <see cref="CancellationToken"/> and drains any unstarted pending slot as cancelled.
        /// </summary>
        void CancelCurrent();

        /// <summary>
        /// Dispatches an operation to run on the Revit main thread.
        /// </summary>
        /// <typeparam name="TRequest">The immutable request payload type.</typeparam>
        /// <typeparam name="TOutcome">The operation result type.</typeparam>
        /// <param name="request">The request payload passed to <paramref name="operation"/>.</param>
        /// <param name="operation">The operation to execute against <typeparamref name="TAdapter"/>.</param>
        /// <param name="mode">The concurrency/coalescing mode for this dispatch.</param>
        /// <param name="progress">Optional progress reporter.</param>
        /// <returns>A task resolving to the immutable <see cref="RevitDispatchOutcome{TOutcome}"/>.</returns>
        Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
            TRequest request,
            Func<TAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
            RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
            IProgress<ProgressState>? progress = null);
    }
}
