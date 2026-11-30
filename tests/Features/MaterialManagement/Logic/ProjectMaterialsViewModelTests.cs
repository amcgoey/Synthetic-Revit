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
    public class ProjectMaterialsViewModelTests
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
        public void Constructor_WhenNotOverridden_FormatsSummaryAndHonorsSuppressDiskFallback()
        {
            var store = new FakeSettingModuleStore();
            store.SeedFirmwideDefault(new ProjectMaterialSettings
            {
                DefaultRelativePath = @".\StudioMaterials\"
            });

            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
            var vmWithFallback = new ProjectMaterialsViewModel(
                store,
                s => $@"C:\Projects\{s.DefaultRelativePath.TrimStart('.', '\\')}");

            Assert.AreEqual("Project Materials", vmWithFallback.ModuleName);
            Assert.IsFalse(vmWithFallback.IsOverridden);
            Assert.IsFalse(vmWithFallback.IsDirty);
            Assert.IsTrue(vmWithFallback.IsValid);
            Assert.IsFalse(vmWithFallback.ConfigureCommand.CanExecute(null));
            Assert.AreEqual(
                "Using Firmwide Defaults:\nDefault Relative Path: .\\StudioMaterials\\\nResolved Path: C:\\Projects\\StudioMaterials\\",
                vmWithFallback.SummaryText);

            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            var vmSuppressed = new ProjectMaterialsViewModel(
                store,
                _ => null);

            Assert.AreEqual(
                "Using Firmwide Defaults:\nDefault Relative Path: .\\Materials\\\nResolved Path: Unresolved (Document is unsaved)",
                vmSuppressed.SummaryText);
        }

        [Test]
        public void DocumentAndCloudGuards_ControlValidityAndSummaryText()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "Synthetic_ProjMatCloudTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new FakeSettingModuleStore();
                bool isDocValid = false;
                bool isCloud = true;
                var folderDialog = new FakeFolderDialogService { NextResult = tempDir };

                var vm = new ProjectMaterialsViewModel(
                    store,
                    s => string.IsNullOrEmpty(s.OverrideFolderPath) ? null : s.OverrideFolderPath,
                    () => isDocValid,
                    () => isCloud,
                    folderDialog);

                Assert.IsFalse(vm.IsValid);
                Assert.AreEqual("Unresolved (Document is closed)", vm.SummaryText);

                isDocValid = true;
                Assert.IsFalse(vm.IsValid);
                StringAssert.Contains("Cloud model detected", vm.SummaryText);

                vm.IsOverridden = true;
                Assert.IsFalse(vm.IsValid);

                vm.ConfigureCommand.Execute(null);
                Assert.IsTrue(vm.IsValid);
                StringAssert.Contains(tempDir, vm.SummaryText);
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
            string tempDir = Path.Combine(Path.GetTempPath(), "Synthetic_ProjMatSaveTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new FakeSettingModuleStore();
                var folderDialog = new FakeFolderDialogService { NextResult = tempDir };
                var vm = new ProjectMaterialsViewModel(
                    store,
                    s => string.IsNullOrEmpty(s.OverrideFolderPath) ? @"C:\Project\Materials" : s.OverrideFolderPath,
                    folderDialogService: folderDialog);

                vm.IsOverridden = true;
                vm.ConfigureCommand.Execute(null);
                vm.Save();

                Assert.IsTrue(store.IsOverridden(ProjectMaterialSettings.Name));
                Assert.AreEqual(tempDir, store.Get<ProjectMaterialSettings>().OverrideFolderPath);

                folderDialog.NextResult = @"C:\NonExistent\Materials";
                vm.ConfigureCommand.Execute(null);
                Assert.IsTrue(vm.IsDirty);
                Assert.IsFalse(vm.IsValid);

                vm.Reload();
                Assert.IsFalse(vm.IsDirty);
                Assert.IsTrue(vm.IsOverridden);
                Assert.IsTrue(vm.IsValid);
                StringAssert.Contains(tempDir, vm.SummaryText);

                vm.IsOverridden = false;
                vm.Save();
                Assert.IsFalse(store.IsOverridden(ProjectMaterialSettings.Name));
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
