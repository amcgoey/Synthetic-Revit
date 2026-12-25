using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class StandardsExecutionPipelineViewModelTests
    {
        private FakeStandardsManagementAdapter _adapter = null!;
        private SynchronousRevitDispatcher<IStandardsManagementAdapter> _dispatcher = null!;
        private FakeStandardsDialogService _standardsDialogService = null!;
        private FakeExecutionSummaryDialogService _executionSummaryDialogService = null!;
        private FakeFileDialogService _fileDialogService = null!;
        private FakeGuardrailPromptService _guardrailService = null!;
        private FakeUserPromptService _userPromptService = null!;
        private StandardsExportService _exportService = null!;
        private string _tempSavePath = null!;

        [SetUp]
        public void Setup()
        {
            _adapter = new FakeStandardsManagementAdapter();
            _dispatcher = new SynchronousRevitDispatcher<IStandardsManagementAdapter>(_adapter);
            _standardsDialogService = new FakeStandardsDialogService();
            _executionSummaryDialogService = new FakeExecutionSummaryDialogService();
            _fileDialogService = new FakeFileDialogService();
            _guardrailService = new FakeGuardrailPromptService(GuardrailResult.Overwrite);
            _userPromptService = new FakeUserPromptService();
            _exportService = new StandardsExportService(_guardrailService, _fileDialogService);
            _tempSavePath = Path.Combine(Path.GetTempPath(), $"SyntheticPipeline_{Guid.NewGuid():N}.json");
            _fileDialogService.PresetPath = _tempSavePath;
        }

        [TearDown]
        public void TearDown()
        {
            if (File.Exists(_tempSavePath))
            {
                try { File.Delete(_tempSavePath); } catch { }
            }
            string logPath = Path.ChangeExtension(_tempSavePath, ".log.md");
            if (File.Exists(logPath))
            {
                try { File.Delete(logPath); } catch { }
            }
        }

        private ProjectStandardsDashboardViewModel CreateDashboard(ActiveDocumentContext? initialContext = null)
        {
            return new ProjectStandardsDashboardViewModel(
                _dispatcher,
                _standardsDialogService,
                _executionSummaryDialogService,
                _fileDialogService,
                _exportService,
                _userPromptService,
                new FindReplaceService(),
                new PocoIdentityService(),
                initialContext);
        }

        [Test]
        public void RunQueue_SaveOnly_BypassesDispatcherCompletely_EvenWithoutActiveDocument()
        {
            using var dashboard = CreateDashboard(new ActiveDocumentContext
            {
                HasActiveDocument = false,
                DefaultSaveFilePath = _tempSavePath
            });
            var vm = dashboard.StandardsExecutionPipelineViewModel;
            vm.SaveFilePath = _tempSavePath;

            var model = new MaterialModel { Name = "OfflineMat", Class = "Autodesk.Revit.DB.Material" };
            var item = new QueueItemModel(model, willEnforce: false, willSave: true);
            dashboard.StagingQueue.Add(item);

            vm.RunQueueCommand.Execute(null!);

            Assert.AreEqual(0, _adapter.ExecuteStandardsPlanCallCount, "Save-only execution must bypass Revit dispatcher.");
            Assert.IsTrue(File.Exists(_tempSavePath), "Save-only execution must write JSON on UI thread.");
            string logPath = Path.ChangeExtension(_tempSavePath, ".log.md");
            Assert.IsTrue(File.Exists(logPath), "Save-only execution must write .log.md on UI thread.");
            Assert.AreEqual(1, _executionSummaryDialogService.ShownDialogs.Count, "Execution summary dialog must be shown.");
            Assert.AreEqual(5, _executionSummaryDialogService.ShownDialogs[0].KpiCards.Count, "Standards summary must emit 5 KPI cards.");
            Assert.AreEqual(0, dashboard.StagingQueue.Count, "Saved item should be purged from staging queue.");
        }

        [Test]
        public void RunQueue_WriteRevitDatabase_DispatchesPhase1_ThenRunsPhase2OnUiThread_AndPurgesByItemKey()
        {
            var initialContext = new ActiveDocumentContext
            {
                HasActiveDocument = true,
                DocumentKey = "doc-1",
                DefaultSaveFilePath = _tempSavePath,
                ProtectedPaths = new[] { _tempSavePath }
            };
            _adapter.ActiveDocument = initialContext;
            using var dashboard = CreateDashboard(initialContext);
            var vm = dashboard.StandardsExecutionPipelineViewModel;
            vm.SaveFilePath = _tempSavePath;

            var model = new MaterialModel { Name = "EnforceAndSaveMat", Class = "Autodesk.Revit.DB.Material" };
            var item = new QueueItemModel(model, willEnforce: true, willSave: true);
            dashboard.StagingQueue.Add(item);

            var failureReport = new FailureProcessingReport();
            failureReport.AddRecord(new FailureRecord(
                Guid.NewGuid(),
                FailureSeverityLevel.Warning,
                "Non-fatal warning",
                new[] { 101L },
                FailureHandlingAction.Deleted,
                "Host"));

            _adapter.ExecuteStandardsPlanHandler = (req, ct, progress) =>
            {
                Assert.IsFalse(req.Options.SaveLocalFiles, "Adapter Phase 1 must never execute Phase 2 file I/O.");
                Assert.AreEqual(1, req.Items.Count);
                Assert.AreEqual(item.ItemKey, req.Items[0].ItemKey);
                Assert.AreNotSame(model, req.Items[0].Model, "Request models must be deep-cloned before async dispatch.");

                var resultItem = new StandardsExecutionItem(req.Items[0].Model)
                {
                    ItemKey = req.Items[0].ItemKey,
                    WillEnforce = true,
                    WillSave = true,
                    Action = StandardsPipelineConstants.ActionCreated,
                    Message = "Created in Revit"
                };

                return new StandardsExecutionResult
                {
                    Success = true,
                    Items = new List<StandardsExecutionItem> { resultItem },
                    RawResults = new List<SerializationResultModel>
                    {
                        new SerializationResultModel(req.Items[0].Model, null)
                        {
                            OperationTarget = StandardsPipelineConstants.TargetDatabase,
                            Action = StandardsPipelineConstants.ActionCreated,
                            Message = "Created in Revit"
                        }
                    },
                    FailureReport = failureReport,
                    ActiveDocument = _adapter.ActiveDocument
                };
            };

            vm.RunQueueCommand.Execute(null!);

            Assert.AreEqual(1, _adapter.ExecuteStandardsPlanCallCount);
            Assert.IsTrue(_guardrailService.PromptedPaths.Count > 0, "ProtectedPaths from ActiveDocumentContext must trigger guardrail on UI thread.");
            Assert.IsTrue(File.Exists(_tempSavePath), "Phase 2 JSON must be written on UI thread.");
            Assert.AreEqual(1, _executionSummaryDialogService.ShownDialogs.Count);
            Assert.AreEqual(1, _executionSummaryDialogService.ShownDialogs[0].WarningsCount);
            Assert.AreEqual(0, dashboard.StagingQueue.Count, "Succeeded item must be purged by ItemKey.");
        }

        [Test]
        public void RunQueue_WhenPhase1RollsBack_PreservesStagedItemsAndSkipsPhase2()
        {
            using var dashboard = CreateDashboard(new ActiveDocumentContext
            {
                HasActiveDocument = true,
                DocumentKey = "doc-1",
                DefaultSaveFilePath = _tempSavePath
            });
            var vm = dashboard.StandardsExecutionPipelineViewModel;
            vm.SaveFilePath = _tempSavePath;

            var validItem = new QueueItemModel(new MaterialModel { Name = "ValidMat", Class = "Autodesk.Revit.DB.Material" }, true, true);
            var invalidItem = new QueueItemModel(new MaterialModel { Name = "InvalidMat", Class = "Autodesk.Revit.DB.Material" }, true, true);
            dashboard.StagingQueue.Add(validItem);
            dashboard.StagingQueue.Add(invalidItem);

            _adapter.ExecuteStandardsPlanHandler = (req, ct, progress) =>
            {
                var r1 = new StandardsExecutionItem(req.Items[0].Model)
                {
                    ItemKey = req.Items[0].ItemKey,
                    Action = StandardsPipelineConstants.ActionRolledBack,
                    Message = "Rolled back"
                };
                var r2 = new StandardsExecutionItem(req.Items[1].Model)
                {
                    ItemKey = req.Items[1].ItemKey,
                    Action = StandardsPipelineConstants.ActionFailed,
                    Message = "Failed"
                };
                return new StandardsExecutionResult
                {
                    Success = false,
                    Items = new List<StandardsExecutionItem> { r1, r2 },
                    RawResults = new List<SerializationResultModel>
                    {
                        new SerializationResultModel(req.Items[0].Model, "Rolled back")
                        {
                            OperationTarget = StandardsPipelineConstants.TargetDatabase,
                            Action = StandardsPipelineConstants.ActionRolledBack
                        },
                        new SerializationResultModel(req.Items[1].Model, "Failed")
                        {
                            OperationTarget = StandardsPipelineConstants.TargetDatabase,
                            Action = StandardsPipelineConstants.ActionFailed
                        }
                    }
                };
            };

            vm.RunQueueCommand.Execute(null!);

            Assert.IsFalse(File.Exists(_tempSavePath), "Phase 2 JSON must be skipped when Phase 1 rolls back.");
            Assert.AreEqual(2, dashboard.StagingQueue.Count, "Rolled-back and failed items must remain in queue.");
            Assert.IsTrue(validItem.HasError);
            Assert.IsTrue(invalidItem.HasError);
        }

        [TestCase(DispatchStatus.BusyRejected, false)]
        [TestCase(DispatchStatus.Cancelled, false)]
        [TestCase(DispatchStatus.Faulted, true)]
        [TestCase(DispatchStatus.NoActiveDocument, true)]
        [TestCase(DispatchStatus.RaiseDenied, true)]
        public void RunQueue_NonSuccessDispatchStatus_PromptsOnlyWhenExpected(DispatchStatus status, bool expectPrompt)
        {
            using var dashboard = CreateDashboard();
            var vm = dashboard.StandardsExecutionPipelineViewModel;
            var item = new QueueItemModel(new MaterialModel { Name = "Mat", Class = "Autodesk.Revit.DB.Material" }, true, false);
            dashboard.StagingQueue.Add(item);

            _dispatcher.SimulatedStatus = status;
            _dispatcher.SimulatedErrorMessage = "Simulated error";

            vm.RunQueueCommand.Execute(null!);

            Assert.AreEqual(expectPrompt ? 1 : 0, _userPromptService.ShownMessages.Count);
            Assert.AreEqual(1, dashboard.StagingQueue.Count, "Item must remain staged when dispatch does not succeed.");
        }

        [Test]
        public async Task RunQueue_WhenDisposedDuringAsyncTurn_SuppressesPostAwaitUiMutations()
        {
            var tcs = new TaskCompletionSource<RevitDispatchOutcome<StandardsExecutionResult>>();
            var pendingDispatcher = new PendingDispatcherStub(tcs);
            var dashboard = new ProjectStandardsDashboardViewModel(
                pendingDispatcher,
                _standardsDialogService,
                _executionSummaryDialogService,
                _fileDialogService,
                _exportService,
                _userPromptService,
                new FindReplaceService(),
                new PocoIdentityService());

            var item = new QueueItemModel(new MaterialModel { Name = "Mat", Class = "Autodesk.Revit.DB.Material" }, true, true);
            dashboard.StagingQueue.Add(item);
            dashboard.StandardsExecutionPipelineViewModel.SaveFilePath = _tempSavePath;

            Task runTask = dashboard.StandardsExecutionPipelineViewModel.RunQueueAsync();
            dashboard.Dispose();

            tcs.SetResult(RevitDispatchOutcome<StandardsExecutionResult>.Succeeded(new StandardsExecutionResult
            {
                Success = true,
                Items = new List<StandardsExecutionItem>
                {
                    new StandardsExecutionItem(item.Model) { ItemKey = item.ItemKey, Action = StandardsPipelineConstants.ActionCreated }
                }
            }));

            await runTask;

            Assert.IsFalse(File.Exists(_tempSavePath), "Disposed dashboard must suppress post-await Phase 2 export.");
            Assert.AreEqual(0, _executionSummaryDialogService.ShownDialogs.Count);
            Assert.AreEqual(1, dashboard.StagingQueue.Count);
        }

        [Test]
        public void ImportLogItemMapper_MapsAllActionBranchesAndFormatsFieldsConsistently()
        {
            var aliasMergedModel = new MaterialModel { Name = "PrimaryMat", Class = "Autodesk.Revit.DB.Material" };
            var aliasFailModel = new MaterialModel { Name = "BrokenAliasMat", Class = "Autodesk.Revit.DB.Material" };
            var rolledBackModel = new MaterialModel { Name = "RolledBackMat", Class = "Autodesk.Revit.DB.Material" };
            var fileFailModel = new MaterialModel { Name = "SaveFailMat", Class = "Autodesk.Revit.DB.Material" };
            var dbFailModel = new MaterialModel { Name = "DbFailMat", Class = "Autodesk.Revit.DB.Material" };
            var fileSaveModel = new MaterialModel { Name = "SavedMat", Class = "Autodesk.Revit.DB.Material" };
            var enforcedModel = new MaterialModel { Name = "CreatedMat", Class = "Autodesk.Revit.DB.Material" };
            var nonEnforcedModel = new MaterialModel { Name = "UpdatedMat", Class = "Autodesk.Revit.DB.Material" };

            var aliasMergedResult = new SerializationResultModel(aliasMergedModel)
            {
                Action = "Merged Alias",
                Message = "Merged alias successfully."
            };
            aliasMergedResult.Warnings.Add("Warn1");
            aliasMergedResult.Warnings.Add("Warn2");

            var results = new List<SerializationResultModel>
            {
                aliasMergedResult,
                new SerializationResultModel(aliasFailModel, "Swap blew up") { Action = "Alias Swap Failed" },
                new SerializationResultModel(rolledBackModel, "Batch rolled back") { Action = StandardsPipelineConstants.ActionRolledBack },
                new SerializationResultModel(fileFailModel, "Disk full") { OperationTarget = StandardsPipelineConstants.TargetFile },
                new SerializationResultModel(dbFailModel, "DB error") { OperationTarget = StandardsPipelineConstants.TargetDatabase },
                new SerializationResultModel(fileSaveModel) { OperationTarget = StandardsPipelineConstants.TargetFile },
                new SerializationResultModel(enforcedModel) { OperationTarget = StandardsPipelineConstants.TargetDatabase },
                new SerializationResultModel(nonEnforcedModel) { OperationTarget = StandardsPipelineConstants.TargetDatabase }
            };

            List<ImportLogItem> mapped = ImportLogItemMapper.MapAll(results, model => ReferenceEquals(model, enforcedModel));

            Assert.AreEqual(8, mapped.Count);
            Assert.AreEqual("Merged Alias", mapped[0].Action);
            Assert.AreEqual("Material", mapped[0].Class);
            Assert.AreEqual("PrimaryMat", mapped[0].ElementName);
            Assert.AreEqual("Merged alias successfully. Warnings: Warn1, Warn2", mapped[0].Message);

            Assert.AreEqual("Alias Fail", mapped[1].Action);
            Assert.AreEqual("Swap blew up", mapped[1].Message);

            Assert.AreEqual(StandardsPipelineConstants.ActionRolledBack, mapped[2].Action);
            Assert.AreEqual(StandardsPipelineConstants.ActionSaveFailed, mapped[3].Action);
            Assert.AreEqual(StandardsPipelineConstants.ActionFailed, mapped[4].Action);
            Assert.AreEqual(StandardsPipelineConstants.ActionSaved, mapped[5].Action);
            Assert.AreEqual("Operation completed successfully.", mapped[5].Message);
            Assert.AreEqual(StandardsPipelineConstants.ActionCreated, mapped[6].Action);
            Assert.AreEqual(StandardsPipelineConstants.ActionUpdated, mapped[7].Action);
        }

        [Test]
        public void RunQueue_UsesSharedImportLogItemMapperForAliasOutcomes()
        {
            var initialContext = new ActiveDocumentContext
            {
                HasActiveDocument = true,
                DocumentKey = "doc-1",
                DefaultSaveFilePath = _tempSavePath
            };
            _adapter.ActiveDocument = initialContext;
            using var dashboard = CreateDashboard(initialContext);
            var vm = dashboard.StandardsExecutionPipelineViewModel;

            var mergedModel = new MaterialModel { Name = "PrimaryMat", Class = "Autodesk.Revit.DB.Material" };
            var failedModel = new MaterialModel { Name = "FailedAliasMat", Class = "Autodesk.Revit.DB.Material" };
            dashboard.StagingQueue.Add(new QueueItemModel(mergedModel, willEnforce: true, willSave: false));
            dashboard.StagingQueue.Add(new QueueItemModel(failedModel, willEnforce: true, willSave: false));

            _adapter.ExecuteStandardsPlanHandler = (req, ct, progress) =>
            {
                return new StandardsExecutionResult
                {
                    Success = false,
                    Items = req.Items.ToList(),
                    RawResults = new List<SerializationResultModel>
                    {
                        new SerializationResultModel(req.Items[0].Model)
                        {
                            OperationTarget = StandardsPipelineConstants.TargetDatabase,
                            Action = "Merged Alias",
                            Message = "Merged old alias."
                        },
                        new SerializationResultModel(req.Items[1].Model, "Alias swap failed.")
                        {
                            OperationTarget = StandardsPipelineConstants.TargetDatabase,
                            Action = "Alias Swap Failed"
                        }
                    }
                };
            };

            vm.RunQueueCommand.Execute(null!);

            Assert.AreEqual(1, _executionSummaryDialogService.ShownDialogs.Count);
            ExecutionSummaryViewModel summaryVm = _executionSummaryDialogService.ShownDialogs[0];
            Assert.AreEqual(5, summaryVm.KpiCards.Count);
            Assert.AreEqual("Merged Alias", summaryVm.KpiCards[3].Label);
            Assert.AreEqual(1, summaryVm.KpiCards[3].Value);
            Assert.AreEqual("Errors", summaryVm.KpiCards[4].Label);
            Assert.AreEqual(1, summaryVm.KpiCards[4].Value);
            var rows = summaryVm.Rows;
            Assert.AreEqual(2, rows.Count);
            Assert.AreEqual("Merged Alias", rows[0].ActionOrStatus);
            Assert.AreEqual("Alias Fail", rows[1].ActionOrStatus);
            Assert.That(summaryVm.GenerateMarkdown(), Does.Contain("| **Aliases Merged** | 1 |"));
            Assert.That(summaryVm.GenerateMarkdown(), Does.Contain("| **Errors / Failed** | 1 |"));
        }

        private sealed class PendingDispatcherStub : ICoalescedRevitDispatcher<IStandardsManagementAdapter>
        {
            private readonly TaskCompletionSource<RevitDispatchOutcome<StandardsExecutionResult>> _tcs;

            public PendingDispatcherStub(TaskCompletionSource<RevitDispatchOutcome<StandardsExecutionResult>> tcs)
            {
                _tcs = tcs;
            }

            public bool IsBusy => !_tcs.Task.IsCompleted;
            public event EventHandler? IsBusyChanged { add { } remove { } }
            public void CancelCurrent() { }

            public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<IStandardsManagementAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                return (Task<RevitDispatchOutcome<TOutcome>>)(object)_tcs.Task;
            }
        }
    }
}
