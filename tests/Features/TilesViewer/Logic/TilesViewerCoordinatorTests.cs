using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.GoogleMaps;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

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
            Assert.AreEqual("https://synthetic-models.local/models/model-1.glb", host.SentLoadModels[0].Payload.ModelUrl);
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

        [TestCase(GeolocationStorageState.CorruptAnchor, 1, "corrupt")]
        [TestCase(GeolocationStorageState.NewerSchemaVersion, 2, "newer schema")]
        [TestCase(GeolocationStorageState.Valid, 2, "newer schema")]
        public void GeolocationCorruptOrNewerSchema_LoadsBostonFallbackPreviewWithGuidance(
            GeolocationStorageState state,
            int schemaVersion,
            string expectedDiagnosticSubstring)
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view);
            ctx.GeolocationContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                StorageState = state,
                StoredSchemaVersion = schemaVersion,
                StoredAnchor = state == GeolocationStorageState.Valid ? new GeolocationAnchor { SchemaVersion = schemaVersion } : null,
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
            Assert.AreEqual(42.36, host.SentLoadModels[0].Payload.Placement.Origin.LatDeg, 1e-3);
            Assert.AreEqual(-71.06, host.SentLoadModels[0].Payload.Placement.Origin.LonDeg, 1e-3);
            Assert.IsTrue(coordinator.HasDiagnostic);
            StringAssert.Contains(expectedDiagnosticSubstring, coordinator.DiagnosticMessage.ToLowerInvariant());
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
            Assert.AreEqual("https://synthetic-models.local/models/model-2.glb", host.SentLoadModels[1].Payload.ModelUrl);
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

        [Test]
        public void IsRevitBusy_WhenExportInFlight_GatesRefreshAndLocateMutationCommands_AndClearsOnCompletion()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view);
            ctx.GeolocationContext!.StoredAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                NativeBaseline = new NativeRevitBaseline
                {
                    LatitudeDegrees = 40.0,
                    LongitudeDegrees = -70.0
                }
            };

            var tcs = new System.Threading.Tasks.TaskCompletionSource<object?>();
            var busyDispatcher = new BlockingExportDispatcher(BuildContext("view-1", view), ctx, tcs);
            var host = new Fake3DTilesViewerHost();

            using var coordinator = new TilesViewerCoordinator(busyDispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsFalse(coordinator.IsRevitBusy);
            Assert.IsFalse(coordinator.LocateDrawer.IsRevitBusy);
            Assert.IsTrue(coordinator.RefreshCommand.CanExecute(null));

            // Make Locate dirty so Save/Reset would normally be enabled
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 35.0;
            Assert.IsTrue(coordinator.LocateDrawer.SaveLocationCommand.CanExecute(null));

            // Start Refresh while blocking export turn
            busyDispatcher.BlockNextDispatch = true;
            coordinator.RefreshCommand.Execute(null);

            Assert.IsTrue(coordinator.IsRevitBusy);
            Assert.IsTrue(coordinator.LocateDrawer.IsRevitBusy);
            Assert.IsFalse(coordinator.RefreshCommand.CanExecute(null));
            Assert.IsFalse(coordinator.LocateDrawer.SaveLocationCommand.CanExecute(null));
            Assert.IsFalse(coordinator.LocateDrawer.ResetLocationCommand.CanExecute(null));
            Assert.IsFalse(coordinator.LocateDrawer.ClearSavedLocationCommand.CanExecute(null));
            Assert.IsFalse(coordinator.LocateDrawer.SyncToRevitCommand.CanExecute(null));
            Assert.IsFalse(coordinator.LocateDrawer.KeepSyntheticCommand.CanExecute(null));
            Assert.IsFalse(coordinator.LocateDrawer.AdoptRevitChangesCommand.CanExecute(null));
            Assert.IsFalse(coordinator.LocateDrawer.CanAcquireLocation);

            tcs.SetResult((ctx, GlbExportResult.Succeeded(new byte[] { 0x67, 0x6C, 0x54, 0x46 }, 1, 3, 1)));

            Assert.IsFalse(coordinator.IsRevitBusy);
            Assert.IsFalse(coordinator.LocateDrawer.IsRevitBusy);
            Assert.IsTrue(coordinator.RefreshCommand.CanExecute(null));
            Assert.IsTrue(coordinator.LocateDrawer.SaveLocationCommand.CanExecute(null));
            Assert.AreEqual(35.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
        }

        [Test]
        public void BusyRejected_OnRefreshAndLocateSave_SurfacesNonModalNoticeAndPreservesDirtyDraft()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 42.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            dispatcher.SimulatedStatus = Synthetic.Platform.UI.DispatchStatus.BusyRejected;
            coordinator.RefreshCommand.Execute(null);

            Assert.IsTrue(coordinator.HasDiagnostic);
            StringAssert.Contains("busy", coordinator.DiagnosticMessage.ToLowerInvariant());
            StringAssert.Contains("busy", coordinator.StatusMessage.ToLowerInvariant());
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(42.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);

            coordinator.LocateDrawer.SaveLocationCommand.Execute(null);

            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains("busy", coordinator.LocateDrawer.ErrorBannerMessage.ToLowerInvariant());
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(42.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.AreEqual(0, adapter.SavedAnchors.Count);
        }

        private sealed class BlockingExportDispatcher : Synthetic.Platform.UI.ICoalescedRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>
        {
            private readonly FakeTilesViewerAdapter _adapter;
            private readonly System.Threading.Tasks.TaskCompletionSource<object?> _tcs;
            private bool _isBusy;

            public BlockingExportDispatcher(
                TilesViewerDocumentContext initialContext,
                TilesViewerDocumentContext driftedContext,
                System.Threading.Tasks.TaskCompletionSource<object?> tcs)
            {
                _adapter = new FakeTilesViewerAdapter { ContextToReturn = driftedContext };
                _tcs = tcs;
                initialContext.GetType();
            }

            public bool BlockNextDispatch { get; set; }

            public bool IsBusy
            {
                get => _isBusy;
                private set
                {
                    if (_isBusy != value)
                    {
                        _isBusy = value;
                        IsBusyChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
            }

            public event EventHandler? IsBusyChanged;
            public void CancelCurrent() { }

            public async System.Threading.Tasks.Task<Synthetic.Platform.UI.RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter, TRequest, System.Threading.CancellationToken, IProgress<Synthetic.Platform.UI.ProgressState>?, TOutcome> operation,
                Synthetic.Platform.UI.RevitDispatchMode mode = Synthetic.Platform.UI.RevitDispatchMode.RejectIfBusy,
                IProgress<Synthetic.Platform.UI.ProgressState>? progress = null)
            {
                if (BlockNextDispatch)
                {
                    BlockNextDispatch = false;
                    IsBusy = true;
                    try
                    {
                        object? blocked = await _tcs.Task;
                        return Synthetic.Platform.UI.RevitDispatchOutcome<TOutcome>.Succeeded((TOutcome)blocked!);
                    }
                    finally
                    {
                        IsBusy = false;
                    }
                }

                IsBusy = true;
                try
                {
                    using var cts = new System.Threading.CancellationTokenSource();
                    TOutcome result = operation(_adapter, request, cts.Token, progress);
                    return Synthetic.Platform.UI.RevitDispatchOutcome<TOutcome>.Succeeded(result);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        [Test]
        public async Task TryHandleManualClose_WhenClean_AllowsImmediateCloseWithoutPrompt()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService();

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();

            int closeWithoutPromptCount = 0;
            bool cancelImmediateClose = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> completion);

            Assert.IsFalse(cancelImmediateClose);
            Assert.IsTrue(await completion);
            Assert.IsEmpty(promptService.SaveDiscardCancelPrompts);
            Assert.AreEqual(0, closeWithoutPromptCount);
        }

        [Test]
        public async Task TryHandleManualClose_WhenDirtyAndCancelledOrDiscarded_HandlesCancelAndDiscardCorrectly()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Cancel
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 33.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            int closeWithoutPromptCount = 0;
            bool cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> cancelCompletion);

            Assert.IsTrue(cancelImmediate);
            Assert.IsFalse(await cancelCompletion);
            Assert.AreEqual(1, promptService.SaveDiscardCancelPrompts.Count);
            Assert.IsEmpty(adapter.SavedAnchors);
            Assert.AreEqual(0, closeWithoutPromptCount);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            promptService.SaveDiscardCancelResult = UnsavedChangesChoice.Discard;
            bool discardCancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> discardCompletion);

            Assert.IsFalse(discardCancelImmediate);
            Assert.IsTrue(await discardCompletion);
            Assert.AreEqual(2, promptService.SaveDiscardCancelPrompts.Count);
            Assert.IsEmpty(adapter.SavedAnchors);
            Assert.AreEqual(0, closeWithoutPromptCount);
        }

        [Test]
        public async Task TryHandleManualClose_WhenDirtyAndSaveChosen_CancelsImmediateCloseAwaitsSaveAndClosesViaCloseWithoutPromptOnSuccess()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new DeferredRevitDispatcher();
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Save
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);

            // Seed context via deferred dispatcher
            coordinator.InitializeSession();
            dispatcher.Complete(BuildContext("view-1", view));
            await Task.Yield();

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 42.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            var nextSaveTcs = new TaskCompletionSource<TilesViewerGeolocationMutationOutcome>();
            var queuedDispatcher = new QueuedSaveDispatcher(adapter, nextSaveTcs);
            using var asyncCoordinator = new TilesViewerCoordinator(
                queuedDispatcher,
                new Fake3DTilesViewerHost(),
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            asyncCoordinator.InitializeSession();
            asyncCoordinator.LocateDrawer.TrueNorthAngleDegrees = 42.0;

            int closeWithoutPromptCount = 0;
            bool cancelImmediate = asyncCoordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> completion);

            Assert.IsTrue(cancelImmediate, "Save choice must cancel the immediate synchronous Window.Closing.");
            Assert.IsFalse(completion.IsCompleted, "Close must await async SaveGeolocationAnchor completion.");
            Assert.AreEqual(0, closeWithoutPromptCount);

            // Re-entrant close while save is in flight must not prompt a second time
            bool reentrantCancel = asyncCoordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> reentrantCompletion);
            Assert.IsTrue(reentrantCancel);
            Assert.AreSame(completion, reentrantCompletion);
            Assert.AreEqual(1, promptService.SaveDiscardCancelPrompts.Count);

            nextSaveTcs.SetResult(adapter.SaveGeolocationAnchor(new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 42.0
            }));

            Assert.IsTrue(await completion);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.AreEqual(42.0, adapter.SavedAnchors[0].TrueNorthAngleDegrees, 1e-6);
            Assert.IsFalse(asyncCoordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(1, closeWithoutPromptCount, "Successful save must close via CloseWithoutPrompt().");
        }

        private sealed class QueuedSaveDispatcher : ICoalescedRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>
        {
            private readonly FakeTilesViewerAdapter _adapter;
            private readonly TaskCompletionSource<TilesViewerGeolocationMutationOutcome> _saveTcs;

            public QueuedSaveDispatcher(
                FakeTilesViewerAdapter adapter,
                TaskCompletionSource<TilesViewerGeolocationMutationOutcome> saveTcs)
            {
                _adapter = adapter;
                _saveTcs = saveTcs;
            }

            public bool IsBusy => false;
            public event EventHandler? IsBusyChanged { add { } remove { } }
            public void CancelCurrent() { }

            public async Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter, TRequest, System.Threading.CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                if (typeof(TOutcome) == typeof(TilesViewerGeolocationMutationOutcome))
                {
                    TilesViewerGeolocationMutationOutcome outcome = await _saveTcs.Task;
                    return RevitDispatchOutcome<TOutcome>.Succeeded((TOutcome)(object)outcome);
                }

                TOutcome immediate = operation(_adapter, request, System.Threading.CancellationToken.None, progress);
                return RevitDispatchOutcome<TOutcome>.Succeeded(immediate);
            }
        }

        [Test]
        public async Task TryHandleManualClose_WhenDirtySaveFails_StaysOpenWithErrorBannerAndDoesNotCloseWithoutPrompt()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Save
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 55.0;

            adapter.MutationOutcomeOverride = new GeolocationMutationOutcome
            {
                Succeeded = false,
                ErrorMessage = "Simulated Extensible Storage write failure."
            };

            int closeWithoutPromptCount = 0;
            bool cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> completion);

            Assert.IsTrue(cancelImmediate);
            Assert.IsFalse(await completion);
            Assert.AreEqual(0, closeWithoutPromptCount);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains("Simulated Extensible Storage write failure.", coordinator.LocateDrawer.ErrorBannerMessage);

            // Also test BusyRejected during save-on-close
            adapter.MutationOutcomeOverride = null;
            dispatcher.SimulatedStatus = DispatchStatus.BusyRejected;
            dispatcher.SimulatedErrorMessage = null;
            cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> busyCompletion);

            Assert.IsTrue(cancelImmediate);
            Assert.IsFalse(await busyCompletion);
            Assert.AreEqual(0, closeWithoutPromptCount);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);

            // Retrying manual close after failure must re-run SaveLocationAsync and close on success
            dispatcher.SimulatedStatus = null;
            cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> retryCompletion);
            Assert.IsTrue(cancelImmediate);
            Assert.IsTrue(await retryCompletion);
            Assert.AreEqual(1, closeWithoutPromptCount);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
        }

        [Test]
        public async Task TryHandleManualClose_WhenOnlyViewsDirty_HandlesCancelSaveFailureSaveSuccessAndDiscard()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Cancel
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.ViewsDrawer.HfovDegrees = 92.0;
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);

            int closeWithoutPromptCount = 0;

            // Cancel -> aborts close and retains Views edits
            bool cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> cancelCompletion);
            Assert.IsTrue(cancelImmediate);
            Assert.IsFalse(await cancelCompletion);
            Assert.AreEqual(1, promptService.SaveDiscardCancelPrompts.Count);
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);
            Assert.IsEmpty(adapter.SavedSidecarStores);
            Assert.AreEqual(0, closeWithoutPromptCount);

            // Save fails -> aborts close with Views error banner and does not close
            adapter.SidecarSaveOutcomeOverride = new CameraSidecarSaveOutcome
            {
                Succeeded = false,
                ErrorMessage = "Simulated Views sidecar save failure."
            };
            promptService.SaveDiscardCancelResult = UnsavedChangesChoice.Save;
            cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> failCompletion);
            Assert.IsTrue(cancelImmediate);
            Assert.IsFalse(await failCompletion);
            Assert.AreEqual(0, closeWithoutPromptCount);
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);
            StringAssert.Contains("Simulated Views sidecar save failure.", coordinator.ViewsDrawer.ErrorBannerMessage);

            // Save succeeds -> saves Views sidecars only (not Locate anchor) and closes via closeWithoutPrompt
            adapter.SidecarSaveOutcomeOverride = null;
            cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> saveCompletion);
            Assert.IsTrue(cancelImmediate);
            Assert.IsTrue(await saveCompletion);
            Assert.AreEqual(1, closeWithoutPromptCount);
            Assert.IsEmpty(adapter.SavedAnchors);
            Assert.AreEqual(1, adapter.SavedSidecarStores.Count);
            Assert.AreEqual(92.0, adapter.SavedSidecarStores[0].Sidecars["view-1"].HfovDegrees, 1e-6);
            Assert.IsFalse(coordinator.ViewsDrawer.IsDirty);

            // Make Views dirty again, then Discard -> discards unsaved sidecars and allows immediate close
            coordinator.ViewsDrawer.HfovDegrees = 110.0;
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);
            promptService.SaveDiscardCancelResult = UnsavedChangesChoice.Discard;
            cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> discardCompletion);
            Assert.IsFalse(cancelImmediate);
            Assert.IsTrue(await discardCompletion);
            Assert.IsFalse(coordinator.ViewsDrawer.IsDirty);
            Assert.AreEqual(92.0, coordinator.ViewsDrawer.HfovDegrees, 1e-6);
            Assert.AreEqual(1, adapter.SavedSidecarStores.Count);
        }

        [Test]
        public async Task TryHandleManualClose_WhenBothLocateAndViewsDirty_SavesSequentiallyAndAbortsIfViewsSaveFails()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Save
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 40.0;
            coordinator.ViewsDrawer.HfovDegrees = 88.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);

            // Locate succeeds, Views fails -> aborts close, Locate is clean, Views shows error banner
            adapter.SidecarSaveOutcomeOverride = new CameraSidecarSaveOutcome
            {
                Succeeded = false,
                ErrorMessage = "Views sidecar write error."
            };

            int closeWithoutPromptCount = 0;
            bool cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> partialFailCompletion);
            Assert.IsTrue(cancelImmediate);
            Assert.IsFalse(await partialFailCompletion);
            Assert.AreEqual(0, closeWithoutPromptCount);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);

            // Make Locate dirty again and allow both saves to succeed sequentially
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 45.0;
            adapter.SidecarSaveOutcomeOverride = null;

            cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> bothSaveCompletion);
            Assert.IsTrue(cancelImmediate);
            Assert.IsTrue(await bothSaveCompletion);
            Assert.AreEqual(1, closeWithoutPromptCount);
            Assert.AreEqual(2, adapter.SavedAnchors.Count);
            Assert.AreEqual(45.0, adapter.SavedAnchors[1].TrueNorthAngleDegrees, 1e-6);
            Assert.AreEqual(1, adapter.SavedSidecarStores.Count);
            Assert.AreEqual(88.0, adapter.SavedSidecarStores[0].Sidecars["view-1"].HfovDegrees, 1e-6);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.ViewsDrawer.IsDirty);

            // Both dirty + Discard -> discards edits in BOTH drawers and allows immediate close
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 60.0;
            coordinator.ViewsDrawer.HfovDegrees = 105.0;
            promptService.SaveDiscardCancelResult = UnsavedChangesChoice.Discard;
            cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> discardCompletion);
            Assert.IsFalse(cancelImmediate);
            Assert.IsTrue(await discardCompletion);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.ViewsDrawer.IsDirty);
            Assert.AreEqual(45.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.AreEqual(88.0, coordinator.ViewsDrawer.HfovDegrees, 1e-6);
        }

        [Test]
        public async Task TryHandleManualClose_WhenViewsDirtyWithReadOnlySchema_SkipsViewsPromptAndSave()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view);
            ctx.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                StorageState = ViewCameraSidecarStorageState.NewerSchemaVersion,
                SidecarStore = new ViewCameraSidecarStore
                {
                    SchemaVersion = 2,
                    StoredSchemaVersion = 2,
                    IsReadOnlySchema = true
                },
                ErrorMessage = "Newer camera schema v2."
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Save
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsTrue(coordinator.ViewsDrawer.IsReadOnlySchema);
            coordinator.ViewsDrawer.HfovDegrees = 96.0;
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);

            // Only Views dirty + IsReadOnlySchema => no prompt, immediate close, no save
            int closeWithoutPromptCount = 0;
            bool cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> roOnlyCompletion);
            Assert.IsFalse(cancelImmediate);
            Assert.IsTrue(await roOnlyCompletion);
            Assert.IsEmpty(promptService.SaveDiscardCancelPrompts);
            Assert.IsEmpty(adapter.SavedSidecarStores);

            // Locate dirty + Views dirty with IsReadOnlySchema => prompts and saves ONLY Locate, skipping Views
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 22.0;
            cancelImmediate = coordinator.TryHandleManualClose(() => closeWithoutPromptCount++, out Task<bool> locateOnlyCompletion);
            Assert.IsTrue(cancelImmediate);
            Assert.IsTrue(await locateOnlyCompletion);
            Assert.AreEqual(1, promptService.SaveDiscardCancelPrompts.Count);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.IsEmpty(adapter.SavedSidecarStores);
            Assert.AreEqual(1, closeWithoutPromptCount);
        }

        [Test]
        public void TrySwitchDocument_WhenDirtyAndCancelled_ChecksIsDirtyBeforeUnsubscribeAndKeepsBridgeSubscribed()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService { SaveDiscardCancelResult = UnsavedChangesChoice.Cancel };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                new Fake3DTilesViewerHost(),
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 25.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            var events = new List<string>();
            int syncSaveCalls = 0;
            bool switched = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => events.Add("unsubscribe"),
                () => events.Add("closeWithoutPrompt"),
                _ =>
                {
                    syncSaveCalls++;
                    return new TilesViewerPinnedDocumentSaveOutcome { Succeeded = true };
                });

            Assert.IsFalse(switched);
            Assert.IsEmpty(events, "Cancelling switch must not unsubscribe event bridge or close the viewer.");
            Assert.AreEqual(0, syncSaveCalls);
            Assert.IsEmpty(adapter.SavedAnchors, "Document switch must never dispatch a Document A save through the async dispatcher.");
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(1, promptService.SaveDiscardCancelPrompts.Count);
            StringAssert.Contains("unsaved", promptService.SaveDiscardCancelPrompts[0]);
            StringAssert.Contains("DocA.rvt", promptService.SaveDiscardCancelPrompts[0]);
            StringAssert.Contains("DocB.rvt", promptService.SaveDiscardCancelPrompts[0]);
        }

        [Test]
        public void TrySwitchDocument_WhenDirtyAndDiscarded_ChecksIsDirtyBeforeUnsubscribeThenDiscardsAndClosesWithoutSaving()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var events = new List<string>();
            var promptService = new RecordingPromptService(
                onConfirm: () => true,
                onSaveDiscardCancel: () =>
                {
                    events.Add($"prompt:dirty={true}");
                    return UnsavedChangesChoice.Discard;
                });

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                new Fake3DTilesViewerHost(),
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 25.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            int syncSaveCalls = 0;
            bool switched = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => events.Add("unsubscribe"),
                () => events.Add("closeWithoutPrompt"),
                _ =>
                {
                    syncSaveCalls++;
                    return new TilesViewerPinnedDocumentSaveOutcome { Succeeded = true };
                });

            Assert.IsTrue(switched);
            Assert.AreEqual(new[] { "prompt:dirty=True", "unsubscribe", "closeWithoutPrompt" }, events);
            Assert.AreEqual(0, syncSaveCalls);
            Assert.IsEmpty(adapter.SavedAnchors, "Discard must not save to Document A.");
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            StringAssert.Contains("Unsaved", promptService.LastTitle);
        }

        [Test]
        public void TrySwitchDocument_WhenBothDrawersDirtyAndSaveChosen_InvokesSynchronousPinnedDocHelperAndClosesOnSuccess()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var events = new List<string>();
            var promptService = new RecordingPromptService(
                onConfirm: () => true,
                onSaveDiscardCancel: () =>
                {
                    events.Add("prompt:save");
                    return UnsavedChangesChoice.Save;
                });

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 37.5;
            coordinator.ViewsDrawer.HfovDegrees = 94.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);

            TilesViewerPinnedDocumentSaveRequest? capturedRequest = null;
            bool switched = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => events.Add("unsubscribe"),
                () => events.Add("closeWithoutPrompt"),
                request =>
                {
                    events.Add("syncSave");
                    capturedRequest = request;
                    return new TilesViewerPinnedDocumentSaveOutcome
                    {
                        Succeeded = true,
                        LocateAttempted = request.HasGeolocationAnchor,
                        LocateSucceeded = request.HasGeolocationAnchor,
                        ViewsAttempted = request.HasSidecarStore,
                        ViewsSucceeded = request.HasSidecarStore
                    };
                });

            Assert.IsTrue(switched);
            Assert.AreEqual(new[] { "prompt:save", "syncSave", "unsubscribe", "closeWithoutPrompt" }, events);
            Assert.IsNotNull(capturedRequest);
            Assert.IsTrue(capturedRequest!.HasGeolocationAnchor);
            Assert.AreEqual(37.5, capturedRequest.GeolocationAnchor!.TrueNorthAngleDegrees, 1e-6);
            Assert.IsTrue(capturedRequest.HasSidecarStore);
            Assert.AreEqual(94.0, capturedRequest.SidecarStore!.Sidecars["view-1"].HfovDegrees, 1e-6);
            Assert.IsEmpty(adapter.SavedAnchors, "Must save synchronously via injected helper, never via CoalescedExternalEventDispatcher.");
            Assert.IsEmpty(adapter.SavedSidecarStores, "Must save synchronously via injected helper, never via CoalescedExternalEventDispatcher.");
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.ViewsDrawer.IsDirty);
        }

        [Test]
        public void TrySwitchDocument_WhenViewsDirtyWithReadOnlySchema_SkipsViewsSaveAndPromptAppropriately()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view);
            ctx.CameraContext = new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                StorageState = ViewCameraSidecarStorageState.NewerSchemaVersion,
                SidecarStore = new ViewCameraSidecarStore
                {
                    SchemaVersion = 2,
                    StoredSchemaVersion = 2,
                    IsReadOnlySchema = true
                },
                ErrorMessage = "Newer camera schema v2."
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService
            {
                ConfirmationResult = true,
                SaveDiscardCancelResult = UnsavedChangesChoice.Save
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsTrue(coordinator.ViewsDrawer.IsReadOnlySchema);
            coordinator.ViewsDrawer.HfovDegrees = 100.0;
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);

            // Only Views dirty + IsReadOnlySchema => treated as clean switch (ConfirmAction), never calls sync save
            int syncSaveCount = 0;
            bool switchedClean = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => { },
                () => { },
                _ =>
                {
                    syncSaveCount++;
                    return new TilesViewerPinnedDocumentSaveOutcome { Succeeded = true };
                });

            Assert.IsTrue(switchedClean);
            Assert.AreEqual(0, syncSaveCount);
            Assert.AreEqual(1, promptService.ConfirmedPrompts.Count);
            Assert.IsEmpty(promptService.SaveDiscardCancelPrompts);

            // Locate dirty + Views dirty with IsReadOnlySchema => prompts Save/Discard/Cancel and saves ONLY Locate
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 18.0;
            TilesViewerPinnedDocumentSaveRequest? captured = null;
            bool switchedLocateOnly = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => { },
                () => { },
                req =>
                {
                    captured = req;
                    return new TilesViewerPinnedDocumentSaveOutcome
                    {
                        Succeeded = true,
                        LocateAttempted = true,
                        LocateSucceeded = true
                    };
                });

            Assert.IsTrue(switchedLocateOnly);
            Assert.AreEqual(1, promptService.SaveDiscardCancelPrompts.Count);
            Assert.IsNotNull(captured);
            Assert.IsTrue(captured!.HasGeolocationAnchor);
            Assert.IsFalse(captured.HasSidecarStore, "Read-only schema Views drawer must be skipped during pinned-document save.");
        }

        [Test]
        public void TrySwitchDocument_WhenSynchronousSaveFailsOrDocReadOnlyOrDelegateMissing_AbortsSwitchWithErrorBanner()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Save
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 29.0;
            coordinator.ViewsDrawer.HfovDegrees = 85.0;

            var events = new List<string>();

            // 1. Read-only / invalid pinned document fails before saving either drawer -> aborts switch, surfaces banners
            bool switchedReadOnly = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => events.Add("unsubscribe"),
                () => events.Add("closeWithoutPrompt"),
                _ => new TilesViewerPinnedDocumentSaveOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Document 'DocA.rvt' is read-only and cannot be saved."
                });

            Assert.IsFalse(switchedReadOnly);
            Assert.IsEmpty(events);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);
            StringAssert.Contains("read-only", coordinator.LocateDrawer.ErrorBannerMessage);
            StringAssert.Contains("read-only", coordinator.ViewsDrawer.ErrorBannerMessage);

            // 2. Partial failure: Locate succeeds, Views fails -> aborts switch, Locate becomes clean, Views shows error banner
            bool switchedPartial = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => events.Add("unsubscribe"),
                () => events.Add("closeWithoutPrompt"),
                _ => new TilesViewerPinnedDocumentSaveOutcome
                {
                    Succeeded = false,
                    LocateAttempted = true,
                    LocateSucceeded = true,
                    ViewsAttempted = true,
                    ViewsSucceeded = false,
                    ViewsErrorMessage = "Views DataStorage transaction rolled back.",
                    ErrorMessage = "Views DataStorage transaction rolled back."
                });

            Assert.IsFalse(switchedPartial);
            Assert.IsEmpty(events);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty, "Locate succeeded and must be marked clean.");
            Assert.IsTrue(coordinator.ViewsDrawer.IsDirty, "Views failed and must retain unsaved edits.");
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);
            StringAssert.Contains("Views DataStorage transaction rolled back.", coordinator.ViewsDrawer.ErrorBannerMessage);

            // 3. Missing synchronous save helper -> aborts switch safely with error banner
            bool switchedMissingDelegate = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => events.Add("unsubscribe"),
                () => events.Add("closeWithoutPrompt"),
                saveDirtyPinnedDocument: null);

            Assert.IsFalse(switchedMissingDelegate);
            Assert.IsEmpty(events);
            Assert.IsTrue(coordinator.ViewsDrawer.HasErrorBanner);
        }

        [Test]
        public void TrySwitchDocument_WhenCleanAndConfirmed_PromptsThenUnsubscribesThenClosesWithoutPrompt()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var events = new List<string>();
            var promptService = new RecordingPromptService(() =>
            {
                events.Add("prompt:clean");
                return true;
            });

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                new Fake3DTilesViewerHost(),
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);

            bool switched = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => events.Add("unsubscribe"),
                () => events.Add("closeWithoutPrompt"));

            Assert.IsTrue(switched);
            Assert.AreEqual(new[] { "prompt:clean", "unsubscribe", "closeWithoutPrompt" }, events);
            StringAssert.DoesNotContain("unsaved", promptService.LastMessage);
        }

        [Test]
        public void InitializeSession_WhenDefault3DActive_InitializesLocateDrawerAndPreservesDirtyDraftAcross3DAndViewSwitches()
        {
            var default3D = new TilesViewerViewOption("view-3d", "{3D}", isDefault3D: true, isPerspective: false, isActive: true);
            var view2 = new TilesViewerViewOption("view-2", "Perspective 2", isDefault3D: false, isPerspective: true, isActive: false);
            TilesViewerDocumentContext ctx = BuildContext("view-3d", default3D, view2);
            ctx.GeolocationContext!.StoredAnchor!.TrueNorthAngleDegrees = 12.0;

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsNull(coordinator.SelectedView, "{3D} must not be auto-selected on startup.");
            Assert.IsTrue(coordinator.LocateDrawer.CanEditLocation, "LocateDrawer must initialize even when {3D} is active.");
            Assert.AreEqual("Located", coordinator.LocateDrawer.StatusBadgeText);
            Assert.AreEqual(12.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);

            // Edit draft before any view is exported
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 68.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            double expectedYaw = host.SentUpdatePlacements[0].Placement.InternalToEnuYawRad;

            // Manually select {3D} -> exports {3D} using dirty 68.0 draft without overwriting it
            coordinator.SelectedView = default3D;
            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(expectedYaw, host.SentLoadModels[0].Payload.Placement.InternalToEnuYawRad, 1e-9);
            Assert.AreEqual(68.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            // Switch to another view -> preserves dirty 68.0 draft
            coordinator.SelectedView = view2;
            Assert.AreEqual(2, host.SentLoadModels.Count);
            Assert.AreEqual(expectedYaw, host.SentLoadModels[1].Payload.Placement.InternalToEnuYawRad, 1e-9);
            Assert.AreEqual(68.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            // Switch back to {3D} and Refresh -> still preserves dirty 68.0 draft
            coordinator.SelectedView = default3D;
            coordinator.RefreshCommand.Execute(null);
            Assert.AreEqual(4, host.SentLoadModels.Count);
            Assert.AreEqual(expectedYaw, host.SentLoadModels[3].Payload.Placement.InternalToEnuYawRad, 1e-9);
            Assert.AreEqual(68.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
        }

        [Test]
        public void ProcessFailed_WhenNoModelLoadedYetAndDraftDirty_ResetsToolModeAndReplaysDraftPlacement()
        {
            var default3D = new TilesViewerViewOption("view-3d", "{3D}", isDefault3D: true, isPerspective: false, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-3d", default3D) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsNull(coordinator.SelectedView);
            Assert.IsEmpty(host.SentLoadModels);

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 52.0;
            coordinator.LocateDrawer.ActiveInteractionMode = "pickStreetGrade";
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);

            host.RaiseProcessFailed("RenderProcessExited");
            Assert.AreEqual("navigate", coordinator.LocateDrawer.ActiveInteractionMode);

            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(2, host.SentInits.Count);
            Assert.AreEqual(2, host.SentUpdatePlacements.Count);
            Assert.AreEqual(
                host.SentUpdatePlacements[0].Placement.InternalToEnuYawRad,
                host.SentUpdatePlacements[1].Placement.InternalToEnuYawRad,
                1e-9);
            Assert.AreEqual("navigate", coordinator.LocateDrawer.ActiveInteractionMode);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
        }

        [Test]
        public void ProcessFailed_ResetsToolModeToNavigate_AndReplaysInitAndLoadModelFromActiveDraft()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 88.0;
            coordinator.LocateDrawer.ActiveInteractionMode = "moveModel";
            coordinator.LocateDrawer.LotBoundariesEnabled = false;
            host.RaiseLotBoundaryDrawn(new[]
            {
                new Synthetic.Features.TilesViewer.Contracts.EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new Synthetic.Features.TilesViewer.Contracts.EnuPoint2DPayload { East = 15.0, North = 0.0 },
                new Synthetic.Features.TilesViewer.Contracts.EnuPoint2DPayload { East = 15.0, North = 15.0 }
            });
            double expectedYaw = host.SentUpdatePlacements[0].Placement.InternalToEnuYawRad;

            host.RaiseProcessFailed("RenderProcessExited");
            Assert.AreEqual(1, host.ReloadCount);
            Assert.AreEqual("navigate", coordinator.LocateDrawer.ActiveInteractionMode);

            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(2, host.SentInits.Count);
            Assert.AreEqual(2, host.SentLoadModels.Count);
            Assert.AreEqual(expectedYaw, host.SentLoadModels[1].Payload.Placement.InternalToEnuYawRad, 1e-9);
            Assert.AreEqual(88.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual("navigate", coordinator.LocateDrawer.ActiveInteractionMode);
            Assert.GreaterOrEqual(host.SentLotBoundaries.Count, 2);
            Synthetic.Features.TilesViewer.Contracts.SetLotBoundariesPayload replayedLots = host.SentLotBoundaries.Last();
            Assert.IsFalse(replayedLots.Enabled);
            Assert.AreEqual(1, replayedLots.Polygons.Count);
            Assert.AreEqual("Drawn Lot 1", replayedLots.Polygons[0].Name);

            // Also verify BrowserProcessExited -> RetryViewer resets tool mode and replays active draft
            coordinator.LocateDrawer.ActiveInteractionMode = "drawLotBoundary";
            host.RaiseProcessFailed("BrowserProcessExited");
            Assert.AreEqual("navigate", coordinator.LocateDrawer.ActiveInteractionMode);

            coordinator.RetryViewerCommand.Execute(null);
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(3, host.SentInits.Count);
            Assert.AreEqual(3, host.SentLoadModels.Count);
            Assert.AreEqual(expectedYaw, host.SentLoadModels[2].Payload.Placement.InternalToEnuYawRad, 1e-9);
            Assert.AreEqual("navigate", coordinator.LocateDrawer.ActiveInteractionMode);
        }

        [Test]
        public void PendingLoadModel_WhenDirtyEditOccursBeforeInitialized_FlushesLatestDraftPlacement()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();

            // Edit draft BEFORE Ready/Initialized arrive (so _pendingLoadModel was built with 0.0)
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 110.0;
            double expectedYaw = host.SentUpdatePlacements[0].Placement.InternalToEnuYawRad;

            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(expectedYaw, host.SentLoadModels[0].Payload.Placement.InternalToEnuYawRad, 1e-9);
        }

        [Test]
        public void ProcessFailed_OnHostInitialized_ReplaysLoadModelLotBoundariesCameraAndSunInStrictOrder_WithLatestPoseAndOverrides()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();

            // Initial startup ordering: Ready sends ONLY init; Initialized sends loadModel -> setLotBoundaries -> setCamera -> setSun (no duplicate lotBoundaries after camera/sun)
            host.CallLog.Clear();
            host.RaiseReady();
            Assert.AreEqual(new[] { "init" }, host.CallLog);

            host.CallLog.Clear();
            host.RaiseInitialized();
            Assert.AreEqual(
                new[] { "loadModel", "setLotBoundaries", "setCamera", "setSun" },
                host.CallLog,
                "Initial OnHostInitialized must flush loadModel -> setLotBoundaries -> setCamera -> setSun in strict order.");

            // Apply unsaved sidecar overrides (2-Point, HFOV 96, manual sun 16:30) and user navigation pose/shift via cameraChanged
            coordinator.ViewsDrawer.HfovDegrees = 96.0;
            coordinator.ViewsDrawer.SetProjection(CameraProjectionMode.TwoPoint);
            coordinator.ViewsDrawer.TimeOfDayMinutes = 16 * 60 + 30;
            host.RaiseCameraChanged(new Synthetic.Features.TilesViewer.Contracts.CameraChangedPayload
            {
                Pose = new Synthetic.Features.TilesViewer.Contracts.CameraPoseEnuPayload
                {
                    PositionEnu = new Synthetic.Features.TilesViewer.Contracts.EnuVec3Payload { East = 12.5, North = -34.0, Up = 18.25 },
                    ForwardEnu = new Synthetic.Features.TilesViewer.Contracts.EnuVec3Payload { East = 0.6, North = 0.8, Up = 0.0 },
                    UpEnu = new Synthetic.Features.TilesViewer.Contracts.EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                VerticalShiftRad = 0.27,
                OrthoWidthMeters = 75.0
            });

            // Crash & reload: edit HFOV while host is down to also ensure PreservePosition is forced false on replay
            host.RaiseProcessFailed("RenderProcessExited");
            coordinator.ViewsDrawer.HfovDegrees = 102.0;

            host.CallLog.Clear();
            host.RaiseReady();
            Assert.AreEqual(
                new[] { "init" },
                host.CallLog,
                "OnHostReady must send ONLY init (never setCamera or setSun).");

            host.CallLog.Clear();
            host.RaiseInitialized();
            Assert.AreEqual(
                new[] { "loadModel", "setLotBoundaries", "setCamera", "setSun" },
                host.CallLog,
                "Post-ProcessFailed OnHostInitialized must replay loadModel -> setLotBoundaries -> setCamera -> setSun in strict order.");

            Synthetic.Features.TilesViewer.Contracts.SetCameraPayload replayedCam = host.SentCameras.Last();
            Assert.IsFalse(replayedCam.PreservePosition, "Crash replay must set PreservePosition = false so reloaded Cesium applies full pose.");
            Assert.AreEqual(102.0, replayedCam.HfovDeg, 1e-6);
            Assert.AreEqual(Synthetic.Features.TilesViewer.Contracts.ViewerCameraProjections.TwoPoint, replayedCam.Projection);
            Assert.AreEqual(0.27, replayedCam.VerticalShiftRad, 1e-6);
            Assert.AreEqual(12.5, replayedCam.Pose.PositionEnu.East, 1e-6);
            Assert.AreEqual(-34.0, replayedCam.Pose.PositionEnu.North, 1e-6);
            Assert.AreEqual(18.25, replayedCam.Pose.PositionEnu.Up, 1e-6);
            Assert.AreEqual(0.6, replayedCam.Pose.ForwardEnu.East, 1e-6);
            Assert.AreEqual(0.8, replayedCam.Pose.ForwardEnu.North, 1e-6);
            Assert.AreEqual(0.0, replayedCam.Pose.ForwardEnu.Up, 1e-6);

            Synthetic.Features.TilesViewer.Contracts.SetSunPayload replayedSun = host.SentSuns.Last();
            Assert.IsTrue(replayedSun.IsOverride);
            Assert.AreEqual("2026-06-21T20:30:00Z", replayedSun.IsoUtc);
            Assert.AreEqual("Manual 16:30", replayedSun.SourceLabel);
        }

        [Test]
        public void ProcessFailed_OrthographicWidthZoomAndResetToRevitView_ReplaysAccurateOrthoWidthAndClearsDriftOnReset()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Switch to Orthographic and zoom width to 135m via cameraChanged
            coordinator.ViewsDrawer.SetProjection(CameraProjectionMode.Orthographic);
            host.RaiseCameraChanged(new Synthetic.Features.TilesViewer.Contracts.CameraChangedPayload
            {
                Pose = new Synthetic.Features.TilesViewer.Contracts.CameraPoseEnuPayload
                {
                    PositionEnu = new Synthetic.Features.TilesViewer.Contracts.EnuVec3Payload { East = 25.0, North = -10.0, Up = 40.0 },
                    ForwardEnu = new Synthetic.Features.TilesViewer.Contracts.EnuVec3Payload { East = 0.0, North = 1.0, Up = -0.5 },
                    UpEnu = new Synthetic.Features.TilesViewer.Contracts.EnuVec3Payload { East = 0.0, North = 0.5, Up = 1.0 }
                },
                VerticalShiftRad = 0.0,
                OrthoWidthMeters = 135.0
            });

            host.RaiseProcessFailed("RenderProcessExited");
            host.RaiseReady();
            host.RaiseInitialized();

            Synthetic.Features.TilesViewer.Contracts.SetCameraPayload replayedOrtho = host.SentCameras.Last();
            Assert.AreEqual(Synthetic.Features.TilesViewer.Contracts.ViewerCameraProjections.Orthographic, replayedOrtho.Projection);
            Assert.AreEqual(135.0, replayedOrtho.OrthoWidthMeters, 1e-6);
            Assert.AreEqual(25.0, replayedOrtho.Pose.PositionEnu.East, 1e-6);
            Assert.IsFalse(replayedOrtho.PreservePosition);

            // ResetToRevitView clears navigated pose drift so a subsequent ProcessFailed replays canonical Revit pose/width
            coordinator.ResetToRevitView();
            host.RaiseProcessFailed("RenderProcessExited");
            host.RaiseReady();
            host.RaiseInitialized();

            Synthetic.Features.TilesViewer.Contracts.SetCameraPayload replayedAfterReset = host.SentCameras.Last();
            Assert.AreEqual(CameraFovMath.DefaultOrthoWidthMeters, replayedAfterReset.OrthoWidthMeters, 1e-6);
            Assert.AreNotEqual(25.0, replayedAfterReset.Pose.PositionEnu.East);
        }

        [Test]
        public void ExportTab_AndActiveSafeFrame_ReplayAfterProcessFailed_WithoutAlteringInitOrderWhenInactive()
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildContext("view-1", view) };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.ActiveInspectorTab = TilesViewerInspectorTab.Export;
            Assert.IsTrue(coordinator.IsExportTabActive);
            Assert.IsFalse(coordinator.IsLocateTabActive);
            Assert.IsFalse(coordinator.IsViewsTabActive);

            coordinator.InitializeSession();
            host.RaiseReady();
            host.CallLog.Clear();
            host.RaiseInitialized();
            Assert.AreEqual(
                new[] { "loadModel", "setLotBoundaries", "setCamera", "setSun" },
                host.CallLog,
                "Inactive Safe Frame must not alter initial OnHostInitialized call order.");

            // Enable Safe Frame -> emits setSafeFrame immediately
            coordinator.ExportDrawer.ShowSafeFrame = true;
            Assert.AreEqual(1, host.SentSafeFrames.Count);
            Assert.IsTrue(host.SentSafeFrames[0].Enabled);
            Assert.AreEqual(1920, host.SentSafeFrames[0].TargetWidthPx);
            Assert.AreEqual(1080, host.SentSafeFrames[0].TargetHeightPx);

            // Crash & reload -> replays active Safe Frame after setSun
            host.RaiseProcessFailed("RenderProcessExited");
            host.RaiseReady();
            host.CallLog.Clear();
            host.RaiseInitialized();

            Assert.AreEqual(
                new[] { "loadModel", "setLotBoundaries", "setCamera", "setSun", "setSafeFrame" },
                host.CallLog);
            Assert.AreEqual(2, host.SentSafeFrames.Count);
            Assert.IsTrue(host.SentSafeFrames[1].Enabled);
        }

        [Test]
        public async Task ExportPng_WritesDeterministicPng_PersistsPrefs_AndOpensCompletionDialog()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"TilesExportCoord_{Guid.NewGuid():N}");
            string prefsPath = Path.Combine(tempDir, "prefs.json");
            string outDir = Path.Combine(tempDir, "Exports");
            Directory.CreateDirectory(tempDir);

            try
            {
                var adapter = new FakeTilesViewerAdapter
                {
                    ContextToReturn = BuildContext("view-1", new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true))
                };
                var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
                var host = new Fake3DTilesViewerHost
                {
                    NextCaptureResultToReturn = new CaptureImageResult
                    {
                        PngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01 },
                        WidthPx = 1920,
                        HeightPx = 1080,
                        AttributionText = "Map data © Google"
                    }
                };

                var prefsStore = new TilesViewerUserPrefsStore(prefsPath);
                var completionDialog = new FakeExportCompletionDialogService();
                var fixedNow = new DateTime(2026, 12, 17, 15, 30, 45);

                using var coordinator = new TilesViewerCoordinator(
                    dispatcher,
                    host,
                    new FakeGoogleMapsConfigProvider(),
                    userPrefsStore: prefsStore,
                    exportCompletionDialogService: completionDialog,
                    localNow: () => fixedNow);

                coordinator.InitializeSession();
                host.RaiseReady();
                host.RaiseInitialized();

                coordinator.ExportDrawer.OutputFolder = outDir;
                coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.FullHd;
                Assert.AreEqual(string.Empty, prefsStore.Load().LastOutputFolder);
                Assert.IsTrue(coordinator.ExportDrawer.CanExport, $"CanExport=false (IsInit={coordinator.HasLoadedModel}, IsRevitBusy={coordinator.IsRevitBusy}, IsExporting={coordinator.IsExporting})");

                await coordinator.ExportPngAsync();

                string expectedPath = Path.Combine(outDir, "TestProject.rvt_Perspective 1_1920x1080_20261217_153045.png");
                Assert.IsTrue(File.Exists(expectedPath), $"Expected file missing: {expectedPath}. Status='{coordinator.ExportDrawer.ExportStatusMessage}', Error='{coordinator.ExportDrawer.ExportErrorMessage}'");
                Assert.AreEqual(1, completionDialog.ShownDialogs.Count);
                Assert.AreEqual(expectedPath, completionDialog.ShownDialogs[0].PrimaryFilePath);
                Assert.IsFalse(coordinator.ExportDrawer.IsExporting);
                Assert.IsFalse(coordinator.ExportDrawer.HasExportError);
                Assert.AreEqual(outDir, prefsStore.Load().LastOutputFolder);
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
        public async Task ExportPng_OnTimedOutAndDegradedCapture_SavesBestEffortPngAndOpensDialogWithWarnings()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"TilesExportWarn_{Guid.NewGuid():N}");
            string outDir = Path.Combine(tempDir, "Out");
            string prefsPath = Path.Combine(tempDir, "prefs.json");
            Directory.CreateDirectory(tempDir);

            try
            {
                var adapter = new FakeTilesViewerAdapter
                {
                    ContextToReturn = BuildContext("view-1", new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true))
                };
                var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
                byte[] validPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01 };
                var host = new Fake3DTilesViewerHost
                {
                    NextCaptureResultToReturn = new CaptureImageResult
                    {
                        PngBytes = validPng,
                        WidthPx = 1920,
                        HeightPx = 1080,
                        TilesTimedOut = true,
                        TilesDegraded = true,
                        AttributionText = "Map data © Google"
                    }
                };

                var prefsStore = new TilesViewerUserPrefsStore(prefsPath);
                var completionDialog = new FakeExportCompletionDialogService();
                var fixedNow = new DateTime(2026, 12, 17, 15, 30, 45);

                using var coordinator = new TilesViewerCoordinator(
                    dispatcher,
                    host,
                    new FakeGoogleMapsConfigProvider(),
                    userPrefsStore: prefsStore,
                    exportCompletionDialogService: completionDialog,
                    localNow: () => fixedNow);

                coordinator.InitializeSession();
                host.RaiseReady();
                host.RaiseInitialized();

                coordinator.ExportDrawer.OutputFolder = outDir;
                coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.FullHd;

                await coordinator.ExportPngAsync();

                string expectedPath = Path.Combine(outDir, "TestProject.rvt_Perspective 1_1920x1080_20261217_153045.png");
                Assert.IsTrue(File.Exists(expectedPath));
                Assert.AreEqual(1, completionDialog.ShownDialogs.Count);
                ExportCompletionViewModel shown = completionDialog.ShownDialogs[0];
                Assert.IsTrue(shown.HasWarnings);
                Assert.AreEqual("Export Completed with Warnings", shown.HeaderTitle);
                Assert.AreEqual(2, shown.WarningNotices.Count);
                StringAssert.Contains("timed out", shown.WarningNotices[0]);
                StringAssert.Contains("failed to load", shown.WarningNotices[1]);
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
        public async Task ExportPng_OnDiskWriteFailure_ShowsRedactedInlineError_SkipsDialog_AndLeavesPrefsUnchanged()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"TilesExportErr_{Guid.NewGuid():N}");
            string prefsPath = Path.Combine(tempDir, "prefs.json");
            Directory.CreateDirectory(tempDir);

            try
            {
                var prefsStore = new TilesViewerUserPrefsStore(prefsPath);
                prefsStore.Save(new TilesViewerUserPrefs { LastOutputFolder = @"C:\GoodFolder" });

                var adapter = new FakeTilesViewerAdapter
                {
                    ContextToReturn = BuildContext("view-1", new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true))
                };
                var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
                var host = new Fake3DTilesViewerHost();
                var completionDialog = new FakeExportCompletionDialogService();

                using var coordinator = new TilesViewerCoordinator(
                    dispatcher,
                    host,
                    new FakeGoogleMapsConfigProvider(),
                    userPrefsStore: prefsStore,
                    exportCompletionDialogService: completionDialog);

                coordinator.InitializeSession();
                host.RaiseReady();
                host.RaiseInitialized();

                // Set a path > 250 chars so ResolveUniqueFilePath throws PathTooLongException
                string impossibleFolder = @"C:\" + new string('x', 240);
                host.CaptureImageHandler = (_, __) =>
                    throw new InvalidOperationException("CAPTURE_FAILED: key AIzaFakeKey1234567890 failed");

                coordinator.ExportDrawer.OutputFolder = impossibleFolder;
                Assert.AreEqual(@"C:\GoodFolder", prefsStore.Load().LastOutputFolder);
                Assert.IsTrue(coordinator.ExportDrawer.CanExport, $"CanExport=false (HasLoadedModel={coordinator.HasLoadedModel}, IsRevitBusy={coordinator.IsRevitBusy}, IsExporting={coordinator.IsExporting})");

                await coordinator.ExportPngAsync();

                Assert.IsFalse(coordinator.ExportDrawer.IsExporting);
                Assert.IsTrue(coordinator.ExportDrawer.HasExportError, $"Expected error, got Status='{coordinator.ExportDrawer.ExportStatusMessage}', CoordStatus='{coordinator.StatusMessage}'");
                StringAssert.DoesNotContain("AIzaFakeKey1234567890", coordinator.ExportDrawer.ExportErrorMessage);
                Assert.AreEqual(0, completionDialog.ShownDialogs.Count);
                Assert.AreEqual(@"C:\GoodFolder", prefsStore.Load().LastOutputFolder);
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
        public async Task Dispose_CancelsInFlightCaptureWithoutWritingStrayFilesOrOpeningDialog()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"TilesExportCancel_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                var adapter = new FakeTilesViewerAdapter
                {
                    ContextToReturn = BuildContext("view-1", new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true))
                };
                var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
                var host = new Fake3DTilesViewerHost();
                var tcs = new TaskCompletionSource<CaptureImageResult>();
                host.CaptureImageHandler = (_, ct) =>
                {
                    ct.Register(() => tcs.TrySetCanceled(ct));
                    return tcs.Task;
                };

                var completionDialog = new FakeExportCompletionDialogService();
                var coordinator = new TilesViewerCoordinator(
                    dispatcher,
                    host,
                    new FakeGoogleMapsConfigProvider(),
                    exportCompletionDialogService: completionDialog);

                coordinator.InitializeSession();
                host.RaiseReady();
                host.RaiseInitialized();
                coordinator.ExportDrawer.OutputFolder = tempDir;

                Task exportTask = coordinator.ExportPngAsync();
                coordinator.Dispose();
                await exportTask;

                Assert.AreEqual(0, Directory.GetFiles(tempDir, "*.png").Length);
                Assert.AreEqual(0, completionDialog.ShownDialogs.Count);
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
        public async Task SaveFramingToViewAsync_CommitsOnlyFramingToBaseline_WithoutCommittingUncommittedViewsTweaks()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view1);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Uncommitted Views camera tweak (HFOV 95) + uncommitted Export framing (UltraHd)
            coordinator.ViewsDrawer.HfovDegrees = 95.0;
            coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.UltraHd;
            Assert.IsTrue(coordinator.ViewsDrawer.HasUnsavedSidecarChanges);
            Assert.IsTrue(coordinator.ExportDrawer.HasUnsavedFramingChanges);
            Assert.IsTrue(coordinator.ExportDrawer.CanSaveFramingToView);

            bool saved = await coordinator.SaveFramingToViewAsync();

            Assert.IsTrue(saved);
            Assert.AreEqual(1, adapter.SavedSidecarStores.Count);
            ViewCameraSidecar savedView1 = adapter.SavedSidecarStores[0].Sidecars["view-1"];
            Assert.AreEqual(CameraFovMath.DefaultHfovDegrees, savedView1.HfovDegrees, 1e-6, "Uncommitted Views HFOV must NOT be committed.");
            Assert.IsTrue(savedView1.Extensions.TryGetValue(ViewsDrawerViewModel.TilesViewerExtensionKey, out string? rawFraming));
            Assert.IsTrue(TilesViewerExportFramingSerializer.TryDeserialize(rawFraming, out TilesViewerExportFraming? parsed, out _));
            Assert.AreEqual(ExportResolutionPreset.UltraHd, parsed!.Preset);

            // Export framing is clean, while Views draft remains dirty
            Assert.IsFalse(coordinator.ExportDrawer.HasUnsavedFramingChanges);
            Assert.IsTrue(coordinator.ViewsDrawer.HasUnsavedSidecarChanges);
        }

        [Test]
        public async Task RequestCloseAsync_WithOnlyExportFramingDirty_FoldsIntoUnifiedSaveDiscardCancel()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view1);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService { SaveDiscardCancelResult = UnsavedChangesChoice.Cancel };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.UltraHd;
            Assert.IsTrue(coordinator.ExportDrawer.HasUnsavedFramingChanges);

            // Cancel keeps window open and preserves framing draft
            bool cancelIntercepted = coordinator.TryHandleManualClose(() => { }, out Task<bool> cancelTask);
            Assert.IsTrue(cancelIntercepted);
            Assert.IsFalse(await cancelTask);
            Assert.AreEqual(1, promptService.SaveDiscardCancelPrompts.Count);
            Assert.IsTrue(coordinator.ExportDrawer.HasUnsavedFramingChanges);

            // Discard clears framing draft and closes
            promptService.SaveDiscardCancelResult = UnsavedChangesChoice.Discard;
            bool discardIntercepted = coordinator.TryHandleManualClose(() => { }, out Task<bool> discardTask);
            Assert.IsFalse(discardIntercepted);
            Assert.IsTrue(await discardTask);
            Assert.IsFalse(coordinator.ExportDrawer.HasUnsavedFramingChanges);
            Assert.AreEqual(ExportResolutionPreset.FullHd, coordinator.ExportDrawer.SelectedPreset);
            Assert.AreEqual(0, adapter.SavedSidecarStores.Count);

            // Make framing dirty again -> Save persists Extensions["tilesViewer"] and closes
            coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.Custom;
            coordinator.ExportDrawer.WidthPx = 1280;
            promptService.SaveDiscardCancelResult = UnsavedChangesChoice.Save;
            bool closedWithoutPrompt = false;
            bool saveIntercepted = coordinator.TryHandleManualClose(() => closedWithoutPrompt = true, out Task<bool> saveTask);
            Assert.IsTrue(saveIntercepted);
            Assert.IsTrue(await saveTask);
            Assert.IsTrue(closedWithoutPrompt);
            Assert.IsFalse(coordinator.ExportDrawer.HasUnsavedFramingChanges);
            Assert.AreEqual(1, adapter.SavedSidecarStores.Count);
            Assert.IsTrue(adapter.SavedSidecarStores[0].Sidecars["view-1"].Extensions.ContainsKey(ViewsDrawerViewModel.TilesViewerExtensionKey));
        }

        [Test]
        public void TrySwitchDocument_WithExportFramingDirty_FoldsIntoUnifiedSaveAndHonorsReadOnlySchema()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view1);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var promptService = new FakeUserPromptService
            {
                ConfirmationResult = true,
                SaveDiscardCancelResult = UnsavedChangesChoice.Save
            };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: promptService);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.UltraHd;
            TilesViewerPinnedDocumentSaveRequest? captured = null;
            bool switched = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => { },
                () => { },
                req =>
                {
                    captured = req;
                    return new TilesViewerPinnedDocumentSaveOutcome
                    {
                        Succeeded = true,
                        ViewsAttempted = true,
                        ViewsSucceeded = true
                    };
                });

            Assert.IsTrue(switched);
            Assert.IsNotNull(captured);
            Assert.IsTrue(captured!.HasSidecarStore);
            Assert.IsTrue(captured.SidecarStore!.Sidecars["view-1"].Extensions.ContainsKey(ViewsDrawerViewModel.TilesViewerExtensionKey));
            Assert.IsFalse(coordinator.ExportDrawer.HasUnsavedFramingChanges);

            // Read-only schema skips framing save and treats switch as clean
            coordinator.ExportDrawer.SetReadOnlySchema(true);
            coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.Custom;
            promptService.SaveDiscardCancelPrompts.Clear();
            promptService.ConfirmedPrompts.Clear();
            int syncCalls = 0;
            bool switchedReadOnly = coordinator.TrySwitchDocument(
                "DocA.rvt",
                "DocB.rvt",
                () => { },
                () => { },
                _ =>
                {
                    syncCalls++;
                    return new TilesViewerPinnedDocumentSaveOutcome { Succeeded = true };
                });

            Assert.IsTrue(switchedReadOnly);
            Assert.AreEqual(0, syncCalls);
            Assert.AreEqual(1, promptService.ConfirmedPrompts.Count);
            Assert.IsEmpty(promptService.SaveDiscardCancelPrompts);
        }

        [Test]
        public async Task UpdateRevitViewAsync_And_SaveAsNewViewAsync_IncludeExportFramingDraft()
        {
            var view1 = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext ctx = BuildContext("view-1", view1);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
            var textPrompt = new FakeTextInputPromptService { ResponseToReturn = "Perspective 1 - Copy" };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                textInputPromptService: textPrompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            var sampleCameraState = new CameraStatePayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 50.0 },
                    ForwardEnu = new EnuVec3Payload { East = 0.0, North = 1.0, Up = 0.0 },
                    UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                },
                HfovDeg = 70.0,
                VfovDeg = 42.0,
                Projection = ViewerCameraProjections.ThreePoint
            };

            // Dirty Export framing -> UpdateRevitViewAsync persists it and clears framing draft
            coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.UltraHd;
            host.NextCameraStateToReturn = sampleCameraState;
            Assert.IsTrue(await coordinator.UpdateRevitViewAsync());
            Assert.AreEqual(1, adapter.UpdateRevitViewCalls.Count);
            Assert.IsTrue(adapter.UpdateRevitViewCalls[0].Request.ViewSidecarToSave!.Extensions.TryGetValue(
                ViewsDrawerViewModel.TilesViewerExtensionKey,
                out string? updatedJson));
            Assert.IsTrue(TilesViewerExportFramingSerializer.TryDeserialize(updatedJson, out TilesViewerExportFraming? updatedFraming, out _));
            Assert.AreEqual(ExportResolutionPreset.UltraHd, updatedFraming!.Preset);
            Assert.IsFalse(coordinator.ExportDrawer.HasUnsavedFramingChanges);

            // Dirty Export framing again -> SaveAsNewViewAsync clones it onto the new view
            coordinator.ExportDrawer.SelectedPreset = ExportResolutionPreset.Custom;
            coordinator.ExportDrawer.WidthPx = 1280;
            host.NextCameraStateToReturn = sampleCameraState;
            Assert.IsTrue(await coordinator.SaveAsNewViewAsync());
            Assert.AreEqual(1, adapter.SaveAsNewViewCalls.Count);
            Assert.IsTrue(adapter.SaveAsNewViewCalls[0].Request.ViewSidecarToSave!.Extensions.TryGetValue(
                ViewsDrawerViewModel.TilesViewerExtensionKey,
                out string? clonedJson));
            Assert.IsTrue(TilesViewerExportFramingSerializer.TryDeserialize(clonedJson, out TilesViewerExportFraming? clonedFraming, out _));
            Assert.AreEqual(ExportResolutionPreset.Custom, clonedFraming!.Preset);
            Assert.AreEqual(1280, clonedFraming.WidthPx);
        }

        [Test]
        public void TilesViewerModelUrl_Build_FormatsCanonicalUrlAndValidatesRevision()
        {
            Assert.AreEqual("https://synthetic-models.local/models/model-1.glb", TilesViewerModelUrl.Build(1));
            Assert.AreEqual("https://synthetic-models.local/models/model-42.glb", TilesViewerModelUrl.Build(42));
            Assert.Throws<ArgumentOutOfRangeException>(() => TilesViewerModelUrl.Build(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => TilesViewerModelUrl.Build(-5));
        }

        [TestCase("https://synthetic-models.local/models/model-1.glb", true, 1)]
        [TestCase("https://synthetic-models.local/models/model-42.glb", true, 42)]
        [TestCase("HTTPS://SYNTHETIC-MODELS.LOCAL/MODELS/MODEL-7.GLB", true, 7)]
        [TestCase("https://other-host.local/models/model-1.glb", false, 0)]
        [TestCase("https://synthetic-models.local/models/model-0.glb", false, 0)]
        [TestCase("https://synthetic-models.local/models/model--1.glb", false, 0)]
        [TestCase("https://synthetic-models.local/models/model-abc.glb", false, 0)]
        [TestCase("https://synthetic-models.local/models/model-.glb", false, 0)]
        [TestCase("https://synthetic-models.local/models/model-1.gltf", false, 0)]
        [TestCase("", false, 0)]
        [TestCase(null, false, 0)]
        public void TilesViewerModelUrl_TryParseRevision_ParsesValidAndRejectsInvalidUrls(
            string? uri,
            bool expectedSuccess,
            int expectedRevision)
        {
            bool parsed = TilesViewerModelUrl.TryParseRevision(uri, out int revision);

            Assert.AreEqual(expectedSuccess, parsed);
            Assert.AreEqual(expectedRevision, revision);
        }

        private sealed class FakeGoogleMapsRestClient : IGoogleMapsRestClient
        {
            public List<string> GeocodeAddresses { get; } = new List<string>();
            public List<(double Lat, double Lon)> ElevationCoords { get; } = new List<(double, double)>();

            public Func<string, string, CancellationToken, Task<GoogleMapsGeocodeOutcome>> GeocodeAsyncHandler { get; set; } =
                (address, _, __) => Task.FromResult(GoogleMapsGeocodeOutcome.Success(new[]
                {
                    new GoogleMapsGeocodeCandidate(address, 40.6374, -111.4783)
                }));

            public Func<double, double, string, CancellationToken, Task<GoogleMapsElevationOutcome>> ElevationAsyncHandler { get; set; } =
                (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));

            public Task<GoogleMapsGeocodeOutcome> GeocodeAddressAsync(
                string address,
                string apiKey,
                CancellationToken cancellationToken = default)
            {
                GeocodeAddresses.Add(address);
                return GeocodeAsyncHandler(address, apiKey, cancellationToken);
            }

            public Task<GoogleMapsElevationOutcome> GetElevationAsync(
                double latitudeDegrees,
                double longitudeDegrees,
                string apiKey,
                CancellationToken cancellationToken = default)
            {
                ElevationCoords.Add((latitudeDegrees, longitudeDegrees));
                return ElevationAsyncHandler(latitudeDegrees, longitudeDegrees, apiKey, cancellationToken);
            }
        }

        private sealed class ManualDispatchAdapterDispatcher : ICoalescedRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>
        {
            private readonly Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter _adapter;
            private bool _isBusy;

            public ManualDispatchAdapterDispatcher(Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter adapter)
            {
                _adapter = adapter;
            }

            public event EventHandler? IsBusyChanged;
            public bool IsBusy
            {
                get => _isBusy;
                set
                {
                    if (_isBusy != value)
                    {
                        _isBusy = value;
                        IsBusyChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
            }

            public Func<Type, DispatchStatus?>? InterceptStatus { get; set; }

            public void CancelCurrent() { }

            public Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                DispatchStatus? intercepted = InterceptStatus?.Invoke(typeof(TOutcome));
                if (intercepted.HasValue)
                {
                    return Task.FromResult(RevitDispatchOutcome<TOutcome>.Failed(intercepted.Value));
                }

                TOutcome value = operation(_adapter, request, CancellationToken.None, progress);
                return Task.FromResult(RevitDispatchOutcome<TOutcome>.Succeeded(value));
            }
        }

        [Test]
        public async Task InitializeSession_DeerValleyZeroElevationAddressGeolocated_AwaitsAutoSeedAndPlacesAtTerrainHeight()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = async (_, __, ___) =>
                {
                    await Task.Delay(20);
                    return GoogleMapsGeocodeOutcome.Success(new[]
                    {
                        new GoogleMapsGeocodeCandidate("Deer Valley, Park City, UT", 40.6374, -111.4783)
                    });
                },
                ElevationAsyncHandler = async (_, __, ___, ____) =>
                {
                    await Task.Delay(20);
                    return GoogleMapsElevationOutcome.Success(2200.0, 4.7);
                }
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var view = new TilesViewerViewOption("view-dv", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var ctx = new TilesViewerDocumentContext
            {
                DocumentTitle = "DeerValley.rvt",
                ActiveViewUniqueId = "view-dv",
                EligibleViews = new[] { view },
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 0.0,
                    NativeLongitudeDegrees = 0.0,
                    ActiveLocationElevationFeet = 0.0,
                    ProjectAddress = "Deer Valley, Park City, UT"
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            await coordinator.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(80);
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(VerticalDatumMode.LocalReference, coordinator.LocateDrawer.VerticalDatumMode);
            Assert.AreEqual(2200.0, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);
            Assert.AreEqual(1, host.SentLoadModels.Count);
            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(40.6374, -111.4783);
            Assert.AreEqual(2200.0 + expectedUndulation, host.SentLoadModels[0].Payload.Placement.Origin.EllipsoidHeightMeters, 1e-3);
            Assert.IsEmpty(host.SentUpdatePlacements, "Background launch auto-seed must not emit pre-loadModel flyTo updates.");
        }

        [Test]
        public async Task InitializeSession_TrulySurveyedDeerValley_UpgradesToSurveyedAslAndOrdersLoadModelBeforeRefreshedSetCamera()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                // Complete asynchronously during ExportAndLoadViewAsync's 2 s wait so initial bundled snapshot
                // runs in LocalReference and M3 triggers the awaited follow-up ReadViewCameraSnapshot in SurveyedAsl.
                ElevationAsyncHandler = async (_, __, ___, ____) =>
                {
                    await Task.Delay(30);
                    return GoogleMapsElevationOutcome.Success(2200.0, 4.7);
                }
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var view = new TilesViewerViewOption("view-dv", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var ctx = new TilesViewerDocumentContext
            {
                DocumentTitle = "DeerValleySurveyed.rvt",
                ActiveViewUniqueId = "view-dv",
                EligibleViews = new[] { view },
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 40.6374,
                    NativeLongitudeDegrees = -111.4783,
                    ActiveLocationElevationFeet = 7218.0
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            await coordinator.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(50);
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, coordinator.LocateDrawer.VerticalDatumMode);
            Assert.AreEqual(2200.0, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);

            // First call is from bundled export in LocalReference; second is the awaited M3 refresh in SurveyedAsl.
            Assert.AreEqual(2, adapter.ReadCameraSnapshotCalls.Count);
            Assert.AreEqual(VerticalDatumMode.LocalReference, adapter.ReadCameraSnapshotCalls[0].Frame.VerticalDatumMode);
            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, adapter.ReadCameraSnapshotCalls[1].Frame.VerticalDatumMode);

            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentCameras.Count);
            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(40.6374, -111.4783);
            Assert.AreEqual(expectedUndulation, host.SentLoadModels[0].Payload.Placement.Origin.EllipsoidHeightMeters, 1e-3);

            int loadIndex = host.CallLog.IndexOf("loadModel");
            int camIndex = host.CallLog.IndexOf("setCamera");
            Assert.GreaterOrEqual(loadIndex, 0);
            Assert.Greater(camIndex, loadIndex, "loadModel must always be sent strictly before setCamera.");
        }

        [Test]
        public async Task InitializeSession_LateDatumUpgradeAfterTimeout_RefreshesCameraWhenInitialized()
        {
            var elevationTcs = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) => elevationTcs.Task
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var view = new TilesViewerViewOption("view-dv", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var ctx = new TilesViewerDocumentContext
            {
                DocumentTitle = "DeerValleyLate.rvt",
                ActiveViewUniqueId = "view-dv",
                EligibleViews = new[] { view },
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 40.6374,
                    NativeLongitudeDegrees = -111.4783,
                    ActiveLocationElevationFeet = 7218.0
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            // Wait past the 2s bounded launch auto-seed timeout
            await Task.Delay(2300);

            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentCameras.Count);
            // Initial bundled export recorded 1 call in LocalReference
            Assert.AreEqual(1, adapter.ReadCameraSnapshotCalls.Count);
            Assert.AreEqual(VerticalDatumMode.LocalReference, adapter.ReadCameraSnapshotCalls[0].Frame.VerticalDatumMode);

            // Late auto-seed resolves and upgrades LocalReference -> SurveyedAsl
            elevationTcs.SetResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));
            await coordinator.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));

            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, coordinator.LocateDrawer.VerticalDatumMode);
            Assert.AreEqual(2, adapter.ReadCameraSnapshotCalls.Count);
            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, adapter.ReadCameraSnapshotCalls[1].Frame.VerticalDatumMode);
            Assert.AreEqual(2, host.SentCameras.Count);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.AreNotEqual(true, host.SentUpdatePlacements[0].FlyTo);
        }

        [Test]
        public async Task InitializeSession_LateDatumUpgradeBeforeHostInitialized_InvalidatesStalePendingCamera()
        {
            var elevationTcs = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) => elevationTcs.Task
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var view = new TilesViewerViewOption("view-dv", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var ctx = new TilesViewerDocumentContext
            {
                DocumentTitle = "DeerValleyPreInit.rvt",
                ActiveViewUniqueId = "view-dv",
                EligibleViews = new[] { view },
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 40.6374,
                    NativeLongitudeDegrees = -111.4783,
                    ActiveLocationElevationFeet = 7218.0
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            // Wait past the 2s bounded timeout while host is NOT yet initialized
            await Task.Delay(2300);

            // Initial bundled export recorded 1 call in LocalReference
            Assert.AreEqual(1, adapter.ReadCameraSnapshotCalls.Count);
            Assert.AreEqual(VerticalDatumMode.LocalReference, adapter.ReadCameraSnapshotCalls[0].Frame.VerticalDatumMode);

            elevationTcs.SetResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));
            await coordinator.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));

            Assert.AreEqual(2, adapter.ReadCameraSnapshotCalls.Count);
            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, adapter.ReadCameraSnapshotCalls[1].Frame.VerticalDatumMode);

            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentCameras.Count);
            int loadIndex = host.CallLog.IndexOf("loadModel");
            int camIndex = host.CallLog.IndexOf("setCamera");
            Assert.Greater(camIndex, loadIndex);
        }

        [Test]
        public async Task ExportAndLoadView_DisposeAndViewSwitchAbort_RedetectIsolated_AndBusyRefreshClearsPendingCamera()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();

            // A. Dispose during 2 s wait aborts without calling SendLoadModel
            var tcsDispose = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var restDispose = new FakeGoogleMapsRestClient { ElevationAsyncHandler = (_, __, ___, ____) => tcsDispose.Task };
            using (var qg = new GoogleMapsQuotaGuard(restDispose, configProvider))
            {
                var viewA = new TilesViewerViewOption("view-a", "View A", false, true, true);
                var ctx = new TilesViewerDocumentContext
                {
                    DocumentTitle = "DisposeTest.rvt",
                    ActiveViewUniqueId = "view-a",
                    EligibleViews = new[] { viewA },
                    GeolocationContext = new GeolocationReadContextOutcome
                    {
                        Succeeded = true,
                        StorageState = GeolocationStorageState.None,
                        NativeLatitudeDegrees = 40.6374,
                        NativeLongitudeDegrees = -111.4783
                    }
                };
                var host = new Fake3DTilesViewerHost();
                var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(
                    new FakeTilesViewerAdapter { ContextToReturn = ctx });
                using (var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: qg))
                {
                    coordinator.InitializeSession();
                    host.RaiseReady();
                    host.RaiseInitialized();
                    Assert.IsEmpty(host.SentLoadModels);
                }

                tcsDispose.TrySetResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));
                await Task.Delay(50);
                Assert.IsEmpty(host.SentLoadModels);
            }

            // B. Manual Redetect hanging does not stall concurrent view export
            var tcsRedetect = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            DateTimeOffset clock = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
            int callNum = 0;
            var restRedetect = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) =>
                {
                    callNum++;
                    // First call fails so GoogleMapsQuotaGuard does not cache the coordinate;
                    // second call (manual Redetect) hangs on tcsRedetect.
                    return callNum == 1
                        ? Task.FromResult(GoogleMapsElevationOutcome.Failure(GoogleMapsApiErrorKind.OfflineOrTimeout, "Transient"))
                        : tcsRedetect.Task;
                }
            };
            using (var qg = new GoogleMapsQuotaGuard(restRedetect, configProvider, () => clock))
            {
                var view1 = new TilesViewerViewOption("view-1", "View 1", false, true, true);
                var ctx = new TilesViewerDocumentContext
                {
                    DocumentTitle = "RedetectIsolation.rvt",
                    ActiveViewUniqueId = "view-1",
                    EligibleViews = new[] { view1 },
                    GeolocationContext = new GeolocationReadContextOutcome
                    {
                        Succeeded = true,
                        StorageState = GeolocationStorageState.None,
                        NativeLatitudeDegrees = 40.6374,
                        NativeLongitudeDegrees = -111.4783
                    }
                };
                var host = new Fake3DTilesViewerHost();
                var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(
                    new FakeTilesViewerAdapter { ContextToReturn = ctx });
                using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: qg);
                coordinator.InitializeSession();
                await coordinator.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));
                host.RaiseReady();
                host.RaiseInitialized();
                Assert.AreEqual(1, host.SentLoadModels.Count);

                // Advance past endpoint cooldown so manual Redetect dispatches the hanging call
                clock = clock.AddSeconds(5);
                Task hangingRedetect = coordinator.LocateDrawer.RedetectLocationAsync();
                Assert.IsFalse(hangingRedetect.IsCompleted);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                coordinator.RefreshCommand.Execute(null);
                sw.Stop();
                Assert.AreEqual(2, host.SentLoadModels.Count);
                Assert.Less(sw.ElapsedMilliseconds, 1000, "Manual Redetect must not stall view export.");

                tcsRedetect.TrySetCanceled();
            }

            // C. Follow-up ReadViewCameraSnapshot BusyRejected clears _pendingSetCamera and updates status/diagnostic
            var restBusy = new FakeGoogleMapsRestClient
            {
                // Complete asynchronously during the 2 s wait so M3 executes the follow-up ReadViewCameraSnapshot.
                ElevationAsyncHandler = async (_, __, ___, ____) =>
                {
                    await Task.Delay(30);
                    return GoogleMapsElevationOutcome.Success(2200.0, 4.7);
                }
            };
            using (var qg = new GoogleMapsQuotaGuard(restBusy, configProvider))
            {
                var viewBusy = new TilesViewerViewOption("view-b", "View Busy", false, true, true);
                var ctx = new TilesViewerDocumentContext
                {
                    DocumentTitle = "BusyRefresh.rvt",
                    ActiveViewUniqueId = "view-b",
                    EligibleViews = new[] { viewBusy },
                    GeolocationContext = new GeolocationReadContextOutcome
                    {
                        Succeeded = true,
                        StorageState = GeolocationStorageState.None,
                        NativeLatitudeDegrees = 40.6374,
                        NativeLongitudeDegrees = -111.4783,
                        ActiveLocationElevationFeet = 7218.0
                    }
                };
                var host = new Fake3DTilesViewerHost();
                var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
                var dispatcher = new ManualDispatchAdapterDispatcher(adapter)
                {
                    InterceptStatus = t => t == typeof(CameraSnapshotOutcome) ? DispatchStatus.BusyRejected : (DispatchStatus?)null
                };
                using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: qg);
                coordinator.InitializeSession();
                await coordinator.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));
                await Task.Delay(60);
                host.RaiseReady();
                host.RaiseInitialized();

                Assert.AreEqual(1, host.SentLoadModels.Count);
                Assert.IsEmpty(host.SentCameras, "BusyRejected follow-up snapshot must clear stale _pendingSetCamera.");
                StringAssert.Contains("busy", coordinator.DiagnosticMessage.ToLowerInvariant());
                StringAssert.Contains("busy", coordinator.StatusMessage.ToLowerInvariant());
            }

            // D. Switching SelectedView during the 2 s wait aborts stale export without sending loadModel for the old view
            var tcsSwitch = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var restSwitch = new FakeGoogleMapsRestClient { ElevationAsyncHandler = (_, __, ___, ____) => tcsSwitch.Task };
            using (var qg = new GoogleMapsQuotaGuard(restSwitch, configProvider))
            {
                var viewA = new TilesViewerViewOption("view-old", "Old View", false, true, true);
                var viewB = new TilesViewerViewOption("view-new", "New View", false, true, false);
                var ctx = new TilesViewerDocumentContext
                {
                    DocumentTitle = "SwitchTest.rvt",
                    ActiveViewUniqueId = "view-old",
                    EligibleViews = new[] { viewA, viewB },
                    GeolocationContext = new GeolocationReadContextOutcome
                    {
                        Succeeded = true,
                        StorageState = GeolocationStorageState.None,
                        NativeLatitudeDegrees = 40.6374,
                        NativeLongitudeDegrees = -111.4783
                    }
                };
                var host = new Fake3DTilesViewerHost();
                var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
                var dispatcher = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapter);
                using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: qg);
                coordinator.InitializeSession();
                host.RaiseReady();
                host.RaiseInitialized();
                Assert.IsEmpty(host.SentLoadModels);

                // Switch view while initial auto-seed wait is still pending
                coordinator.SelectedView = viewB;
                tcsSwitch.TrySetResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));
                await coordinator.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));
                await Task.Delay(50);

                Assert.AreEqual(1, host.SentLoadModels.Count, "Only the newly selected view should emit loadModel.");
                Assert.AreEqual("view-new", coordinator.LoadedGeometryViewUniqueId);
            }
        }

        private sealed class DeferredCameraSnapshotDispatcher : ICoalescedRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>
        {
            private readonly Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter _adapter;

            public DeferredCameraSnapshotDispatcher(Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter adapter)
            {
                _adapter = adapter;
            }

            public Func<bool>? ShouldDeferCameraSnapshot { get; set; }
            public TaskCompletionSource<CameraSnapshotOutcome>? PendingSnapshotTcs { get; private set; }
            public bool IsBusy => false;
            public event EventHandler? IsBusyChanged { add { } remove { } }
            public void CancelCurrent() { }

            public async Task<RevitDispatchOutcome<TOutcome>> DispatchAsync<TRequest, TOutcome>(
                TRequest request,
                Func<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter, TRequest, CancellationToken, IProgress<ProgressState>?, TOutcome> operation,
                RevitDispatchMode mode = RevitDispatchMode.RejectIfBusy,
                IProgress<ProgressState>? progress = null)
            {
                if (typeof(TOutcome) == typeof(CameraSnapshotOutcome) && ShouldDeferCameraSnapshot?.Invoke() == true)
                {
                    var tcs = new TaskCompletionSource<CameraSnapshotOutcome>();
                    PendingSnapshotTcs = tcs;
                    CameraSnapshotOutcome result = await tcs.Task;
                    return RevitDispatchOutcome<TOutcome>.Succeeded((TOutcome)(object)result);
                }

                TOutcome value = operation(_adapter, request, CancellationToken.None, progress);
                return RevitDispatchOutcome<TOutcome>.Succeeded(value);
            }
        }

        [Test]
        public async Task InitializeSession_OnHostInitializedDuringInFlightLateDatumFlip_SkipsStaleReplayAndSendsRefreshedCamera()
        {
            var elevationTcs = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) => elevationTcs.Task
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var view = new TilesViewerViewOption("view-dv", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            var ctx = new TilesViewerDocumentContext
            {
                DocumentTitle = "DeerValleyCrashReplay.rvt",
                ActiveViewUniqueId = "view-dv",
                EligibleViews = new[] { view },
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 40.6374,
                    NativeLongitudeDegrees = -111.4783,
                    ActiveLocationElevationFeet = 7218.0
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new DeferredCameraSnapshotDispatcher(adapter)
            {
                ShouldDeferCameraSnapshot = () => true
            };

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            await Task.Delay(2300);

            // First init sends LocalReference loadModel + setCamera (sets _lastSentSetCamera + _lastSentSetCameraDatumMode).
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentCameras.Count);

            // Crash triggers wasCrashReplay = true and _isInitialized = false while _lastSentSetCamera is still LocalReference.
            host.RaiseProcessFailed("RenderProcessExited");

            // Late auto-seed upgrades LocalReference -> SurveyedAsl and starts deferred RefreshCameraSnapshotForDatumFlipAsync.
            elevationTcs.SetResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));
            await coordinator.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, coordinator.LocateDrawer.VerticalDatumMode);
            Assert.IsNotNull(dispatcher.PendingSnapshotTcs, "Expected late datum refresh to be in flight.");

            // OnHostInitialized fires while the late datum refresh is still in flight:
            // upgraded loadModel replays, but NO stale pre-flip setCamera may be sent.
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(2, host.SentLoadModels.Count);
            Assert.AreEqual(1, host.SentCameras.Count, "Must not replay stale pre-flip setCamera while late datum refresh is in flight.");

            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(40.6374, -111.4783);
            Assert.AreEqual(expectedUndulation, host.SentLoadModels[1].Payload.Placement.Origin.EllipsoidHeightMeters, 1e-3);

            // Once the deferred SurveyedAsl snapshot completes, the refreshed setCamera is dispatched.
            var upgradedFrame = coordinator.LocateDrawer.BuildCurrentPlacement().ResolvedFrame!;
            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, upgradedFrame.VerticalDatumMode);
            CameraSnapshotOutcome refreshedSnapshot = adapter.ReadViewCameraSnapshot("view-dv", upgradedFrame);
            dispatcher.PendingSnapshotTcs!.SetResult(refreshedSnapshot);
            await Task.Delay(30);

            Assert.AreEqual(2, host.SentCameras.Count, "Refreshed SurveyedAsl setCamera must be sent once snapshot completes.");
        }

        [Test]
        public async Task OnLocatePlacementUpdated_PreInitLateUpgradeWithNullPendingCamera_RefreshesForStaleLastSentAndPendingLoadModel()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var view = new TilesViewerViewOption("view-dv", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            TilesViewerDocumentContext BuildSurveyedCtx(string title) => new TilesViewerDocumentContext
            {
                DocumentTitle = title,
                ActiveViewUniqueId = "view-dv",
                EligibleViews = new[] { view },
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 40.6374,
                    NativeLongitudeDegrees = -111.4783,
                    ActiveLocationElevationFeet = 7218.0
                }
            };

            // Case A: !_isInitialized && _pendingSetCamera == null && stale _lastSentSetCameraDatumMode != nextDatumMode
            var elevationTcsA = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var restA = new FakeGoogleMapsRestClient { ElevationAsyncHandler = (_, __, ___, ____) => elevationTcsA.Task };
            using (var qgA = new GoogleMapsQuotaGuard(restA, configProvider))
            {
                var adapterA = new FakeTilesViewerAdapter { ContextToReturn = BuildSurveyedCtx("DeerValleyCaseA.rvt") };
                var hostA = new Fake3DTilesViewerHost();
                var dispatcherA = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapterA);

                using var coordinatorA = new TilesViewerCoordinator(dispatcherA, hostA, configProvider, quotaGuard: qgA);
                coordinatorA.InitializeSession();
                await Task.Delay(2300);

                hostA.RaiseReady();
                hostA.RaiseInitialized();
                Assert.AreEqual(1, adapterA.ReadCameraSnapshotCalls.Count);
                Assert.AreEqual(VerticalDatumMode.LocalReference, adapterA.ReadCameraSnapshotCalls[0].Frame.VerticalDatumMode);

                // ProcessFailed clears _isInitialized & HasLoadedModel with _pendingSetCamera == null,
                // while _lastSentSetCameraDatumMode remains LocalReference.
                hostA.RaiseProcessFailed("RenderProcessExited");

                elevationTcsA.SetResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));
                await coordinatorA.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));

                Assert.AreEqual(VerticalDatumMode.SurveyedAsl, coordinatorA.LocateDrawer.VerticalDatumMode);
                Assert.AreEqual(2, adapterA.ReadCameraSnapshotCalls.Count, "Pre-init late flip must refresh stale _lastSentSetCameraDatumMode.");
                Assert.AreEqual(VerticalDatumMode.SurveyedAsl, adapterA.ReadCameraSnapshotCalls[1].Frame.VerticalDatumMode);

                hostA.RaiseReady();
                hostA.RaiseInitialized();
                Assert.AreEqual(2, hostA.SentCameras.Count);
            }

            // Case B: !_isInitialized && _pendingSetCamera == null && _pendingLoadModel != null && !IsExporting
            var elevationTcsB = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var restB = new FakeGoogleMapsRestClient { ElevationAsyncHandler = (_, __, ___, ____) => elevationTcsB.Task };
            using (var qgB = new GoogleMapsQuotaGuard(restB, configProvider))
            {
                var adapterB = new FakeTilesViewerAdapter { ContextToReturn = BuildSurveyedCtx("DeerValleyCaseB.rvt") };
                adapterB.CameraSnapshotFactory = (_, __) => new CameraSnapshotOutcome
                {
                    // Bundled snapshot fails while GLB export succeeds, leaving _pendingLoadModel != null and _pendingSetCamera == null.
                    Succeeded = false,
                    ErrorMessage = "Transient camera read failure."
                };

                var hostB = new Fake3DTilesViewerHost();
                var dispatcherB = new SynchronousRevitDispatcher<Synthetic.Features.TilesViewer.Adapters.IRevitTilesViewerAdapter>(adapterB);

                using var coordinatorB = new TilesViewerCoordinator(dispatcherB, hostB, configProvider, quotaGuard: qgB);
                coordinatorB.InitializeSession();
                await Task.Delay(2300);

                Assert.AreEqual(1, adapterB.ReadCameraSnapshotCalls.Count);
                Assert.AreEqual(VerticalDatumMode.LocalReference, adapterB.ReadCameraSnapshotCalls[0].Frame.VerticalDatumMode);
                Assert.IsFalse(coordinatorB.IsExporting);

                adapterB.CameraSnapshotFactory = null;
                elevationTcsB.SetResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));
                await coordinatorB.LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));

                Assert.AreEqual(VerticalDatumMode.SurveyedAsl, coordinatorB.LocateDrawer.VerticalDatumMode);
                Assert.AreEqual(2, adapterB.ReadCameraSnapshotCalls.Count, "Pre-init late flip with pending loadModel and null pending camera must refresh.");
                Assert.AreEqual(VerticalDatumMode.SurveyedAsl, adapterB.ReadCameraSnapshotCalls[1].Frame.VerticalDatumMode);

                hostB.RaiseReady();
                hostB.RaiseInitialized();
                Assert.AreEqual(1, hostB.SentLoadModels.Count);
                Assert.AreEqual(1, hostB.SentCameras.Count);
            }
        }

        private sealed class RecordingPromptService : IUserPromptService
        {
            private readonly Func<bool> _onConfirm;
            private readonly Func<UnsavedChangesChoice>? _onSaveDiscardCancel;
            public string LastMessage { get; private set; } = string.Empty;
            public string LastTitle { get; private set; } = string.Empty;

            public RecordingPromptService(
                Func<bool> onConfirm,
                Func<UnsavedChangesChoice>? onSaveDiscardCancel = null)
            {
                _onConfirm = onConfirm;
                _onSaveDiscardCancel = onSaveDiscardCancel;
            }

            public void ShowMessage(string message, string title) { }

            public bool ConfirmAction(string message, string title)
            {
                LastMessage = message;
                LastTitle = title;
                return _onConfirm();
            }

            public UnsavedChangesChoice PromptSaveDiscardCancel(string message, string title)
            {
                LastMessage = message;
                LastTitle = title;
                return _onSaveDiscardCancel != null ? _onSaveDiscardCancel() : UnsavedChangesChoice.Discard;
            }
        }
    }
}
