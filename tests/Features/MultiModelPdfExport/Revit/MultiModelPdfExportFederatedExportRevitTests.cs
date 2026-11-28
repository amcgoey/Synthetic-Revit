using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Newtonsoft.Json;
using NUnit.Framework;
using Synthetic.Features.MultiModelPdfExport.Adapters;
using Synthetic.Features.MultiModelPdfExport.Models;
using Synthetic.Features.MultiModelPdfExport.Services;
using Synthetic.Platform.Host;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.MultiModelPdfExport
{
    /// <summary>
    /// Live Revit isolated-document tests for federated linked-model PDF export, toast/warning/dialog suppression,
    /// host Undo/link preservation, and zero document or temp-directory leaks via <see cref="RevitMultiModelPdfExportAdapter"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class MultiModelPdfExportFederatedExportRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ExportDocument_FederatedBatch_CreatesPdfs_SuppressesToastsRoomsAndDialogs_PreservesLinksUndoAndZeroLeaks()
        {
            string linksDir = Path.Combine(CurrentTestTempDirectory, "BatchLinks");
            Directory.CreateDirectory(linksDir);

            string missingRefPath = Path.Combine(linksDir, "MissingChildRef.rvt");
            Document missingRefDoc = OpenIsolatedTestTemplateCopy(targetFileName: "MissingRefSeed.rvt");
            missingRefDoc.SaveAs(missingRefPath, new SaveAsOptions { OverwriteExistingFile = true });
            missingRefDoc.Close(false);

            string driftedSettingsJson = Path.Combine(CurrentTestTempDirectory, "DriftedLinkSync.json");
            File.WriteAllText(driftedSettingsJson, JsonConvert.SerializeObject(new Dictionary<string, object>
            {
                { "Standards", new { StandardsFilePath = @"C:\Standards\federated-drift.json" } }
            }));

            // 1. Loaded local link containing:
            //    - drifted SyncSettings (would spawn SyncToastNotification without suppression),
            //    - missing overlay child ref (fires TaskDialog_Unresolved_References on open),
            //    - unenclosed Room on a FloorPlan placed on sheet (exercises RoomNotEnclosed* suppression).
            string localLinkPath = Path.Combine(linksDir, "LocalWithRoomsAndRefs.rvt");
            Document localSeed = OpenIsolatedTestTemplateCopy(targetFileName: "LocalLinkSeed.rvt");
            SeedSimpleSheetAndSetWithUnenclosedRoom(localSeed, "L-101", "LOCAL ROOM SHEET", "Batch Set");
            localSeed.ExecuteTransaction("Seed SyncSettings and Overlay Link", FailurePipelines.ObserveOnly(), () =>
            {
                SettingsManager.Save(localSeed, new SyncSettings { LinkedFilePath = driftedSettingsJson });
                LinkLoadResult missingRes = RevitLinkType.Create(
                    localSeed,
                    ModelPathUtils.ConvertUserVisiblePathToModelPath(missingRefPath),
                    new RevitLinkOptions(false));
                RevitLinkInstance.Create(localSeed, missingRes.ElementId);
                var missingType = (RevitLinkType)localSeed.GetElement(missingRes.ElementId);
                missingType.AttachmentType = AttachmentType.Overlay;
            });
            localSeed.SaveAs(localLinkPath, new SaveAsOptions { OverwriteExistingFile = true });
            localSeed.Close(false);
            SettingsManager.ClearCache();

            // Delete MissingChildRef.rvt from disk so opening LocalWithRoomsAndRefs standalone triggers TaskDialog_Unresolved_References
            File.Delete(missingRefPath);

            // 2. Loaded workshared central link with drifted SyncSettings
            string wsCentralPath = Path.Combine(linksDir, "WorksharedChildCentral.rvt");
            Document wsSeed = OpenIsolatedTestTemplateCopy(targetFileName: "WorksharedChildSeed.rvt");
            wsSeed.EnableWorksharing("Shared Levels and Grids", "Workset1");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(wsSeed, "W-101", "WORKSHARED SHEET", "Batch Set");
            wsSeed.ExecuteTransaction("Seed WS SyncSettings", FailurePipelines.ObserveOnly(), () =>
            {
                SettingsManager.Save(wsSeed, new SyncSettings { LinkedFilePath = driftedSettingsJson });
            });
            var saveCentralOpts = new SaveAsOptions { OverwriteExistingFile = true };
            saveCentralOpts.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true });
            wsSeed.SaveAs(wsCentralPath, saveCentralOpts);
            wsSeed.Close(false);

            // 3. Overlapping open standalone tab + linked central
            string overlapCentralPath = Path.Combine(linksDir, "OverlapCentralBatch.rvt");
            Document overlapSeed = OpenIsolatedTestTemplateCopy(targetFileName: "OverlapBatchSeed.rvt");
            overlapSeed.EnableWorksharing("Shared Levels and Grids", "Workset1");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(overlapSeed, "O-101", "OVERLAP BATCH SHEET", "Batch Set");
            overlapSeed.SaveAs(overlapCentralPath, saveCentralOpts);
            overlapSeed.Close(false);

            string overlapLocalPath = Path.Combine(CurrentTestTempDirectory, "OverlapLocalBatchTab.rvt");
            WorksharingUtils.CreateNewLocal(
                ModelPathUtils.ConvertUserVisiblePathToModelPath(overlapCentralPath),
                ModelPathUtils.ConvertUserVisiblePathToModelPath(overlapLocalPath));
            Document overlapTab = TrackDocument(App.OpenDocumentFile(overlapLocalPath));

            // 4. Host model linking all 3
            string hostPath = Path.Combine(CurrentTestTempDirectory, "HostBatch.rvt");
            Document hostSeed = OpenIsolatedTestTemplateCopy(targetFileName: "HostBatchSeed.rvt");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(hostSeed, "A-101", "HOST BATCH SHEET", "Batch Set");
            hostSeed.ExecuteTransaction("Link Batch Models", FailurePipelines.ObserveOnly(), () =>
            {
                LinkLoadResult localRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(localLinkPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, localRes.ElementId);

                LinkLoadResult wsRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(wsCentralPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, wsRes.ElementId);

                LinkLoadResult ovRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(overlapCentralPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, ovRes.ElementId);
            });
            hostSeed.SaveAs(hostPath, new SaveAsOptions { OverwriteExistingFile = true });
            hostSeed.Close(false);

            Document hostDoc = TrackDocument(App.OpenDocumentFile(hostPath));
            Assert.IsFalse(hostDoc.IsModified, "Re-opened host document must start clean.");
            DocumentVersion hostVersionBefore = Document.GetDocumentVersion(hostDoc);

            List<RevitLinkType> hostLinkTypes = new FilteredElementCollector(hostDoc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>()
                .Where(lt => !lt.IsNestedLink)
                .ToList();
            List<RevitLinkInstance> hostLinkInstances = new FilteredElementCollector(hostDoc)
                .OfClass(typeof(RevitLinkInstance))
                .WhereElementIsNotElementType()
                .Cast<RevitLinkInstance>()
                .Where(li => hostLinkTypes.Any(lt => lt.Id == li.GetTypeId()))
                .ToList();
            Assert.AreEqual(3, hostLinkTypes.Count);
            Assert.IsTrue(hostLinkTypes.All(lt => lt.GetLinkedFileStatus() == LinkedFileStatus.Loaded));
            Assert.IsTrue(hostLinkInstances.All(li => li.GetLinkDocument() != null && li.GetLinkDocument()!.IsValidObject));

            var adapter = new RevitMultiModelPdfExportAdapter(hostDoc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();

            MultiModelPdfDocumentSnapshot activeSnap = snapshot.Documents.Single(d => d.Origin == MultiModelPdfDocumentOrigin.Active);
            MultiModelPdfDocumentSnapshot localLinkSnap = snapshot.Documents.Single(d => d.Origin == MultiModelPdfDocumentOrigin.Linked && d.Storage == MultiModelPdfStorageKind.Local);
            MultiModelPdfDocumentSnapshot wsLinkSnap = snapshot.Documents.Single(d => d.Origin == MultiModelPdfDocumentOrigin.Linked && d.Storage == MultiModelPdfStorageKind.Workshared);
            MultiModelPdfDocumentSnapshot openTabSnap = snapshot.Documents.Single(d => d.Origin == MultiModelPdfDocumentOrigin.OpenStandalone);

            string outDir = Path.Combine(CurrentTestTempDirectory, "FederatedOut");
            var jobs = new[]
            {
                MultiModelPdfExportRevitTestHelper.CreateJob(activeSnap, "Batch Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outDir, "HostBatch"),
                MultiModelPdfExportRevitTestHelper.CreateJob(localLinkSnap, "Batch Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outDir, "LocalWithRoomsAndRefs"),
                MultiModelPdfExportRevitTestHelper.CreateJob(wsLinkSnap, "Batch Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outDir, "WorksharedChildCentral"),
                MultiModelPdfExportRevitTestHelper.CreateJob(openTabSnap, "Batch Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outDir, "OverlapLocalBatchTab")
            };

            int docsBeforeExport = App.Documents.Size;
            var hostApp = new App();
            EventHandler<DocumentOpenedEventArgs> docOpenedHandler = hostApp.OnDocumentOpen;
            App.DocumentOpened += docOpenedHandler;

            var hostChangedTxNames = new List<string>();
            EventHandler<DocumentChangedEventArgs> docChangedHandler = (_, changedArgs) =>
            {
                Document changedDoc = changedArgs.GetDocument();
                if (changedDoc != null && changedDoc.IsValidObject && changedDoc.Equals(hostDoc))
                {
                    hostChangedTxNames.AddRange(changedArgs.GetTransactionNames());
                }
            };
            App.DocumentChanged += docChangedHandler;

            bool previousSuppressDiskFallback = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;

            int spawnedToastCount = 0;
            MultiModelPdfRunSummary summary;
            try
            {
                var pipeline = new MultiModelPdfExportPipeline(adapter);
                summary = pipeline.Execute(new MultiModelPdfRunRequest(
                    jobs,
                    outDir,
                    MultiModelPdfSetupOption.DefaultSetupId,
                    MultiModelPdfFileMode.CombinedPerDocument));

                if (System.Windows.Application.Current != null)
                {
                    spawnedToastCount = System.Windows.Application.Current.Windows
                        .OfType<Synthetic.Features.SettingsDashboard.Views.SyncToastNotification>()
                        .Count();
                }
            }
            finally
            {
                App.DocumentChanged -= docChangedHandler;
                App.DocumentOpened -= docOpenedHandler;
                SettingsRuntimeOptions.SuppressFirmwideDiskFallback = previousSuppressDiskFallback;
                if (System.Windows.Application.Current != null)
                {
                    foreach (var toast in System.Windows.Application.Current.Windows
                        .OfType<Synthetic.Features.SettingsDashboard.Views.SyncToastNotification>()
                        .ToList())
                    {
                        toast.Close();
                    }
                }
            }

            Assert.AreEqual(0, summary.FailedDocumentCount, string.Join(" | ", summary.Errors));
            Assert.AreEqual(4, summary.CompletedDocumentCount);
            Assert.AreEqual(4, summary.GeneratedCount);

            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(outDir, "HostBatch.pdf"));
            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(outDir, "LocalWithRoomsAndRefs.pdf"));
            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(outDir, "WorksharedChildCentral.pdf"));
            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(outDir, "OverlapLocalBatchTab.pdf"));

            Assert.AreEqual(0, spawnedToastCount, "Background linked-model opens must spawn 0 SyncToastNotification windows.");
            Assert.IsFalse(SettingsRuntimeOptions.SuppressSyncDriftNotifications);
            Assert.AreEqual(0, SettingsRuntimeOptions.SyncDriftSuppressionDepth);

            // Host links remain loaded, host document clean, DocumentVersion untouched, open tab still open, zero doc leaks
            Assert.IsTrue(hostLinkTypes.All(lt => lt.GetLinkedFileStatus() == LinkedFileStatus.Loaded), "Exporting linked models must NEVER unload host RevitLinkTypes.");
            Assert.IsTrue(hostLinkInstances.All(li => li.GetLinkDocument() != null && li.GetLinkDocument()!.IsValidObject), "Host link instances must remain loaded.");
            Assert.IsFalse(hostDoc.IsModified, "Host document must remain clean after linked-model export.");
            Assert.IsEmpty(hostChangedTxNames, "Host document must record zero DocumentChanged transactions or Undo entries during linked-model export.");
            Assert.IsTrue(hostVersionBefore.IsEqual(Document.GetDocumentVersion(hostDoc)), "Host DocumentVersion (VersionGUID + NumberOfSaves) must remain untouched after linked-model export.");
            Assert.IsTrue(overlapTab.IsValidObject, "Open standalone tab must remain open.");
            Assert.AreEqual(docsBeforeExport, App.Documents.Size, "Opened standalone linked documents must all close cleanly without leaking.");
        }

        [Test]
        public void ExportDocument_LinkedModelFailurePaths_NeverLeakOpenedDocsOrTempDirs()
        {
            string linksDir = Path.Combine(CurrentTestTempDirectory, "FailLinks");
            Directory.CreateDirectory(linksDir);

            string localLinkPath = Path.Combine(linksDir, "FailLocalLink.rvt");
            Document localSeed = OpenIsolatedTestTemplateCopy(targetFileName: "FailLocalSeed.rvt");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(localSeed, "FL-101", "FAIL LOCAL SHEET", "Real Set");
            localSeed.SaveAs(localLinkPath, new SaveAsOptions { OverwriteExistingFile = true });
            localSeed.Close(false);

            string unloadedLinkPath = Path.Combine(linksDir, "FailUnloadedLink.rvt");
            Document unloadedSeed = OpenIsolatedTestTemplateCopy(targetFileName: "FailUnloadedSeed.rvt");
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(unloadedSeed, "FU-101", "FAIL UNLOADED SHEET", "Real Set");
            unloadedSeed.SaveAs(unloadedLinkPath, new SaveAsOptions { OverwriteExistingFile = true });
            unloadedSeed.Close(false);

            string hostPath = Path.Combine(CurrentTestTempDirectory, "FailHost.rvt");
            Document hostSeed = OpenIsolatedTestTemplateCopy(targetFileName: "FailHostSeed.rvt");
            ElementId unloadedTypeId = ElementId.InvalidElementId;
            hostSeed.ExecuteTransaction("Link Fail Test Models", FailurePipelines.ObserveOnly(), () =>
            {
                LinkLoadResult localRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(localLinkPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, localRes.ElementId);

                LinkLoadResult unloadedRes = RevitLinkType.Create(hostSeed, ModelPathUtils.ConvertUserVisiblePathToModelPath(unloadedLinkPath), new RevitLinkOptions(false));
                RevitLinkInstance.Create(hostSeed, unloadedRes.ElementId);
                unloadedTypeId = unloadedRes.ElementId;
            });
            ((RevitLinkType)hostSeed.GetElement(unloadedTypeId)).Unload(null);
            hostSeed.SaveAs(hostPath, new SaveAsOptions { OverwriteExistingFile = true });
            hostSeed.Close(false);

            Document hostDoc = TrackDocument(App.OpenDocumentFile(hostPath));
            var adapter = new RevitMultiModelPdfExportAdapter(hostDoc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();

            MultiModelPdfDocumentSnapshot loadedLinkSnap = snapshot.Documents.Single(d => d.Origin == MultiModelPdfDocumentOrigin.Linked && !d.IsUnloadedLink);
            MultiModelPdfDocumentSnapshot unloadedLinkSnap = snapshot.Documents.Single(d => d.Origin == MultiModelPdfDocumentOrigin.Linked && d.IsUnloadedLink);

            int docsBefore = App.Documents.Size;
            string pidScopedLinkCopyPattern = $"SyntheticPdfLinkCopy_{Process.GetCurrentProcess().Id}_*";
            var linkCopyDirsBefore = new HashSet<string>(
                Directory.GetDirectories(Path.GetTempPath(), pidScopedLinkCopyPattern),
                StringComparer.OrdinalIgnoreCase);
            string outDir = Path.Combine(CurrentTestTempDirectory, "FailOut");
            Directory.CreateDirectory(outDir);

            // 1. Missing Print Set on loaded linked model -> closes opened standalone doc in finally
            MultiModelPdfDocumentOutcome missingSetOutcome = adapter.ExportDocument(
                MultiModelPdfExportRevitTestHelper.CreateJob(loadedLinkSnap, "NonExistentSet", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outDir, "FailLocalLink"));
            Assert.IsFalse(missingSetOutcome.Succeeded);
            StringAssert.Contains("NonExistentSet", missingSetOutcome.ErrorMessage!);
            Assert.AreEqual(docsBefore, App.Documents.Size, "Opened linked standalone doc must close when Print Set is missing.");
            Assert.IsEmpty(Directory.GetDirectories(Path.GetTempPath(), pidScopedLinkCopyPattern).Where(d => !linkCopyDirsBefore.Contains(d)).ToList(),
                "Scoped temp link copy directory must be deleted on failure.");
            Assert.IsFalse(SettingsRuntimeOptions.SuppressSyncDriftNotifications);

            // 2. Locked target PDF on loaded linked model -> closes opened standalone doc in finally and preserves sentinel
            string lockedPdfPath = Path.Combine(outDir, "FailLocalLink.pdf");
            byte[] sentinelBytes = Encoding.ASCII.GetBytes("%PDF-1.4 SENTINEL-LINK-LOCKED\n");
            File.WriteAllBytes(lockedPdfPath, sentinelBytes);

            MultiModelPdfDocumentOutcome lockedOutcome;
            using (new FileStream(lockedPdfPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                lockedOutcome = adapter.ExportDocument(
                    MultiModelPdfExportRevitTestHelper.CreateJob(loadedLinkSnap, "Real Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outDir, "FailLocalLink"));
            }

            Assert.IsFalse(lockedOutcome.Succeeded);
            CollectionAssert.AreEqual(sentinelBytes, File.ReadAllBytes(lockedPdfPath));
            Assert.AreEqual(docsBefore, App.Documents.Size, "Opened linked standalone doc must close when target PDF is locked.");
            Assert.IsEmpty(Directory.GetDirectories(Path.GetTempPath(), pidScopedLinkCopyPattern).Where(d => !linkCopyDirsBefore.Contains(d)).ToList(),
                "Scoped temp link copy directory must be deleted when PDF write fails.");
            Assert.IsFalse(SettingsRuntimeOptions.SuppressSyncDriftNotifications);

            // 3. Unloaded link job -> fails cleanly without opening or leaking
            MultiModelPdfDocumentOutcome unloadedOutcome = adapter.ExportDocument(
                MultiModelPdfExportRevitTestHelper.CreateJob(unloadedLinkSnap, "Real Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outDir, "FailUnloadedLink"));
            Assert.IsFalse(unloadedOutcome.Succeeded);
            Assert.AreEqual(docsBefore, App.Documents.Size);
            Assert.IsEmpty(Directory.GetDirectories(Path.GetTempPath(), pidScopedLinkCopyPattern).Where(d => !linkCopyDirsBefore.Contains(d)).ToList(),
                "Scoped temp link copy directory must not remain after unloaded link failure.");
            Assert.IsFalse(SettingsRuntimeOptions.SuppressSyncDriftNotifications);
        }

        private static void SeedSimpleSheetAndSetWithUnenclosedRoom(Document doc, string sheetNumber, string sheetName, string printSetName)
        {
            CompositeFailuresPreprocessor roomWarningSuppressor = new FailurePipelineBuilder()
                .OnFailure(BuiltInFailures.RoomFailures.RoomNotEnclosed)
                .Build();

            doc.ExecuteTransaction("Seed Sheet With Unenclosed Room and Print Set", roomWarningSuppressor, () =>
            {
                Level level = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .OrderBy(l => l.Elevation)
                    .First();

                ElementId planTypeId = doc.GetDefaultElementTypeId(ElementTypeGroup.ViewTypeFloorPlan);
                if (planTypeId == ElementId.InvalidElementId)
                {
                    planTypeId = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vft => vft.ViewFamily == ViewFamily.FloorPlan)
                        .Id;
                }

                ViewPlan plan = ViewPlan.Create(doc, planTypeId, level.Id);
                plan.Name = "PLAN WITH UNENCLOSED ROOM";
                plan.DisplayStyle = DisplayStyle.Shading;

                // Create an unenclosed room on the plan's level (triggers RoomNotEnclosed warning on commit/export)
                doc.Create.NewRoom(level, new UV(0, 0));

                ElementId titleBlockId = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .WhereElementIsElementType()
                    .FirstElementId() ?? ElementId.InvalidElementId;

                ViewSheet sheet = ViewSheet.Create(doc, titleBlockId);
                sheet.SheetNumber = sheetNumber;
                sheet.Name = sheetName;
                if (Viewport.CanAddViewToSheet(doc, sheet.Id, plan.Id))
                {
                    Viewport.Create(doc, sheet.Id, plan.Id, XYZ.Zero);
                }

                PrintManager pm = doc.PrintManager;
                pm.PrintRange = PrintRange.Select;
                pm.Apply();
                ViewSheetSetting setting = pm.ViewSheetSetting;
                var viewSet = new ViewSet();
                viewSet.Insert(sheet);
                setting.CurrentViewSheetSet = setting.InSession;
                setting.CurrentViewSheetSet.Views = viewSet;
                Assert.IsTrue(setting.SaveAs(printSetName), $"Failed to save Print Set '{printSetName}'.");
            });
        }
    }
}
