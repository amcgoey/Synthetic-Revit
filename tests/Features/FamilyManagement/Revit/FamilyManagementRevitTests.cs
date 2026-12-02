using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.ExtensibleStorage;
using NUnit.Framework;
using Synthetic.Features.FamilyManagement;
using Synthetic.Features.FamilyManagement.Utilities;
using Synthetic.Platform.Revit;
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

        private static readonly Guid HostAndTargetSchemaGuid = new Guid("A7D4E3B2-6C15-4D9A-8F20-3B5E7A9C1D42");
        private static readonly Guid ExceptionSchemaGuid = new Guid("B8E5F4C3-7D26-4E0B-9A31-4C6F8B0D2E53");

        [Test]
        public void Run_PurgeExtensibleStorage_ScopesPurgeToFamilyDocAndPreservesHostAndExceptions()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            Schema targetSchema = GetOrCreateTestSchema(HostAndTargetSchemaGuid, "SyntheticTestFamilyTargetSchema");
            Schema exceptionSchema = GetOrCreateTestSchema(ExceptionSchemaGuid, "SyntheticTestFamilyExceptionSchema");

            ElementId hostStorageId = ElementId.InvalidElementId;
            doc.ExecuteTransaction("Add Host Extensible Storage", FailurePipelines.ObserveOnly(), () =>
            {
                DataStorage hostStorage = DataStorage.Create(doc);
                var entity = new Entity(targetSchema);
                entity.Set("Payload", "HostValue");
                hostStorage.SetEntity(entity);
                hostStorageId = hostStorage.Id;
            });

            Family targetFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .First(f => f.IsEditable && !f.IsInPlace);
            string targetFamilyName = targetFamily.Name;

            Document familyDoc = TrackDocument(doc.EditFamily(targetFamily));
            try
            {
                familyDoc.ExecuteTransaction("Add Family Extensible Storage", FailurePipelines.ObserveOnly(), () =>
                {
                    DataStorage targetStorage = DataStorage.Create(familyDoc);
                    var targetEntity = new Entity(targetSchema);
                    targetEntity.Set("Payload", "FamilyTargetValue");
                    targetStorage.SetEntity(targetEntity);

                    DataStorage exceptionStorage = DataStorage.Create(familyDoc);
                    var exceptionEntity = new Entity(exceptionSchema);
                    exceptionEntity.Set("Payload", "FamilyExceptionValue");
                    exceptionStorage.SetEntity(exceptionEntity);
                });

                Family? seededFamily = familyDoc.LoadFamily(doc, new SafeFamilyLoadOptions());
                Assert.IsNotNull(seededFamily, "Precondition: seeded family must load into host document.");
            }
            finally
            {
                if (familyDoc.IsValidObject)
                {
                    familyDoc.Close(false);
                }
            }

            FamilyAuditPurgeOutcome outcome = FamilyAuditPurgeRunner.Run(
                doc,
                new FamilyAuditPurgeOptions
                {
                    PurgeUnused = false,
                    PurgeExtensibleStorage = true,
                    SchemaExceptions = new[] { "Exception" }
                });

            Assert.AreEqual(docsBefore, App.Documents.Size, "Schema purge must close all opened family documents.");
            Assert.IsEmpty(outcome.Errors, "Schema purge should complete without per-family errors.");

            Element? hostStorageAfter = doc.GetElement(hostStorageId);
            Assert.IsNotNull(hostStorageAfter, "Host DataStorage element must not be deleted by family-scoped purge.");
            Entity hostEntityAfter = hostStorageAfter!.GetEntity(targetSchema);
            Assert.IsTrue(hostEntityAfter.IsValid(), "Host Extensible Storage entity must survive family-scoped purge.");
            Assert.AreEqual("HostValue", hostEntityAfter.Get<string>("Payload"));

            Family reloadedFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .First(f => f.Name == targetFamilyName);

            Document reloadedFamilyDoc = TrackDocument(doc.EditFamily(reloadedFamily));
            try
            {
                List<Schema>? remainingSchemas = StorageUtil.GetDocumentSchemas(reloadedFamilyDoc);
                Assert.IsNotNull(remainingSchemas);
                Assert.IsFalse(
                    remainingSchemas!.Any(s => s.GUID == targetSchema.GUID),
                    "Target schema must be erased from the reloaded family document.");
                Assert.IsTrue(
                    remainingSchemas.Any(s => s.GUID == exceptionSchema.GUID),
                    "SchemaExceptions-matched schema must survive inside the reloaded family document.");
            }
            finally
            {
                if (reloadedFamilyDoc.IsValidObject)
                {
                    reloadedFamilyDoc.Close(false);
                }
            }
        }

        [Test]
        public void Run_PurgeExtensibleStorageOnly_ZeroMatch_SkipsReloadAndLeavesHostUnmodified()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            if (doc.IsModified)
            {
                doc.SaveAs(GetTempFilePath("schema_zero_match_baseline.rvt"), new SaveAsOptions { OverwriteExistingFile = true });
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

            List<string> allLoadedSchemaNames = Schema.ListSchemas()
                .Select(s => s.SchemaName)
                .Where(name => !string.IsNullOrEmpty(name))
                .Distinct()
                .ToList();

            App.DocumentChanged += onDocChanged;
            FamilyAuditPurgeOutcome outcome;
            try
            {
                outcome = FamilyAuditPurgeRunner.Run(
                    doc,
                    new FamilyAuditPurgeOptions
                    {
                        PurgeUnused = false,
                        PurgeExtensibleStorage = true,
                        SchemaExceptions = allLoadedSchemaNames
                    });
            }
            finally
            {
                App.DocumentChanged -= onDocChanged;
            }

            DocumentVersion versionAfter = Document.GetDocumentVersion(doc);
            Assert.IsEmpty(hostChangedTransactions, "Schema-only zero-match mode must not emit any host DocumentChanged transactions.");
            Assert.IsFalse(
                doc.IsModified,
                $"Schema-only zero-match mode must leave the host document unmodified. Transactions: [{string.Join(", ", hostChangedTransactions)}]; Results: [{string.Join(" | ", outcome.Results.Select(r => string.Join(":", r)))}]");
            Assert.IsTrue(versionBefore.IsEqual(versionAfter), "Schema-only zero-match mode must not advance DocumentVersion.");
            Assert.AreEqual(docsBefore, App.Documents.Size, "Schema-only zero-match mode must close all opened family documents.");
            Assert.IsEmpty(outcome.Errors, "Schema-only zero-match mode should complete without per-family errors.");
            Assert.AreEqual(editableFamilyCount, outcome.Results.Count, "Schema-only zero-match mode should inspect every editable non-in-place family.");
        }

        private static Schema GetOrCreateTestSchema(Guid guid, string schemaName)
        {
            Schema? existing = Schema.Lookup(guid);
            if (existing != null)
            {
                return existing;
            }

            var builder = new SchemaBuilder(guid);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.SetSchemaName(schemaName);
            builder.AddSimpleField("Payload", typeof(string));
            return builder.Finish();
        }
    }
}
