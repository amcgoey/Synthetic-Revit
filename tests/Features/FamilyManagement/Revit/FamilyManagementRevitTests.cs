using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using NUnit.Framework;
using Synthetic.Features.FamilyManagement;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.FamilyManagement
{
    /// <summary>
    /// Live isolated-document Revit integration tests for <see cref="FamilyAuditPurgeRunner"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class FamilyManagementRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void Run_AuditOnly_InspectsFamiliesWithoutMutatingHostOrLeakingDocuments()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            if (doc.IsModified)
            {
                doc.SaveAs(GetTempFilePath("audit_baseline.rvt"), new SaveAsOptions { OverwriteExistingFile = true });
            }
            Assert.IsFalse(doc.IsModified, "Precondition: baseline document must start unmodified.");

            DocumentVersion versionBefore = Document.GetDocumentVersion(doc);
            int docsBefore = App.Documents.Size;

            int editableFamilyCount = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Count(f => f.IsEditable && !f.IsInPlace);
            Assert.IsTrue(editableFamilyCount > 0, "Test template must contain at least one editable non-in-place family.");

            var hostChangedTransactions = new List<string>();
            EventHandler<DocumentChangedEventArgs> onDocChanged = (_, args) =>
            {
                if (Equals(args.GetDocument(), doc))
                {
                    hostChangedTransactions.AddRange(args.GetTransactionNames());
                }
            };

            App.DocumentChanged += onDocChanged;
            FamilyAuditPurgeOutcome outcome;
            try
            {
                outcome = FamilyAuditPurgeRunner.Run(
                    doc,
                    new FamilyAuditPurgeOptions
                    {
                        PurgeUnused = false,
                        PurgeExtensibleStorage = false
                    });
            }
            finally
            {
                App.DocumentChanged -= onDocChanged;
            }

            DocumentVersion versionAfter = Document.GetDocumentVersion(doc);
            Assert.IsFalse(doc.IsModified, "Audit-Only mode must leave the host document unmodified.");
            Assert.IsTrue(versionBefore.IsEqual(versionAfter), "Audit-Only mode must not advance DocumentVersion.");
            Assert.IsEmpty(hostChangedTransactions, "Audit-Only mode must not emit any host DocumentChanged transactions.");
            Assert.AreEqual(docsBefore, App.Documents.Size, "Audit-Only mode must close all opened family documents.");
            Assert.IsEmpty(outcome.Errors, "Audit-Only mode should complete without per-family errors.");
            Assert.AreEqual(editableFamilyCount, outcome.Results.Count, "Audit-Only mode should inspect every editable non-in-place family.");
        }

        [Test]
        public void Run_PurgeUnused_ReloadsInMemoryWithoutErrorsAndCapturesFailureReport()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            int editableFamilyCount = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Count(f => f.IsEditable && !f.IsInPlace);
            Assert.IsTrue(editableFamilyCount > 0, "Test template must contain at least one editable non-in-place family.");

            FamilyAuditPurgeOutcome outcome = FamilyAuditPurgeRunner.Run(
                doc,
                new FamilyAuditPurgeOptions
                {
                    PurgeUnused = true,
                    PurgeExtensibleStorage = false
                });

            Assert.AreEqual(docsBefore, App.Documents.Size, "PurgeUnused mode must close all opened family documents.");
            Assert.IsEmpty(outcome.Errors, "PurgeUnused mode should reload all editable families without InvalidOperationException or other errors.");
            Assert.AreEqual(editableFamilyCount, outcome.Results.Count, "PurgeUnused mode should report results for every editable non-in-place family.");
            Assert.IsNotNull(outcome.FailureReport, "FailureProcessingReport must be initialized on the outcome.");
            Assert.IsFalse(outcome.WasCancelled);
        }

        [Test]
        public void Run_WorksharedPurgeUnused_ChecksOutWorksetsAndSucceeds()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            Assert.IsTrue(doc.CanEnableWorksharing(), "Isolated test template must support enabling worksharing.");
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");
            Assert.IsTrue(doc.IsWorkshared, "Precondition: document must be workshared.");

            int docsBefore = App.Documents.Size;
            int editableFamilyCount = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Count(f => f.IsEditable && !f.IsInPlace);
            Assert.IsTrue(editableFamilyCount > 0, "Test template must contain at least one editable non-in-place family.");

            FamilyAuditPurgeOutcome outcome = FamilyAuditPurgeRunner.Run(
                doc,
                new FamilyAuditPurgeOptions
                {
                    PurgeUnused = true,
                    PurgeExtensibleStorage = false
                });

            Assert.IsNull(outcome.WorksetCheckoutError, "Workshared batch checkout should succeed without error.");
            Assert.IsFalse(outcome.WasCancelled);
            Assert.IsEmpty(outcome.Errors, "Workshared PurgeUnused mode should complete without per-family errors.");
            Assert.AreEqual(editableFamilyCount, outcome.Results.Count, "Workshared PurgeUnused mode should process all editable non-in-place families.");
            Assert.AreEqual(docsBefore, App.Documents.Size, "Workshared PurgeUnused mode must close all opened family documents.");
        }

        [Test]
        public void Run_WorksharedAuditOnly_SkipsCheckoutAndLeavesHostUnmodified()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            Assert.IsTrue(doc.CanEnableWorksharing(), "Isolated test template must support enabling worksharing.");
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");
            var saveAsOptions = new SaveAsOptions { OverwriteExistingFile = true };
            saveAsOptions.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true });
            doc.SaveAs(GetTempFilePath("workshared_audit_baseline.rvt"), saveAsOptions);
            Assert.IsFalse(doc.IsModified, "Precondition: baseline workshared document must start unmodified.");

            DocumentVersion versionBefore = Document.GetDocumentVersion(doc);
            int docsBefore = App.Documents.Size;

            var hostChangedTransactions = new List<string>();
            EventHandler<DocumentChangedEventArgs> onDocChanged = (_, args) =>
            {
                if (Equals(args.GetDocument(), doc))
                {
                    hostChangedTransactions.AddRange(args.GetTransactionNames());
                }
            };

            App.DocumentChanged += onDocChanged;
            FamilyAuditPurgeOutcome outcome;
            try
            {
                outcome = FamilyAuditPurgeRunner.Run(
                    doc,
                    new FamilyAuditPurgeOptions
                    {
                        PurgeUnused = false,
                        PurgeExtensibleStorage = false
                    });
            }
            finally
            {
                App.DocumentChanged -= onDocChanged;
            }

            DocumentVersion versionAfter = Document.GetDocumentVersion(doc);
            Assert.IsNull(outcome.WorksetCheckoutError);
            Assert.IsFalse(doc.IsModified, "Audit-Only mode on a workshared document must leave the host unmodified.");
            Assert.IsTrue(versionBefore.IsEqual(versionAfter), "Audit-Only mode on a workshared document must not advance DocumentVersion.");
            Assert.IsEmpty(hostChangedTransactions, "Audit-Only mode on a workshared document must not emit host DocumentChanged transactions.");
            Assert.AreEqual(docsBefore, App.Documents.Size);
            Assert.IsEmpty(outcome.Errors);
        }

        [Test]
        public void Run_PreRunCancellation_ReturnsCancelledWithoutMutatingHostOrLeakingDocuments()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            if (doc.IsModified)
            {
                doc.SaveAs(GetTempFilePath("preruncancel_baseline.rvt"), new SaveAsOptions { OverwriteExistingFile = true });
            }
            Assert.IsFalse(doc.IsModified, "Precondition: baseline document must start unmodified.");

            DocumentVersion versionBefore = Document.GetDocumentVersion(doc);
            int docsBefore = App.Documents.Size;

            var hostChangedTransactions = new List<string>();
            EventHandler<DocumentChangedEventArgs> onDocChanged = (_, args) =>
            {
                if (Equals(args.GetDocument(), doc))
                {
                    hostChangedTransactions.AddRange(args.GetTransactionNames());
                }
            };

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            App.DocumentChanged += onDocChanged;
            FamilyAuditPurgeOutcome outcome;
            try
            {
                outcome = FamilyAuditPurgeRunner.Run(
                    doc,
                    new FamilyAuditPurgeOptions { PurgeUnused = true },
                    cancellationToken: cts.Token);
            }
            finally
            {
                App.DocumentChanged -= onDocChanged;
            }

            DocumentVersion versionAfter = Document.GetDocumentVersion(doc);
            Assert.IsTrue(outcome.WasCancelled, "Pre-run cancellation must set WasCancelled = true.");
            Assert.IsNull(outcome.WorksetCheckoutError);
            Assert.IsEmpty(outcome.Results, "Pre-run cancellation must not process any families.");
            Assert.IsFalse(doc.IsModified, "Pre-run cancellation must leave host document unmodified.");
            Assert.IsTrue(versionBefore.IsEqual(versionAfter), "Pre-run cancellation must preserve DocumentVersion.");
            Assert.IsEmpty(hostChangedTransactions, "Pre-run cancellation must not open or commit any host transactions.");
            Assert.AreEqual(docsBefore, App.Documents.Size, "Pre-run cancellation must leave App.Documents.Size unchanged.");
        }

        [Test]
        public void Run_MidRunCancellation_RollsBackHostChangesAndClosesFamilyDocuments()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            if (doc.IsModified)
            {
                doc.SaveAs(GetTempFilePath("midruncancel_baseline.rvt"), new SaveAsOptions { OverwriteExistingFile = true });
            }
            Assert.IsFalse(doc.IsModified, "Precondition: baseline document must start unmodified.");

            int editableFamilyCount = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Count(f => f.IsEditable && !f.IsInPlace);
            Assert.GreaterOrEqual(editableFamilyCount, 2, "Test template must contain at least 2 editable non-in-place families.");

            int docsBefore = App.Documents.Size;

            using var cts = new CancellationTokenSource();
            int progressCount = 0;

            FamilyAuditPurgeOutcome outcome = FamilyAuditPurgeRunner.Run(
                doc,
                new FamilyAuditPurgeOptions { PurgeUnused = true },
                onProgress: _ =>
                {
                    progressCount++;
                    cts.Cancel();
                },
                cancellationToken: cts.Token);

            Assert.IsTrue(outcome.WasCancelled, "Mid-run cancellation must set WasCancelled = true.");
            Assert.AreEqual(1, progressCount, "Runner should stop at the loop boundary after cancellation.");
            Assert.Less(outcome.Results.Count, editableFamilyCount, "Mid-run cancellation must stop before processing all families.");
            Assert.IsFalse(doc.IsModified, "Mid-run cancellation must roll back the host TransactionGroup so host document is not modified.");
            Assert.AreEqual(docsBefore, App.Documents.Size, "Mid-run cancellation must close all opened family documents.");
        }
    }
}
