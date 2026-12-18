using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Synthetic.Features.TilesViewer.Contracts;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Tracks in-flight <c>requestCameraState</c> / <c>cameraState</c> IPC round-trips using
    /// <see cref="TaskCompletionSource{TResult}"/> with bounded timeout and immediate cancellation
    /// when uninitialized, unresponsive, process-failed, or disposed.
    /// </summary>
    public sealed class CameraStateRequestTracker : IDisposable
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

        private sealed class PendingRequest : IDisposable
        {
            private readonly CancellationTokenSource _linkedCts;
            private readonly CancellationTokenRegistration _registration;

            public PendingRequest(
                string requestId,
                TaskCompletionSource<CameraStatePayload?> tcs,
                CancellationTokenSource linkedCts,
                CancellationTokenRegistration registration)
            {
                RequestId = requestId;
                Tcs = tcs;
                _linkedCts = linkedCts;
                _registration = registration;
            }

            public string RequestId { get; }
            public TaskCompletionSource<CameraStatePayload?> Tcs { get; }

            public void Dispose()
            {
                _registration.Dispose();
                _linkedCts.Dispose();
            }
        }

        private readonly TimeSpan _timeout;
        private readonly ConcurrentDictionary<string, PendingRequest> _pending =
            new ConcurrentDictionary<string, PendingRequest>(StringComparer.Ordinal);
        private readonly object _stateGate = new object();

        private bool _isInitialized;
        private bool _disposed;

        public CameraStateRequestTracker(TimeSpan? timeout = null)
        {
            TimeSpan resolved = timeout ?? DefaultTimeout;
            if (resolved <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive.");
            }

            _timeout = resolved;
        }

        public bool IsInitialized
        {
            get
            {
                lock (_stateGate)
                {
                    return _isInitialized && !_disposed;
                }
            }
        }

        public void MarkInitialized()
        {
            lock (_stateGate)
            {
                if (!_disposed)
                {
                    _isInitialized = true;
                }
            }
        }

        public void MarkNotInitialized()
        {
            lock (_stateGate)
            {
                _isInitialized = false;
            }

            CancelAllPending();
        }

        public void HandleProcessFailed(string? processFailedKind)
        {
            if (string.Equals(processFailedKind, "RenderProcessUnresponsive", StringComparison.OrdinalIgnoreCase))
            {
                CancelAllPending();
                return;
            }

            MarkNotInitialized();
        }

        public Task<CameraStatePayload?> RequestAsync(
            Action<RequestCameraStateMessage> postRequest,
            CancellationToken cancellationToken)
        {
            if (postRequest == null)
            {
                throw new ArgumentNullException(nameof(postRequest));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return CreateCanceledTask();
            }

            lock (_stateGate)
            {
                if (_disposed || !_isInitialized)
                {
                    return CreateCanceledTask();
                }
            }

            string requestId = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<CameraStatePayload?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedCts.CancelAfter(_timeout);

            CancellationTokenRegistration registration = linkedCts.Token.Register(() =>
            {
                if (_pending.TryRemove(requestId, out PendingRequest? removed))
                {
                    removed.Tcs.TrySetCanceled();
                    removed.Dispose();
                }
            });

            var entry = new PendingRequest(requestId, tcs, linkedCts, registration);
            _pending[requestId] = entry;

            // Re-check state after registration to eliminate dispose/crash race
            bool stillReady;
            lock (_stateGate)
            {
                stillReady = !_disposed && _isInitialized;
            }

            if (!stillReady)
            {
                if (_pending.TryRemove(requestId, out PendingRequest? removed))
                {
                    removed.Tcs.TrySetCanceled();
                    removed.Dispose();
                }

                return tcs.Task;
            }

            try
            {
                postRequest(new RequestCameraStateMessage { RequestId = requestId });
            }
            catch
            {
                if (_pending.TryRemove(requestId, out PendingRequest? removed))
                {
                    removed.Tcs.TrySetCanceled();
                    removed.Dispose();
                }

                throw;
            }

            return tcs.Task;
        }

        public bool TryComplete(string? requestId, CameraStatePayload payload)
        {
            if (string.IsNullOrWhiteSpace(requestId) || payload == null)
            {
                return false;
            }

            if (!_pending.TryRemove(requestId!, out PendingRequest? entry))
            {
                return false;
            }

            try
            {
                return entry.Tcs.TrySetResult(payload);
            }
            finally
            {
                entry.Dispose();
            }
        }

        public void CancelAllPending()
        {
            var keys = new List<string>(_pending.Keys);
            foreach (string key in keys)
            {
                if (_pending.TryRemove(key, out PendingRequest? entry))
                {
                    entry.Tcs.TrySetCanceled();
                    entry.Dispose();
                }
            }
        }

        public void Dispose()
        {
            lock (_stateGate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _isInitialized = false;
            }

            CancelAllPending();
        }

        private static Task<CameraStatePayload?> CreateCanceledTask()
        {
            var tcs = new TaskCompletionSource<CameraStatePayload?>();
            tcs.SetCanceled();
            return tcs.Task;
        }
    }
}
