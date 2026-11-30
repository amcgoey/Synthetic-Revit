using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.ViewModels;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class WorksetSettingsViewModelTests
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
            store.Save(new WorksetSettings("StudioWorksets.xlsx", @"C:\Studio", "Architecture"));

            var vm = new WorksetSettingsViewModel(store);

            Assert.AreEqual("Worksets", vm.ModuleName);
            Assert.AreEqual(WorksetSettings.Name, vm.ModuleKey);
            Assert.IsTrue(vm.IsOverridden);
            Assert.IsFalse(vm.IsDirty);
            StringAssert.Contains("StudioWorksets.xlsx", vm.SummaryText);
            StringAssert.Contains("Architecture", vm.SummaryText);
        }

        [Test]
        public void OverrideToggleAndValidation_TrackIsDirtyIsValidAndPropertyChanged()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SyntheticWorksetVm_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string validFile = "ValidWorksets.xlsx";
            File.WriteAllText(Path.Combine(tempDir, validFile), "stub");

            try
            {
                var store = new FakeSettingModuleStore();
                store.Save(new WorksetSettings(validFile, tempDir, "Core"));

                var changedProperties = new List<string>();
                var vm = new WorksetSettingsViewModel(store);
                vm.PropertyChanged += (_, e) =>
                {
                    if (!string.IsNullOrEmpty(e.PropertyName))
                    {
                        changedProperties.Add(e.PropertyName!);
                    }
                };

                Assert.IsTrue(vm.IsOverridden);
                Assert.IsTrue(vm.IsValid);

                vm.IsOverridden = false;
                Assert.IsTrue(vm.IsDirty);
                Assert.IsTrue(vm.IsValid);
                CollectionAssert.Contains(changedProperties, nameof(WorksetSettingsViewModel.IsOverridden));
                CollectionAssert.Contains(changedProperties, nameof(WorksetSettingsViewModel.IsValid));
                CollectionAssert.Contains(changedProperties, nameof(WorksetSettingsViewModel.SummaryText));

                // Missing file fails IsValid when overridden
                store.Save(new WorksetSettings("MissingWorksets.xlsx", tempDir, "Core"));
                vm.Reload();
                Assert.IsTrue(vm.IsOverridden);
                Assert.IsFalse(vm.IsValid);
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
        public void ConfigureCommand_RespectsIsOverridden_PassesClonedDraft_AndCommitsOrCancels()
        {
            var store = new FakeSettingModuleStore();
            store.Save(new WorksetSettings("Initial.xlsx", @"C:\Initial", "InitialGroup"));

            int wizardCalls = 0;
            WorksetSettings? wizardReturn = null;
            var vm = new WorksetSettingsViewModel(store, draft =>
            {
                wizardCalls++;
                // Mutate draft to verify clone isolation on cancel
                draft.WorksetFile = "MutatedDraft.xlsx";
                return wizardReturn;
            });

            // Disabled when not overridden
            vm.IsOverridden = false;
            Assert.IsFalse(vm.ConfigureCommand.CanExecute(null));
            vm.ConfigureCommand.Execute(null);
            Assert.AreEqual(0, wizardCalls);

            // Cancel (returns null) preserves existing values and dirty state
            vm.IsOverridden = true;
            vm.Reload();
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.ConfigureCommand.CanExecute(null));

            wizardReturn = null;
            vm.ConfigureCommand.Execute(null);
            Assert.AreEqual(1, wizardCalls);
            Assert.IsFalse(vm.IsDirty);
            StringAssert.Contains("Initial.xlsx", vm.SummaryText);
            StringAssert.DoesNotContain("MutatedDraft.xlsx", vm.SummaryText);

            // Commit updates settings and marks dirty
            wizardReturn = new WorksetSettings("Committed.xlsx", @"C:\Committed", "MEP");
            vm.ConfigureCommand.Execute(null);
            Assert.AreEqual(2, wizardCalls);
            Assert.IsTrue(vm.IsDirty);
            StringAssert.Contains("Committed.xlsx", vm.SummaryText);
            StringAssert.Contains("MEP", vm.SummaryText);
        }

        [Test]
        public void SaveAndReload_PersistsOrDeletesOverride_AndDiscardsUnsavedEdits()
        {
            var store = new FakeSettingModuleStore();
            store.Save(new WorksetSettings("Initial.xlsx", @"C:\Initial", "InitialGroup"));

            var vm = new WorksetSettingsViewModel(
                store,
                _ => new WorksetSettings("Edited.xlsx", @"C:\Edited", "EditedGroup"));

            vm.ConfigureCommand.Execute(null);
            Assert.IsTrue(vm.IsDirty);
            Assert.AreEqual("Initial.xlsx", store.Get<WorksetSettings>().WorksetFile);

            vm.Reload();
            Assert.IsFalse(vm.IsDirty);
            StringAssert.Contains("Initial.xlsx", vm.SummaryText);

            vm.ConfigureCommand.Execute(null);
            vm.Save();
            Assert.IsTrue(store.IsOverridden(WorksetSettings.Name));
            Assert.AreEqual("Edited.xlsx", store.Get<WorksetSettings>().WorksetFile);
            Assert.AreEqual("EditedGroup", store.Get<WorksetSettings>().WorksetGroup);

            vm.IsOverridden = false;
            vm.Save();
            Assert.IsFalse(store.IsOverridden(WorksetSettings.Name));

            vm.Reload();
            Assert.IsFalse(vm.IsOverridden);
            Assert.IsFalse(vm.IsDirty);
        }

        [Test]
        public void SummaryText_FormatsFirmwideAndOverriddenSummaries_AndHonorsSuppressFirmwideDiskFallback()
        {
            var store = new FakeSettingModuleStore();
            store.SeedFirmwideDefault(new WorksetSettings("FirmwideWorksets.xlsx", @"C:\Firmwide", "FirmwideGroup"));

            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            var suppressedVm = new WorksetSettingsViewModel(store);
            StringAssert.Contains("Using Firmwide Defaults:", suppressedVm.SummaryText);
            StringAssert.Contains("SyntheticWorksets.xlsx", suppressedVm.SummaryText);
            StringAssert.DoesNotContain("FirmwideWorksets.xlsx", suppressedVm.SummaryText);

            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
            var unsuppressedVm = new WorksetSettingsViewModel(store);
            StringAssert.Contains("Using Firmwide Defaults:", unsuppressedVm.SummaryText);
            StringAssert.Contains("FirmwideWorksets.xlsx", unsuppressedVm.SummaryText);
            StringAssert.Contains("FirmwideGroup", unsuppressedVm.SummaryText);

            store.Save(new WorksetSettings("ProjectWorksets.xlsx", @"C:\Project", "ProjectGroup"));
            unsuppressedVm.Reload();
            StringAssert.Contains("Overridden for Project:", unsuppressedVm.SummaryText);
            StringAssert.Contains("ProjectWorksets.xlsx", unsuppressedVm.SummaryText);
            StringAssert.Contains(@"C:\Project\ProjectWorksets.xlsx", unsuppressedVm.SummaryText);
        }
    }
}
