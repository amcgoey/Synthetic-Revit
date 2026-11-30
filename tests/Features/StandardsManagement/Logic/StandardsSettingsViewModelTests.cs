using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class StandardsSettingsViewModelTests
    {
        private bool _previousSuppressDiskFallback;

        [SetUp]
        public void SetUp()
        {
            _previousSuppressDiskFallback = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
        }

        [TearDown]
        public void TearDown()
        {
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = _previousSuppressDiskFallback;
        }

        [Test]
        public void Constructor_LoadsFromStoreWithoutMarkingDirty_AndRespectsOverriddenState()
        {
            var store = new FakeSettingModuleStore();
            store.Save(new StandardsSettings { StandardsFilePath = @"C:\Studio\standards.json" });

            var vm = new StandardsSettingsViewModel(store);

            Assert.AreEqual("Standards", vm.ModuleName);
            Assert.AreEqual(StandardsSettings.Name, vm.ModuleKey);
            Assert.IsNull(vm.ConfigureCommand);
            Assert.IsTrue(vm.IsOverridden);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.IsValid);
            Assert.AreEqual(@"C:\Studio\standards.json", vm.StandardsFilePath);
        }

        [Test]
        public void OverrideToggleAndValidation_TrackIsDirtyIsValidAndPropertyChanged()
        {
            var store = new FakeSettingModuleStore();
            var changedProperties = new List<string>();
            var vm = new StandardsSettingsViewModel(store);
            vm.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName))
                {
                    changedProperties.Add(e.PropertyName!);
                }
            };

            Assert.IsFalse(vm.IsOverridden);
            Assert.IsTrue(vm.IsValid);

            vm.IsOverridden = true;
            Assert.IsTrue(vm.IsDirty);
            Assert.IsFalse(vm.IsValid);
            CollectionAssert.Contains(changedProperties, nameof(StandardsSettingsViewModel.IsOverridden));
            CollectionAssert.Contains(changedProperties, nameof(StandardsSettingsViewModel.IsValid));
            CollectionAssert.Contains(changedProperties, nameof(StandardsSettingsViewModel.SummaryText));

            vm.StandardsFilePath = @"C:\Studio\invalid.txt";
            Assert.IsFalse(vm.IsValid);

            vm.StandardsFilePath = @"C:\Studio\valid.json";
            Assert.IsTrue(vm.IsValid);

            vm.IsOverridden = false;
            Assert.IsTrue(vm.IsValid);
        }

        [Test]
        public void SaveAndReload_PersistsOrDeletesOverride_AndDiscardsUnsavedEdits()
        {
            var store = new FakeSettingModuleStore();
            store.Save(new StandardsSettings { StandardsFilePath = @"C:\Initial\standards.json" });

            var vm = new StandardsSettingsViewModel(store);
            vm.StandardsFilePath = @"C:\Unsaved\edit.json";
            Assert.IsTrue(vm.IsDirty);
            Assert.AreEqual(@"C:\Initial\standards.json", store.Get<StandardsSettings>().StandardsFilePath);

            vm.Reload();
            Assert.IsFalse(vm.IsDirty);
            Assert.AreEqual(@"C:\Initial\standards.json", vm.StandardsFilePath);

            vm.StandardsFilePath = @"C:\Saved\standards.json";
            vm.Save();
            Assert.IsTrue(store.IsOverridden(StandardsSettings.Name));
            Assert.AreEqual(@"C:\Saved\standards.json", store.Get<StandardsSettings>().StandardsFilePath);

            vm.StandardsFilePath = @"C:\Later\unsaved.json";
            Assert.AreEqual(@"C:\Saved\standards.json", store.Get<StandardsSettings>().StandardsFilePath);

            vm.IsOverridden = false;
            vm.Save();
            Assert.IsFalse(store.IsOverridden(StandardsSettings.Name));

            vm.Reload();
            Assert.IsFalse(vm.IsOverridden);
            Assert.IsFalse(vm.IsDirty);
            Assert.AreEqual(string.Empty, vm.StandardsFilePath);
        }

        [Test]
        public void BrowseCommand_RespectsIsOverridden_AndAppliesSelectedJsonFile()
        {
            var store = new FakeSettingModuleStore();
            var fileDialog = new SpyFileDialogService { NextOpenPath = @"C:\Picked\standards.json" };
            var vm = new StandardsSettingsViewModel(store, fileDialog);

            Assert.IsFalse(vm.BrowseCommand.CanExecute(null));
            vm.BrowseCommand.Execute(null);
            Assert.AreEqual(0, fileDialog.OpenCalls);

            vm.IsOverridden = true;
            Assert.IsTrue(vm.BrowseCommand.CanExecute(null));
            vm.BrowseCommand.Execute(null);
            Assert.AreEqual(1, fileDialog.OpenCalls);
            Assert.AreEqual(@"C:\Picked\standards.json", vm.StandardsFilePath);
            Assert.IsTrue(vm.IsDirty);

            fileDialog.NextOpenPath = null;
            vm.BrowseCommand.Execute(null);
            Assert.AreEqual(@"C:\Picked\standards.json", vm.StandardsFilePath);
        }

        [Test]
        public void SummaryText_FormatsFirmwideAndOverriddenPaths_AndHonorsSuppressFirmwideDiskFallback()
        {
            var store = new FakeSettingModuleStore();
            store.SeedFirmwideDefault(new StandardsSettings { StandardsFilePath = @"C:\Firmwide\standards.json" });

            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            var suppressedVm = new StandardsSettingsViewModel(store);
            StringAssert.Contains("Using Firmwide Defaults:", suppressedVm.SummaryText);
            StringAssert.Contains("(No standards file path configured)", suppressedVm.SummaryText);
            StringAssert.DoesNotContain(@"C:\Firmwide\standards.json", suppressedVm.SummaryText);

            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
            var unsuppressedVm = new StandardsSettingsViewModel(store);
            StringAssert.Contains("Using Firmwide Defaults:", unsuppressedVm.SummaryText);
            StringAssert.Contains(@"C:\Firmwide\standards.json", unsuppressedVm.SummaryText);

            unsuppressedVm.IsOverridden = true;
            unsuppressedVm.StandardsFilePath = @"C:\Project\standards.json";
            StringAssert.Contains("Overridden for Project:", unsuppressedVm.SummaryText);
            StringAssert.Contains(@"C:\Project\standards.json", unsuppressedVm.SummaryText);
        }

        private sealed class SpyFileDialogService : IFileDialogService
        {
            public string? NextOpenPath { get; set; }
            public int OpenCalls { get; private set; }

            public string? OpenFileDialog(string filter, string title, string defaultFileName)
            {
                OpenCalls++;
                return NextOpenPath;
            }

            public string? SaveFileDialog(string filter, string title, string defaultFileName) => null;
        }
    }
}
