using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Synthetic.Features.DetailItemFactory.Settings;
using Synthetic.Features.MaterialManagement.Settings;
using Synthetic.Features.ShadowStudy.Models;
using Synthetic.Features.ShadowStudy.Settings;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Platform.Settings;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.Settings
{
    [TestFixture]
    [UnitTest]
    public class SettingsModuleRegistryTests
    {
        private static readonly string[] ExpectedSyncedModuleKeys =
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

        [OneTimeSetUp]
        public void EnsureEightCoreModulesRegistered()
        {
            SettingsModuleRegistry.Register(WorksetSettings.Name, () => new WorksetSettings().Defaults());
            SettingsModuleRegistry.Register(ViewAutoNumSettings.Name, () => new ViewAutoNumSettings().Defaults());
            SettingsModuleRegistry.Register(MaterialLibrarySettings.Name, () => new MaterialLibrarySettings().Defaults());
            SettingsModuleRegistry.Register(ProjectMaterialSettings.Name, () => new ProjectMaterialSettings().Defaults());
            SettingsModuleRegistry.Register(FileUtilitySettings.Name, () => new FileUtilitySettings().Defaults());
            SettingsModuleRegistry.Register(StandardsSettings.Name, () => new StandardsSettings().Defaults());
            SettingsModuleRegistry.Register(DetailItemFactorySettings.Name, () => new DetailItemFactorySettings().Defaults());
            SettingsModuleRegistry.Register(ShadowStudySettings.Name, () => new ShadowStudySettings().Defaults());
        }

        private static string FindTemplateJsonPath()
        {
            string projectRoot = TestPathHelper.GetProjectRoot();
            string candidate = Path.Combine(
                projectRoot,
                "src",
                "Platform",
                "Settings",
                "Addin",
                "Defaults",
                "SyntheticSettings.template.json");

            Assert.IsTrue(File.Exists(candidate), $"Could not locate {candidate}.");
            return candidate;
        }

        private static Dictionary<string, object> CreateDefaultDocumentSettings()
        {
            return new Dictionary<string, object>
            {
                { WorksetSettings.Name, new WorksetSettings().Defaults() },
                { ViewAutoNumSettings.Name, new ViewAutoNumSettings().Defaults() },
                { MaterialLibrarySettings.Name, new MaterialLibrarySettings().Defaults() },
                { ProjectMaterialSettings.Name, new ProjectMaterialSettings().Defaults() },
                { FileUtilitySettings.Name, new FileUtilitySettings().Defaults() },
                { StandardsSettings.Name, new StandardsSettings().Defaults() },
                { DetailItemFactorySettings.Name, new DetailItemFactorySettings().Defaults() },
                { ShadowStudySettings.Name, new ShadowStudySettings().Defaults() }
            };
        }

        [Test]
        public void SyncedModules_ContainsExpectedEightModules_AndExcludesSyncSettings()
        {
            IReadOnlyList<SettingsModuleDescriptor> modules = SettingsModuleRegistry.SyncedModules;
            Assert.IsNotNull(modules);

            var actualKeys = modules.Select(m => m.ModuleKey).ToList();
            foreach (string expectedKey in ExpectedSyncedModuleKeys)
            {
                Assert.Contains(expectedKey, actualKeys);
            }

            Assert.IsFalse(actualKeys.Contains(SyncSettings.Name));

            foreach (SettingsModuleDescriptor descriptor in modules)
            {
                Assert.IsNotNull(descriptor.SettingsType);
                Assert.IsTrue(typeof(ISettingModule).IsAssignableFrom(descriptor.SettingsType));
                ISettingModule created = descriptor.CreateDefault();
                Assert.IsNotNull(created);
                Assert.IsInstanceOf(descriptor.SettingsType, created);
                Assert.AreEqual(descriptor.ModuleKey, created.ModuleKey);
            }
        }

        [Test]
        public void Register_IsIdempotentByModuleKey()
        {
            int countBefore = SettingsModuleRegistry.SyncedModules.Count;
            SettingsModuleRegistry.Register(WorksetSettings.Name, () => new WorksetSettings().Defaults());
            int countAfter = SettingsModuleRegistry.SyncedModules.Count;

            Assert.AreEqual(countBefore, countAfter);
        }

        [Test]
        public void ConfigDefaults_PopulatesAllEightSyncedModules()
        {
            var config = new Config().Defaults();

            Assert.IsNotNull(config.settings);
            foreach (string key in ExpectedSyncedModuleKeys)
            {
                Assert.IsTrue(config.Contains(key), $"Config.Defaults() missing '{key}'.");
            }
            Assert.IsFalse(config.Contains(SyncSettings.Name));
        }

        [Test]
        public void TemplateJson_CoversAllEightSyncedModules()
        {
            string templatePath = FindTemplateJsonPath();
            Config? templateConfig = Config.ReadFromFile(templatePath);

            Assert.IsNotNull(templateConfig);
            foreach (string key in ExpectedSyncedModuleKeys)
            {
                Assert.IsTrue(templateConfig!.Contains(key), $"SyntheticSettings.template.json is missing '{key}'.");
            }
        }

        [Test]
        public void HasSyncDrift_LegacyFourKeyJsonMatchingDocument_ReturnsFalse()
        {
            Dictionary<string, object> docSettings = CreateDefaultDocumentSettings();
            var legacySubset = new Dictionary<string, object>
            {
                { WorksetSettings.Name, docSettings[WorksetSettings.Name] },
                { ViewAutoNumSettings.Name, docSettings[ViewAutoNumSettings.Name] },
                { MaterialLibrarySettings.Name, docSettings[MaterialLibrarySettings.Name] },
                { ProjectMaterialSettings.Name, docSettings[ProjectMaterialSettings.Name] }
            };

            string legacyJson = JsonConvert.SerializeObject(legacySubset, Formatting.Indented);
            Assert.IsFalse(SettingsModuleRegistry.HasSyncDrift(legacyJson, docSettings));
        }

        [Test]
        public void HasSyncDrift_ModifiedKeyInExternalJson_ReturnsTrue()
        {
            Dictionary<string, object> docSettings = CreateDefaultDocumentSettings();
            var modifiedExternal = new Dictionary<string, object>(docSettings)
            {
                [StandardsSettings.Name] = new StandardsSettings
                {
                    StandardsFilePath = @"C:\Standards\firm-standards.json"
                }
            };

            string externalJson = JsonConvert.SerializeObject(modifiedExternal, Formatting.Indented);
            Assert.IsTrue(SettingsModuleRegistry.HasSyncDrift(externalJson, docSettings));
        }

        [Test]
        public void HasSyncDrift_ExternalJsonWithSyncSettingsOnlyDifference_ReturnsFalse()
        {
            Dictionary<string, object> docSettings = CreateDefaultDocumentSettings();
            var externalDict = new Dictionary<string, object>(docSettings)
            {
                [SyncSettings.Name] = new SyncSettings
                {
                    LinkedFilePath = @"C:\Firm\other-linked.json"
                }
            };

            string externalJson = JsonConvert.SerializeObject(externalDict, Formatting.Indented);
            Assert.IsFalse(SettingsModuleRegistry.HasSyncDrift(externalJson, docSettings));
        }

        [TestCase("")]
        [TestCase("null")]
        [TestCase("{ invalid json")]
        public void HasSyncDrift_NullOrInvalidJson_ReturnsTrue(string externalJson)
        {
            Dictionary<string, object> docSettings = CreateDefaultDocumentSettings();
            Assert.IsTrue(SettingsModuleRegistry.HasSyncDrift(externalJson, docSettings));
        }

        [Test]
        public void HasSyncDrift_LegacyJsonMissingShadowStudy_ReturnsFalse_AndModifiedShadowStudyReturnsTrue()
        {
            Dictionary<string, object> docSettings = CreateDefaultDocumentSettings();
            var legacyWithoutShadowStudy = new Dictionary<string, object>(docSettings);
            legacyWithoutShadowStudy.Remove(ShadowStudySettings.Name);

            string legacyJson = JsonConvert.SerializeObject(legacyWithoutShadowStudy, Formatting.Indented);
            Assert.IsFalse(SettingsModuleRegistry.HasSyncDrift(legacyJson, docSettings));

            var modifiedShadowStudy = new Dictionary<string, object>(docSettings)
            {
                [ShadowStudySettings.Name] = new ShadowStudySettings
                {
                    DefaultTimeIncrementMinutes = 30,
                    DefaultMinSunAltitudeDegrees = 10.0,
                    DefaultMaxCompositeDarknessPercent = 65,
                    DefaultPreserveVisualStyle = true,
                    UserPresets = new List<ShadowStudyPresetModel>
                    {
                        new ShadowStudyPresetModel
                        {
                            Name = "Studio Firm Preset",
                            TimeIncrementMinutes = 15,
                            MinSunAltitudeDegrees = 8.0,
                            MaxCompositeDarknessPercent = 70,
                            PreserveVisualStyle = true,
                            Dates = new List<ShadowStudyPresetDateSpec>
                            {
                                new ShadowStudyPresetDateSpec { AstronomicalEvent = AstronomicalEventKind.SummerSolstice }
                            }
                        }
                    }
                }
            };

            string driftedJson = JsonConvert.SerializeObject(modifiedShadowStudy, Formatting.Indented);
            Assert.IsTrue(SettingsModuleRegistry.HasSyncDrift(driftedJson, docSettings));
        }

        [Test]
        public void SettingsRuntimeOptions_BeginSuppressSyncDriftNotifications_IsReentrantAndRestoresOnDispose()
        {
            int baselineDepth = SettingsRuntimeOptions.SyncDriftSuppressionDepth;
            using (SettingsRuntimeOptions.BeginSuppressSyncDriftNotifications())
            {
                Assert.IsTrue(SettingsRuntimeOptions.SuppressSyncDriftNotifications);
                Assert.AreEqual(baselineDepth + 1, SettingsRuntimeOptions.SyncDriftSuppressionDepth);

                using (SettingsRuntimeOptions.BeginSuppressSyncDriftNotifications())
                {
                    Assert.IsTrue(SettingsRuntimeOptions.SuppressSyncDriftNotifications);
                    Assert.AreEqual(baselineDepth + 2, SettingsRuntimeOptions.SyncDriftSuppressionDepth);
                }

                Assert.IsTrue(SettingsRuntimeOptions.SuppressSyncDriftNotifications);
                Assert.AreEqual(baselineDepth + 1, SettingsRuntimeOptions.SyncDriftSuppressionDepth);
            }

            Assert.AreEqual(baselineDepth, SettingsRuntimeOptions.SyncDriftSuppressionDepth);
        }
    }
}
