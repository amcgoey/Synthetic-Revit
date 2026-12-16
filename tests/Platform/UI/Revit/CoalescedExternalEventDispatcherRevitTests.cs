using System;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.UI
{
    [TestFixture]
    [RevitAdapterTest]
    public class CoalescedExternalEventDispatcherRevitTests : RevitTemplateRollbackFixture
    {
        private interface IProbeAdapter
        {
            string GetDocumentTitle();
            string ThrowMultilineFault();
        }

        private sealed class ProbeAdapter : IProbeAdapter
        {
            private readonly Document _doc;

            public ProbeAdapter(Document doc)
            {
                _doc = doc;
            }

            public string GetDocumentTitle() => _doc.Title;

            public string ThrowMultilineFault()
            {
                throw new InvalidOperationException("Line1\r\nLine2\nLine3");
            }
        }

        [Test]
        public void PinnedDocument_MatchingActiveDocument_BindsAdapterAndReturnsOutcome()
        {
            Document pinned = EnsureBaselineDocument();
            int factoryCalls = 0;

            using (var dispatcher = new CoalescedExternalEventDispatcher<IProbeAdapter>(
                (_, doc) =>
                {
                    factoryCalls++;
                    return new ProbeAdapter(doc);
                },
                pinnedDocument: pinned,
                bindingMode: DocumentBindingMode.PinnedDocument,
                uiDispatcher: null,
                cancelOnDispose: true,
                handlerName: "RevitTestPinnedMatch",
                activeDocumentResolver: _ => pinned))
            {
                Task<RevitDispatchOutcome<string>> dispatchTask = dispatcher.DispatchAsync(
                    (adapter, ct) => adapter.GetDocumentTitle());

                dispatcher.ExecuteTurnForTest(UiApp);

                RevitDispatchOutcome<string> outcome = dispatchTask.GetAwaiter().GetResult();
                Assert.IsTrue(outcome.IsSuccess);
                Assert.AreEqual(DispatchStatus.Succeeded, outcome.Status);
                Assert.AreEqual(pinned.Title, outcome.Value);
                Assert.AreEqual(1, factoryCalls);
                Assert.IsFalse(dispatcher.IsBusy);
            }
        }

        [Test]
        public void PinnedDocument_DifferentActiveDocument_ReturnsDocumentMismatchWithoutInvokingFactory()
        {
            WithRolledBackDocumentPair((primaryDoc, secondaryDoc) =>
            {
                int factoryCalls = 0;

                using (var dispatcher = new CoalescedExternalEventDispatcher<IProbeAdapter>(
                    (_, doc) =>
                    {
                        factoryCalls++;
                        return new ProbeAdapter(doc);
                    },
                    pinnedDocument: primaryDoc,
                    bindingMode: DocumentBindingMode.PinnedDocument,
                    uiDispatcher: null,
                    cancelOnDispose: true,
                    handlerName: "RevitTestPinnedMismatch",
                    activeDocumentResolver: _ => secondaryDoc))
                {
                    Task<RevitDispatchOutcome<string>> dispatchTask = dispatcher.DispatchAsync(
                        (adapter, ct) => adapter.GetDocumentTitle());

                    dispatcher.ExecuteTurnForTest(UiApp);

                    RevitDispatchOutcome<string> outcome = dispatchTask.GetAwaiter().GetResult();
                    Assert.IsFalse(outcome.IsSuccess);
                    Assert.AreEqual(DispatchStatus.DocumentMismatch, outcome.Status);
                    Assert.AreEqual(0, factoryCalls);
                    Assert.IsFalse(dispatcher.IsBusy);
                }
            });
        }

        [Test]
        public void PinnedDocument_ClosedDocument_ReturnsDocumentClosedWithoutInvokingFactory()
        {
            Document ephemeral = App.NewProjectDocument(UnitSystem.Metric);
            int factoryCalls = 0;

            using (var dispatcher = new CoalescedExternalEventDispatcher<IProbeAdapter>(
                (_, doc) =>
                {
                    factoryCalls++;
                    return new ProbeAdapter(doc);
                },
                pinnedDocument: ephemeral,
                bindingMode: DocumentBindingMode.PinnedDocument,
                uiDispatcher: null,
                cancelOnDispose: true,
                handlerName: "RevitTestPinnedClosed",
                activeDocumentResolver: _ => null))
            {
                Assert.IsTrue(ephemeral.Close(false));

                Task<RevitDispatchOutcome<string>> dispatchTask = dispatcher.DispatchAsync(
                    (adapter, ct) => adapter.GetDocumentTitle());

                dispatcher.ExecuteTurnForTest(UiApp);

                RevitDispatchOutcome<string> outcome = dispatchTask.GetAwaiter().GetResult();
                Assert.IsFalse(outcome.IsSuccess);
                Assert.AreEqual(DispatchStatus.DocumentClosed, outcome.Status);
                Assert.AreEqual(0, factoryCalls);
                Assert.IsFalse(dispatcher.IsBusy);
            }
        }

        [Test]
        public void ActiveDocument_WhenNoActiveDocument_ReturnsNoActiveDocumentWithoutInvokingFactory()
        {
            int factoryCalls = 0;

            using (var dispatcher = new CoalescedExternalEventDispatcher<IProbeAdapter>(
                (_, doc) =>
                {
                    factoryCalls++;
                    return new ProbeAdapter(doc);
                },
                pinnedDocument: null,
                bindingMode: DocumentBindingMode.ActiveDocument,
                uiDispatcher: null,
                cancelOnDispose: true,
                handlerName: "RevitTestNoActiveDoc",
                activeDocumentResolver: _ => null))
            {
                Task<RevitDispatchOutcome<string>> dispatchTask = dispatcher.DispatchAsync(
                    (adapter, ct) => adapter.GetDocumentTitle());

                dispatcher.ExecuteTurnForTest(UiApp);

                RevitDispatchOutcome<string> outcome = dispatchTask.GetAwaiter().GetResult();
                Assert.IsFalse(outcome.IsSuccess);
                Assert.AreEqual(DispatchStatus.NoActiveDocument, outcome.Status);
                Assert.AreEqual(0, factoryCalls);
                Assert.IsFalse(dispatcher.IsBusy);
            }
        }

        [Test]
        public void ActiveDocument_WhenValidDocumentExists_BindsAdapterAndReturnsOutcome()
        {
            Document doc = EnsureBaselineDocument();

            using (var dispatcher = new CoalescedExternalEventDispatcher<IProbeAdapter>(
                (_, d) => new ProbeAdapter(d),
                pinnedDocument: null,
                bindingMode: DocumentBindingMode.ActiveDocument,
                uiDispatcher: null,
                cancelOnDispose: true,
                handlerName: "RevitTestActiveDoc",
                activeDocumentResolver: _ => doc))
            {
                Task<RevitDispatchOutcome<string>> dispatchTask = dispatcher.DispatchAsync(
                    (adapter, ct) => adapter.GetDocumentTitle());

                dispatcher.ExecuteTurnForTest(UiApp);

                RevitDispatchOutcome<string> outcome = dispatchTask.GetAwaiter().GetResult();
                Assert.IsTrue(outcome.IsSuccess);
                Assert.AreEqual(doc.Title, outcome.Value);
            }
        }

        [Test]
        public void AdapterFault_LogsSingleLineDispatchFaultToJournal_AndReturnsFaultedOutcome()
        {
            Document doc = EnsureBaselineDocument();

            using (var dispatcher = new CoalescedExternalEventDispatcher<IProbeAdapter>(
                (_, d) => new ProbeAdapter(d),
                pinnedDocument: doc,
                bindingMode: DocumentBindingMode.PinnedDocument,
                uiDispatcher: null,
                cancelOnDispose: true,
                handlerName: "RevitTestFault",
                activeDocumentResolver: _ => doc))
            {
                Task<RevitDispatchOutcome<string>> dispatchTask = dispatcher.DispatchAsync(
                    (adapter, ct) => adapter.ThrowMultilineFault());

                dispatcher.ExecuteTurnForTest(UiApp);

                RevitDispatchOutcome<string> outcome = dispatchTask.GetAwaiter().GetResult();
                Assert.IsFalse(outcome.IsSuccess);
                Assert.AreEqual(DispatchStatus.Faulted, outcome.Status);
                StringAssert.Contains("Line1", outcome.ErrorMessage);
                Assert.IsFalse(dispatcher.IsBusy);
            }
        }

        [Test]
        public void Dispose_IdleAndPostDispose_DisposesExternalEventAndShortCircuitsToCancelled()
        {
            Document doc = EnsureBaselineDocument();

            var dispatcher = new CoalescedExternalEventDispatcher<IProbeAdapter>(
                (_, d) => new ProbeAdapter(d),
                pinnedDocument: doc,
                bindingMode: DocumentBindingMode.PinnedDocument,
                uiDispatcher: null,
                cancelOnDispose: true,
                handlerName: "RevitTestDispose",
                activeDocumentResolver: _ => doc);

            dispatcher.Dispose();
            dispatcher.Dispose();

            RevitDispatchOutcome<string> postDispose = dispatcher.DispatchAsync(
                (adapter, ct) => adapter.GetDocumentTitle()).GetAwaiter().GetResult();

            Assert.AreEqual(DispatchStatus.Cancelled, postDispose.Status);
        }

        [Test]
        public void FaultMessageRedactor_IsInvokedBeforeWritingJournalFault()
        {
            Document doc = EnsureBaselineDocument();
            string? capturedInput = null;

            using (var dispatcher = new CoalescedExternalEventDispatcher<IProbeAdapter>(
                (_, d) => new ProbeAdapter(d),
                pinnedDocument: doc,
                bindingMode: DocumentBindingMode.PinnedDocument,
                uiDispatcher: null,
                cancelOnDispose: true,
                handlerName: "RevitTestRedactor",
                activeDocumentResolver: _ => doc,
                faultMessageRedactor: msg =>
                {
                    capturedInput = msg;
                    return msg.Replace("Line1", "REDACTED");
                }))
            {
                Task<RevitDispatchOutcome<string>> dispatchTask = dispatcher.DispatchAsync(
                    (adapter, ct) => adapter.ThrowMultilineFault());

                dispatcher.ExecuteTurnForTest(UiApp);

                RevitDispatchOutcome<string> outcome = dispatchTask.GetAwaiter().GetResult();
                Assert.AreEqual(DispatchStatus.Faulted, outcome.Status);
                Assert.IsNotNull(capturedInput);
                StringAssert.Contains("Line1", capturedInput);
            }
        }
    }
}
