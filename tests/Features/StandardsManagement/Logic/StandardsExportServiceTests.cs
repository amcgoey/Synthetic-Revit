using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class StandardsExportServiceTests
    {
        private FakeFileDialogService _fileDialog = null!;
        private string _tempSavePath = null!;

        [SetUp]
        public void Setup()
        {
            _fileDialog = new FakeFileDialogService();
            _tempSavePath = Path.Combine(Path.GetTempPath(), $"SyntheticExport_{Guid.NewGuid():N}.json");
            _fileDialog.PresetPath = _tempSavePath;
        }

        [TearDown]
        public void TearDown()
        {
            if (File.Exists(_tempSavePath))
            {
                try { File.Delete(_tempSavePath); } catch { }
            }
        }

        [Test]
        public void Export_DirectSave_IsolatesValidModelsFromDbFailures_WhileStrippingInvalidModels()
        {
            var guardrail = new FakeGuardrailPromptService(GuardrailResult.Overwrite);
            var exportService = new StandardsExportService(guardrail, _fileDialog);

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
            Assert.AreEqual(StandardsPipelineConstants.TargetFile, fileResults[0].OperationTarget);
        }

        [TestCase(GuardrailResult.MergeOverwrite)]
        [TestCase(GuardrailResult.MergePreserve)]
        public void Export_Merge_IsolatesValidModelsFromDbFailures(GuardrailResult mergeChoice)
        {
            var existingMaterial = new MaterialModel { Name = "ExistingMat", Class = "Autodesk.Revit.DB.Material" };
            File.WriteAllText(_tempSavePath, PocoJsonSerializer.ToJson(new ObjectModel[] { existingMaterial }));

            var guardrail = new FakeGuardrailPromptService(mergeChoice);
            var exportService = new StandardsExportService(guardrail, _fileDialog);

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
            Assert.AreEqual(StandardsPipelineConstants.TargetFile, fileResults[0].OperationTarget);
        }

        [Test]
        public void Export_ProtectedFile_SaveAs_RedirectsToNewPath()
        {
            string redirectedPath = Path.Combine(Path.GetTempPath(), $"SyntheticRedirect_{Guid.NewGuid():N}.json");
            try
            {
                _fileDialog.PresetPath = redirectedPath;
                var guardrail = new FakeGuardrailPromptService(GuardrailResult.SaveAs);
                var exportService = new StandardsExportService(guardrail, _fileDialog);

                var mat = new MaterialModel { Name = "RedirectedMat", Class = "Autodesk.Revit.DB.Material" };
                var fileItems = new List<QueueItemModel> { new QueueItemModel(mat, false, true) };
                var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(_tempSavePath) };

                var results = exportService.Export(fileItems, _tempSavePath, new List<SerializationResultModel>(), protectedPaths, out string? usedPath);

                Assert.AreEqual(redirectedPath, usedPath);
                Assert.IsFalse(File.Exists(_tempSavePath));
                Assert.IsTrue(File.Exists(redirectedPath));
                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success);
            }
            finally
            {
                if (File.Exists(redirectedPath))
                {
                    try { File.Delete(redirectedPath); } catch { }
                }
            }
        }

        [Test]
        public void Export_ProtectedFile_Cancel_AbortsWithoutWriting()
        {
            var guardrail = new FakeGuardrailPromptService(GuardrailResult.Cancel);
            var exportService = new StandardsExportService(guardrail, _fileDialog);

            var mat = new MaterialModel { Name = "CanceledMat", Class = "Autodesk.Revit.DB.Material" };
            var fileItems = new List<QueueItemModel> { new QueueItemModel(mat, false, true) };
            var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(_tempSavePath) };

            var results = exportService.Export(fileItems, _tempSavePath, new List<SerializationResultModel>(), protectedPaths, out _);

            Assert.IsFalse(File.Exists(_tempSavePath));
            Assert.AreEqual(1, results.Count);
            Assert.IsFalse(results[0].Success);
        }

        [Test]
        public void Export_UnnamedViewSheetsWithDistinctSheetNumbers_ArePreservedInExportedJson()
        {
            var guardrail = new FakeGuardrailPromptService(GuardrailResult.Overwrite);
            var exportService = new StandardsExportService(guardrail, _fileDialog);

            var sheetA101 = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = string.Empty,
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "DrawingSheet"),
                SheetSettings = new SheetSettingsModel { SheetNumber = "A101" }
            };
            var sheetA102 = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = string.Empty,
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "DrawingSheet"),
                SheetSettings = new SheetSettingsModel { SheetNumber = "A102" }
            };

            var fileItems = new List<QueueItemModel>
            {
                new QueueItemModel(sheetA101, false, true),
                new QueueItemModel(sheetA102, false, true)
            };

            var results = exportService.Export(fileItems, _tempSavePath, new List<SerializationResultModel>(), new HashSet<string>(), out _);

            Assert.AreEqual(2, results.Count);
            Assert.IsTrue(results.TrueForAll(r => r.Success));
            string json = File.ReadAllText(_tempSavePath);
            Assert.IsTrue(json.Contains("A101"), "Unnamed ViewSheet A101 must be exported.");
            Assert.IsTrue(json.Contains("A102"), "Unnamed ViewSheet A102 must be exported.");
        }
    }
}
