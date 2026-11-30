using System;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.MaterialManagement.Settings;
using Synthetic.Features.MaterialManagement.ViewModels;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.MaterialManagement
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class MaterialLibraryViewModelTests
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
        public void Constructor_WhenNotOverridden_LoadsFirmwideDefault_AndHonorsSuppressDiskFallback()
        {
            var store = new FakeSettingModuleStore();
            store.SeedFirmwideDefault(new MaterialLibrarySettings
            {
                LibraryFolderPath = @"\\studio\Materials"
            });

            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
            var vmWithDiskFallback = new MaterialLibraryViewModel(store);

            Assert.AreEqual("Material Library", vmWithDiskFallback.ModuleName);
            Assert.IsFalse(vmWithDiskFallback.IsOverridden);
            Assert.IsFalse(vmWithDiskFallback.IsDirty);
            Assert.IsTrue(vmWithDiskFallback.IsValid);
            Assert.IsFalse(vmWithDiskFallback.ConfigureCommand.CanExecute(null));
            Assert.AreEqual(
                "Using Firmwide Defaults:\nLibrary Directory: \\\\studio\\Materials",
                vmWithDiskFallback.SummaryText);

            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            var vmSuppressed = new MaterialLibraryViewModel(store);

            Assert.AreEqual(
                "Using Firmwide Defaults:\nLibrary Directory: C:\\Materials\\",
                vmSuppressed.SummaryText);
        }

        [Test]
        public void OverrideAndConfigure_UpdatesPathValidityDirtyStateAndSummary()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "Synthetic_MatLibVmTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new FakeSettingModuleStore();
                var folderDialog = new FakeFolderDialogService
                {
                    NextResult = tempDir
                };
                var vm = new MaterialLibraryViewModel(store, folderDialog);

                vm.IsOverridden = true;

                Assert.IsTrue(vm.IsDirty);
                Assert.IsTrue(vm.ConfigureCommand.CanExecute(null));

                vm.IsDirty = false;
                vm.ConfigureCommand.Execute(null);

                Assert.IsTrue(vm.IsDirty);
                Assert.IsTrue(vm.IsValid);
                Assert.AreEqual(1, folderDialog.Calls.Count);
                Assert.AreEqual($"Overridden for Project:\nLibrary Directory: {tempDir}", vm.SummaryText);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Test]
        public void SaveAndReload_PersistsDeletesAndDiscardsUnsavedEdits()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "Synthetic_MatLibVmSaveTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new FakeSettingModuleStore();
                var folderDialog = new FakeFolderDialogService { NextResult = tempDir };
                var vm = new MaterialLibraryViewModel(store, folderDialog);

                vm.IsOverridden = true;
                vm.ConfigureCommand.Execute(null);
                vm.Save();

                Assert.IsTrue(store.IsOverridden(MaterialLibrarySettings.Name));
                Assert.AreEqual(tempDir, store.Get<MaterialLibrarySettings>().LibraryFolderPath);

                // Make unsaved edit and Reload -> discards edit
                folderDialog.NextResult = @"C:\NonExistent\Path";
                vm.ConfigureCommand.Execute(null);
                Assert.IsTrue(vm.IsDirty);
                Assert.IsFalse(vm.IsValid);

                vm.Reload();
                Assert.IsFalse(vm.IsDirty);
                Assert.IsTrue(vm.IsOverridden);
                Assert.IsTrue(vm.IsValid);
                Assert.AreEqual($"Overridden for Project:\nLibrary Directory: {tempDir}", vm.SummaryText);

                // Toggle off and Save -> deletes override
                vm.IsOverridden = false;
                vm.Save();
                Assert.IsFalse(store.IsOverridden(MaterialLibrarySettings.Name));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }
    }
}
