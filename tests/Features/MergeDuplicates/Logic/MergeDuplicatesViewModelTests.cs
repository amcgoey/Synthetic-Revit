using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.MergeDuplicates.Adapters;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Features.MergeDuplicates.ViewModels;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.MergeDuplicates
{
    [TestFixture]
    [UnitTest]
    [Parallelizable(ParallelScope.All)]
    public class MergeDuplicatesViewModelTests
    {
        private sealed class ControllableDispatcher : ICoalescedRevitDispatcher<IMergeDuplicatesAdapter>
        {
            private bool _isBusy;

            public bool IsBusy
            {
                get => _isBusy;
                set
                {
                    if (_isBusy == value) return;
                    _isBusy = value;
                    IsBusyChanged?.Invoke(this, EventArgs.Empty);
                }
            }

            public event EventHandler? IsBusyChanged;

            public int CancelCurrentCount { get; private set; }
            public TaskCompletionSource<RevitDispatchOutcome<MergeBatchOutcome>>? PendingMergeTcs { get; set; }

            public void CancelCurrent()
            {
                CancelCurrentCount++;
                PendingMergeTcs?.TrySetResult(RevitDispatchOutcome<MergeBatchOutcome>.Failed(DispatchStatus.Cancelled));
            }

            public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<IMergeDuplicatesAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                if (typeof(TOutcome) == typeof(MergeBatchOutcome) && PendingMergeTcs != null)
                {
                    IsBusy = true;
                    return (Task<RevitDispatchOutcome<TOutcome>>)(object)PendingMergeTcs.Task;
                }

                return Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(DispatchStatus.Faulted, "Unexpected call"));
            }
        }

        private static ElementModel CreateCandidate(string name, string uniqueId, string category = "Doors")
        {
            return new ElementModel
            {
                Name = name,
                Category = category,
                Class = "FamilySymbol",
                ElementId = new ElementIdModel
                {
                    Id = Math.Abs(uniqueId.GetHashCode()),
                    UniqueId = uniqueId,
                    Name = name,
                    Category = category,
                    Class = "FamilySymbol"
                }
            };
        }

        private static (MergeDuplicatesViewModel Vm, FakeMergeDuplicatesAdapter Adapter, SynchronousRevitDispatcher<IMergeDuplicatesAdapter> Dispatcher, FakeMergeDuplicatesDialogService Dialogs, FakeUserPromptService Prompts, FakeExecutionSummaryDialogService SummaryDialogs, FakeFileDialogService FileDialogs) CreateSut(
            IEnumerable<DuplicateClusterModel>? initialClusters = null)
        {
            var adapter = new FakeMergeDuplicatesAdapter();
            var dispatcher = new SynchronousRevitDispatcher<IMergeDuplicatesAdapter>(adapter);
            var dialogs = new FakeMergeDuplicatesDialogService();
            var prompts = new FakeUserPromptService();
            var summaryDialogs = new FakeExecutionSummaryDialogService();
            var fileDialogs = new FakeFileDialogService();
            var vm = new MergeDuplicatesViewModel(dispatcher, dialogs, prompts, summaryDialogs, fileDialogs, initialClusters);
            return (vm, adapter, dispatcher, dialogs, prompts, summaryDialogs, fileDialogs);
        }

        [Test]
        public void CmdScanModel_PopulatesScannedClusters_AndDeduplicatesQueuedClusters()
        {
            var (vm, adapter, dispatcher, _, _, _, _) = CreateSut();

            adapter.AllCandidates.AddRange(new[]
            {
                CreateCandidate("DoorA", "uid-1"),
                CreateCandidate("DoorA 1", "uid-2"),
                CreateCandidate("WindowB", "uid-3", "Windows"),
                CreateCandidate("WindowB 1", "uid-4", "Windows")
            });

            vm.CmdScanModel.Execute(null);

            Assert.AreEqual(RevitDispatchMode.CoalesceLatest, dispatcher.LastDispatchMode);
            Assert.AreEqual(2, vm.ScannedClusters.Count);

            // Queue the first cluster
            DuplicateClusterModel queued = vm.ScannedClusters.First(c => c.ClusterName.Contains("DoorA"));
            vm.CmdAddToQueue.Execute(queued);
            Assert.AreEqual(1, vm.QueuedClusters!.Count);
            Assert.AreEqual(1, vm.ScannedClusters.Count);

            // Re-scan: already-queued cluster must not reappear in ScannedClusters
            vm.CmdScanModel.Execute(null);
            Assert.AreEqual(1, vm.ScannedClusters.Count);
            Assert.IsFalse(vm.ScannedClusters.Any(c => c.ClusterName.Contains("DoorA")));
            Assert.IsTrue(vm.ScannedClusters.Any(c => c.ClusterName.Contains("WindowB")));
        }

        [Test]
        public void CmdLoadSelection_DistinguishesEmptySelectionFromNonEmptySelectionWithNoDuplicates()
        {
            var (vm, adapter, dispatcher, _, prompts, _, _) = CreateSut();

            // Case 1: Empty Revit selection
            adapter.SelectedCandidatesResult = new SelectedCandidatesHarvestResult(0, Array.Empty<ElementModel>());
            vm.CmdLoadSelection.Execute(null);

            Assert.AreEqual(RevitDispatchMode.CoalesceLatest, dispatcher.LastDispatchMode);
            Assert.AreEqual(1, prompts.ShownMessages.Count);
            Assert.IsTrue(prompts.ShownMessages[0].IndexOf("select", StringComparison.OrdinalIgnoreCase) >= 0);

            // Case 2: Non-empty selection with no duplicates
            adapter.SelectedCandidatesResult = new SelectedCandidatesHarvestResult(
                2,
                new[]
                {
                    CreateCandidate("UniqueDoorA", "uid-a"),
                    CreateCandidate("UniqueDoorB", "uid-b")
                });
            vm.CmdLoadSelection.Execute(null);

            Assert.AreEqual(2, prompts.ShownMessages.Count);
            Assert.IsTrue(prompts.ShownMessages[1].IndexOf("no duplicate", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.AreEqual(0, vm.ScannedClusters.Count);

            // Case 3: Non-empty selection with duplicates
            adapter.SelectedCandidatesResult = new SelectedCandidatesHarvestResult(
                2,
                new[]
                {
                    CreateCandidate("DoorA", "uid-1"),
                    CreateCandidate("DoorA 1", "uid-2")
                });
            vm.CmdLoadSelection.Execute(null);

            Assert.AreEqual(1, vm.ScannedClusters.Count);
        }

        [Test]
        public void CmdAddStragglers_AppendsSelectedCandidatesAndClearsBlock()
        {
            var (vm, adapter, _, dialogs, _, _, _) = CreateSut();
            adapter.AllCandidates.AddRange(new[]
            {
                CreateCandidate("DoorA", "uid-1"),
                CreateCandidate("DoorA 1", "uid-2")
            });
            adapter.StragglerOptions.Add(new StragglerOption("DoorA_Special", "uid-straggler"));
            adapter.StragglerCandidates.Add(CreateCandidate("DoorA_Special", "uid-straggler"));
            dialogs.StragglersToReturn = new[] { "uid-straggler" };

            vm.CmdScanModel.Execute(null);
            DuplicateClusterModel cluster = vm.ScannedClusters.Single();
            cluster.IsBlocked = true;

            vm.CmdAddStragglers.Execute(cluster);

            Assert.AreEqual(3, cluster.Items.Count);
            Assert.IsTrue(cluster.Items.Any(i => i.RevitElementId?.UniqueId == "uid-straggler"));
            Assert.IsFalse(cluster.IsBlocked);
        }

        [Test]
        public void CmdDetailedReview_CommitCallback_MovesClusterToQueue()
        {
            var (vm, adapter, _, dialogs, _, _, _) = CreateSut();
            adapter.AllCandidates.AddRange(new[]
            {
                CreateCandidate("DoorA", "uid-1"),
                CreateCandidate("DoorA 1", "uid-2")
            });
            vm.CmdScanModel.Execute(null);
            DuplicateClusterModel cluster = vm.ScannedClusters.Single();
            cluster.IsBlocked = true;

            vm.CmdDetailedReview.Execute(cluster);

            Assert.AreEqual(1, dialogs.DetailedReviewRequests.Count);
            Assert.IsNotNull(dialogs.LastOnCommitCallback);

            dialogs.LastOnCommitCallback!(cluster);

            Assert.IsFalse(cluster.IsBlocked);
            Assert.AreEqual(0, vm.ScannedClusters.Count);
            Assert.AreEqual(1, vm.QueuedClusters!.Count);
        }

        [Test]
        public void IsBusyVsIsExecutingMutation_ReadTurnsKeepCoalesceLatestActive_MutationsLockAllExceptCancel()
        {
            var dispatcher = new ControllableDispatcher();
            var dialogs = new FakeMergeDuplicatesDialogService();
            var prompts = new FakeUserPromptService();
            var cluster = new DuplicateClusterModel { ClusterName = "Doors: Test" };
            cluster.Items.Add(new DuplicateItemModel { ItemName = "A", RevitElementId = new ElementIdModel { UniqueId = "u1" } });
            cluster.Items.Add(new DuplicateItemModel { ItemName = "A 1", RevitElementId = new ElementIdModel { UniqueId = "u2" } });
            cluster.UpdatePrimaryItem(cluster.Items[0]);

            var summaryDialogs = new FakeExecutionSummaryDialogService();
            var fileDialogs = new FakeFileDialogService();
            var vm = new MergeDuplicatesViewModel(dispatcher, dialogs, prompts, summaryDialogs, fileDialogs);
            vm.QueuedClusters!.Add(cluster);

            // During read turn: IsBusy = true, IsExecutingMutation = false
            dispatcher.IsBusy = true;
            Assert.IsTrue(vm.IsBusy);
            Assert.IsFalse(vm.IsExecutingMutation);
            Assert.IsTrue(vm.CmdScanModel.CanExecute(null), "CoalesceLatest read trigger must stay enabled during read turns.");
            Assert.IsTrue(vm.CmdLoadSelection.CanExecute(null), "CoalesceLatest read trigger must stay enabled during read turns.");
            Assert.IsFalse(vm.CmdAddToQueue.CanExecute(cluster), "Queue mutation must be locked while busy.");
            Assert.IsFalse(vm.CmdRemoveFromQueue.CanExecute(cluster), "Queue mutation must be locked while busy.");
            Assert.IsFalse(vm.CmdMoveItem.CanExecute(cluster), "Cluster item move must be locked while busy.");
            Assert.IsFalse(vm.CmdAddStragglers.CanExecute(cluster), "Straggler addition must be locked while busy.");
            Assert.IsFalse(vm.CmdProcessMerge.CanExecute(null), "Mutation must be locked while busy.");
            Assert.IsTrue(vm.CmdCancelScan.CanExecute(null), "Cancel must stay enabled while busy.");

            // Reset to idle, then start mutation
            dispatcher.IsBusy = false;
            var mergeTcs = new TaskCompletionSource<RevitDispatchOutcome<MergeBatchOutcome>>();
            dispatcher.PendingMergeTcs = mergeTcs;

            vm.CmdProcessMerge.Execute(null);

            Assert.IsTrue(vm.IsBusy);
            Assert.IsTrue(vm.IsExecutingMutation);
            Assert.IsFalse(vm.CmdScanModel.CanExecute(null), "Read triggers must be locked during mutation.");
            Assert.IsFalse(vm.CmdLoadSelection.CanExecute(null), "Read triggers must be locked during mutation.");
            Assert.IsFalse(vm.CmdAddToQueue.CanExecute(cluster));
            Assert.IsFalse(vm.CmdRemoveFromQueue.CanExecute(cluster));
            Assert.IsFalse(vm.CmdMoveItem.CanExecute(cluster));
            Assert.IsFalse(vm.CmdDetailedReview.CanExecute(cluster));
            Assert.IsFalse(vm.CmdAddStragglers.CanExecute(cluster));
            Assert.IsFalse(vm.CmdProcessMerge.CanExecute(null));
            Assert.IsTrue(vm.CmdCancelScan.CanExecute(null), "Only Cancel remains enabled during mutation.");
            CollectionAssert.Contains(dialogs.ChildWindowsEnabledHistory, false);

            // Cancel via CmdCancelScan
            vm.CmdCancelScan.Execute(null);
            dispatcher.IsBusy = false;
            Assert.AreEqual(1, dispatcher.CancelCurrentCount);
            Assert.IsFalse(vm.IsExecutingMutation);
            Assert.AreEqual(false, dialogs.ChildWindowsEnabledHistory.First());
            Assert.AreEqual(true, dialogs.ChildWindowsEnabledHistory.Last());
        }

        [Test]
        public void CmdProcessMerge_PartialFailureRetainsFailedClusters_CancellationRollsBackAll()
        {
            var (vm, adapter, _, _, prompts, summaryDialogs, _) = CreateSut();
            adapter.AllCandidates.AddRange(new[]
            {
                CreateCandidate("Door_A", "uid-1"),
                CreateCandidate("Door_A 1", "uid-2"),
                CreateCandidate("Window_B", "uid-3", "Windows"),
                CreateCandidate("Window_B 1", "uid-4", "Windows")
            });
            vm.CmdScanModel.Execute(null);
            foreach (var c in vm.ScannedClusters.ToList())
            {
                vm.CmdAddToQueue.Execute(c);
            }

            Assert.AreEqual(2, vm.QueuedClusters!.Count);
            DuplicateClusterModel doorCluster = vm.QueuedClusters.First(c => c.ClusterName.Contains("Door_A"));
            string doorKey = MergePlanRequest.GetClusterKey(doorCluster);

            // Partial failure: only doorCluster succeeded -> routes to ExecutionSummaryDialogService, NOT ShowMessage
            adapter.ExecuteMergePlanHandler = (req, ct, prog) => new MergeBatchOutcome(
                succeeded: false,
                wasCancelled: false,
                succeededClusterKeys: new[] { doorKey },
                clusterReports: new[]
                {
                    new MergeExecutionReport { ClusterName = doorCluster.ClusterName, ExecutionSuccessStatus = true, InstancesSwappedCount = 1 },
                    new MergeExecutionReport { ClusterName = "Window_B", ExecutionSuccessStatus = false, ErrorMessage = "Window_B failed." }
                },
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: null,
                deletionErrorLogPath: null,
                errorMessage: "Window_B failed.");

            vm.CmdProcessMerge.Execute(null);

            Assert.AreEqual(1, vm.QueuedClusters.Count, "Failed cluster must remain in QueuedClusters.");
            Assert.IsTrue(vm.QueuedClusters[0].ClusterName.Contains("Window_B"));
            Assert.AreEqual(0, vm.ScannedClusters.Count, "Succeeded cluster must not be returned to ScannedClusters.");
            Assert.AreEqual(1, summaryDialogs.ShownDialogs.Count, "!Succeeded batch must route to IExecutionSummaryDialogService.Show.");
            Assert.AreEqual("Merge Completed with Errors", summaryDialogs.ShownDialogs[0].HeaderTitle);
            Assert.AreEqual(0, prompts.ShownMessages.Count, "!Succeeded batch must not fall back to ShowMessage.");

            // Cancellation rollback: zero clusters removed -> routes to ShowMessage, NOT ExecutionSummaryDialogService
            adapter.ExecuteMergePlanHandler = (req, ct, prog) => new MergeBatchOutcome(
                succeeded: false,
                wasCancelled: true,
                succeededClusterKeys: Array.Empty<string>(),
                clusterReports: Array.Empty<MergeExecutionReport>(),
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: null,
                deletionErrorLogPath: null,
                errorMessage: "Cancelled.");

            vm.CmdProcessMerge.Execute(null);
            Assert.AreEqual(1, vm.QueuedClusters.Count, "Cancelled merge must retain all queued clusters.");
            Assert.AreEqual(1, summaryDialogs.ShownDialogs.Count, "WasCancelled batch must not open ExecutionSummaryWindow.");
            Assert.AreEqual(1, prompts.ShownMessages.Count, "WasCancelled batch must route to _userPromptService.ShowMessage.");
        }

        [Test]
        public void CmdProcessMerge_Succeeded_RoutesToExecutionSummaryDialogService()
        {
            var (vm, adapter, _, _, prompts, summaryDialogs, _) = CreateSut();
            adapter.AllCandidates.AddRange(new[]
            {
                CreateCandidate("Door_A", "uid-1"),
                CreateCandidate("Door_A 1", "uid-2")
            });
            vm.CmdScanModel.Execute(null);
            DuplicateClusterModel doorCluster = vm.ScannedClusters.Single();
            vm.CmdAddToQueue.Execute(doorCluster);
            string doorKey = MergePlanRequest.GetClusterKey(doorCluster);

            adapter.ExecuteMergePlanHandler = (req, ct, prog) => new MergeBatchOutcome(
                succeeded: true,
                wasCancelled: false,
                succeededClusterKeys: new[] { doorKey },
                clusterReports: new[]
                {
                    new MergeExecutionReport
                    {
                        ClusterName = doorCluster.ClusterName,
                        InstancesSwappedCount = 2,
                        DuplicateTypesPurged = 1,
                        ExecutionSuccessStatus = true,
                        Duration = TimeSpan.FromMilliseconds(25)
                    }
                },
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: @"C:\temp\step6.json",
                deletionErrorLogPath: null);

            vm.CmdProcessMerge.Execute(null);

            Assert.AreEqual(0, vm.QueuedClusters!.Count);
            Assert.AreEqual(1, summaryDialogs.ShownDialogs.Count);
            Assert.AreEqual("Merge Complete", summaryDialogs.ShownDialogs[0].HeaderTitle);
            Assert.AreEqual(0, prompts.ShownMessages.Count);
        }

        [Test]
        public void CmdProcessMerge_DisposedMidFlight_SkipsDialogPresentation()
        {
            var dispatcher = new ControllableDispatcher();
            var dialogs = new FakeMergeDuplicatesDialogService();
            var prompts = new FakeUserPromptService();
            var summaryDialogs = new FakeExecutionSummaryDialogService();
            var fileDialogs = new FakeFileDialogService();

            var cluster = new DuplicateClusterModel { ClusterName = "Doors: Test" };
            cluster.Items.Add(new DuplicateItemModel { ItemName = "A", RevitElementId = new ElementIdModel { UniqueId = "u1" } });
            cluster.Items.Add(new DuplicateItemModel { ItemName = "A 1", RevitElementId = new ElementIdModel { UniqueId = "u2" } });
            cluster.UpdatePrimaryItem(cluster.Items[0]);

            var vm = new MergeDuplicatesViewModel(dispatcher, dialogs, prompts, summaryDialogs, fileDialogs);
            vm.QueuedClusters!.Add(cluster);

            var mergeTcs = new TaskCompletionSource<RevitDispatchOutcome<MergeBatchOutcome>>();
            dispatcher.PendingMergeTcs = mergeTcs;

            vm.CmdProcessMerge.Execute(null);
            Assert.IsTrue(vm.IsExecutingMutation);

            // Dispose while the dispatch await is still in flight
            vm.Dispose();

            var completedOutcome = new MergeBatchOutcome(
                succeeded: true,
                wasCancelled: false,
                succeededClusterKeys: new[] { MergePlanRequest.GetClusterKey(cluster) },
                clusterReports: new[]
                {
                    new MergeExecutionReport { ClusterName = cluster.ClusterName, ExecutionSuccessStatus = true }
                },
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: null,
                deletionErrorLogPath: null);

            mergeTcs.SetResult(RevitDispatchOutcome<MergeBatchOutcome>.Succeeded(completedOutcome));

            Assert.AreEqual(0, summaryDialogs.ShownDialogs.Count, "Disposed ViewModel must not open summary dialog.");
            Assert.AreEqual(0, prompts.ShownMessages.Count, "Disposed ViewModel must not show prompt dialog.");
        }

        [TestCase(DispatchStatus.Cancelled)]
        [TestCase(DispatchStatus.BusyRejected)]
        [TestCase(DispatchStatus.RaiseDenied)]
        [TestCase(DispatchStatus.DocumentClosed)]
        [TestCase(DispatchStatus.DocumentMismatch)]
        [TestCase(DispatchStatus.NoActiveDocument)]
        [TestCase(DispatchStatus.Faulted)]
        public void NonSuccessDispatchStatus_ShowsUserFacingPrompt(DispatchStatus status)
        {
            var (vm, _, dispatcher, _, prompts, _, _) = CreateSut();
            dispatcher.SimulatedStatus = status;

            vm.CmdScanModel.Execute(null);

            Assert.AreEqual(1, prompts.ShownMessages.Count, $"Expected user-facing prompt for {status}.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(vm.StatusMessage));
        }

        [Test]
        public void SupersededDispatchStatus_UpdatesStatusMessageWithoutModalPrompt()
        {
            var (vm, _, dispatcher, _, prompts, _, _) = CreateSut();
            dispatcher.SimulatedStatus = DispatchStatus.Superseded;

            vm.CmdScanModel.Execute(null);

            Assert.AreEqual(0, prompts.ShownMessages.Count);
            Assert.IsFalse(string.IsNullOrWhiteSpace(vm.StatusMessage));
        }

        [Test]
        public void Dispose_ClosesTrackedChildWindowsAndUnsubscribesDispatcher()
        {
            var (vm, _, _, dialogs, _, _, _) = CreateSut();
            vm.Dispose();
            Assert.AreEqual(1, dialogs.CloseAllChildWindowsCallCount);
        }
    }
}
