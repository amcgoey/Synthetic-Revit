using System;
using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Convenience extension methods for <see cref="ICoalescedRevitDispatcher{TAdapter}"/>.
    /// </summary>
    public static class CoalescedRevitDispatcherExtensions
    {
        /// <summary>
        /// Dispatches a parameterless operation without a request payload or progress reporter.
        /// </summary>
        /// <typeparam name="TAdapter">The slice adapter interface type.</typeparam>
        /// <typeparam name="TOutcome">The operation result type.</typeparam>
        /// <param name="dispatcher">The target dispatcher.</param>
        /// <param name="operation">The parameterless operation to execute.</param>
        /// <param name="mode">The concurrency/coalescing mode for this dispatch.</param>
        /// <returns>A task resolving to the immutable <see cref="RevitDispatchOutcome{TOutcome}"/>.</returns>
        public static Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TAdapter, TOutcome>(
            this ICoalescedRevitDispatcher<TAdapter> dispatcher,
            Func<TAdapter, CancellationToken, TOutcome> operation,
            RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy)
        {
            if (dispatcher == null) throw new ArgumentNullException(nameof(dispatcher));
            if (operation == null) throw new ArgumentNullException(nameof(operation));

            return dispatcher.DispatchAsync<object?, TOutcome>(
                null,
                (adapter, _, ct, _) => operation(adapter, ct),
                mode,
                progress: null);
        }
    }
}
