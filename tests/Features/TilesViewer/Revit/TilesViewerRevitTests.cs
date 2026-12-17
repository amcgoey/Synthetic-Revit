using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
            public event Action<string, string>? ErrorReceived { add { } remove { } }
            public event Action<string, string>? LogReceived { add { } remove { } }
            public event Action<string>? ProcessFailed { add { } remove { } }

            public void Start() { }
            public void SendInit(InitPayload payload) { }
            public void SendLoadModel(LoadModelPayload payload, byte[] glbBytes) { }
            public void SendUpdatePlacement(UpdatePlacementPayload payload) { }
            public void SendSetInteractionMode(SetInteractionModePayload payload) { }
            public void SendSetLotBoundaries(SetLotBoundariesPayload payload) { }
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

        private static void PumpDispatcher(System.Windows.Threading.Dispatcher dispatcher)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        private sealed class NoOpDisposable : IDisposable
        {
            public void Dispose() { }
        }
    }
}
