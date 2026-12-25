using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [RevitAdapterTest]
    public class StandardsExecutionPipelineRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void Execute_WithWriteDatabaseTrue_CallsSerializationEngineAndSucceeds()
        {
            WithRolledBackDocument(doc =>
            {
                var fakeEngine = new StubSerializationEngine();
                var fakeExport = new StubExportService();
                var fakeFamilyEnforcer = new FakeFamilyEnforcer();
                var pipeline = new StandardsExecutionPipeline(fakeEngine, fakeExport, fakeFamilyEnforcer);

                var model = new ElementModel { Name = "TestStandard", Class = "Autodesk.Revit.DB.TextNoteType" };
                var item = new StandardsExecutionItem(model)
                {
                    WillEnforce = true,
                    WillSave = false
                };

                bool toRevitCalled = false;
                fakeEngine.ToRevitHandler = (models, targetDoc, preprocessor) =>
                {
                    toRevitCalled = true;
                    Assert.AreSame(doc, targetDoc);
                    Assert.AreEqual(1, models.Count());
                    return new List<SerializationResultModel> { new SerializationResultModel(model) };
                };

                var options = new StandardsExecutionOptions
                {
                    WriteRevitDatabase = true,
                    SaveLocalFiles = false,
                    UseTransactionGroup = true
                };

                StandardsExecutionResult result = pipeline.Execute(doc, new[] { item }, options);

                Assert.IsTrue(toRevitCalled, "ToRevit should have been called.");
                Assert.IsTrue(result.Success, "Execution should be successful.");
                Assert.AreEqual(1, result.Items.Count);
                Assert.AreEqual(StandardsPipelineConstants.ActionCreated, result.Items[0].Action);
            });
        }

        [Test]
        public void Execute_WithSaveLocalFilesTrue_CallsExportService()
        {
            WithRolledBackDocument(doc =>
            {
                var fakeEngine = new StubSerializationEngine();
                var fakeExport = new StubExportService();
                var fakeFamilyEnforcer = new FakeFamilyEnforcer();
                var pipeline = new StandardsExecutionPipeline(fakeEngine, fakeExport, fakeFamilyEnforcer);

                var model = new ElementModel { Name = "TestStandard", Class = "Autodesk.Revit.DB.TextNoteType" };
                var item = new StandardsExecutionItem(model)
                {
                    WillEnforce = false,
                    WillSave = true
                };

                var options = new StandardsExecutionOptions
                {
                    WriteRevitDatabase = false,
                    SaveLocalFiles = true,
                    StandardsFilePath = @"C:\Temp\TestStandards.json"
                };

                StandardsExecutionResult result = pipeline.Execute(doc, new[] { item }, options);

                Assert.IsTrue(fakeExport.ExportCalled, "Export should have been called.");
                Assert.AreEqual(@"C:\Temp\TestStandards.json", fakeExport.TargetPathReceived);
                Assert.IsTrue(result.Success, "Execution should be successful.");
                Assert.AreEqual(StandardsPipelineConstants.ActionSaved, result.Items[0].Action);
            });
        }

        [Test]
        public void Execute_WhenAnyHostWriteFails_RollsBackAllHostChangesAtomically_MarksItemsRolledBack_AndSkipsFamilyAndExport()
        {
            WithRolledBackDocument(doc =>
            {
                string createdMaterialName = "AtomicRollback_TestMaterial_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                var fakeEngine = new StubSerializationEngine();
                var fakeExport = new StubExportService();
                var fakeFamilyEnforcer = new FakeFamilyEnforcer();
                bool familyEnforcerCalled = false;
                fakeFamilyEnforcer.EnforceWithReportHandler = (d, s, o, p, r, ct, fr) => { familyEnforcerCalled = true; };

                var pipeline = new StandardsExecutionPipeline(fakeEngine, fakeExport, fakeFamilyEnforcer);

                var goodModel = new MaterialModel { Name = createdMaterialName, Class = "Autodesk.Revit.DB.Material" };
                var failingModel = new ElementModel { Name = "BrokenStandard", Class = "Autodesk.Revit.DB.TextNoteType" };
                var items = new[]
                {
                    new StandardsExecutionItem(goodModel) { WillEnforce = true, WillSave = true },
                    new StandardsExecutionItem(failingModel) { WillEnforce = true, WillSave = true }
                };

                fakeEngine.ToRevitHandler = (models, targetDoc, preprocessor) =>
                {
                    targetDoc.ExecuteTransaction("Create Material In Batch", preprocessor ?? FailurePipelines.ObserveOnly(), () =>
                    {
                        Material.Create(targetDoc, createdMaterialName);
                    });

                    return new List<SerializationResultModel>
                    {
                        new SerializationResultModel(goodModel) { Action = StandardsPipelineConstants.ActionCreated },
                        new SerializationResultModel(failingModel, "Simulated host write failure.")
                    };
                };

                var options = new StandardsExecutionOptions
                {
                    WriteRevitDatabase = true,
                    SaveLocalFiles = true,
                    ProcessFamilies = true,
                    UseTransactionGroup = true
                };

                StandardsExecutionResult result = pipeline.Execute(doc, items, options);

                Assert.IsFalse(result.Success, "Execution must fail when any host write fails.");
                Assert.IsFalse(familyEnforcerCalled, "FamilyEnforcer must not run when host batch rolls back.");
                Assert.IsFalse(fakeExport.ExportCalled, "ExportService must not run when host batch rolls back.");

                bool materialExists = new FilteredElementCollector(doc)
                    .OfClass(typeof(Material))
                    .Cast<Material>()
                    .Any(m => m.Name == createdMaterialName);
                Assert.IsFalse(materialExists, "Atomic batch group rollback must revert the earlier created material.");

                Assert.AreEqual(StandardsPipelineConstants.ActionRolledBack, result.Items[0].Action,
                    "Innocent host item must be marked Rolled Back so StagingQueue does not purge it.");
                Assert.AreEqual(StandardsPipelineConstants.ActionFailed, result.Items[1].Action,
                    "Failing host item must remain marked Failed.");
                Assert.IsTrue(result.RawResults.All(r => !r.Success),
                    "All host RawResults must have Success == false after batch rollback so StagingQueue preserves all items.");
            });
        }

        [Test]
        public void Execute_WithProcessFamiliesTrue_RunsFamilyEnforcerAfterHostAssimilation_AndIsolatesFamilyFailure()
        {
            WithRolledBackDocument(doc =>
            {
                string createdMaterialName = "PostHost_TestMaterial_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                var fakeEngine = new StubSerializationEngine();
                var fakeExport = new StubExportService();
                var fakeFamilyEnforcer = new FakeFamilyEnforcer();
                var pipeline = new StandardsExecutionPipeline(fakeEngine, fakeExport, fakeFamilyEnforcer);

                var model = new MaterialModel { Name = createdMaterialName, Class = "Autodesk.Revit.DB.Material" };
                var item = new StandardsExecutionItem(model)
                {
                    WillEnforce = true,
                    WillSave = false
                };

                fakeEngine.ToRevitHandler = (models, targetDoc, preprocessor) =>
                {
                    targetDoc.ExecuteTransaction("Create Material", preprocessor ?? FailurePipelines.ObserveOnly(), () =>
                    {
                        Material.Create(targetDoc, createdMaterialName);
                    });
                    return new List<SerializationResultModel> { new SerializationResultModel(model) };
                };

                bool sawHostMaterialAfterAssimilation = false;
                bool docWasNotModifiableDuringFamilyEnforce = false;

                fakeFamilyEnforcer.EnforceWithReportHandler = (targetDoc, standards, opts, progress, dbResults, token, failureReport) =>
                {
                    docWasNotModifiableDuringFamilyEnforce = !targetDoc.IsModifiable;
                    sawHostMaterialAfterAssimilation = new FilteredElementCollector(targetDoc)
                        .OfClass(typeof(Material))
                        .Cast<Material>()
                        .Any(m => m.Name == createdMaterialName);

                    var failedFamilyModel = new ElementModel
                    {
                        Name = "FaultyFamily",
                        Class = "Autodesk.Revit.DB.Family"
                    };
                    dbResults.Add(new SerializationResultModel(failedFamilyModel, "Failed to update family document contents")
                    {
                        OperationTarget = StandardsPipelineConstants.TargetDatabase,
                        Action = StandardsPipelineConstants.ActionFailed,
                        Message = "Failed to update family document contents"
                    });

                    failureReport?.AddRecord(new FailureRecord(
                        Guid.NewGuid(),
                        FailureSeverityLevel.Warning,
                        "Family reload warning",
                        Array.Empty<long>(),
                        FailureHandlingAction.Deleted,
                        "Family:FaultyFamily"));
                };

                var options = new StandardsExecutionOptions
                {
                    WriteRevitDatabase = true,
                    SaveLocalFiles = false,
                    ProcessFamilies = true,
                    UseTransactionGroup = true
                };

                StandardsExecutionResult result = pipeline.Execute(doc, new[] { item }, options);

                Assert.IsTrue(docWasNotModifiableDuringFamilyEnforce, "Host batch group must be assimilated before FamilyEnforcer runs.");
                Assert.IsTrue(sawHostMaterialAfterAssimilation, "Host material must already be committed when FamilyEnforcer runs.");
                Assert.IsTrue(result.Success, "Overall execution should still succeed when an individual family fails in isolation.");
                Assert.That(result.ReportMarkdown, Does.Contain("FaultyFamily"));
                Assert.That(result.ReportMarkdown, Does.Contain("Failed to update family document contents"));
                Assert.That(result.ReportMarkdown, Does.Contain("Family reload warning"));
                Assert.AreEqual(1, result.FailureReport.Records.Count);
            });
        }

        [Test]
        public void Execute_WithCancellationTokenCancelled_AbortsAndReturnsFailure()
        {
            WithRolledBackDocument(doc =>
            {
                var fakeEngine = new StubSerializationEngine();
                var fakeExport = new StubExportService();
                var fakeFamilyEnforcer = new FakeFamilyEnforcer();
                var pipeline = new StandardsExecutionPipeline(fakeEngine, fakeExport, fakeFamilyEnforcer);

                var model = new ElementModel { Name = "TestStandard", Class = "Autodesk.Revit.DB.TextNoteType" };
                var item = new StandardsExecutionItem(model)
                {
                    WillEnforce = true,
                    WillSave = false
                };

                using var cts = new CancellationTokenSource();
                cts.Cancel();

                var options = new StandardsExecutionOptions
                {
                    WriteRevitDatabase = true,
                    SaveLocalFiles = false,
                    UseTransactionGroup = true
                };

                StandardsExecutionResult result = pipeline.Execute(doc, new[] { item }, options, cancellationToken: cts.Token);

                Assert.IsFalse(result.Success, "Execution should be marked unsuccessful on cancellation.");
                Assert.AreEqual(StandardsPipelineConstants.ActionCanceled, result.Items[0].Action);
                Assert.AreEqual("Execution cancelled by user.", result.Items[0].Message);
            });
        }

        [Test]
        public void Execute_PassesDeleteAllWarningsRecordedPreprocessor_AndSurfacesReportInExecutionSummaryViewModel()
        {
            WithRolledBackDocument(doc =>
            {
                var fakeEngine = new StubSerializationEngine();
                var fakeExport = new StubExportService();
                var fakeFamilyEnforcer = new FakeFamilyEnforcer();
                var pipeline = new StandardsExecutionPipeline(fakeEngine, fakeExport, fakeFamilyEnforcer);

                var model = new ElementModel { Name = "TestStandard", Class = "Autodesk.Revit.DB.TextNoteType" };
                var item = new StandardsExecutionItem(model)
                {
                    WillEnforce = true,
                    WillSave = false
                };

                fakeEngine.ToRevitHandler = (models, targetDoc, preprocessor) =>
                {
                    var composite = preprocessor as CompositeFailuresPreprocessor;
                    Assert.IsNotNull(composite, "Preprocessor should be a CompositeFailuresPreprocessor.");
                    Assert.IsTrue(composite!.AllowBlanketSuppression, "DeleteAllWarningsRecorded must enable AllowBlanketSuppression.");

                    composite.Report.AddRecord(new FailureRecord(
                        Guid.NewGuid(),
                        FailureSeverityLevel.Warning,
                        "Host warning captured",
                        Array.Empty<long>(),
                        FailureHandlingAction.Deleted,
                        "Host:TestStandard"));

                    return new List<SerializationResultModel> { new SerializationResultModel(model) };
                };

                var options = new StandardsExecutionOptions
                {
                    WriteRevitDatabase = true,
                    SaveLocalFiles = false,
                    UseTransactionGroup = true
                };

                StandardsExecutionResult result = pipeline.Execute(doc, new[] { item }, options);

                Assert.IsTrue(result.Success);
                Assert.IsTrue(result.FailureReport.WarningTripped);
                Assert.AreEqual(1, result.FailureReport.Records.Count);
                Assert.That(result.ReportMarkdown, Does.Contain("Host warning captured"));

                var summaryVm = StandardsExecutionSummaryBuilder.Build(
                    Array.Empty<ImportLogItem>(),
                    Array.Empty<SerializationResultModel>(),
                    result.FailureReport,
                    fileDialogService: null);
                Assert.IsTrue(summaryVm.HasWarnings);
                Assert.AreEqual(1, summaryVm.WarningsCount);
                Assert.That(summaryVm.GenerateMarkdown(), Does.Contain("Host warning captured"));
            });
        }

        [Test]
        public void Execute_PassesItemizedDetailLevel_AndPreservesRedirectionResultAcrossExportCloning()
        {
            WithRolledBackDocument(doc =>
            {
                var fakeEngine = new StubSerializationEngine();
                var fakeExport = new StubExportService();
                var fakeFamilyEnforcer = new FakeFamilyEnforcer();
                var pipeline = new StandardsExecutionPipeline(fakeEngine, fakeExport, fakeFamilyEnforcer);

                var model = new MaterialModel { Name = "AliasPrimary", Class = "Autodesk.Revit.DB.Material" };
                var item = new StandardsExecutionItem(model)
                {
                    WillEnforce = true,
                    WillSave = true
                };

                var redirection = new RedirectionResultModel
                {
                    InstancesCount = 3,
                    ParametersCount = 2
                };
                redirection.Items.Add(new RedirectionAuditItem
                {
                    TargetElementId = "101",
                    TargetCategory = "Walls",
                    ReferenceLocation = "Parameter:Material",
                    OldId = "200",
                    NewId = "300",
                    Phase = RedirectionPhase.Parameters,
                    Status = RedirectionItemStatus.Swapped,
                    Message = "Swapped alias reference."
                });

                fakeEngine.ToRevitHandler = (models, targetDoc, preprocessor) =>
                {
                    return new List<SerializationResultModel>
                    {
                        new SerializationResultModel(model)
                        {
                            OperationTarget = StandardsPipelineConstants.TargetDatabase,
                            Action = StandardsPipelineConstants.ActionMergedAlias,
                            Message = "Merged alias 'OldAlias'.",
                            RedirectionResult = redirection
                        }
                    };
                };

                var options = new StandardsExecutionOptions
                {
                    WriteRevitDatabase = true,
                    SaveLocalFiles = true,
                    StandardsFilePath = @"C:\Temp\AliasStandards.json",
                    UseTransactionGroup = true
                };

                StandardsExecutionResult result = pipeline.Execute(doc, new[] { item }, options);

                Assert.AreEqual(RedirectionDetailLevel.Itemized, fakeEngine.LastDetailLevel,
                    "StandardsExecutionPipeline must request RedirectionDetailLevel.Itemized from ToRevit.");
                Assert.IsTrue(fakeExport.ExportCalled);
                Assert.AreEqual(1, fakeExport.DbResultsReceived.Count);
                Assert.AreSame(redirection, fakeExport.DbResultsReceived[0].RedirectionResult,
                    "Cloning dbResults for export must preserve RedirectionResult.");

                SerializationResultModel dbRawResult = result.RawResults.First(r => r.OperationTarget == StandardsPipelineConstants.TargetDatabase);
                Assert.AreSame(redirection, dbRawResult.RedirectionResult);
                Assert.AreEqual(1, dbRawResult.RedirectionResult!.Items.Count);
                Assert.AreEqual(6, dbRawResult.RedirectionResult.PhaseMetrics.Count);
                Assert.That(result.ReportMarkdown, Does.Contain("| **Aliases Merged** | 1 |"));
            });
        }

        [Test]
        public void Execute_WhenHostRollsBack_PreservesRedirectionResultOnRolledBackClone()
        {
            WithRolledBackDocument(doc =>
            {
                var fakeEngine = new StubSerializationEngine();
                var fakeExport = new StubExportService();
                var fakeFamilyEnforcer = new FakeFamilyEnforcer();
                var pipeline = new StandardsExecutionPipeline(fakeEngine, fakeExport, fakeFamilyEnforcer);

                var mergedModel = new MaterialModel { Name = "PrimaryMat", Class = "Autodesk.Revit.DB.Material" };
                var failingModel = new MaterialModel { Name = "BrokenMat", Class = "Autodesk.Revit.DB.Material" };
                var items = new[]
                {
                    new StandardsExecutionItem(mergedModel) { WillEnforce = true, WillSave = false },
                    new StandardsExecutionItem(failingModel) { WillEnforce = true, WillSave = false }
                };

                var redirection = new RedirectionResultModel { ParametersCount = 1 };
                redirection.Items.Add(new RedirectionAuditItem
                {
                    TargetElementId = "555",
                    Phase = RedirectionPhase.Parameters,
                    Status = RedirectionItemStatus.Warning,
                    Message = "Captured before rollback."
                });

                fakeEngine.ToRevitHandler = (models, targetDoc, preprocessor) =>
                {
                    return new List<SerializationResultModel>
                    {
                        new SerializationResultModel(mergedModel)
                        {
                            Action = StandardsPipelineConstants.ActionMergedAlias,
                            RedirectionResult = redirection
                        },
                        new SerializationResultModel(failingModel, "Alias swap failed.")
                        {
                            Action = StandardsPipelineConstants.ActionAliasSwapFailed
                        }
                    };
                };

                var options = new StandardsExecutionOptions
                {
                    WriteRevitDatabase = true,
                    SaveLocalFiles = false,
                    UseTransactionGroup = true
                };

                StandardsExecutionResult result = pipeline.Execute(doc, items, options);

                Assert.IsFalse(result.Success);
                SerializationResultModel rolledBack = result.RawResults.First(r => r.Model == mergedModel);
                Assert.AreEqual(StandardsPipelineConstants.ActionRolledBack, rolledBack.Action);
                Assert.AreSame(redirection, rolledBack.RedirectionResult);
                Assert.That(result.ReportMarkdown, Does.Contain("| **Errors / Failed** | 2 |"));
            });
        }

        private sealed class StubSerializationEngine : IStandardSerializationEngine
        {
            public Func<IEnumerable<ObjectModel>, Document, IFailuresPreprocessor?, IEnumerable<SerializationResultModel>>? ToRevitHandler { get; set; }
            public RedirectionDetailLevel? LastDetailLevel { get; private set; }

            public IEnumerable<ObjectModel> ByRevit(IEnumerable<Element> elements, Document doc, bool isTemplate, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
                => Array.Empty<ObjectModel>();

            public IEnumerable<DuplicateClusterModel> Analyze(IEnumerable<ObjectModel> models, Document doc, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
                => Array.Empty<DuplicateClusterModel>();

            public IEnumerable<SerializationResultModel> ToRevit(IEnumerable<ObjectModel> models, Document doc, IProgress<string>? progress = null, CancellationToken cancellationToken = default, IFailuresPreprocessor? failuresPreprocessor = null, RedirectionDetailLevel detailLevel = RedirectionDetailLevel.SummaryOnly)
            {
                LastDetailLevel = detailLevel;
                if (ToRevitHandler != null)
                {
                    return ToRevitHandler(models, doc, failuresPreprocessor);
                }

                return models.Select(m => new SerializationResultModel(m));
            }

            public ObjectModel? ExtractCategory(Category category, Document doc, bool isTemplate) => null;

            public IEnumerable<Element> GatherRootElements(Document doc, IReadOnlyCollection<string>? selectedGroupings = null, CancellationToken cancellationToken = default)
                => Array.Empty<Element>();
        }

        private sealed class StubExportService : IStandardsExportService
        {
            public bool ExportCalled { get; private set; }
            public string? TargetPathReceived { get; private set; }
            public List<SerializationResultModel> DbResultsReceived { get; private set; } = new List<SerializationResultModel>();

            public List<SerializationResultModel> Export(
                List<QueueItemModel> fileItems,
                string? targetPath,
                List<SerializationResultModel> dbResults,
                HashSet<string> protectedPaths,
                out string? finalPathUsed)
            {
                ExportCalled = true;
                TargetPathReceived = targetPath;
                DbResultsReceived = dbResults.ToList();
                finalPathUsed = targetPath;
                return fileItems.Select(item => new SerializationResultModel(item.Model)).ToList();
            }
        }
    }
}
