using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Synthetic.Features.TilesViewer.Contracts;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Correlates in-flight <c>captureImage</c> / <c>captureResult</c> IPC round-trips via
    /// per-request <see cref="TaskCompletionSource{TResult}"/> with safety timeout, Base64/PNG
    /// signature validation, and deterministic cancellation on reload/crash/dispose.
    /// </summary>
    public sealed class CaptureImageRequestTracker : IDisposable
    {
        public static readonly TimeSpan DefaultSafetyMargin = TimeSpan.FromSeconds(10);

        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        private sealed class PendingCapture : IDisposable
        {
            private readonly CancellationTokenSource _timeoutCts;
            private readonly CancellationTokenRegistration _callerRegistration;
            private readonly CancellationTokenRegistration _timeoutRegistration;

            public PendingCapture(
                string requestId,
                TaskCompletionSource<CaptureImageResult> tcs,
                CancellationTokenSource timeoutCts,
                CancellationTokenRegistration callerRegistration,
                CancellationTokenRegistration timeoutRegistration)
            {
                RequestId = requestId;
                Tcs = tcs;
                _timeoutCts = timeoutCts;
                _callerRegistration = callerRegistration;
                _timeoutRegistration = timeoutRegistration;
            }

            public string RequestId { get; }
            public TaskCompletionSource<CaptureImageResult> Tcs { get; }

            public void Dispose()
            {
                _callerRegistration.Dispose();
                _timeoutRegistration.Dispose();
                _timeoutCts.Dispose();
            }
        }

        private readonly TimeSpan _safetyMargin;
        private readonly ConcurrentDictionary<string, PendingCapture> _pending =
            new ConcurrentDictionary<string, PendingCapture>(StringComparer.Ordinal);
        private readonly object _stateGate = new object();

        private bool _isInitialized;
        private bool _disposed;

        public CaptureImageRequestTracker(TimeSpan? safetyMargin = null)
        {
            TimeSpan resolved = safetyMargin ?? DefaultSafetyMargin;
            if (resolved < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(safetyMargin), "Safety margin cannot be negative.");
            }

            _safetyMargin = resolved;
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

        public Task<CaptureImageResult> RequestAsync(
            CaptureImageRequest request,
            Action<CaptureImageMessage> postRequest,
            CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (postRequest == null) throw new ArgumentNullException(nameof(postRequest));

            if (cancellationToken.IsCancellationRequested)
            {
                return CreateCanceledTask(cancellationToken);
            }

            lock (_stateGate)
            {
                if (_disposed || !_isInitialized)
                {
                    return CreateCanceledTask(CancellationToken.None);
                }
            }

            string requestId = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<CaptureImageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            TimeSpan safetyTimeout = TimeSpan.FromMilliseconds(Math.Max(1, request.TimeoutMs)) + _safetyMargin;
            var timeoutCts = new CancellationTokenSource(safetyTimeout);

            CancellationTokenRegistration callerRegistration = cancellationToken.Register(() =>
            {
                if (_pending.TryRemove(requestId, out PendingCapture? removed))
                {
                    removed.Tcs.TrySetCanceled();
                    removed.Dispose();
                }
            });

            CancellationTokenRegistration timeoutRegistration = timeoutCts.Token.Register(() =>
            {
                if (_pending.TryRemove(requestId, out PendingCapture? removed))
                {
                    removed.Tcs.TrySetException(new TimeoutException(
                        $"Timed out waiting for viewer captureResult after {safetyTimeout.TotalSeconds:0.#}s."));
                    removed.Dispose();
                }
            });

            var entry = new PendingCapture(requestId, tcs, timeoutCts, callerRegistration, timeoutRegistration);
            _pending[requestId] = entry;

            bool stillReady;
            lock (_stateGate)
            {
                stillReady = !_disposed && _isInitialized;
            }

            if (!stillReady)
            {
                if (_pending.TryRemove(requestId, out PendingCapture? removed))
                {
                    removed.Tcs.TrySetCanceled();
                    removed.Dispose();
                }

                return tcs.Task;
            }

            try
            {
                postRequest(new CaptureImageMessage
                {
                    RequestId = requestId,
                    Payload = new CaptureImagePayload
                    {
                        WidthPx = request.WidthPx,
                        HeightPx = request.HeightPx,
                        UseViewportSize = request.UseViewportSize,
                        TimeoutMs = request.TimeoutMs
                    }
                });
            }
            catch
            {
                if (_pending.TryRemove(requestId, out PendingCapture? removed))
                {
                    removed.Tcs.TrySetCanceled();
                    removed.Dispose();
                }

                throw;
            }

            return tcs.Task;
        }

        public bool TryComplete(string? requestId, CaptureResultPayload? payload)
        {
            if (string.IsNullOrWhiteSpace(requestId) ||
                !_pending.TryRemove(requestId!, out PendingCapture? removed))
            {
                return false;
            }

            try
            {
                if (payload == null || string.IsNullOrWhiteSpace(payload.PngBase64))
                {
                    throw new InvalidOperationException("CAPTURE_FAILED: Capture result payload did not contain PNG data.");
                }

                if (payload.PngBase64.Length > TilesViewerContractSerializer.MaxCaptureBase64Length)
                {
                    throw new InvalidOperationException("CAPTURE_FAILED: Capture result exceeded the 64 MB Base64 ceiling.");
                }

                byte[] pngBytes = Convert.FromBase64String(payload.PngBase64);
                if (!HasValidPngSignature(pngBytes))
                {
                    throw new InvalidOperationException("CAPTURE_FAILED: Decoded capture payload is not a valid PNG image.");
                }

                removed.Tcs.TrySetResult(new CaptureImageResult
                {
                    PngBytes = pngBytes,
                    WidthPx = payload.WidthPx,
                    HeightPx = payload.HeightPx,
                    TilesTimedOut = payload.TilesTimedOut,
                    TilesDegraded = payload.TilesDegraded,
                    AttributionText = payload.AttributionText ?? string.Empty,
                    WarningMessage = payload.WarningMessage
                });
            }
            catch (Exception ex) when (
                ex is FormatException ||
                ex is InvalidOperationException ||
                ex is OutOfMemoryException)
            {
                removed.Tcs.TrySetException(new InvalidOperationException(ex.Message, ex));
            }
            finally
            {
                removed.Dispose();
            }

            return true;
        }

        public bool TryFail(string? requestId, string code, string message)
        {
            if (string.IsNullOrWhiteSpace(requestId) ||
                !_pending.TryRemove(requestId!, out PendingCapture? removed))
            {
                return false;
            }

            try
            {
                string safeCode = string.IsNullOrWhiteSpace(code) ? "CAPTURE_FAILED" : code;
                string safeMsg = string.IsNullOrWhiteSpace(message) ? "Capture failed." : message;
                removed.Tcs.TrySetException(new InvalidOperationException($"{safeCode}: {safeMsg}"));
            }
            finally
            {
                removed.Dispose();
            }

            return true;
        }

        public void CancelAllPending()
        {
            foreach (string key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out PendingCapture? removed))
                {
                    removed.Tcs.TrySetCanceled();
                    removed.Dispose();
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

        private static bool HasValidPngSignature(byte[] bytes)
        {
            if (bytes.Length < PngSignature.Length)
            {
                return false;
            }

            for (int i = 0; i < PngSignature.Length; i++)
            {
                if (bytes[i] != PngSignature[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static Task<CaptureImageResult> CreateCanceledTask(CancellationToken token)
        {
            var tcs = new TaskCompletionSource<CaptureImageResult>();
            if (token.IsCancellationRequested)
            {
                tcs.SetCanceled();
            }
            else
            {
                tcs.SetCanceled();
            }

            return tcs.Task;
        }
    }
}
