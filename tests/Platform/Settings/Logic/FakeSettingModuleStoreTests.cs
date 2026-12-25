using System;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.DetailItemFactory.Settings;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Settings
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class FakeSettingModuleStoreTests
    {
        [OneTimeSetUp]
        public void EnsureRegistered()
        {
            SettingsModuleRegistry.Register(StandardsSettings.Name, () => new StandardsSettings().Defaults());
            SettingsModuleRegistry.Register(DetailItemFactorySettings.Name, () => new DetailItemFactorySettings().Defaults());
        }

        [Test]
        public void SaveIsOverriddenAndDelete_TracksOverrideLifecycleAndClonesReads()
        {
            bool previous = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            try
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;

                var store = new FakeSettingModuleStore();
                Assert.IsFalse(store.IsOverridden(StandardsSettings.Name));

                var saved = new StandardsSettings { StandardsFilePath = @"C:\Firm\standards.json" };
                store.Save(saved);
                saved.StandardsFilePath = @"C:\Mutated\later.json";

                Assert.IsTrue(store.IsOverridden(StandardsSettings.Name));
                StandardsSettings loaded = store.Get<StandardsSettings>();
                Assert.AreEqual(@"C:\Firm\standards.json", loaded.StandardsFilePath);

                store.Delete(StandardsSettings.Name);
                Assert.IsFalse(store.IsOverridden(StandardsSettings.Name));
                Assert.AreEqual(string.Empty, store.Get<StandardsSettings>().StandardsFilePath);
            }
            finally
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = previous;
            }
        }

        [Test]
        public void GetFirmwideDefault_HonorsSuppressFirmwideDiskFallback()
        {
            bool previous = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            try
            {
                var store = new FakeSettingModuleStore();
                store.SeedFirmwideDefault(new StandardsSettings { StandardsFilePath = @"C:\Firm\firmwide.json" });

                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
                Assert.AreEqual(@"C:\Firm\firmwide.json", store.GetFirmwideDefault<StandardsSettings>().StandardsFilePath);

                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
                Assert.AreEqual(string.Empty, store.GetFirmwideDefault<StandardsSettings>().StandardsFilePath);
            }
            finally
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = previous;
            }
        }

        [Test]
        public void ExportAllToFileAndImportAllFromFile_RoundTripsOverrides()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "FakeStoreRoundTrip_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var source = new FakeSettingModuleStore();
                source.Save(new StandardsSettings { StandardsFilePath = @"C:\Exported\standards.json" });
                source.Save(new DetailItemFactorySettings { OutputPath = @"C:\Exported\Details", TargetSubcategory = "Detail Items" });
                source.ExportAllToFile(tempFile);

                var target = new FakeSettingModuleStore();
                target.ImportAllFromFile(tempFile);

                Assert.IsTrue(target.IsOverridden(StandardsSettings.Name));
                Assert.AreEqual(@"C:\Exported\standards.json", target.Get<StandardsSettings>().StandardsFilePath);
                Assert.AreEqual(@"C:\Exported\Details", target.Get<DetailItemFactorySettings>().OutputPath);
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        }
    }
}
