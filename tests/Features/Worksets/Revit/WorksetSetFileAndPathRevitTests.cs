using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Features.Worksets.Commands;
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
    }
}
