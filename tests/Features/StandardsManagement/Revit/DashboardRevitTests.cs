using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;
using Synthetic.Features.StandardsManagement;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.Features.StandardsManagement.Settings;
using SyntheticTests.Modules.StandardsManagement;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [RevitAdapterTest]
    public class DashboardRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void RunQueue_ExecutesDatabaseWritesAndFileSerialization_UnderTransactionGroup()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".json");
            var fakeFileDialog = new IntegrationFakeFileDialogService { PresetPath = tempFile };
            var fakeGuardrail = new IntegrationFakeGuardrailPromptService(GuardrailResult.Overwrite);

            var settings = new StandardsSettings { StandardsFilePath = tempFile };

            try
            {
                WithRolledBackDocument(doc =>
                {
                    // Create a mock dashboard ViewModel using live Revit document
                    var vm = DashboardTestFactory.Create(doc, dialogService: fakeFileDialog, exportService: new StandardsExportService(fakeGuardrail, fakeFileDialog), settings: settings);
                    vm.SaveFilePath = tempFile;

                    // Create standard POCO for a material to enforce in the live Revit DB
                    var materialModel = new MaterialModel
                    {
                        Name = "Synthetic_Test_Material_" + Guid.NewGuid().ToString().Substring(0, 8),
                        Class = "Autodesk.Revit.DB.Material"
                    };

                    // Setup parameters on the material POCO
                    materialModel.Parameters = new List<ParameterModel>
                    {
                        new ParameterModel
                        {
                            ParameterId = new ParameterIdModel
                            {
                                Name = "Description",
                                StorageType = "String",
                                Id = (long)BuiltInParameter.ALL_MODEL_DESCRIPTION
                            },
                            Value = "Synthetic Integration Test Material Description"
                        }
                    };

                    // Enqueue the item with SaveAndEnforce intent (Phase 1 + Phase 2)
                    var queueItem = new QueueItemModel(materialModel, true, true);
                    vm.StagingQueue.Add(queueItem);

                    // Execute
                    vm.RunQueueCommand.Execute(null);

                    // Assert execution result success
                    Assert.IsTrue(vm.LastExecutionResults.Count > 0, "LastExecutionResults should have at least 1 result.");
                    Assert.IsTrue(vm.LastExecutionResults[0].Success, $"Revit DB update failed: {vm.LastExecutionResults[0].ErrorMessage}\nException: {vm.LastExecutionResults[0].Exception}");

                    // Verify Revit DB modifications (Phase 1)
                    var createdMaterial = new FilteredElementCollector(doc)
                        .OfClass(typeof(Material))
                        .Cast<Material>()
                        .FirstOrDefault(m => m.Name == materialModel.Name);

                    Assert.IsNotNull(createdMaterial, "Enforce should successfully create the Material in the Revit Document.");
                    
                    string? liveDesc = createdMaterial!.LookupParameter("Description")?.AsString() ?? 
                                      createdMaterial.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)?.AsString();
                    
                    Assert.AreEqual("Synthetic Integration Test Material Description", liveDesc, "Material parameter should match enqueued POCO value.");

                    // Verify JSON serialization (Phase 2)
                    Assert.IsTrue(File.Exists(tempFile), "Save should successfully serialize enqueued item to JSON.");
                    string fileContent = File.ReadAllText(tempFile);
                    Assert.IsTrue(fileContent.Contains(materialModel.Name), "Serialized JSON should contain the enqueued material name.");

                    // Verify Markdown log generation
                    string expectedLogFile = Path.ChangeExtension(tempFile, ".log.md");
                    Assert.IsTrue(File.Exists(expectedLogFile), "Automatic Markdown log file should be created next to JSON file.");
                    string logContent = File.ReadAllText(expectedLogFile);
                    Assert.IsTrue(logContent.Contains("# Project Standards Consolidation Execution Report"), "Markdown log should contain the title.");
                    Assert.IsTrue(logContent.Contains("| Created |"), "Markdown log should contain the Created action.");
                    Assert.IsTrue(logContent.Contains(materialModel.Name), "Markdown log should contain the material name.");
                });
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
                string expectedLogFile = Path.ChangeExtension(tempFile, ".log.md");
                if (File.Exists(expectedLogFile))
                {
                    File.Delete(expectedLogFile);
                }
            }
        }

        [Test]
        public void AddRevitModel_ExtractsFilteredElements_UnderTransactionGroup()
        {
            var fakeFileDialog = new IntegrationFakeFileDialogService();
            var fakeGuardrail = new IntegrationFakeGuardrailPromptService(GuardrailResult.Overwrite);
            var settings = new StandardsSettings();

            try
            {
                WithRolledBackDocument(doc =>
                {
                    // Create test elements in the document to ensure they exist for scanning
                    using (Transaction t = new Transaction(doc, "Create Test Elements"))
                    {
                        t.Start();

                        ElementId matId = Material.Create(doc, "Scanning_Test_Material");

                        WallType defaultWallType = new FilteredElementCollector(doc)
                            .OfClass(typeof(WallType))
                            .Cast<WallType>()
                            .First();
                        WallType customWallType = (WallType)defaultWallType.Duplicate("Scanning_Test_WallType");

                        t.Commit();
                    }

                    // Create the Dashboard View Model
                    var fakeStandardsDialog = new FakeStandardsDialogService
                    {
                        ConfigureDocumentPicker = dialogVM =>
                        {
                            foreach (var item in dialogVM.OpenDocuments)
                            {
                                item.IsSelected = true;
                            }
                            dialogVM.ScanFamilies = false;
                            dialogVM.IncludeNestedFamilies = false;

                            // Check only "Materials & Assets" group
                            foreach (var group in dialogVM.FilterHierarchy)
                            {
                                group.IsChecked = group.Name == "Materials & Assets";
                            }
                        }
                    };
                    var vm = DashboardTestFactory.Create(
                        doc,
                        dialogService: fakeFileDialog,
                        exportService: new StandardsExportService(fakeGuardrail, fakeFileDialog),
                        settings: settings,
                        standardsDialogService: fakeStandardsDialog);

                    // Act
                    vm.AddRevitModelCommand.Execute(null);

                    // Assert
                    Assert.AreEqual(1, vm.AvailableSources.Count, "A Revit source should be added.");
                    var source = vm.AvailableSources[0];

                    bool foundMaterial = false;
                    bool foundWallType = false;

                    foreach (var group in source.SourceHierarchy)
                    {
                        foreach (var cls in group.Children)
                        {
                            foreach (var elem in cls.Children)
                            {
                                if (elem.Name == "Scanning_Test_Material")
                                {
                                    foundMaterial = true;
                                }
                                if (elem.Name == "Scanning_Test_WallType")
                                {
                                    foundWallType = true;
                                }
                            }
                        }
                    }

                    // Since only "Materials & Assets" was selected, the material should be extracted, but the wall type should be skipped.
                    Assert.IsTrue(foundMaterial, "The selected grouping 'Materials & Assets' should extract the custom material.");
                    Assert.IsFalse(foundWallType, "The excluded grouping 'System Types' should NOT extract the custom wall type.");
                });
            }
            catch (Exception ex)
            {
                Assert.Fail($"Integration test failed with exception: {ex}");
            }
        }

        [Test]
        public void RunQueue_IncludesAliasMergeLogItems_InSummaryDialog()
        {
            var fakeFileDialog = new IntegrationFakeFileDialogService();
            var fakeGuardrail = new IntegrationFakeGuardrailPromptService(GuardrailResult.Overwrite);
            var fakeStandardsDialog = new FakeStandardsDialogService();
            var fakeExecutionSummaryDialog = new FakeExecutionSummaryDialogService();

            WithRolledBackDocument(doc =>
            {
                // Create the alias material and reference it from a duplicated WallType compound structure
                // so AliasSwapEngine emits itemized redirection audit rows.
                using (Transaction t = new Transaction(doc, "Create Alias Material And Reference"))
                {
                    t.Start();
                    ElementId aliasMaterialId = Material.Create(doc, "AliasMaterial_DashboardTest");
                    WallType? sourceWallType = new FilteredElementCollector(doc)
                        .OfClass(typeof(WallType))
                        .Cast<WallType>()
                        .FirstOrDefault(wt => wt.Kind == WallKind.Basic && wt.GetCompoundStructure() != null);
                    Assert.IsNotNull(sourceWallType, "Expected a Basic WallType with CompoundStructure in baseline doc.");

                    var testWallType = (WallType)sourceWallType!.Duplicate("WallType_AliasRef_DashboardTest");
                    CompoundStructure cs = testWallType.GetCompoundStructure();
                    if (cs.LayerCount > 0)
                    {
                        cs.SetMaterialId(0, aliasMaterialId);
                        testWallType.SetCompoundStructure(cs);
                    }
                    t.Commit();
                }

                // Create the dashboard ViewModel
                var vm = DashboardTestFactory.Create(
                    doc,
                    dialogService: fakeFileDialog,
                    exportService: new StandardsExportService(fakeGuardrail, fakeFileDialog),
                    settings: null,
                    standardsDialogService: fakeStandardsDialog,
                    executionSummaryDialogService: fakeExecutionSummaryDialog);

                // Enqueue the primary material with the alias
                var primaryModel = new MaterialModel
                {
                    Name = "PrimaryMaterial_DashboardTest",
                    Class = "Autodesk.Revit.DB.Material",
                    Aliases = new List<string> { "AliasMaterial_DashboardTest" }
                };

                var queueItem = new QueueItemModel(primaryModel, true, false);
                vm.StagingQueue.Add(queueItem);

                // Act
                vm.RunQueueCommand.Execute(null);

                // Assert
                Assert.AreEqual(1, fakeExecutionSummaryDialog.ShownDialogs.Count, "Execution summary dialog should be displayed.");
                ExecutionSummaryViewModel summaryVM = fakeExecutionSummaryDialog.ShownDialogs[0];
                Assert.IsNotNull(summaryVM, "ViewModel should be ExecutionSummaryViewModel.");
                Assert.AreEqual(5, summaryVM.KpiCards.Count, "Standards execution summary must emit 5 KPI cards.");
                Assert.IsTrue(summaryVM.HasPhaseMetrics, "Alias merge must populate 6-phase metrics.");
                Assert.AreEqual(6, summaryVM.PhaseMetrics.Count, "Alias merge must emit all 6 ADR 0022 phase metrics.");

                // Check that the summary rows contain both the creation, the alias merge, and grouped redirection rows
                var rows = summaryVM.Rows.ToList();
                Assert.IsTrue(rows.Any(r => r.ItemName == "PrimaryMaterial_DashboardTest" && r.ActionOrStatus == "Created"),
                    "Should contain a log row for the primary element creation.");
                Assert.IsTrue(rows.Any(r => r.ItemName == "PrimaryMaterial_DashboardTest" && r.ActionOrStatus == "Merged Alias" && r.Details.Contains("AliasMaterial_DashboardTest")),
                    "Should contain a log row for the successful alias merge.");
                Assert.IsTrue(rows.Any(r => r.GroupKey.StartsWith("Alias Swapping", StringComparison.Ordinal)),
                    "Should contain non-empty grouped Alias Swapping redirection rows.");
            });
        }

        private class IntegrationFakeFileDialogService : IFileDialogService
        {
            public string? PresetPath { get; set; }

            public string? SaveFileDialog(string filter, string title, string defaultFileName)
            {
                return PresetPath;
            }

            public string? OpenFileDialog(string filter, string title, string defaultFileName)
            {
                return PresetPath;
            }
        }

        private class IntegrationFakeGuardrailPromptService : IGuardrailPromptService
        {
            private readonly GuardrailResult _result;

            public IntegrationFakeGuardrailPromptService(GuardrailResult result)
            {
                _result = result;
            }

            public GuardrailResult PromptProtectedFileOverwrite(string filePath)
            {
                return _result;
            }
        }
    }
}
