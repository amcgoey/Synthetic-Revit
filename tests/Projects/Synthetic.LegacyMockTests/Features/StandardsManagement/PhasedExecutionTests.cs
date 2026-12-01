using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace SyntheticTests.Modules.StandardsManagement
{
    [TestFixture]
    [QuarantineTest]
    public class PhasedExecutionTests
    {
        private Document _doc = null!;
        private FakeFileDialogService _fakeDialogService = null!;
        private string _tempSavePath = null!;
        private bool _previousSuppressUi;
        private bool _previousSuppressDiskFallback;

        [SetUp]
        public void Setup()
        {
            _doc = (Document)Activator.CreateInstance(typeof(Document), true)!;
            _fakeDialogService = new FakeFileDialogService();
            _tempSavePath = Path.Combine(Path.GetTempPath(), $"SyntheticTemp_{Guid.NewGuid():N}.json");
            _fakeDialogService.PresetPath = _tempSavePath;
            _previousSuppressUi = ProgressCoordinator.SuppressUI;
            _previousSuppressDiskFallback = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            ProgressCoordinator.SuppressUI = true;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
        }

        [TearDown]
        public void TearDown()
        {
            if (File.Exists(_tempSavePath))
            {
                try { File.Delete(_tempSavePath); } catch { }
            }
            ProgressCoordinator.SuppressUI = _previousSuppressUi;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = _previousSuppressDiskFallback;
            ProgressCoordinator.ForceCancel = false;
        }

#if false // Migrated to StandardsExecutionPipelineViewModelTests (#296); pending #297 deletion.
        [Test]
        public void RunQueue_FailureStripping_ShouldSaveOnlySuccessfulPhase1ItemsToDisk()
        {
            // Arrange
            var parent = DashboardTestFactory.Create(_doc, _fakeDialogService, null, null);
            var vm = parent.StandardsExecutionPipelineViewModel;

            vm.SaveFilePath = _tempSavePath;

            // Item 1: Valid element (succeeds Phase 1)
            var validParam = new ParameterModel("Comments", "ValidVal", null, "String", 1, null, false, false);
            var validEl = new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "ValidMaterial", Parameters = new List<ParameterModel> { validParam } };
            var qValid = new QueueItemModel(validEl, true, true);
            
            // Item 2: Invalid element (fails Phase 1 due to missing class or null properties)
            var invalidEl = new ElementModel { Class = null!, Name = "InvalidMaterial" };
            var qInvalid = new QueueItemModel(invalidEl, true, true);

            parent.StagingQueue.Add(qValid);
            parent.StagingQueue.Add(qInvalid);

            // Act
            vm.RunQueueCommand.Execute(null!);

            // Assert: atomic host batch rollback marks all host items unsuccessful and skips Phase 2 file save
            Assert.AreEqual(2, parent.LastExecutionResults.Count, "Should have 2 execution results logged from Phase 1.");

            var validResult = parent.LastExecutionResults.First(r => r.Model == qValid.Model);
            var invalidResult = parent.LastExecutionResults.First(r => r.Model == qInvalid.Model);

            Assert.IsFalse(validResult.Success, "Valid element must be marked rolled back when host batch fails.");
            Assert.AreEqual(StandardsPipelineConstants.ActionRolledBack, validResult.Action);
            Assert.IsFalse(invalidResult.Success, "Invalid element should fail Phase 1.");

            Assert.IsFalse(File.Exists(_tempSavePath), "Phase 2 JSON file must not be written when host batch rolls back.");
        }

        [Test]
        public void RunQueue_UserCancellation_ShouldRollbackAllRevitWritesAndSkipPhase2()
        {
            // Arrange
            var parent = DashboardTestFactory.Create(_doc, _fakeDialogService, null, null);
            var vm = parent.StandardsExecutionPipelineViewModel;
            vm.SaveFilePath = _tempSavePath;

            var param = new ParameterModel("Comments", "SomeValue", null, "String", 1, null, false, false);
            var el = new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "MatToCancel", Parameters = new List<ParameterModel> { param } };
            var qItem = new QueueItemModel(el, true, true);
            parent.StagingQueue.Add(qItem);

            // Inject a mock cancellation state in the coordinator
            ProgressCoordinator.ForceCancel = true;

            // Act
            vm.RunQueueCommand.Execute(null!);

            // Assert
            Assert.IsFalse(File.Exists(_tempSavePath), "Phase 2 file writing must be skipped completely on user cancellation.");
            Assert.IsTrue(qItem.WillEnforce && qItem.WillSave, "QueueItem intent flags should remain unchanged on rollback.");
            
            var cancelResult = parent.LastExecutionResults.FirstOrDefault(r => r.Model == qItem.Model);
            Assert.IsNotNull(cancelResult, "Cancellation execution result should be registered.");
            Assert.IsFalse(cancelResult!.Success, "Cancelled results must show as failed.");
            Assert.AreEqual("Execution cancelled by user.", cancelResult.ErrorMessage);
        }
#endif

        [Test]
        public void ProcessFamilyUpdates_WhenDisabled_ShouldNotScanForFamilies()
        {
            // Arrange
            var parent = DashboardTestFactory.Create(_doc, _fakeDialogService, null, null);
            var vm = parent.StandardsExecutionPipelineViewModel;
            vm.UpdateFamilies = false;

            var param = new ParameterModel("Comments", "Val", null, "String", 1, null, false, false);
            var el = new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Mat", Parameters = new List<ParameterModel> { param } };
            var qItem = new QueueItemModel(el, true, false);
            parent.StagingQueue.Add(qItem);

            // Act
            vm.RunQueueCommand.Execute(null!);

            // Assert: Completed without trying to collect families (since mocked Revit doc throws on family queries in real run but passes here)
            Assert.AreEqual(1, parent.LastExecutionResults.Count);
            Assert.IsTrue(parent.LastExecutionResults[0].Success);
        }

        [Test]
        public void RunQueue_PostExecutionPurging_ShouldRemoveSuccessfulAndKeepFailedItems()
        {
            // Arrange
            var parent = DashboardTestFactory.Create(_doc, _fakeDialogService, null, null);
            var vm = parent.StandardsExecutionPipelineViewModel;
            vm.SaveFilePath = _tempSavePath;

            var validParam = new ParameterModel("Comments", "ValidVal", null, "String", 1, null, false, false);
            var validEl = new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "ValidMaterial", Parameters = new List<ParameterModel> { validParam } };
            var qValid = new QueueItemModel(validEl, true, true);

            var invalidEl = new ElementModel { Class = null!, Name = "InvalidMaterial" };
            var qInvalid = new QueueItemModel(invalidEl, true, true);

            parent.StagingQueue.Add(qValid);
            parent.StagingQueue.Add(qInvalid);

            // Act
            vm.RunQueueCommand.Execute(null!);

            // Assert: atomic host rollback preserves all staged items so rolled-back items are not purged
            Assert.AreEqual(2, parent.StagingQueue.Count, "All items should remain in queue when host batch rolls back.");
            Assert.IsTrue(qValid.HasError, "Rolled-back item should have error registered.");
            Assert.IsTrue(qInvalid.HasError, "The failed item should have error registered.");
            Assert.IsFalse(string.IsNullOrEmpty(qInvalid.ErrorMessage), "The error message should be populated.");
        }

        [Test]
        public void FailedItem_OnParameterEdit_ShouldClearErrorAndSetIntentToEdited()
        {
            // Arrange
            var parent = DashboardTestFactory.Create(_doc, _fakeDialogService, null, null);
            var queueVM = parent.StagingQueueViewModel;
            var paramModel = new ParameterModel("Comments", "SomeVal", null, "String", 1, null, false, false);
            var el = new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Mat", Parameters = new List<ParameterModel> { paramModel } };
            var qItem = new QueueItemModel(el, true, true);
            qItem.ErrorMessage = "Some error occurred";

            parent.StagingQueue.Add(qItem);

            // Select item and enter edit mode
            queueVM.EditCommand.Execute(new List<QueueItemModel> { qItem });

            // Act: Mutate parameter
            var param = queueVM.DisplayParameters.First();
            param.Value = "NewVal";

            // Assert
            Assert.IsFalse(qItem.HasError, "Error state should be cleared on edit.");
            Assert.IsNull(qItem.ErrorMessage, "ErrorMessage should be reset to null.");
            Assert.IsTrue(qItem.IsEdited, "IsEdited should be set to true on edit.");
            Assert.IsNull(queueVM.SelectedItemErrorMessage, "Selected item error message on VM should be cleared.");
        }

        [Test]
        public void StandardsExportService_DirectSave_IsolatesValidModelsFromDbFailures_WhileStrippingInvalidModels()
        {
            var guardrail = new FakeGuardrailPromptService(GuardrailResult.Overwrite);
            var exportService = new StandardsExportService(guardrail, _fakeDialogService);

            var validFailedDbModel = new ElementTypeModel
            {
                Name = "UnloadedDoor36x84",
                Class = "Autodesk.Revit.DB.FamilySymbol",
                Category = "Doors",
                FamilyName = "MissingFamily"
            };
            var invalidModel = new ElementModel
            {
                Name = "CorruptNoClass",
                Class = null!
            };

            var fileItems = new List<QueueItemModel>
            {
                new QueueItemModel(validFailedDbModel, true, true),
                new QueueItemModel(invalidModel, true, true)
            };

            var dbResults = new List<SerializationResultModel>
            {
                new SerializationResultModel(validFailedDbModel, "MissingFamily not loaded") { Action = "Failed" },
                new SerializationResultModel(invalidModel, "Invalid model") { Action = "Failed" }
            };

            var fileResults = exportService.Export(fileItems, _tempSavePath, dbResults, new HashSet<string>(), out string? usedPath);

            Assert.AreEqual(_tempSavePath, usedPath);
            Assert.IsTrue(File.Exists(_tempSavePath));
            string json = File.ReadAllText(_tempSavePath);
            Assert.IsTrue(json.Contains("UnloadedDoor36x84"), "Valid staged model must be written despite DB failure.");
            Assert.IsFalse(json.Contains("CorruptNoClass"), "Invalid model (missing Class) must remain stripped.");

            Assert.AreEqual(1, fileResults.Count);
            Assert.AreSame(fileItems[0].Model, fileResults[0].Model);
            Assert.IsTrue(fileResults[0].Success);
            Assert.AreEqual("File", fileResults[0].OperationTarget);
        }

        [TestCase(GuardrailResult.MergeOverwrite)]
        [TestCase(GuardrailResult.MergePreserve)]
        public void StandardsExportService_Merge_IsolatesValidModelsFromDbFailures(GuardrailResult mergeChoice)
        {
            var existingMaterial = new MaterialModel { Name = "ExistingMat", Class = "Autodesk.Revit.DB.Material" };
            File.WriteAllText(_tempSavePath, StandardSerializationEngine.ToJson(new ObjectModel[] { existingMaterial }));

            var guardrail = new FakeGuardrailPromptService(mergeChoice);
            var exportService = new StandardsExportService(guardrail, _fakeDialogService);

            var validFailedDbModel = new ElementTypeModel
            {
                Name = "UnloadedDoorMerge",
                Class = "Autodesk.Revit.DB.FamilySymbol",
                Category = "Doors",
                FamilyName = "MissingFamily"
            };
            var fileItems = new List<QueueItemModel> { new QueueItemModel(validFailedDbModel, true, true) };
            var dbResults = new List<SerializationResultModel>
            {
                new SerializationResultModel(validFailedDbModel, "MissingFamily not loaded") { Action = "Failed" }
            };
            var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(_tempSavePath) };

            var fileResults = exportService.Export(fileItems, _tempSavePath, dbResults, protectedPaths, out _);

            string mergedJson = File.ReadAllText(_tempSavePath);
            Assert.IsTrue(mergedJson.Contains("ExistingMat"));
            Assert.IsTrue(mergedJson.Contains("UnloadedDoorMerge"), "Valid staged model must be merged into protected JSON despite DB failure.");

            Assert.AreEqual(1, fileResults.Count);
            Assert.IsTrue(fileResults[0].Success);
            Assert.AreEqual("File", fileResults[0].OperationTarget);
        }
    }
}
