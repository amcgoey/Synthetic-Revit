using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Web.WebView2.Core;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Commands;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Features.TilesViewer.Views;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.GoogleMaps;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class TilesViewerRevitTests : RevitIsolatedDocumentFixture
    {
        private sealed class FakeConfigProvider : IGoogleMapsConfigProvider
        {
            public GoogleMapsRuntimeConfig Config { get; set; } = new GoogleMapsRuntimeConfig(null, GoogleMapsConfigSource.None);
            public GoogleMapsRuntimeConfig GetConfig() => Config;
            public void InvalidateCache() { }
        }

        private sealed class NoOpHost : I3DTilesViewerHost
        {
            public event Action? ReadyReceived { add { } remove { } }
            public event Action<string>? InitializedReceived { add { } remove { } }
            public event Action<string, string?>? TilesStatusReceived { add { } remove { } }
            public event Action<string>? InteractionModeChangedReceived { add { } remove { } }
            public event Action<double, double, bool>? ModelMovedReceived { add { } remove { } }
            public event Action<IReadOnlyList<EnuPoint2DPayload>>? LotBoundaryDrawnReceived { add { } remove { } }
            public event Action<double>? StreetGradePickedReceived { add { } remove { } }
            public event EventHandler<CameraStatePayload>? CameraStateReceived { add { } remove { } }
            public event EventHandler<CameraChangedPayload>? CameraChangedReceived { add { } remove { } }
            public event Action<string, string>? ErrorReceived { add { } remove { } }
            public event Action<string, string>? LogReceived { add { } remove { } }
            public event Action<string>? ProcessFailed { add { } remove { } }

            public void Start() { }
            public void SendInit(InitPayload payload) { }
            public void SendLoadModel(LoadModelPayload payload, byte[] glbBytes) { }
            public void SendUpdatePlacement(UpdatePlacementPayload payload) { }
            public void SendSetInteractionMode(SetInteractionModePayload payload) { }
            public void SendSetLotBoundaries(SetLotBoundariesPayload payload) { }
            public void SendSetCamera(SetCameraPayload payload) { }
            public void SendSetSun(SetSunPayload payload) { }
            public void SendSetSafeFrame(SetSafeFramePayload payload) { }
            public Task<CameraStatePayload?> RequestCameraStateAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult<CameraStatePayload?>(null);
            public Task<CaptureImageResult> CaptureImageAsync(CaptureImageRequest request, CancellationToken cancellationToken = default) =>
                Task.FromResult(new CaptureImageResult());
            public void SendFlyToModel() { }
            public void Reload() { }
            public void Recreate() { }
            public void Dispose() { }
        }

        [Test]
        public void WebView2_GetAvailableBrowserVersionString_SucceedsWithoutSpawningProcess()
        {
            int beforeCount = Process.GetProcessesByName("msedgewebview2").Length;
            string version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            int afterCount = Process.GetProcessesByName("msedgewebview2").Length;

            Assert.IsFalse(string.IsNullOrWhiteSpace(version), "Expected WebView2 Evergreen Runtime to be installed.");
            Assert.AreEqual(beforeCount, afterCount, "GetAvailableBrowserVersionString must not spawn msedgewebview2.exe.");
        }

        [Test]
        public void TilesViewerCommandAvailability_GatesOnOpenProjectAndConfiguredKey(UIApplication uiapp)
        {
            var fakeConfig = new FakeConfigProvider();
            var availability = new TilesViewerCommandAvailability(fakeConfig);

            // Null active doc -> false
            if (uiapp.ActiveUIDocument == null)
            {
                Assert.IsFalse(availability.IsCommandAvailable(uiapp, new CategorySet()));
            }
            Assert.IsFalse(availability.IsAvailableForDocument(null));

            // Open project doc (headless tracked), unconfigured -> false
            Document projDoc = NewTrackedProjectDocument(UnitSystem.Imperial);
            Assert.IsFalse(availability.IsAvailableForDocument(projDoc));

            // Configured project doc -> true
            fakeConfig.Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable);
            Assert.IsTrue(availability.IsAvailableForDocument(projDoc));

            // Family doc -> false even when configured
            string familyTemplate = FindFamilyTemplatePath();
            Assert.IsFalse(string.IsNullOrEmpty(familyTemplate), "Expected a Revit family template (.rft) to test family document gating.");
            Document familyDoc = TrackDocument(App.NewFamilyDocument(familyTemplate));
            Assert.IsTrue(familyDoc.IsFamilyDocument);
            Assert.IsFalse(availability.IsAvailableForDocument(familyDoc));

            // Parameterless default constructor uses WorkstationGoogleMapsConfigProvider.Shared
            var sharedAvailability = new TilesViewerCommandAvailability();
            bool expectedShared = WorkstationGoogleMapsConfigProvider.Shared.GetConfig().IsConfigured;
            Assert.AreEqual(expectedShared, sharedAvailability.IsAvailableForDocument(projDoc));
            Assert.IsFalse(sharedAvailability.IsAvailableForDocument(familyDoc));
        }

        private string FindFamilyTemplatePath()
        {
            string root = App.FamilyTemplatePath;
            if (!string.IsNullOrEmpty(root) && System.IO.Directory.Exists(root))
            {
                string? template = System.IO.Directory.GetFiles(root, "*.rft", System.IO.SearchOption.AllDirectories)
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(template))
                {
                    return template!;
                }
            }

            string projectRoot = TestPathHelper.GetProjectRoot();
            string repoTemplate = System.IO.Path.Combine(projectRoot, "src", "Assets", "Templates", $"Detail Item{App.VersionNumber}.rft");
            return System.IO.File.Exists(repoTemplate) ? repoTemplate : string.Empty;
        }

        [Test]
        public void TilesViewerWindow_WpfBindingSmokeHarness_AndPinAboveRevit_ZeroBindingErrors(UIApplication uiapp)
        {
            int beforeProcesses = Process.GetProcessesByName("msedgewebview2").Length;
            bool priorSuppress = ProgressCoordinator.SuppressUI;
            ProgressCoordinator.SuppressUI = true;
            try
            {
                var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
                var adapter = new FakeTilesViewerAdapter
                {
                    ContextToReturn = new TilesViewerDocumentContext
                    {
                        DocumentTitle = "SmokeProject.rvt",
                        ActiveViewUniqueId = "view-1",
                        EligibleViews = new[] { view },
                        GeolocationContext = new Synthetic.Platform.Geolocation.GeolocationReadContextOutcome
                        {
                            Succeeded = true,
                            StorageState = Synthetic.Platform.Geolocation.GeolocationStorageState.None,
                            NativeLatitudeDegrees = 0.0,
                            NativeLongitudeDegrees = 0.0,
                            Levels = new[]
                            {
                                new Synthetic.Platform.Geolocation.RevitLevelInfo("Level 1", 0.0)
                            }
                        }
                    }
                };
                var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
                var config = new FakeConfigProvider
                {
                    Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
                };

                using var coordinator = new TilesViewerCoordinator(dispatcher, new NoOpHost(), config);
                coordinator.InitializeSession();
                coordinator.LocateDrawer.SearchQuery = "Boston";
                coordinator.LocateDrawer.SearchCandidates.Add(
                    new GoogleMapsGeocodeCandidate("Boston, MA, USA", 42.3601, -71.0589));
                coordinator.LocateDrawer.ApplyLotBoundaryDrawn(new[]
                {
                    new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                    new EnuPoint2DPayload { East = 15.0, North = 0.0 },
                    new EnuPoint2DPayload { East = 15.0, North = 15.0 }
                });
                Assert.IsTrue(coordinator.HasUnsavedLocationBanner);
                Assert.IsTrue(coordinator.HasDefaultPreviewBanner);
                using var harness = new WpfBindingSmokeHarness();

                var window = new TilesViewerWindow(uiapp.MainWindowHandle)
                {
                    DataContext = coordinator
                };

                window.Loaded += (_, __) =>
                {
                    coordinator.ActiveInspectorTab = TilesViewerInspectorTab.Views;
                    Assert.IsTrue(coordinator.IsViewsTabActive);
                    Assert.IsFalse(coordinator.IsLocateTabActive);
                    coordinator.ViewsDrawer.HfovDegrees = 82.0;
                    coordinator.ViewsDrawer.ApplyCameraChanged(new CameraChangedPayload
                    {
                        Pose = new CameraPoseEnuPayload
                        {
                            PositionEnu = new EnuVec3Payload { East = 1.0, North = 2.0, Up = 3.0 },
                            ForwardEnu = new EnuVec3Payload { East = 0.0, North = 1.0, Up = 0.0 },
                            UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                        },
                        VerticalShiftRad = 0.0,
                        OrthoWidthMeters = 50.0
                    });
                    Assert.IsTrue(coordinator.ViewsDrawer.ShowUnsavedSidecarIndicator);
                    Assert.IsTrue(coordinator.ViewsDrawer.HasCameraPoseDrift);
                    coordinator.ViewsDrawer.SyncRevitVfov = true;
                    coordinator.ViewsDrawer.SyncRevitVfov = false;
                    coordinator.ViewsDrawer.TimeOfDayMinutes = 15 * 60 + 30;
                    coordinator.ViewsDrawer.UseRevitSunCommand.Execute(null);
                    coordinator.ViewsDrawer.SetReadOnlySchemaState(true, 2);
                    coordinator.ViewsDrawer.SetReadOnlySchemaState(false, 1);
                    coordinator.ActiveInspectorTab = TilesViewerInspectorTab.Locate;

                    coordinator.PinAboveRevit = true;
                    if (uiapp.MainWindowHandle != IntPtr.Zero)
                    {
                        Assert.AreEqual(uiapp.MainWindowHandle, new WindowInteropHelper(window).Owner);
                        Assert.IsFalse(window.ShowInTaskbar);
                    }

                    coordinator.PinAboveRevit = false;
                    Assert.AreEqual(IntPtr.Zero, new WindowInteropHelper(window).Owner);
                    Assert.IsTrue(window.ShowInTaskbar);
                };

                WpfBindingSmokeHarness.ExerciseWindow(window, clearDataContextOnClose: true);
                harness.AssertNoBindingErrors("TilesViewerWindow");
            }
            finally
            {
                ProgressCoordinator.SuppressUI = priorSuppress;
            }

            int afterProcesses = Process.GetProcessesByName("msedgewebview2").Length;
            Assert.AreEqual(beforeProcesses, afterProcesses, "No-op host smoke test must not spawn msedgewebview2.exe.");
        }

        [Test]
        public void RevitTilesViewerAdapter_IsolatedDoc_HarvestsViewsAndExportsGlb()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D? view3d = null;

            doc.ExecuteTransaction("Create Wall and View3D", FailurePipelines.ObserveOnly(), () =>
            {
                Level? level = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .FirstOrDefault();
                Assert.IsNotNull(level);

                Wall.Create(
                    doc,
                    Line.CreateBound(new XYZ(0, 0, 0), new XYZ(15, 0, 0)),
                    level!.Id,
                    structural: false);

                ViewFamilyType? vft = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(v => v.ViewFamily == ViewFamily.ThreeDimensional);
                Assert.IsNotNull(vft);

                view3d = View3D.CreateIsometric(doc, vft!.Id);
                view3d.Name = "TilesViewer Test 3D";
            });

            var adapter = new RevitTilesViewerAdapter(doc);
            TilesViewerDocumentContext context = adapter.HarvestViewerContext();

            Assert.IsTrue(context.EligibleViews.Any(v => v.UniqueId == view3d!.UniqueId));

            GlbExportResult export = adapter.ExportViewToGlb(view3d!.UniqueId, CancellationToken.None);
            Assert.AreEqual(GlbExportStatus.Success, export.Status);
            Assert.Greater(export.TriangleCount, 0);
        }

        [Test]
        public void DocumentClosing_MultiDoc_ClosesViewerOnlyWhenPinnedDocumentCloses(UIApplication uiapp)
        {
            Document docA = NewTrackedProjectDocument(UnitSystem.Imperial);
            Document docB = NewTrackedProjectDocument(UnitSystem.Imperial);

            var adapter = new FakeTilesViewerAdapter();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var config = new FakeConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
            };

            using var coordinator = new TilesViewerCoordinator(dispatcher, new NoOpHost(), config);
            var window = new TilesViewerWindow(uiapp.MainWindowHandle)
            {
                DataContext = coordinator
            };

            var bridge = new TilesViewerDocumentEventBridge(window, coordinator, docA);
            window.Closed += (_, __) => bridge.MarkWindowClosed();
            bridge.Subscribe(uiapp.Application);

            try
            {
                window.Show();
                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => { }));
                Assert.IsTrue(window.IsLoaded, "Viewer window should be loaded after Show().");
                Assert.IsTrue(bridge.IsSubscribed);
                Assert.IsFalse(bridge.IsClosed);

                // Closing unrelated Project B must leave the viewer open and subscribed.
                docB.Close(false);
                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                Assert.IsTrue(window.IsLoaded, "Closing unrelated Project B must leave viewer open.");
                Assert.IsTrue(bridge.IsSubscribed);
                Assert.IsFalse(bridge.IsClosed);

                // Closing pinned Project A must unsubscribe immediately in Revit context and close the window.
                docA.Close(false);
                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                Assert.IsFalse(bridge.IsSubscribed, "DocumentClosing must unsubscribe immediately in Revit context.");
                Assert.IsTrue(bridge.IsClosed, "Bridge must be marked closed when pinned document closes.");
                Assert.IsFalse(window.IsLoaded, "Viewer window must close when pinned document closes.");
            }
            finally
            {
                bridge.UnsubscribeInRevitContext(uiapp.Application);
                if (window.IsLoaded)
                {
                    window.Close();
                }
            }
        }

        [Test]
        public void RevitTilesViewerAdapter_SaveAndDeleteGeolocationAnchor_SuppressesDocumentChangedAndKeepsIsModelDirtyFalse(UIApplication uiapp)
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            var noOpHost = new NoOpHost();
            var fakeConfig = new FakeConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
            };

            TilesViewerDocumentEventBridge? bridge = null;
            var realAdapter = new RevitTilesViewerAdapter(
                doc,
                suppressDocumentChanged: () => bridge?.BeginSuppressDocumentChanged() ?? new NoOpDisposable());
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(realAdapter);

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                noOpHost,
                fakeConfig,
                scheduleDebounce: (_, callback) =>
                {
                    callback();
                    return new NoOpDisposable();
                });

            var window = new TilesViewerWindow(uiapp.MainWindowHandle)
            {
                DataContext = coordinator
            };

            bridge = new TilesViewerDocumentEventBridge(window, coordinator, doc);
            window.Closed += (_, __) => bridge.MarkWindowClosed();
            bridge.Subscribe(uiapp.Application);

            try
            {
                coordinator.InitializeSession();
                noOpHost.GetType(); // keep reference
                if (coordinator.SelectedView == null && coordinator.EligibleViews.Count > 0)
                {
                    coordinator.SelectedView = coordinator.EligibleViews[0];
                }
                Assert.IsFalse(coordinator.IsModelDirty);
                var anchor = new Synthetic.Platform.Geolocation.GeolocationAnchor
                {
                    SchemaVersion = 1,
                    LatitudeDegrees = 42.3601,
                    LongitudeDegrees = -71.0589,
                    TrueNorthAngleDegrees = 25.0
                };

                TilesViewerGeolocationMutationOutcome saveOutcome = realAdapter.SaveGeolocationAnchor(anchor);
                Assert.IsTrue(saveOutcome.Mutation.Succeeded, saveOutcome.Mutation.ErrorMessage);
                Assert.AreEqual(
                    Synthetic.Platform.Geolocation.GeolocationStorageState.Valid,
                    saveOutcome.RefreshedContext?.GeolocationContext?.StorageState);

                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                Assert.IsFalse(coordinator.IsModelDirty, "Viewer-initiated SaveGeolocationAnchor must not trigger IsModelDirty.");

                TilesViewerGeolocationMutationOutcome deleteOutcome = realAdapter.DeleteGeolocationAnchor();
                Assert.IsTrue(deleteOutcome.Mutation.Succeeded, deleteOutcome.Mutation.ErrorMessage);
                Assert.AreEqual(
                    Synthetic.Platform.Geolocation.GeolocationStorageState.None,
                    deleteOutcome.RefreshedContext?.GeolocationContext?.StorageState);

                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                Assert.IsFalse(coordinator.IsModelDirty, "Viewer-initiated DeleteGeolocationAnchor must not trigger IsModelDirty.");
            }
            finally
            {
                bridge.UnsubscribeInRevitContext(uiapp.Application);
                if (window.IsLoaded)
                {
                    window.Close();
                }
            }
        }

        [Test]
        public void RevitTilesViewerAdapter_SaveViewSidecars_SuppressesDocumentChangedAndKeepsIsModelDirtyFalse(UIApplication uiapp)
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            var noOpHost = new NoOpHost();
            var fakeConfig = new FakeConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
            };

            TilesViewerDocumentEventBridge? bridge = null;
            var realAdapter = new RevitTilesViewerAdapter(
                doc,
                suppressDocumentChanged: () => bridge?.BeginSuppressDocumentChanged() ?? new NoOpDisposable());
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(realAdapter);

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                noOpHost,
                fakeConfig,
                scheduleDebounce: (_, callback) =>
                {
                    callback();
                    return new NoOpDisposable();
                });

            var window = new TilesViewerWindow(uiapp.MainWindowHandle)
            {
                DataContext = coordinator
            };

            bridge = new TilesViewerDocumentEventBridge(window, coordinator, doc);
            window.Closed += (_, __) => bridge.MarkWindowClosed();
            bridge.Subscribe(uiapp.Application);

            try
            {
                coordinator.InitializeSession();
                if (coordinator.SelectedView == null && coordinator.EligibleViews.Count > 0)
                {
                    coordinator.SelectedView = coordinator.EligibleViews[0];
                }

                Assert.IsNotNull(coordinator.SelectedView, "Expected at least one eligible 3D view in template.");
                Assert.IsFalse(coordinator.IsModelDirty);

                string activeViewId = coordinator.SelectedView!.UniqueId;
                var store = new ViewCameraSidecarStore();
                store.Sidecars[activeViewId] = new ViewCameraSidecar
                {
                    HfovDegrees = 84.0,
                    SyncRevitVfov = false,
                    ProjectionOverride = CameraProjectionMode.TwoPoint,
                    VerticalShiftRad = 0.12,
                    TimeOfDayOverrideIso = "2026-06-21T19:30:00Z",
                    Extensions = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [ViewsDrawerViewModel.TilesViewerExtensionKey] = "{\"preset\":\"revit-test\"}"
                    }
                };

                CameraSidecarSaveOutcome saveOutcome = realAdapter.SaveViewSidecars(store);
                Assert.IsTrue(saveOutcome.Succeeded, saveOutcome.ErrorMessage);

                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                Assert.IsFalse(
                    coordinator.IsModelDirty,
                    "Viewer-initiated SaveViewSidecars must suppress DocumentChanged and keep IsModelDirty false.");

                CameraViewsAndSidecarsOutcome reloaded = realAdapter.ReadCameraContext();
                Assert.IsTrue(reloaded.Succeeded, reloaded.ErrorMessage);
                Assert.AreEqual(ViewCameraSidecarStorageState.Valid, reloaded.StorageState);
                Assert.IsTrue(reloaded.SidecarStore.Sidecars.ContainsKey(activeViewId));
                ViewCameraSidecar persisted = reloaded.SidecarStore.Sidecars[activeViewId];
                Assert.AreEqual(84.0, persisted.HfovDegrees, 1e-6);
                Assert.AreEqual(CameraProjectionMode.TwoPoint, persisted.ProjectionOverride);
                Assert.AreEqual(0.12, persisted.VerticalShiftRad!.Value, 1e-6);
                Assert.AreEqual("2026-06-21T19:30:00Z", persisted.TimeOfDayOverrideIso);
                Assert.AreEqual("{\"preset\":\"revit-test\"}", persisted.Extensions[ViewsDrawerViewModel.TilesViewerExtensionKey]);
            }
            finally
            {
                bridge.UnsubscribeInRevitContext(uiapp.Application);
                if (window.IsLoaded)
                {
                    window.CloseWithoutPrompt();
                }
            }
        }

        [Test]
        public void SingleItemSelectionService_OwnerFallbackSuppressionAndSmokeBind_WorksCleanly(UIApplication uiapp)
        {
            IntPtr originalMainHandle = RevitWindowHelper.MainWindowHandle;
            bool priorSuppress = ProgressCoordinator.SuppressUI;
            try
            {
                RevitWindowHelper.MainWindowHandle = uiapp.MainWindowHandle;

                // 1. Custom owner handle takes precedence; zero falls back to RevitWindowHelper.MainWindowHandle.
                IntPtr activeOwner = IntPtr.Zero;
                var service = new WindowsSingleItemSelectionService(() => activeOwner);
                Assert.AreEqual(RevitWindowHelper.MainWindowHandle, service.ResolveOwnerHandle());

                var syntheticViewerWindow = new TilesViewerWindow(uiapp.MainWindowHandle);
                syntheticViewerWindow.Show();
                try
                {
                    IntPtr viewerHwnd = new WindowInteropHelper(syntheticViewerWindow).Handle;
                    Assert.AreNotEqual(IntPtr.Zero, viewerHwnd);
                    activeOwner = viewerHwnd;
                    Assert.AreEqual(viewerHwnd, service.ResolveOwnerHandle());

                    using var harness = new WpfBindingSmokeHarness();
                    var options = new[]
                    {
                        new UserPickerOption("0", "Linked (Shared): Site.rvt", "42.360100°, -71.058900° — Shared site 'Survey'"),
                        new UserPickerOption("1", "Linked (Unshared): Annex.rvt", "42.361000°, -71.059500° — Unshared link")
                    };
                    SingleItemSelectionWindow pickerWindow = service.CreateWindow(
                        "Acquire Geolocation Anchor",
                        "Select a model:",
                        options);
                    Assert.AreEqual(viewerHwnd, new WindowInteropHelper(pickerWindow).Owner);
                    WpfBindingSmokeHarness.ExerciseWindow(pickerWindow, clearDataContextOnClose: true);
                    harness.AssertNoBindingErrors("SingleItemSelectionWindow(UserPickerOption)");
                }
                finally
                {
                    if (syntheticViewerWindow.IsLoaded)
                    {
                        syntheticViewerWindow.Close();
                    }
                }

                // 2. Suppressible wrapper blocks inner call when SuppressUI is true and delegates when false.
                var innerFake = new FakeSingleItemSelectionService { OptionIndexToReturn = 0 };
                var suppressible = new SuppressibleSingleItemSelectionService(() => ProgressCoordinator.SuppressUI, innerFake);
                var testOptions = new[] { new UserPickerOption("0", "Site.rvt") };

                ProgressCoordinator.SuppressUI = true;
                Assert.IsNull(suppressible.PickOption("Title", "Prompt", testOptions));
                Assert.AreEqual(0, innerFake.CallCount);

                ProgressCoordinator.SuppressUI = false;
                UserPickerOption? picked = suppressible.PickOption("Title", "Prompt", testOptions);
                Assert.IsNotNull(picked);
                Assert.AreEqual("0", picked!.Id);
                Assert.AreEqual(1, innerFake.CallCount);
            }
            finally
            {
                ProgressCoordinator.SuppressUI = priorSuppress;
                RevitWindowHelper.MainWindowHandle = originalMainHandle;
            }
        }

        [Test]
        public void TilesViewerWindow_ManualDirtyClose_PromptsSaveDiscardCancel_AndCloseWithoutPromptBypassesPrompt(UIApplication uiapp)
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = new TilesViewerDocumentContext
                {
                    DocumentTitle = "DirtyClose.rvt",
                    ActiveViewUniqueId = "view-1",
                    EligibleViews = new[] { view },
                    GeolocationContext = new Synthetic.Platform.Geolocation.GeolocationReadContextOutcome
                    {
                        Succeeded = true,
                        StorageState = Synthetic.Platform.Geolocation.GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new Synthetic.Platform.Geolocation.GeolocationAnchor
                        {
                            SchemaVersion = 1,
                            LatitudeDegrees = 42.3601,
                            LongitudeDegrees = -71.0589
                        }
                    }
                }
            };
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var config = new FakeConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
            };
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Cancel
            };

            using var coordinator = new TilesViewerCoordinator(dispatcher, new NoOpHost(), config, promptService: promptService);
            var window = new TilesViewerWindow(uiapp.MainWindowHandle)
            {
                DataContext = coordinator
            };

            try
            {
                window.Show();
                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => { }));
                coordinator.LocateDrawer.TrueNorthAngleDegrees = 35.0;
                Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

                // Cancel -> stays open
                window.Close();
                PumpDispatcher(window.Dispatcher);
                Assert.IsTrue(window.IsLoaded);
                Assert.AreEqual(1, promptService.SaveDiscardCancelPrompts.Count);
                Assert.IsEmpty(adapter.SavedAnchors);

                // Save fails -> stays open with error banner
                adapter.MutationOutcomeOverride = new Synthetic.Platform.Geolocation.GeolocationMutationOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Simulated close save failure."
                };
                promptService.SaveDiscardCancelResult = UnsavedChangesChoice.Save;
                window.Close();
                PumpDispatcher(window.Dispatcher);
                Assert.IsTrue(window.IsLoaded);
                Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);

                // Save succeeds -> saves and closes via scheduled CloseWithoutPrompt()
                adapter.MutationOutcomeOverride = null;
                window.Close();
                PumpDispatcher(window.Dispatcher);
                Assert.AreEqual(1, adapter.SavedAnchors.Count, "Expected SaveLocationAsync to persist anchor on close.");
                Assert.IsFalse(coordinator.LocateDrawer.IsDirty, "Expected IsDirty to clear after save.");
                Assert.IsFalse(
                    window.IsLoaded,
                    $"Expected window to close after save; ErrorBanner='{coordinator.LocateDrawer.ErrorBannerMessage}', Prompts={promptService.SaveDiscardCancelPrompts.Count}.");
                Assert.AreEqual(35.0, adapter.SavedAnchors[0].TrueNorthAngleDegrees, 1e-6);
            }
            finally
            {
                if (window.IsLoaded)
                {
                    window.CloseWithoutPrompt();
                }
            }
        }

        [Test]
        public void DocumentClosing_WhenDirty_ClosesViaCloseWithoutPromptWithoutPrompting(UIApplication uiapp)
        {
            Document docA = NewTrackedProjectDocument(UnitSystem.Imperial);
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = new TilesViewerDocumentContext
                {
                    DocumentTitle = docA.Title,
                    ActiveViewUniqueId = "view-1",
                    EligibleViews = new[] { view },
                    GeolocationContext = new Synthetic.Platform.Geolocation.GeolocationReadContextOutcome
                    {
                        Succeeded = true,
                        StorageState = Synthetic.Platform.Geolocation.GeolocationStorageState.Valid,
                        StoredSchemaVersion = 1,
                        StoredAnchor = new Synthetic.Platform.Geolocation.GeolocationAnchor
                        {
                            SchemaVersion = 1,
                            LatitudeDegrees = 42.3601,
                            LongitudeDegrees = -71.0589
                        }
                    }
                }
            };
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var config = new FakeConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
            };
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Cancel
            };

            using var coordinator = new TilesViewerCoordinator(dispatcher, new NoOpHost(), config, promptService: promptService);
            var window = new TilesViewerWindow(uiapp.MainWindowHandle)
            {
                DataContext = coordinator
            };

            var bridge = new TilesViewerDocumentEventBridge(window, coordinator, docA);
            window.Closed += (_, __) => bridge.MarkWindowClosed();
            bridge.Subscribe(uiapp.Application);

            try
            {
                window.Show();
                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => { }));
                coordinator.LocateDrawer.TrueNorthAngleDegrees = 50.0;
                Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

                docA.Close(false);
                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));

                Assert.IsFalse(window.IsLoaded, "DocumentClosing must close dirty viewer without prompting.");
                Assert.IsEmpty(promptService.SaveDiscardCancelPrompts);
                Assert.IsFalse(bridge.IsSubscribed);
                Assert.IsTrue(bridge.IsClosed);
            }
            finally
            {
                bridge.UnsubscribeInRevitContext(uiapp.Application);
                if (window.IsLoaded)
                {
                    window.CloseWithoutPrompt();
                }
            }
        }

        [Test]
        public void RevitTilesViewerAdapter_DetectsDefaultDisplayUnitFromRevitLengthUnits()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            var adapter = new RevitTilesViewerAdapter(doc);

            var expectedMappings = new[]
            {
                (UnitTypeId.FeetFractionalInches, ViewerDisplayUnit.ArchitecturalFeetInches),
                (UnitTypeId.Feet, ViewerDisplayUnit.DecimalFeet),
                (UnitTypeId.Inches, ViewerDisplayUnit.DecimalFeet),
                (UnitTypeId.FractionalInches, ViewerDisplayUnit.DecimalFeet),
                (UnitTypeId.Meters, ViewerDisplayUnit.Metric),
                (UnitTypeId.Centimeters, ViewerDisplayUnit.Metric),
                (UnitTypeId.Millimeters, ViewerDisplayUnit.Metric),
                (UnitTypeId.Decimeters, ViewerDisplayUnit.Metric)
            };

            foreach ((ForgeTypeId unitTypeId, ViewerDisplayUnit expected) in expectedMappings)
            {
                doc.ExecuteTransaction("Set Length Unit", FailurePipelines.ObserveOnly(), () =>
                {
                    Units units = doc.GetUnits();
                    FormatOptions formatOptions = units.GetFormatOptions(SpecTypeId.Length);
                    formatOptions.SetUnitTypeId(unitTypeId);
                    units.SetFormatOptions(SpecTypeId.Length, formatOptions);
                    doc.SetUnits(units);
                });

                TilesViewerDocumentContext ctx = adapter.HarvestViewerContext();
                Assert.AreEqual(expected, ctx.DefaultDisplayUnit, $"Mismatch for {unitTypeId.TypeId}.");
            }
        }

        [Test]
        public void RevitTilesViewerAdapter_SyncGeolocationToRevit_UpdatesNativeSiteSuppressesDirtyAndClearsDrift(UIApplication uiapp)
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            var noOpHost = new NoOpHost();
            var fakeConfig = new FakeConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
            };

            TilesViewerDocumentEventBridge? bridge = null;
            var realAdapter = new RevitTilesViewerAdapter(
                doc,
                suppressDocumentChanged: () => bridge?.BeginSuppressDocumentChanged() ?? new NoOpDisposable());
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(realAdapter);

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                noOpHost,
                fakeConfig,
                scheduleDebounce: (_, callback) =>
                {
                    callback();
                    return new NoOpDisposable();
                });

            var window = new TilesViewerWindow(uiapp.MainWindowHandle)
            {
                DataContext = coordinator
            };

            bridge = new TilesViewerDocumentEventBridge(window, coordinator, doc);
            window.Closed += (_, __) => bridge.MarkWindowClosed();
            bridge.Subscribe(uiapp.Application);

            try
            {
                coordinator.InitializeSession();
                if (coordinator.SelectedView == null && coordinator.EligibleViews.Count > 0)
                {
                    coordinator.SelectedView = coordinator.EligibleViews[0];
                }

                Assert.IsFalse(coordinator.IsModelDirty);

                var anchor = new Synthetic.Platform.Geolocation.GeolocationAnchor
                {
                    SchemaVersion = 1,
                    LatitudeDegrees = 40.7128,
                    LongitudeDegrees = -74.0060,
                    TrueNorthAngleDegrees = 18.0
                };

                TilesViewerGeolocationMutationOutcome saveOutcome = realAdapter.SaveGeolocationAnchor(anchor);
                Assert.IsTrue(saveOutcome.Mutation.Succeeded, saveOutcome.Mutation.ErrorMessage);
                coordinator.LocateDrawer.ApplyContext(saveOutcome.RefreshedContext!);
                Assert.IsFalse(coordinator.LocateDrawer.NativeDrifted);

                // Introduce native Revit geolocation drift while DocumentChanged suppression is active for setup
                using (bridge.BeginSuppressDocumentChanged())
                {
                    doc.ExecuteTransaction("Simulate Native Revit Drift", FailurePipelines.ObserveOnly(), () =>
                    {
                        const double degToRad = Math.PI / 180.0;
                        doc.SiteLocation.Latitude = 34.0522 * degToRad;
                        doc.SiteLocation.Longitude = -118.2437 * degToRad;
                    });
                }

                TilesViewerDocumentContext driftedCtx = realAdapter.HarvestViewerContext();
                coordinator.LocateDrawer.ApplyContext(driftedCtx);
                Assert.IsTrue(coordinator.LocateDrawer.NativeDrifted);

                TilesViewerGeolocationSyncOutcome syncOutcome = realAdapter.SyncGeolocationToRevit(anchor);
                Assert.IsTrue(syncOutcome.Sync.Succeeded, syncOutcome.Sync.ErrorMessage);
                Assert.IsNotNull(syncOutcome.RefreshedContext?.GeolocationContext);

                const double radToDeg = 180.0 / Math.PI;
                Assert.AreEqual(40.7128, doc.SiteLocation.Latitude * radToDeg, 1e-4);
                Assert.AreEqual(-74.0060, doc.SiteLocation.Longitude * radToDeg, 1e-4);
                Assert.AreEqual(18.0, doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero).Angle * radToDeg, 1e-2);

                coordinator.LocateDrawer.ApplyContext(syncOutcome.RefreshedContext!);
                Assert.IsFalse(coordinator.LocateDrawer.NativeDrifted);

                window.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                Assert.IsFalse(coordinator.IsModelDirty, "Viewer-initiated SyncGeolocationToRevit must not trigger IsModelDirty.");
            }
            finally
            {
                bridge.UnsubscribeInRevitContext(uiapp.Application);
                if (window.IsLoaded)
                {
                    window.CloseWithoutPrompt();
                }
            }
        }

        [Test]
        public void LocateDrawer_WpfBindingSmokeHarness_WithDriftAndSchemaWarning_ZeroBindingErrors(UIApplication uiapp)
        {
            bool priorSuppress = ProgressCoordinator.SuppressUI;
            ProgressCoordinator.SuppressUI = true;
            try
            {
                var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
                var adapter = new FakeTilesViewerAdapter
                {
                    ContextToReturn = new TilesViewerDocumentContext
                    {
                        DocumentTitle = "DriftSmoke.rvt",
                        ActiveViewUniqueId = "view-1",
                        EligibleViews = new[] { view },
                        GeolocationContext = new Synthetic.Platform.Geolocation.GeolocationReadContextOutcome
                        {
                            Succeeded = true,
                            StorageState = Synthetic.Platform.Geolocation.GeolocationStorageState.Valid,
                            StoredSchemaVersion = 1,
                            StoredAnchor = new Synthetic.Platform.Geolocation.GeolocationAnchor
                            {
                                SchemaVersion = 1,
                                LatitudeDegrees = 42.3601,
                                LongitudeDegrees = -71.0589,
                                NativeBaseline = new Synthetic.Platform.Geolocation.NativeRevitBaseline
                                {
                                    LatitudeDegrees = 40.0,
                                    LongitudeDegrees = -70.0
                                }
                            },
                            NativeLatitudeDegrees = 42.3601,
                            NativeLongitudeDegrees = -71.0589
                        }
                    }
                };
                var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
                var config = new FakeConfigProvider
                {
                    Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
                };

                using var coordinator = new TilesViewerCoordinator(dispatcher, new NoOpHost(), config);
                coordinator.InitializeSession();
                Assert.IsTrue(coordinator.LocateDrawer.NativeDrifted);
                adapter.PropertyLineImportOutcomeToReturn = new PropertyLineImportOutcome
                {
                    Succeeded = true,
                    SelectedCount = 1,
                    IgnoredNonPropertyLineCount = 1
                };
                coordinator.LocateDrawer.ImportPropertyLinesCommand.Execute(null);
                Assert.IsTrue(coordinator.LocateDrawer.HasWarningBanner);

                using var harness = new WpfBindingSmokeHarness();
                var window = new TilesViewerWindow(uiapp.MainWindowHandle)
                {
                    DataContext = coordinator
                };
                WpfBindingSmokeHarness.ExerciseWindow(window, clearDataContextOnClose: true);
                harness.AssertNoBindingErrors("TilesViewerWindow_DriftSmoke");

                // Also exercise CorruptAnchor schema warning banner bindings
                adapter.ContextToReturn = new TilesViewerDocumentContext
                {
                    DocumentTitle = "CorruptSmoke.rvt",
                    ActiveViewUniqueId = "view-1",
                    EligibleViews = new[] { view },
                    GeolocationContext = new Synthetic.Platform.Geolocation.GeolocationReadContextOutcome
                    {
                        Succeeded = true,
                        StorageState = Synthetic.Platform.Geolocation.GeolocationStorageState.CorruptAnchor
                    }
                };
                using var corruptCoordinator = new TilesViewerCoordinator(
                    new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter),
                    new NoOpHost(),
                    config);
                corruptCoordinator.InitializeSession();
                Assert.IsTrue(corruptCoordinator.LocateDrawer.HasSchemaWarningBanner);

                var corruptWindow = new TilesViewerWindow(uiapp.MainWindowHandle)
                {
                    DataContext = corruptCoordinator
                };
                WpfBindingSmokeHarness.ExerciseWindow(corruptWindow, clearDataContextOnClose: true);
                harness.AssertNoBindingErrors("TilesViewerWindow_SchemaWarningSmoke");
            }
            finally
            {
                ProgressCoordinator.SuppressUI = priorSuppress;
            }
        }

        [Test]
        public void RevitTilesViewerAdapter_ImportSelectedPropertyLines_TransformsToSharedFeetAndRejectsOpenLoop()
        {
            string fixturePath = Path.Combine(
                TestPathHelper.GetProjectRoot(),
                "tests",
                "Assets",
                "test_models",
                "PropertyLineTestFixture2023.rvt");

            if (!File.Exists(fixturePath))
            {
                Assert.Ignore(
                    $"Pending checked-in Revit 2023 PropertyLine test fixture at '{fixturePath}' (tracked in #391).");
            }

            Document doc = OpenIsolatedModelCopy(fixturePath);

            List<PropertyLine> propertyLines = new FilteredElementCollector(doc)
                .OfClass(typeof(PropertyLine))
                .Cast<PropertyLine>()
                .ToList();
            Assert.GreaterOrEqual(
                propertyLines.Count,
                2,
                "Expected at least 1 closed PropertyLine and 1 open PropertyLine in PropertyLineTestFixture2023.rvt.");

            Element? nonPropertyLine = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .FirstOrDefault(e => !(e is PropertyLine));
            Assert.IsNotNull(nonPropertyLine, "Expected at least one non-PropertyLine element in the fixture.");

            // Apply a non-identity ActiveProjectLocation (East/North/Elevation shift + True North rotation)
            doc.ExecuteTransaction("Configure Non-Identity Shared Site", FailurePipelines.ObserveOnly(), () =>
            {
                ProjectLocation activeLocation = doc.ActiveProjectLocation;
                Assert.IsNotNull(activeLocation);
                ProjectPosition current = activeLocation.GetProjectPosition(XYZ.Zero);
                var shifted = new ProjectPosition(
                    current.EastWest + 5000.0,
                    current.NorthSouth - 3000.0,
                    current.Elevation + 15.0,
                    35.0 * (Math.PI / 180.0));
                activeLocation.SetProjectPosition(XYZ.Zero, shifted);
                doc.Regenerate();
            });

            Transform internalToShared = doc.ActiveProjectLocation.GetTotalTransform().Inverse;
            Assert.IsFalse(internalToShared.IsIdentity, "Expected non-identity ActiveProjectLocation transform.");

            // Empty selection returns clean empty outcome
            PropertyLineImportOutcome emptyOutcome = new RevitTilesViewerAdapter(
                doc,
                selectedIdsOverride: Array.Empty<ElementId>()).ImportSelectedPropertyLines();
            Assert.IsTrue(emptyOutcome.Succeeded);
            Assert.AreEqual(0, emptyOutcome.SelectedCount);
            Assert.IsEmpty(emptyOutcome.ImportedPolygons);
            Assert.AreEqual(0, emptyOutcome.IgnoredNonPropertyLineCount);
            Assert.IsEmpty(emptyOutcome.Warnings);

            // Missing UIDocument without selectedIdsOverride returns failure outcome
            PropertyLineImportOutcome missingUiDocOutcome = new RevitTilesViewerAdapter(doc).ImportSelectedPropertyLines();
            Assert.IsFalse(missingUiDocOutcome.Succeeded);
            Assert.IsNotEmpty(missingUiDocOutcome.ErrorMessage);

            // Classify closed vs open PropertyLines dynamically via adapter seam
            var closedPropertyLines = new List<PropertyLine>();
            var openPropertyLines = new List<PropertyLine>();
            foreach (PropertyLine pl in propertyLines)
            {
                PropertyLineImportOutcome single = new RevitTilesViewerAdapter(
                    doc,
                    selectedIdsOverride: new[] { pl.Id }).ImportSelectedPropertyLines();
                Assert.IsTrue(single.Succeeded, single.ErrorMessage);

                if (single.ImportedPolygons.Count > 0 && single.Warnings.Count == 0)
                {
                    closedPropertyLines.Add(pl);
                }
                else if (single.ImportedPolygons.Count == 0 && single.Warnings.Count == 1)
                {
                    openPropertyLines.Add(pl);
                }
            }

            Assert.GreaterOrEqual(
                closedPropertyLines.Count,
                1,
                "Expected at least 1 valid closed PropertyLine in PropertyLineTestFixture2023.rvt.");
            Assert.GreaterOrEqual(
                openPropertyLines.Count,
                1,
                "Expected at least 1 open/unclosed PropertyLine in PropertyLineTestFixture2023.rvt.");

            PropertyLine closedPl = closedPropertyLines[0];
            PropertyLine openPl = openPropertyLines[0];

            // Combined selection: 1 closed PropertyLine + 1 open PropertyLine + 1 non-PropertyLine element
            PropertyLineImportOutcome combined = new RevitTilesViewerAdapter(
                doc,
                selectedIdsOverride: new[] { closedPl.Id, openPl.Id, nonPropertyLine!.Id }).ImportSelectedPropertyLines();

            Assert.IsTrue(combined.Succeeded, combined.ErrorMessage);
            Assert.AreEqual(3, combined.SelectedCount);
            Assert.AreEqual(1, combined.IgnoredNonPropertyLineCount);
            Assert.GreaterOrEqual(combined.ImportedPolygons.Count, 1);
            Assert.AreEqual(1, combined.Warnings.Count);

            // Independently extract raw Internal tessellation points for closedPl and verify exact Shared Feet transform & CCW winding
            List<XYZ> rawInternalPoints = ExtractRawInternalTessellationPoints(closedPl);
            Assert.GreaterOrEqual(rawInternalPoints.Count, 3);

            foreach (LotBoundaryPolygon poly in combined.ImportedPolygons)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(poly.Name));
                Assert.GreaterOrEqual(poly.Vertices.Count, 3);
                Assert.Greater(ComputeSignedArea(poly.Vertices), 0.0, "Imported polygon must be normalized to CCW.");

                foreach (LotBoundaryVertex vertex in poly.Vertices)
                {
                    bool matchedShared = rawInternalPoints.Any(pt =>
                    {
                        XYZ expectedShared = internalToShared.OfPoint(pt);
                        double de = expectedShared.X - vertex.EastFeet;
                        double dn = expectedShared.Y - vertex.NorthFeet;
                        return Math.Sqrt((de * de) + (dn * dn)) <= 0.015;
                    });
                    Assert.IsTrue(
                        matchedShared,
                        $"Imported vertex ({vertex.EastFeet:F3}, {vertex.NorthFeet:F3}) did not match GetTotalTransform().Inverse of PropertyLine geometry.");

                    bool matchesUntransformedInternal = rawInternalPoints.Any(pt =>
                    {
                        double de = pt.X - vertex.EastFeet;
                        double dn = pt.Y - vertex.NorthFeet;
                        return Math.Sqrt((de * de) + (dn * dn)) <= 0.015;
                    });
                    Assert.IsFalse(
                        matchesUntransformedInternal,
                        "Imported vertex matched untransformed Internal coordinates instead of Shared Feet.");
                }
            }
        }

        [Test]
        public void RevitTilesViewerAdapter_UpdateRevitView_SuppressesDocumentChangedAndKeepsIsModelDirtyFalse(UIApplication uiapp)
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D targetView = null!;

            doc.ExecuteTransaction("Create Writable Perspective View", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .First(t => t.ViewFamily == ViewFamily.ThreeDimensional);
                targetView = View3D.CreatePerspective(doc, vft.Id);
                targetView.Name = "Update Suppress Persp";
            });

            var noOpHost = new NoOpHost();
            var fakeConfig = new FakeConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
            };

            TilesViewerDocumentEventBridge? bridge = null;
            var realAdapter = new RevitTilesViewerAdapter(
                doc,
                suppressDocumentChanged: () => bridge?.BeginSuppressDocumentChanged() ?? new NoOpDisposable());
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(realAdapter);

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                noOpHost,
                fakeConfig,
                scheduleDebounce: (_, callback) =>
                {
                    callback();
                    return new NoOpDisposable();
                });

            var window = new TilesViewerWindow(uiapp.MainWindowHandle)
            {
                DataContext = coordinator
            };

            bridge = new TilesViewerDocumentEventBridge(window, coordinator, doc);
            window.Closed += (_, __) => bridge.MarkWindowClosed();
            bridge.Subscribe(uiapp.Application);

            try
            {
                coordinator.InitializeSession();
                Assert.IsFalse(coordinator.IsModelDirty);

                var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
                var pose = CameraFovMath.BuildPoseFromRevitOrientation(
                    new EnuPointMeters(14.0, -22.0, 9.0),
                    new EnuDirection(0.0, 1.0, -0.1).Normalized(),
                    new EnuDirection(0.0, 0.0, 1.0));

                CameraWriteOutcome outcome = realAdapter.UpdateRevitView(
                    new UpdateRevitViewRequest
                    {
                        ViewUniqueId = targetView.UniqueId,
                        PoseEnu = pose,
                        HfovDegrees = 75.0,
                        VfovDegrees = 46.0,
                        EffectiveProjection = CameraProjectionMode.ThreePoint,
                        ViewSidecarToSave = new ViewCameraSidecar { HfovDegrees = 75.0 }
                    },
                    frame);

                Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
                PumpDispatcher(window.Dispatcher);
                Assert.IsFalse(
                    coordinator.IsModelDirty,
                    "Viewer-initiated UpdateRevitView must suppress DocumentChanged so IsModelDirty stays false.");
            }
            finally
            {
                bridge.UnsubscribeInRevitContext(uiapp.Application);
                if (window.IsLoaded)
                {
                    window.CloseWithoutPrompt();
                }
            }
        }

        [Test]
        public void RevitTilesViewerAdapter_SaveAsNewView3D_SuppressesDocumentChangedAndKeepsIsModelDirtyFalse(UIApplication uiapp)
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D sourceView = null!;

            doc.ExecuteTransaction("Create Source View For SaveAs Suppression", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .First(t => t.ViewFamily == ViewFamily.ThreeDimensional);
                sourceView = View3D.CreatePerspective(doc, vft.Id);
                sourceView.Name = "SaveAs Suppress Source";
            });

            var noOpHost = new NoOpHost();
            var fakeConfig = new FakeConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.EnvironmentVariable)
            };

            TilesViewerDocumentEventBridge? bridge = null;
            var realAdapter = new RevitTilesViewerAdapter(
                doc,
                suppressDocumentChanged: () => bridge?.BeginSuppressDocumentChanged() ?? new NoOpDisposable());
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(realAdapter);

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                noOpHost,
                fakeConfig,
                scheduleDebounce: (_, callback) =>
                {
                    callback();
                    return new NoOpDisposable();
                });

            var window = new TilesViewerWindow(uiapp.MainWindowHandle)
            {
                DataContext = coordinator
            };

            bridge = new TilesViewerDocumentEventBridge(window, coordinator, doc);
            window.Closed += (_, __) => bridge.MarkWindowClosed();
            bridge.Subscribe(uiapp.Application);

            try
            {
                coordinator.InitializeSession();
                Assert.IsFalse(coordinator.IsModelDirty);

                var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
                var pose = CameraFovMath.BuildPoseFromRevitOrientation(
                    new EnuPointMeters(14.0, -22.0, 9.0),
                    new EnuDirection(0.0, 1.0, -0.1).Normalized(),
                    new EnuDirection(0.0, 0.0, 1.0));

                CameraWriteOutcome outcome = realAdapter.SaveAsNewView3D(
                    new SaveAsNewViewRequest
                    {
                        SourceViewUniqueId = sourceView.UniqueId,
                        NewViewName = "SaveAs Suppress Copy",
                        PoseEnu = pose,
                        HfovDegrees = 75.0,
                        VfovDegrees = 46.0,
                        EffectiveProjection = CameraProjectionMode.ThreePoint,
                        ViewSidecarToSave = new ViewCameraSidecar { HfovDegrees = 75.0 }
                    },
                    frame);

                Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
                PumpDispatcher(window.Dispatcher);
                Assert.IsFalse(
                    coordinator.IsModelDirty,
                    "Viewer-initiated SaveAsNewView3D must suppress DocumentChanged so IsModelDirty stays false.");
            }
            finally
            {
                bridge.UnsubscribeInRevitContext(uiapp.Application);
                if (window.IsLoaded)
                {
                    window.CloseWithoutPrompt();
                }
            }
        }

        [Test]
        public void SuppressibleTextInputPromptService_WhenSuppressUiTrue_ReturnsNullWithoutOpeningModal()
        {
            bool priorSuppress = ProgressCoordinator.SuppressUI;
            try
            {
                ProgressCoordinator.SuppressUI = true;
                var inner = new FakeTextInputPromptService { ResponseToReturn = "ShouldNotBeCalled" };
                var suppressible = new SuppressibleTextInputPromptService(() => ProgressCoordinator.SuppressUI, inner);

                string? result = suppressible.PromptText("Save As New View3D", "Enter name:", "View - Copy");

                Assert.IsNull(result);
                Assert.AreEqual(0, inner.CallCount);
            }
            finally
            {
                ProgressCoordinator.SuppressUI = priorSuppress;
            }
        }

        private static List<XYZ> ExtractRawInternalTessellationPoints(PropertyLine propertyLine)
        {
            var points = new List<XYZ>();
            using var options = new Options
            {
                ComputeReferences = false,
                IncludeNonVisibleObjects = false
            };

            GeometryElement? geometry = propertyLine.get_Geometry(options);
            if (geometry != null)
            {
                CollectRawInternalPoints(geometry, Transform.Identity, points);
            }

            return points;
        }

        private static void CollectRawInternalPoints(
            GeometryElement geometry,
            Transform currentTransform,
            List<XYZ> points)
        {
            foreach (GeometryObject obj in geometry)
            {
                if (obj is Curve curve)
                {
                    foreach (XYZ pt in curve.Tessellate())
                    {
                        points.Add(currentTransform.OfPoint(pt));
                    }
                }
                else if (obj is PolyLine polyLine)
                {
                    foreach (XYZ pt in polyLine.GetCoordinates())
                    {
                        points.Add(currentTransform.OfPoint(pt));
                    }
                }
                else if (obj is GeometryInstance instance)
                {
                    GeometryElement? symbolGeom = instance.GetSymbolGeometry();
                    if (symbolGeom != null)
                    {
                        CollectRawInternalPoints(symbolGeom, currentTransform.Multiply(instance.Transform), points);
                    }
                }
                else if (obj is GeometryElement nested)
                {
                    CollectRawInternalPoints(nested, currentTransform, points);
                }
            }
        }

        private static double ComputeSignedArea(IReadOnlyList<LotBoundaryVertex> vertices)
        {
            double sum = 0.0;
            for (int i = 0; i < vertices.Count; i++)
            {
                LotBoundaryVertex a = vertices[i];
                LotBoundaryVertex b = vertices[(i + 1) % vertices.Count];
                sum += (a.EastFeet * b.NorthFeet) - (b.EastFeet * a.NorthFeet);
            }

            return 0.5 * sum;
        }

        private static void PumpDispatcher(System.Windows.Threading.Dispatcher dispatcher)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        [Test]
        public void RevitPinnedDocumentSaveHelper_SavesGeolocationAnchorAndViewSidecarsSynchronouslyOnLiveDocument()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            var adapter = new RevitTilesViewerAdapter(doc);
            TilesViewerDocumentContext context = adapter.HarvestViewerContext();
            Assert.IsNotEmpty(context.EligibleViews, "Expected at least one eligible 3D view in template.");

            string activeViewId = context.EligibleViews[0].UniqueId;
            var anchor = new GeolocationAnchor
            {
                SchemaVersion = GeolocationAnchor.CurrentSchemaVersion,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 31.5,
                Provenance = "Manual"
            };
            var sidecarStore = new ViewCameraSidecarStore();
            sidecarStore.Sidecars[activeViewId] = new ViewCameraSidecar
            {
                HfovDegrees = 86.0,
                SyncRevitVfov = false,
                ProjectionOverride = CameraProjectionMode.TwoPoint,
                VerticalShiftRad = 0.14,
                TimeOfDayOverrideIso = "2026-06-21T19:45:00Z",
                Extensions = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [ViewsDrawerViewModel.TilesViewerExtensionKey] = "{\"pinnedSwitch\":true}"
                }
            };

            int suppressInvocations = 0;
            var request = new TilesViewerPinnedDocumentSaveRequest
            {
                GeolocationAnchor = anchor,
                SidecarStore = sidecarStore
            };

            TilesViewerPinnedDocumentSaveOutcome outcome = RevitPinnedDocumentSaveHelper.Save(
                doc,
                request,
                suppressDocumentChanged: () =>
                {
                    suppressInvocations++;
                    return new NoOpDisposable();
                });

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsTrue(outcome.LocateAttempted);
            Assert.IsTrue(outcome.LocateSucceeded);
            Assert.IsTrue(outcome.ViewsAttempted);
            Assert.IsTrue(outcome.ViewsSucceeded);
            Assert.AreEqual(2, suppressInvocations, "Both Locate and Views saves must invoke document-changed suppression.");

            // Verify both payloads actually persisted in Extensible Storage on the live document
            var geoAdapter = new RevitGeolocationAdapter(doc);
            GeolocationReadContextOutcome reloadedGeo = geoAdapter.ReadContext();
            Assert.AreEqual(GeolocationStorageState.Valid, reloadedGeo.StorageState);
            Assert.IsNotNull(reloadedGeo.StoredAnchor);
            Assert.AreEqual(31.5, reloadedGeo.StoredAnchor!.TrueNorthAngleDegrees, 1e-6);

            var cameraAdapter = new RevitCameraAdapter(doc);
            CameraViewsAndSidecarsOutcome reloadedCamera = cameraAdapter.ReadViewsAndSidecars();
            Assert.IsTrue(reloadedCamera.Succeeded, reloadedCamera.ErrorMessage);
            Assert.AreEqual(ViewCameraSidecarStorageState.Valid, reloadedCamera.StorageState);
            Assert.IsTrue(reloadedCamera.SidecarStore.Sidecars.ContainsKey(activeViewId));
            ViewCameraSidecar persisted = reloadedCamera.SidecarStore.Sidecars[activeViewId];
            Assert.AreEqual(86.0, persisted.HfovDegrees, 1e-6);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, persisted.ProjectionOverride);
            Assert.AreEqual(0.14, persisted.VerticalShiftRad!.Value, 1e-6);
            Assert.AreEqual("2026-06-21T19:45:00Z", persisted.TimeOfDayOverrideIso);
            Assert.AreEqual("{\"pinnedSwitch\":true}", persisted.Extensions[ViewsDrawerViewModel.TilesViewerExtensionKey]);

            // Newer-schema sidecar payload must fail safely without overwriting
            var newerSchemaRequest = new TilesViewerPinnedDocumentSaveRequest
            {
                SidecarStore = new ViewCameraSidecarStore
                {
                    SchemaVersion = 2,
                    StoredSchemaVersion = 2,
                    IsReadOnlySchema = true
                }
            };
            TilesViewerPinnedDocumentSaveOutcome roSchemaOutcome = RevitPinnedDocumentSaveHelper.Save(doc, newerSchemaRequest);
            Assert.IsFalse(roSchemaOutcome.Succeeded);
            Assert.IsTrue(roSchemaOutcome.ViewsAttempted);
            Assert.IsFalse(roSchemaOutcome.ViewsSucceeded);
            Assert.IsTrue(roSchemaOutcome.ViewsIsReadOnlySchema);
        }

        [Test]
        public void RevitPinnedDocumentSaveHelper_NullClosedAndReadOnlyDocuments_FailSafelyWithoutThrowing()
        {
            var request = new TilesViewerPinnedDocumentSaveRequest
            {
                GeolocationAnchor = new GeolocationAnchor
                {
                    SchemaVersion = GeolocationAnchor.CurrentSchemaVersion,
                    LatitudeDegrees = 42.3601,
                    LongitudeDegrees = -71.0589
                },
                SidecarStore = new ViewCameraSidecarStore()
            };

            // 1. Null document
            TilesViewerPinnedDocumentSaveOutcome nullOutcome = RevitPinnedDocumentSaveHelper.Save(null, request);
            Assert.IsFalse(nullOutcome.Succeeded);
            Assert.IsFalse(nullOutcome.LocateAttempted);
            Assert.IsFalse(nullOutcome.ViewsAttempted);
            Assert.IsFalse(string.IsNullOrWhiteSpace(nullOutcome.ErrorMessage));

            // 2. Closed / invalid document
            Document tempDoc = NewTrackedProjectDocument(UnitSystem.Imperial);
            tempDoc.Close(false);
            Assert.IsFalse(tempDoc.IsValidObject);

            TilesViewerPinnedDocumentSaveOutcome closedOutcome = RevitPinnedDocumentSaveHelper.Save(tempDoc, request);
            Assert.IsFalse(closedOutcome.Succeeded);
            Assert.IsFalse(closedOutcome.LocateAttempted);
            Assert.IsFalse(closedOutcome.ViewsAttempted);
            Assert.IsFalse(string.IsNullOrWhiteSpace(closedOutcome.ErrorMessage));

            // 3. Read-only document
            string tempDir = Path.Combine(Path.GetTempPath(), "SyntheticPinnedDocRo_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string tempRvtPath = Path.Combine(tempDir, "ReadOnlyPinnedDoc.rvt");
            Document? roDoc = null;
            try
            {
                Document seedDoc = NewTrackedProjectDocument(UnitSystem.Imperial);
                seedDoc.SaveAs(tempRvtPath, new SaveAsOptions { OverwriteExistingFile = true });
                seedDoc.Close(false);

                File.SetAttributes(tempRvtPath, FileAttributes.ReadOnly);
                roDoc = TrackDocument(App.OpenDocumentFile(tempRvtPath));
                Assert.IsTrue(
                    roDoc.IsReadOnly || roDoc.IsReadOnlyFile,
                    "Expected opened read-only .rvt file to report Document.IsReadOnly or Document.IsReadOnlyFile == true.");

                TilesViewerPinnedDocumentSaveOutcome roOutcome = RevitPinnedDocumentSaveHelper.Save(roDoc, request);
                Assert.IsFalse(roOutcome.Succeeded);
                Assert.IsFalse(roOutcome.LocateAttempted);
                Assert.IsFalse(roOutcome.ViewsAttempted);
                StringAssert.Contains("read-only", roOutcome.ErrorMessage);
            }
            finally
            {
                if (roDoc != null && roDoc.IsValidObject)
                {
                    roDoc.Close(false);
                }

                if (File.Exists(tempRvtPath))
                {
                    File.SetAttributes(tempRvtPath, FileAttributes.Normal);
                    File.Delete(tempRvtPath);
                }

                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { /* best-effort cleanup */ }
                }
            }
        }

        private sealed class NoOpDisposable : IDisposable
        {
            public void Dispose() { }
        }
    }
}
