using System;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.MultiModelPdfExport.Adapters;
using Synthetic.Features.MultiModelPdfExport.Models;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.MultiModelPdfExport
{
    /// <summary>
    /// Live Revit isolated-document tests for active-document Print Set, PDF Export Setup,
    /// and family-document exclusion discovery via <see cref="RevitMultiModelPdfExportAdapter"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class MultiModelPdfExportActiveDiscoveryRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void CaptureSessionSnapshot_HarvestsActivePrintSetsOrderedAndFallbackViewsSkippedItemsAndPdfSetups()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            ExportFixtureSuite suite = MultiModelPdfExportRevitTestHelper.SeedExportFixtureSuite(doc);

            string baselinePath = GetTempFilePath("SnapshotBaseline.rvt");
            doc.SaveAs(baselinePath, new SaveAsOptions { OverwriteExistingFile = true });
            Assert.IsFalse(doc.IsModified, "Fixture SaveAs should clear IsModified.");

            var adapter = new RevitMultiModelPdfExportAdapter(doc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();

            Assert.IsFalse(doc.IsModified, "CaptureSessionSnapshot must not mutate the active Revit document.");
            Assert.AreEqual(1, snapshot.Documents.Count, "Tracer bullet must discover exactly 1 active project document.");

            MultiModelPdfDocumentSnapshot activeDoc = snapshot.Documents[0];
            Assert.AreEqual(MultiModelPdfDocumentOrigin.Active, activeDoc.Origin);
            Assert.IsFalse(activeDoc.IsUnloadedLink);
            Assert.AreEqual(MultiModelPdfStorageKind.Local, activeDoc.Storage);
            Assert.Greater(activeDoc.PrintSets.Count, 0);

            MultiModelPdfSetSnapshot orderedSet = activeDoc.PrintSets.FirstOrDefault(s => s.Name == "CD Ordered Set")
                ?? throw new AssertionException("Expected 'CD Ordered Set' in harvested Print Sets.");
            Assert.AreEqual(2, orderedSet.PrintableViewCount, "Expected both Sheet A101 and Sheet A201 to be printable.");
            Assert.AreEqual(0, orderedSet.SkippedViews.Count);

            MultiModelPdfSetSnapshot mixedSet = activeDoc.PrintSets.FirstOrDefault(s => s.Name == "Mixed Skip Set")
                ?? throw new AssertionException("Expected 'Mixed Skip Set' in harvested Print Sets.");
            Assert.AreEqual(1, mixedSet.PrintableViewCount, "Expected only Sheet PDF-101 to be printable in Mixed Skip Set.");
            Assert.AreEqual(2, mixedSet.SkippedViews.Count, "Expected Placeholder sheet and non-printable Wall Schedule to be recorded as skipped.");

            MultiModelPdfSkippedViewInfo? placeholderInfo = mixedSet.SkippedViews
                .FirstOrDefault(s => string.Equals(s.ViewName, suite.PlaceholderSheet.Name, StringComparison.Ordinal));
            Assert.IsNotNull(placeholderInfo, "Expected placeholder sheet in SkippedViews diagnostics.");
            Assert.AreEqual("PDF-900", placeholderInfo!.DisplayCode);
            Assert.AreEqual("Placeholder sheet", placeholderInfo.SkipReason);

            MultiModelPdfSkippedViewInfo? scheduleInfo = mixedSet.SkippedViews
                .FirstOrDefault(s => string.Equals(s.ViewName, suite.WallSchedule.Name, StringComparison.Ordinal));
            Assert.IsNotNull(scheduleInfo, "Expected non-printable Wall Schedule in SkippedViews diagnostics.");
            Assert.AreEqual("Schedule", scheduleInfo!.DisplayCode);
            Assert.AreEqual("Schedule — not printable", scheduleInfo.SkipReason);

            Assert.IsTrue(
                snapshot.PdfSetups.Any(s => s.IsDefault && s.Id == MultiModelPdfSetupOption.DefaultSetupId),
                "Expected <Default — Use Sheet Size> setup option first.");
            Assert.IsTrue(
                snapshot.PdfSetups.Any(s => !s.IsDefault && s.Id == "INC_SmokeSetup"),
                "Expected seeded ExportPDFSettings 'INC_SmokeSetup' in PdfSetups.");
        }

        [Test]
        public void CaptureSessionSnapshot_OnFamilyDocument_ReturnsZeroProjectDocuments()
        {
            Document projectDoc = OpenIsolatedTestTemplateCopy();
            Family editableFamily = new FilteredElementCollector(projectDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable)
                ?? throw new AssertionException("Expected at least one editable family in isolated test template.");

            Document familyDoc = TrackDocument(projectDoc.EditFamily(editableFamily));
            Assert.IsTrue(familyDoc.IsFamilyDocument);

            var familyAdapter = new RevitMultiModelPdfExportAdapter(familyDoc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = familyAdapter.CaptureSessionSnapshot();

            Assert.AreEqual(0, snapshot.Documents.Count, "Family documents must yield 0 project rows.");
        }
    }
}
