using System;
using System.Collections.Generic;
using System.Linq;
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
    }
}
