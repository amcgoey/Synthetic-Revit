using System;
using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Features.Worksets.Commands;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.Worksets
{
    /// <summary>
    /// Isolated Revit document tests for <see cref="DocumentUtil"/> path guards,
    /// <see cref="WorksetWizardSourceResolver"/>, and <see cref="WorksetSetFile"/> Save/Cancel behavior.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class WorksetSetFileAndPathRevitTests : RevitIsolatedDocumentFixture
    {
        private bool _previousSuppressFallback;

        protected override void OnTestSetUp()
        {
            _previousSuppressFallback = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            SettingsManager.ClearCache();
        }

        protected override void OnTestTearDown()
        {
            SettingsManager.ClearCache();
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = _previousSuppressFallback;
        }

        [Test]
        public void DocumentUtil_UnsavedAndDetachedWorksharedDocs_HandleNullCentralPathWithoutThrowing()
        {
            Document unsavedDoc = NewTrackedProjectDocument();
            Assert.IsTrue(string.IsNullOrEmpty(DocumentUtil.GetFilePath(unsavedDoc)));
            Assert.IsNull(DocumentUtil.GetFolderPath(unsavedDoc));

            unsavedDoc.EnableWorksharing("Shared Levels and Grids", "Workset1");
            Assert.IsTrue(string.IsNullOrEmpty(DocumentUtil.GetFilePath(unsavedDoc)));
            Assert.IsNull(DocumentUtil.GetFolderPath(unsavedDoc));

            WorksetWizardSourceContext unsavedContext = WorksetWizardSourceResolver.Resolve(unsavedDoc, new WorksetSettings().Defaults());
            Assert.IsFalse(unsavedContext.ProjectFolder.IsAvailable);
            Assert.AreEqual("Unsaved", unsavedContext.ProjectFolder.StatusBadge);
        }

        [Test]
        public void DocumentUtil_SavedNonCentralAndCentralDocs_ResolveContainingFolder()
        {
            Document nonCentralDoc = OpenIsolatedTestTemplateCopy(detachFromCentral: true, targetFileName: "NonCentralModel.rvt");
            string expectedDir = Path.GetDirectoryName(nonCentralDoc.PathName)!;

            Assert.AreEqual(nonCentralDoc.PathName, DocumentUtil.GetFilePath(nonCentralDoc));
            Assert.AreEqual(expectedDir, DocumentUtil.GetFolderPath(nonCentralDoc));

            WorksetWizardSourceContext nonCentralContext = WorksetWizardSourceResolver.Resolve(nonCentralDoc, new WorksetSettings().Defaults());
            Assert.IsTrue(nonCentralContext.ProjectFolder.IsAvailable);
            Assert.AreEqual("NonCentralModel Worksets.xlsx", nonCentralContext.ProjectFolder.WorksetFile);
            Assert.AreEqual(expectedDir, nonCentralContext.ProjectFolder.WorksetPath);

            // Save as a central model and verify central directory resolution
            Document centralDoc = NewTrackedProjectDocument();
            centralDoc.EnableWorksharing("Shared Levels and Grids", "Workset1");
            string centralPath = GetTempFilePath("CentralModel.rvt");
            var saveOptions = new SaveAsOptions { OverwriteExistingFile = true };
            saveOptions.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true });
            centralDoc.SaveAs(centralPath, saveOptions);

            string? resolvedCentralFile = DocumentUtil.GetFilePath(centralDoc);
            string? resolvedCentralDir = DocumentUtil.GetFolderPath(centralDoc);
            Assert.IsFalse(string.IsNullOrEmpty(resolvedCentralFile));
            Assert.AreEqual(Path.GetDirectoryName(centralPath), resolvedCentralDir);
        }

        [Test]
        public void WorksetSetFile_ExecuteSave_PersistsSettingsAndCancelPreservesExisting()
        {
            Document doc = OpenIsolatedTestTemplateCopy(detachFromCentral: true);
            var initial = new WorksetSettings("Initial.xlsx", @"C:\Initial", "InitialGroup");
            Result saveInitial = WorksetSetFile.ExecuteSave(doc, initial);
            Assert.AreEqual(Result.Succeeded, saveInitial);

            // Cancel preserves existing settings
            Result cancelResult = WorksetSetFile.ExecuteSave(doc, null);
            Assert.AreEqual(Result.Cancelled, cancelResult);

            SettingsManager.ClearCache();
            WorksetSettings afterCancel = SettingsManager.Get<WorksetSettings>(doc);
            Assert.AreEqual("Initial.xlsx", afterCancel.WorksetFile);
            Assert.AreEqual(@"C:\Initial", afterCancel.WorksetPath);
            Assert.AreEqual("InitialGroup", afterCancel.WorksetGroup);

            // Save updates persisted settings
            var updated = new WorksetSettings("Updated.xlsx", @"C:\Updated", "MEP");
            Result saveUpdated = WorksetSetFile.ExecuteSave(doc, updated);
            Assert.AreEqual(Result.Succeeded, saveUpdated);

            SettingsManager.ClearCache();
            WorksetSettings afterSave = SettingsManager.Get<WorksetSettings>(doc);
            Assert.AreEqual("Updated.xlsx", afterSave.WorksetFile);
            Assert.AreEqual(@"C:\Updated", afterSave.WorksetPath);
            Assert.AreEqual("MEP", afterSave.WorksetGroup);
        }

        [Test]
        public void WorksetWizardOrchestrator_ExecuteSaveAndImport_CommitsSettingsAndWorksetsAtomically()
        {
            Document doc = OpenIsolatedTestTemplateCopy(detachFromCentral: true);
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            var initial = new WorksetSettings("Initial.xlsx", @"C:\Initial", "InitialGroup");
            Assert.AreEqual(Result.Succeeded, WorksetSetFile.ExecuteSave(doc, initial));
            Assert.AreEqual("InitialGroup", SettingsManager.Get<WorksetSettings>(doc).WorksetGroup);

            var updated = new WorksetSettings("Updated.xlsx", @"C:\Updated", "Architecture");
            WorksetImportOutcome outcome = WorksetWizardOrchestrator.ExecuteSaveAndImport(
                doc,
                updated,
                new[] { new WorksetModel("A-Shell", true) });

            CollectionAssert.AreEqual(new[] { "A-Shell" }, outcome.CreatedWorksets);
            Assert.IsNotNull(WorksetUtil.GetByName("A-Shell", doc));

            // Cache reflects updated settings after assimilation
            WorksetSettings cachedAfter = SettingsManager.Get<WorksetSettings>(doc);
            Assert.AreEqual("Updated.xlsx", cachedAfter.WorksetFile);
            Assert.AreEqual(@"C:\Updated", cachedAfter.WorksetPath);
            Assert.AreEqual("Architecture", cachedAfter.WorksetGroup);

            // Extensible storage also reflects updated settings
            SettingsManager.ClearCache(doc);
            WorksetSettings persistedAfter = SettingsManager.Get<WorksetSettings>(doc);
            Assert.AreEqual("Updated.xlsx", persistedAfter.WorksetFile);
            Assert.AreEqual(@"C:\Updated", persistedAfter.WorksetPath);
            Assert.AreEqual("Architecture", persistedAfter.WorksetGroup);
        }

        [Test]
        public void WorksetWizardOrchestrator_ExecuteSaveAndImport_WhenTransaction2Fails_RollsBackWithoutCachePoisoning()
        {
            Document doc = OpenIsolatedTestTemplateCopy(detachFromCentral: true);
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            var initial = new WorksetSettings("Initial.xlsx", @"C:\Initial", "InitialGroup");
            Assert.AreEqual(Result.Succeeded, WorksetSetFile.ExecuteSave(doc, initial));
            // Prime settings cache
            WorksetSettings primed = SettingsManager.Get<WorksetSettings>(doc);
            Assert.AreEqual("InitialGroup", primed.WorksetGroup);

            var attemptedUpdate = new WorksetSettings("Poisoned.xlsx", @"C:\Poisoned", "PoisonedGroup");

            Assert.Throws<InvalidOperationException>(() =>
                WorksetWizardOrchestrator.ExecuteSaveAndImport(
                    doc,
                    attemptedUpdate,
                    _ => throw new InvalidOperationException("Simulated Transaction 2 failure")));

            // Cache must still return prior settings (zero cache poisoning)
            WorksetSettings cachedAfterFailure = SettingsManager.Get<WorksetSettings>(doc);
            Assert.AreEqual("Initial.xlsx", cachedAfterFailure.WorksetFile);
            Assert.AreEqual(@"C:\Initial", cachedAfterFailure.WorksetPath);
            Assert.AreEqual("InitialGroup", cachedAfterFailure.WorksetGroup);

            // Extensible storage must also retain prior settings (Transaction 1 rolled back)
            SettingsManager.ClearCache(doc);
            WorksetSettings persistedAfterFailure = SettingsManager.Get<WorksetSettings>(doc);
            Assert.AreEqual("Initial.xlsx", persistedAfterFailure.WorksetFile);
            Assert.AreEqual(@"C:\Initial", persistedAfterFailure.WorksetPath);
            Assert.AreEqual("InitialGroup", persistedAfterFailure.WorksetGroup);
        }

        [Test]
        public void WorksetWizardSourceResolver_FirmwideCard_HonorsFirmwideDefaultsWorksetPath()
        {
            string? originalFirmwidePath = Environment.GetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH");
            string tempRoot = Path.Combine(Path.GetTempPath(), "WorksetResolverPathTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                string customWorksetsDir = Path.Combine(tempRoot, "FirmWorksets");
                Directory.CreateDirectory(customWorksetsDir);
                string customWorkbook = Path.Combine(customWorksetsDir, "FirmWorksets.xlsx");
                File.WriteAllText(customWorkbook, "placeholder");

                string firmwideFile = Path.Combine(tempRoot, "FirmwideSettings.json");
                Config.WriteToFile(
                    firmwideFile,
                    new Config(WorksetSettings.Name, new WorksetSettings("FirmWorksets.xlsx", customWorksetsDir, "Worksets")));

                Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", firmwideFile);
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;

                Document doc = NewTrackedProjectDocument();
                WorksetWizardSourceContext context = WorksetWizardSourceResolver.Resolve(doc, new WorksetSettings().Defaults());
                Assert.IsTrue(context.FirmwideStandard.IsAvailable);
                Assert.AreEqual(WorksetSourceStatus.Ready, context.FirmwideStandard.Status);
                Assert.AreEqual("FirmWorksets.xlsx", context.FirmwideStandard.WorksetFile);
                Assert.AreEqual(customWorkbook, context.FirmwideStandard.ResolvedFullPath);
                Assert.IsNull(context.FirmwideStandard.WorksetPath);
            }
            finally
            {
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
                Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", originalFirmwidePath);
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }

        [Test]
        public void SavedFirmwideStandardOverride_AfterClearCache_ResolvesCustomFirmwideWorkbookAndTracksDirectoryChanges()
        {
            string? originalFirmwidePath = Environment.GetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH");
            string tempRoot = Path.Combine(Path.GetTempPath(), "WorksetRoundTripFirmwideTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                string customWorksetsDir = Path.Combine(tempRoot, "FirmWorksets");
                string movedWorksetsDir = Path.Combine(tempRoot, "MovedFirmWorksets");
                string projectWorksetsDir = Path.Combine(tempRoot, "ProjectWorksets");
                Directory.CreateDirectory(customWorksetsDir);
                Directory.CreateDirectory(movedWorksetsDir);
                Directory.CreateDirectory(projectWorksetsDir);

                string customWorkbook = Path.Combine(customWorksetsDir, "FirmWorksets.xlsx");
                string movedWorkbook = Path.Combine(movedWorksetsDir, "FirmWorksets.xlsx");
                string projectWorkbook = Path.Combine(projectWorksetsDir, "ProjectWorksets.xlsx");
                File.WriteAllText(customWorkbook, "placeholder");
                File.WriteAllText(movedWorkbook, "placeholder");
                File.WriteAllText(projectWorkbook, "placeholder");

                string firmwideFile = Path.Combine(tempRoot, "FirmwideSettings.json");
                Config.WriteToFile(
                    firmwideFile,
                    new Config(WorksetSettings.Name, new WorksetSettings("FirmWorksets.xlsx", customWorksetsDir, "Worksets")));

                Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", firmwideFile);
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = false;

                Document doc = OpenIsolatedTestTemplateCopy(detachFromCentral: true);
                var firmwideSelection = new WorksetSettings("FirmWorksets.xlsx", null, "Worksets");
                Assert.AreEqual(Result.Succeeded, WorksetSetFile.ExecuteSave(doc, firmwideSelection));

                SettingsManager.ClearCache(doc);
                WorksetSettings persisted = SettingsManager.Get<WorksetSettings>(doc);
                Assert.AreEqual("FirmWorksets.xlsx", persisted.WorksetFile);
                Assert.IsNull(persisted.WorksetPath);
                Assert.AreEqual("Worksets", persisted.WorksetGroup);

                WorksetSettings firmwideDefaults = SettingsManager.GetFirmwideDefault<WorksetSettings>();
                Assert.AreEqual(customWorksetsDir, persisted.PathOrDefault(firmwideDefaults));
                Assert.AreEqual(customWorkbook, persisted.FullPath(firmwideDefaults));
                Assert.IsTrue(persisted.IsValid(firmwideDefaults));

                // Moving the Firmwide Settings directory resolves dynamically without re-saving the document.
                Config.WriteToFile(
                    firmwideFile,
                    new Config(WorksetSettings.Name, new WorksetSettings("FirmWorksets.xlsx", movedWorksetsDir, "Worksets")));

                SettingsManager.ClearCache(doc);
                WorksetSettings afterMove = SettingsManager.Get<WorksetSettings>(doc);
                WorksetSettings movedDefaults = SettingsManager.GetFirmwideDefault<WorksetSettings>();
                Assert.IsNull(afterMove.WorksetPath);
                Assert.AreEqual(movedWorksetsDir, afterMove.PathOrDefault(movedDefaults));
                Assert.AreEqual(movedWorkbook, afterMove.FullPath(movedDefaults));
                Assert.IsTrue(afterMove.IsValid(movedDefaults));

                WorksetWizardSourceContext contextAfterMove = WorksetWizardSourceResolver.Resolve(doc, afterMove);
                Assert.AreEqual(WorksetSourceStatus.Ready, contextAfterMove.FirmwideStandard.Status);
                Assert.AreEqual(movedWorkbook, contextAfterMove.FirmwideStandard.ResolvedFullPath);
                Assert.IsNull(contextAfterMove.FirmwideStandard.WorksetPath);

                // Explicit non-null project override continues to resolve verbatim.
                var explicitOverride = new WorksetSettings("ProjectWorksets.xlsx", projectWorksetsDir, "Project");
                Assert.AreEqual(Result.Succeeded, WorksetSetFile.ExecuteSave(doc, explicitOverride));

                SettingsManager.ClearCache(doc);
                WorksetSettings persistedExplicit = SettingsManager.Get<WorksetSettings>(doc);
                Assert.AreEqual(projectWorksetsDir, persistedExplicit.WorksetPath);
                Assert.AreEqual(projectWorksetsDir, persistedExplicit.PathOrDefault(movedDefaults));
                Assert.AreEqual(projectWorkbook, persistedExplicit.FullPath(movedDefaults));
                Assert.IsTrue(persistedExplicit.IsValid(movedDefaults));
            }
            finally
            {
                SettingsManager.ClearCache();
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
                Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", originalFirmwidePath);
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }
    }
}
