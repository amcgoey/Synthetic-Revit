using System;
using NUnit.Framework;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.ViewManagement
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class ViewAutoNumSettingsViewModelTests
    {
        [Test]
        public void Constructor_WhenNotOverridden_LoadsFirmwideDefaultsAndDisablesConfigure()
        {
            var store = new FakeSettingModuleStore();
            store.SeedFirmwideDefault(new ViewAutoNumSettings("FirmFam", "FirmType", "FirmX", "FirmY"));

            bool prevSuppress = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
            try
            {
                var vm = new ViewAutoNumSettingsViewModel(store);

                Assert.AreEqual("View Auto-Numbering", vm.ModuleName);
                Assert.AreEqual(ViewAutoNumSettings.Name, vm.ModuleKey);
                Assert.IsFalse(vm.IsOverridden);
                Assert.IsFalse(vm.IsDirty);
                Assert.IsTrue(vm.IsValid);
                Assert.IsFalse(vm.ConfigureCommand.CanExecute(null));
                Assert.AreEqual(
                    "Using Firmwide Defaults:\nFamily: FirmFam\nType: FirmType\nGrid X Param: FirmX\nGrid Y Param: FirmY",
                    vm.SummaryText);
            }
            finally
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = prevSuppress;
            }
        }

        [Test]
        public void SummaryText_WhenNotOverridden_HonorsSuppressFirmwideDiskFallback()
        {
            var store = new FakeSettingModuleStore();
            store.SeedFirmwideDefault(new ViewAutoNumSettings("SeededFam", "SeededType", "SeededX", "SeededY"));

            bool prevSuppress = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            try
            {
                var vm = new ViewAutoNumSettingsViewModel(store);

                Assert.AreEqual(
                    "Using Firmwide Defaults:\nFamily: Titleblock Grid Location Marker\nType: Location Marker INC Titleblock - CD\nGrid X Param: Grid Size X Direction\nGrid Y Param: Grid Size Y Direction",
                    vm.SummaryText);
            }
            finally
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = prevSuppress;
            }
        }

        [Test]
        public void IsOverridden_Toggle_MarksDirtyAndUpdatesConfigureCanExecuteAndSummary()
        {
            var store = new FakeSettingModuleStore();
            var vm = new ViewAutoNumSettingsViewModel(store);

            vm.IsOverridden = true;

            Assert.IsTrue(vm.IsDirty);
            Assert.IsTrue(vm.ConfigureCommand.CanExecute(null));
            StringAssert.StartsWith("Overridden for Project:\n", vm.SummaryText);
        }

        [Test]
        public void ConfigureCommand_WhenWizardConfirms_UpdatesSettingsAndMarksDirty()
        {
            var store = new FakeSettingModuleStore();
            store.Save(new ViewAutoNumSettings("OldFam", "OldType", "OldX", "OldY"));

            ViewAutoNumSettings? capturedDraft = null;
            var vm = new ViewAutoNumSettingsViewModel(
                store,
                draft =>
                {
                    capturedDraft = draft;
                    return new ViewAutoNumSettings("NewFam", "NewType", "NewX", "NewY");
                });

            Assert.IsTrue(vm.IsOverridden);
            Assert.IsFalse(vm.IsDirty);

            vm.ConfigureCommand.Execute(null);

            Assert.IsNotNull(capturedDraft);
            Assert.AreEqual("OldFam", capturedDraft!.ViewAutoNumFamily);
            Assert.IsTrue(vm.IsDirty);
            Assert.AreEqual(
                "Overridden for Project:\nFamily: NewFam\nType: NewType\nGrid X Param: NewX\nGrid Y Param: NewY",
                vm.SummaryText);
        }

        [Test]
        public void ConfigureCommand_WhenWizardCancelled_LeavesSettingsAndDirtyUnchanged()
        {
            var store = new FakeSettingModuleStore();
            store.Save(new ViewAutoNumSettings("OldFam", "OldType", "OldX", "OldY"));

            var vm = new ViewAutoNumSettingsViewModel(store, _ => null);

            vm.ConfigureCommand.Execute(null);

            Assert.IsFalse(vm.IsDirty);
            Assert.AreEqual(
                "Overridden for Project:\nFamily: OldFam\nType: OldType\nGrid X Param: OldX\nGrid Y Param: OldY",
                vm.SummaryText);
        }

        [Test]
        public void Save_And_Reload_PersistOrDeleteOverrideAndResetDirty()
        {
            var store = new FakeSettingModuleStore();
            var vm = new ViewAutoNumSettingsViewModel(
                store,
                _ => new ViewAutoNumSettings("SavedFam", "SavedType", "SavedX", "SavedY"));

            vm.IsOverridden = true;
            vm.ConfigureCommand.Execute(null);
            vm.Save();

            Assert.IsTrue(store.IsOverridden(ViewAutoNumSettings.Name));
            var persisted = store.Get<ViewAutoNumSettings>();
            Assert.AreEqual("SavedFam", persisted.ViewAutoNumFamily);

            // Mutate via another wizard run without saving, then Reload
            vm = new ViewAutoNumSettingsViewModel(
                store,
                _ => new ViewAutoNumSettings("UnsavedFam", "UnsavedType", "UnsavedX", "UnsavedY"));
            vm.ConfigureCommand.Execute(null);
            Assert.IsTrue(vm.IsDirty);

            vm.Reload();
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.IsOverridden);
            Assert.AreEqual(
                "Overridden for Project:\nFamily: SavedFam\nType: SavedType\nGrid X Param: SavedX\nGrid Y Param: SavedY",
                vm.SummaryText);

            // Disable override and Save -> deletes from store
            vm.IsOverridden = false;
            vm.Save();
            Assert.IsFalse(store.IsOverridden(ViewAutoNumSettings.Name));
        }

        [Test]
        public void IsValid_RespectsInjectedValidatorAndReturnsTrueWhenNotOverridden()
        {
            var store = new FakeSettingModuleStore();
            store.Save(new ViewAutoNumSettings("Fam", "Type", "X", "Y"));

            var vm = new ViewAutoNumSettingsViewModel(
                store,
                validateSettings: s => s.ViewAutoNumFamily == "ValidFam");

            Assert.IsFalse(vm.IsValid);

            vm.IsOverridden = false;
            Assert.IsTrue(vm.IsValid);
        }
    }
}
