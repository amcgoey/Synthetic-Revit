using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.DB;
using Newtonsoft.Json;
using NUnit.Framework;
using Synthetic.Features.DetailItemFactory.Settings;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Settings
{
    [TestFixture]
    [RevitAdapterTest]
    public class SettingsManagerHardeningRevitTests : RevitTemplateRollbackFixture
    {
        private bool _previousSuppressDiskFallback;

        protected override void OnTestSetUp()
        {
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
        public void Get_ReturnsClonedCopy_SoMutatingReturnedInstanceDoesNotPoisonCache()
        {
            WithRolledBackDocument(doc =>
            {
                SettingsManager.Save(doc, new DetailItemFactorySettings
                {
                    OutputPath = @"C:\Original\Output",
                    TargetSubcategory = "Detail Items"
                });

                DetailItemFactorySettings firstRead = SettingsManager.Get<DetailItemFactorySettings>(doc);
                firstRead.OutputPath = @"C:\Uncommitted\Mutated";

                DetailItemFactorySettings secondRead = SettingsManager.Get<DetailItemFactorySettings>(doc);
                Assert.AreEqual(@"C:\Original\Output", secondRead.OutputPath, "SettingsManager.Get must return isolated clones.");
            });
        }

        [Test]
        public void Save_WhenDocumentHasOpenTransaction_ThrowsInvalidOperationException_AndDoesNotPoisonCache()
        {
            WithRolledBackDocument(doc =>
            {
                SettingsManager.Save(doc, new DetailItemFactorySettings
                {
                    OutputPath = @"C:\Committed\Output",
                    TargetSubcategory = "Detail Items"
                });

                DetailItemFactorySettings warm = SettingsManager.Get<DetailItemFactorySettings>(doc);
                Assert.AreEqual(@"C:\Committed\Output", warm.OutputPath);

                doc.ExecuteTransaction("Outer Open Transaction", FailurePipelines.ObserveOnly(), () =>
                {
                    Assert.Throws<InvalidOperationException>(() =>
                        SettingsManager.Save(doc, new DetailItemFactorySettings
                        {
                            OutputPath = @"C:\Nested\ShouldFail",
                            TargetSubcategory = "Detail Items"
                        }));
                });

                DetailItemFactorySettings afterFailure = SettingsManager.Get<DetailItemFactorySettings>(doc);
                Assert.AreEqual(@"C:\Committed\Output", afterFailure.OutputPath);
            });
        }

        [Test]
        public void Delete_WhenDocumentHasOpenTransaction_ThrowsInvalidOperationException_AndPreservesCache()
        {
            WithRolledBackDocument(doc =>
            {
                SettingsManager.Save(doc, new DetailItemFactorySettings
                {
                    OutputPath = @"C:\KeepCached\Output",
                    TargetSubcategory = "Detail Items"
                });

                DetailItemFactorySettings warm = SettingsManager.Get<DetailItemFactorySettings>(doc);
                Assert.AreEqual(@"C:\KeepCached\Output", warm.OutputPath);

                doc.ExecuteTransaction("Outer Open Transaction", FailurePipelines.ObserveOnly(), () =>
                {
                    Assert.Throws<InvalidOperationException>(() =>
                        SettingsManager.Delete(doc, DetailItemFactorySettings.Name));
                });

                DetailItemFactorySettings afterFailedDelete = SettingsManager.Get<DetailItemFactorySettings>(doc);
                Assert.AreEqual(@"C:\KeepCached\Output", afterFailedDelete.OutputPath, "Failed Delete must not evict _cache.");
            });
        }

        [Test]
        public void ImportAllFromFile_And_PullFromLinkedFile_RollbackAtomicallyOnMidBatchFailure_WithoutPoisoningCache()
        {
            string tempJsonPath = Path.Combine(Path.GetTempPath(), $"SyntheticBatchRollback_{Guid.NewGuid():N}.json");

            try
            {
                // Worksets is first in SettingsModuleRegistry.SyncedModules; Standards is later and receives an invalid token.
                var invalidBatchPayload = new Dictionary<string, object>
                {
                    { WorksetSettings.Name, new WorksetSettings("UpdatedMidBatch.xlsx", @"C:\Updated", "UpdatedGroup") },
                    { StandardsSettings.Name, "invalid-non-object-token" }
                };
                File.WriteAllText(tempJsonPath, JsonConvert.SerializeObject(invalidBatchPayload, Formatting.Indented));

                WithRolledBackDocument(doc =>
                {
                    SettingsManager.Save(doc, new WorksetSettings("Original.xlsx", @"C:\Original", "OriginalGroup"));
                    SettingsManager.Save(doc, new StandardsSettings { StandardsFilePath = @"C:\Original\standards.json" });

                    Assert.AreEqual("Original.xlsx", SettingsManager.Get<WorksetSettings>(doc).WorksetFile);

                    Assert.Throws<InvalidOperationException>(() => SettingsManager.ImportAllFromFile(doc, tempJsonPath));
                    Assert.IsFalse(doc.IsModifiable, "Document must not remain modifiable after rolled-back ImportAllFromFile.");
                    Assert.AreEqual("Original.xlsx", SettingsManager.Get<WorksetSettings>(doc).WorksetFile, "Cache must not be poisoned after ImportAllFromFile rollback.");

                    SettingsManager.ClearCache(doc);
                    Assert.AreEqual("Original.xlsx", SettingsManager.Get<WorksetSettings>(doc).WorksetFile, "Document storage must roll back atomically on ImportAllFromFile failure.");

                    Assert.Catch<Exception>(() => SettingsManager.PullFromLinkedFile(doc, tempJsonPath));
                    Assert.IsFalse(doc.IsModifiable, "Document must not remain modifiable after rolled-back PullFromLinkedFile.");
                    Assert.AreEqual("Original.xlsx", SettingsManager.Get<WorksetSettings>(doc).WorksetFile, "Cache must not be poisoned after PullFromLinkedFile rollback.");

                    SettingsManager.ClearCache(doc);
                    Assert.AreEqual("Original.xlsx", SettingsManager.Get<WorksetSettings>(doc).WorksetFile, "Document storage must roll back atomically on PullFromLinkedFile failure.");
                });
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
        public void Get_And_CheckSyncDrift_OnCorruptOrLockedExternalFiles_FallbackGracefully_WithCleanJournal()
        {
            string? originalEnvRoot = Environment.GetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT");
            string tempRoot = Path.Combine(Path.GetTempPath(), "SyntheticCorruptFallback_" + Guid.NewGuid().ToString("N"));
            string lockedLinkedJsonPath = Path.Combine(Path.GetTempPath(), $"SyntheticLockedSync_{Guid.NewGuid():N}.json");
            Directory.CreateDirectory(tempRoot);

            try
            {
                File.WriteAllText(Path.Combine(tempRoot, Config.defaultSettingsFile), "{ corrupt json !!!");
                File.WriteAllText(lockedLinkedJsonPath, "{}");
                Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", tempRoot);

                WithRolledBackDocument(doc =>
                {
                    SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
                    WorksetSettings fallbackSettings = SettingsManager.Get<WorksetSettings>(doc);
                    Assert.IsNotNull(fallbackSettings);

                    SettingsManager.Save(doc, new SyncSettings { LinkedFilePath = lockedLinkedJsonPath });
                    using (new FileStream(lockedLinkedJsonPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        bool hasDrift = SettingsManager.CheckSyncDrift(doc, out _);
                        Assert.IsFalse(hasDrift, "CheckSyncDrift must return false when linked file is unreadable/locked.");
                    }
                });
            }
            finally
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
                Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", originalEnvRoot);
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
                if (File.Exists(lockedLinkedJsonPath))
                {
                    File.Delete(lockedLinkedJsonPath);
                }
            }
        }

        [Test]
        public void Get_WhenNoDocumentOverrideExists_UsesFirmwideSettingsPathOverride()
        {
            string? originalFirmwidePath = Environment.GetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH");
            string? originalAddinRoot = Environment.GetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT");
            string tempRoot = Path.Combine(Path.GetTempPath(), "SettingsManagerFirmwidePathTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            try
            {
                string payloadRoot = Path.Combine(tempRoot, "Payload");
                Directory.CreateDirectory(payloadRoot);
                Config.WriteToFile(
                    Path.Combine(payloadRoot, Config.defaultSettingsFile),
                    new Config(WorksetSettings.Name, new WorksetSettings("PayloadWorksets.xlsx", null, "PayloadGroup")));

                string firmwideFile = Path.Combine(tempRoot, "ProgramDataOverride.json");
                Config.WriteToFile(
                    firmwideFile,
                    new Config(WorksetSettings.Name, new WorksetSettings("FirmwideWorksets.xlsx", null, "FirmwideGroup")));

                Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", payloadRoot);
                Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", firmwideFile);

                WithRolledBackDocument(doc =>
                {
                    SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;
                    SettingsManager.ClearCache(doc);
                    WorksetSettings resolved = SettingsManager.Get<WorksetSettings>(doc);
                    Assert.AreEqual("FirmwideWorksets.xlsx", resolved.WorksetFile);
                    Assert.AreEqual("FirmwideGroup", resolved.WorksetGroup);
                });
            }
            finally
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
                Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", originalFirmwidePath);
                Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", originalAddinRoot);
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }
    }
}
