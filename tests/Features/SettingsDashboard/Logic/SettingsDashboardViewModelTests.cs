using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using NUnit.Framework;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.SettingsDashboard
{
    [TestFixture]
    [UnitTest]
    public class SettingsDashboardViewModelTests
    {
        [Test]
        public void SaveCommand_SavesOnlyDirtyValidModules_ClearsDirtyFlags_AndRequestsCloseTrue()
        {
            var cleanTab = new StubSettingModuleViewModel("CleanTab", isDirty: false, isValid: true);
            var dirtyTab = new StubSettingModuleViewModel("DirtyTab", isDirty: true, isValid: true);
            bool docValid = true;
            var promptService = new FakeUserPromptService();
            var closeResults = new List<bool>();

            var vm = new SettingsDashboardViewModel(
                new ISettingModuleViewModel[] { cleanTab, dirtyTab },
                () => docValid,
                promptService);
            vm.RequestClose += result => closeResults.Add(result);

            Assert.IsTrue(vm.SaveCommand.CanExecute(null));

            // Invalid document blocks Save
            docValid = false;
            Assert.IsFalse(vm.SaveCommand.CanExecute(null));

            // Invalid dirty tab blocks Save
            docValid = true;
            dirtyTab.IsValid = false;
            Assert.IsFalse(vm.SaveCommand.CanExecute(null));

            // Valid dirty tab enables Save
            dirtyTab.IsValid = true;
            Assert.IsTrue(vm.SaveCommand.CanExecute(null));

            vm.SaveCommand.Execute(null);

            Assert.AreEqual(0, cleanTab.SaveCount);
            Assert.AreEqual(1, dirtyTab.SaveCount);
            Assert.IsFalse(dirtyTab.IsDirty);
            Assert.AreEqual(new[] { true }, closeResults);
            Assert.AreEqual(0, promptService.ShownMessages.Count);
        }

        [Test]
        public void SyncSettings_OnImport_ReloadsAllDashboardTabs_AndClearsDirtyFlags()
        {
            string tempJsonPath = Path.Combine(Path.GetTempPath(), $"SyntheticImport_{Guid.NewGuid():N}.json");
            try
            {
                var store = new FakeSettingModuleStore();
                store.ExportAllToFile(tempJsonPath);

                var fileDialog = new FakeFileDialogService { PresetPath = tempJsonPath };
                var promptService = new FakeUserPromptService();

                var syncVm = new SyncSettingsViewModel(store, fileDialog, promptService);
                var otherTab = new StubSettingModuleViewModel("OtherTab", isDirty: true, isValid: true);
                syncVm.IsDirty = true;

                var dashboardVm = new SettingsDashboardViewModel(
                    new ISettingModuleViewModel[] { otherTab, syncVm },
                    () => true,
                    promptService);

                syncVm.ImportCommand.Execute(null);

                Assert.AreEqual(1, otherTab.ReloadCount, "Import should reload all dashboard tabs.");
                Assert.IsFalse(otherTab.IsDirty, "Import should clear IsDirty on all dashboard tabs.");
                Assert.IsFalse(syncVm.IsDirty, "Import should clear IsDirty on SyncSettingsViewModel.");
                Assert.AreEqual(1, promptService.ShownMessages.Count);
            }
            finally
            {
                if (File.Exists(tempJsonPath))
                {
                    File.Delete(tempJsonPath);
                }
            }
        }

        [Test]
        public void CancelCommand_DoesNotSaveDirtyModules_AndIsIdempotentOnReentry()
        {
            var dirtyTab = new StubSettingModuleViewModel("DirtyTab", isDirty: true, isValid: true);
            var closeResults = new List<bool>();

            var vm = new SettingsDashboardViewModel(
                new ISettingModuleViewModel[] { dirtyTab },
                () => true,
                new FakeUserPromptService());
            vm.RequestClose += result => closeResults.Add(result);

            vm.CancelCommand.Execute(null);
            vm.CancelCommand.Execute(null);

            Assert.AreEqual(0, dirtyTab.SaveCount);
            Assert.IsTrue(dirtyTab.IsDirty);
            Assert.AreEqual(new[] { false }, closeResults, "Re-entrant CancelCommand should only request close once.");
        }

        private sealed class StubSettingModuleViewModel : ViewModelBase, ISettingModuleViewModel
        {
            private bool _isOverridden;
            private bool _isValid;
            private bool _isDirty;

            public StubSettingModuleViewModel(string moduleName, bool isDirty, bool isValid)
            {
                ModuleName = moduleName;
                _isDirty = isDirty;
                _isValid = isValid;
            }

            public string ModuleName { get; }

            public bool IsOverridden
            {
                get => _isOverridden;
                set => SetProperty(ref _isOverridden, value);
            }

            public bool IsValid
            {
                get => _isValid;
                set => SetProperty(ref _isValid, value);
            }

            public string SummaryText => ModuleName;

            public ICommand? ConfigureCommand => null;

            public bool IsDirty
            {
                get => _isDirty;
                set => SetProperty(ref _isDirty, value);
            }

            public int SaveCount { get; private set; }
            public int ReloadCount { get; private set; }

            public void Save()
            {
                SaveCount++;
            }

            public void Reload()
            {
                ReloadCount++;
            }
        }
    }
}
