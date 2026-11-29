using System;
using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Lock-guarded state machine managing single-active-turn + single-pending-slot coalescing,
    /// <see cref="RevitDispatchMode"/> gating, <see cref="ExternalEventRequest"/> rollback,
    /// cancellation, and deterministic disposal transitions.
    /// </summary>
    internal sealed class CoalescedDispatchStateMachine
    {
        internal interface IDispatchSlot
        {
            long TurnId { get; }
            RevitDispatchMode Mode { get; }
            CancellationTokenSource CancellationTokenSource { get; }
            void CompleteWithStatus(DispatchStatus status, string? errorMessage = null);
            void DisposeCancellationTokenSource();
        }

        internal interface IExecutableSlot<in TAdapter>
        {
            void Execute(TAdapter adapter, Action<Exception>? onFault = null);
        }

        internal sealed class DispatchSlot<TAdapter, TRequest, TOutcome> : IDispatchSlot, IExecutableSlot<TAdapter>
        {
            private readonly TRequest _request;
            private readonly Func<TAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> _operation;
            private readonly IProgress<ProgressState>? _progress;
            private readonly TaskCompletionSource<RevitDispatchOutcome<TOutcome>> _tcs;
            private readonly Action<Action> _marshalToUi;

            public DispatchSlot(
                long turnId,
                RevitDispatchMode mode,
                TRequest request,
                Func<TAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                IProgress<ProgressState>? progress,
                Action<Action> marshalToUi)
            {
                TurnId = turnId;
                Mode = mode;
                _request = request;
                _operation = operation;
                _progress = progress;
                _marshalToUi = marshalToUi;
                CancellationTokenSource = new CancellationTokenSource();
                _tcs = new TaskCompletionSource<RevitDispatchOutcome<TOutcome>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            public long TurnId { get; }
            public RevitDispatchMode Mode { get; }
            public CancellationTokenSource CancellationTokenSource { get; }
            public Task<RevitDispatchOutcome<TOutcome>> Task => _tcs.Task;

            public void CompleteWithStatus(DispatchStatus status, string? errorMessage = null)
            {
                _marshalToUi(() =>
                {
                    _tcs.TrySetResult(RevitDispatchOutcome<TOutcome>.Failed(status, errorMessage));
                });
            }

            public void Execute(TAdapter adapter, Action<Exception>? onFault = null)
            {
                if (CancellationTokenSource.IsCancellationRequested)
                {
                    CompleteWithStatus(DispatchStatus.Cancelled);
                    return;
                }

                try
                {
                    TOutcome result = _operation(adapter, _request, CancellationTokenSource.Token, _progress);
                    if (CancellationTokenSource.IsCancellationRequested)
                    {
                        CompleteWithStatus(DispatchStatus.Cancelled);
                        return;
                    }

                    _marshalToUi(() =>
                    {
                        _tcs.TrySetResult(RevitDispatchOutcome<TOutcome>.Succeeded(result));
                    });
                }
                catch (OperationCanceledException)
                {
                    CompleteWithStatus(DispatchStatus.Cancelled);
                }
                catch (Exception ex)
                {
                    onFault?.Invoke(ex);
                    CompleteWithStatus(DispatchStatus.Faulted, ex.Message);
                }
            }

            public void DisposeCancellationTokenSource()
            {
                CancellationTokenSource.Dispose();
            }
        }

        private readonly object _gate = new object();
        private readonly Action<Action> _marshalToUi;
        private readonly bool _cancelOnDispose;

        private IDispatchSlot? _activeTurn;
        private IDispatchSlot? _pendingSlot;
        private long _nextTurnId;
        private bool _isBusy;
        private bool _isDisposed;
        private bool _disposeExternalEventDeferred;

        public CoalescedDispatchStateMachine(
            Action<Action>? marshalToUi = null,
            bool cancelOnDispose = true)
        {
            _marshalToUi = marshalToUi ?? (action => action());
            _cancelOnDispose = cancelOnDispose;
        }

        public bool IsBusy
        {
            get
            {
                lock (_gate)
                {
                    return _isBusy;
                }
            }
        }

        public bool IsDisposed
        {
            get
            {
                lock (_gate)
                {
                    return _isDisposed;
                }
            }
        }

        public event EventHandler? IsBusyChanged;

        public Task<RevitDispatchOutcome<TOutcome>> Enqueue<TAdapter, TRequest, TOutcome>(
            TRequest request,
            Func<TAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
            RevitDispatchMode mode,
            IProgress<ProgressState>? progress,
            Func<long, bool> raiseExternalEvent)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (raiseExternalEvent == null) throw new ArgumentNullException(nameof(raiseExternalEvent));

            IDispatchSlot? supersededSlot = null;
            DispatchSlot<TAdapter, TRequest, TOutcome>? newSlot = null;
            bool raiseBusyChanged = false;
            bool shouldRaiseEvent = false;
            DispatchStatus? immediateFailure = null;

            lock (_gate)
            {
                if (_isDisposed)
                {
                    immediateFailure = DispatchStatus.Cancelled;
                }
                else if (mode == RevitDispatchMode.RejectIfBusy)
                {
                    if (_activeTurn != null || _pendingSlot != null)
                    {
                        immediateFailure = DispatchStatus.BusyRejected;
                    }
                }
                else if (mode == RevitDispatchMode.CoalesceLatest)
                {
                    if (_activeTurn?.Mode == RevitDispatchMode.RejectIfBusy ||
                        _pendingSlot?.Mode == RevitDispatchMode.RejectIfBusy)
                    {
                        immediateFailure = DispatchStatus.BusyRejected;
                    }
                }

                if (immediateFailure == null)
                {
                    long turnId = ++_nextTurnId;
                    newSlot = new DispatchSlot<TAdapter, TRequest, TOutcome>(
                        turnId,
                        mode,
                        request,
                        operation,
                        progress,
                        _marshalToUi);

                    if (_pendingSlot != null)
                    {
                        supersededSlot = _pendingSlot;
                    }

                    _pendingSlot = newSlot;
                    shouldRaiseEvent = _activeTurn == null;
                    raiseBusyChanged = UpdateIsBusyLocked();
                }
            }

            if (supersededSlot != null)
            {
                supersededSlot.CompleteWithStatus(DispatchStatus.Superseded);
                supersededSlot.DisposeCancellationTokenSource();
            }

            if (raiseBusyChanged)
            {
                NotifyIsBusyChanged();
            }

            if (immediateFailure != null)
            {
                var tcs = new TaskCompletionSource<RevitDispatchOutcome<TOutcome>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _marshalToUi(() => tcs.TrySetResult(RevitDispatchOutcome<TOutcome>.Failed(immediateFailure.Value)));
                return tcs.Task;
            }

            if (shouldRaiseEvent)
            {
                bool accepted = raiseExternalEvent(newSlot!.TurnId);
                CompleteRaise(newSlot.TurnId, accepted);
            }

            return newSlot!.Task;
        }

        public void CompleteRaise(long turnId, bool accepted)
        {
            if (accepted)
            {
                return;
            }

            IDispatchSlot? failedSlot = null;
            bool raiseBusyChanged = false;

            lock (_gate)
            {
                if (_pendingSlot != null && _pendingSlot.TurnId == turnId)
                {
                    failedSlot = _pendingSlot;
                    _pendingSlot = null;
                    raiseBusyChanged = UpdateIsBusyLocked();
                }
            }

            if (failedSlot != null)
            {
                failedSlot.CompleteWithStatus(DispatchStatus.RaiseDenied);
                failedSlot.DisposeCancellationTokenSource();
            }

            if (raiseBusyChanged)
            {
                NotifyIsBusyChanged();
            }
        }

        public bool TryBeginTurn(out IDispatchSlot? activeTurn)
        {
            lock (_gate)
            {
                if (_pendingSlot == null || _activeTurn != null)
                {
                    activeTurn = null;
                    return false;
                }

                if (_isDisposed && _cancelOnDispose)
                {
                    activeTurn = null;
                    return false;
                }

                _activeTurn = _pendingSlot;
                _pendingSlot = null;
                activeTurn = _activeTurn;
                return true;
            }
        }

        public void CompleteTurn(
            long turnId,
            out long? nextTurnIdToRaise,
            out bool shouldDisposeExternalEvent)
        {
            IDispatchSlot? completedTurn = null;
            bool raiseBusyChanged;

            lock (_gate)
            {
                if (_activeTurn != null && _activeTurn.TurnId == turnId)
                {
                    completedTurn = _activeTurn;
                    _activeTurn = null;
                }

                if (_pendingSlot != null && !(_isDisposed && _cancelOnDispose))
                {
                    nextTurnIdToRaise = _pendingSlot.TurnId;
                }
                else
                {
                    nextTurnIdToRaise = null;
                }

                shouldDisposeExternalEvent = _disposeExternalEventDeferred && _activeTurn == null;
                if (shouldDisposeExternalEvent)
                {
                    _disposeExternalEventDeferred = false;
                }

                raiseBusyChanged = UpdateIsBusyLocked();
            }

            completedTurn?.DisposeCancellationTokenSource();

            if (raiseBusyChanged)
            {
                NotifyIsBusyChanged();
            }
        }

        public void CancelCurrent()
        {
            CancellationTokenSource? activeCts = null;
            IDispatchSlot? cancelledPending = null;
            bool raiseBusyChanged;

            lock (_gate)
            {
                if (_activeTurn != null)
                {
                    activeCts = _activeTurn.CancellationTokenSource;
                }

                if (_pendingSlot != null)
                {
                    cancelledPending = _pendingSlot;
                    _pendingSlot = null;
                }

                raiseBusyChanged = UpdateIsBusyLocked();
            }

            if (activeCts != null)
            {
                try
                {
                    activeCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            if (cancelledPending != null)
            {
                cancelledPending.CompleteWithStatus(DispatchStatus.Cancelled);
                cancelledPending.DisposeCancellationTokenSource();
            }

            if (raiseBusyChanged)
            {
                NotifyIsBusyChanged();
            }
        }

        public bool BeginDispose(out bool disposeExternalEventImmediately)
        {
            CancellationTokenSource? activeCts = null;
            IDispatchSlot? cancelledPending = null;
            bool raiseBusyChanged;

            lock (_gate)
            {
                if (_isDisposed)
                {
                    disposeExternalEventImmediately = false;
                    return false;
                }

                _isDisposed = true;

                if (_cancelOnDispose && _activeTurn != null)
                {
                    activeCts = _activeTurn.CancellationTokenSource;
                }

                if (_pendingSlot != null)
                {
                    cancelledPending = _pendingSlot;
                    _pendingSlot = null;
                }

                if (_activeTurn == null)
                {
                    disposeExternalEventImmediately = true;
                }
                else
                {
                    disposeExternalEventImmediately = false;
                    _disposeExternalEventDeferred = true;
                }

                raiseBusyChanged = UpdateIsBusyLocked();
            }

            if (activeCts != null)
            {
                try
                {
                    activeCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            if (cancelledPending != null)
            {
                cancelledPending.CompleteWithStatus(DispatchStatus.Cancelled);
                cancelledPending.DisposeCancellationTokenSource();
            }

            if (raiseBusyChanged)
            {
                NotifyIsBusyChanged();
            }

            return true;
        }

        private bool UpdateIsBusyLocked()
        {
            bool nextBusy = _activeTurn != null || _pendingSlot != null;
            if (nextBusy == _isBusy)
            {
                return false;
            }

            _isBusy = nextBusy;
            return true;
        }

        private void NotifyIsBusyChanged()
        {
            _marshalToUi(() => IsBusyChanged?.Invoke(this, EventArgs.Empty));
        }
    }
}
