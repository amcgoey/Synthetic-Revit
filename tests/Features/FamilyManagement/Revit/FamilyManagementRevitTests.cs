using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.ExtensibleStorage;
using NUnit.Framework;
using Synthetic.Features.FamilyManagement;
using Synthetic.Features.FamilyManagement.Utilities;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.FamilyManagement
{
    /// <summary>
    /// Live isolated-document Revit integration tests for <see cref="FamilyAuditPurgeRunner"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class FamilyManagementRevitTests : RevitIsolatedDocumentFixture
    {
        private const string FamilyFixtureFileName = "FamilyManagementTestFixture2023.rvt";
        private const string UnusedPurgeableTypeName = "Synthetic_Unused_Purgeable_Type";

        private Document OpenIsolatedFamilyFixtureCopy()
        {
            string fixturePath = Path.Combine(
                TestPathHelper.GetProjectRoot(),
                "tests",
                "Assets",
                "test_models",
                FamilyFixtureFileName);

            Assert.IsTrue(
                File.Exists(fixturePath),
                $"Expected checked-in Revit 2023 family management test fixture at '{fixturePath}'.");

            return OpenIsolatedModelCopy(fixturePath);
        }

        [Test]
        public void Run_AuditOnly_InspectsFamiliesWithoutMutatingHostOrLeakingDocuments()
        {
            Document doc = OpenIsolatedFamilyFixtureCopy();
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
            Assert.GreaterOrEqual(editableFamilyCount, 2, "Family management fixture must contain at least 2 editable non-in-place families.");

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
            Document doc = OpenIsolatedFamilyFixtureCopy();
            int docsBefore = App.Documents.Size;

            int editableFamilyCount = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Count(f => f.IsEditable && !f.IsInPlace);
            Assert.GreaterOrEqual(editableFamilyCount, 2, "Family management fixture must contain at least 2 editable non-in-place families.");

            bool hasUnusedPurgeableType = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .Any(s => string.Equals(s.Name, UnusedPurgeableTypeName, StringComparison.Ordinal));
            Assert.IsTrue(
                hasUnusedPurgeableType,
                $"Precondition: family management fixture must contain purgeable unused type '{UnusedPurgeableTypeName}'.");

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
            Document doc = OpenIsolatedFamilyFixtureCopy();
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

                Family? seededFamily = familyDoc.LoadFamily(doc, FamilyLoadOptions.PreserveParameters);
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
            Document doc = OpenIsolatedFamilyFixtureCopy();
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
            Assert.GreaterOrEqual(editableFamilyCount, 2, "Family management fixture must contain at least 2 editable non-in-place families.");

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

        [Test]
        public void Run_WorksharedPurgeUnused_ChecksOutWorksetsAndSucceeds()
        {
            Document doc = OpenIsolatedFamilyFixtureCopy();
            Assert.IsTrue(doc.CanEnableWorksharing(), "Isolated family management fixture must support enabling worksharing.");
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");
            Assert.IsTrue(doc.IsWorkshared, "Precondition: document must be workshared.");

            int docsBefore = App.Documents.Size;
            int editableFamilyCount = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Count(f => f.IsEditable && !f.IsInPlace);
            Assert.GreaterOrEqual(editableFamilyCount, 2, "Family management fixture must contain at least 2 editable non-in-place families.");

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
            Document doc = OpenIsolatedFamilyFixtureCopy();
            Assert.IsTrue(doc.CanEnableWorksharing(), "Isolated family management fixture must support enabling worksharing.");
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
            Document doc = OpenIsolatedFamilyFixtureCopy();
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
            Document doc = OpenIsolatedFamilyFixtureCopy();
            if (doc.IsModified)
            {
                doc.SaveAs(GetTempFilePath("midruncancel_baseline.rvt"), new SaveAsOptions { OverwriteExistingFile = true });
            }
            Assert.IsFalse(doc.IsModified, "Precondition: baseline document must start unmodified.");

            int editableFamilyCount = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Count(f => f.IsEditable && !f.IsInPlace);
            Assert.GreaterOrEqual(editableFamilyCount, 2, "Family management fixture must contain at least 2 editable non-in-place families.");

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

        [Test]
        public void DocumentUtilPurge_NullArguments_ThrowsArgumentNullException()
        {
            Document doc = OpenIsolatedFamilyFixtureCopy();

            Assert.Throws<ArgumentNullException>(() => DocumentUtil.Purge(null!, doc));
            Assert.Throws<ArgumentNullException>(() => DocumentUtil.Purge(App, null!));
        }

        [Test]
        public void DocumentUtilPurge_RepeatedCalls_DoNotLeakFailuresProcessingHandlers()
        {
            Document doc = OpenIsolatedFamilyFixtureCopy();

            Level? level = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .FirstOrDefault();
            Assert.IsNotNull(level, "Precondition: family management fixture must contain at least one Level.");

            Family? targetFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(targetFamily, "Precondition: family management fixture must contain at least one editable non-in-place family.");

            const int purgeIterations = 3;
            Document familyDoc = TrackDocument(doc.EditFamily(targetFamily!));
            try
            {
                for (int i = 0; i < purgeIterations; i++)
                {
                    DocumentUtil.Purge(App, familyDoc);
                }
            }
            finally
            {
                if (familyDoc.IsValidObject)
                {
                    familyDoc.Close(false);
                }
            }

            string journalPath = App.RecordingJournalFilename;
            Assert.IsFalse(string.IsNullOrWhiteSpace(journalPath), "Precondition: App.RecordingJournalFilename must be available.");
            Assert.IsTrue(File.Exists(journalPath), $"Precondition: recording journal must exist at '{journalPath}'.");

            string probeMarker = $"SYNTHETIC_ETRANSMIT_LEAK_PROBE_{Guid.NewGuid():N}";
            long offsetBeforeFailure = GetFileLength(journalPath);
            App.WriteJournalComment(probeMarker, timeStamp: false);

            bool sawRoomNotEnclosed = false;
            CreateUnenclosedRoom(doc, level!, () => sawRoomNotEnclosed = true);

            Assert.IsTrue(sawRoomNotEnclosed, "Precondition: controlled RoomNotEnclosed failure must fire during probe transaction.");

            string journalDelta = ReadFileFromOffset(journalPath, offsetBeforeFailure);
            Assert.That(
                journalDelta,
                Does.Contain(probeMarker),
                "Precondition: recording journal delta must include the probe marker.");

            int eTransmitErrorCount = journalDelta
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Count(line => line.IndexOf("eTransmit - can't handle a warning or error", StringComparison.OrdinalIgnoreCase) >= 0);

            Assert.AreEqual(
                0,
                eTransmitErrorCount,
                $"Expected zero leaked eTransmit FailuresProcessing error lines after {purgeIterations} DocumentUtil.Purge calls, but found {eTransmitErrorCount}.");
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

        private static long GetFileLength(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return stream.Length;
        }

        private static string ReadFileFromOffset(string path, long offset)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (offset > 0 && offset <= stream.Length)
            {
                stream.Seek(offset, SeekOrigin.Begin);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
    }
}
