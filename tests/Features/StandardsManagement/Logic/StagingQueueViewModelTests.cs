using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class StagingQueueViewModelTests
    {
        private sealed class FakeDashboardParent : IProjectStandardsDashboard
        {
            public ProjectStandardsSourceViewModel? SelectedSource { get; set; }
            public WorkspaceMode ActiveWorkspace { get; set; } = WorkspaceMode.Idle;
            public bool IsBusy { get; set; }
            public bool IsDisposed { get; set; }
            public IFindReplaceService FindReplaceService { get; } = new FindReplaceService();
            public ObservableCollection<QueueItemModel> StagingQueue { get; } = new ObservableCollection<QueueItemModel>();
            public List<SerializationResultModel> LastExecutionResults { get; } = new List<SerializationResultModel>();
            public List<QueueItemModel> QueueItems { get; set; } = new List<QueueItemModel>();

            public void GetElementModelsFromHierarchy(SourceTreeItemViewModel node, List<ElementModel> list)
            {
                if (node == null) return;
                if (node is StandardElementModel sem && sem.Element != null)
                {
                    list.Add(sem.Element);
                }
                foreach (var child in node.Children)
                {
                    GetElementModelsFromHierarchy(child, list);
                }
            }

            public List<StandardElementModel> GetCheckedElements()
            {
                var list = new List<StandardElementModel>();
                if (SelectedSource == null) return list;

                void Collect(SourceTreeItemViewModel node)
                {
                    if (node is StandardElementModel sem && sem.IsChecked == true)
                    {
                        list.Add(sem);
                    }
                    foreach (var child in node.Children)
                    {
                        Collect(child);
                    }
                }

                foreach (var group in SelectedSource.SourceHierarchy)
                {
                    Collect(group);
                }
                return list;
            }

            public void ReplaceReferences(ObjectModel oldElement, string oldName, string newName)
            {
                foreach (var item in QueueItems)
                {
                    if (item.TargetModel is ElementModel el && el.Parameters != null)
                    {
                        foreach (var param in el.Parameters)
                        {
                            if (param.ParameterId?.StorageType == "ElementId" &&
                                string.Equals(param.Value, oldName, StringComparison.OrdinalIgnoreCase))
                            {
                                param.Value = newName;
                            }
                        }
                    }
                }
            }

            public void ReplaceQueueReferences(List<QueueItemModel> oldElements, string newName)
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var old in oldElements)
                {
                    names.Add(old.Name);
                    if (old.Model is ElementModel em && em.Aliases != null)
                    {
                        foreach (string alias in em.Aliases)
                        {
                            names.Add(alias);
                        }
                    }
                }

                foreach (var qItem in QueueItems)
                {
                    if (qItem.TargetModel is HostObjTypeModel hostObj && hostObj.Structure?.Layers != null)
                    {
                        foreach (var layer in hostObj.Structure.Layers)
                        {
                            if (layer.MaterialId != null && names.Contains(layer.MaterialId.Name))
                            {
                                layer.MaterialId.Name = newName;
                            }
                        }
                    }
                }
            }
        }

        private sealed class BusyTestDispatcher : ICoalescedRevitDispatcher<IStandardsManagementAdapter>
        {
            private bool _isBusy;
            public bool IsBusy
            {
                get => _isBusy;
                set
                {
                    _isBusy = value;
                    IsBusyChanged?.Invoke(this, EventArgs.Empty);
                }
            }

            public event EventHandler? IsBusyChanged;

            public void CancelCurrent() { }

            public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<IStandardsManagementAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                return Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(DispatchStatus.BusyRejected));
            }
        }

        [Test]
        public void ExecutePushToQueue_ShouldPopulateDependencyOrigin_WhenDependencyIsHarvested()
        {
            var parent = new FakeDashboardParent();
            var source = new ProjectStandardsSourceViewModel { DisplayName = "Test Source" };

            var wallGroup = new StandardGroupModel { Name = "System Types" };
            var wallClass = new StandardClassModel { Name = "Wall Types", Parent = wallGroup };
            var wallPoco = new HostObjTypeModel
            {
                Name = "WallA",
                Class = "Autodesk.Revit.DB.WallType",
                Structure = new CompoundStructureModel
                {
                    Layers = new List<SerialCompoundStructureLayer>
                    {
                        new SerialCompoundStructureLayer
                        {
                            MaterialId = new ElementIdModel { Name = "MaterialA", Class = "Autodesk.Revit.DB.Material" }
                        }
                    }
                }
            };
            var wallNode = new StandardElementModel(wallPoco) { Parent = wallClass, IsChecked = true };
            wallClass.Children.Add(wallNode);
            wallGroup.Children.Add(wallClass);
            source.SourceHierarchy.Add(wallGroup);

            var matGroup = new StandardGroupModel { Name = "Materials & Assets" };
            var matClass = new StandardClassModel { Name = "Materials", Parent = matGroup };
            var matPoco = new MaterialModel { Name = "MaterialA", Class = "Autodesk.Revit.DB.Material" };
            var matNode = new StandardElementModel(matPoco) { Parent = matClass };
            matClass.Children.Add(matNode);
            matGroup.Children.Add(matClass);
            source.SourceHierarchy.Add(matGroup);

            parent.SelectedSource = source;
            var queueVm = new StagingQueueViewModel(parent, new PocoIdentityService());

            queueVm.PushToQueueCommand.Execute("Save");

            Assert.AreEqual(2, queueVm.StagingQueue.Count);
            var wallQueueItem = queueVm.StagingQueue.First(q => q.Name == "WallA");
            var matQueueItem = queueVm.StagingQueue.First(q => q.Name == "MaterialA");

            Assert.IsFalse(wallQueueItem.IsDependency);
            Assert.IsNull(wallQueueItem.DependencyOrigin);
            Assert.IsTrue(matQueueItem.IsDependency);
            Assert.AreEqual("WallA", matQueueItem.DependencyOrigin);
        }

        [Test]
        public void FindReplace_HeterogeneousSelection_ShouldMutateSelectedNamesAndParameters()
        {
            var parent = new FakeDashboardParent();
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService());

            var matParam = new ParameterModel(new ParameterIdModel { Name = "Comments", StorageType = "String", Id = 1 }, "FindMe_MaterialVal", null, false);
            var material = new ElementModel { Class = "Autodesk.Revit.DB.Material", Name = "FindMe_Material", Parameters = new List<ParameterModel> { matParam } };

            var lpParam = new ParameterModel(new ParameterIdModel { Name = "Comments", StorageType = "String", Id = 1 }, "FindMe_LineVal", null, false);
            var linePattern = new ElementModel { Class = "Autodesk.Revit.DB.LinePatternElement", Name = "FindMe_LinePattern", Parameters = new List<ParameterModel> { lpParam } };

            var qMaterial = new QueueItemModel(material, true, false);
            var qLinePattern = new QueueItemModel(linePattern, true, false);
            vm.StagingQueue.Add(qMaterial);
            vm.StagingQueue.Add(qLinePattern);

            vm.EditCommand.Execute(new List<QueueItemModel> { qMaterial, qLinePattern });
            vm.FindText = "FindMe";
            vm.ReplaceText = "Replaced";
            vm.FindReplaceScope = SearchScope.Both;

            vm.BatchFindReplaceCommand.Execute(null);

            var targetMat = (ElementModel)qMaterial.TargetModel;
            var targetLp = (ElementModel)qLinePattern.TargetModel;
            Assert.AreEqual("Replaced_Material", targetMat.Name);
            Assert.AreEqual("Replaced_LinePattern", targetLp.Name);
            Assert.AreEqual("Replaced_MaterialVal", targetMat.Parameters![0].Value);
            Assert.AreEqual("Replaced_LineVal", targetLp.Parameters![0].Value);
            Assert.IsTrue(qMaterial.IsEdited);
            Assert.IsTrue(qLinePattern.IsEdited);
        }

        [Test]
        public void FindReplace_ReadOnlyProtection_AndScopeControls_WorkAsExpected()
        {
            var parent = new FakeDashboardParent();
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService());

            var writableParam = new ParameterModel(new ParameterIdModel { Name = "Comments", StorageType = "String", Id = 1 }, "FindMe_Writable", null, false);
            var readOnlyParam = new ParameterModel(new ParameterIdModel { Name = "Category", StorageType = "String", Id = 2 }, "FindMe_ReadOnly", null, true);
            var el = new ElementModel { Class = "Autodesk.Revit.DB.Material", Name = "FindMe_Mat", Parameters = new List<ParameterModel> { writableParam, readOnlyParam } };

            var qItem = new QueueItemModel(el, true, false);
            vm.StagingQueue.Add(qItem);
            vm.EditCommand.Execute(new List<QueueItemModel> { qItem });

            vm.FindText = "FindMe";
            vm.ReplaceText = "Replaced";
            vm.FindReplaceScope = SearchScope.ParameterValues;
            vm.BatchFindReplaceCommand.Execute(null);

            var target = (ElementModel)qItem.TargetModel;
            Assert.AreEqual("FindMe_Mat", target.Name);
            Assert.AreEqual("Replaced_Writable", target.Parameters!.First(p => p.ParameterId.Name == "Comments").Value);
            Assert.AreEqual("FindMe_ReadOnly", target.Parameters!.First(p => p.ParameterId.Name == "Category").Value);

            vm.FindReplaceScope = SearchScope.ElementNames;
            vm.BatchFindReplaceCommand.Execute(null);
            Assert.AreEqual("Replaced_Mat", target.Name);
        }

        [Test]
        public void MergeQueueItems_CombinesFlags_RedirectsReferences_AndTransitionsToIdle()
        {
            var parent = new FakeDashboardParent();
            var dialogService = new FakeStandardsDialogService();
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService(), standardsDialogService: dialogService);

            var oak = new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Material - Oak", Aliases = new List<string> { "OakAlias1" } };
            var pine = new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Material - Pine", Aliases = new List<string> { "PineAlias1" } };
            var wall = new HostObjTypeModel
            {
                Class = "Autodesk.Revit.DB.WallType",
                Name = "Timber Wall",
                Structure = new CompoundStructureModel
                {
                    Layers = new List<SerialCompoundStructureLayer>
                    {
                        new SerialCompoundStructureLayer { MaterialId = new ElementIdModel { Name = "Material - Pine" } }
                    }
                }
            };

            var qOak = new QueueItemModel(oak, true, false);
            var qPine = new QueueItemModel(pine, false, true);
            var qWall = new QueueItemModel(wall, true, false);

            vm.StagingQueue.Add(qOak);
            vm.StagingQueue.Add(qPine);
            vm.StagingQueue.Add(qWall);
            parent.QueueItems.AddRange(vm.StagingQueue);

            var selectedList = new List<QueueItemModel> { qOak, qPine };
            vm.EditCommand.Execute(selectedList);
            Assert.AreEqual(WorkspaceMode.Edit, parent.ActiveWorkspace);

            vm.MergeQueueCommand.Execute(selectedList);

            Assert.AreEqual(1, dialogService.ShownMergeTargetDialogs.Count);
            Assert.AreEqual(WorkspaceMode.Idle, parent.ActiveWorkspace);
            Assert.AreEqual(2, vm.StagingQueue.Count);
            Assert.IsTrue(qOak.WillEnforce);
            Assert.IsTrue(qOak.WillSave);
            Assert.IsTrue(qOak.IsEdited);

            var oakModel = (MaterialModel)qOak.Model;
            CollectionAssert.Contains(oakModel.Aliases, "OakAlias1");
            CollectionAssert.Contains(oakModel.Aliases, "Material - Pine");
            CollectionAssert.Contains(oakModel.Aliases, "PineAlias1");

            var wallModel = (HostObjTypeModel)qWall.Model;
            Assert.AreEqual("Material - Oak", wallModel.Structure!.Layers![0].MaterialId!.Name);
        }

        [Test]
        public void AllQueueCommands_ReturnFalseFromCanExecute_WhenParentOrDispatcherIsBusy()
        {
            var parent = new FakeDashboardParent
            {
                SelectedSource = new ProjectStandardsSourceViewModel { DisplayName = "Source" }
            };
            var dispatcher = new BusyTestDispatcher();
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService(), dispatcher);

            var mat1 = new QueueItemModel(new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Mat1" }, true, false);
            var mat2 = new QueueItemModel(new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Mat2" }, true, false);
            vm.StagingQueue.Add(mat1);
            vm.StagingQueue.Add(mat2);
            var twoItems = new List<QueueItemModel> { mat1, mat2 };

            Assert.IsTrue(vm.PushToQueueCommand.CanExecute("Enforce"));
            Assert.IsTrue(vm.RemoveFromQueueCommand.CanExecute(twoItems));
            Assert.IsTrue(vm.MergeQueueCommand.CanExecute(twoItems));
            Assert.IsTrue(vm.EditCommand.CanExecute(twoItems));
            Assert.IsTrue(vm.DiffCommand.CanExecute(twoItems));
            Assert.IsTrue(vm.BatchFindReplaceCommand.CanExecute(null));
            Assert.IsTrue(vm.ApplyEditsCommand.CanExecute(null));
            Assert.IsTrue(vm.CancelEditsCommand.CanExecute(null));
            Assert.IsTrue(vm.ResolveConflictCommand.CanExecute(null));

            parent.IsBusy = true;

            Assert.IsFalse(vm.PushToQueueCommand.CanExecute("Enforce"));
            Assert.IsFalse(vm.RemoveFromQueueCommand.CanExecute(twoItems));
            Assert.IsFalse(vm.MergeQueueCommand.CanExecute(twoItems));
            Assert.IsFalse(vm.EditCommand.CanExecute(twoItems));
            Assert.IsFalse(vm.DiffCommand.CanExecute(twoItems));
            Assert.IsFalse(vm.BatchFindReplaceCommand.CanExecute(null));
            Assert.IsFalse(vm.ApplyEditsCommand.CanExecute(null));
            Assert.IsFalse(vm.CancelEditsCommand.CanExecute(null));
            Assert.IsFalse(vm.ResolveConflictCommand.CanExecute(null));

            parent.IsBusy = false;
            dispatcher.IsBusy = true;

            Assert.IsFalse(vm.PushToQueueCommand.CanExecute("Enforce"));
            Assert.IsFalse(vm.CancelEditsCommand.CanExecute(null));
            Assert.IsFalse(vm.DiffCommand.CanExecute(twoItems));
        }

        [Test]
        public async Task ExecuteDiffAsync_DeepClonesPayloads_AndClearsStaleClustersOnDocumentChange()
        {
            var parent = new FakeDashboardParent();
            var adapter = new FakeStandardsManagementAdapter
            {
                ActiveDocument = new ActiveDocumentContext { DocumentKey = "doc-1", HasActiveDocument = true }
            };
            adapter.DiffClusters.Add(new DuplicateClusterModel());

            var dispatcher = new SynchronousRevitDispatcher<IStandardsManagementAdapter>(adapter);
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService(), dispatcher);

            var mat = new QueueItemModel(new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Oak" }, true, false);
            vm.StagingQueue.Add(mat);

            await vm.ExecuteDiffAsync(new List<QueueItemModel> { mat });

            Assert.AreEqual(1, adapter.AnalyzeDiffCallCount);
            Assert.AreNotSame(mat.TargetModel, adapter.ExecutedDiffRequests[0][0], "Diff payload must be deep-cloned before async dispatch.");
            Assert.AreEqual(1, vm.ActiveDiffClusters.Count);
            Assert.AreEqual(WorkspaceMode.Diff, parent.ActiveWorkspace);

            // Switch active document and run diff with empty clusters -> previous clusters cleared
            adapter.ActiveDocument = new ActiveDocumentContext { DocumentKey = "doc-2", HasActiveDocument = true };
            adapter.DiffClusters.Clear();

            await vm.ExecuteDiffAsync(new List<QueueItemModel> { mat });

            Assert.AreEqual(0, vm.ActiveDiffClusters.Count);
        }

        [Test]
        public async Task ExecuteDiffAsync_DoesNotTransitionWorkspace_WhenParentIsDisposed()
        {
            var parent = new FakeDashboardParent();
            var adapter = new FakeStandardsManagementAdapter
            {
                AnalyzeDiffHandler = (_, _) =>
                {
                    parent.IsDisposed = true;
                    return new StandardsDiffOutcome
                    {
                        Clusters = new[] { new DuplicateClusterModel() }
                    };
                }
            };
            var dispatcher = new SynchronousRevitDispatcher<IStandardsManagementAdapter>(adapter);
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService(), dispatcher);
            var mat = new QueueItemModel(new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Oak" }, true, false);

            await vm.ExecuteDiffAsync(new List<QueueItemModel> { mat });

            Assert.AreEqual(WorkspaceMode.Idle, parent.ActiveWorkspace);
            Assert.AreEqual(0, vm.ActiveDiffClusters.Count);
        }

        [Test]
        public async Task ExecuteEditAsync_DispatchesGetEditorCatalog_AndTransitionsToEditMode()
        {
            var parent = new FakeDashboardParent();
            var adapter = new FakeStandardsManagementAdapter
            {
                EditorCatalog = new StandardsEditorCatalogSnapshot
                {
                    ActiveDocument = new ActiveDocumentContext { DocumentKey = "doc-1", HasActiveDocument = true },
                    AvailableMaterials = new[] { "Concrete", "Steel" }
                }
            };
            var dispatcher = new SynchronousRevitDispatcher<IStandardsManagementAdapter>(adapter);
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService(), dispatcher);

            var mat = new QueueItemModel(new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Oak" }, true, false);
            vm.StagingQueue.Add(mat);

            await vm.ExecuteEditAsync(new List<QueueItemModel> { mat });

            Assert.AreEqual(1, adapter.GetEditorCatalogCallCount);
            Assert.AreEqual(WorkspaceMode.Edit, parent.ActiveWorkspace);
            Assert.IsNotNull(vm.SelectedElement);
        }

        [Test]
        public void PushToQueue_SameNamedViewAndTemplateAndUnnamedSheets_CoexistAndGroupSeparately()
        {
            var view = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            };
            var template = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            };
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

            var source = new ProjectStandardsSourceViewModel { DisplayName = "Source" };
            var viewsGroup = new StandardGroupModel { Name = "Views" };
            var viewsClass = new StandardClassModel { Name = "Views" };
            viewsClass.Children.Add(new StandardElementModel(view) { IsChecked = true });
            viewsClass.Children.Add(new StandardElementModel(template) { IsChecked = true });
            viewsClass.Children.Add(new StandardElementModel(sheetA101) { IsChecked = true });
            viewsClass.Children.Add(new StandardElementModel(sheetA102) { IsChecked = true });
            viewsGroup.Children.Add(viewsClass);
            source.SourceHierarchy.Add(viewsGroup);

            var parent = new FakeDashboardParent { SelectedSource = source };
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService());

            vm.PushToQueueCommand.Execute("Enforce");

            Assert.AreEqual(4, vm.StagingQueue.Count, "All four items should be staged without canonical key collisions.");
            var groupNames = vm.StagingQueueView.Groups.Cast<System.Windows.Data.CollectionViewGroup>().Select(g => g.Name?.ToString()).ToList();
            CollectionAssert.Contains(groupNames, "Views");
            CollectionAssert.Contains(groupNames, "View Templates");
        }

        [Test]
        public void CanExecuteMergeQueue_RejectsMismatchedIsViewTemplateOrViewType()
        {
            var parent = new FakeDashboardParent();
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService());

            var floorView = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "V1",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, false);
            var floorTemplate1 = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "T1",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, false);
            var floorTemplate2 = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "T2",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            }, true, false);
            var ceilingTemplate = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "T3",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "CeilingPlan")
            }, true, false);

            vm.StagingQueue.Add(floorView);
            vm.StagingQueue.Add(floorTemplate1);
            vm.StagingQueue.Add(floorTemplate2);
            vm.StagingQueue.Add(ceilingTemplate);

            Assert.IsFalse(vm.MergeQueueCommand.CanExecute(new List<QueueItemModel> { floorView, floorTemplate1 }),
                "Must reject merging a live View with a View Template.");
            Assert.IsFalse(vm.MergeQueueCommand.CanExecute(new List<QueueItemModel> { floorTemplate1, ceilingTemplate }),
                "Must reject merging View Templates of different ViewTypes.");
            Assert.IsTrue(vm.MergeQueueCommand.CanExecute(new List<QueueItemModel> { floorTemplate1, floorTemplate2 }),
                "Should allow merging View Templates with matching IsViewTemplate and ViewType.");
        }

        [Test]
        public void ExecuteResolveConflict_MatchesByCanonicalKey_WhenViewAndTemplateShareName()
        {
            var parent = new FakeDashboardParent();
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService());

            var liveView = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(new ParameterIdModel { Name = "View Scale", StorageType = "Integer", Id = -1006901 }, "48", null, false)
                }
            }, true, false);

            var viewTemplate = new QueueItemModel(new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel(new ParameterIdModel { Name = "View Scale", StorageType = "Integer", Id = -1006901 }, "48", null, false)
                }
            }, true, false);

            vm.StagingQueue.Add(liveView);
            vm.StagingQueue.Add(viewTemplate);
            vm.SelectedQueueItems.Add(liveView);
            vm.SelectedQueueItems.Add(viewTemplate);

            var diffRow = new ParameterDiffRowModel
            {
                ParameterName = "View Scale",
                WinningValueElementId = new ElementIdModel { Id = 100 }
            };
            diffRow.Options.Add(new ParameterValueOption { DisplayText = "96", ElementId = new ElementIdModel { Id = 100 } });
            diffRow.Options.Add(new ParameterValueOption { DisplayText = "48", ElementId = new ElementIdModel { Id = 200 } });

            vm.ActiveDiffClusters.Add(new DuplicateClusterModel
            {
                TypeMappings = new ObservableCollection<TypeMappingModel>
                {
                    new TypeMappingModel
                    {
                        TargetType = new DuplicateTypeModel
                        {
                            Name = "Standard",
                            CanonicalKey = "ViewTemplates::[FloorPlan]_Standard"
                        },
                        ParameterResolutions = new ObservableCollection<ParameterDiffRowModel> { diffRow }
                    }
                }
            });

            vm.ResolveConflictCommand.Execute(null);

            Assert.IsTrue(viewTemplate.IsDiffed, "Matching View Template must be marked diffed.");
            Assert.AreEqual("96", ((ViewModel)viewTemplate.TargetModel).Parameters![0].Value);
            Assert.IsFalse(liveView.IsDiffed, "Same-named live View must not be mutated.");
            Assert.AreEqual("48", ((ViewModel)liveView.TargetModel).Parameters![0].Value);
        }

        [Test]
        public void ExecuteResolveConflict_WritesBackTypedViewProperties_AndCapabilityBags()
        {
            var parent = new FakeDashboardParent();
            var vm = new StagingQueueViewModel(parent, new PocoIdentityService());

            var targetViewModel = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Floor Plan Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan"),
                Scale = 48,
                DetailLevel = new EnumModel("ViewDetailLevel", "Coarse"),
                DisplayStyle = new EnumModel("DisplayStyle", "Wireframe"),
                PlanSettings = new PlanSettingsModel
                {
                    ViewRange = new PlanViewRangeModel { CutPlaneOffset = 3.0 }
                }
            };

            var queueItem = new QueueItemModel(targetViewModel, true, false);
            vm.StagingQueue.Add(queueItem);
            vm.SelectedQueueItems.Add(queueItem);

            var sourceId = new ElementIdModel { Id = 100 };
            var targetId = new ElementIdModel { Id = 200 };

            ParameterDiffRowModel MakeRow(string name, DiffPropertyKind kind, string displayText, object? typedValue)
            {
                var row = new ParameterDiffRowModel
                {
                    ParameterName = name,
                    PropertyKind = kind,
                    WinningValueElementId = sourceId
                };
                row.Options.Add(new ParameterValueOption { ElementId = sourceId, DisplayText = displayText, TypedValue = typedValue });
                row.Options.Add(new ParameterValueOption { ElementId = targetId, DisplayText = "Old" });
                return row;
            }

            var newTemplateId = new ElementIdModel { Name = "Arch Template", Class = "Autodesk.Revit.DB.View", IsTemplate = true };
            var newOverrides = new List<CategoryGraphicOverridesModel>
            {
                new CategoryGraphicOverridesModel { Category = new CategoryIdModel { Name = "Walls", Id = -2000011 }, IsHidden = true }
            };
            var newFilters = new List<ViewFilterOverrideModel>
            {
                new ViewFilterOverrideModel { FilterId = new ElementIdModel { Name = "Fire Rating" }, IsVisible = false, IsEnabled = true }
            };
            var newNonControlled = new List<ParameterIdModel>
            {
                new ParameterIdModel { Id = -1011002, BuiltInParameterName = "VIEW_DETAIL_LEVEL", Name = "Detail Level" }
            };
            var newPlanSettings = new PlanSettingsModel
            {
                ViewRange = new PlanViewRangeModel { CutPlaneOffset = 4.5 },
                UnderlayOrientation = new EnumModel("UnderlayOrientation", "LookDown")
            };
            var newThreeDSettings = new ThreeDSettingsModel { IsPerspective = true, IsLocked = true };
            var newScheduleSettings = new ScheduleSettingsModel { Kind = ScheduleKind.SingleCategory, IsItemized = false };
            var newSheetSettings = new SheetSettingsModel { SheetNumber = "A102" };

            vm.ActiveDiffClusters.Add(new DuplicateClusterModel
            {
                TypeMappings = new ObservableCollection<TypeMappingModel>
                {
                    new TypeMappingModel
                    {
                        TargetType = new DuplicateTypeModel
                        {
                            Name = "Floor Plan Standard",
                            CanonicalKey = queueItem.CanonicalKey
                        },
                        ParameterResolutions = new ObservableCollection<ParameterDiffRowModel>
                        {
                            MakeRow("View Scale", DiffPropertyKind.ViewScale, "96", null), // fallback string parse
                            MakeRow("Detail Level", DiffPropertyKind.ViewDetailLevel, "Fine", new EnumModel("ViewDetailLevel", "Fine")),
                            MakeRow("Display Style", DiffPropertyKind.ViewDisplayStyle, "ShadingWithEdges", new EnumModel("DisplayStyle", "ShadingWithEdges")),
                            MakeRow("View Template", DiffPropertyKind.ViewTemplateId, "Arch Template", newTemplateId),
                            MakeRow("Far Clip Offset", DiffPropertyKind.ViewFarClipOffset, "12.5", null),
                            MakeRow("Category Graphic Overrides", DiffPropertyKind.ViewCategoryGraphicOverrides, "1 override", newOverrides),
                            MakeRow("View Filter Overrides", DiffPropertyKind.ViewFilterOverrides, "1 filter", newFilters),
                            MakeRow("Non-Controlled Template Parameters", DiffPropertyKind.ViewNonControlledParameterIds, "1 param", newNonControlled),
                            MakeRow("Plan Settings", DiffPropertyKind.ViewPlanSettings, "Cut=4.5", newPlanSettings),
                            MakeRow("3D Settings", DiffPropertyKind.ViewThreeDSettings, "Perspective", newThreeDSettings),
                            MakeRow("Schedule Settings", DiffPropertyKind.ViewScheduleSettings, "SingleCategory", newScheduleSettings),
                            MakeRow("Sheet Settings", DiffPropertyKind.ViewSheetSettings, "A102", newSheetSettings)
                        }
                    }
                }
            });

            vm.ResolveConflictCommand.Execute(null);

            var updated = (ViewModel)queueItem.TargetModel;
            Assert.IsTrue(queueItem.IsDiffed);
            Assert.AreEqual(96, updated.Scale);
            Assert.AreEqual("Fine", updated.DetailLevel?.Value);
            Assert.AreEqual("ShadingWithEdges", updated.DisplayStyle?.Value);
            Assert.AreEqual("Arch Template", updated.ViewTemplateId?.Name);
            Assert.AreEqual(12.5, updated.FarClipOffset);
            Assert.AreEqual(1, updated.CategoryGraphicOverrides?.Count);
            Assert.IsTrue(updated.CategoryGraphicOverrides![0].IsHidden);
            Assert.AreEqual(1, updated.ViewFilterOverrides?.Count);
            Assert.IsFalse(updated.ViewFilterOverrides![0].IsVisible);
            Assert.AreEqual(1, updated.NonControlledParameterIds.Count);
            Assert.AreEqual(-1011002, updated.NonControlledParameterIds[0].Id);
            Assert.AreEqual("VIEW_DETAIL_LEVEL", updated.NonControlledParameterIds[0].BuiltInParameterName);
            Assert.AreEqual(4.5, updated.PlanSettings?.ViewRange?.CutPlaneOffset);
            Assert.AreEqual("LookDown", updated.PlanSettings?.UnderlayOrientation?.Value);
            Assert.IsTrue(updated.ThreeDSettings?.IsPerspective);
            Assert.AreEqual(ScheduleKind.SingleCategory, updated.ScheduleSettings?.Kind);
            Assert.AreEqual("A102", updated.SheetSettings?.SheetNumber);
        }
    }
}
