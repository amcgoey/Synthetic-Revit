using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Services;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class CameraStateRequestTrackerTests
    {
        [Test]
        public void RequestAsync_WhenNotInitialized_CancelsImmediatelyWithoutPosting()
        {
            using var tracker = new CameraStateRequestTracker(TimeSpan.FromSeconds(5));
            var posted = new List<RequestCameraStateMessage>();

            Task<CameraStatePayload?> task = tracker.RequestAsync(msg => posted.Add(msg), CancellationToken.None);

            Assert.IsTrue(task.IsCanceled);
            Assert.AreEqual(0, posted.Count);
        }

        [Test]
        public async Task RequestAsync_WhenMatchingCameraStateArrives_CompletesWithPayloadAndIgnoresMismatchedRequestId()
        {
            using var tracker = new CameraStateRequestTracker(TimeSpan.FromSeconds(5));
            tracker.MarkInitialized();
            RequestCameraStateMessage? posted = null;

            Task<CameraStatePayload?> task = tracker.RequestAsync(msg => posted = msg, CancellationToken.None);
            Assert.IsNotNull(posted);
            Assert.IsFalse(string.IsNullOrWhiteSpace(posted!.RequestId));
            Assert.IsFalse(task.IsCompleted);

            // Mismatched requestId is ignored
            Assert.IsFalse(tracker.TryComplete("wrong-id", new CameraStatePayload { HfovDeg = 55.0 }));
            Assert.IsFalse(task.IsCompleted);

            var expected = new CameraStatePayload
            {
                HfovDeg = 74.0,
                VfovDeg = 46.0,
                Projection = ViewerCameraProjections.TwoPoint,
                VerticalShiftRad = 0.2,
                OrthoWidthMeters = 50.0
            };

            Assert.IsTrue(tracker.TryComplete(posted.RequestId, expected));
            CameraStatePayload? result = await task;
            Assert.AreSame(expected, result);
        }

        [Test]
        public void RequestAsync_WhenTimeoutElapses_CancelsRequest()
        {
            using var tracker = new CameraStateRequestTracker(TimeSpan.FromMilliseconds(40));
            tracker.MarkInitialized();

            Task<CameraStatePayload?> task = tracker.RequestAsync(_ => { }, CancellationToken.None);

            Assert.ThrowsAsync<TaskCanceledException>(async () => await task);
            Assert.IsTrue(task.IsCanceled);
        }

        [Test]
        public void RequestAsync_OnProcessFailedRenderProcessUnresponsiveOrExited_CancelsImmediately()
        {
            using var tracker = new CameraStateRequestTracker(TimeSpan.FromSeconds(5));
            tracker.MarkInitialized();

            Task<CameraStatePayload?> taskUnresponsive = tracker.RequestAsync(_ => { }, CancellationToken.None);
            tracker.HandleProcessFailed("RenderProcessUnresponsive");
            Assert.IsTrue(taskUnresponsive.IsCanceled);

            // Process exited also resets IsInitialized so subsequent requests cancel immediately
            tracker.MarkInitialized();
            Task<CameraStatePayload?> taskExited = tracker.RequestAsync(_ => { }, CancellationToken.None);
            tracker.HandleProcessFailed("RenderProcessExited");
            Assert.IsTrue(taskExited.IsCanceled);
            Assert.IsFalse(tracker.IsInitialized);

            Task<CameraStatePayload?> postCrashTask = tracker.RequestAsync(_ => { }, CancellationToken.None);
            Assert.IsTrue(postCrashTask.IsCanceled);
        }

        [Test]
        public void RequestAsync_OnDispose_CancelsPendingAndFutureRequestsImmediately()
        {
            var tracker = new CameraStateRequestTracker(TimeSpan.FromSeconds(5));
            tracker.MarkInitialized();

            Task<CameraStatePayload?> pending = tracker.RequestAsync(_ => { }, CancellationToken.None);
            tracker.Dispose();

            Assert.IsTrue(pending.IsCanceled);
            Task<CameraStatePayload?> afterDispose = tracker.RequestAsync(_ => { }, CancellationToken.None);
            Assert.IsTrue(afterDispose.IsCanceled);
        }
    }
}
