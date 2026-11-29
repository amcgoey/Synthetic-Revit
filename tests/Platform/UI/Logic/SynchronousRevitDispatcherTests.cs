using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.UI
{
    [TestFixture]
    [UnitTest]
    [Parallelizable(ParallelScope.All)]
    public class SynchronousRevitDispatcherTests
    {
        private interface ISampleAdapter
        {
            int Double(int value);
        }

        private sealed class FakeSampleAdapter : ISampleAdapter
        {
            public int Double(int value) => value * 2;
        }

        [Test]
        public async Task DispatchAsync_ExecutesSynchronously_AndDeliversProgressSynchronously()
        {
            var dispatcher = new SynchronousRevitDispatcher<ISampleAdapter>(new FakeSampleAdapter());
            var observedStates = new List<string>();
            var busyTransitions = new List<bool>();
            dispatcher.OnProgress = p => observedStates.Add(p.TaskDescription);
            dispatcher.IsBusyChanged += (_, __) => busyTransitions.Add(dispatcher.IsBusy);

            RevitDispatchOutcome<int> outcome = await dispatcher.DispatchAsync<int, int>(
                21,
                (adapter, req, ct, progress) =>
                {
                    progress?.Report(new ProgressState { TaskDescription = "Step 1" });
                    return adapter.Double(req);
                },
                RevitDispatchMode.CoalesceLatest);

            Assert.IsTrue(outcome.IsSuccess);
            Assert.AreEqual(DispatchStatus.Succeeded, outcome.Status);
            Assert.AreEqual(42, outcome.Value);
            Assert.AreEqual(1, dispatcher.DispatchCount);
            Assert.AreEqual(RevitDispatchMode.CoalesceLatest, dispatcher.LastDispatchMode);
            CollectionAssert.AreEqual(new[] { "Step 1" }, observedStates);
            Assert.AreEqual(1, dispatcher.ReportedProgress.Count);
            CollectionAssert.AreEqual(new[] { true, false }, busyTransitions);
        }

        [Test]
        public async Task DispatchAsync_ParameterlessExtension_ForwardsCorrectly()
        {
            ICoalescedRevitDispatcher<ISampleAdapter> dispatcher =
                new SynchronousRevitDispatcher<ISampleAdapter>(new FakeSampleAdapter());

            RevitDispatchOutcome<int> outcome = await dispatcher.DispatchAsync(
                (adapter, ct) => adapter.Double(7));

            Assert.IsTrue(outcome.IsSuccess);
            Assert.AreEqual(14, outcome.Value);
        }

        [TestCase(DispatchStatus.BusyRejected)]
        [TestCase(DispatchStatus.RaiseDenied)]
        [TestCase(DispatchStatus.DocumentClosed)]
        [TestCase(DispatchStatus.DocumentMismatch)]
        [TestCase(DispatchStatus.NoActiveDocument)]
        [TestCase(DispatchStatus.Cancelled)]
        [TestCase(DispatchStatus.Faulted)]
        public async Task DispatchAsync_SimulatedNonSuccessStatus_ReturnsExpectedOutcome(DispatchStatus expectedStatus)
        {
            var dispatcher = new SynchronousRevitDispatcher<ISampleAdapter>(new FakeSampleAdapter())
            {
                SimulatedStatus = expectedStatus,
                SimulatedErrorMessage = "Simulated failure"
            };

            RevitDispatchOutcome<int> outcome = await dispatcher.DispatchAsync(
                (adapter, ct) => adapter.Double(5));

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(expectedStatus, outcome.Status);
            Assert.AreEqual("Simulated failure", outcome.ErrorMessage);
        }

        [Test]
        public async Task DispatchAsync_CancelCurrentDuringOperation_ReturnsCancelled()
        {
            var dispatcher = new SynchronousRevitDispatcher<ISampleAdapter>(new FakeSampleAdapter());

            RevitDispatchOutcome<int> outcome = await dispatcher.DispatchAsync(
                (adapter, ct) =>
                {
                    dispatcher.CancelCurrent();
                    ct.ThrowIfCancellationRequested();
                    return adapter.Double(10);
                });

            Assert.AreEqual(DispatchStatus.Cancelled, outcome.Status);
            Assert.IsFalse(dispatcher.IsBusy);
        }

        [Test]
        public async Task DispatchAsync_UnhandledException_ReturnsFaulted()
        {
            var dispatcher = new SynchronousRevitDispatcher<ISampleAdapter>(new FakeSampleAdapter());

            RevitDispatchOutcome<int> outcome = await dispatcher.DispatchAsync<ISampleAdapter, int>(
                (adapter, ct) => throw new InvalidOperationException("Boom"));

            Assert.AreEqual(DispatchStatus.Faulted, outcome.Status);
            Assert.AreEqual("Boom", outcome.ErrorMessage);
            Assert.IsFalse(dispatcher.IsBusy);
        }
    }
}
