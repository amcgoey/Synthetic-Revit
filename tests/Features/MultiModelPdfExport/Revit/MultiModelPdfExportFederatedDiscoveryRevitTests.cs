using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.MultiModelPdfExport.Adapters;
using Synthetic.Features.MultiModelPdfExport.Models;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.MultiModelPdfExport
{
    /// <summary>
    /// Live Revit isolated-document tests for federated link session discovery, nested-link exclusion,
    /// unloaded-link surfacing, and precedence deduplication via <see cref="RevitMultiModelPdfExportAdapter"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class MultiModelPdfExportFederatedDiscoveryRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void CaptureSessionSnapshot_FederatedSession_ExcludesNestedSurfacesUnloadedAndDeduplicatesByPrecedence()
        {
            string linksDir = Path.Combine(CurrentTestTempDirectory, "FedLinks");
            Directory.CreateDirectory(linksDir);

            // 1. Nested link model (attached inside LoadedLocalLink so IsNestedLink == true in Host)
            string nestedPath = Path.Combine(linksDir, "NestedChild.rvt");
            Document nestedDoc = OpenIsolatedTestTemplateCopy(targetFileName: "NestedSeed.rvt");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(nestedDoc, "N-101", "NESTED SHEET", "Shared Set");
            nestedDoc.SaveAs(nestedPath, new SaveAsOptions { OverwriteExistingFile = true });
            nestedDoc.Close(false);

            // 2. Loaded local non-workshared link (attaches NestedChild)
            string localLinkPath = Path.Combine(linksDir, "LoadedLocalLink.rvt");
            Document localLinkDoc = OpenIsolatedTestTemplateCopy(targetFileName: "LoadedLocalSeed.rvt");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(localLinkDoc, "LL-101", "LOCAL LINK SHEET", "Shared Set");
            localLinkDoc.ExecuteTransaction("Attach Nested Link", FailurePipelines.ObserveOnly(), () =>
            {
                ModelPath nestedMp = ModelPathUtils.ConvertUserVisiblePathToModelPath(nestedPath);
                LinkLoadResult nestedRes = RevitLinkType.Create(localLinkDoc, nestedMp, new RevitLinkOptions(false));
                RevitLinkInstance.Create(localLinkDoc, nestedRes.ElementId);
                var nestedType = (RevitLinkType)localLinkDoc.GetElement(nestedRes.ElementId);
                nestedType.AttachmentType = AttachmentType.Attachment;
            });
            localLinkDoc.SaveAs(localLinkPath, new SaveAsOptions { OverwriteExistingFile = true });
            localLinkDoc.Close(false);

            // 3. Loaded workshared central link (placed twice to verify GetTypeId grouping)
            string centralLinkPath = Path.Combine(linksDir, "WorksharedLinkCentral.rvt");
            Document centralSeed = OpenIsolatedTestTemplateCopy(targetFileName: "WorksharedSeed.rvt");
            Assert.IsTrue(centralSeed.CanEnableWorksharing());
            centralSeed.EnableWorksharing("Shared Levels and Grids", "Workset1");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(centralSeed, "WS-101", "WORKSHARED LINK SHEET", "Shared Set");
            var saveCentralOpts = new SaveAsOptions { OverwriteExistingFile = true };
            saveCentralOpts.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true });
            centralSeed.SaveAs(centralLinkPath, saveCentralOpts);
            centralSeed.Close(false);

            // 4. Overlapping workshared central (both linked in host AND open as a standalone local replica tab)
            string overlapCentralPath = Path.Combine(linksDir, "OverlapModel.rvt");
            Document overlapSeed = OpenIsolatedTestTemplateCopy(targetFileName: "OverlapSeed.rvt");
            overlapSeed.EnableWorksharing("Shared Levels and Grids", "Workset1");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(overlapSeed, "OV-101", "OVERLAP SHEET", "Shared Set");
            overlapSeed.SaveAs(overlapCentralPath, saveCentralOpts);
            overlapSeed.Close(false);

            string overlapLocalCopyPath = Path.Combine(CurrentTestTempDirectory, "OverlapLocalTab.rvt");
            WorksharingUtils.CreateNewLocal(
                ModelPathUtils.ConvertUserVisiblePathToModelPath(overlapCentralPath),
                ModelPathUtils.ConvertUserVisiblePathToModelPath(overlapLocalCopyPath));
            Document overlapOpenTab = TrackDocument(App.OpenDocumentFile(overlapLocalCopyPath));

            // 5. Unloaded local link
            string unloadedPath = Path.Combine(linksDir, "UnloadedSite.rvt");
            Document unloadedSeed = OpenIsolatedTestTemplateCopy(targetFileName: "UnloadedSeed.rvt");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(unloadedSeed, "UL-101", "UNLOADED SHEET", "Shared Set");
            unloadedSeed.SaveAs(unloadedPath, new SaveAsOptions { OverwriteExistingFile = true });
            unloadedSeed.Close(false);

            // 6. Active Host document
            string hostPath = Path.Combine(CurrentTestTempDirectory, "FederatedHost.rvt");
            Document hostSeed = OpenIsolatedTestTemplateCopy(targetFileName: "FederatedHostSeed.rvt");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(hostSeed, "H-101", "HOST SHEET", "Shared Set");
            ElementId unloadedTypeId = ElementId.InvalidElementId;
            hostSeed.ExecuteTransaction("Link Federated Models", FailurePipelines.ObserveOnly(), () =>
            {
                LinkLoadResult localRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(localLinkPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, localRes.ElementId);

                LinkLoadResult wsRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(centralLinkPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, wsRes.ElementId);
                RevitLinkInstance.Create(hostSeed, wsRes.ElementId); // Second instance of same type

                LinkLoadResult overlapRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(overlapCentralPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, overlapRes.ElementId);

                LinkLoadResult unloadedRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(unloadedPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, unloadedRes.ElementId);
                unloadedTypeId = unloadedRes.ElementId;
            });

            var unloadedType = (RevitLinkType)hostSeed.GetElement(unloadedTypeId);
            unloadedType.Unload(null);
            hostSeed.SaveAs(hostPath, new SaveAsOptions { OverwriteExistingFile = true });
            hostSeed.Close(false);

            Document hostDoc = TrackDocument(App.OpenDocumentFile(hostPath));
            int docsBefore = App.Documents.Size;

            var adapter = new RevitMultiModelPdfExportAdapter(hostDoc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();

            Assert.AreEqual(docsBefore, App.Documents.Size, "CaptureSessionSnapshot must not open or close Revit documents.");
            Assert.IsFalse(hostDoc.IsModified, "CaptureSessionSnapshot must leave host document unmodified.");

            // Verify nested link exclusion
            Assert.IsFalse(
                snapshot.Documents.Any(d => d.DocumentTitle.IndexOf("NestedChild", StringComparison.OrdinalIgnoreCase) >= 0),
                "Nested links (RevitLinkType.IsNestedLink) must be excluded from discovery.");

            // Verify exact Active -> Linked -> OpenStandalone ordering and deduplication (Active + 3 Linked + 1 OpenStandalone = 5)
            Assert.AreEqual(5, snapshot.Documents.Count, "Expected Active + 3 top-level Linked (2 loaded + 1 unloaded) + 1 deduplicated OpenStandalone.");
            Assert.AreEqual(MultiModelPdfDocumentOrigin.Active, snapshot.Documents[0].Origin);
            Assert.AreEqual(MultiModelPdfDocumentOrigin.Linked, snapshot.Documents[1].Origin);
            Assert.AreEqual(MultiModelPdfDocumentOrigin.Linked, snapshot.Documents[2].Origin);
            Assert.AreEqual(MultiModelPdfDocumentOrigin.Linked, snapshot.Documents[3].Origin);
            Assert.AreEqual(MultiModelPdfDocumentOrigin.OpenStandalone, snapshot.Documents[4].Origin);

            // Overlapping model must appear ONLY as OpenStandalone (Active > OpenStandalone > Linked)
            MultiModelPdfDocumentSnapshot overlapSnap = snapshot.Documents[4];
            Assert.AreEqual(MultiModelPdfDocumentOrigin.OpenStandalone, overlapSnap.Origin);
            Assert.IsFalse(overlapSnap.IsUnloadedLink);
            Assert.IsTrue(overlapSnap.PrintSets.Any(ps => ps.Name == "Shared Set" && ps.PrintableViewCount == 1));
            Assert.IsFalse(
                snapshot.Documents.Any(d => d.Origin == MultiModelPdfDocumentOrigin.Linked &&
                                            d.DocumentTitle.IndexOf("Overlap", StringComparison.OrdinalIgnoreCase) >= 0),
                "Overlapping linked model must be deduplicated in favor of OpenStandalone.");

            // Loaded links have harvested Print Sets
            MultiModelPdfDocumentSnapshot localLinkSnap = snapshot.Documents
                .Single(d => d.Origin == MultiModelPdfDocumentOrigin.Linked && d.DocumentTitle.IndexOf("LoadedLocalLink", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.IsFalse(localLinkSnap.IsUnloadedLink);
            Assert.AreEqual(MultiModelPdfStorageKind.Local, localLinkSnap.Storage);
            Assert.IsTrue(localLinkSnap.PrintSets.Any(ps => ps.Name == "Shared Set" && ps.PrintableViewCount == 1));

            MultiModelPdfDocumentSnapshot wsLinkSnap = snapshot.Documents
                .Single(d => d.Origin == MultiModelPdfDocumentOrigin.Linked && d.DocumentTitle.IndexOf("WorksharedLinkCentral", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.IsFalse(wsLinkSnap.IsUnloadedLink);
            Assert.AreEqual(MultiModelPdfStorageKind.Workshared, wsLinkSnap.Storage);
            Assert.IsTrue(wsLinkSnap.PrintSets.Any(ps => ps.Name == "Shared Set" && ps.PrintableViewCount == 1));

            // Unloaded link surfaced with IsUnloadedLink = true and empty PrintSets
            MultiModelPdfDocumentSnapshot unloadedSnap = snapshot.Documents
                .Single(d => d.Origin == MultiModelPdfDocumentOrigin.Linked && d.IsUnloadedLink);
            Assert.IsTrue(unloadedSnap.DocumentTitle.IndexOf("UnloadedSite", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.IsEmpty(unloadedSnap.PrintSets);

            Assert.IsTrue(overlapOpenTab.IsValidObject);
        }
    }
}
