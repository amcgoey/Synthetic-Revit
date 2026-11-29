using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Platform.UI;

namespace SyntheticTests.Platform.UI
{
    [TestFixture]
    [UnitTest]
    [Parallelizable(ParallelScope.All)]
    public class CoalescedDispatchStateMachineTests
    {
        private interface IDummyAdapter
        {
            int Execute(string input);
        }

        private sealed class DummyAdapter : IDummyAdapter
        {
            public int Execute(string input) => input.Length;
        }

        private static void ExecuteNextTurn(
            CoalescedDispatchStateMachine sm,
            IDummyAdapter adapter,
            Func<long, bool>? reRaise = null)
        {
            Assert.IsTrue(sm.TryBeginTurn(out var slot), "Expected a pending slot to begin.");
            var typed = (CoalescedDispatchStateMachine.DispatchSlot<IDummyAdapter, string, int>)slot!;
            try
            {
                typed.Execute(adapter);
            }
            finally
            {
                sm.CompleteTurn(typed.TurnId, out long? nextTurnId, out _);
                if (nextTurnId != null)
                {
                    bool accepted = reRaise != null ? reRaise(nextTurnId.Value) : true;
                    sm.CompleteRaise(nextTurnId.Value, accepted);
                }
            }
        }

        [Test]
        public async Task RejectIfBusy_WhenPendingSlotExists_ReturnsBusyRejected()
        {
            var sm = new CoalescedDispatchStateMachine();
            var adapter = new DummyAdapter();

            Task<RevitDispatchOutcome<int>> first = sm.Enqueue<IDummyAdapter, string, int>(
                "abc",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.RejectIfBusy,
                null,
                _ => true);

            Assert.IsTrue(sm.IsBusy);

            Task<RevitDispatchOutcome<int>> second = sm.Enqueue<IDummyAdapter, string, int>(
                "defg",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.RejectIfBusy,
                null,
                _ => true);

            RevitDispatchOutcome<int> secondOutcome = await second;
            Assert.AreEqual(DispatchStatus.BusyRejected, secondOutcome.Status);
            Assert.IsFalse(secondOutcome.IsSuccess);

            ExecuteNextTurn(sm, adapter);
            RevitDispatchOutcome<int> firstOutcome = await first;
            Assert.AreEqual(DispatchStatus.Succeeded, firstOutcome.Status);
            Assert.AreEqual(3, firstOutcome.Value);
            Assert.IsFalse(sm.IsBusy);
        }

        [Test]
        public async Task RejectIfBusy_WhenActiveTurnRunning_ReturnsBusyRejected()
        {
            var sm = new CoalescedDispatchStateMachine();
            var adapter = new DummyAdapter();
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);

            Task<RevitDispatchOutcome<int>> first = sm.Enqueue<IDummyAdapter, string, int>(
                "active",
                (a, req, ct, _) =>
                {
                    entered.Set();
                    release.Wait(ct);
                    return a.Execute(req);
                },
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);

            Task turnTask = Task.Run(() => ExecuteNextTurn(sm, adapter));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));

            Task<RevitDispatchOutcome<int>> second = sm.Enqueue<IDummyAdapter, string, int>(
                "mutation",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.RejectIfBusy,
                null,
                _ => true);

            RevitDispatchOutcome<int> secondOutcome = await second;
            Assert.AreEqual(DispatchStatus.BusyRejected, secondOutcome.Status);

            release.Set();
            await turnTask;
            RevitDispatchOutcome<int> firstOutcome = await first;
            Assert.AreEqual(DispatchStatus.Succeeded, firstOutcome.Status);
            Assert.IsFalse(sm.IsBusy);
        }

        [Test]
        public async Task CoalesceLatest_WhenPendingCoalesceSlotExists_SupersedesEarlierSlot()
        {
            var sm = new CoalescedDispatchStateMachine();
            var adapter = new DummyAdapter();
            int raiseCount = 0;

            Task<RevitDispatchOutcome<int>> first = sm.Enqueue<IDummyAdapter, string, int>(
                "one",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => { raiseCount++; return true; });

            Task<RevitDispatchOutcome<int>> second = sm.Enqueue<IDummyAdapter, string, int>(
                "second-item",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => { raiseCount++; return true; });

            RevitDispatchOutcome<int> firstOutcome = await first;
            Assert.AreEqual(DispatchStatus.Superseded, firstOutcome.Status);
            Assert.IsTrue(sm.IsBusy);

            ExecuteNextTurn(sm, adapter);
            RevitDispatchOutcome<int> secondOutcome = await second;
            Assert.AreEqual(DispatchStatus.Succeeded, secondOutcome.Status);
            Assert.AreEqual(11, secondOutcome.Value);
            Assert.IsFalse(sm.IsBusy);
            Assert.AreEqual(2, raiseCount);
        }

        [Test]
        public async Task CoalesceLatest_DuringActiveOrQueuedRejectIfBusy_ReturnsBusyRejected()
        {
            var sm = new CoalescedDispatchStateMachine();
            var adapter = new DummyAdapter();
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);

            // Queued RejectIfBusy
            Task<RevitDispatchOutcome<int>> queuedMutation = sm.Enqueue<IDummyAdapter, string, int>(
                "mutate",
                (a, req, ct, _) =>
                {
                    entered.Set();
                    release.Wait(ct);
                    return a.Execute(req);
                },
                RevitDispatchMode.RejectIfBusy,
                null,
                _ => true);

            RevitDispatchOutcome<int> whileQueued = await sm.Enqueue<IDummyAdapter, string, int>(
                "read1",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);
            Assert.AreEqual(DispatchStatus.BusyRejected, whileQueued.Status);

            // Active RejectIfBusy
            Task turnTask = Task.Run(() => ExecuteNextTurn(sm, adapter));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));

            RevitDispatchOutcome<int> whileActive = await sm.Enqueue<IDummyAdapter, string, int>(
                "read2",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);
            Assert.AreEqual(DispatchStatus.BusyRejected, whileActive.Status);

            release.Set();
            await turnTask;
            Assert.AreEqual(DispatchStatus.Succeeded, (await queuedMutation).Status);
        }

        [Test]
        public async Task CoalesceLatest_QueuedBehindActiveCoalesceTurn_ReRaisesAndExecutes()
        {
            var sm = new CoalescedDispatchStateMachine();
            var adapter = new DummyAdapter();
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            var raisedTurnIds = new List<long>();

            Task<RevitDispatchOutcome<int>> first = sm.Enqueue<IDummyAdapter, string, int>(
                "first",
                (a, req, ct, _) =>
                {
                    entered.Set();
                    release.Wait(ct);
                    return a.Execute(req);
                },
                RevitDispatchMode.CoalesceLatest,
                null,
                id => { raisedTurnIds.Add(id); return true; });

            Task turn1 = Task.Run(() => ExecuteNextTurn(sm, adapter, id => { raisedTurnIds.Add(id); return true; }));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));

            Task<RevitDispatchOutcome<int>> second = sm.Enqueue<IDummyAdapter, string, int>(
                "second",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                id => { raisedTurnIds.Add(id); return true; });

            Task<RevitDispatchOutcome<int>> third = sm.Enqueue<IDummyAdapter, string, int>(
                "third-req",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                id => { raisedTurnIds.Add(id); return true; });

            Assert.AreEqual(DispatchStatus.Superseded, (await second).Status);

            release.Set();
            await turn1;
            Assert.AreEqual(DispatchStatus.Succeeded, (await first).Status);
            Assert.IsTrue(sm.IsBusy);

            ExecuteNextTurn(sm, adapter);
            RevitDispatchOutcome<int> thirdOutcome = await third;
            Assert.AreEqual(DispatchStatus.Succeeded, thirdOutcome.Status);
            Assert.AreEqual(9, thirdOutcome.Value);
            Assert.IsFalse(sm.IsBusy);
            Assert.AreEqual(2, raisedTurnIds.Count);
        }

        [Test]
        public async Task RaiseDenied_RollsBackPendingSlotAndResetsIsBusy()
        {
            var sm = new CoalescedDispatchStateMachine();
            var busyTransitions = new List<bool>();
            sm.IsBusyChanged += (_, __) => busyTransitions.Add(sm.IsBusy);

            RevitDispatchOutcome<int> outcome = await sm.Enqueue<IDummyAdapter, string, int>(
                "denied",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.RejectIfBusy,
                null,
                _ => false);

            Assert.AreEqual(DispatchStatus.RaiseDenied, outcome.Status);
            Assert.IsFalse(sm.IsBusy);
            CollectionAssert.AreEqual(new[] { true, false }, busyTransitions);
        }

        [Test]
        public async Task ReRaiseDenied_OnTurnCompletion_FailsPendingSlotWithRaiseDenied()
        {
            var sm = new CoalescedDispatchStateMachine();
            var adapter = new DummyAdapter();
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);

            Task<RevitDispatchOutcome<int>> first = sm.Enqueue<IDummyAdapter, string, int>(
                "first",
                (a, req, ct, _) =>
                {
                    entered.Set();
                    release.Wait(ct);
                    return a.Execute(req);
                },
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);

            Task turn1 = Task.Run(() => ExecuteNextTurn(sm, adapter, _ => false));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));

            Task<RevitDispatchOutcome<int>> second = sm.Enqueue<IDummyAdapter, string, int>(
                "second",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);

            release.Set();
            await turn1;

            Assert.AreEqual(DispatchStatus.Succeeded, (await first).Status);
            Assert.AreEqual(DispatchStatus.RaiseDenied, (await second).Status);
            Assert.IsFalse(sm.IsBusy);
        }

        [Test]
        public async Task CancelCurrent_CancelsActiveTokenAndDrainsPendingSlot()
        {
            var sm = new CoalescedDispatchStateMachine();
            var adapter = new DummyAdapter();
            var entered = new ManualResetEventSlim(false);

            Task<RevitDispatchOutcome<int>> active = sm.Enqueue<IDummyAdapter, string, int>(
                "active",
                (a, req, ct, _) =>
                {
                    entered.Set();
                    WaitHandle.WaitAny(new[] { ct.WaitHandle }, TimeSpan.FromSeconds(5));
                    ct.ThrowIfCancellationRequested();
                    return a.Execute(req);
                },
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);

            Task turn1 = Task.Run(() => ExecuteNextTurn(sm, adapter));
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));

            Task<RevitDispatchOutcome<int>> pending = sm.Enqueue<IDummyAdapter, string, int>(
                "pending",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);

            sm.CancelCurrent();

            await turn1;
            Assert.AreEqual(DispatchStatus.Cancelled, (await active).Status);
            Assert.AreEqual(DispatchStatus.Cancelled, (await pending).Status);
            Assert.IsFalse(sm.IsBusy);
        }

        [Test]
        public async Task Dispose_IdleVsMidTurn_AndPostDisposeShortCircuit()
        {
            // Idle dispose
            var idleSm = new CoalescedDispatchStateMachine();
            Assert.IsTrue(idleSm.BeginDispose(out bool disposeImmediately));
            Assert.IsTrue(disposeImmediately);
            Assert.IsTrue(idleSm.IsDisposed);

            RevitDispatchOutcome<int> postDispose = await idleSm.Enqueue<IDummyAdapter, string, int>(
                "after",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.RejectIfBusy,
                null,
                _ => true);
            Assert.AreEqual(DispatchStatus.Cancelled, postDispose.Status);

            // Mid-turn non-cancelling dispose
            var nonCancellingSm = new CoalescedDispatchStateMachine(cancelOnDispose: false);
            var adapter = new DummyAdapter();
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);

            Task<RevitDispatchOutcome<int>> active = nonCancellingSm.Enqueue<IDummyAdapter, string, int>(
                "toast",
                (a, req, ct, _) =>
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(5));
                    Assert.IsFalse(ct.IsCancellationRequested);
                    return a.Execute(req);
                },
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);

            bool shouldDisposeOnComplete = false;
            Task turnTask = Task.Run(() =>
            {
                Assert.IsTrue(nonCancellingSm.TryBeginTurn(out var slot));
                var typed = (CoalescedDispatchStateMachine.DispatchSlot<IDummyAdapter, string, int>)slot!;
                typed.Execute(adapter);
                nonCancellingSm.CompleteTurn(typed.TurnId, out _, out shouldDisposeOnComplete);
            });

            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));

            Task<RevitDispatchOutcome<int>> pending = nonCancellingSm.Enqueue<IDummyAdapter, string, int>(
                "queued",
                (a, req, ct, _) => a.Execute(req),
                RevitDispatchMode.CoalesceLatest,
                null,
                _ => true);

            Assert.IsTrue(nonCancellingSm.BeginDispose(out bool immediateMidTurn));
            Assert.IsFalse(immediateMidTurn);
            Assert.AreEqual(DispatchStatus.Cancelled, (await pending).Status);

            release.Set();
            await turnTask;
            Assert.IsTrue(shouldDisposeOnComplete);
            Assert.AreEqual(DispatchStatus.Succeeded, (await active).Status);
        }
    }
}
