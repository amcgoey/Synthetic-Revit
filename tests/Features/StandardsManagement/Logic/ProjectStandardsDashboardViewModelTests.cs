using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class ProjectStandardsDashboardViewModelTests
    {
        private FakeStandardsManagementAdapter _adapter = null!;
        private SynchronousRevitDispatcher<IStandardsManagementAdapter> _dispatcher = null!;
        private FakeStandardsDialogService _standardsDialogService = null!;
        private FakeExecutionSummaryDialogService _executionSummaryDialogService = null!;
        private FakeFileDialogService _fileDialogService = null!;
        private FakeGuardrailPromptService _guardrailService = null!;
        private FakeUserPromptService _userPromptService = null!;
        private StandardsExportService _exportService = null!;
        private string _tempDefaultStdPath = null!;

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
            _tempDefaultStdPath = Path.Combine(Path.GetTempPath(), $"DefaultStd_{Guid.NewGuid():N}.json");
        }

        [TearDown]
        public void TearDown()
        {
            if (File.Exists(_tempDefaultStdPath))
            {
                try { File.Delete(_tempDefaultStdPath); } catch { }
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
        public void Startup_WithInitialActiveDocumentContext_LoadsDefaultStandardAndSetsSavePath()
        {
            var mat = new MaterialModel { Name = "FirmMat", Class = "Autodesk.Revit.DB.Material" };
            File.WriteAllText(_tempDefaultStdPath, PocoJsonSerializer.ToJson(new ObjectModel[] { mat }));

            var context = new ActiveDocumentContext
            {
                DocumentKey = "doc-A",
                HasActiveDocument = true,
                DefaultSaveFilePath = @"C:\Projects\DocA_Standards.json",
                StandardsSettings = new StandardsSettings { StandardsFilePath = _tempDefaultStdPath },
                ProtectedPaths = new[] { _tempDefaultStdPath }
            };

            using var vm = CreateDashboard(context);

            Assert.AreEqual(1, vm.AvailableSources.Count);
            Assert.AreEqual("Default Firm Standard", vm.AvailableSources[0].DisplayName);
            Assert.IsTrue(vm.SelectedSource!.SourceHierarchy.All(g => g.IsChecked == true));
            Assert.AreEqual(@"C:\Projects\DocA_Standards.json", vm.SaveFilePath);
            Assert.AreEqual("doc-A", vm.ActiveDocumentKey);
        }

        [Test]
        public void ActiveDocumentKeySwitch_UpdatesContextAndClearsActiveDiffClusters()
        {
            var initialContext = new ActiveDocumentContext
            {
                DocumentKey = "doc-A",
                HasActiveDocument = true,
                DefaultSaveFilePath = @"C:\Projects\DocA.json"
            };
            using var vm = CreateDashboard(initialContext);

            vm.ActiveDiffClusters.Add(new DuplicateClusterModel());

            var switchedContext = new ActiveDocumentContext
            {
                DocumentKey = "doc-B",
                HasActiveDocument = true,
                DefaultSaveFilePath = @"C:\Projects\DocB.json",
                ProtectedPaths = new[] { @"C:\Firm\Standards.json" }
            };
            _adapter.ActiveDocument = switchedContext;

            var stagedItem = new QueueItemModel(new MaterialModel { Name = "Mat1", Class = "Autodesk.Revit.DB.Material" }, true, false);
            vm.StagingQueue.Add(stagedItem);
            vm.DiffCommand.Execute(new List<QueueItemModel> { stagedItem });

            Assert.AreEqual("doc-B", vm.ActiveDocumentKey);
            Assert.AreEqual(@"C:\Projects\DocB.json", vm.SaveFilePath);
            Assert.AreEqual(0, vm.ActiveDiffClusters.Count, "Switching ActiveDocumentKey must clear stale ActiveDiffClusters.");
        }

        [Test]
        public void Dispose_MarksIsDisposed_AndUnsubscribesFromDispatcherIsBusyChanged()
        {
            var trackingDispatcher = new BusyTrackingDispatcher();
            var vm = new ProjectStandardsDashboardViewModel(
                trackingDispatcher,
                _standardsDialogService,
                _executionSummaryDialogService,
                _fileDialogService,
                _exportService,
                _userPromptService,
                new FindReplaceService(),
                new PocoIdentityService());

            Assert.AreEqual(1, trackingDispatcher.SubscriberCount);
            Assert.IsFalse(vm.IsDisposed);

            vm.Dispose();

            Assert.IsTrue(vm.IsDisposed);
            Assert.AreEqual(0, trackingDispatcher.SubscriberCount);
        }

        [Test]
        public void ReplaceQueueReferences_UpdatesMaterialPatternsAndElementIdParameters()
        {
            using var vm = CreateDashboard();

            var oldFill = new ElementModel { Name = "OldPattern", Class = "Autodesk.Revit.DB.FillPatternElement", Aliases = new List<string> { "OldAlias" } };
            var oldItem = new QueueItemModel(oldFill, true, true);

            var dependentMat = new MaterialModel
            {
                Name = "Concrete",
                Class = "Autodesk.Revit.DB.Material",
                SurfaceForegroundPatternId = new ElementIdModel { Name = "OldPattern", Id = 123, UniqueId = "uid-1" },
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(new ParameterIdModel { Name = "Fill Pattern", StorageType = "ElementId", Id = 1 }, "OldAlias", null, false)
                }
            };
            var dependentItem = new QueueItemModel(dependentMat, true, true);

            vm.StagingQueue.Add(oldItem);
            vm.StagingQueue.Add(dependentItem);

            vm.ReplaceQueueReferences(new List<QueueItemModel> { oldItem }, "NewPattern");

            var updatedMat = (MaterialModel)dependentItem.TargetModel;
            Assert.AreEqual("NewPattern", updatedMat.SurfaceForegroundPatternId!.Name);
            Assert.AreEqual(0, updatedMat.SurfaceForegroundPatternId.Id);
            Assert.IsNull(updatedMat.SurfaceForegroundPatternId.UniqueId);
            Assert.AreEqual("NewPattern", updatedMat.Parameters![0].Value);
        }

        [Test]
        public void ReplaceQueueReferences_GuardsByIsViewTemplateAndViewType_AndUpdatesValueElemId()
        {
            using var vm = CreateDashboard();

            var liveFloorView = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, true);

            var floorTemplate = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, true);

            var dependentFloorPlan = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Level 1",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                ViewTemplateId = new ElementIdModel { Name = "Standard", Class = "Autodesk.Revit.DB.View", Id = 10, UniqueId = "tpl-uid" },
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(
                        new ParameterIdModel { Name = "View Template", StorageType = "ElementId", Id = -1005176 },
                        "Standard",
                        new ElementIdModel { Name = "Standard", Class = "Autodesk.Revit.DB.View", Id = 10, UniqueId = "tpl-uid" },
                        false)
                }
            }, true, true);

            var dependentCeilingPlan = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "RCP 1",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "CeilingPlan"),
                ViewTemplateId = new ElementIdModel { Name = "Standard", Class = "Autodesk.Revit.DB.View", Id = 20, UniqueId = "rcp-tpl-uid" }
            }, true, true);

            vm.StagingQueue.Add(liveFloorView);
            vm.StagingQueue.Add(floorTemplate);
            vm.StagingQueue.Add(dependentFloorPlan);
            vm.StagingQueue.Add(dependentCeilingPlan);

            // 1. Renaming a live View must NOT rewrite ViewTemplateId or VIEW_TEMPLATE parameter
            vm.ReplaceQueueReferences(new List<QueueItemModel> { liveFloorView }, "LiveRenamed");
            var floorPlanAfterLiveRename = (ViewModel)dependentFloorPlan.TargetModel;
            Assert.AreEqual("Standard", floorPlanAfterLiveRename.ViewTemplateId!.Name);
            Assert.AreEqual("Standard", floorPlanAfterLiveRename.Parameters![0].ValueElemId!.Name);

            // 2. Renaming the FloorPlan ViewTemplate MUST rewrite FloorPlan's ViewTemplateId and param.ValueElemId,
            //    but NOT CeilingPlan's ViewTemplateId (different ViewType).
            vm.ReplaceQueueReferences(new List<QueueItemModel> { floorTemplate }, "TemplateRenamed");
            Assert.AreEqual("TemplateRenamed", floorPlanAfterLiveRename.ViewTemplateId!.Name);
            Assert.AreEqual(0, floorPlanAfterLiveRename.ViewTemplateId.Id);
            Assert.IsNull(floorPlanAfterLiveRename.ViewTemplateId.UniqueId);
            Assert.AreEqual("TemplateRenamed", floorPlanAfterLiveRename.Parameters![0].Value);
            Assert.AreEqual("TemplateRenamed", floorPlanAfterLiveRename.Parameters![0].ValueElemId!.Name);
            Assert.AreEqual(0, floorPlanAfterLiveRename.Parameters![0].ValueElemId!.Id);

            var ceilingPlanAfterRename = (ViewModel)dependentCeilingPlan.TargetModel;
            Assert.AreEqual("Standard", ceilingPlanAfterRename.ViewTemplateId!.Name);
        }

        [TestCase(-1005176L, "")]
        [TestCase(-1005176L, "Gabarit de vue")]
        [TestCase(-1008210L, "")]
        [TestCase(-1008210L, "Modèle par défaut appliqué aux nouvelles vues")]
        [TestCase(-1005199L, "")]
        [TestCase(-1005199L, "Gabarit de vue de nomenclature")]
        public void ReplaceQueueReferences_MatchesViewTemplateParameterByBuiltInIdOnly(long builtInId, string localizedName)
        {
            using var vm = CreateDashboard();

            var template = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, true);

            var dependentView = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Level 1",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(
                        new ParameterIdModel { Name = localizedName, StorageType = "ElementId", Id = builtInId },
                        "Standard",
                        new ElementIdModel { Name = "Standard", Class = "Autodesk.Revit.DB.View", Id = 10, UniqueId = "tpl-uid" },
                        false)
                }
            }, true, true);

            vm.StagingQueue.Add(template);
            vm.StagingQueue.Add(dependentView);

            vm.ReplaceQueueReferences(new List<QueueItemModel> { template }, "TemplateRenamed");

            var updatedParam = ((ViewModel)dependentView.TargetModel).Parameters![0];
            Assert.AreEqual("TemplateRenamed", updatedParam.Value);
            Assert.AreEqual("TemplateRenamed", updatedParam.ValueElemId!.Name);
            Assert.AreEqual(0, updatedParam.ValueElemId.Id);
            Assert.IsNull(updatedParam.ValueElemId.UniqueId);
        }

        [TestCase(" view_template ", "")]
        [TestCase("VIEW_TEMPLATE", "Localized Name")]
        [TestCase(" default_view_template ", "")]
        [TestCase("view_template_for_schedule", "Localized Schedule")]
        public void ReplaceQueueReferences_MatchesViewTemplateParameterByBuiltInNameOnly(string builtInName, string name)
        {
            using var vm = CreateDashboard();

            var template = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, true);

            var dependentView = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Level 1",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(
                        new ParameterIdModel { Name = name, BuiltInParameterName = builtInName, StorageType = "ElementId", Id = 0 },
                        "Standard",
                        new ElementIdModel { Name = "Standard", Class = "Autodesk.Revit.DB.View", Id = 10, UniqueId = "tpl-uid" },
                        false)
                }
            }, true, true);

            vm.StagingQueue.Add(template);
            vm.StagingQueue.Add(dependentView);

            vm.ReplaceQueueReferences(new List<QueueItemModel> { template }, "TemplateRenamed");

            var updatedParam = ((ViewModel)dependentView.TargetModel).Parameters![0];
            Assert.AreEqual("TemplateRenamed", updatedParam.Value);
            Assert.AreEqual("TemplateRenamed", updatedParam.ValueElemId!.Name);
            Assert.AreEqual(0, updatedParam.ValueElemId.Id);
            Assert.IsNull(updatedParam.ValueElemId.UniqueId);
        }

        [TestCase(0L, "View Template", true)]
        [TestCase(-1L, " view template ", true)]
        [TestCase(0L, "Default Template applied to new views", true)]
        [TestCase(0L, " default template applied to new views ", true)]
        [TestCase(0L, "View Template for Schedule", false)]
        public void ReplaceQueueReferences_LegacyDisplayNameFallbackOnlyWhenIdentifiersAbsent(long id, string name, bool shouldRewrite)
        {
            using var vm = CreateDashboard();

            var template = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, true);

            var dependentView = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Level 1",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(
                        new ParameterIdModel { Name = name, BuiltInParameterName = null, SharedGuid = null, StorageType = "ElementId", Id = id },
                        "Standard",
                        new ElementIdModel { Name = "Standard", Class = "Autodesk.Revit.DB.View", Id = 10, UniqueId = "tpl-uid" },
                        false)
                }
            }, true, true);

            vm.StagingQueue.Add(template);
            vm.StagingQueue.Add(dependentView);

            vm.ReplaceQueueReferences(new List<QueueItemModel> { template }, "TemplateRenamed");

            var updatedParam = ((ViewModel)dependentView.TargetModel).Parameters![0];
            string expected = shouldRewrite ? "TemplateRenamed" : "Standard";
            Assert.AreEqual(expected, updatedParam.Value);
            Assert.AreEqual(expected, updatedParam.ValueElemId!.Name);
        }

        [TestCase(-1006905L, null, null, "View Template")]
        [TestCase(123456L, null, null, "View Template")]
        [TestCase(0L, "ROOM_FINISH_CEILING", null, "View Template")]
        [TestCase(-1005176L, "ROOM_FINISH_CEILING", null, "")]
        [TestCase(0L, null, "12345678-1234-1234-1234-123456789abc", "View Template")]
        public void ReplaceQueueReferences_RejectsMaskedNameAndViolatedPrecedence(long id, string? builtInName, string? sharedGuid, string name)
        {
            using var vm = CreateDashboard();

            var template = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, true);

            var dependentView = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Level 1",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(
                        new ParameterIdModel
                        {
                            Id = id,
                            BuiltInParameterName = builtInName,
                            SharedGuid = sharedGuid,
                            Name = name,
                            StorageType = "ElementId"
                        },
                        "Standard",
                        new ElementIdModel { Name = "Standard", Class = "Autodesk.Revit.DB.View", Id = 10, UniqueId = "tpl-uid" },
                        false)
                }
            }, true, true);

            vm.StagingQueue.Add(template);
            vm.StagingQueue.Add(dependentView);

            vm.ReplaceQueueReferences(new List<QueueItemModel> { template }, "TemplateRenamed");

            var updatedParam = ((ViewModel)dependentView.TargetModel).Parameters![0];
            Assert.AreEqual("Standard", updatedParam.Value);
            Assert.AreEqual("Standard", updatedParam.ValueElemId!.Name);
            Assert.AreEqual(10, updatedParam.ValueElemId.Id);
            Assert.AreEqual("tpl-uid", updatedParam.ValueElemId.UniqueId);
        }

        [Test]
        public void ReplaceQueueReferences_CeilingPlanTemplateRename_DoesNotRewriteFloorPlanViewFamilyTypeDefaultTemplate()
        {
            using var vm = CreateDashboard();

            var ceilingTemplate = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "CeilingPlan")
            }, true, true);

            var floorTemplate = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, true);

            var floorPlanVft = new QueueItemModel(new ElementTypeModel
            {
                Class = "Autodesk.Revit.DB.ViewFamilyType",
                Name = "Floor Plan",
                ViewFamily = "FloorPlan",
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(
                        new ParameterIdModel
                        {
                            Id = -1008210,
                            BuiltInParameterName = "DEFAULT_VIEW_TEMPLATE",
                            Name = "View Template applied to new views",
                            StorageType = "ElementId"
                        },
                        "Standard",
                        new ElementIdModel { Name = "Standard", Class = "Autodesk.Revit.DB.View", Id = 10, UniqueId = "floor-tpl-uid" },
                        false)
                }
            }, true, true);

            vm.StagingQueue.Add(ceilingTemplate);
            vm.StagingQueue.Add(floorTemplate);
            vm.StagingQueue.Add(floorPlanVft);

            // 1. Renaming a CeilingPlan View Template must NOT rewrite a FloorPlan ViewFamilyType's DEFAULT_VIEW_TEMPLATE.
            vm.ReplaceQueueReferences(new List<QueueItemModel> { ceilingTemplate }, "CeilingRenamed");
            var vftParamAfterCeilingRename = ((ElementTypeModel)floorPlanVft.TargetModel).Parameters![0];
            Assert.AreEqual("Standard", vftParamAfterCeilingRename.Value);
            Assert.AreEqual("Standard", vftParamAfterCeilingRename.ValueElemId!.Name);
            Assert.AreEqual(10, vftParamAfterCeilingRename.ValueElemId.Id);
            Assert.AreEqual("floor-tpl-uid", vftParamAfterCeilingRename.ValueElemId.UniqueId);

            // 2. Renaming the matching FloorPlan View Template MUST rewrite it.
            vm.ReplaceQueueReferences(new List<QueueItemModel> { floorTemplate }, "FloorRenamed");
            var vftParamAfterFloorRename = ((ElementTypeModel)floorPlanVft.TargetModel).Parameters![0];
            Assert.AreEqual("FloorRenamed", vftParamAfterFloorRename.Value);
            Assert.AreEqual("FloorRenamed", vftParamAfterFloorRename.ValueElemId!.Name);
            Assert.AreEqual(0, vftParamAfterFloorRename.ValueElemId.Id);
            Assert.IsNull(vftParamAfterFloorRename.ValueElemId.UniqueId);
        }

        [Test]
        public void ReplaceQueueReferences_TraversesViewModelAndCapabilityBagElementIdFields()
        {
            using var vm = CreateDashboard();

            var oldPattern = new QueueItemModel(new ElementModel
            {
                Name = "OldDiag",
                Class = "Autodesk.Revit.DB.FillPatternElement"
            }, true, true);

            var oldTitleBlock = new QueueItemModel(new ElementTypeModel
            {
                Name = "OldTB",
                Class = "Autodesk.Revit.DB.FamilySymbol",
                Category = "Title Blocks"
            }, true, true);

            var viewWithBags = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "SheetAndPlan",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                PlanSettings = new PlanSettingsModel
                {
                    ViewRange = new PlanViewRangeModel
                    {
                        TopLevelId = new ElementIdModel { Name = "OldDiag", Class = "Autodesk.Revit.DB.Level", Id = 99 }
                    }
                },
                SheetSettings = new SheetSettingsModel
                {
                    SheetNumber = "A101",
                    TitleBlockTypeId = new ElementIdModel { Name = "OldTB", Class = "Autodesk.Revit.DB.FamilySymbol", Id = 55, UniqueId = "tb-uid" }
                },
                CategoryGraphicOverrides = new List<CategoryGraphicOverridesModel>
                {
                    new CategoryGraphicOverridesModel
                    {
                        GraphicOverride = new OverrideGraphicSettingsModel
                        {
                            SurfaceForegroundPatternId = new ElementIdModel { Name = "OldDiag", Class = "Autodesk.Revit.DB.FillPatternElement", Id = 77, UniqueId = "pat-uid" }
                        }
                    }
                },
                ViewFilterOverrides = new List<ViewFilterOverrideModel>
                {
                    new ViewFilterOverrideModel
                    {
                        CutForegroundPatternId = new ElementIdModel { Name = "OldDiag", Class = "Autodesk.Revit.DB.FillPatternElement", Id = 77, UniqueId = "pat-uid" }
                    }
                }
            }, true, true);

            vm.StagingQueue.Add(oldPattern);
            vm.StagingQueue.Add(oldTitleBlock);
            vm.StagingQueue.Add(viewWithBags);

            vm.ReplaceQueueReferences(new List<QueueItemModel> { oldPattern }, "NewDiag");
            vm.ReplaceQueueReferences(new List<QueueItemModel> { oldTitleBlock }, "NewTB");

            var updated = (ViewModel)viewWithBags.TargetModel;
            Assert.AreEqual("NewDiag", updated.CategoryGraphicOverrides![0].GraphicOverride!.SurfaceForegroundPatternId!.Name);
            Assert.AreEqual("NewDiag", updated.ViewFilterOverrides![0].CutForegroundPatternId!.Name);
            Assert.AreEqual("NewTB", updated.SheetSettings!.TitleBlockTypeId!.Name);
            Assert.AreEqual("OldDiag", updated.PlanSettings!.ViewRange!.TopLevelId!.Name,
                "Cross-class Level reference with same name must not be rewritten by FillPatternElement rename.");
        }

        private sealed class BusyTrackingDispatcher : ICoalescedRevitDispatcher<IStandardsManagementAdapter>
        {
            public int SubscriberCount { get; private set; }
            public bool IsBusy => false;

            public event EventHandler? IsBusyChanged
            {
                add => SubscriberCount++;
                remove => SubscriberCount--;
            }

            public void CancelCurrent() { }

            public System.Threading.Tasks.Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<IStandardsManagementAdapter, TRequest, System.Threading.CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                return System.Threading.Tasks.Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(DispatchStatus.Cancelled));
            }
        }
    }
}
