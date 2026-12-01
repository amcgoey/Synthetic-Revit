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
                            if (param.StorageType == "ElementId" &&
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

            var matParam = new ParameterModel("Comments", "FindMe_MaterialVal", null, "String", 1, null, false, false);
            var material = new ElementModel { Class = "Autodesk.Revit.DB.Material", Name = "FindMe_Material", Parameters = new List<ParameterModel> { matParam } };

            var lpParam = new ParameterModel("Comments", "FindMe_LineVal", null, "String", 1, null, false, false);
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

            var writableParam = new ParameterModel("Comments", "FindMe_Writable", null, "String", 1, null, false, false);
            var readOnlyParam = new ParameterModel("Category", "FindMe_ReadOnly", null, "String", 2, null, false, true);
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
            Assert.AreEqual("Replaced_Writable", target.Parameters!.First(p => p.Name == "Comments").Value);
            Assert.AreEqual("FindMe_ReadOnly", target.Parameters!.First(p => p.Name == "Category").Value);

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
    }
}
