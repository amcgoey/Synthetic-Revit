using System;
using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Base class in <c>Synthetic.Core</c> bridging <see cref="ICoalescedRevitDispatcher{TAdapter}"/>
    /// to the internal <see cref="CoalescedDispatchStateMachine"/> for host-specific <c>Addin/</c> implementations.
    /// </summary>
    /// <typeparam name="TAdapter">The slice adapter interface bound per Revit turn.</typeparam>
    public abstract class CoalescedRevitDispatcherBase<TAdapter> : ICoalescedRevitDispatcher<TAdapter>, IDisposable
    {
        private readonly CoalescedDispatchStateMachine _stateMachine;

        /// <summary>
        /// Initializes a new instance of <see cref="CoalescedRevitDispatcherBase{TAdapter}"/>.
        /// </summary>
        /// <param name="cancelOnDispose">Whether <see cref="Dispose()"/> cancels an active turn's <see cref="CancellationToken"/>.</param>
        protected CoalescedRevitDispatcherBase(bool cancelOnDispose = true)
        {
            _stateMachine = new CoalescedDispatchStateMachine(MarshalToUi, cancelOnDispose);
            _stateMachine.IsBusyChanged += (_, args) => IsBusyChanged?.Invoke(this, args);
        }

        /// <inheritdoc />
        public bool IsBusy => _stateMachine.IsBusy;

        /// <inheritdoc />
        public event EventHandler? IsBusyChanged;

        /// <inheritdoc />
        public void CancelCurrent()
        {
            _stateMachine.CancelCurrent();
        }

        /// <inheritdoc />
        public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
            TRequest request,
            Func<TAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
            RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
            IProgress<ProgressState>? progress = null)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));

            return _stateMachine.Enqueue<TAdapter, TRequest, TOutcome>(
                request,
                operation,
                mode,
                progress,
                _ => RaiseExternalEventCore());
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases dispatcher resources deterministically, deferring external event disposal if a turn is active.
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            if (!disposing)
            {
                return;
            }

            if (!_stateMachine.BeginDispose(out bool disposeImmediately))
            {
                return;
            }

            if (disposeImmediately)
            {
                DisposeExternalEventCore();
            }
        }

        /// <summary>
        /// Executes the next queued turn using the host context provided by the Addin subclass.
        /// </summary>
        /// <param name="hostContext">Host-specific execution context (e.g., <c>UIApplication</c>).</param>
        protected void ExecuteTurn(object hostContext)
        {
            if (!_stateMachine.TryBeginTurn(out CoalescedDispatchStateMachine.IDispatchSlot? activeTurn) ||
                activeTurn == null)
            {
                return;
            }

            try
            {
                if (!TryBindAdapter(
                    hostContext,
                    activeTurn.CancellationTokenSource.Token,
                    out TAdapter adapter,
                    out DispatchStatus failureStatus,
                    out string? failureMessage))
                {
                    activeTurn.CompleteWithStatus(failureStatus, failureMessage);
                    return;
                }

                if (activeTurn.CancellationTokenSource.IsCancellationRequested)
                {
                    activeTurn.CompleteWithStatus(DispatchStatus.Cancelled);
                    return;
                }

                if (activeTurn is CoalescedDispatchStateMachine.IExecutableSlot<TAdapter> executable)
                {
                    executable.Execute(adapter, ex => OnTurnFault(hostContext, ex));
                }
            }
            finally
            {
                _stateMachine.CompleteTurn(
                    activeTurn.TurnId,
                    out long? nextTurnId,
                    out bool shouldDisposeExternalEvent);

                if (nextTurnId.HasValue)
                {
                    bool accepted = RaiseExternalEventCore();
                    _stateMachine.CompleteRaise(nextTurnId.Value, accepted);
                }

                if (shouldDisposeExternalEvent)
                {
                    ScheduleExternalEventDispose();
                }
            }
        }

        /// <summary>
        /// Validates the host document state and constructs <typeparamref name="TAdapter"/> for the current turn.
        /// </summary>
        protected abstract bool TryBindAdapter(
            object hostContext,
            CancellationToken cancellationToken,
            out TAdapter adapter,
            out DispatchStatus failureStatus,
            out string? failureMessage);

        /// <summary>
        /// Raises the underlying external event and returns <c>true</c> if accepted or pending.
        /// </summary>
        protected abstract bool RaiseExternalEventCore();

        /// <summary>
        /// Disposes the underlying external event immediately when idle.
        /// </summary>
        protected abstract void DisposeExternalEventCore();

        /// <summary>
        /// Schedules asynchronous disposal of the underlying external event after an active turn unwinds.
        /// </summary>
        protected abstract void ScheduleExternalEventDispose();

        /// <summary>
        /// Marshals an action onto the UI thread, completing directly during UI shutdown.
        /// </summary>
        protected abstract void MarshalToUi(Action action);

        /// <summary>
        /// Records a single-line diagnostic fault when an unhandled exception escapes the adapter operation.
        /// </summary>
        protected abstract void OnTurnFault(object hostContext, Exception exception);
    }
}
