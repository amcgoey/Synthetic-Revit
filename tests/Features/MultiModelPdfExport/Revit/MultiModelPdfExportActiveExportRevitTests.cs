using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.MultiModelPdfExport.Adapters;
using Synthetic.Features.MultiModelPdfExport.Models;
using Synthetic.Features.MultiModelPdfExport.Services;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.MultiModelPdfExport
{
    /// <summary>
    /// Live Revit isolated-document tests for active-document PDF export (combined/separate modes,
    /// skip notices, locked-file preservation, missing Print Sets, and modifiable-document guards)
    /// via <see cref="RevitMultiModelPdfExportAdapter"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class MultiModelPdfExportActiveExportRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ExportDocument_CombinedMode_DefaultAndSavedPdfSetup_CreatesValidPdfsWithoutMutatingDoc()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedExportFixtureSuite(doc);

            string baselinePath = GetTempFilePath("ExportBaseline.rvt");
            doc.SaveAs(baselinePath, new SaveAsOptions { OverwriteExistingFile = true });
            Assert.IsFalse(doc.IsModified);

            var adapter = new RevitMultiModelPdfExportAdapter(doc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();
            MultiModelPdfDocumentSnapshot activeDoc = snapshot.Documents.Single();

            string defaultOutFolder = Path.Combine(CurrentTestTempDirectory, "DefaultOut");
            var defaultJob = new MultiModelPdfDocumentJob(
                documentKey: activeDoc.DocumentKey,
                documentTitle: activeDoc.DocumentTitle,
                origin: activeDoc.Origin,
                storage: activeDoc.Storage,
                printSetName: "CD Ordered Set",
                pdfSetupId: MultiModelPdfSetupOption.DefaultSetupId,
                fileMode: MultiModelPdfFileMode.CombinedPerDocument,
                outputFolder: defaultOutFolder,
                outputFileToken: "HostDefault");

            MultiModelPdfDocumentOutcome defaultOutcome = adapter.ExportDocument(defaultJob);

            Assert.IsTrue(defaultOutcome.Succeeded, defaultOutcome.ErrorMessage ?? "Expected Default setup PDF export to succeed.");
            Assert.AreEqual(1, defaultOutcome.GeneratedFilePaths.Count);
            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(defaultOutcome.GeneratedFilePaths[0]);
            Assert.IsFalse(doc.IsModified, "Default PDF export must not dirty the Revit document.");

            string savedOutFolder = Path.Combine(CurrentTestTempDirectory, "SavedSetupOut");
            var savedJob = new MultiModelPdfDocumentJob(
                documentKey: activeDoc.DocumentKey,
                documentTitle: activeDoc.DocumentTitle,
                origin: activeDoc.Origin,
                storage: activeDoc.Storage,
                printSetName: "Mixed Skip Set",
                pdfSetupId: "INC_SmokeSetup",
                fileMode: MultiModelPdfFileMode.CombinedPerDocument,
                outputFolder: savedOutFolder,
                outputFileToken: "HostSavedSetup");

            MultiModelPdfDocumentOutcome savedOutcome = adapter.ExportDocument(savedJob);

            Assert.IsTrue(savedOutcome.Succeeded, savedOutcome.ErrorMessage ?? "Expected saved ExportPDFSettings PDF export to succeed.");
            Assert.AreEqual(1, savedOutcome.GeneratedFilePaths.Count);
            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(savedOutcome.GeneratedFilePaths[0]);
            Assert.IsTrue(savedOutcome.Warnings.Count > 0, "Expected skipped-view warning notice when exporting Mixed Skip Set.");
            StringAssert.Contains("PDF-900", savedOutcome.Warnings[0]);
            StringAssert.Contains("Placeholder sheet", savedOutcome.Warnings[0]);
            Assert.IsFalse(doc.IsModified, "Saved-setup PDF export must not dirty the Revit document.");
        }

        [Test]
        public void ExportDocument_SeparateMode_CreatesPerViewPdfsInSubfolder_PropagatesSkipNotices_AndPreservesLockedFiles()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedExportFixtureSuite(doc);

            string baselinePath = GetTempFilePath("SeparateBaseline.rvt");
            doc.SaveAs(baselinePath, new SaveAsOptions { OverwriteExistingFile = true });
            Assert.IsFalse(doc.IsModified);

            var adapter = new RevitMultiModelPdfExportAdapter(doc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();
            MultiModelPdfDocumentSnapshot activeDoc = snapshot.Documents.Single();

            // 1. Two-sheet CD Ordered Set exported in Separate mode into <OutRoot>\<Token>\
            string outRoot = Path.Combine(CurrentTestTempDirectory, "SeparateOut");
            var separateJob = new MultiModelPdfDocumentJob(
                documentKey: activeDoc.DocumentKey,
                documentTitle: activeDoc.DocumentTitle,
                origin: activeDoc.Origin,
                storage: activeDoc.Storage,
                printSetName: "CD Ordered Set",
                pdfSetupId: MultiModelPdfSetupOption.DefaultSetupId,
                fileMode: MultiModelPdfFileMode.SeparatePerViewSheet,
                outputFolder: outRoot,
                outputFileToken: "TowerA_Core");

            MultiModelPdfDocumentOutcome outcome = adapter.ExportDocument(separateJob);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage ?? "Expected Separate-mode PDF export to succeed.");
            Assert.AreEqual(2, outcome.GeneratedCount, "Expected one PDF per printable sheet in Separate mode.");
            Assert.AreEqual(2, outcome.GeneratedFilePaths.Count);
            Assert.IsNotNull(outcome.PrimaryFilePath);
            Assert.AreEqual(outcome.GeneratedFilePaths[0], outcome.PrimaryFilePath);

            string expectedSubfolder = Path.Combine(outRoot, "TowerA_Core");
            Assert.IsTrue(Directory.Exists(expectedSubfolder), $"Expected document subfolder '{expectedSubfolder}'.");
            Assert.IsFalse(File.Exists(Path.Combine(outRoot, "TowerA_Core.pdf")), "Separate mode must not create a combined PDF in OutputFolder root.");
            Assert.IsEmpty(Directory.GetFiles(expectedSubfolder, ".syn_*.tmp"), "Temp promotion artifacts must be cleaned up.");

            foreach (string pdfPath in outcome.GeneratedFilePaths)
            {
                Assert.AreEqual(expectedSubfolder, Path.GetDirectoryName(pdfPath));
                MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(pdfPath);
            }
            Assert.AreNotEqual(outcome.GeneratedFilePaths[0], outcome.GeneratedFilePaths[1]);
            Assert.IsFalse(doc.IsModified, "Separate PDF export must not dirty the Revit document.");

            // 2. Pipeline execution on Mixed Skip Set in Separate mode aggregates skip diagnostics into CompletionNotices
            string mixedOutRoot = Path.Combine(CurrentTestTempDirectory, "SeparateMixedOut");
            var pipeline = new MultiModelPdfExportPipeline(adapter);
            var mixedJob = new MultiModelPdfDocumentJob(
                documentKey: activeDoc.DocumentKey,
                documentTitle: activeDoc.DocumentTitle,
                origin: activeDoc.Origin,
                storage: activeDoc.Storage,
                printSetName: "Mixed Skip Set",
                pdfSetupId: "INC_SmokeSetup",
                fileMode: MultiModelPdfFileMode.SeparatePerViewSheet,
                outputFolder: mixedOutRoot,
                outputFileToken: "HostMixed");
            var request = new MultiModelPdfRunRequest(
                new[] { mixedJob },
                mixedOutRoot,
                "INC_SmokeSetup",
                MultiModelPdfFileMode.SeparatePerViewSheet);

            MultiModelPdfRunSummary summary = pipeline.Execute(request);
            Assert.AreEqual(1, summary.CompletedDocumentCount);
            Assert.AreEqual(1, summary.GeneratedCount);
            Assert.AreEqual(Path.Combine(mixedOutRoot, "HostMixed"), Path.GetDirectoryName(summary.PrimaryFilePath!));
            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(summary.PrimaryFilePath!);
            Assert.IsNotEmpty(summary.Warnings);
            StringAssert.Contains("PDF-900", summary.CompletionNotices[0]);
            StringAssert.Contains("UNPLACED PLACEHOLDER", summary.CompletionNotices[0]);
            StringAssert.Contains("Placeholder sheet", summary.CompletionNotices[0]);
            StringAssert.Contains("WALL SCHEDULE", summary.CompletionNotices[0]);
            StringAssert.Contains("Schedule — not printable", summary.CompletionNotices[0]);

            // 3. Locked target file in Separate subfolder fails cleanly without corrupting existing PDFs
            string firstExistingPdf = outcome.GeneratedFilePaths[0];
            string secondExistingPdf = outcome.GeneratedFilePaths[1];
            byte[] firstOriginalBytes = File.ReadAllBytes(firstExistingPdf);
            byte[] secondOriginalBytes = File.ReadAllBytes(secondExistingPdf);

            MultiModelPdfDocumentOutcome lockedOutcome;
            using (new FileStream(secondExistingPdf, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                lockedOutcome = adapter.ExportDocument(separateJob);
            }

            Assert.IsFalse(lockedOutcome.Succeeded, "Expected failure when a Separate target PDF is locked.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(lockedOutcome.ErrorMessage));
            CollectionAssert.AreEqual(firstOriginalBytes, File.ReadAllBytes(firstExistingPdf), "Sibling PDF must remain untouched when another file is locked.");
            CollectionAssert.AreEqual(secondOriginalBytes, File.ReadAllBytes(secondExistingPdf), "Locked PDF must remain untouched.");
            Assert.IsEmpty(Directory.GetFiles(expectedSubfolder, ".syn_*.tmp"));
        }

        [Test]
        public void ExportDocument_PreservesPreExistingPdf_OnMissingPrintSetAndLockedTargetFailure()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedExportFixtureSuite(doc);

            string baselinePath = GetTempFilePath("PreservePdfBaseline.rvt");
            doc.SaveAs(baselinePath, new SaveAsOptions { OverwriteExistingFile = true });

            var adapter = new RevitMultiModelPdfExportAdapter(doc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();
            MultiModelPdfDocumentSnapshot activeDoc = snapshot.Documents.Single();

            string outFolder = Path.Combine(CurrentTestTempDirectory, "Out");
            Directory.CreateDirectory(outFolder);

            // 1. Missing Print Set must fail cleanly before export without touching existing destination PDF.
            string missingTargetPdf = Path.Combine(outFolder, "KeepOnMissing.pdf");
            byte[] sentinelMissingBytes = Encoding.ASCII.GetBytes("%PDF-1.4 SENTINEL-MISSING\n");
            File.WriteAllBytes(missingTargetPdf, sentinelMissingBytes);

            var missingSetJob = new MultiModelPdfDocumentJob(
                documentKey: activeDoc.DocumentKey,
                documentTitle: activeDoc.DocumentTitle,
                origin: activeDoc.Origin,
                storage: activeDoc.Storage,
                printSetName: "DoesNotExistSet",
                pdfSetupId: MultiModelPdfSetupOption.DefaultSetupId,
                fileMode: MultiModelPdfFileMode.CombinedPerDocument,
                outputFolder: outFolder,
                outputFileToken: "KeepOnMissing");

            MultiModelPdfDocumentOutcome missingOutcome = adapter.ExportDocument(missingSetJob);
            Assert.IsFalse(missingOutcome.Succeeded);
            Assert.IsTrue(missingOutcome.ErrorMessage!.Contains("DoesNotExistSet"));
            CollectionAssert.AreEqual(sentinelMissingBytes, File.ReadAllBytes(missingTargetPdf));

            // 2. File-lock during promotion must return clean failure and keep original PDF intact.
            string lockedTargetPdf = Path.Combine(outFolder, "KeepOnLocked.pdf");
            byte[] sentinelLockedBytes = Encoding.ASCII.GetBytes("%PDF-1.4 SENTINEL-LOCKED\n");
            File.WriteAllBytes(lockedTargetPdf, sentinelLockedBytes);

            MultiModelPdfDocumentOutcome lockedOutcome;
            using (new FileStream(lockedTargetPdf, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var lockedJob = new MultiModelPdfDocumentJob(
                    documentKey: activeDoc.DocumentKey,
                    documentTitle: activeDoc.DocumentTitle,
                    origin: activeDoc.Origin,
                    storage: activeDoc.Storage,
                    printSetName: "CD Ordered Set",
                    pdfSetupId: MultiModelPdfSetupOption.DefaultSetupId,
                    fileMode: MultiModelPdfFileMode.CombinedPerDocument,
                    outputFolder: outFolder,
                    outputFileToken: "KeepOnLocked");

                lockedOutcome = adapter.ExportDocument(lockedJob);
            }

            Assert.IsFalse(lockedOutcome.Succeeded, "Expected failure when destination PDF is locked by another process.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(lockedOutcome.ErrorMessage));
            CollectionAssert.AreEqual(sentinelLockedBytes, File.ReadAllBytes(lockedTargetPdf));
        }

        [Test]
        public void ExportDocument_WhenDocumentIsModifiable_ReturnsFailureCleanly()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedExportFixtureSuite(doc);

            var adapter = new RevitMultiModelPdfExportAdapter(doc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();
            MultiModelPdfDocumentSnapshot activeDoc = snapshot.Documents.Single();

            var job = new MultiModelPdfDocumentJob(
                documentKey: activeDoc.DocumentKey,
                documentTitle: activeDoc.DocumentTitle,
                origin: activeDoc.Origin,
                storage: activeDoc.Storage,
                printSetName: "CD Ordered Set",
                pdfSetupId: MultiModelPdfSetupOption.DefaultSetupId,
                fileMode: MultiModelPdfFileMode.CombinedPerDocument,
                outputFolder: Path.Combine(CurrentTestTempDirectory, "Out"),
                outputFileToken: "ModifiableGuard");

            using (Transaction tx = doc.CreateTransaction("Open Modifiable Transaction", FailurePipelines.ObserveOnly()))
            {
                tx.Start();
                Assert.IsTrue(doc.IsModifiable);

                MultiModelPdfDocumentOutcome outcome = adapter.ExportDocument(job);
                Assert.IsFalse(outcome.Succeeded);
                Assert.IsTrue(outcome.ErrorMessage!.Contains("open transaction"));

                tx.RollBack();
            }
        }
    }
}
