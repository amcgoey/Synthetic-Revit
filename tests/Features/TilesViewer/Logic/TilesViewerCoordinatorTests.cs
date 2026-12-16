using System;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.GoogleMaps;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class TilesViewerCoordinatorTests
    {
        private sealed class FakeGoogleMapsConfigProvider : IGoogleMapsConfigProvider
        {
            public GoogleMapsRuntimeConfig Config { get; set; } = new GoogleMapsRuntimeConfig(
                "AIzaFakeKey1234567890",
                GoogleMapsConfigSource.EnvironmentVariable);

            public GoogleMapsRuntimeConfig GetConfig() => Config;
            public void InvalidateCache() { }
        }

        private static TilesViewerDocumentContext BuildContext(
            string activeViewId,
            params TilesViewerViewOption[] views)
        {
            return new TilesViewerDocumentContext
            {
                DocumentTitle = "TestProject.rvt",
                ActiveViewUniqueId = activeViewId,
                EligibleViews = views,
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = new GeolocationAnchor
                    {
                        SchemaVersion = 1,
                        LatitudeDegrees = 42.3601,
                        LongitudeDegrees = -71.0589
                    }
                }
            };
        }

        [Test]
        public void InitializeSession_BuffersLoadModelUntilReadyAndInitializedArrive()
        {
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    "view-1",
                    new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true))
            };
            var host = new Fake3DTilesViewerHost();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider);
            coordinator.InitializeSession();

            Assert.AreEqual(1, host.StartCount);
            Assert.IsNotNull(coordinator.SelectedView);
            Assert.AreEqual("view-1", coordinator.SelectedView!.UniqueId);
            Assert.IsEmpty(host.SentInits);
            Assert.IsEmpty(host.SentLoadModels);

            host.RaiseReady();
            Assert.AreEqual(1, host.SentInits.Count);
            Assert.AreEqual("AIzaFakeKey1234567890", host.SentInits[0].ApiKey);
            Assert.IsEmpty(host.SentLoadModels, "loadModel must remain buffered until initialized arrives.");

            host.RaiseInitialized("1.148.1");
            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentLoadModels[0].Payload.Revision);
            Assert.AreEqual("https://synthetic-viewer.local/models/model-1.glb", host.SentLoadModels[0].Payload.ModelUrl);
            Assert.IsTrue(coordinator.HasLoadedModel);
        }

        [Test]
        public void InitializeSession_WhenActiveViewIsDefault3D_PromptsSelectionAndAllowsManualDefault3D()
        {
            var default3D = new TilesViewerViewOption("view-3d", "{3D}", isDefault3D: true, isPerspective: false, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-3d", default3D)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsNull(coordinator.SelectedView);
            StringAssert.Contains("Select a 3D View to load", coordinator.StatusMessage);
            Assert.IsEmpty(host.SentLoadModels);

            coordinator.SelectedView = default3D;
            Assert.AreEqual(1, host.SentLoadModels.Count);
        }

        [Test]
        public void ExportEmptyGeometry_ShowsNonCrashingDiagnosticAndDoesNotSendLoadModel()
        {
            var view = new TilesViewerViewOption("view-empty", "Empty 3D", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext("view-empty", view)
            };
            adapter.ExportResultsByViewId["view-empty"] = GlbExportResult.EmptyGeometry();

            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsEmpty(host.SentLoadModels);
            Assert.IsFalse(coordinator.HasLoadedModel);
            Assert.IsNotEmpty(coordinator.DiagnosticMessage);
        }

        [Test]
        public void ViewerErrorAndTilesStatusError_ScrubsApiKeyAndShowsNonBlockingBanner()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            host.RaiseTilesStatus("error", "Request failed for https://tile.googleapis.com?key=AIzaFakeKey1234567890");
            StringAssert.DoesNotContain("AIzaFakeKey1234567890", coordinator.DiagnosticMessage);
            StringAssert.Contains("REDACTED", coordinator.DiagnosticMessage);
        }

        [Test]
        public void ProcessFailed_EnforcesTwoPer60sRetryCap_AndReplaysRotatedKeyAndModel()
        {
            DateTimeOffset now = new DateTimeOffset(2026, 12, 16, 4, 0, 0, TimeSpan.Zero);
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, () => now);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(1, host.SentLoadModels.Count);

            // Rotate API key before crash 1
            configProvider.Config = new GoogleMapsRuntimeConfig("AIzaRotatedKey999", GoogleMapsConfigSource.EnvironmentVariable);
            host.RaiseProcessFailed("RenderProcessExited");
            Assert.AreEqual(1, host.ReloadCount);

            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(2, host.SentInits.Count);
            Assert.AreEqual("AIzaRotatedKey999", host.SentInits[1].ApiKey);
            Assert.AreEqual(2, host.SentLoadModels.Count);

            // Crash 2 within 60s -> reloads
            now = now.AddSeconds(10);
            host.RaiseProcessFailed("RenderProcessExited");
            Assert.AreEqual(2, host.ReloadCount);

            // Crash 3 within 60s -> stops auto-reload
            now = now.AddSeconds(10);
            host.RaiseProcessFailed("RenderProcessExited");
            Assert.AreEqual(2, host.ReloadCount);
            StringAssert.Contains("Refresh", coordinator.DiagnosticMessage);
            Assert.IsTrue(coordinator.CanRetryViewer);
        }

        [Test]
        public void ProcessFailed_BrowserProcessExited_EntersDiagnosticWithoutReload_AndRetryCallsRecreate()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(1, host.SentLoadModels.Count);

            host.RaiseProcessFailed("BrowserProcessExited");

            Assert.AreEqual(0, host.ReloadCount, "BrowserProcessExited must not call Reload().");
            Assert.AreEqual(0, host.RecreateCount);
            Assert.IsTrue(coordinator.HasDiagnostic);
            Assert.IsTrue(coordinator.CanRetryViewer);
            Assert.IsTrue(coordinator.RetryViewerCommand.CanExecute(null));

            coordinator.RetryViewerCommand.Execute(null);

            Assert.AreEqual(1, host.RecreateCount);
            Assert.AreEqual(0, host.ReloadCount);
            Assert.IsFalse(coordinator.CanRetryViewer);
            Assert.IsFalse(coordinator.HasDiagnostic);

            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(2, host.SentInits.Count);
            Assert.AreEqual(2, host.SentLoadModels.Count);
        }

        [Test]
        public void ProcessFailed_RenderProcessUnresponsive_ShowsNonBlockingPromptWithoutAutoReload()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.IsTrue(coordinator.HasLoadedModel);

            host.RaiseProcessFailed("RenderProcessUnresponsive");

            Assert.AreEqual(0, host.ReloadCount, "RenderProcessUnresponsive must not auto-reload.");
            Assert.IsTrue(coordinator.HasLoadedModel, "Model remains loaded while prompt is shown.");
            Assert.IsTrue(coordinator.HasDiagnostic);
            StringAssert.Contains("unresponsive", coordinator.DiagnosticMessage);
            Assert.IsTrue(coordinator.CanRetryViewer);

            coordinator.RetryViewerCommand.Execute(null);
            Assert.AreEqual(1, host.ReloadCount);
            Assert.IsFalse(coordinator.CanRetryViewer);
        }

        [Test]
        public void ProcessFailed_WhenKeyRotatedToUnconfigured_BlocksGracefullyWithoutSendingInit()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(1, host.SentInits.Count);

            configProvider.Config = new GoogleMapsRuntimeConfig(null, GoogleMapsConfigSource.None);
            host.RaiseProcessFailed("RenderProcessExited");
            Assert.AreEqual(1, host.ReloadCount);

            host.RaiseReady();
            Assert.AreEqual(1, host.SentInits.Count, "Must not send init when rotated to unconfigured.");
            Assert.IsTrue(coordinator.HasDiagnostic);
            StringAssert.Contains("not configured", coordinator.DiagnosticMessage);
            Assert.IsFalse(coordinator.HasLoadedModel);
        }

        [Test]
        public void TilesStatusErrorAndLogs_ScrubApiKeyAndKeepLoadedModelVisible()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.IsTrue(coordinator.HasLoadedModel);

            host.RaiseTilesStatus("error", "403 Forbidden for https://tile.googleapis.com/v1/3dtiles/root.json?key=AIzaFakeKey1234567890");
            Assert.IsTrue(coordinator.HasLoadedModel, "tilesStatus == 'error' must keep the Revit .glb visible.");
            StringAssert.DoesNotContain("AIzaFakeKey1234567890", coordinator.DiagnosticMessage);
            StringAssert.Contains("key=REDACTED", coordinator.DiagnosticMessage);

            host.RaiseLog("info", "Fetching tiles with key AIzaFakeKey1234567890");
            StringAssert.DoesNotContain("AIzaFakeKey1234567890", coordinator.LastLogMessage);
            StringAssert.Contains("REDACTED", coordinator.LastLogMessage);

            host.RaiseLog("error", "Tile error using AIzaFakeKey1234567890");
            StringAssert.DoesNotContain("AIzaFakeKey1234567890", coordinator.DiagnosticMessage);
            StringAssert.Contains("REDACTED", coordinator.DiagnosticMessage);

            host.RaiseError("ERR_AIzaFakeKey1234567890", "Failed with ?key=AIzaFakeKey1234567890");
            StringAssert.DoesNotContain("AIzaFakeKey1234567890", coordinator.DiagnosticMessage);
            StringAssert.Contains("REDACTED", coordinator.DiagnosticMessage);
        }

        [TestCase(GeolocationStorageState.CorruptAnchor, 1)]
        [TestCase(GeolocationStorageState.NewerSchemaVersion, 2)]
        [TestCase(GeolocationStorageState.Valid, 2)]
        public void GeolocationBlocked_CorruptOrNewerSchema_BlocksModelLoadWithProjectGeolocationGuidance(
            GeolocationStorageState state,
            int schemaVersion)
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view);
            ctx.GeolocationContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = state,
                StoredSchemaVersion = schemaVersion,
                StoredAnchor = state == GeolocationStorageState.Valid ? new GeolocationAnchor { SchemaVersion = schemaVersion } : null
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsEmpty(host.SentLoadModels);
            Assert.IsFalse(coordinator.HasLoadedModel);
            Assert.IsTrue(coordinator.HasDiagnostic);
            StringAssert.Contains("Project Geolocation", coordinator.DiagnosticMessage);
            Assert.IsFalse(coordinator.HasUnsavedLocationBanner);
            Assert.IsFalse(coordinator.HasDefaultPreviewBanner);
        }

        [Test]
        public void GeolocationTransient_SmartAutoSeed_ShowsUnsavedBannerWithoutDefaultPreviewWarning()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view);
            ctx.GeolocationContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 37.7749,
                NativeLongitudeDegrees = -122.4194
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.IsTrue(coordinator.HasLoadedModel);
            Assert.IsFalse(coordinator.HasDiagnostic);
            Assert.IsTrue(coordinator.HasUnsavedLocationBanner);
            Assert.AreEqual("Unsaved auto-seeded location — save in Project Geolocation", coordinator.UnsavedLocationBannerMessage);
            Assert.IsFalse(coordinator.HasDefaultPreviewBanner);
        }

        [Test]
        public void GeolocationTransient_UnlocatedZeroZero_ShowsBothUnsavedAndDefaultPreviewBanners_AndClearsOnSavedRefresh()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view);
            ctx.GeolocationContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 0.0,
                NativeLongitudeDegrees = 0.0
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(42.36, host.SentLoadModels[0].Payload.Placement.Origin.LatDeg, 1e-3);
            Assert.AreEqual(-71.06, host.SentLoadModels[0].Payload.Placement.Origin.LonDeg, 1e-3);
            Assert.IsTrue(coordinator.HasUnsavedLocationBanner);
            Assert.IsTrue(coordinator.HasDefaultPreviewBanner);
            StringAssert.Contains("Boston", coordinator.DefaultPreviewBannerMessage);

            // Simulate user saving anchor in Project Geolocation and clicking Refresh
            adapter.ContextToReturn = BuildContext("view-1", view);
            coordinator.RefreshSelectedView();

            Assert.AreEqual(2, host.SentLoadModels.Count);
            Assert.IsFalse(coordinator.HasUnsavedLocationBanner);
            Assert.IsFalse(coordinator.HasDefaultPreviewBanner);
            Assert.IsFalse(coordinator.HasDiagnostic);
        }

        private sealed class FakeDebounceHandle : IDisposable
        {
            public bool Disposed { get; private set; }
            public Action Callback { get; }
            public TimeSpan Delay { get; }

            public FakeDebounceHandle(TimeSpan delay, Action callback)
            {
                Delay = delay;
                Callback = callback;
            }

            public void Fire()
            {
                if (!Disposed)
                {
                    Callback();
                }
            }

            public void Dispose() => Disposed = true;
        }

        [Test]
        public void NotifyDocumentChanged_Debounces1500MsAndMarksModelDirtyOnlyAfterTimerFires()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            var scheduledTimers = new System.Collections.Generic.List<FakeDebounceHandle>();
            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                scheduleDebounce: (delay, callback) =>
                {
                    var handle = new FakeDebounceHandle(delay, callback);
                    scheduledTimers.Add(handle);
                    return handle;
                });

            // Before a model is loaded, document changes are ignored.
            coordinator.NotifyDocumentChanged();
            Assert.AreEqual(0, scheduledTimers.Count);
            Assert.IsFalse(coordinator.IsModelDirty);

            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.IsTrue(coordinator.HasLoadedModel);

            // Rapid edits reset the 1500 ms timer and keep IsModelDirty false until the latest timer fires.
            coordinator.NotifyDocumentChanged();
            Assert.AreEqual(1, scheduledTimers.Count);
            Assert.AreEqual(TimeSpan.FromMilliseconds(1500), scheduledTimers[0].Delay);
            Assert.IsFalse(coordinator.IsModelDirty);

            coordinator.NotifyDocumentChanged();
            Assert.AreEqual(2, scheduledTimers.Count);
            Assert.IsTrue(scheduledTimers[0].Disposed, "Prior debounce timer must be cancelled on subsequent edit.");
            scheduledTimers[0].Fire();
            Assert.IsFalse(coordinator.IsModelDirty);

            scheduledTimers[1].Fire();
            Assert.IsTrue(coordinator.IsModelDirty);
        }

        [Test]
        public void RefreshSelectedView_SendsOnlyLoadModelWithZeroExtraInits_AndClearsDirtyFlag()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, host.SentInits.Count);
            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentLoadModels[0].Payload.Revision);

            coordinator.MarkDocumentDirty();
            Assert.IsTrue(coordinator.IsModelDirty);

            byte[] updatedGlb = new byte[] { 0x67, 0x6C, 0x54, 0x46, 0x02, 0x00 };
            adapter.ExportResultsByViewId["view-1"] = GlbExportResult.Succeeded(updatedGlb, 4, 8, 1);

            coordinator.RefreshCommand.Execute(null);

            Assert.AreEqual(1, host.SentInits.Count, "Manual Refresh must send 0 extra init messages.");
            Assert.AreEqual(2, host.SentLoadModels.Count);
            Assert.AreEqual(2, host.SentLoadModels[1].Payload.Revision);
            Assert.AreEqual("https://synthetic-viewer.local/models/model-2.glb", host.SentLoadModels[1].Payload.ModelUrl);
            Assert.AreSame(updatedGlb, host.SentLoadModels[1].Bytes);
            Assert.IsFalse(coordinator.IsModelDirty);
        }

        [Test]
        public void RefreshSelectedView_WhenViewNotFound_RefreshesViewsAndResetsToEmptyViewPickerPrompt()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var view2 = new TilesViewerViewOption("view-2", "Perspective 2", isDefault3D: false, isPerspective: true, isActive: false);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view1, view2) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("view-1", coordinator.SelectedView?.UniqueId);
            Assert.AreEqual(1, host.SentLoadModels.Count);

            // Simulate view-1 deleted in Revit before Refresh
            adapter.ContextToReturn = BuildContext("view-2", view2);
            adapter.ExportResultsByViewId["view-1"] = GlbExportResult.ViewNotFound();

            coordinator.RefreshCommand.Execute(null);

            Assert.IsNull(coordinator.SelectedView);
            Assert.AreEqual(1, coordinator.EligibleViews.Count);
            Assert.AreEqual("view-2", coordinator.EligibleViews[0].UniqueId);
            StringAssert.Contains("Select a 3D View to load", coordinator.StatusMessage);
            Assert.AreEqual(1, host.SentLoadModels.Count, "ViewNotFound must not send a new loadModel.");
        }

        [TestCase(Synthetic.Platform.UI.DispatchStatus.DocumentMismatch)]
        [TestCase(Synthetic.Platform.UI.DispatchStatus.DocumentClosed)]
        [TestCase(Synthetic.Platform.UI.DispatchStatus.BusyRejected)]
        [TestCase(Synthetic.Platform.UI.DispatchStatus.RaiseDenied)]
        public void ExportAndLoadView_WhenDispatchRejected_PreservesLoadedGlbRevertsPickerAndShowsStatus(
            Synthetic.Platform.UI.DispatchStatus rejectedStatus)
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var view2 = new TilesViewerViewOption("view-2", "Perspective 2", isDefault3D: false, isPerspective: true, isActive: false);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view1, view2) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("view-1", coordinator.SelectedView?.UniqueId);
            Assert.IsTrue(coordinator.HasLoadedModel);
            Assert.AreEqual(1, host.SentLoadModels.Count);

            dispatcher.SimulatedStatus = rejectedStatus;
            coordinator.SelectedView = view2;

            Assert.AreEqual("view-1", coordinator.SelectedView?.UniqueId, "View picker must revert on rejection.");
            Assert.IsTrue(coordinator.HasLoadedModel, "Currently loaded .glb must be preserved.");
            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.IsNotEmpty(coordinator.StatusMessage);
        }

        [Test]
        public void ExportAndLoadView_WhenEmptyGeometry_RevertsSelectedViewAndPreservesHasLoadedModel()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var view2 = new TilesViewerViewOption("view-2", "Empty 3D View", isDefault3D: false, isPerspective: true, isActive: false);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view1, view2) };
            adapter.ExportResultsByViewId["view-2"] = GlbExportResult.EmptyGeometry();
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("view-1", coordinator.SelectedView?.UniqueId);
            Assert.IsTrue(coordinator.HasLoadedModel);
            Assert.AreEqual(1, host.SentLoadModels.Count);

            coordinator.SelectedView = view2;

            Assert.AreEqual("view-1", coordinator.SelectedView?.UniqueId, "View picker must revert when target view has empty geometry.");
            Assert.IsTrue(coordinator.HasLoadedModel, "Currently loaded .glb must be preserved.");
            Assert.AreEqual(1, host.SentLoadModels.Count);
            StringAssert.Contains("no visible geometry", coordinator.DiagnosticMessage);
        }

        private sealed class DeferredRevitDispatcher : Synthetic.Platform.UI.ICoalescedRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>
        {
            private readonly System.Threading.Tasks.TaskCompletionSource<object?> _tcs = new System.Threading.Tasks.TaskCompletionSource<object?>();
            public bool IsBusy => false;
            public event EventHandler? IsBusyChanged { add { } remove { } }
            public void CancelCurrent() { }

            public async System.Threading.Tasks.Task<Synthetic.Platform.UI.RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter, TRequest, System.Threading.CancellationToken, IProgress<Synthetic.Platform.UI.ProgressState>, TOutcome> operation,
                Synthetic.Platform.UI.RevitDispatchMode mode = Synthetic.Platform.UI.RevitDispatchMode.RejectIfBusy,
                IProgress<Synthetic.Platform.UI.ProgressState>? progress = null)
            {
                object? result = await _tcs.Task;
                return Synthetic.Platform.UI.RevitDispatchOutcome<TOutcome>.Succeeded((TOutcome)result!);
            }

            public void Complete<TOutcome>(TOutcome value) => _tcs.SetResult(value);
        }

        [Test]
        public void Dispose_AbortsInFlightExportContinuation_AndStopsDebounceTimer()
        {
            var deferred = new DeferredRevitDispatcher();
            var host = new Fake3DTilesViewerHost();
            FakeDebounceHandle? timerHandle = null;

            var coordinator = new TilesViewerCoordinator(
                deferred,
                host,
                new FakeGoogleMapsConfigProvider(),
                scheduleDebounce: (delay, callback) =>
                {
                    timerHandle = new FakeDebounceHandle(delay, callback);
                    return timerHandle;
                });

            coordinator.InitializeSession();
            coordinator.Dispose();

            Assert.IsTrue(host.Disposed);

            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            deferred.Complete(BuildContext("view-1", view));

            Assert.IsNull(coordinator.SelectedView, "In-flight InitializeSession continuation must abort when disposed.");
            Assert.IsEmpty(host.SentLoadModels);
            Assert.IsNull(timerHandle);
        }

        [TestCase("WEBVIEW2_RUNTIME_MISSING")]
        [TestCase("WEBVIEW_ASSETS_MISSING")]
        public void OnHostError_WhenRuntimeOrAssetsMissing_EnablesRetryAndRecreatesHost(string errorCode)
        {
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    "view-1",
                    new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true))
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();

            Assert.IsFalse(coordinator.CanRetryViewer);

            host.RaiseError(errorCode, "Simulated missing WebView2 dependency.");

            Assert.IsTrue(coordinator.CanRetryViewer, $"{errorCode} must enable RetryViewerCommand.");
            Assert.IsTrue(coordinator.RetryViewerCommand.CanExecute(null));
            StringAssert.Contains(errorCode, coordinator.DiagnosticMessage);

            coordinator.RetryViewerCommand.Execute(null);

            Assert.AreEqual(1, host.RecreateCount, $"{errorCode} retry must trigger Recreate().");
            Assert.IsFalse(coordinator.CanRetryViewer, "RetryViewerCommand must clear pending recovery action after execution.");
        }

        private sealed class FaultingRevitDispatcher : Synthetic.Platform.UI.ICoalescedRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>
        {
            private readonly SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter> _inner;

            public FaultingRevitDispatcher(Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter adapter)
            {
                _inner = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            }

            public Exception? ExceptionToThrow { get; set; }
            public bool IsBusy => _inner.IsBusy;
            public event EventHandler? IsBusyChanged
            {
                add => _inner.IsBusyChanged += value;
                remove => _inner.IsBusyChanged -= value;
            }
            public void CancelCurrent() => _inner.CancelCurrent();

            public System.Threading.Tasks.Task<Synthetic.Platform.UI.RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter, TRequest, System.Threading.CancellationToken, IProgress<Synthetic.Platform.UI.ProgressState>, TOutcome> operation,
                Synthetic.Platform.UI.RevitDispatchMode mode = Synthetic.Platform.UI.RevitDispatchMode.RejectIfBusy,
                IProgress<Synthetic.Platform.UI.ProgressState>? progress = null)
            {
                if (ExceptionToThrow != null)
                {
                    return System.Threading.Tasks.Task.FromException<Synthetic.Platform.UI.RevitDispatchOutcome<TOutcome>>(ExceptionToThrow);
                }

                return _inner.DispatchAsync(request, operation, mode, progress);
            }
        }

        [Test]
        public void ExportAndLoadView_WhenDispatchRejected_PreservesActiveBanners()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var view2 = new TilesViewerViewOption("view-2", "Perspective 2", isDefault3D: false, isPerspective: true, isActive: false);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view1, view2);
            ctx.GeolocationContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 0.0,
                NativeLongitudeDegrees = 0.0
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            string expectedUnsaved = coordinator.UnsavedLocationBannerMessage;
            string expectedDefaultPreview = coordinator.DefaultPreviewBannerMessage;
            Assert.IsNotEmpty(expectedUnsaved);
            Assert.IsNotEmpty(expectedDefaultPreview);

            dispatcher.SimulatedStatus = Synthetic.Platform.UI.DispatchStatus.BusyRejected;
            coordinator.SelectedView = view2;

            Assert.AreEqual("view-1", coordinator.SelectedView?.UniqueId);
            Assert.AreEqual(expectedUnsaved, coordinator.UnsavedLocationBannerMessage);
            Assert.AreEqual(expectedDefaultPreview, coordinator.DefaultPreviewBannerMessage);
        }

        [Test]
        public void ExportAndLoadView_WhenEmptyGeometry_PreservesActiveBanners()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var view2 = new TilesViewerViewOption("view-2", "Empty 3D View", isDefault3D: false, isPerspective: true, isActive: false);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view1, view2);
            ctx.GeolocationContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 0.0,
                NativeLongitudeDegrees = 0.0
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            adapter.ExportResultsByViewId["view-2"] = GlbExportResult.EmptyGeometry();
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            string expectedUnsaved = coordinator.UnsavedLocationBannerMessage;
            string expectedDefaultPreview = coordinator.DefaultPreviewBannerMessage;
            Assert.IsNotEmpty(expectedUnsaved);
            Assert.IsNotEmpty(expectedDefaultPreview);

            coordinator.SelectedView = view2;

            Assert.AreEqual("view-1", coordinator.SelectedView?.UniqueId);
            Assert.AreEqual(expectedUnsaved, coordinator.UnsavedLocationBannerMessage);
            Assert.AreEqual(expectedDefaultPreview, coordinator.DefaultPreviewBannerMessage);
        }

        [Test]
        public void InitializeSession_WhenDispatcherThrowsUnexpectedException_CatchesSafelyAndSetsDiagnostics()
        {
            var adapter = new FakeTilesViewerAdapter();
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new FaultingRevitDispatcher(adapter)
            {
                ExceptionToThrow = new InvalidOperationException("Simulated init fault")
            };

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            Assert.DoesNotThrow(() => coordinator.InitializeSession());

            Assert.AreEqual("Failed to load Revit context.", coordinator.StatusMessage);
            StringAssert.Contains("Simulated init fault", coordinator.DiagnosticMessage);
        }

        [Test]
        public void ExportAndLoadView_WhenDispatcherThrowsUnexpectedException_CatchesSafelyResetsIsExportingAndSetsDiagnostics()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var view2 = new TilesViewerViewOption("view-2", "Perspective 2", isDefault3D: false, isPerspective: true, isActive: false);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view1, view2) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new FaultingRevitDispatcher(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            dispatcher.ExceptionToThrow = new InvalidOperationException("Simulated export fault");
            Assert.DoesNotThrow(() => coordinator.SelectedView = view2);

            Assert.IsFalse(coordinator.IsExporting);
            Assert.AreEqual("view-1", coordinator.SelectedView?.UniqueId);
            Assert.AreEqual("Export failed.", coordinator.StatusMessage);
            StringAssert.Contains("Simulated export fault", coordinator.DiagnosticMessage);
        }
    }
}
