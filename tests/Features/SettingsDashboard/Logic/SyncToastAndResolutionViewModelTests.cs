using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.SettingsDashboard.Adapters;
using Synthetic.Features.SettingsDashboard.Models;
using Synthetic.Features.SettingsDashboard.Services;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.SettingsDashboard
{
    [TestFixture]
    [UnitTest]
    [Parallelizable(ParallelScope.All)]
    public class SyncToastAndResolutionViewModelTests
    {
        private sealed class FakeSettingsSyncAdapter : ISettingsSyncAdapter
        {
            public int PullCalls { get; private set; }
            public int PushCalls { get; private set; }
            public string? LastFilePath { get; private set; }
            public Func<string, SyncOperationOutcome>? PullBehavior { get; set; }
            public Func<string, SyncOperationOutcome>? PushBehavior { get; set; }

            public SyncOperationOutcome PullFromLinkedFile(string filePath, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PullCalls++;
                LastFilePath = filePath;
                return PullBehavior != null
                    ? PullBehavior(filePath)
                    : SyncOperationOutcome.Success(SyncOperationKind.Pull, filePath);
            }

            public SyncOperationOutcome PushToLinkedFile(string filePath, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PushCalls++;
                LastFilePath = filePath;
                return PushBehavior != null
                    ? PushBehavior(filePath)
                    : SyncOperationOutcome.Success(SyncOperationKind.Push, filePath);
            }
        }

        [Test]
        public async Task SyncResolutionViewModel_ExecuteSyncAsync_Pull_DispatchesRejectIfBusy_ClosesDialog_AndPromptsSuccess()
        {
            var adapter = new FakeSettingsSyncAdapter();
            var dispatcher = new SynchronousRevitDispatcher<ISettingsSyncAdapter>(adapter);
            var prompts = new FakeUserPromptService();
            var vm = new SyncResolutionViewModel(@"C:\Studio\settings.json", dispatcher, prompts);

            bool? closedResult = null;
            vm.RequestClose += result => closedResult = result;

            RevitDispatchOutcome<SyncOperationOutcome> outcome = await vm.ExecuteSyncAsync(SyncOperationKind.Pull);

            Assert.AreEqual(DispatchStatus.Succeeded, outcome.Status);
            Assert.IsTrue(outcome.Value?.Succeeded);
            Assert.AreEqual(1, adapter.PullCalls);
            Assert.AreEqual(0, adapter.PushCalls);
            Assert.AreEqual(@"C:\Studio\settings.json", adapter.LastFilePath);
            Assert.AreEqual(RevitDispatchMode.RejectIfBusy, dispatcher.LastDispatchMode);
            Assert.AreEqual(true, closedResult);
            Assert.AreEqual(1, prompts.ShownMessages.Count);
            StringAssert.Contains("Successfully pulled", prompts.ShownMessages[0]);
        }

        [Test]
        public async Task SyncResolutionViewModel_ExecuteSyncAsync_Push_And_ReentrancyGuard_RejectsSecondDispatch()
        {
            var adapter = new FakeSettingsSyncAdapter();
            var dispatcher = new SynchronousRevitDispatcher<ISettingsSyncAdapter>(adapter);
            var prompts = new FakeUserPromptService();
            var vm = new SyncResolutionViewModel(@"C:\Studio\settings.json", dispatcher, prompts);

            Assert.IsTrue(vm.PullCommand.CanExecute(null));
            Assert.IsTrue(vm.PushCommand.CanExecute(null));

            RevitDispatchOutcome<SyncOperationOutcome> first = await vm.ExecuteSyncAsync(SyncOperationKind.Push);
            Assert.AreEqual(DispatchStatus.Succeeded, first.Status);
            Assert.AreEqual(1, adapter.PushCalls);
            Assert.IsTrue(vm.HasDispatchedSync);
            Assert.IsFalse(vm.PullCommand.CanExecute(null));
            Assert.IsFalse(vm.PushCommand.CanExecute(null));

            RevitDispatchOutcome<SyncOperationOutcome> second = await vm.ExecuteSyncAsync(SyncOperationKind.Pull);
            Assert.AreEqual(DispatchStatus.BusyRejected, second.Status);
            Assert.AreEqual(0, adapter.PullCalls);
            Assert.AreEqual(1, dispatcher.DispatchCount);
            StringAssert.Contains("Successfully pushed", prompts.ShownMessages[0]);
        }

        [TestCase(DispatchStatus.DocumentClosed)]
        [TestCase(DispatchStatus.DocumentMismatch)]
        [TestCase(DispatchStatus.Faulted)]
        public async Task SyncResolutionViewModel_DispatchFailureStatus_SurfacesErrorPromptWithoutThrowing(
            DispatchStatus simulatedStatus)
        {
            var adapter = new FakeSettingsSyncAdapter();
            var dispatcher = new SynchronousRevitDispatcher<ISettingsSyncAdapter>(adapter)
            {
                SimulatedStatus = simulatedStatus
            };
            var prompts = new FakeUserPromptService();
            var vm = new SyncResolutionViewModel(@"C:\Studio\settings.json", dispatcher, prompts);

            RevitDispatchOutcome<SyncOperationOutcome> outcome = await vm.ExecuteSyncAsync(SyncOperationKind.Pull);

            Assert.AreEqual(simulatedStatus, outcome.Status);
            Assert.AreEqual(1, prompts.ShownMessages.Count);
            StringAssert.Contains(simulatedStatus.ToString(), prompts.ShownMessages[0]);
        }

        [Test]
        public async Task SyncResolutionViewModel_NullPromptService_DoesNotThrowOnCompletion()
        {
            var adapter = new FakeSettingsSyncAdapter
            {
                PullBehavior = path => SyncOperationOutcome.Failed(SyncOperationKind.Pull, path, "Missing file")
            };
            var dispatcher = new SynchronousRevitDispatcher<ISettingsSyncAdapter>(adapter);
            var vm = new SyncResolutionViewModel(@"C:\Studio\settings.json", dispatcher, userPromptService: null);

            RevitDispatchOutcome<SyncOperationOutcome> outcome = await vm.ExecuteSyncAsync(SyncOperationKind.Pull);

            Assert.AreEqual(DispatchStatus.Succeeded, outcome.Status);
            Assert.IsFalse(outcome.Value?.Succeeded);
        }

        private sealed class FakeSyncDialogService : ISettingsDashboardDialogService
        {
            public Func<SyncResolutionViewModel, bool?>? OnShowSyncResolution { get; set; }
            public int ShowSyncResolutionCalls { get; private set; }

            public bool? ShowNetworkPathsWizard(NetworkPathsWizardViewModel viewModel) => null;

            public bool? ShowSyncResolution(SyncResolutionViewModel viewModel)
            {
                ShowSyncResolutionCalls++;
                return OnShowSyncResolution != null ? OnShowSyncResolution(viewModel) : false;
            }
        }

        private sealed class ControllableSyncDispatcher : ICoalescedRevitDispatcher<ISettingsSyncAdapter>, IDisposable
        {
            public TaskCompletionSource<RevitDispatchOutcome<SyncOperationOutcome>>? PendingTcs { get; set; }
            public bool IsBusy { get; private set; }
            public int DisposeCount { get; private set; }

            public event EventHandler? IsBusyChanged;

            public void CancelCurrent() { }

            public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<ISettingsSyncAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                if (typeof(TOutcome) == typeof(SyncOperationOutcome) && PendingTcs != null)
                {
                    IsBusy = true;
                    IsBusyChanged?.Invoke(this, EventArgs.Empty);
                    return (Task<RevitDispatchOutcome<TOutcome>>)(object)PendingTcs.Task;
                }

                return Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(DispatchStatus.Faulted, "Unexpected dispatch"));
            }

            public void Dispose()
            {
                DisposeCount++;
            }
        }

        [Test]
        public void SyncToastViewModel_DismissWithoutResolve_DisposesDispatcherImmediatelyOnDispose()
        {
            var dispatcher = new ControllableSyncDispatcher();
            var dialogs = new FakeSyncDialogService();
            var toastVm = new SyncToastViewModel(@"C:\Studio\settings.json", dispatcher, dialogs);

            bool closeRequested = false;
            toastVm.RequestClose += () => closeRequested = true;

            toastVm.CloseCommand.Execute(null);
            Assert.IsTrue(closeRequested);
            Assert.AreEqual(0, dispatcher.DisposeCount);

            toastVm.Dispose();
            Assert.AreEqual(1, dispatcher.DisposeCount);
        }

        [Test]
        public void SyncToastViewModel_ResolveAndIgnore_DisposesDispatcherImmediatelyOnDispose()
        {
            var dispatcher = new ControllableSyncDispatcher();
            var dialogs = new FakeSyncDialogService
            {
                OnShowSyncResolution = resVm =>
                {
                    resVm.IgnoreCommand.Execute(null);
                    return false;
                }
            };
            var toastVm = new SyncToastViewModel(@"C:\Studio\settings.json", dispatcher, dialogs);

            toastVm.ResolveCommand.Execute(null);
            Assert.AreEqual(1, dialogs.ShowSyncResolutionCalls);

            toastVm.Dispose();
            Assert.AreEqual(1, dispatcher.DisposeCount);
        }

        [Test]
        public void SyncToastViewModel_ResolveWithInFlightPull_DefersDisposeUntilDispatchCompletion()
        {
            var tcs = new TaskCompletionSource<RevitDispatchOutcome<SyncOperationOutcome>>();
            var dispatcher = new ControllableSyncDispatcher { PendingTcs = tcs };
            var prompts = new FakeUserPromptService();
            var dialogs = new FakeSyncDialogService
            {
                OnShowSyncResolution = resVm =>
                {
                    resVm.PullCommand.Execute(null);
                    return true;
                }
            };
            var toastVm = new SyncToastViewModel(@"C:\Studio\settings.json", dispatcher, dialogs, prompts);

            bool toastClosed = false;
            toastVm.RequestClose += () => toastClosed = true;

            toastVm.ResolveCommand.Execute(null);
            Assert.IsTrue(toastClosed);

            // Window Closed fires while ExternalEvent turn is still queued in Revit's idle loop:
            toastVm.Dispose();
            Assert.AreEqual(0, dispatcher.DisposeCount, "Dispatcher must NOT be disposed before DispatchAsync completes.");

            // Revit executes the ExternalEvent and completes DispatchAsync:
            tcs.SetResult(RevitDispatchOutcome<SyncOperationOutcome>.Succeeded(
                SyncOperationOutcome.Success(SyncOperationKind.Pull, @"C:\Studio\settings.json")));

            Assert.AreEqual(1, dispatcher.DisposeCount, "Dispatcher must be disposed once DispatchAsync continuation completes.");
            Assert.AreEqual(1, prompts.ShownMessages.Count);
            StringAssert.Contains("Successfully pulled", prompts.ShownMessages[0]);
        }
    }
}
