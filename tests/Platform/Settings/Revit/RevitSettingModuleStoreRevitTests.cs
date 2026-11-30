using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.DetailItemFactory.Settings;
using Synthetic.Features.MaterialManagement.Settings;
using Synthetic.Features.ShadowStudy.Settings;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Platform.Host;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Settings
{
    [TestFixture]
    [RevitAdapterTest]
    public class RevitSettingModuleStoreRevitTests : RevitTemplateRollbackFixture
    {
        private bool _previousSuppressDiskFallback;

        protected override RevitBaselineDocumentKind BaselineKind => RevitBaselineDocumentKind.ImperialProject;

        protected override void OnTestSetUp()
        {
            HostSettingsRegistrar.EnsureRegistered();
            _previousSuppressDiskFallback = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            SettingsManager.ClearCache();
        }

        protected override void OnTestTearDown()
        {
            SettingsManager.ClearCache();
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = _previousSuppressDiskFallback;
        }

        [Test]
        public void HostSettingsRegistrar_RegistersAllEightSyncedModules_AndClearCacheHandlesNull()
        {
            string[] expectedKeys =
            {
                WorksetSettings.Name,
                ViewAutoNumSettings.Name,
                MaterialLibrarySettings.Name,
                ProjectMaterialSettings.Name,
                FileUtilitySettings.Name,
                StandardsSettings.Name,
                DetailItemFactorySettings.Name,
                ShadowStudySettings.Name
            };

            var actualKeys = SettingsModuleRegistry.SyncedModules.Select(m => m.ModuleKey).ToList();
            CollectionAssert.AreEquivalent(expectedKeys, actualKeys);
            Assert.IsFalse(actualKeys.Contains(SyncSettings.Name));
            Assert.DoesNotThrow(() => SettingsManager.ClearCache());
        }

        [Test]
        public void RevitSettingModuleStore_SaveIsOverriddenGetAndDelete_RoundTripsInDocument()
        {
            WithRolledBackDocument(doc =>
            {
                var store = new RevitSettingModuleStore(doc);

                Assert.IsFalse(store.IsOverridden(StandardsSettings.Name));

                store.Save(new StandardsSettings { StandardsFilePath = @"C:\RevitTest\standards.json" });
                Assert.IsTrue(store.IsOverridden(StandardsSettings.Name));
                Assert.AreEqual(@"C:\RevitTest\standards.json", store.Get<StandardsSettings>().StandardsFilePath);

                store.Delete(StandardsSettings.Name);
                Assert.IsFalse(store.IsOverridden(StandardsSettings.Name));
                Assert.AreEqual(string.Empty, store.Get<StandardsSettings>().StandardsFilePath);
            });
        }

        [Test]
        public void RevitSettingModuleStore_ExportAndImportAll_RoundTripsAcrossDocuments()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"RevitStoreRoundTrip_{Guid.NewGuid():N}.json");
            try
            {
                WithRolledBackDocument(doc =>
                {
                    var store = new RevitSettingModuleStore(doc);
                    store.Save(new StandardsSettings { StandardsFilePath = @"C:\Firm\exported-standards.json" });
                    store.Save(new DetailItemFactorySettings { OutputPath = @"C:\Firm\Details", TargetSubcategory = "Detail Items" });

                    store.ExportAllToFile(tempFile);
                    Assert.IsTrue(File.Exists(tempFile));

                    store.Delete(StandardsSettings.Name);
                    store.Delete(DetailItemFactorySettings.Name);
                    Assert.IsFalse(store.IsOverridden(StandardsSettings.Name));

                    store.ImportAllFromFile(tempFile);
                    Assert.IsTrue(store.IsOverridden(StandardsSettings.Name));
                    Assert.AreEqual(@"C:\Firm\exported-standards.json", store.Get<StandardsSettings>().StandardsFilePath);
                    Assert.AreEqual(@"C:\Firm\Details", store.Get<DetailItemFactorySettings>().OutputPath);
                });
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
