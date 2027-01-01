using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using NUnit.Framework;
using Synthetic.Features.FamilyManagement.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.FamilyManagement
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class AnnotationFamilyReinserterRevitTests : RevitIsolatedDocumentFixture
    {
        private bool _previousSuppressUI;

        protected override void OnTestSetUp()
        {
            _previousSuppressUI = ProgressCoordinator.SuppressUI;
            ProgressCoordinator.SuppressUI = true;
        }

        protected override void OnTestTearDown()
        {
            ProgressCoordinator.SuppressUI = _previousSuppressUI;
            ProgressCoordinator.ForceCancel = false;
        }

        [Test]
        public void ForceReinsertAnnotation_ReloadsAnnotationFamilies_WithZeroErrorsAndSingleAssimilatedGroup()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            List<string> expectedFamilies = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.FamilyCategory != null
                    && f.FamilyCategory.CategoryType == CategoryType.Annotation
                    && f.IsEditable
                    && !f.IsInPlace)
                .Select(f => f.Name)
                .ToList();

            Assert.IsNotEmpty(expectedFamilies, "Test template must contain at least one editable annotation family.");

            var committedTransactionNames = new List<string>();
            var rolledBackOperations = new List<UndoOperation>();
            EventHandler<DocumentChangedEventArgs> onDocChanged = (_, args) =>
            {
                if (!ReferenceEquals(args.GetDocument(), doc) && !args.GetDocument().Equals(doc))
                {
                    return;
                }

                if (args.Operation == UndoOperation.TransactionCommitted)
                {
                    committedTransactionNames.AddRange(args.GetTransactionNames());
                }
                else if (args.Operation == UndoOperation.TransactionRolledBack
                    || args.Operation == UndoOperation.TransactionGroupRolledBack)
                {
                    rolledBackOperations.Add(args.Operation);
                }
            };

            var processed = new List<string>();
            App.DocumentChanged += onDocChanged;
            AnnotationReinsertOutcome outcome;
            try
            {
                outcome = AnnotationFamilyReinserter.ForceReinsertAnnotation(
                    doc,
                    name => processed.Add(name),
                    CancellationToken.None);
            }
            finally
            {
                App.DocumentChanged -= onDocChanged;
            }

            Assert.IsFalse(outcome.WasCancelled);
            Assert.IsNull(outcome.WorksetCheckoutError);
            Assert.IsEmpty(outcome.Errors);
            Assert.IsFalse(outcome.HasErrors);
            CollectionAssert.AreEquivalent(expectedFamilies, outcome.ReloadedFamilies);
            CollectionAssert.AreEquivalent(expectedFamilies, processed);
            Assert.AreEqual(docsBefore, App.Documents.Size, "All family documents must be closed.");
            Assert.AreEqual(expectedFamilies.Count, committedTransactionNames.Count,
                "Each reloaded family should commit once inside the assimilated TransactionGroup.");
            Assert.IsEmpty(rolledBackOperations, "No transactions or groups should roll back on success.");
        }

        [Test]
        public void ForceReinsertAnnotation_WhenOneFamilyFails_IsolatesErrorAndContinuesRemainingFamilies()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            IReadOnlyList<Family> eligibleFamilies = AnnotationFamilyReinserter.GetEligibleAnnotationFamilies(doc);
            Assert.GreaterOrEqual(eligibleFamilies.Count, 2,
                "Test template must contain at least 2 editable annotation families to verify fault isolation.");

            string failingFamilyName = eligibleFamilies[0].Name;
            List<string> expectedReloaded = eligibleFamilies
                .Skip(1)
                .Select(f => f.Name)
                .ToList();

            AnnotationReinsertOutcome outcome = AnnotationFamilyReinserter.ForceReinsertAnnotation(
                doc,
                onFamilyProcessed: null,
                CancellationToken.None,
                (hostDoc, family) =>
                {
                    if (string.Equals(family.Name, failingFamilyName, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Simulated family edit failure.");
                    }

                    return hostDoc.EditFamily(family);
                });

            Assert.IsFalse(outcome.WasCancelled);
            Assert.IsTrue(outcome.HasErrors);
            Assert.AreEqual(1, outcome.Errors.Count);
            Assert.AreEqual(failingFamilyName, outcome.Errors[0].FamilyName);
            StringAssert.Contains("Simulated family edit failure.", outcome.Errors[0].ErrorMessage);
            CollectionAssert.AreEquivalent(expectedReloaded, outcome.ReloadedFamilies);
            Assert.AreEqual(docsBefore, App.Documents.Size, "All family documents must be closed even after per-family failure.");
        }

        [Test]
        public void ForceReinsertAnnotation_EditFamilyOverride_NullValidAndThrowing_CleansUpLocallyWithoutLeaking()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            IReadOnlyList<Family> eligibleFamilies = AnnotationFamilyReinserter.GetEligibleAnnotationFamilies(doc);
            Assert.GreaterOrEqual(eligibleFamilies.Count, 3,
                "Test template must contain at least 3 editable annotation families to test null, valid, and throwing overrides.");

            string nullFamilyName = eligibleFamilies[0].Name;
            string throwingFamilyName = eligibleFamilies[1].Name;
            List<string> expectedReloaded = eligibleFamilies
                .Skip(2)
                .Select(f => f.Name)
                .ToList();

            int validOverrideCallCount = 0;
            AnnotationReinsertOutcome outcome = AnnotationFamilyReinserter.ForceReinsertAnnotation(
                doc,
                onFamilyProcessed: null,
                CancellationToken.None,
                (hostDoc, family) =>
                {
                    if (string.Equals(family.Name, nullFamilyName, StringComparison.Ordinal))
                    {
                        return null;
                    }

                    if (string.Equals(family.Name, throwingFamilyName, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Simulated override exception.");
                    }

                    validOverrideCallCount++;
                    return hostDoc.EditFamily(family);
                });

            Assert.IsFalse(outcome.WasCancelled);
            Assert.IsTrue(outcome.HasErrors);
            Assert.AreEqual(2, outcome.Errors.Count);
            Assert.AreEqual(expectedReloaded.Count, validOverrideCallCount);

            AnnotationReinsertError nullError = outcome.Errors.Single(e => e.FamilyName == nullFamilyName);
            StringAssert.Contains("null or an invalid family document", nullError.ErrorMessage);

            AnnotationReinsertError throwingError = outcome.Errors.Single(e => e.FamilyName == throwingFamilyName);
            StringAssert.Contains("Simulated override exception.", throwingError.ErrorMessage);

            CollectionAssert.AreEquivalent(expectedReloaded, outcome.ReloadedFamilies);
            Assert.AreEqual(docsBefore, App.Documents.Size,
                "Local CloseAndDispose cleanup for editFamilyOverride must leave App.Documents.Size unchanged.");
        }

        [Test]
        public void ForceReinsertAnnotation_SuppressesRoomNotEnclosed_LeavesUnrelatedWarningsIntact_AndDetachesFailuresProcessing()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            Level? level = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .FirstOrDefault();
            Assert.IsNotNull(level, "Test template must contain at least one Level.");

            // Seed an unenclosed room before ForceReinsertAnnotation so any RoomNotEnclosed warning
            // raised during family reload is actively suppressed without errors.
            CreateUnenclosedRoom(doc, level!, onRoomNotEnclosedObserved: null);

            int warningsBefore = doc.GetWarnings().Count;

            AnnotationReinsertOutcome outcome = AnnotationFamilyReinserter.ForceReinsertAnnotation(doc);

            Assert.IsFalse(outcome.WasCancelled);
            Assert.IsEmpty(outcome.Errors);
            Assert.GreaterOrEqual(doc.GetWarnings().Count, warningsBefore,
                "Existing warnings in the host document must remain intact.");

            // Verify FailuresProcessing is detached after ForceReinsertAnnotation by posting RoomNotEnclosed
            // and asserting a downstream FailuresProcessing handler still observes it (while deleting it to avoid modal UI).
            bool sawRoomNotEnclosed = false;
            CreateUnenclosedRoom(doc, level!, () => sawRoomNotEnclosed = true);

            Assert.IsTrue(sawRoomNotEnclosed,
                "FailuresProcessing must be detached after ForceReinsertAnnotation so subsequent RoomNotEnclosed warnings are not suppressed.");
        }

        private void CreateUnenclosedRoom(Document doc, Level level, Action? onRoomNotEnclosedObserved)
        {
            EventHandler<FailuresProcessingEventArgs> testFailuresHandler = (_, args) =>
            {
                FailuresAccessor fa = args.GetFailuresAccessor();
                bool deleted = false;
                foreach (FailureMessageAccessor failure in fa.GetFailureMessages())
                {
                    if (failure.GetFailureDefinitionId() == BuiltInFailures.RoomFailures.RoomNotEnclosed)
                    {
                        onRoomNotEnclosedObserved?.Invoke();
                        fa.DeleteWarning(failure);
                        deleted = true;
                    }
                }

                args.SetProcessingResult(deleted
                    ? FailureProcessingResult.ProceedWithCommit
                    : FailureProcessingResult.Continue);
            };

            App.FailuresProcessing += testFailuresHandler;
            try
            {
                doc.ExecuteTransaction("Create Unenclosed Room", FailurePipelines.ObserveOnly(), () =>
                {
                    doc.Create.NewRoom(level, new UV(5, 5));
                });
            }
            finally
            {
                App.FailuresProcessing -= testFailuresHandler;
            }
        }

        [Test]
        public void ForceReinsertAnnotation_WorksharedModel_ChecksOutWorksetsAndReloadsCleanly()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            Assert.IsTrue(doc.CanEnableWorksharing(), "Test template must support enabling worksharing.");
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            AnnotationReinsertOutcome outcome = AnnotationFamilyReinserter.ForceReinsertAnnotation(doc);

            Assert.IsFalse(outcome.WasCancelled);
            Assert.IsNull(outcome.WorksetCheckoutError);
            Assert.IsEmpty(outcome.Errors);
            Assert.IsNotEmpty(outcome.ReloadedFamilies);
            Assert.AreEqual(docsBefore, App.Documents.Size, "All family documents must be closed.");
        }

        [Test]
        public void ForceReinsertAnnotation_WhenCancelledMidBatch_RollsBackAtomicallyAndPreservesDocumentVersion()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;
            DocumentVersion versionBefore = Document.GetDocumentVersion(doc);
            bool modifiedBefore = doc.IsModified;

            var rolledBackGroupNames = new List<string>();
            EventHandler<DocumentChangedEventArgs> onDocChanged = (_, args) =>
            {
                if (!ReferenceEquals(args.GetDocument(), doc) && !args.GetDocument().Equals(doc))
                {
                    return;
                }

                if (args.Operation == UndoOperation.TransactionGroupRolledBack)
                {
                    rolledBackGroupNames.AddRange(args.GetTransactionNames());
                }
            };

            using var cts = new CancellationTokenSource();
            int callbackCount = 0;

            App.DocumentChanged += onDocChanged;
            AnnotationReinsertOutcome outcome;
            try
            {
                outcome = AnnotationFamilyReinserter.ForceReinsertAnnotation(
                    doc,
                    _ =>
                    {
                        callbackCount++;
                        cts.Cancel();
                    },
                    cts.Token);
            }
            finally
            {
                App.DocumentChanged -= onDocChanged;
            }

            Assert.IsTrue(outcome.WasCancelled, "Outcome must report WasCancelled = true.");
            Assert.IsEmpty(outcome.ReloadedFamilies, "Rolled-back batch must report zero reloaded families.");
            Assert.AreEqual(1, callbackCount, "Loop should stop after the first family triggers cancellation.");
            Assert.AreEqual(modifiedBefore, doc.IsModified, "Document modified state must be restored on rollback.");
            Assert.IsTrue(versionBefore.IsEqual(Document.GetDocumentVersion(doc)),
                "DocumentVersion must remain unchanged after atomic cancellation rollback.");
            Assert.AreEqual(docsBefore, App.Documents.Size, "All family documents must be closed on cancellation.");
            Assert.IsNotEmpty(rolledBackGroupNames,
                "TransactionGroup.RollBack should be recorded in App.DocumentChanged.");
        }
    }
}
