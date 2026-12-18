using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Services;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class CaptureImageRequestTrackerTests
    {
        private static readonly byte[] ValidPngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };

        [Test]
        public void TryComplete_WithValidPngBytes_ResolvesResult()
        {
            using var tracker = new CaptureImageRequestTracker();
            tracker.MarkInitialized();

            CaptureImageMessage? posted = null;
            Task<CaptureImageResult> task = tracker.RequestAsync(
                new CaptureImageRequest { WidthPx = 1920, HeightPx = 1080, TimeoutMs = 15000 },
                msg => posted = msg,
                CancellationToken.None);

            Assert.IsNotNull(posted);
            bool completed = tracker.TryComplete(
                posted!.RequestId,
                new CaptureResultPayload
                {
                    PngBase64 = Convert.ToBase64String(ValidPngBytes),
                    WidthPx = 1920,
                    HeightPx = 1080,
                    TilesTimedOut = false,
                    TilesDegraded = false,
                    AttributionText = "Map data © Google"
                });

            Assert.IsTrue(completed);
            CaptureImageResult result = task.GetAwaiter().GetResult();
            Assert.AreEqual(ValidPngBytes, result.PngBytes);
            Assert.AreEqual(1920, result.WidthPx);
            Assert.AreEqual(1080, result.HeightPx);
            Assert.AreEqual("Map data © Google", result.AttributionText);
        }

        [Test]
        public void TryComplete_WithInvalidPngSignatureOrBase64_FaultsTaskImmediately()
        {
            using var tracker = new CaptureImageRequestTracker();
            tracker.MarkInitialized();

            CaptureImageMessage? posted = null;
            Task<CaptureImageResult> task = tracker.RequestAsync(
                new CaptureImageRequest { WidthPx = 800, HeightPx = 600, TimeoutMs = 15000 },
                msg => posted = msg,
                CancellationToken.None);

            bool handled = tracker.TryComplete(
                posted!.RequestId,
                new CaptureResultPayload
                {
                    PngBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }),
                    WidthPx = 800,
                    HeightPx = 600,
                    AttributionText = "Map data © Google"
                });

            Assert.IsTrue(handled);
            Assert.Throws<InvalidOperationException>(() => task.GetAwaiter().GetResult());
        }

        [Test]
        public void TryFail_WithMatchingRequestId_FaultsTaskAndReturnsTrue()
        {
            using var tracker = new CaptureImageRequestTracker();
            tracker.MarkInitialized();

            CaptureImageMessage? posted = null;
            Task<CaptureImageResult> task = tracker.RequestAsync(
                new CaptureImageRequest { WidthPx = 800, HeightPx = 600, TimeoutMs = 15000 },
                msg => posted = msg,
                CancellationToken.None);

            Assert.IsTrue(tracker.TryFail(posted!.RequestId, "CAPTURE_FAILED", "WebGL context lost"));
            Assert.IsFalse(tracker.TryFail("unknown-id", "CAPTURE_FAILED", "Other"));

            var ex = Assert.Throws<InvalidOperationException>(() => task.GetAwaiter().GetResult());
            StringAssert.Contains("CAPTURE_FAILED", ex!.Message);
        }

        [Test]
        public void RequestAsync_WhenSafetyTimeoutExpires_ThrowsTimeoutException()
        {
            using var tracker = new CaptureImageRequestTracker(safetyMargin: TimeSpan.FromMilliseconds(30));
            tracker.MarkInitialized();

            Task<CaptureImageResult> task = tracker.RequestAsync(
                new CaptureImageRequest { WidthPx = 800, HeightPx = 600, TimeoutMs = 10 },
                _ => { },
                CancellationToken.None);

            Assert.Throws<TimeoutException>(() => task.GetAwaiter().GetResult());
        }

        [Test]
        public void RequestAsync_WhenCancelledOrDisposed_ThrowsOperationCanceledException()
        {
            using var tracker = new CaptureImageRequestTracker();
            tracker.MarkInitialized();

            using var cts = new CancellationTokenSource();
            Task<CaptureImageResult> task = tracker.RequestAsync(
                new CaptureImageRequest { WidthPx = 800, HeightPx = 600, TimeoutMs = 15000 },
                _ => { },
                cts.Token);

            cts.Cancel();
            Assert.Throws<TaskCanceledException>(() => task.GetAwaiter().GetResult());

            Task<CaptureImageResult> disposeTask = tracker.RequestAsync(
                new CaptureImageRequest { WidthPx = 800, HeightPx = 600, TimeoutMs = 15000 },
                _ => { },
                CancellationToken.None);

            tracker.Dispose();
            Assert.Throws<TaskCanceledException>(() => disposeTask.GetAwaiter().GetResult());
        }
    }
}
