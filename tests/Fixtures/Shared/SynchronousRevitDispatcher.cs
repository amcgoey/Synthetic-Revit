using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Synthetic.Platform.UI;

namespace SyntheticTests.Fixtures
{
    /// <summary>
    /// Synchronous, deterministic <see cref="ICoalescedRevitDispatcher{TAdapter}"/> test double for headless Logic Tests.
    /// Executes operations in-process without Revit or ThreadPool scheduling and supports simulating every non-success
    /// <see cref="DispatchStatus"/>.
    /// </summary>
    /// <typeparam name="TAdapter">The slice adapter interface type.</typeparam>
    public sealed class SynchronousRevitDispatcher<TAdapter> : ICoalescedRevitDispatcher<TAdapter>
    {
        private sealed class SynchronousProgressSink : IProgress<ProgressState>
        {
            private readonly IProgress<ProgressState>? _inner;
            private readonly List<ProgressState> _history;
            private readonly Action<ProgressState>? _onProgress;

            public SynchronousProgressSink(
                IProgress<ProgressState>? inner,
                List<ProgressState> history,
                Action<ProgressState>? onProgress)
            {
                _inner = inner;
                _history = history;
                _onProgress = onProgress;
            }

            public void Report(ProgressState value)
            {
                if (value == null) return;
                _history.Add(value);
                _onProgress?.Invoke(value);
                _inner?.Report(value);
            }
        }

        private readonly TAdapter _adapter;
        private readonly List<ProgressState> _reportedProgress = new List<ProgressState>();
        private CancellationTokenSource? _activeCts;
        private bool _isBusy;

        /// <summary>
        /// Initializes a new instance of <see cref="SynchronousRevitDispatcher{TAdapter}"/>.
        /// </summary>
        /// <param name="adapter">The fake adapter instance passed to dispatched operations.</param>
        public SynchronousRevitDispatcher(TAdapter adapter)
        {
            if (adapter == null) throw new ArgumentNullException(nameof(adapter));
            _adapter = adapter;
        }

        /// <inheritdoc />
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (_isBusy == value) return;
                _isBusy = value;
                IsBusyChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <inheritdoc />
        public event EventHandler? IsBusyChanged;

        /// <summary>
        /// Gets or sets a fixed simulated <see cref="DispatchStatus"/> returned on subsequent dispatches instead of executing.
        /// </summary>
        public DispatchStatus? SimulatedStatus { get; set; }

        /// <summary>
        /// Gets or sets the error message returned when <see cref="SimulatedStatus"/> or <see cref="StatusHook"/> returns a failure status.
        /// </summary>
        public string? SimulatedErrorMessage { get; set; }

        /// <summary>
        /// Gets or sets an optional per-dispatch hook returning a simulated <see cref="DispatchStatus"/> (or <c>null</c> to execute normally).
        /// </summary>
        public Func<RevitDispatchMode, DispatchStatus?>? StatusHook { get; set; }

        /// <summary>
        /// Gets or sets an optional synchronous callback invoked whenever <see cref="IProgress{ProgressState}.Report"/> is called.
        /// </summary>
        public Action<ProgressState>? OnProgress { get; set; }

        /// <summary>
        /// Gets all <see cref="ProgressState"/> updates reported synchronously through this dispatcher.
        /// </summary>
        public IReadOnlyList<ProgressState> ReportedProgress => _reportedProgress;

        /// <summary>
        /// Gets the number of dispatches executed or intercepted.
        /// </summary>
        public int DispatchCount { get; private set; }

        /// <summary>
        /// Gets the <see cref="RevitDispatchMode"/> of the most recent dispatch.
        /// </summary>
        public RevitDispatchMode? LastDispatchMode { get; private set; }

        /// <inheritdoc />
        public void CancelCurrent()
        {
            try
            {
                _activeCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <inheritdoc />
        public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
            TRequest request,
            Func<TAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
            RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
            IProgress<ProgressState>? progress = null)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));

            DispatchCount++;
            LastDispatchMode = mode;

            DispatchStatus? simulated = StatusHook?.Invoke(mode) ?? SimulatedStatus;
            if (simulated.HasValue && simulated.Value != DispatchStatus.Succeeded)
            {
                return Task.FromResult(
                    RevitDispatchOutcome<TOutcome>.Failed(
                        simulated.Value,
                        SimulatedErrorMessage ?? $"Simulated {simulated.Value}."));
            }

            IsBusy = true;
            using (var cts = new CancellationTokenSource())
            {
                _activeCts = cts;
                try
                {
                    var progressSink = new SynchronousProgressSink(progress, _reportedProgress, OnProgress);
                    TOutcome result = operation(_adapter, request, cts.Token, progressSink);

                    if (cts.IsCancellationRequested)
                    {
                        return Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(DispatchStatus.Cancelled));
                    }

                    return Task.FromResult(RevitDispatchOutcome<TOutcome>.Succeeded(result));
                }
                catch (OperationCanceledException)
                {
                    return Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(DispatchStatus.Cancelled));
                }
                catch (Exception ex)
                {
                    return Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(DispatchStatus.Faulted, ex.Message));
                }
                finally
                {
                    _activeCts = null;
                    IsBusy = false;
                }
            }
        }
    }
}
