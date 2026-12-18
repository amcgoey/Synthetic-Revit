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
            Assert.AreEqual("Parallel", coordinator.ViewsDrawer.ViewItems[0].HfovDisplayText);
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
        public void SunSync_StillImageSnapshot_SendsRevitSetSun_SupportsScrubTextDateAndResetToRevitSun()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Perspective B", isDefault3D: false, isPerspective: true, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", null, viewA, viewB),
                DefaultSunState = CameraSunMath.CreateFromRevitSunSettings(
                    RevitSunMode.StillImage,
                    new DateTime(2026, 6, 21, 18, 0, 0, DateTimeKind.Utc),
                    timeZoneHours: -5.0,
                    usesDst: true)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Initial Revit sun synced via setSun
            Assert.AreEqual(1, host.SentSuns.Count);
            Assert.AreEqual("2026-06-21T18:00:00Z", host.SentSuns[0].IsoUtc);
            Assert.AreEqual("Jun 21, 14:00", host.SentSuns[0].SourceLabel);
            Assert.IsFalse(host.SentSuns[0].IsOverride);

            Assert.IsTrue(coordinator.ViewsDrawer.IsTimeOfDayControlEnabled);
            Assert.AreEqual("UTC-4", coordinator.ViewsDrawer.ProjectClockOffsetLabel);
            Assert.IsFalse(coordinator.ViewsDrawer.IsLightingModeFallback);
            Assert.AreEqual(string.Empty, coordinator.ViewsDrawer.LightingModeIndicatorText);
            Assert.IsFalse(coordinator.ViewsDrawer.HasTimeOfDayOverride);
            Assert.AreEqual(14 * 60, coordinator.ViewsDrawer.TimeOfDayMinutes);
            Assert.AreEqual("14:00", coordinator.ViewsDrawer.TimeOfDayText);
            Assert.AreEqual(new DateTime(2026, 6, 21), coordinator.ViewsDrawer.OverrideDate);
            Assert.IsFalse(coordinator.ViewsDrawer.UseRevitSunCommand.CanExecute(null));

            // Scrub local time slider -> updates TimeOfDayText, emits setSun override with zero re-exports
            int exportsBefore = adapter.ExportedViewIds.Count;
            coordinator.ViewsDrawer.TimeOfDayMinutes = 15 * 60 + 30;
            Assert.AreEqual(exportsBefore, adapter.ExportedViewIds.Count);
            Assert.AreEqual("15:30", coordinator.ViewsDrawer.TimeOfDayText);
            Assert.IsTrue(coordinator.ViewsDrawer.HasTimeOfDayOverride);
            Assert.IsTrue(coordinator.ViewsDrawer.UseRevitSunCommand.CanExecute(null));
            Assert.AreEqual(2, host.SentSuns.Count);
            Assert.AreEqual("2026-06-21T19:30:00Z", host.SentSuns[1].IsoUtc);
            Assert.AreEqual("Manual 15:30", host.SentSuns[1].SourceLabel);
            Assert.IsTrue(host.SentSuns[1].IsOverride);

            // Type local HH:mm text -> parses and pushes setSun
            coordinator.ViewsDrawer.TimeOfDayText = "09:15";
            Assert.AreEqual(9 * 60 + 15, coordinator.ViewsDrawer.TimeOfDayMinutes);
            Assert.AreEqual(3, host.SentSuns.Count);
            Assert.AreEqual("2026-06-21T13:15:00Z", host.SentSuns[2].IsoUtc);
            Assert.AreEqual("Manual 09:15", host.SentSuns[2].SourceLabel);
            Assert.IsTrue(host.SentSuns[2].IsOverride);

            // Invalid HH:mm input reverts text without emitting invalid setSun
            coordinator.ViewsDrawer.TimeOfDayText = "99:99";
            Assert.AreEqual("09:15", coordinator.ViewsDrawer.TimeOfDayText);
            Assert.AreEqual(3, host.SentSuns.Count);

            // Optional date picker change emits full-date UTC ISO override
            coordinator.ViewsDrawer.OverrideDate = new DateTime(2026, 12, 21);
            Assert.AreEqual(4, host.SentSuns.Count);
            Assert.AreEqual("2026-12-21T13:15:00Z", host.SentSuns[3].IsoUtc);
            Assert.AreEqual("Manual Dec 21, 09:15", host.SentSuns[3].SourceLabel);
            Assert.IsTrue(host.SentSuns[3].IsOverride);

            // Switching to viewB uses viewB's Revit sun; switching back to viewA retains in-session override
            coordinator.SelectedView = viewB;
            Assert.IsFalse(coordinator.ViewsDrawer.HasTimeOfDayOverride);
            Assert.AreEqual("2026-06-21T18:00:00Z", host.SentSuns.Last().IsoUtc);
            Assert.IsFalse(host.SentSuns.Last().IsOverride);

            coordinator.SelectedView = viewA;
            Assert.IsTrue(coordinator.ViewsDrawer.HasTimeOfDayOverride);
            Assert.AreEqual("2026-12-21T13:15:00Z", host.SentSuns.Last().IsoUtc);
            Assert.AreEqual("Manual Dec 21, 09:15", host.SentSuns.Last().SourceLabel);
            Assert.IsTrue(host.SentSuns.Last().IsOverride);

            // One-click Use Revit Sun clears override and restores Revit sun timestamp/date/time
            coordinator.ViewsDrawer.UseRevitSunCommand.Execute(null);
            Assert.IsFalse(coordinator.ViewsDrawer.HasTimeOfDayOverride);
            Assert.IsFalse(coordinator.ViewsDrawer.UseRevitSunCommand.CanExecute(null));
            Assert.AreEqual(14 * 60, coordinator.ViewsDrawer.TimeOfDayMinutes);
            Assert.AreEqual("14:00", coordinator.ViewsDrawer.TimeOfDayText);
            Assert.AreEqual(new DateTime(2026, 6, 21), coordinator.ViewsDrawer.OverrideDate);
            Assert.AreEqual("2026-06-21T18:00:00Z", host.SentSuns.Last().IsoUtc);
            Assert.AreEqual("Jun 21, 14:00", host.SentSuns.Last().SourceLabel);
            Assert.IsFalse(host.SentSuns.Last().IsOverride);
        }

        [Test]
        public void SunSync_LightingModeFallback_ShowsIndicatorAndDefaultsOverrideDateToMachineLocalDate()
        {
            var view = new TilesViewerViewOption("view-1", "Lighting View", isDefault3D: false, isPerspective: true, isActive: true);
            var fixedLocalClock = new DateTimeOffset(2026, 7, 4, 11, 20, 0, TimeSpan.FromHours(-7));

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-1", null, view),
                DefaultSunState = CameraSunMath.ResolveLightingFallback(() => fixedLocalClock)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsTrue(coordinator.ViewsDrawer.IsLightingModeFallback);
            Assert.AreEqual(CameraSunMath.LightingModeIndicatorText, coordinator.ViewsDrawer.LightingModeIndicatorText);
            Assert.AreEqual("UTC-7", coordinator.ViewsDrawer.ProjectClockOffsetLabel);
            Assert.AreEqual(new DateTime(2026, 7, 4), coordinator.ViewsDrawer.OverrideDate);
            Assert.AreEqual("11:20", coordinator.ViewsDrawer.TimeOfDayText);
            Assert.AreEqual(1, host.SentSuns.Count);
            Assert.AreEqual("2026-07-04T18:20:00Z", host.SentSuns[0].IsoUtc);
            Assert.AreEqual("Jul 4, 11:20", host.SentSuns[0].SourceLabel);
            Assert.IsFalse(host.SentSuns[0].IsOverride);

            // Scrubbing time defaults date to the machine local date (2026-07-04) in Lighting mode
            coordinator.ViewsDrawer.TimeOfDayMinutes = 16 * 60;
            Assert.AreEqual(2, host.SentSuns.Count);
            Assert.AreEqual("2026-07-04T23:00:00Z", host.SentSuns[1].IsoUtc);
            Assert.AreEqual("Manual 16:00", host.SentSuns[1].SourceLabel);
            Assert.IsTrue(host.SentSuns[1].IsOverride);
        }

        [Test]
        public void ProcessFailedCrashReload_ReplaysActiveSunOverrideAfterOnHostInitialized()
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
            Assert.IsEmpty(host.SentSuns);
            host.RaiseReady();
            Assert.IsEmpty(host.SentSuns);
            host.RaiseInitialized();
            Assert.AreEqual(1, host.SentSuns.Count);

            coordinator.ViewsDrawer.TimeOfDayMinutes = 16 * 60 + 45;
            Assert.AreEqual(2, host.SentSuns.Count);
            Assert.AreEqual("2026-06-21T20:45:00Z", host.SentSuns[1].IsoUtc);

            // Crash & reload replays active manual sun override on OnHostInitialized (not OnHostReady)
            host.RaiseProcessFailed("RenderProcessExited");
            host.RaiseReady();
            Assert.AreEqual(2, host.SentSuns.Count, "setSun must replay on OnHostInitialized, not OnHostReady.");

            host.RaiseInitialized();
            Assert.AreEqual(3, host.SentSuns.Count);
            Assert.AreEqual("2026-06-21T20:45:00Z", host.SentSuns[2].IsoUtc);
            Assert.AreEqual("Manual 16:45", host.SentSuns[2].SourceLabel);
            Assert.IsTrue(host.SentSuns[2].IsOverride);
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

        [Test]
        public async Task PerViewDraftRetention_PreservesAllSidecarFieldsAndExtensionsAcrossSwitches_WithZeroWritesUntilExplicitSave()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Perspective B", isDefault3D: false, isPerspective: true, isActive: false);

            var baselineStore = new ViewCameraSidecarStore();
            baselineStore.Sidecars["view-a"] = new ViewCameraSidecar
            {
                HfovDegrees = 70.0,
                SyncRevitVfov = false,
                Extensions = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [ViewsDrawerViewModel.TilesViewerExtensionKey] = "{\"preset\":\"initial\"}"
                }
            };

            TilesViewerDocumentContext context = BuildContext("view-a", null, viewA, viewB);
            context.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                DocumentTitle = context.DocumentTitle,
                ActiveViewUniqueId = "view-a",
                StorageState = ViewCameraSidecarStorageState.Valid,
                SidecarStore = baselineStore
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new DeferredCameraReadDispatcher(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            Assert.IsFalse(drawer.HasUnsavedSidecarChanges);
            Assert.IsFalse(drawer.IsDirty);
            Assert.IsFalse(drawer.ShowUnsavedSidecarIndicator);
            Assert.IsFalse(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.AreEqual("{\"preset\":\"initial\"}", drawer.GetViewExtension("view-a"));

            // Mutate all sidecar fields + feature-owned Extensions["tilesViewer"] on viewA
            drawer.HfovDegrees = 88.0;
            drawer.SyncRevitVfov = true;
            drawer.SelectTwoPointCommand.Execute(null);
            drawer.TimeOfDayMinutes = 16 * 60 + 30;
            drawer.SetViewExtension("view-a", "{\"preset\":\"ultra\"}");

            Assert.IsTrue(drawer.HasUnsavedSidecarChanges);
            Assert.IsTrue(drawer.IsDirty);
            Assert.IsTrue(drawer.ShowUnsavedSidecarIndicator);
            Assert.IsTrue(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.IsEmpty(adapter.SavedSidecarStores, "Draft edits must incur zero Revit writes until explicitly saved.");

            // Switch to viewB and edit viewB independently -> still zero Revit writes
            coordinator.SelectedView = viewB;
            Assert.AreEqual(70.0, drawer.HfovDegrees, 1e-9);
            drawer.HfovDegrees = 55.0;
            Assert.IsTrue(drawer.HasUnsavedSidecarChanges);
            Assert.IsEmpty(adapter.SavedSidecarStores);

            // Switch back to viewA -> all unsaved drafts and Extensions["tilesViewer"] survive view switch
            coordinator.SelectedView = viewA;
            Assert.AreEqual(88.0, drawer.HfovDegrees, 1e-9);
            Assert.IsTrue(drawer.SyncRevitVfov);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, drawer.EffectiveProjection);
            Assert.IsTrue(drawer.HasTimeOfDayOverride);
            Assert.AreEqual("16:30", drawer.TimeOfDayText);
            Assert.AreEqual("{\"preset\":\"ultra\"}", drawer.GetViewExtension("view-a"));

            // Verify merged store ready for save contains both views + verticalShiftRad + Extensions
            ViewCameraSidecarStore pendingStore = drawer.BuildSidecarStoreForSave();
            Assert.IsTrue(pendingStore.Sidecars.ContainsKey("view-a"));
            Assert.IsTrue(pendingStore.Sidecars.ContainsKey("view-b"));
            Assert.AreEqual(88.0, pendingStore.Sidecars["view-a"].HfovDegrees, 1e-9);
            Assert.IsTrue(pendingStore.Sidecars["view-a"].SyncRevitVfov);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, pendingStore.Sidecars["view-a"].ProjectionOverride);
            Assert.IsTrue(pendingStore.Sidecars["view-a"].VerticalShiftRad.HasValue);
            Assert.AreEqual("2026-06-21T20:30:00Z", pendingStore.Sidecars["view-a"].TimeOfDayOverrideIso);
            Assert.AreEqual("{\"preset\":\"ultra\"}", pendingStore.Sidecars["view-a"].Extensions[ViewsDrawerViewModel.TilesViewerExtensionKey]);
            Assert.AreEqual(55.0, pendingStore.Sidecars["view-b"].HfovDegrees, 1e-9);

            // Explicit Save View Settings dispatches with RejectIfBusy and clears dirty state
            bool saved = await coordinator.SaveViewSettingsAsync();
            Assert.IsTrue(saved);
            Assert.AreEqual(1, adapter.SavedSidecarStores.Count);
            Assert.IsTrue(
                dispatcher.RecordedDispatches.Any(
                    d => d.OutcomeType == typeof(CameraSidecarSaveOutcome) && d.Mode == RevitDispatchMode.RejectIfBusy),
                "SaveViewSidecars must dispatch with RevitDispatchMode.RejectIfBusy.");
            Assert.IsFalse(drawer.HasUnsavedSidecarChanges);
            Assert.IsFalse(drawer.IsDirty);
            Assert.IsFalse(drawer.ShowUnsavedSidecarIndicator);
            Assert.IsFalse(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.AreEqual(
                "{\"preset\":\"ultra\"}",
                adapter.SavedSidecarStores[0].Sidecars["view-a"].Extensions[ViewsDrawerViewModel.TilesViewerExtensionKey]);

            // Further draft edit followed by DiscardUnsavedSidecars restores last-saved baseline cleanly
            drawer.HfovDegrees = 110.0;
            Assert.IsTrue(drawer.HasUnsavedSidecarChanges);
            drawer.DiscardUnsavedSidecars();
            Assert.IsFalse(drawer.HasUnsavedSidecarChanges);
            Assert.AreEqual(88.0, drawer.HfovDegrees, 1e-9);
        }

        [Test]
        public async Task DirtyVsDriftSeparation_CameraChangedSetsDriftOnly_AndDefault3DAndLockedViewsRemainSaveable()
        {
            var default3D = new TilesViewerViewOption("view-default-3d", "{3D}", isDefault3D: true, isPerspective: false, isActive: false);
            var lockedView = new TilesViewerViewOption("view-locked", "Locked Perspective", isDefault3D: false, isPerspective: true, isActive: true);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-locked", null, default3D, lockedView)
            };
            adapter.CameraSnapshotFactory = (viewId, frame) =>
            {
                bool isDefault = string.Equals(viewId, "view-default-3d", StringComparison.Ordinal);
                EnuPointMeters eyeEnu = frame.RevitInternalToEnu(new GeoPoint3D(0.0, -50.0, 15.0));
                EnuDirection fwdEnu = frame.RevitInternalDirectionToEnu(0.0, 1.0, -0.15).Normalized();
                EnuDirection upEnu = frame.RevitInternalDirectionToEnu(0.0, 0.15, 1.0).Normalized();
                CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(eyeEnu, fwdEnu, upEnu);
                RevitSunState sun = CameraSunMath.CreateFromRevitSunSettings(
                    RevitSunMode.StillImage,
                    new DateTime(2026, 6, 21, 18, 0, 0, DateTimeKind.Utc),
                    timeZoneHours: -5.0,
                    usesDst: true);

                return new CameraSnapshotOutcome
                {
                    Succeeded = true,
                    Snapshot = new RevitCameraSnapshot(
                        viewUniqueId: viewId,
                        viewName: isDefault ? "{3D}" : "Locked Perspective",
                        isDefault3D: isDefault,
                        isPerspective: !isDefault,
                        isLocked: !isDefault,
                        canSaveOrientation: false,
                        hasSectionBox: false,
                        revitHfovDegrees: 62.0,
                        revitVfovDegrees: 38.0,
                        orthoWidthMeters: 50.0,
                        usedFovFallback: false,
                        poseEnu: pose,
                        effectiveProjection: isDefault ? CameraProjectionMode.Orthographic : CameraProjectionMode.ThreePoint,
                        sunState: sun)
                };
            };

            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            Assert.AreEqual("view-locked", coordinator.SelectedView!.UniqueId);
            Assert.IsFalse(drawer.HasCameraPoseDrift);
            Assert.IsFalse(drawer.HasUnsavedSidecarChanges);

            // Free-orbit navigation on locked view sets HasCameraPoseDrift WITHOUT trapping view in sidecar-dirty state
            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 25.0, North = -10.0, Up = 18.0 },
                    ForwardEnu = new EnuVec3Payload { East = 0.0, North = 1.0, Up = 0.0 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                VerticalShiftRad = 0.0,
                OrthoWidthMeters = 50.0
            });

            Assert.IsTrue(drawer.HasCameraPoseDrift);
            Assert.IsFalse(drawer.HasUnsavedSidecarChanges);
            Assert.IsFalse(drawer.IsDirty);
            Assert.IsFalse(drawer.ShowUnsavedSidecarIndicator);
            Assert.IsFalse(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.IsTrue(drawer.ResetToRevitViewCommand.CanExecute(null));

            // Editing sidecar on locked view enables Save View Settings and persists without mutating Revit View3D
            drawer.HfovDegrees = 92.0;
            Assert.IsTrue(drawer.HasUnsavedSidecarChanges);
            Assert.IsTrue(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.IsTrue(await coordinator.SaveViewSettingsAsync());
            Assert.AreEqual(1, adapter.SavedSidecarStores.Count);
            Assert.AreEqual(92.0, adapter.SavedSidecarStores[0].Sidecars["view-locked"].HfovDegrees, 1e-9);
            Assert.IsFalse(drawer.HasUnsavedSidecarChanges);

            // Switch to {3D} -> drift clears; orbiting {3D} sets drift only; sidecar override on {3D} is saveable
            coordinator.SelectedView = default3D;
            Assert.IsFalse(drawer.HasCameraPoseDrift);
            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 5.0, North = -5.0, Up = 20.0 },
                    ForwardEnu = new EnuVec3Payload { East = 0.0, North = 1.0, Up = 0.0 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                VerticalShiftRad = 0.0,
                OrthoWidthMeters = 75.0
            });
            Assert.IsTrue(drawer.HasCameraPoseDrift);
            Assert.IsFalse(drawer.HasUnsavedSidecarChanges);

            drawer.TimeOfDayMinutes = 10 * 60;
            Assert.IsTrue(drawer.HasUnsavedSidecarChanges);
            Assert.IsTrue(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.IsTrue(await coordinator.SaveViewSettingsAsync());
            Assert.AreEqual(2, adapter.SavedSidecarStores.Count);
            Assert.AreEqual("2026-06-21T14:00:00Z", adapter.SavedSidecarStores[1].Sidecars["view-default-3d"].TimeOfDayOverrideIso);
        }

        [Test]
        public async Task ResetToRevitView_ClearsCameraPoseDrift_RestoresCanonicalPoseAndSun_AndPreservesSidecarOverrides()
        {
            var view = new TilesViewerViewOption("view-1", "Main Entry", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-1", null, view)
            };

            double canonicalEyeY = -50.0;
            DateTime canonicalSunUtc = new DateTime(2026, 6, 21, 18, 0, 0, DateTimeKind.Utc);
            adapter.CameraSnapshotFactory = (viewId, frame) =>
            {
                EnuPointMeters eyeEnu = frame.RevitInternalToEnu(new GeoPoint3D(0.0, canonicalEyeY, 15.0));
                EnuDirection fwdEnu = frame.RevitInternalDirectionToEnu(0.0, 1.0, -0.15).Normalized();
                EnuDirection upEnu = frame.RevitInternalDirectionToEnu(0.0, 0.15, 1.0).Normalized();
                CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(eyeEnu, fwdEnu, upEnu);
                RevitSunState sun = CameraSunMath.CreateFromRevitSunSettings(
                    RevitSunMode.StillImage,
                    canonicalSunUtc,
                    timeZoneHours: -5.0,
                    usesDst: true);

                return new CameraSnapshotOutcome
                {
                    Succeeded = true,
                    Snapshot = new RevitCameraSnapshot(
                        viewUniqueId: viewId,
                        viewName: "Main Entry",
                        isDefault3D: false,
                        isPerspective: true,
                        isLocked: false,
                        canSaveOrientation: true,
                        hasSectionBox: false,
                        revitHfovDegrees: 62.0,
                        revitVfovDegrees: 38.0,
                        orthoWidthMeters: 50.0,
                        usedFovFallback: false,
                        poseEnu: pose,
                        effectiveProjection: CameraProjectionMode.ThreePoint,
                        sunState: sun)
                };
            };

            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;

            // Apply sidecar overrides (HFOV, 2-Point projection, manual time override)
            drawer.HfovDegrees = 85.0;
            drawer.SelectTwoPointCommand.Execute(null);
            drawer.TimeOfDayMinutes = 16 * 60;

            // User orbits camera in CesiumJS -> HasCameraPoseDrift = true
            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 40.0, North = -10.0, Up = 25.0 },
                    ForwardEnu = new EnuVec3Payload { East = -1.0, North = 0.0, Up = 0.0 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                VerticalShiftRad = 0.2,
                OrthoWidthMeters = 50.0
            });
            Assert.IsTrue(drawer.HasCameraPoseDrift);

            // Simulate canonical Revit view pose and sun having updated in Revit
            canonicalEyeY = -80.0;
            canonicalSunUtc = new DateTime(2026, 6, 21, 15, 0, 0, DateTimeKind.Utc);
            int camerasBeforeReset = host.SentCameras.Count;
            int sunsBeforeReset = host.SentSuns.Count;

            bool resetResult = await coordinator.ResetToRevitViewAsync();
            Assert.IsTrue(resetResult);
            Assert.IsFalse(drawer.HasCameraPoseDrift, "Reset to Revit View must clear HasCameraPoseDrift.");
            Assert.IsEmpty(adapter.SavedSidecarStores, "Reset to Revit View must not mutate Revit.");

            // Fresh canonical Revit pose pushed with preservePosition = false while preserving sidecar overrides
            Assert.AreEqual(camerasBeforeReset + 1, host.SentCameras.Count);
            SetCameraPayload resetCam = host.SentCameras.Last();
            Assert.AreEqual(false, resetCam.PreservePosition);
            Assert.AreEqual(-80.0 * 0.3048, resetCam.Pose.PositionEnu.North, 1e-6);
            Assert.AreEqual(85.0, resetCam.HfovDeg, 1e-9);
            Assert.AreEqual(ViewerCameraProjections.TwoPoint, resetCam.Projection);

            // Manual time override preserved until Use Revit Sun is clicked
            Assert.AreEqual(sunsBeforeReset + 1, host.SentSuns.Count);
            Assert.IsTrue(host.SentSuns.Last().IsOverride);
            Assert.AreEqual("2026-06-21T20:00:00Z", host.SentSuns.Last().IsoUtc);

            // Clicking Use Revit Sun restores the freshly re-read canonical Revit sun (15:00 UTC)
            drawer.UseRevitSunCommand.Execute(null);
            Assert.IsFalse(host.SentSuns.Last().IsOverride);
            Assert.AreEqual("2026-06-21T15:00:00Z", host.SentSuns.Last().IsoUtc);
        }

        [Test]
        public async Task ReadOnlyNewerSchema_ShowsWarningBanner_DisablesSaveViewSettings_AndBlocksOverwrite()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext context = BuildContext("view-1", null, view);
            context.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                DocumentTitle = context.DocumentTitle,
                ActiveViewUniqueId = "view-1",
                StorageState = ViewCameraSidecarStorageState.NewerSchemaVersion,
                SidecarStore = new ViewCameraSidecarStore
                {
                    SchemaVersion = 2,
                    StoredSchemaVersion = 2,
                    IsReadOnlySchema = true
                },
                ErrorMessage = "Stored camera view sidecars use SchemaVersion 2, which is newer than supported SchemaVersion 1."
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            Assert.IsTrue(drawer.IsReadOnlySchema);
            Assert.AreEqual(2, drawer.StoredSchemaVersion);
            Assert.IsTrue(drawer.HasReadOnlySchemaWarning);
            Assert.That(drawer.ReadOnlySchemaWarningMessage, Does.Contain("SchemaVersion 2"));
            Assert.IsFalse(drawer.SaveViewSettingsCommand.CanExecute(null));

            // User can still explore HFOV/projection live in memory without blocking viewer updates
            int camerasBefore = host.SentCameras.Count;
            drawer.HfovDegrees = 96.0;
            Assert.AreEqual(camerasBefore + 1, host.SentCameras.Count);
            Assert.AreEqual(96.0, host.SentCameras.Last().HfovDeg, 1e-9);

            // Save View Settings and unsaved indicator remain disabled/suppressed so newer schema is never overwritten
            Assert.IsFalse(drawer.ShowUnsavedSidecarIndicator);
            Assert.IsFalse(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.That(drawer.SaveViewSettingsToolTip, Does.Contain("v2"));

            bool saved = await coordinator.SaveViewSettingsAsync();
            Assert.IsFalse(saved);
            Assert.IsEmpty(adapter.SavedSidecarStores);
        }

        [Test]
        public async Task SaveViewSettings_OnAdapterFailure_ShowsErrorBannerAndRetainsUnsavedDrafts()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-1", null, view),
                SidecarSaveOutcomeOverride = new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    IsReadOnlyDocument = true,
                    ErrorMessage = "Document is read-only."
                }
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            drawer.HfovDegrees = 90.0;
            Assert.IsTrue(drawer.HasUnsavedSidecarChanges);

            bool saved = await coordinator.SaveViewSettingsAsync();
            Assert.IsFalse(saved);
            Assert.IsTrue(drawer.HasErrorBanner);
            Assert.That(drawer.ErrorBannerMessage, Does.Contain("read-only"));
            Assert.IsTrue(drawer.HasUnsavedSidecarChanges, "Failed save must preserve unsaved drafts.");
            Assert.AreEqual(90.0, drawer.HfovDegrees, 1e-9);
        }

        [Test]
        public void UpdateRevitView_GuardTooltipsAndCanExecute_BlocksLockedDefault3DWorksharedAndProjectionMismatch()
        {
            var persp = new TilesViewerViewOption("view-persp", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var ortho = new TilesViewerViewOption("view-ortho", "Axonometric", isDefault3D: false, isPerspective: false, isActive: false);
            var locked = new TilesViewerViewOption("view-locked", "Locked Persp", isDefault3D: false, isPerspective: true, isActive: false);
            var default3D = new TilesViewerViewOption("view-default", "{3D}", isDefault3D: true, isPerspective: false, isActive: false);
            var workshared3D = new TilesViewerViewOption("view-ws3d", "{3D - amcgoey}", isDefault3D: true, isPerspective: false, isActive: false);

            TilesViewerDocumentContext context = BuildContext("view-persp", null, persp, ortho, locked, default3D, workshared3D);
            context.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                DocumentTitle = context.DocumentTitle,
                ActiveViewUniqueId = "view-persp",
                StorageState = ViewCameraSidecarStorageState.None,
                SidecarStore = new ViewCameraSidecarStore(),
                Views = new[]
                {
                    new RevitCameraViewInfo("view-persp", "Perspective 1", false, true, isLocked: false, canSaveOrientation: true, false, true),
                    new RevitCameraViewInfo("view-ortho", "Axonometric", false, false, isLocked: false, canSaveOrientation: true, false, false),
                    new RevitCameraViewInfo("view-locked", "Locked Persp", false, true, isLocked: true, canSaveOrientation: true, false, false),
                    new RevitCameraViewInfo("view-default", "{3D}", true, false, isLocked: false, canSaveOrientation: false, false, false),
                    new RevitCameraViewInfo("view-ws3d", "{3D - amcgoey}", true, false, isLocked: false, canSaveOrientation: false, false, false)
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            adapter.CameraSnapshotFactory = (viewId, frame) =>
            {
                RevitCameraViewInfo info = context.CameraContext.Views.First(v => v.ViewUniqueId == viewId);
                CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(
                    new EnuPointMeters(0, -20, 10),
                    new EnuDirection(0, 1, 0),
                    new EnuDirection(0, 0, 1));
                return new CameraSnapshotOutcome
                {
                    Succeeded = true,
                    Snapshot = new RevitCameraSnapshot(
                        info.ViewUniqueId,
                        info.ViewName,
                        info.IsDefault3D,
                        info.IsPerspective,
                        info.IsLocked,
                        info.CanSaveOrientation,
                        info.HasSectionBox,
                        70.0,
                        45.0,
                        50.0,
                        false,
                        pose,
                        info.IsPerspective ? CameraProjectionMode.ThreePoint : CameraProjectionMode.Orthographic)
                };
            };

            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;

            // Writable perspective in 3-Point -> enabled
            Assert.IsTrue(drawer.CanUpdateRevitView);
            Assert.IsTrue(drawer.UpdateRevitViewCommand.CanExecute(null));

            // Writable perspective in 2-Point -> enabled (maps verticalShiftRad -> Revit pitch)
            drawer.SelectTwoPointCommand.Execute(null);
            Assert.IsTrue(drawer.CanUpdateRevitView);

            // Writable perspective overridden to Orthographic -> disabled with tooltip guiding to Save As New View3D
            drawer.SelectOrthographicCommand.Execute(null);
            Assert.IsFalse(drawer.CanUpdateRevitView);
            Assert.IsFalse(drawer.UpdateRevitViewCommand.CanExecute(null));
            Assert.That(drawer.UpdateRevitViewToolTip, Does.Contain("Save As New View3D"));

            // Writable orthographic in Orthographic -> enabled; overridden to 3-Point or 2-Point -> disabled
            coordinator.SelectedView = ortho;
            Assert.IsTrue(drawer.CanUpdateRevitView);
            drawer.SelectThreePointCommand.Execute(null);
            Assert.IsFalse(drawer.CanUpdateRevitView);
            Assert.That(drawer.UpdateRevitViewToolTip, Does.Contain("Save As New View3D"));
            drawer.SelectTwoPointCommand.Execute(null);
            Assert.IsFalse(drawer.CanUpdateRevitView);
            drawer.MatchRevitProjectionCommand.Execute(null);
            Assert.IsTrue(drawer.CanUpdateRevitView);

            // Locked view -> disabled with locked tooltip
            coordinator.SelectedView = locked;
            Assert.IsFalse(drawer.CanUpdateRevitView);
            Assert.That(drawer.UpdateRevitViewToolTip, Does.Contain("locked").IgnoreCase);
            Assert.That(drawer.UpdateRevitViewToolTip, Does.Contain("Save As New View3D"));

            // Default {3D} -> disabled
            coordinator.SelectedView = default3D;
            Assert.IsFalse(drawer.CanUpdateRevitView);
            Assert.That(drawer.UpdateRevitViewToolTip, Does.Contain("Save As New View3D"));

            // Workshared {3D - amcgoey} -> disabled
            coordinator.SelectedView = workshared3D;
            Assert.IsFalse(drawer.CanUpdateRevitView);
            Assert.That(drawer.UpdateRevitViewToolTip, Does.Contain("Save As New View3D"));
        }

        [Test]
        public async Task UpdateRevitView_CapturesLiveCameraState_WritesViaRejectIfBusy_ClearsDriftAndSavesViewSidecar()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-1", null, view)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new DeferredCameraReadDispatcher(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            drawer.HfovDegrees = 82.0;
            drawer.SelectTwoPointCommand.Execute(null);
            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 12.0, North = -18.0, Up = 9.0 },
                    ForwardEnu = new EnuVec3Payload { East = 0.0, North = 1.0, Up = 0.0 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                VerticalShiftRad = 0.24,
                OrthoWidthMeters = 50.0
            });
            Assert.IsTrue(drawer.HasCameraPoseDrift);
            Assert.IsTrue(drawer.HasUnsavedSidecarChanges);

            host.NextCameraStateToReturn = new CameraStatePayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 15.0, North = -25.0, Up = 11.5 },
                    ForwardEnu = new EnuVec3Payload { East = 0.6, North = 0.8, Up = 0.0 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                HfovDeg = 82.0,
                VfovDeg = 52.0,
                Projection = ViewerCameraProjections.TwoPoint,
                VerticalShiftRad = 0.24,
                OrthoWidthMeters = 50.0
            };

            bool updated = await coordinator.UpdateRevitViewAsync();

            Assert.IsTrue(updated);
            Assert.AreEqual(1, host.RequestCameraStateCallCount);
            Assert.AreEqual(1, adapter.UpdateRevitViewCalls.Count);
            UpdateRevitViewRequest req = adapter.UpdateRevitViewCalls[0].Request;
            Assert.AreEqual("view-1", req.ViewUniqueId);
            Assert.AreEqual(15.0, req.PoseEnu!.PositionEnu.EastMeters, 1e-9);
            Assert.AreEqual(-25.0, req.PoseEnu.PositionEnu.NorthMeters, 1e-9);
            Assert.AreEqual(11.5, req.PoseEnu.PositionEnu.UpMeters, 1e-9);
            Assert.AreEqual(82.0, req.HfovDegrees, 1e-9);
            Assert.AreEqual(52.0, req.VfovDegrees, 1e-9);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, req.EffectiveProjection);
            Assert.AreEqual(0.24, req.VerticalShiftRad, 1e-9);
            Assert.IsNotNull(req.ViewSidecarToSave);
            Assert.AreEqual(0.24, req.ViewSidecarToSave!.VerticalShiftRad!.Value, 1e-9);

            Assert.IsTrue(
                dispatcher.RecordedDispatches.Any(
                    d => d.Mode == RevitDispatchMode.RejectIfBusy &&
                         d.OutcomeType.Name.Contains("ValueTuple")),
                "UpdateRevitView must dispatch with RevitDispatchMode.RejectIfBusy.");
            Assert.IsFalse(drawer.HasCameraPoseDrift);
            Assert.IsFalse(drawer.HasUnsavedSidecarChanges);
            Assert.IsFalse(drawer.IsLocalOperationBusy);
            Assert.IsFalse(coordinator.IsRevitBusy);
        }

        [Test]
        public async Task UpdateRevitView_GuardsInitializedLocalBusyLockAndPostAwaitSelectedViewInvariance()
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
            // Host not initialized yet -> rejected before RequestCameraStateAsync
            bool beforeInit = await coordinator.UpdateRevitViewAsync();
            Assert.IsFalse(beforeInit);
            Assert.AreEqual(0, host.RequestCameraStateCallCount);
            Assert.AreEqual(0, adapter.UpdateRevitViewCalls.Count);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);

            host.RaiseReady();
            host.RaiseInitialized();

            // Hold capture in flight via TCS to test local-busy lock + post-await SelectedView invariance
            var tcs = new TaskCompletionSource<CameraStatePayload?>();
            host.RequestCameraStateHandler = _ => tcs.Task;

            Task<bool> inFlightUpdate = coordinator.UpdateRevitViewAsync();

            Assert.IsTrue(coordinator.ViewsDrawer.IsLocalOperationBusy);
            Assert.IsTrue(coordinator.IsRevitBusy);
            Assert.IsTrue(coordinator.ViewsDrawer.IsBusy);
            Assert.IsTrue(coordinator.LocateDrawer.IsRevitBusy);
            Assert.IsFalse(coordinator.ViewsDrawer.CanUpdateRevitView);
            Assert.IsFalse(coordinator.RefreshCommand.CanExecute(null));

            // Switch SelectedView while capture is in flight -> post-await invariance must abort Revit write
            coordinator.AutoSyncViewGeometry = false;
            coordinator.SelectedView = viewB;

            tcs.SetResult(new CameraStatePayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 1, North = 2, Up = 3 },
                    ForwardEnu = new EnuVec3Payload { East = 0, North = 1, Up = 0 },
                    UpEnu = new EnuVec3Payload { East = 0, North = 0, Up = 1 }
                },
                HfovDeg = 70,
                VfovDeg = 45,
                Projection = ViewerCameraProjections.ThreePoint,
                VerticalShiftRad = 0,
                OrthoWidthMeters = 50
            });

            bool staleResult = await inFlightUpdate;
            Assert.IsFalse(staleResult);
            Assert.AreEqual(0, adapter.UpdateRevitViewCalls.Count, "Stale view capture must not write to Revit.");
            Assert.IsFalse(coordinator.ViewsDrawer.IsLocalOperationBusy);
            Assert.IsFalse(coordinator.IsRevitBusy);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);

            // Cancelled / timed-out capture releases local-busy lock cleanly without dispatching to Revit
            var canceledTcs = new TaskCompletionSource<CameraStatePayload?>();
            host.RequestCameraStateHandler = _ => canceledTcs.Task;
            Task<bool> canceledUpdate = coordinator.UpdateRevitViewAsync();
            Assert.IsTrue(coordinator.ViewsDrawer.IsLocalOperationBusy);
            canceledTcs.SetCanceled();

            bool canceledResult = await canceledUpdate;
            Assert.IsFalse(canceledResult);
            Assert.AreEqual(0, adapter.UpdateRevitViewCalls.Count);
            Assert.IsFalse(coordinator.ViewsDrawer.IsLocalOperationBusy);
            Assert.IsFalse(coordinator.IsRevitBusy);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);
        }

        [Test]
        public async Task UpdateRevitView_OnReadOnlyNewerSchema_RemainsEnabled_WritesNativeView_AndSurfacesSkippedSidecarWarning()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext context = BuildContext("view-1", null, view);
            context.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                DocumentTitle = context.DocumentTitle,
                ActiveViewUniqueId = "view-1",
                Views = new[]
                {
                    new RevitCameraViewInfo("view-1", "Perspective 1", false, true, isLocked: false, canSaveOrientation: true, false, true)
                },
                StorageState = ViewCameraSidecarStorageState.NewerSchemaVersion,
                SidecarStore = new ViewCameraSidecarStore
                {
                    SchemaVersion = 2,
                    StoredSchemaVersion = 2,
                    IsReadOnlySchema = true
                },
                ErrorMessage = "Stored camera view sidecars use SchemaVersion 2, which is newer than supported SchemaVersion 1."
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost
            {
                NextCameraStateToReturn = new CameraStatePayload
                {
                    Pose = new CameraPoseEnuPayload
                    {
                        PositionEnu = new EnuVec3Payload { East = 5, North = -10, Up = 8 },
                        ForwardEnu = new EnuVec3Payload { East = 0, North = 1, Up = 0 },
                        UpEnu = new EnuVec3Payload { East = 0, North = 0, Up = 1 }
                    },
                    HfovDeg = 75,
                    VfovDeg = 46,
                    Projection = ViewerCameraProjections.ThreePoint,
                    VerticalShiftRad = 0,
                    OrthoWidthMeters = 50
                }
            };
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            Assert.IsTrue(drawer.IsReadOnlySchema);
            Assert.IsFalse(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.IsTrue(drawer.CanUpdateRevitView, "Update Revit View must remain enabled on compatible writable views even when sidecar schema is > 1.");

            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = host.NextCameraStateToReturn.Pose,
                VerticalShiftRad = 0,
                OrthoWidthMeters = 50
            });
            Assert.IsTrue(drawer.HasCameraPoseDrift);

            bool updated = await coordinator.UpdateRevitViewAsync();
            Assert.IsTrue(updated);
            Assert.AreEqual(1, adapter.UpdateRevitViewCalls.Count);
            Assert.IsEmpty(adapter.SavedSidecarStores, "Read-only schema (> 1) must not overwrite DataStorage sidecars.");
            Assert.IsFalse(drawer.HasCameraPoseDrift);
            Assert.IsTrue(drawer.HasReadOnlySchemaWarning);
            Assert.That(drawer.ReadOnlySchemaWarningMessage, Does.Contain("SchemaVersion 2"));
        }

        [Test]
        public async Task SaveAsNewView_PreFillsSuggestedCopyName_AutoIncrementsOnCollision_AndRejectsEmptyOrCancelled()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var copy1 = new TilesViewerViewOption("view-copy-1", "Perspective 1 - Copy", isDefault3D: false, isPerspective: true, isActive: false);
            var copy2 = new TilesViewerViewOption("view-copy-2", "PERSPECTIVE 1 - COPY 2", isDefault3D: false, isPerspective: true, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-1", null, view1, copy1, copy2)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var textPrompt = new FakeTextInputPromptService();

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                textInputPromptService: textPrompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // 1. Dismiss/cancel prompt -> returns false cleanly with no error banner, no camera capture, no Revit call
            textPrompt.ResponseToReturn = null;
            bool cancelled = await coordinator.SaveAsNewViewAsync();
            Assert.IsFalse(cancelled);
            Assert.AreEqual(1, textPrompt.CallCount);
            Assert.AreEqual("Perspective 1 - Copy 3", textPrompt.LastInitialValue);
            Assert.IsNotNull(textPrompt.LastValidator);
            Assert.IsNotNull(textPrompt.LastValidator!(""));
            Assert.IsNotNull(textPrompt.LastValidator!("   "));
            Assert.IsNotNull(textPrompt.LastValidator!("Bad:Name"));
            Assert.IsNotNull(textPrompt.LastValidator!("perspective 1"));
            Assert.IsNotNull(textPrompt.LastValidator!("Perspective 1 - Copy"));
            Assert.IsNull(textPrompt.LastValidator!("Perspective 1 - Copy 3"));
            Assert.AreEqual(0, host.RequestCameraStateCallCount);
            Assert.AreEqual(0, adapter.SaveAsNewViewCalls.Count);
            Assert.IsFalse(coordinator.ViewsDrawer.HasErrorBanner);

            // 2. Whitespace response returned by permissive prompt -> rejected cleanly with error banner
            textPrompt.ResponseToReturn = "   ";
            bool blank = await coordinator.SaveAsNewViewAsync();
            Assert.IsFalse(blank);
            Assert.AreEqual(0, host.RequestCameraStateCallCount);
            Assert.AreEqual(0, adapter.SaveAsNewViewCalls.Count);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);

            // 3. Colliding response returned by permissive prompt -> rejected cleanly without dispatching
            textPrompt.ResponseToReturn = "perspective 1 - copy";
            bool colliding = await coordinator.SaveAsNewViewAsync();
            Assert.IsFalse(colliding);
            Assert.AreEqual(0, host.RequestCameraStateCallCount);
            Assert.AreEqual(0, adapter.SaveAsNewViewCalls.Count);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);
        }

        [Test]
        public async Task SaveAsNewView_EnabledOnDefault3DLockedAndIncompatibleProjection_ClonesSidecarRefreshesEligibleViewsAndSwitchesSelection()
        {
            var default3D = new TilesViewerViewOption("view-default", "{3D}", isDefault3D: true, isPerspective: false, isActive: false);
            var locked = new TilesViewerViewOption("view-locked", "Locked Persp", isDefault3D: false, isPerspective: true, isActive: true);

            TilesViewerDocumentContext context = BuildContext("view-locked", null, default3D, locked);
            context.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                DocumentTitle = context.DocumentTitle,
                ActiveViewUniqueId = "view-locked",
                StorageState = ViewCameraSidecarStorageState.None,
                SidecarStore = new ViewCameraSidecarStore(),
                Views = new[]
                {
                    new RevitCameraViewInfo("view-default", "{3D}", isDefault3D: true, isPerspective: false, isLocked: false, canSaveOrientation: false, hasSectionBox: true, isActive: false),
                    new RevitCameraViewInfo("view-locked", "Locked Persp", isDefault3D: false, isPerspective: true, isLocked: true, canSaveOrientation: true, hasSectionBox: true, isActive: true)
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new DeferredCameraReadDispatcher(adapter);
            var textPrompt = new FakeTextInputPromptService { ReturnInitialValue = true };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                textInputPromptService: textPrompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;

            // Locked perspective overridden to Orthographic -> Update disabled, Save As New enabled
            drawer.SelectOrthographicCommand.Execute(null);
            Assert.IsFalse(drawer.CanUpdateRevitView);
            Assert.IsTrue(drawer.CanSaveAsNewView);
            Assert.IsTrue(drawer.SaveAsNewViewCommand.CanExecute(null));

            // Switch to {3D} -> Update disabled, Save As New enabled
            coordinator.SelectedView = default3D;
            Assert.IsFalse(drawer.CanUpdateRevitView);
            Assert.IsTrue(drawer.CanSaveAsNewView);
            Assert.IsTrue(drawer.SaveAsNewViewCommand.CanExecute(null));

            // Apply 2-Point override, HFOV, time override, and feature extension on {3D}, plus camera pose drift
            drawer.SelectTwoPointCommand.Execute(null);
            drawer.HfovDegrees = 84.0;
            drawer.TimeOfDayMinutes = 15 * 60 + 30;
            drawer.SetViewExtension("view-default", "{\"exportPreset\":\"veras\"}");
            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 20.0, North = -30.0, Up = 12.0 },
                    ForwardEnu = new EnuVec3Payload { East = 0.0, North = 1.0, Up = 0.0 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                VerticalShiftRad = 0.18,
                OrthoWidthMeters = 50.0
            });
            Assert.IsTrue(drawer.HasCameraPoseDrift);

            host.NextCameraStateToReturn = new CameraStatePayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 21.0, North = -31.0, Up = 12.5 },
                    ForwardEnu = new EnuVec3Payload { East = 0.6, North = 0.8, Up = 0.0 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                HfovDeg = 84.0,
                VfovDeg = 53.0,
                Projection = ViewerCameraProjections.TwoPoint,
                VerticalShiftRad = 0.18,
                OrthoWidthMeters = 50.0
            };

            bool saved = await coordinator.SaveAsNewViewAsync();

            Assert.IsTrue(saved);
            Assert.AreEqual("3D - Copy", textPrompt.LastInitialValue);
            Assert.AreEqual(1, adapter.SaveAsNewViewCalls.Count);
            SaveAsNewViewRequest req = adapter.SaveAsNewViewCalls[0].Request;
            Assert.AreEqual("view-default", req.SourceViewUniqueId);
            Assert.AreEqual("3D - Copy", req.NewViewName);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, req.EffectiveProjection);
            Assert.AreEqual(84.0, req.HfovDegrees, 1e-9);
            Assert.AreEqual(53.0, req.VfovDegrees, 1e-9);
            Assert.AreEqual(0.18, req.VerticalShiftRad, 1e-9);
            Assert.IsNotNull(req.ViewSidecarToSave);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, req.ViewSidecarToSave!.ProjectionOverride);
            Assert.AreEqual(0.18, req.ViewSidecarToSave.VerticalShiftRad!.Value, 1e-9);
            Assert.AreEqual("{\"exportPreset\":\"veras\"}", req.ViewSidecarToSave.Extensions[ViewsDrawerViewModel.TilesViewerExtensionKey]);

            // Dispatched via RejectIfBusy
            Assert.IsTrue(
                dispatcher.RecordedDispatches.Any(
                    d => d.Mode == RevitDispatchMode.RejectIfBusy &&
                         d.OutcomeType.Name.Contains("ValueTuple")),
                "SaveAsNewView3D must dispatch with RevitDispatchMode.RejectIfBusy.");

            // EligibleViews refreshed and selection switched to the brand-new view
            Assert.AreEqual(3, coordinator.EligibleViews.Count);
            Assert.IsNotNull(coordinator.SelectedView);
            Assert.AreEqual("3D - Copy", coordinator.SelectedView!.Name);
            Assert.IsTrue(coordinator.SelectedView.IsPerspective);
            Assert.AreEqual(coordinator.SelectedView.UniqueId, drawer.SelectedViewItem!.UniqueId);
            Assert.IsFalse(drawer.HasCameraPoseDrift);
            Assert.AreEqual("{\"exportPreset\":\"veras\"}", drawer.GetViewExtension(coordinator.SelectedView.UniqueId));
        }

        [Test]
        public async Task SaveAsNewView_GuardsInitializedLocalBusyLockAndPostAwaitSelectedViewInvariance()
        {
            var viewA = new TilesViewerViewOption("view-a", "Perspective A", isDefault3D: false, isPerspective: true, isActive: true);
            var viewB = new TilesViewerViewOption("view-b", "Perspective B", isDefault3D: false, isPerspective: true, isActive: false);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-a", null, viewA, viewB)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var textPrompt = new FakeTextInputPromptService { ReturnInitialValue = true };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                textInputPromptService: textPrompt);
            coordinator.InitializeSession();

            // 1. Host not initialized yet -> rejected before prompting or capturing camera
            bool beforeInit = await coordinator.SaveAsNewViewAsync();
            Assert.IsFalse(beforeInit);
            Assert.AreEqual(0, textPrompt.CallCount);
            Assert.AreEqual(0, host.RequestCameraStateCallCount);
            Assert.AreEqual(0, adapter.SaveAsNewViewCalls.Count);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);

            host.RaiseReady();
            host.RaiseInitialized();

            // 2. Hold RequestCameraStateAsync in flight -> verify local-busy lock and post-await SelectedView invariance
            var tcs = new TaskCompletionSource<CameraStatePayload?>();
            host.RequestCameraStateHandler = _ => tcs.Task;

            Task<bool> inFlight = coordinator.SaveAsNewViewAsync();

            Assert.IsTrue(coordinator.ViewsDrawer.IsLocalOperationBusy);
            Assert.IsTrue(coordinator.IsRevitBusy);
            Assert.IsTrue(coordinator.ViewsDrawer.IsBusy);
            Assert.IsTrue(coordinator.LocateDrawer.IsRevitBusy);
            Assert.IsFalse(coordinator.ViewsDrawer.CanSaveAsNewView);
            Assert.IsFalse(coordinator.RefreshCommand.CanExecute(null));

            // Switch SelectedView while capture is in flight -> post-await invariance aborts SaveAsNewView3D
            coordinator.AutoSyncViewGeometry = false;
            coordinator.SelectedView = viewB;

            tcs.SetResult(new CameraStatePayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 1, North = 2, Up = 3 },
                    ForwardEnu = new EnuVec3Payload { East = 0, North = 1, Up = 0 },
                    UpEnu = new EnuVec3Payload { East = 0, North = 0, Up = 1 }
                },
                HfovDeg = 70,
                VfovDeg = 45,
                Projection = ViewerCameraProjections.ThreePoint,
                VerticalShiftRad = 0,
                OrthoWidthMeters = 50
            });

            bool staleResult = await inFlight;
            Assert.IsFalse(staleResult);
            Assert.AreEqual(0, adapter.SaveAsNewViewCalls.Count);
            Assert.IsFalse(coordinator.ViewsDrawer.IsLocalOperationBusy);
            Assert.IsFalse(coordinator.IsRevitBusy);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);

            // 3. Cancelled capture releases local-busy lock cleanly
            var canceledTcs = new TaskCompletionSource<CameraStatePayload?>();
            host.RequestCameraStateHandler = _ => canceledTcs.Task;
            Task<bool> canceledSaveAs = coordinator.SaveAsNewViewAsync();
            Assert.IsTrue(coordinator.ViewsDrawer.IsLocalOperationBusy);
            canceledTcs.SetCanceled();

            bool canceledResult = await canceledSaveAs;
            Assert.IsFalse(canceledResult);
            Assert.AreEqual(0, adapter.SaveAsNewViewCalls.Count);
            Assert.IsFalse(coordinator.ViewsDrawer.IsLocalOperationBusy);
            Assert.IsFalse(coordinator.IsRevitBusy);
        }

        [Test]
        public async Task SaveAsNewView_OnReadOnlyNewerSchema_RemainsEnabled_CreatesNativeView_AndSurfacesSkippedSidecarWarning()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext context = BuildContext("view-1", null, view);
            context.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                DocumentTitle = context.DocumentTitle,
                ActiveViewUniqueId = "view-1",
                Views = new[]
                {
                    new RevitCameraViewInfo("view-1", "Perspective 1", false, true, isLocked: false, canSaveOrientation: true, false, true)
                },
                StorageState = ViewCameraSidecarStorageState.NewerSchemaVersion,
                SidecarStore = new ViewCameraSidecarStore
                {
                    SchemaVersion = 2,
                    StoredSchemaVersion = 2,
                    IsReadOnlySchema = true
                },
                ErrorMessage = "Stored camera view sidecars use SchemaVersion 2, which is newer than supported SchemaVersion 1."
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost
            {
                NextCameraStateToReturn = new CameraStatePayload
                {
                    Pose = new CameraPoseEnuPayload
                    {
                        PositionEnu = new EnuVec3Payload { East = 5, North = -10, Up = 8 },
                        ForwardEnu = new EnuVec3Payload { East = 0, North = 1, Up = 0 },
                        UpEnu = new EnuVec3Payload { East = 0, North = 0, Up = 1 }
                    },
                    HfovDeg = 75,
                    VfovDeg = 46,
                    Projection = ViewerCameraProjections.ThreePoint,
                    VerticalShiftRad = 0,
                    OrthoWidthMeters = 50
                }
            };
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var textPrompt = new FakeTextInputPromptService { ReturnInitialValue = true };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                textInputPromptService: textPrompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            Assert.IsTrue(drawer.IsReadOnlySchema);
            Assert.IsFalse(drawer.SaveViewSettingsCommand.CanExecute(null));
            Assert.IsTrue(drawer.CanSaveAsNewView);

            bool created = await coordinator.SaveAsNewViewAsync();
            Assert.IsTrue(created);
            Assert.AreEqual(1, adapter.SaveAsNewViewCalls.Count);
            Assert.IsEmpty(adapter.SavedSidecarStores, "Read-only schema (> 1) must not overwrite DataStorage sidecars.");
            Assert.AreEqual("Perspective 1 - Copy", coordinator.SelectedView!.Name);
            Assert.IsTrue(drawer.HasReadOnlySchemaWarning);
            Assert.That(drawer.ReadOnlySchemaWarningMessage, Does.Contain("SchemaVersion 2"));
        }

        [Test]
        public async Task SaveAsNewView_AutoSyncViewGeometry_OnTriggersExportAndUpdatesLoadedGeometry_OffRetainsLoadedGlbAndShowsStaleBanner()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-1", null, view1)
            };
            var host = new Fake3DTilesViewerHost
            {
                NextCameraStateToReturn = new CameraStatePayload
                {
                    Pose = new CameraPoseEnuPayload
                    {
                        PositionEnu = new EnuVec3Payload { East = 8, North = -14, Up = 9 },
                        ForwardEnu = new EnuVec3Payload { East = 0, North = 1, Up = 0 },
                        UpEnu = new EnuVec3Payload { East = 0, North = 0, Up = 1 }
                    },
                    HfovDeg = 70,
                    VfovDeg = 45,
                    Projection = ViewerCameraProjections.ThreePoint,
                    VerticalShiftRad = 0,
                    OrthoWidthMeters = 50
                }
            };
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var textPrompt = new FakeTextInputPromptService { ReturnInitialValue = true };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                textInputPromptService: textPrompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("view-1", coordinator.LoadedGeometryViewUniqueId);
            Assert.AreEqual("Perspective 1", coordinator.LoadedGeometryViewName);
            Assert.AreEqual(1, adapter.ExportedViewIds.Count);

            // 1. AutoSyncViewGeometry == false -> retains loaded .glb from view-1 and shows stale banner
            coordinator.AutoSyncViewGeometry = false;
            bool savedOff = await coordinator.SaveAsNewViewAsync();
            Assert.IsTrue(savedOff);
            string offViewId = coordinator.SelectedView!.UniqueId;
            Assert.AreEqual("Perspective 1 - Copy", coordinator.SelectedView.Name);
            Assert.AreEqual(1, adapter.ExportedViewIds.Count, "AutoSyncViewGeometry == false must retain loaded .glb without exporting.");
            Assert.AreEqual("view-1", coordinator.LoadedGeometryViewUniqueId);
            Assert.AreEqual("Perspective 1", coordinator.LoadedGeometryViewName);
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective 1", coordinator.StaleGeometryBannerMessage);
            Assert.IsTrue(coordinator.ViewsDrawer.HasStaleGeometryBanner);
            Assert.AreEqual("Showing geometry from Perspective 1", coordinator.ViewsDrawer.StaleGeometryBannerMessage);

            // 2. AutoSyncViewGeometry == true -> triggers clean export for new view and clears stale banner
            coordinator.AutoSyncViewGeometry = true;
            // Toggling back on exported offViewId; now save another copy while AutoSyncViewGeometry == true
            int exportsBeforeOnSave = adapter.ExportedViewIds.Count;
            bool savedOn = await coordinator.SaveAsNewViewAsync();
            Assert.IsTrue(savedOn);
            string onViewId = coordinator.SelectedView!.UniqueId;
            Assert.AreNotEqual(offViewId, onViewId);
            Assert.AreEqual(exportsBeforeOnSave + 1, adapter.ExportedViewIds.Count, "AutoSyncViewGeometry == true must export the newly created view.");
            Assert.AreEqual(onViewId, adapter.ExportedViewIds.Last());
            Assert.AreEqual(onViewId, coordinator.LoadedGeometryViewUniqueId);
            Assert.AreEqual(coordinator.SelectedView.Name, coordinator.LoadedGeometryViewName);
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);
            Assert.IsFalse(coordinator.ViewsDrawer.HasStaleGeometryBanner);
        }

        [Test]
        public void ManualRefresh_AndToggleAutoSyncOn_PreserveUserCameraOrbitDriftWithoutSendingSetCamera()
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

            // 1. User orbits on viewA while model becomes dirty -> manual Refresh exports .glb and clears dirty flag WITHOUT emitting setCamera/setSun or clearing drift
            coordinator.MarkDocumentDirty();
            Assert.IsTrue(coordinator.IsModelDirty);

            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 12.0, North = -18.0, Up = 9.0 },
                    ForwardEnu = new EnuVec3Payload { East = 0.2, North = 0.9, Up = -0.1 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.1, Up = 0.99 }
                },
                OrthoWidthMeters = 50.0
            });
            Assert.IsTrue(coordinator.ViewsDrawer.HasCameraPoseDrift);

            int camerasBeforeDirtyRefresh = host.SentCameras.Count;
            int sunsBeforeDirtyRefresh = host.SentSuns.Count;
            int exportsBeforeDirtyRefresh = adapter.ExportedViewIds.Count;

            coordinator.RefreshCommand.Execute(null);

            Assert.AreEqual(exportsBeforeDirtyRefresh + 1, adapter.ExportedViewIds.Count);
            Assert.AreEqual("view-a", adapter.ExportedViewIds.Last());
            Assert.IsFalse(coordinator.IsModelDirty);
            Assert.AreEqual(camerasBeforeDirtyRefresh, host.SentCameras.Count, "Manual Refresh must not emit setCamera and overwrite user orbit.");
            Assert.AreEqual(sunsBeforeDirtyRefresh, host.SentSuns.Count, "Manual Refresh must not emit setSun.");
            Assert.IsTrue(coordinator.ViewsDrawer.HasCameraPoseDrift, "Manual Refresh must preserve HasCameraPoseDrift.");

            // 2. With AutoSyncViewGeometry == false, switch to viewB, orbit, then click Refresh -> exports viewB & clears stale banner WITHOUT setCamera or clearing drift
            coordinator.AutoSyncViewGeometry = false;
            coordinator.SelectedView = viewB;
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.IsFalse(coordinator.ViewsDrawer.HasCameraPoseDrift);

            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 25.0, North = -30.0, Up = 14.0 },
                    ForwardEnu = new EnuVec3Payload { East = -0.4, North = 0.9, Up = -0.1 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.1, Up = 0.99 }
                },
                OrthoWidthMeters = 50.0
            });
            Assert.IsTrue(coordinator.ViewsDrawer.HasCameraPoseDrift);

            int camerasBeforeStaleRefresh = host.SentCameras.Count;
            int sunsBeforeStaleRefresh = host.SentSuns.Count;
            int exportsBeforeStaleRefresh = adapter.ExportedViewIds.Count;

            coordinator.RefreshCommand.Execute(null);

            Assert.AreEqual(exportsBeforeStaleRefresh + 1, adapter.ExportedViewIds.Count);
            Assert.AreEqual("view-b", adapter.ExportedViewIds.Last());
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);
            Assert.IsFalse(coordinator.ViewsDrawer.HasStaleGeometryBanner);
            Assert.AreEqual(camerasBeforeStaleRefresh, host.SentCameras.Count, "Manual Refresh with AutoSync Off must not emit setCamera.");
            Assert.AreEqual(sunsBeforeStaleRefresh, host.SentSuns.Count, "Manual Refresh with AutoSync Off must not emit setSun.");
            Assert.IsTrue(coordinator.ViewsDrawer.HasCameraPoseDrift, "Manual Refresh with AutoSync Off must preserve HasCameraPoseDrift.");

            // 3. Switch to viewC with AutoSyncViewGeometry == false, orbit, then toggle AutoSyncViewGeometry = true -> exports viewC & clears stale banner WITHOUT setCamera or clearing drift
            coordinator.SelectedView = viewC;
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.IsFalse(coordinator.ViewsDrawer.HasCameraPoseDrift);

            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 45.0, North = -45.0, Up = 32.0 },
                    ForwardEnu = new EnuVec3Payload { East = -0.5, North = 0.5, Up = -0.5 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                OrthoWidthMeters = 88.0
            });
            Assert.IsTrue(coordinator.ViewsDrawer.HasCameraPoseDrift);

            int camerasBeforeToggleOn = host.SentCameras.Count;
            int sunsBeforeToggleOn = host.SentSuns.Count;
            int exportsBeforeToggleOn = adapter.ExportedViewIds.Count;

            coordinator.AutoSyncViewGeometry = true;

            Assert.AreEqual(exportsBeforeToggleOn + 1, adapter.ExportedViewIds.Count);
            Assert.AreEqual("view-c", adapter.ExportedViewIds.Last());
            Assert.IsFalse(coordinator.HasStaleGeometryBanner);
            Assert.IsFalse(coordinator.ViewsDrawer.HasStaleGeometryBanner);
            Assert.AreEqual(camerasBeforeToggleOn, host.SentCameras.Count, "Toggling AutoSyncViewGeometry = true must not emit setCamera.");
            Assert.AreEqual(sunsBeforeToggleOn, host.SentSuns.Count, "Toggling AutoSyncViewGeometry = true must not emit setSun.");
            Assert.IsTrue(coordinator.ViewsDrawer.HasCameraPoseDrift, "Toggling AutoSyncViewGeometry = true must preserve HasCameraPoseDrift.");
            Assert.AreEqual(88.0, coordinator.ViewsDrawer.ActiveOrthoWidthMeters, 1e-9, "Toggling AutoSyncViewGeometry = true must preserve orbited ortho width.");
        }

        [Test]
        public void ViewsDrawerViewItem_HfovDisplayText_ShowsParallelForOrthographicAndTransitionsAcrossProjectionToggles()
        {
            var persp = new TilesViewerViewOption("view-persp", "Main Entry", isDefault3D: false, isPerspective: true, isActive: true);
            var ortho = new TilesViewerViewOption("view-ortho", "Axonometric", isDefault3D: false, isPerspective: false, isActive: false);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-persp", null, persp, ortho)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            ViewsDrawerViewItem perspItem = drawer.ViewItems.Single(v => v.UniqueId == "view-persp");
            ViewsDrawerViewItem orthoItem = drawer.ViewItems.Single(v => v.UniqueId == "view-ortho");

            Assert.IsFalse(perspItem.IsOrthographic);
            Assert.AreEqual("70°", perspItem.HfovDisplayText);
            Assert.IsTrue(orthoItem.IsOrthographic);
            Assert.AreEqual("Parallel", orthoItem.HfovDisplayText);

            var changedProps = new List<string?>();
            perspItem.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

            // Toggle perspective row -> Orthographic => "Parallel"
            drawer.SelectOrthographicCommand.Execute(null);
            Assert.IsTrue(perspItem.IsOrthographic);
            Assert.AreEqual("Parallel", perspItem.HfovDisplayText);
            Assert.Contains(nameof(ViewsDrawerViewItem.HfovDisplayText), changedProps);

            // Toggle back -> 2-Point => "70°"
            changedProps.Clear();
            drawer.SelectTwoPointCommand.Execute(null);
            Assert.IsFalse(perspItem.IsOrthographic);
            Assert.AreEqual("70°", perspItem.HfovDisplayText);
            Assert.Contains(nameof(ViewsDrawerViewItem.HfovDisplayText), changedProps);

            // Enable SyncRevitVfov => "Revit FOV", then Orthographic => "Parallel", then 3-Point => "Revit FOV"
            drawer.SyncRevitVfov = true;
            Assert.AreEqual("Revit FOV", perspItem.HfovDisplayText);

            drawer.SelectOrthographicCommand.Execute(null);
            Assert.AreEqual("Parallel", perspItem.HfovDisplayText);

            drawer.SelectThreePointCommand.Execute(null);
            Assert.AreEqual("Revit FOV", perspItem.HfovDisplayText);

            // Native Orthographic row overridden to 3-Point => "70°", then back to Match Revit => "Parallel"
            drawer.SelectedViewItem = orthoItem;
            ViewsDrawerViewItem activeOrthoItem = drawer.SelectedViewItem!;
            Assert.AreEqual("view-ortho", activeOrthoItem.UniqueId);
            Assert.AreEqual("Parallel", activeOrthoItem.HfovDisplayText);

            drawer.SelectThreePointCommand.Execute(null);
            Assert.IsFalse(activeOrthoItem.IsOrthographic);
            Assert.AreEqual("70°", activeOrthoItem.HfovDisplayText);

            drawer.MatchRevitProjectionCommand.Execute(null);
            Assert.IsTrue(activeOrthoItem.IsOrthographic);
            Assert.AreEqual("Parallel", activeOrthoItem.HfovDisplayText);
        }

        [Test]
        public async Task SaveAsNewView_AutoSyncViewGeometryOff_PerspectiveOverriddenToOrthographic_SyncsCameraHudAndNewViewSunWithoutExport()
        {
            var perspView = new TilesViewerViewOption("view-persp", "Main Perspective", isDefault3D: false, isPerspective: true, isActive: true);
            RevitSunState sourceSunState = CameraSunMath.CreateFromRevitSunSettings(
                RevitSunMode.StillImage,
                new DateTime(2026, 6, 21, 16, 0, 0, DateTimeKind.Utc),
                timeZoneHours: -5.0,
                usesDst: true);
            RevitSunState newViewSunState = CameraSunMath.CreateFromRevitSunSettings(
                RevitSunMode.StillImage,
                new DateTime(2026, 9, 22, 20, 30, 0, DateTimeKind.Utc),
                timeZoneHours: -5.0,
                usesDst: true);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-persp", null, perspView)
            };
            adapter.CameraSnapshotFactory = (viewId, frame) =>
            {
                TilesViewerViewOption match = adapter.ContextToReturn.EligibleViews.Single(
                    v => string.Equals(v.UniqueId, viewId, StringComparison.Ordinal));
                EnuPointMeters eyeEnu = frame.RevitInternalToEnu(new GeoPoint3D(0.0, -50.0, 15.0));
                EnuDirection fwdEnu = frame.RevitInternalDirectionToEnu(0.0, 1.0, -0.15).Normalized();
                EnuDirection upEnu = frame.RevitInternalDirectionToEnu(0.0, 0.15, 1.0).Normalized();
                CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(eyeEnu, fwdEnu, upEnu);
                RevitSunState sun = string.Equals(viewId, "view-persp", StringComparison.Ordinal)
                    ? sourceSunState
                    : newViewSunState;

                return new CameraSnapshotOutcome
                {
                    Succeeded = true,
                    Snapshot = new RevitCameraSnapshot(
                        viewUniqueId: match.UniqueId,
                        viewName: match.Name,
                        isDefault3D: match.IsDefault3D,
                        isPerspective: match.IsPerspective,
                        isLocked: false,
                        canSaveOrientation: !match.IsDefault3D,
                        hasSectionBox: false,
                        revitHfovDegrees: 62.0,
                        revitVfovDegrees: 38.0,
                        orthoWidthMeters: 75.0,
                        usedFovFallback: false,
                        poseEnu: pose,
                        effectiveProjection: match.IsPerspective
                            ? CameraProjectionMode.ThreePoint
                            : CameraProjectionMode.Orthographic,
                        sunState: sun)
                };
            };

            var host = new Fake3DTilesViewerHost
            {
                NextCameraStateToReturn = new CameraStatePayload
                {
                    Pose = new CameraPoseEnuPayload
                    {
                        PositionEnu = new EnuVec3Payload { East = 12, North = -20, Up = 14 },
                        ForwardEnu = new EnuVec3Payload { East = 0, North = 1, Up = -0.2 },
                        UpEnu = new EnuVec3Payload { East = 0, North = 0.2, Up = 0.98 }
                    },
                    HfovDeg = 70,
                    VfovDeg = 45,
                    Projection = ViewerCameraProjections.Orthographic,
                    VerticalShiftRad = 0,
                    OrthoWidthMeters = 75
                }
            };
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var textPrompt = new FakeTextInputPromptService { ReturnInitialValue = true };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                textInputPromptService: textPrompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            drawer.SelectOrthographicCommand.Execute(null);
            Assert.IsTrue(drawer.IsProjectionOverridden);
            Assert.AreEqual(true, host.SentCameras.Last().IsProjectionOverride);

            host.RaiseCameraChanged(new CameraChangedPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 12, North = -20, Up = 14 },
                    ForwardEnu = new EnuVec3Payload { East = 0, North = 1, Up = -0.2 },
                    UpEnu = new EnuVec3Payload { East = 0, North = 0.2, Up = 0.98 }
                },
                OrthoWidthMeters = 75
            });
            Assert.IsTrue(drawer.HasCameraPoseDrift);

            coordinator.AutoSyncViewGeometry = false;
            int exportsBefore = adapter.ExportedViewIds.Count;
            int camerasBefore = host.SentCameras.Count;
            int sunsBefore = host.SentSuns.Count;

            bool saved = await coordinator.SaveAsNewViewAsync();

            Assert.IsTrue(saved);
            Assert.AreEqual(exportsBefore, adapter.ExportedViewIds.Count, "AutoSyncViewGeometry == false must not call ExportViewToGlb.");
            Assert.IsNotNull(coordinator.SelectedView);
            Assert.IsFalse(coordinator.SelectedView!.IsPerspective, "Orthographic projection must create a native Isometric View3D.");
            Assert.IsTrue(coordinator.HasStaleGeometryBanner);
            Assert.IsFalse(drawer.HasCameraPoseDrift, "SaveAsNewViewAsync must keep HasCameraPoseDrift cleared.");
            Assert.AreEqual(CameraProjectionMode.Orthographic, drawer.EffectiveProjection);
            Assert.IsFalse(drawer.IsProjectionOverridden, "New Isometric View3D is natively Orthographic with no override.");

            Assert.AreEqual(camerasBefore + 1, host.SentCameras.Count, "SaveAsNewViewAsync with AutoSync off must emit setCamera to sync HUD/projection.");
            SetCameraPayload syncedCamera = host.SentCameras.Last();
            Assert.AreEqual(true, syncedCamera.PreservePosition);
            Assert.AreEqual(ViewerCameraProjections.Orthographic, syncedCamera.Projection);
            Assert.IsNull(syncedCamera.IsProjectionOverride);

            Assert.AreEqual(sunsBefore + 1, host.SentSuns.Count, "SaveAsNewViewAsync with AutoSync off must emit setSun for the new view.");
            SetSunPayload syncedSun = host.SentSuns.Last();
            Assert.AreEqual(newViewSunState.IsoUtc, syncedSun.IsoUtc);
            Assert.AreEqual(newViewSunState.SourceLabel, syncedSun.SourceLabel);
            Assert.IsFalse(syncedSun.IsOverride);
        }

        [Test]
        public void ResetProjectionToRevit_WithSavedProjectionOverrideInBaselineAndSnapshot_ClearsOverrideAndStaysNativeAcrossSnapshotReapply()
        {
            var perspective = new TilesViewerViewOption("view-persp", "Main Entry", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext context = BuildContext("view-persp", null, perspective);
            context.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                DocumentTitle = context.DocumentTitle,
                ActiveViewUniqueId = "view-persp",
                Views = new[]
                {
                    new RevitCameraViewInfo("view-persp", "Main Entry", false, true, isLocked: false, canSaveOrientation: true, false, true)
                },
                StorageState = ViewCameraSidecarStorageState.Valid,
                SidecarStore = new ViewCameraSidecarStore
                {
                    SchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion,
                    StoredSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion,
                    Sidecars = new Dictionary<string, ViewCameraSidecar>(StringComparer.Ordinal)
                    {
                        ["view-persp"] = new ViewCameraSidecar
                        {
                            HfovDegrees = 70.0,
                            SyncRevitVfov = false,
                            ProjectionOverride = CameraProjectionMode.TwoPoint,
                            VerticalShiftRad = -0.15
                        }
                    }
                }
            };

            RevitCameraSnapshot? savedOverrideSnapshot = null;
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            adapter.CameraSnapshotFactory = (viewId, frame) =>
            {
                EnuPointMeters eyeEnu = frame.RevitInternalToEnu(new GeoPoint3D(0.0, -50.0, 15.0));
                EnuDirection fwdEnu = frame.RevitInternalDirectionToEnu(0.0, 1.0, -0.15).Normalized();
                EnuDirection upEnu = frame.RevitInternalDirectionToEnu(0.0, 0.15, 1.0).Normalized();
                CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(
                    eyeEnu,
                    fwdEnu,
                    upEnu,
                    verticalShiftRad: -0.15);
                RevitSunState sun = CameraSunMath.CreateFromRevitSunSettings(
                    RevitSunMode.StillImage,
                    new DateTime(2026, 6, 21, 18, 0, 0, DateTimeKind.Utc),
                    timeZoneHours: -5.0,
                    usesDst: true);

                savedOverrideSnapshot = new RevitCameraSnapshot(
                    viewUniqueId: "view-persp",
                    viewName: "Main Entry",
                    isDefault3D: false,
                    isPerspective: true,
                    isLocked: false,
                    canSaveOrientation: true,
                    hasSectionBox: false,
                    revitHfovDegrees: 62.0,
                    revitVfovDegrees: 38.0,
                    orthoWidthMeters: CameraFovMath.DefaultOrthoWidthMeters,
                    usedFovFallback: false,
                    poseEnu: pose,
                    effectiveProjection: CameraProjectionMode.TwoPoint,
                    sunState: sun);

                return new CameraSnapshotOutcome
                {
                    Succeeded = true,
                    Snapshot = savedOverrideSnapshot
                };
            };

            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            ViewsDrawerViewModel drawer = coordinator.ViewsDrawer;
            Assert.IsNotNull(savedOverrideSnapshot);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, drawer.EffectiveProjection);
            Assert.IsTrue(drawer.IsProjectionOverridden);
            Assert.IsTrue(drawer.CanResetProjectionToRevit);
            Assert.AreEqual(ViewerCameraProjections.TwoPoint, host.SentCameras.Last().Projection);
            Assert.AreEqual(true, host.SentCameras.Last().IsProjectionOverride);

            // Reset via ResetProjectionToRevit() -> clears saved TwoPoint override back to native ThreePoint
            drawer.ResetProjectionToRevit();

            Assert.AreEqual(CameraProjectionMode.ThreePoint, drawer.EffectiveProjection);
            Assert.IsFalse(drawer.IsProjectionOverridden);
            Assert.IsFalse(drawer.CanResetProjectionToRevit);
            Assert.IsTrue(drawer.HasUnsavedSidecarChanges);

            SetCameraPayload resetPayload = host.SentCameras.Last();
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, resetPayload.Projection);
            Assert.AreEqual(true, resetPayload.PreservePosition);
            Assert.IsNull(resetPayload.IsProjectionOverride);
            Assert.AreEqual(0.0, resetPayload.VerticalShiftRad, 1e-12);

            SetCameraPayload? rebuiltPayload = drawer.BuildCurrentSetCameraPayload(preservePosition: true);
            Assert.IsNotNull(rebuiltPayload);
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, rebuiltPayload!.Projection);
            Assert.IsNull(rebuiltPayload.IsProjectionOverride);

            // Reapplying a snapshot whose EffectiveProjection reflects the previously saved TwoPoint override
            // must honor the cleared draft sidecar and stay on native ThreePoint.
            SetCameraPayload reappliedPayload = drawer.ApplyCameraSnapshot(savedOverrideSnapshot!);
            Assert.AreEqual(CameraProjectionMode.ThreePoint, drawer.EffectiveProjection);
            Assert.IsFalse(drawer.IsProjectionOverridden);
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, reappliedPayload.Projection);
            Assert.IsNull(reappliedPayload.IsProjectionOverride);

            // Direct SetProjection(ThreePoint) from TwoPoint likewise stays native ThreePoint.
            drawer.SetProjection(CameraProjectionMode.TwoPoint);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, drawer.EffectiveProjection);
            drawer.SetProjection(CameraProjectionMode.ThreePoint);

            SetCameraPayload setNativePayload = host.SentCameras.Last();
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, setNativePayload.Projection);
            Assert.IsNull(setNativePayload.IsProjectionOverride);
            Assert.AreEqual(CameraProjectionMode.ThreePoint, drawer.EffectiveProjection);

            SetCameraPayload? rebuiltAfterDirectSet = drawer.BuildCurrentSetCameraPayload();
            Assert.IsNotNull(rebuiltAfterDirectSet);
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, rebuiltAfterDirectSet!.Projection);
            Assert.IsNull(rebuiltAfterDirectSet.IsProjectionOverride);
        }
    }
}
