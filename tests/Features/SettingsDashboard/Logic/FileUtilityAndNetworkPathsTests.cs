using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.SettingsDashboard.Services;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.SettingsDashboard
{
    [TestFixture]
    [UnitTest]
    public class FileUtilityAndNetworkPathsTests
    {
        [Test]
        public void FileUtilitySettingsViewModel_HonorsSuppressFirmwideDiskFallback_AndSavesThroughStore()
        {
            bool previousSuppress = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            try
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
                var store = new FakeSettingModuleStore();
                store.SeedFirmwideDefault(new FileUtilitySettings
                {
                    ArchiveDirectories = new List<string> { @"\\server\firmwide\archive" }
                });

                var vm = new FileUtilitySettingsViewModel(
                    store,
                    new FakeFolderDialogService(),
                    new FakeUserPromptService(),
                    new FakeSettingsDashboardDialogService());

                Assert.IsFalse(vm.IsOverridden);
                StringAssert.Contains(@"\\server\firmwide\archive", vm.SummaryText);

                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
                StringAssert.DoesNotContain(@"\\server\firmwide\archive", vm.SummaryText);

                vm.IsOverridden = true;
                vm.Save();
                Assert.IsTrue(store.IsOverridden(FileUtilitySettings.Name));

                vm.IsOverridden = false;
                vm.Save();
                Assert.IsFalse(store.IsOverridden(FileUtilitySettings.Name));
            }
            finally
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = previousSuppress;
            }
        }

        [Test]
        public void FileUtilitySettingsViewModel_ConfigureCommand_CommitsOnlyWhenWizardReturnsTrue()
        {
            var store = new FakeSettingModuleStore();
            store.Save(new FileUtilitySettings
            {
                ArchiveDirectories = new List<string> { @"C:\InitialArchive" }
            });

            var dialogService = new FakeSettingsDashboardDialogService
            {
                NextWizardResult = false,
                OnShowWizard = wizard => wizard.ArchiveDirectories.Add(@"C:\CancelledArchive")
            };

            var vm = new FileUtilitySettingsViewModel(
                store,
                new FakeFolderDialogService(),
                new FakeUserPromptService(),
                dialogService);

            vm.ConfigureCommand.Execute(null);
            Assert.IsFalse(vm.IsDirty);
            StringAssert.DoesNotContain(@"C:\CancelledArchive", vm.SummaryText);

            dialogService.NextWizardResult = true;
            dialogService.OnShowWizard = wizard => wizard.ArchiveDirectories.Add(@"C:\CommittedArchive");

            vm.ConfigureCommand.Execute(null);
            Assert.IsTrue(vm.IsDirty);
            StringAssert.Contains(@"C:\CommittedArchive", vm.SummaryText);
        }

        [Test]
        public void NetworkPathsWizardViewModel_OfflinePathValidation_PromptsAndHonorsUserChoice()
        {
            var settings = new FileUtilitySettings
            {
                ArchiveDirectories = new List<string> { @"\\offline\share\missing" }
            };
            var promptService = new FakeUserPromptService { ConfirmationResult = false };
            var validator = new FakePathValidationService(Task.FromResult(false));
            var closeResults = new List<bool>();

            var vm = new NetworkPathsWizardViewModel(
                settings,
                new FakeFolderDialogService(),
                promptService,
                validator);
            vm.RequestClose += result => closeResults.Add(result);

            vm.OkCommand.Execute(null);

            Assert.AreEqual(1, promptService.ConfirmedPrompts.Count);
            Assert.AreEqual(0, closeResults.Count, "Declining offline-path prompt must keep wizard open.");

            promptService.ConfirmationResult = true;
            vm.OkCommand.Execute(null);

            Assert.AreEqual(2, promptService.ConfirmedPrompts.Count);
            Assert.AreEqual(new[] { true }, closeResults, "Confirming offline-path prompt must close with true.");
        }

        [Test]
        public void NetworkPathsWizardViewModel_CancelReentrancy_AbortsInFlightValidation_AndClosesOnce()
        {
            var settings = new FileUtilitySettings
            {
                ArchiveDirectories = new List<string> { @"\\slow\network\path" }
            };
            var promptService = new FakeUserPromptService { ConfirmationResult = true };
            var tcs = new TaskCompletionSource<bool>();
            var validator = new FakePathValidationService(tcs.Task);
            var closeResults = new List<bool>();

            var vm = new NetworkPathsWizardViewModel(
                settings,
                new FakeFolderDialogService(),
                promptService,
                validator);
            vm.RequestClose += result => closeResults.Add(result);

            vm.OkCommand.Execute(null);
            Assert.IsTrue(vm.IsValidating);
            Assert.IsFalse(vm.OkCommand.CanExecute(null));

            // Cancel twice while validation is in-flight
            vm.CancelCommand.Execute(null);
            vm.CancelCommand.Execute(null);

            Assert.IsFalse(vm.IsValidating);
            Assert.AreEqual(new[] { false }, closeResults, "Re-entrant Cancel must only close once with false.");

            // Complete the in-flight validation after Cancel
            tcs.SetResult(false);

            Assert.AreEqual(0, promptService.ConfirmedPrompts.Count, "Cancelled validation must not prompt.");
            Assert.AreEqual(new[] { false }, closeResults, "Cancelled validation must not close again with true.");
        }

        private sealed class FakeSettingsDashboardDialogService : ISettingsDashboardDialogService
        {
            public bool? NextWizardResult { get; set; }
            public Action<NetworkPathsWizardViewModel>? OnShowWizard { get; set; }

            public bool? ShowNetworkPathsWizard(NetworkPathsWizardViewModel viewModel)
            {
                OnShowWizard?.Invoke(viewModel);
                return NextWizardResult;
            }

            public bool? ShowSyncResolution(SyncResolutionViewModel viewModel) => false;
        }

        private sealed class FakePathValidationService : IPathValidationService
        {
            private readonly Task<bool> _resultTask;

            public FakePathValidationService(Task<bool> resultTask)
            {
                _resultTask = resultTask;
            }

            public Task<bool> AreAllPathsAccessibleAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
            {
                return _resultTask;
            }
        }
    }
}
