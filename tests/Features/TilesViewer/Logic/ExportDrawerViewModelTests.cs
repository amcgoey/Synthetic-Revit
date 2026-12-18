using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Platform.Camera;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class ExportDrawerViewModelTests
    {
        [Test]
        public void Presets_UpdateDimensionsAndDisableEditingAndSafeFrameInViewportMode()
        {
            var sent = new List<SetSafeFramePayload>();
            var vm = new ExportDrawerViewModel(p => sent.Add(p));

            Assert.AreEqual(ExportResolutionPreset.FullHd, vm.SelectedPreset);
            Assert.AreEqual(1920, vm.WidthPx);
            Assert.AreEqual(1080, vm.HeightPx);
            Assert.IsTrue(vm.AreDimensionsEditable);
            Assert.IsTrue(vm.CanShowSafeFrame);
            Assert.IsTrue(vm.LockAspectRatio);
            Assert.IsFalse(vm.ShowSafeFrame);

            vm.SelectedPreset = ExportResolutionPreset.UltraHd;
            Assert.AreEqual(3840, vm.WidthPx);
            Assert.AreEqual(2160, vm.HeightPx);
            Assert.AreEqual(0, sent.Count);

            vm.ShowSafeFrame = true;
            Assert.AreEqual(1, sent.Count);
            Assert.IsTrue(sent[0].Enabled);
            Assert.AreEqual(3840, sent[0].TargetWidthPx);
            Assert.AreEqual(2160, sent[0].TargetHeightPx);
            Assert.AreEqual(SafeFramePresets.UltraHd, sent[0].Preset);

            vm.SelectedPreset = ExportResolutionPreset.Viewport;
            Assert.IsFalse(vm.AreDimensionsEditable);
            Assert.IsFalse(vm.CanShowSafeFrame);
            StringAssert.Contains("Viewport", vm.SafeFrameToolTip);
            Assert.IsFalse(vm.IsSafeFrameActive);
            Assert.AreEqual(2, sent.Count);
            Assert.IsFalse(sent[1].Enabled);
        }

        [Test]
        public void StickyLockAspectRatio_RemainsInvariantAcrossRepeatedEditsAndBounds()
        {
            var sent = new List<SetSafeFramePayload>();
            var vm = new ExportDrawerViewModel(p => sent.Add(p))
            {
                ShowSafeFrame = true
            };
            sent.Clear();

            // 1920x1080 (16:9). Edit WidthPx to 1000 -> HeightPx = 563, Preset switches to Custom, 1 IPC message
            vm.WidthPx = 1000;
            Assert.AreEqual(ExportResolutionPreset.Custom, vm.SelectedPreset);
            Assert.AreEqual(1000, vm.WidthPx);
            Assert.AreEqual(563, vm.HeightPx);
            Assert.AreEqual(1, sent.Count);

            // Extreme low width: 100 -> clamped to 320, height = round(320 / (16/9)) = 180 < 240
            // So height clamps to 240, and width is re-clamped to round(240 * 16/9) = 427
            vm.WidthPx = 100;
            Assert.AreEqual(240, vm.HeightPx);
            Assert.AreEqual(427, vm.WidthPx);
            Assert.AreEqual(2, sent.Count);

            // Return WidthPx to 1920 -> sticky 16:9 ratio restores exact 1080 (no drift!)
            vm.WidthPx = 1920;
            Assert.AreEqual(1920, vm.WidthPx);
            Assert.AreEqual(1080, vm.HeightPx);

            // Extreme high height: 5000 -> clamped to 4096, width = round(4096 * 16/9) > 4096
            // So width clamps to 4096, height re-clamped to round(4096 / (16/9)) = 2304
            vm.HeightPx = 5000;
            Assert.AreEqual(4096, vm.WidthPx);
            Assert.AreEqual(2304, vm.HeightPx);

            // Unlock aspect ratio -> independent edits
            vm.LockAspectRatio = false;
            vm.WidthPx = 800;
            Assert.AreEqual(800, vm.WidthPx);
            Assert.AreEqual(2304, vm.HeightPx);
        }

        [Test]
        public void LeavingViewport_SeedsAspectLockCleanlyAndPersistsToUserPrefsStore()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ExportDrawerTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string prefsPath = Path.Combine(tempDir, "prefs.json");
                var store = new TilesViewerUserPrefsStore(prefsPath);
                store.Save(new TilesViewerUserPrefs
                {
                    DefaultPreset = ExportResolutionPreset.Viewport,
                    CustomWidthPx = 1600,
                    CustomHeightPx = 900,
                    LockAspectRatio = true,
                    ShowSafeFrame = false
                });

                var sent = new List<SetSafeFramePayload>();
                var vm = new ExportDrawerViewModel(p => sent.Add(p), store);
                Assert.AreEqual(ExportResolutionPreset.Viewport, vm.SelectedPreset);
                Assert.AreEqual(1600, vm.WidthPx);
                Assert.AreEqual(900, vm.HeightPx);

                vm.SelectedPreset = ExportResolutionPreset.Custom;
                vm.WidthPx = 800;
                Assert.AreEqual(800, vm.WidthPx);
                Assert.AreEqual(450, vm.HeightPx);

                TilesViewerUserPrefs reloaded = store.Load();
                Assert.AreEqual(ExportResolutionPreset.Custom, reloaded.DefaultPreset);
                Assert.AreEqual(800, reloaded.CustomWidthPx);
                Assert.AreEqual(450, reloaded.CustomHeightPx);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Test]
        public void BrowseOutputFolderCommand_UpdatesOutputFolderAndCanExportPreconditions()
        {
            var sent = new List<SetSafeFramePayload>();
            string? pickedFolder = @"C:\Temp\Renders";
            var vm = new ExportDrawerViewModel(
                p => sent.Add(p),
                browseOutputFolder: () => pickedFolder);

            vm.OutputFolder = string.Empty;
            vm.UpdateExportPreconditions(
                isCoordinatorExporting: false,
                isRevitBusy: false,
                isHostInitialized: true,
                isHostFaulted: false,
                hasLoadedModel: true);
            Assert.IsFalse(vm.CanExport);

            vm.BrowseOutputFolderCommand.Execute(null);
            Assert.AreEqual(@"C:\Temp\Renders", vm.OutputFolder);
            Assert.IsTrue(vm.CanExport);

            vm.SetIsExporting(true);
            Assert.IsFalse(vm.CanExport);

            vm.SetIsExporting(false);
            vm.UpdateExportPreconditions(
                isCoordinatorExporting: true,
                isRevitBusy: false,
                isHostInitialized: true,
                isHostFaulted: false,
                hasLoadedModel: true);
            Assert.IsFalse(vm.CanExport);
        }

        [Test]
        public void SyncActiveView_LoadsConfiguredSidecarFraming_AndFallsBackCleanlyForUnconfiguredAndMalformed()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ExportDrawerSidecarTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new TilesViewerUserPrefsStore(Path.Combine(tempDir, "prefs.json"));
                store.Save(new TilesViewerUserPrefs
                {
                    DefaultPreset = ExportResolutionPreset.FullHd,
                    CustomWidthPx = 1920,
                    CustomHeightPx = 1080,
                    LockAspectRatio = true,
                    ShowSafeFrame = true
                });

                var sent = new List<SetSafeFramePayload>();
                var vm = new ExportDrawerViewModel(p => sent.Add(p), store);

                var cameraContext = new CameraViewsAndSidecarsOutcome
                {
                    Succeeded = true,
                    StorageState = ViewCameraSidecarStorageState.Valid,
                    SidecarStore = new ViewCameraSidecarStore
                    {
                        SchemaVersion = 1,
                        StoredSchemaVersion = 1
                    }
                };
                cameraContext.SidecarStore.Sidecars["view-configured"] = new ViewCameraSidecar
                {
                    Extensions =
                    {
                        [ViewsDrawerViewModel.TilesViewerExtensionKey] =
                            TilesViewerExportFramingSerializer.Serialize(
                                new TilesViewerExportFraming(ExportResolutionPreset.Custom, 2560, 1440, false))
                    }
                };
                cameraContext.SidecarStore.Sidecars["view-malformed"] = new ViewCameraSidecar
                {
                    Extensions =
                    {
                        [ViewsDrawerViewModel.TilesViewerExtensionKey] = "{not-valid-json"
                    }
                };

                vm.ApplyCameraContext(cameraContext);
                sent.Clear();

                // Configured view loads sidecar framing and updates Safe Frame
                vm.SyncActiveView("view-configured");
                Assert.IsFalse(vm.IsAdHocMode);
                Assert.IsFalse(vm.HasUnsavedFramingChanges);
                Assert.AreEqual(ExportResolutionPreset.Custom, vm.SelectedPreset);
                Assert.AreEqual(2560, vm.WidthPx);
                Assert.AreEqual(1440, vm.HeightPx);
                Assert.IsFalse(vm.LockAspectRatio);
                Assert.AreEqual(1, sent.Count);
                Assert.AreEqual(2560, sent[0].TargetWidthPx);
                Assert.AreEqual(1440, sent[0].TargetHeightPx);

                // Unconfigured view falls back to UserPrefs without marking dirty
                vm.SyncActiveView("view-unconfigured");
                Assert.IsFalse(vm.HasUnsavedFramingChanges);
                Assert.AreEqual(ExportResolutionPreset.FullHd, vm.SelectedPreset);
                Assert.AreEqual(1920, vm.WidthPx);
                Assert.AreEqual(1080, vm.HeightPx);
                Assert.IsTrue(vm.LockAspectRatio);

                // Malformed view degrades to UserPrefs without marking dirty
                vm.SyncActiveView("view-malformed");
                Assert.IsFalse(vm.HasUnsavedFramingChanges);
                Assert.AreEqual(ExportResolutionPreset.FullHd, vm.SelectedPreset);
                Assert.AreEqual(1920, vm.WidthPx);
                Assert.AreEqual(1080, vm.HeightPx);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Test]
        public void PerViewFramingDrafts_SurviveViewSwitches_DoNotPolluteUserPrefs_AndResetUpdatesSafeFrame()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ExportDrawerDraftTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new TilesViewerUserPrefsStore(Path.Combine(tempDir, "prefs.json"));
                store.Save(new TilesViewerUserPrefs
                {
                    DefaultPreset = ExportResolutionPreset.FullHd,
                    CustomWidthPx = 1920,
                    CustomHeightPx = 1080,
                    LockAspectRatio = true,
                    ShowSafeFrame = true
                });

                var sent = new List<SetSafeFramePayload>();
                var vm = new ExportDrawerViewModel(p => sent.Add(p), store);
                vm.SyncActiveView("view-a");
                sent.Clear();

                // Edit view-a framing -> draft created, UserPrefs framing untouched
                vm.SelectedPreset = ExportResolutionPreset.UltraHd;
                Assert.IsTrue(vm.HasUnsavedFramingChanges);
                Assert.IsTrue(vm.HasActiveViewFramingChanges);
                Assert.AreEqual(ExportResolutionPreset.FullHd, store.Load().DefaultPreset);
                Assert.AreEqual(1, sent.Count);
                Assert.AreEqual(3840, sent[0].TargetWidthPx);

                // Switch to view-b -> view-b uses fallback, view-a draft preserved
                vm.SyncActiveView("view-b");
                Assert.AreEqual(ExportResolutionPreset.FullHd, vm.SelectedPreset);
                Assert.IsFalse(vm.HasActiveViewFramingChanges);
                Assert.IsTrue(vm.HasUnsavedFramingChanges);

                // Switch back to view-a -> draft restored
                vm.SyncActiveView("view-a");
                Assert.AreEqual(ExportResolutionPreset.UltraHd, vm.SelectedPreset);
                Assert.IsTrue(vm.HasActiveViewFramingChanges);

                // Reset to View -> reverts view-a framing and updates Safe Frame
                sent.Clear();
                Assert.IsTrue(vm.CanResetFramingToView);
                vm.ResetFramingToViewCommand.Execute(null);
                Assert.AreEqual(ExportResolutionPreset.FullHd, vm.SelectedPreset);
                Assert.AreEqual(1920, vm.WidthPx);
                Assert.AreEqual(1080, vm.HeightPx);
                Assert.IsFalse(vm.HasUnsavedFramingChanges);
                Assert.IsFalse(vm.HasActiveViewFramingChanges);
                Assert.AreEqual(1, sent.Count);
                Assert.AreEqual(1920, sent[0].TargetWidthPx);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Test]
        public void SaveAndResetFramingCommands_DisabledInAdHoc_ReadOnlySchema_AndBusyOrExporting()
        {
            var sent = new List<SetSafeFramePayload>();
            var vm = new ExportDrawerViewModel(
                p => sent.Add(p),
                saveFramingToViewAsync: () => Task.FromResult(true),
                resetFramingToView: null);

            // AdHoc mode -> disabled
            Assert.IsTrue(vm.IsAdHocMode);
            Assert.IsFalse(vm.CanSaveFramingToView);
            Assert.IsFalse(vm.CanResetFramingToView);
            Assert.IsFalse(vm.SaveFramingToViewCommand.CanExecute(null));
            Assert.IsFalse(vm.ResetFramingToViewCommand.CanExecute(null));

            // Select saved view + create framing draft -> enabled
            vm.SyncActiveView("view-1");
            vm.SelectedPreset = ExportResolutionPreset.UltraHd;
            Assert.IsTrue(vm.CanSaveFramingToView);
            Assert.IsTrue(vm.CanResetFramingToView);

            // Read-only schema -> both disabled
            vm.SetReadOnlySchema(true);
            Assert.IsFalse(vm.CanSaveFramingToView);
            Assert.IsFalse(vm.CanResetFramingToView);
            Assert.IsFalse(vm.ShowUnsavedFramingIndicator);
            vm.SetReadOnlySchema(false);
            Assert.IsTrue(vm.CanSaveFramingToView);
            Assert.IsTrue(vm.CanResetFramingToView);

            // Active capture -> both disabled
            vm.SetIsExporting(true);
            Assert.IsFalse(vm.CanSaveFramingToView);
            Assert.IsFalse(vm.CanResetFramingToView);
            vm.SetIsExporting(false);

            // Active operation -> both disabled
            vm.SetOperationBusy(true);
            Assert.IsFalse(vm.CanSaveFramingToView);
            Assert.IsFalse(vm.CanResetFramingToView);
            vm.SetOperationBusy(false);
            Assert.IsTrue(vm.CanSaveFramingToView);
            Assert.IsTrue(vm.CanResetFramingToView);
        }

        [Test]
        public void OutputFolderSetter_DoesNotPersist_WhileBrowseCommandPersists()
        {
            var sent = new List<SetSafeFramePayload>();
            var store = new FakeUserPrefsStore(new TilesViewerUserPrefs
            {
                LastOutputFolder = @"C:\Initial"
            });
            var vm = new ExportDrawerViewModel(
                p => sent.Add(p),
                userPrefsStore: store,
                browseOutputFolder: () => @"C:\Browsed");

            vm.OutputFolder = @"C:\Typed";
            Assert.AreEqual(0, store.SaveCount);
            Assert.AreEqual(@"C:\Initial", store.Load().LastOutputFolder);

            vm.BrowseOutputFolderCommand.Execute(null);
            Assert.AreEqual(1, store.SaveCount);
            Assert.AreEqual(@"C:\Browsed", store.Load().LastOutputFolder);
        }

        private sealed class FakeUserPrefsStore : ITilesViewerUserPrefsStore
        {
            private TilesViewerUserPrefs _prefs;

            public FakeUserPrefsStore(TilesViewerUserPrefs initialPrefs)
            {
                _prefs = initialPrefs;
            }

            public int SaveCount { get; private set; }

            public TilesViewerUserPrefs Load() => new TilesViewerUserPrefs
            {
                LastOutputFolder = _prefs.LastOutputFolder,
                DefaultPreset = _prefs.DefaultPreset,
                CustomWidthPx = _prefs.CustomWidthPx,
                CustomHeightPx = _prefs.CustomHeightPx,
                LockAspectRatio = _prefs.LockAspectRatio,
                ShowSafeFrame = _prefs.ShowSafeFrame
            };

            public bool TrySave(TilesViewerUserPrefs prefs)
            {
                SaveCount++;
                _prefs = prefs;
                return true;
            }
        }
    }
}
