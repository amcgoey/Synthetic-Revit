using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.MultiModelPdfExport.Adapters;
using Synthetic.Features.MultiModelPdfExport.Models;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.MultiModelPdfExport
{
    /// <summary>
    /// Live Revit isolated-document tests for open standalone tab discovery, family-document exclusion,
    /// and detached workshared document key generation via <see cref="RevitMultiModelPdfExportAdapter"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class MultiModelPdfExportMultiTabDiscoveryRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void CaptureSessionSnapshot_DiscoversOpenStandaloneTabs_ExcludesFamilyDocs_AndAvoidsUnsavedDetachedKeyThrow()
        {
            Document activeDoc = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedExportFixtureSuite(activeDoc);
            string dirA = Path.Combine(CurrentTestTempDirectory, "TabA");
            Directory.CreateDirectory(dirA);
            activeDoc.SaveAs(Path.Combine(dirA, "SharedTitle.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

            Document openTab = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(openTab, "TAB-101", "OPEN TAB SHEET", "Tab Print Set");
            string dirB = Path.Combine(CurrentTestTempDirectory, "TabB");
            Directory.CreateDirectory(dirB);
            openTab.SaveAs(Path.Combine(dirB, "SharedTitle.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

            Document unsavedTab1 = NewTrackedProjectDocument();
            Document unsavedTab2 = NewTrackedProjectDocument();

            Family editableFamily = new FilteredElementCollector(activeDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable)
                ?? throw new AssertionException("Expected at least one editable family in isolated test template.");
            Document openFamilyDoc = TrackDocument(activeDoc.EditFamily(editableFamily));
            Assert.IsTrue(openFamilyDoc.IsFamilyDocument);

            int openDocsBefore = App.Documents.Size;

            var adapter = new RevitMultiModelPdfExportAdapter(activeDoc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();

            Assert.AreEqual(openDocsBefore, App.Documents.Size, "CaptureSessionSnapshot must not close or open documents.");
            Assert.IsFalse(activeDoc.IsModified);
            Assert.IsFalse(openTab.IsModified);

            Assert.AreEqual(MultiModelPdfDocumentOrigin.Active, snapshot.Documents[0].Origin);
            Assert.AreEqual(activeDoc.Title, snapshot.Documents[0].DocumentTitle);

            List<MultiModelPdfDocumentSnapshot> openSnapshots = snapshot.Documents
                .Where(d => d.Origin == MultiModelPdfDocumentOrigin.OpenStandalone)
                .ToList();
            Assert.AreEqual(3, openSnapshots.Count, "Expected open standalone project tabs (saved + 2 unsaved) without .rfa family doc.");

            Assert.IsFalse(
                snapshot.Documents.Any(d => string.Equals(d.DocumentTitle, openFamilyDoc.Title, StringComparison.OrdinalIgnoreCase)),
                "Open .rfa family document must be excluded from discovered project rows.");

            MultiModelPdfDocumentSnapshot? openSharedSnapshot = openSnapshots
                .FirstOrDefault(d => string.Equals(d.DisplayPath, openTab.PathName, StringComparison.OrdinalIgnoreCase));
            Assert.IsNotNull(openSharedSnapshot, "Expected saved open standalone tab in snapshot.");
            Assert.AreNotEqual(snapshot.Documents[0].DocumentKey, openSharedSnapshot!.DocumentKey);
            Assert.AreEqual(MultiModelPdfStorageKind.Local, openSharedSnapshot.Storage);
            Assert.AreEqual("Tab Print Set", openSharedSnapshot.PrintSets.Single(s => s.Name == "Tab Print Set").Name);

            var unsavedKeys = openSnapshots
                .Where(d => d.Storage == MultiModelPdfStorageKind.Unsaved)
                .Select(d => d.DocumentKey)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            Assert.AreEqual(2, unsavedKeys.Count, "Two unsaved open tabs must yield distinct deterministic DocumentKeys.");
        }

        [Test]
        public void CaptureSessionSnapshot_DetachedWorksharedCopies_NeverThrowAndYieldDistinctKeys()
        {
            Document seedDoc = OpenIsolatedTestTemplateCopy();
            Assert.IsTrue(seedDoc.CanEnableWorksharing(), "Isolated template should support enabling worksharing.");
            seedDoc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            string centralPath = Path.Combine(CurrentTestTempDirectory, "CentralWorkshared.rvt");
            var worksharingSave = new WorksharingSaveAsOptions { SaveAsCentral = true };
            var saveOpts = new SaveAsOptions { OverwriteExistingFile = true };
            saveOpts.SetWorksharingOptions(worksharingSave);
            seedDoc.SaveAs(centralPath, saveOpts);
            seedDoc.Close(false);

            ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(centralPath);
            var detachPreserveOpts = new OpenOptions
            {
                DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets
            };

            Document activeDetached = TrackDocument(App.OpenDocumentFile(modelPath, detachPreserveOpts));
            Document openDetached = TrackDocument(App.OpenDocumentFile(modelPath, detachPreserveOpts));
            Assert.IsTrue(activeDetached.IsWorkshared && activeDetached.IsDetached);
            Assert.IsTrue(openDetached.IsWorkshared && openDetached.IsDetached);

            var adapter = new RevitMultiModelPdfExportAdapter(activeDetached, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();

            Assert.AreEqual(2, snapshot.Documents.Count, "Both detached workshared tabs must appear with distinct DocumentKeys.");
            Assert.AreEqual(MultiModelPdfDocumentOrigin.Active, snapshot.Documents[0].Origin);
            Assert.AreEqual(MultiModelPdfDocumentOrigin.OpenStandalone, snapshot.Documents[1].Origin);
            Assert.AreNotEqual(snapshot.Documents[0].DocumentKey, snapshot.Documents[1].DocumentKey);
            StringAssert.StartsWith("detached:", snapshot.Documents[0].DocumentKey);
            StringAssert.StartsWith("detached:", snapshot.Documents[1].DocumentKey);
        }
    }
}
