using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.GoogleMaps;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class ViewsDrawerTests
    {
        private sealed class FakeGoogleMapsConfigProvider : IGoogleMapsConfigProvider
        {
            public GoogleMapsRuntimeConfig Config { get; set; } = new GoogleMapsRuntimeConfig(
                "AIzaFakeKey1234567890",
                GoogleMapsConfigSource.EnvironmentVariable);

            public GoogleMapsRuntimeConfig GetConfig() => Config;
            public void InvalidateCache() { }
        }

        private sealed class RejectingDispatcher : ICoalescedRevitDispatcher<IRevitTilesViewerAdapter>
        {
            private readonly IRevitTilesViewerAdapter _inner;
            private bool _rejectBundledExport;

            public RejectingDispatcher(IRevitTilesViewerAdapter inner)
            {
                _inner = inner;
            }

            public bool RejectNextRejectIfBusy
            {
                get => _rejectBundledExport;
                set => _rejectBundledExport = value;
            }

            public bool IsBusy => false;
            public event EventHandler? IsBusyChanged;

            public void CancelCurrent()
            {
                IsBusyChanged?.Invoke(this, EventArgs.Empty);
            }

            public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<IRevitTilesViewerAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                if (mode == RevitDispatchMode.RejectIfBusy && _rejectBundledExport)
                {
                    _rejectBundledExport = false;
                    return Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(DispatchStatus.BusyRejected));
                }

                TOutcome result = operation(_inner, request, CancellationToken.None, progress);
                return Task.FromResult(RevitDispatchOutcome<TOutcome>.Succeeded(result));
            }
        }

        private sealed class DeferredCameraReadDispatcher : ICoalescedRevitDispatcher<IRevitTilesViewerAdapter>
        {
            private readonly IRevitTilesViewerAdapter _inner;

            public DeferredCameraReadDispatcher(IRevitTilesViewerAdapter inner)
            {
                _inner = inner;
            }

            public bool DeferCameraSnapshotReads { get; set; }
            public List<(Type OutcomeType, RevitDispatchMode Mode)> RecordedDispatches { get; } =
                new List<(Type, RevitDispatchMode)>();
            public List<(Func<CameraSnapshotOutcome> Execute, TaskCompletionSource<RevitDispatchOutcome<CameraSnapshotOutcome>> Tcs)> PendingCameraReads { get; } =
                new List<(Func<CameraSnapshotOutcome>, TaskCompletionSource<RevitDispatchOutcome<CameraSnapshotOutcome>>)>();

            public bool IsBusy => PendingCameraReads.Any(p => !p.Tcs.Task.IsCompleted);
            public event EventHandler? IsBusyChanged;

            public void CancelCurrent()
            {
                IsBusyChanged?.Invoke(this, EventArgs.Empty);
            }

            public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<IRevitTilesViewerAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                RecordedDispatches.Add((typeof(TOutcome), mode));

                if (DeferCameraSnapshotReads && typeof(TOutcome) == typeof(CameraSnapshotOutcome))
                {
                    var tcs = new TaskCompletionSource<RevitDispatchOutcome<CameraSnapshotOutcome>>();
                    Func<CameraSnapshotOutcome> exec = () =>
                        (CameraSnapshotOutcome)(object)operation(_inner, request, CancellationToken.None, progress)!;
                    PendingCameraReads.Add((exec, tcs));
                    return (Task<RevitDispatchOutcome<TOutcome>>)(object)tcs.Task;
                }

                TOutcome result = operation(_inner, request, CancellationToken.None, progress);
                return Task.FromResult(RevitDispatchOutcome<TOutcome>.Succeeded(result));
            }
        }

        private static TilesViewerDocumentContext BuildContext(
            string? activeViewId,
            GeolocationAnchor? savedAnchor = null,
            params TilesViewerViewOption[] views)
        {
            GeolocationAnchor anchor = savedAnchor ?? new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 0.0,
                GroundElevationAslMeters = 5.0
            };

            return new TilesViewerDocumentContext
            {
                DocumentTitle = "ViewsTestProject.rvt",
                ActiveViewUniqueId = activeViewId,
                EligibleViews = views,
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = anchor,
                    Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
                }
            };
        }

        [Test]
        public void InspectorTabs_DefaultsToLocate_AndSwitchesCleanlyToViews()
        {
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext(null) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());

            Assert.AreEqual(TilesViewerInspectorTab.Locate, coordinator.ActiveInspectorTab);
            Assert.IsTrue(coordinator.IsLocateTabActive);
            Assert.IsFalse(coordinator.IsViewsTabActive);

            coordinator.ActiveInspectorTab = TilesViewerInspectorTab.Views;
            Assert.IsFalse(coordinator.IsLocateTabActive);
            Assert.IsTrue(coordinator.IsViewsTabActive);
        }

        [TestCase("{3D}")]
        [TestCase("{3D - Alice}")]
        public void InitializeSession_OnlyDefault3DExists_KeepsSelectedViewNull_AndAllowsExplicitViewsListSelection(string defaultViewName)
        {
            var default3D = new TilesViewerViewOption(
                "view-default-3d",
                defaultViewName,
                isDefault3D: RevitCameraViewInfo.IsDefault3DViewName(defaultViewName),
                isPerspective: false,
                isActive: true);

            Assert.IsTrue(default3D.IsDefault3D);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-default-3d", null, default3D)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Startup preserves SelectedView == null while listing {3D} / {3D - Username} in Views drawer
            Assert.IsNull(coordinator.SelectedView);
            Assert.IsNull(coordinator.ViewsDrawer.SelectedViewItem);
            Assert.AreEqual(1, coordinator.ViewsDrawer.ViewItems.Count);
            Assert.AreEqual(defaultViewName, coordinator.ViewsDrawer.ViewItems[0].Name);
            Assert.AreEqual("Orthographic", coordinator.ViewsDrawer.ViewItems[0].ProjectionLabel);
            Assert.AreEqual("70°", coordinator.ViewsDrawer.ViewItems[0].HfovDisplayText);
            Assert.IsEmpty(host.SentLoadModels);
            Assert.IsEmpty(host.SentCameras);

            // Explicitly selecting from Views list unifies SelectedView, exports, and sends setCamera
            coordinator.ViewsDrawer.SelectedViewItem = coordinator.ViewsDrawer.ViewItems[0];

            Assert.IsNotNull(coordinator.SelectedView);
            Assert.AreEqual("view-default-3d", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual(1, adapter.BundledSnapshotAndExportCalls.Count);
            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentCameras.Count);
            Assert.AreEqual(ViewerCameraProjections.Orthographic, host.SentCameras[0].Projection);
            Assert.AreEqual(false, host.SentCameras[0].PreservePosition);
        }

        [Test]
        public void UnifiedViewSelection_ToolbarAndViewsDrawerStayInSync_AndRunSingleBundledTurn()
        {
            var perspective = new TilesViewerViewOption("view-persp", "Main Entry", isDefault3D: false, isPerspective: true, isActive: true);
            var ortho = new TilesViewerViewOption("view-ortho", "Axonometric", isDefault3D: false, isPerspective: false, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-persp", null, perspective, ortho)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("view-persp", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-persp", coordinator.ViewsDrawer.SelectedViewItem!.UniqueId);
            Assert.AreEqual("3-Point", coordinator.ViewsDrawer.ActiveProjectionLabel);
            Assert.AreEqual(1, adapter.BundledSnapshotAndExportCalls.Count);
            Assert.AreEqual(1, host.SentCameras.Count);

            // Switch via Views drawer list -> updates top-toolbar SelectedView without double export
            coordinator.ViewsDrawer.SelectedViewItem = coordinator.ViewsDrawer.ViewItems.Single(v => v.UniqueId == "view-ortho");
            Assert.AreEqual("view-ortho", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual(2, adapter.BundledSnapshotAndExportCalls.Count);
            Assert.AreEqual(2, host.SentCameras.Count);
            Assert.AreEqual(ViewerCameraProjections.Orthographic, host.SentCameras[1].Projection);

            // Switch back via top-toolbar SelectedView -> updates ViewsDrawer.SelectedViewItem cleanly
            coordinator.SelectedView = perspective;
            Assert.AreEqual("view-persp", coordinator.ViewsDrawer.SelectedViewItem!.UniqueId);
            Assert.AreEqual(3, adapter.BundledSnapshotAndExportCalls.Count);
            Assert.AreEqual(3, host.SentCameras.Count);
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, host.SentCameras[2].Projection);
        }

        [Test]
        public void SwitchView_OnBusyRejectedOrEmptyGeometry_RevertsToPreviousSelectedView_AndDoesNotSendSetCamera()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Perspective B", isDefault3D: false, isPerspective: true, isActive: false);
            var viewEmpty = new TilesViewerViewOption("view-empty", "Empty View", isDefault3D: false, isPerspective: true, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", null, viewA, viewB, viewEmpty)
            };
            adapter.ExportResultsByViewId["view-empty"] = GlbExportResult.EmptyGeometry();

            var dispatcher = new RejectingDispatcher(adapter);
            var host = new Fake3DTilesViewerHost();

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("view-a", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual(1, host.SentCameras.Count);

            // 1. BusyRejected while switching A -> B reverts both SelectedView and ViewsDrawer to A with no setCamera
            dispatcher.RejectNextRejectIfBusy = true;
            coordinator.SelectedView = viewB;

            Assert.AreEqual("view-a", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-a", coordinator.ViewsDrawer.SelectedViewItem!.UniqueId);
            Assert.AreEqual(1, host.SentCameras.Count, "BusyRejected must not emit setCamera for the rejected view.");

            // 2. EmptyGeometry while switching A -> Empty reverts both SelectedView and ViewsDrawer to A with no setCamera
            coordinator.SelectedView = viewEmpty;

            Assert.AreEqual("view-a", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-a", coordinator.ViewsDrawer.SelectedViewItem!.UniqueId);
            Assert.AreEqual(1, host.SentCameras.Count, "EmptyGeometry must not emit setCamera for the empty view.");
        }

        [Test]
        public void LiveLocateAnchorDraft_AlignsCameraReadImmediatelyWithoutSavingFirst()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Perspective B", isDefault3D: false, isPerspective: true, isActive: false);

            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 0.0,
                GroundElevationAslMeters = 5.0
            };

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", savedAnchor, viewA, viewB)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Edit Locate anchor draft in memory without saving to DataStorage
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 35.0;
            coordinator.LocateDrawer.GroundElevationAslMeters = 22.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsEmpty(adapter.SavedAnchors);

            // Switching to viewB passes the live unsaved Locate GeolocationFrame to the bundled camera read
            coordinator.SelectedView = viewB;

            GeolocationFrame? passedFrame = adapter.BundledSnapshotAndExportCalls.Last().Frame;
            Assert.IsNotNull(passedFrame);
            Assert.AreEqual(35.0, passedFrame!.NetHeadingOffsetDegrees, 1e-9);
            Assert.AreEqual(22.0, passedFrame.GroundElevationAslMeters, 1e-9);

            // Verify the emitted setCamera pose reflects the live draft frame's ENU direction (rotated by TrueNorth)
            EnuDirection expectedForward = passedFrame.RevitInternalDirectionToEnu(0.0, 1.0, -0.15).Normalized();
            SetCameraPayload sent = host.SentCameras.Last();
            Assert.AreEqual(expectedForward.East, sent.Pose.ForwardEnu.East, 1e-9);
            Assert.AreEqual(expectedForward.North, sent.Pose.ForwardEnu.North, 1e-9);
            Assert.AreEqual(expectedForward.Up, sent.Pose.ForwardEnu.Up, 1e-9);
        }

        [Test]
        public void HfovSliderAndMatchRevitAngle_DefaultsTo70Deg_Clamps10To140_EmitsPreservePositionSetCamera_AndRetainsPerViewState()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Perspective B", isDefault3D: false, isPerspective: true, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", null, viewA, viewB)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Enscape default 70 deg HFOV
            Assert.AreEqual(70.0, coordinator.ViewsDrawer.HfovDegrees, 1e-9);
            Assert.IsFalse(coordinator.ViewsDrawer.SyncRevitVfov);
            Assert.IsTrue(coordinator.ViewsDrawer.IsHfovSliderEnabled);
            Assert.AreEqual(70.0, host.SentCameras[0].HfovDeg, 1e-9);
            Assert.AreEqual(ViewerCameraFovModes.Hfov, host.SentCameras[0].FovMode);

            // Adjust HFOV slider -> clamps [10, 140], sends setCamera with preservePosition = true, zero re-export
            int exportsBeforeSlider = adapter.ExportedViewIds.Count;
            coordinator.ViewsDrawer.HfovDegrees = 200.0;
            Assert.AreEqual(140.0, coordinator.ViewsDrawer.HfovDegrees, 1e-9);
            Assert.AreEqual("140°", coordinator.ViewsDrawer.HfovDisplayLabel);
            Assert.AreEqual(exportsBeforeSlider, adapter.ExportedViewIds.Count);
            Assert.AreEqual(2, host.SentCameras.Count);
            Assert.AreEqual(140.0, host.SentCameras[1].HfovDeg, 1e-9);
            Assert.AreEqual(ViewerCameraFovModes.Hfov, host.SentCameras[1].FovMode);
            Assert.AreEqual(true, host.SentCameras[1].PreservePosition);

            coordinator.ViewsDrawer.HfovDegrees = 5.0;
            Assert.AreEqual(10.0, coordinator.ViewsDrawer.HfovDegrees, 1e-9);

            coordinator.ViewsDrawer.HfovDegrees = 88.0;
            Assert.AreEqual(88.0, coordinator.ViewsDrawer.HfovDegrees, 1e-9);

            // Toggle Match Revit View Angle -> disables HFOV slider, sends fovMode = vfov with preservePosition = true
            coordinator.ViewsDrawer.SyncRevitVfov = true;
            Assert.IsFalse(coordinator.ViewsDrawer.IsHfovSliderEnabled);
            Assert.AreEqual("Revit FOV", coordinator.ViewsDrawer.SelectedViewItem!.HfovDisplayText);
            SetCameraPayload vfovPayload = host.SentCameras.Last();
            Assert.AreEqual(ViewerCameraFovModes.Vfov, vfovPayload.FovMode);
            Assert.AreEqual(38.0, vfovPayload.VfovDeg, 1e-9);
            Assert.AreEqual(true, vfovPayload.PreservePosition);

            // Switch to viewB -> viewB starts at default 70° HFOV, then switch back to viewA -> retains 88° & SyncRevitVfov = true
            coordinator.SelectedView = viewB;
            Assert.AreEqual(70.0, coordinator.ViewsDrawer.HfovDegrees, 1e-9);
            Assert.IsFalse(coordinator.ViewsDrawer.SyncRevitVfov);

            coordinator.SelectedView = viewA;
            Assert.AreEqual(88.0, coordinator.ViewsDrawer.HfovDegrees, 1e-9);
            Assert.IsTrue(coordinator.ViewsDrawer.SyncRevitVfov);
            Assert.AreEqual(ViewerCameraFovModes.Vfov, host.SentCameras.Last().FovMode);
            Assert.AreEqual(false, host.SentCameras.Last().PreservePosition);
        }

        [Test]
        public void ProcessFailedCrashReload_ReplaysActiveCameraAfterOnHostInitialized()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-1", null, view)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();

            // Buffered before Ready/Initialized
            Assert.IsEmpty(host.SentCameras);
            host.RaiseReady();
            Assert.IsEmpty(host.SentCameras);
            host.RaiseInitialized();
            Assert.AreEqual(1, host.SentCameras.Count);

            coordinator.ViewsDrawer.HfovDegrees = 95.0;
            Assert.AreEqual(2, host.SentCameras.Count);

            // Crash & reload replays model + latest camera settings (HFOV 95) after Initialized
            host.RaiseProcessFailed("RenderProcessExited");
            host.RaiseReady();
            Assert.AreEqual(2, host.SentCameras.Count, "setCamera must replay on OnHostInitialized, not OnHostReady.");

            host.RaiseInitialized();
            Assert.AreEqual(3, host.SentCameras.Count);
            Assert.AreEqual(95.0, host.SentCameras[2].HfovDeg, 1e-9);
            Assert.AreEqual(false, host.SentCameras[2].PreservePosition);
        }

        [Test]
        public void AutoSyncViewGeometry_DefaultsToTrue_WhenTurnedOff_HopsCameraWithoutReExporting_AndShowsStaleGeometryIndicator()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Axonometric B", isDefault3D: false, isPerspective: false, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", null, viewA, viewB)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            Assert.IsTrue(coordinator.AutoSyncViewGeometry);
            Assert.IsTrue(coordinator.ViewsDrawer.AutoSyncViewGeometry);

            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("view-a", coordinator.LoadedGeometryViewUniqueId);
            Assert.AreEqual("Perspective A", coordinator.LoadedGeometryViewName);
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual(string.Empty, coordinator.StaleGeometryBannerMessage);
            Assert.IsFalse(coordinator.ViewsDrawer.HasStaleGeometryBanner);
            Assert.AreEqual(1, adapter.BundledSnapshotAndExportCalls.Count);
            Assert.AreEqual(1, adapter.ExportedViewIds.Count);
            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentCameras.Count);

            // Toggle Auto-Sync View Geometry Off via ViewsDrawer -> syncs to coordinator without exporting
            coordinator.ViewsDrawer.AutoSyncViewGeometry = false;
            Assert.IsFalse(coordinator.AutoSyncViewGeometry);
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);

            // Switch to viewB with Auto-Sync Off -> camera-only read, no .glb re-export, stale geometry indicator shown
            int readSnapshotCountBefore = adapter.ReadCameraSnapshotCalls.Count;
            coordinator.SelectedView = viewB;

            Assert.AreEqual("view-b", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-b", coordinator.ViewsDrawer.SelectedViewItem!.UniqueId);
            Assert.AreEqual(1, adapter.BundledSnapshotAndExportCalls.Count, "Auto-Sync Off must not invoke bundled export.");
            Assert.AreEqual(1, adapter.ExportedViewIds.Count, "Auto-Sync Off must not export .glb geometry.");
            Assert.AreEqual(1, host.SentLoadModels.Count, "Auto-Sync Off must not send loadModel.");
            Assert.AreEqual(readSnapshotCountBefore + 1, adapter.ReadCameraSnapshotCalls.Count);
            Assert.AreEqual("view-b", adapter.ReadCameraSnapshotCalls.Last().ViewUniqueId);

            Assert.AreEqual(2, host.SentCameras.Count);
            Assert.AreEqual(ViewerCameraProjections.Orthographic, host.SentCameras[1].Projection);
            Assert.AreEqual(false, host.SentCameras[1].PreservePosition);

            Assert.AreEqual("view-a", coordinator.LoadedGeometryViewUniqueId);
            Assert.AreEqual("Perspective A", coordinator.LoadedGeometryViewName);
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.StaleGeometryBannerMessage);
            Assert.IsTrue(coordinator.ViewsDrawer.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.ViewsDrawer.StaleGeometryBannerMessage);

            // Switch back to viewA while Auto-Sync Off -> camera hops back without re-export and clears stale indicator
            coordinator.SelectedView = viewA;

            Assert.AreEqual(1, adapter.ExportedViewIds.Count);
            Assert.AreEqual(3, host.SentCameras.Count);
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, host.SentCameras[2].Projection);
            Assert.AreEqual(false, host.SentCameras[2].PreservePosition);
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual(string.Empty, coordinator.StaleGeometryBannerMessage);
            Assert.IsFalse(coordinator.ViewsDrawer.HasStaleGeometryBanner);
        }

        [Test]
        public void AutoSyncOff_DispatchesCoalesceLatest_AndDropsStaleCameraSnapshotWhenSelectionMovedOn()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Axonometric B", isDefault3D: false, isPerspective: false, isActive: false);
            var viewC = new TilesViewerViewOption("view-c", "Perspective C", isDefault3D: false, isPerspective: true, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", null, viewA, viewB, viewC)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new DeferredCameraReadDispatcher(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, host.SentCameras.Count);

            coordinator.AutoSyncViewGeometry = false;
            dispatcher.DeferCameraSnapshotReads = true;

            // Rapidly hop viewA -> viewB -> viewC before viewB's camera snapshot returns
            coordinator.SelectedView = viewB;
            coordinator.SelectedView = viewC;

            Assert.AreEqual(2, dispatcher.PendingCameraReads.Count);
            Assert.IsTrue(
                dispatcher.RecordedDispatches
                    .Where(d => d.OutcomeType == typeof(CameraSnapshotOutcome))
                    .All(d => d.Mode == RevitDispatchMode.CoalesceLatest),
                "Camera-only hops must dispatch with RevitDispatchMode.CoalesceLatest.");

            // Resolve stale viewB snapshot first -> must be dropped because SelectedView is now viewC
            CameraSnapshotOutcome staleOutcome = dispatcher.PendingCameraReads[0].Execute();
            dispatcher.PendingCameraReads[0].Tcs.SetResult(RevitDispatchOutcome<CameraSnapshotOutcome>.Succeeded(staleOutcome));

            Assert.AreEqual(1, host.SentCameras.Count, "Stale snapshot for view-b must be ignored when SelectedView is view-c.");
            Assert.AreEqual("view-c", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-c", coordinator.ViewsDrawer.SelectedViewItem!.UniqueId);
            Assert.AreEqual("3-Point", coordinator.ViewsDrawer.ActiveProjectionLabel);

            // Resolve current viewC snapshot -> applied immediately
            CameraSnapshotOutcome currentOutcome = dispatcher.PendingCameraReads[1].Execute();
            dispatcher.PendingCameraReads[1].Tcs.SetResult(RevitDispatchOutcome<CameraSnapshotOutcome>.Succeeded(currentOutcome));

            Assert.AreEqual(2, host.SentCameras.Count);
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, host.SentCameras[1].Projection);
            Assert.AreEqual(false, host.SentCameras[1].PreservePosition);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.StaleGeometryBannerMessage);

            // Superseded dispatch outcome must be silently ignored without setting a diagnostic error
            coordinator.SelectedView = viewB;
            Assert.AreEqual(3, dispatcher.PendingCameraReads.Count);
            dispatcher.PendingCameraReads[2].Tcs.SetResult(
                RevitDispatchOutcome<CameraSnapshotOutcome>.Failed(DispatchStatus.Superseded));

            Assert.AreEqual(2, host.SentCameras.Count);
            Assert.AreEqual(string.Empty, coordinator.DiagnosticMessage);
            Assert.AreEqual("view-a", coordinator.LoadedGeometryViewUniqueId);
        }

        [Test]
        public void AutoSyncOff_ManualRefresh_AndToggleAutoSyncOn_ExportActiveViewAndClearStaleIndicator()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Perspective B", isDefault3D: false, isPerspective: true, isActive: false);
            var viewC = new TilesViewerViewOption("view-c", "Axonometric C", isDefault3D: false, isPerspective: false, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", null, viewA, viewB, viewC)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Hop to viewB with Auto-Sync Off -> stale geometry banner appears
            coordinator.AutoSyncViewGeometry = false;
            coordinator.SelectedView = viewB;

            Assert.AreEqual(1, adapter.ExportedViewIds.Count);
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.StaleGeometryBannerMessage);

            // Manual Refresh exports viewB and clears stale indicator while keeping AutoSyncViewGeometry == false
            Assert.IsTrue(coordinator.RefreshCommand.CanExecute(null));
            coordinator.RefreshCommand.Execute(null);

            Assert.AreEqual(2, adapter.ExportedViewIds.Count);
            Assert.AreEqual("view-b", adapter.ExportedViewIds.Last());
            Assert.AreEqual(2, host.SentLoadModels.Count);
            Assert.AreEqual("view-b", coordinator.LoadedGeometryViewUniqueId);
            Assert.AreEqual("Perspective B", coordinator.LoadedGeometryViewName);
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);
            Assert.IsFalse(coordinator.ViewsDrawer.HasStaleGeometryBanner);
            Assert.IsFalse(coordinator.AutoSyncViewGeometry);

            // Hop to viewC with Auto-Sync still Off -> stale indicator shows Perspective B
            coordinator.SelectedView = viewC;
            Assert.AreEqual(2, adapter.ExportedViewIds.Count);
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective B", coordinator.StaleGeometryBannerMessage);

            // Toggling Auto-Sync back On triggers .glb export for viewC and clears stale indicator
            coordinator.ViewsDrawer.AutoSyncViewGeometry = true;

            Assert.IsTrue(coordinator.AutoSyncViewGeometry);
            Assert.AreEqual(3, adapter.ExportedViewIds.Count);
            Assert.AreEqual("view-c", adapter.ExportedViewIds.Last());
            Assert.AreEqual(3, host.SentLoadModels.Count);
            Assert.AreEqual("view-c", coordinator.LoadedGeometryViewUniqueId);
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);
            Assert.IsFalse(coordinator.ViewsDrawer.HasStaleGeometryBanner);

            // Toggling Auto-Sync Off then back On when SelectedView already matches LoadedGeometryView does not re-export
            coordinator.AutoSyncViewGeometry = false;
            coordinator.AutoSyncViewGeometry = true;
            Assert.AreEqual(3, adapter.ExportedViewIds.Count, "No redundant export when SelectedView matches LoadedGeometryViewUniqueId.");
        }

        [Test]
        public void BusyRejectedAndEmptyGeometry_RevertSelectionIndependentlyOfLoadedGeometryView()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Perspective B", isDefault3D: false, isPerspective: true, isActive: false);
            var viewEmpty = new TilesViewerViewOption("view-empty", "Empty View", isDefault3D: false, isPerspective: true, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", null, viewA, viewB, viewEmpty)
            };
            adapter.ExportResultsByViewId["view-empty"] = GlbExportResult.EmptyGeometry();

            var dispatcher = new RejectingDispatcher(adapter);
            var host = new Fake3DTilesViewerHost();

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("view-a", coordinator.LoadedGeometryViewUniqueId);

            // Hop to viewB with Auto-Sync Off -> viewA geometry remains loaded
            coordinator.AutoSyncViewGeometry = false;
            coordinator.SelectedView = viewB;
            Assert.AreEqual("view-b", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-a", coordinator.LoadedGeometryViewUniqueId);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.StaleGeometryBannerMessage);

            // Toggle Auto-Sync On while Revit is busy -> BusyRejected preserves SelectedView == viewB and loaded geometry == viewA
            dispatcher.RejectNextRejectIfBusy = true;
            coordinator.AutoSyncViewGeometry = true;

            Assert.AreEqual("view-b", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-b", coordinator.ViewsDrawer.SelectedViewItem!.UniqueId);
            Assert.AreEqual("view-a", coordinator.LoadedGeometryViewUniqueId);
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.StaleGeometryBannerMessage);

            // With Auto-Sync On, switch viewB -> viewEmpty -> EmptyGeometry reverts to _previousSelectedView (viewB), NOT _lastLoadedView (viewA)
            int camerasBeforeEmpty = host.SentCameras.Count;
            coordinator.SelectedView = viewEmpty;

            Assert.AreEqual("view-b", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-b", coordinator.ViewsDrawer.SelectedViewItem!.UniqueId);
            Assert.AreEqual(camerasBeforeEmpty, host.SentCameras.Count, "EmptyGeometry must not emit setCamera.");
            Assert.AreEqual("view-a", coordinator.LoadedGeometryViewUniqueId);
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.StaleGeometryBannerMessage);

            // Switching from viewB back to viewA while Auto-Sync On sees viewA is already loaded -> camera-only read, no redundant export
            int exportsBeforeReturningToA = adapter.ExportedViewIds.Count;
            coordinator.SelectedView = viewA;

            Assert.AreEqual("view-a", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual(exportsBeforeReturningToA, adapter.ExportedViewIds.Count, "Returning to already-loaded view must not re-export.");
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual(camerasBeforeEmpty + 1, host.SentCameras.Count);

            // With Auto-Sync Off, hop to viewEmpty and manually click Refresh -> EmptyGeometry keeps viewEmpty selected and viewA geometry indicator intact
            coordinator.AutoSyncViewGeometry = false;
            coordinator.SelectedView = viewEmpty;
            Assert.AreEqual("view-empty", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.StaleGeometryBannerMessage);

            coordinator.RefreshSelectedView();
            Assert.AreEqual("view-empty", coordinator.SelectedView!.UniqueId);
            Assert.AreEqual("view-a", coordinator.LoadedGeometryViewUniqueId);
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective A", coordinator.StaleGeometryBannerMessage);
        }

        [Test]
        public void ProjectionOverride_DefaultsToNative_TogglesTwoPointAndOrthographicWithPreservePosition_AndResetsViaMatchRevit()
        {
            var perspective = new TilesViewerViewOption("view-persp", "Main Entry", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-persp", null, perspective)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            int exportsAfterLoad = adapter.ExportedViewIds.Count;

            // Default native Perspective -> 3-Point, no override, HFOV enabled
            Assert.AreEqual(CameraProjectionMode.ThreePoint, drawer.EffectiveProjection);
            Assert.IsTrue(drawer.IsThreePointSelected);
            Assert.IsFalse(drawer.IsTwoPointSelected);
            Assert.IsFalse(drawer.IsOrthographicSelected);
            Assert.IsFalse(drawer.IsProjectionOverridden);
            Assert.IsFalse(drawer.CanResetProjectionToRevit);
            Assert.IsTrue(drawer.IsHfovSliderEnabled);
            Assert.IsTrue(drawer.IsMatchRevitAngleEnabled);
            Assert.AreEqual("70°", drawer.HfovDisplayLabel);
            Assert.IsNull(host.SentCameras[0].IsProjectionOverride);

            // Expected 2-Point entry shift from FakeTilesViewerAdapter's default forward (0, 1, -0.15)
            EnuDirection defaultFwd = new EnuDirection(0.0, 1.0, -0.15).Normalized();
            double expectedPitchShift = Math.Asin(defaultFwd.Up);

            // Toggle to 2-Point -> preservePosition: true, computed verticalShiftRad, leveled horizon, override flag
            drawer.SelectTwoPointCommand.Execute(null);

            Assert.AreEqual(exportsAfterLoad, adapter.ExportedViewIds.Count, "Projection toggle must not trigger .glb re-export.");
            Assert.AreEqual(CameraProjectionMode.TwoPoint, drawer.EffectiveProjection);
            Assert.IsTrue(drawer.IsTwoPointSelected);
            Assert.IsTrue(drawer.IsProjectionOverridden);
            Assert.IsTrue(drawer.CanResetProjectionToRevit);
            Assert.AreEqual("2-Point", drawer.ActiveProjectionLabel);
            Assert.AreEqual("2-Point", drawer.SelectedViewItem!.ProjectionLabel);
            Assert.IsTrue(drawer.IsHfovSliderEnabled);

            SetCameraPayload twoPointPayload = host.SentCameras.Last();
            Assert.AreEqual(ViewerCameraProjections.TwoPoint, twoPointPayload.Projection);
            Assert.AreEqual(true, twoPointPayload.PreservePosition);
            Assert.AreEqual(true, twoPointPayload.IsProjectionOverride);
            Assert.AreEqual(expectedPitchShift, twoPointPayload.VerticalShiftRad, 1e-9);
            Assert.AreEqual(0.0, twoPointPayload.Pose.ForwardEnu.Up, 1e-12);
            Assert.AreEqual(1.0, twoPointPayload.Pose.UpEnu.Up, 1e-12);

            // Toggle to Orthographic -> disables HFOV slider & shows Parallel / width indicator, preservePosition: true
            drawer.SelectOrthographicCommand.Execute(null);

            Assert.AreEqual(CameraProjectionMode.Orthographic, drawer.EffectiveProjection);
            Assert.IsTrue(drawer.IsOrthographicSelected);
            Assert.IsTrue(drawer.IsOrthographicProjection);
            Assert.IsTrue(drawer.IsProjectionOverridden);
            Assert.IsFalse(drawer.IsHfovSliderEnabled);
            Assert.IsFalse(drawer.IsMatchRevitAngleEnabled);
            Assert.That(drawer.HfovDisplayLabel, Does.Contain("Parallel"));
            Assert.That(drawer.HfovDisplayLabel, Does.Contain("50 m"));

            SetCameraPayload orthoPayload = host.SentCameras.Last();
            Assert.AreEqual(ViewerCameraProjections.Orthographic, orthoPayload.Projection);
            Assert.AreEqual(true, orthoPayload.PreservePosition);
            Assert.AreEqual(true, orthoPayload.IsProjectionOverride);
            Assert.AreEqual(50.0, orthoPayload.OrthoWidthMeters, 1e-9);
            Assert.AreEqual(0.0, orthoPayload.VerticalShiftRad, 1e-12);

            // Match Revit resets back to native 3-Point, clears override, re-enables HFOV slider
            drawer.MatchRevitProjectionCommand.Execute(null);

            Assert.AreEqual(CameraProjectionMode.ThreePoint, drawer.EffectiveProjection);
            Assert.IsTrue(drawer.IsThreePointSelected);
            Assert.IsFalse(drawer.IsProjectionOverridden);
            Assert.IsFalse(drawer.CanResetProjectionToRevit);
            Assert.IsTrue(drawer.IsHfovSliderEnabled);
            Assert.IsTrue(drawer.IsMatchRevitAngleEnabled);
            Assert.AreEqual("70°", drawer.HfovDisplayLabel);

            SetCameraPayload resetPayload = host.SentCameras.Last();
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, resetPayload.Projection);
            Assert.AreEqual(true, resetPayload.PreservePosition);
            Assert.IsNull(resetPayload.IsProjectionOverride);
            Assert.AreEqual(0.0, resetPayload.VerticalShiftRad, 1e-12);
        }

        [Test]
        public void NativeOrthographicView_DisablesHfovWithParallelIndicator_OverridesToPerspective_AndRetainsOverrideAcrossViewSwitches()
        {
            var ortho = new TilesViewerViewOption("view-ortho", "Axonometric", isDefault3D: false, isPerspective: false, isActive: true);
            var persp = new TilesViewerViewOption("view-persp", "Entry Perspective", isDefault3D: false, isPerspective: true, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-ortho", null, ortho, persp)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;

            // Native Orthographic -> disabled HFOV slider, Parallel width readout, no override
            Assert.AreEqual(CameraProjectionMode.Orthographic, drawer.EffectiveProjection);
            Assert.IsFalse(drawer.IsProjectionOverridden);
            Assert.IsFalse(drawer.IsHfovSliderEnabled);
            Assert.IsFalse(drawer.IsMatchRevitAngleEnabled);
            Assert.That(drawer.HfovDisplayLabel, Does.Contain("Parallel"));
            Assert.IsNull(host.SentCameras[0].IsProjectionOverride);

            // Override native Orthographic view to 3-Point -> enables HFOV slider and marks override
            drawer.SelectThreePointCommand.Execute(null);
            Assert.AreEqual(CameraProjectionMode.ThreePoint, drawer.EffectiveProjection);
            Assert.IsTrue(drawer.IsProjectionOverridden);
            Assert.IsTrue(drawer.IsHfovSliderEnabled);
            Assert.AreEqual("70°", drawer.HfovDisplayLabel);
            Assert.AreEqual(true, host.SentCameras.Last().PreservePosition);
            Assert.AreEqual(true, host.SentCameras.Last().IsProjectionOverride);

            // Switch to perspective view and back -> retains ortho view's 3-Point override
            coordinator.SelectedView = persp;
            Assert.AreEqual(CameraProjectionMode.ThreePoint, drawer.EffectiveProjection);
            Assert.IsFalse(drawer.IsProjectionOverridden);

            coordinator.SelectedView = ortho;
            Assert.AreEqual(CameraProjectionMode.ThreePoint, drawer.EffectiveProjection);
            Assert.IsTrue(drawer.IsProjectionOverridden);
            Assert.AreEqual(false, host.SentCameras.Last().PreservePosition);
            Assert.AreEqual(true, host.SentCameras.Last().IsProjectionOverride);

            // Match Revit returns ortho view back to native Orthographic
            drawer.MatchRevitProjectionCommand.Execute(null);
            Assert.AreEqual(CameraProjectionMode.Orthographic, drawer.EffectiveProjection);
            Assert.IsFalse(drawer.IsProjectionOverridden);
            Assert.IsFalse(drawer.IsHfovSliderEnabled);
            Assert.That(drawer.HfovDisplayLabel, Does.Contain("Parallel"));
            Assert.IsNull(host.SentCameras.Last().IsProjectionOverride);
        }
    }
}
