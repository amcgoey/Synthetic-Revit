using System;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.GoogleMaps;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class LocateDrawerViewModelTests
    {
        private sealed class FakeGoogleMapsConfigProvider : IGoogleMapsConfigProvider
        {
            public GoogleMapsRuntimeConfig GetConfig() => new GoogleMapsRuntimeConfig(
                "AIzaFakeKey1234567890",
                GoogleMapsConfigSource.EnvironmentVariable);

            public void InvalidateCache() { }
        }

        private static TilesViewerDocumentContext BuildContext(
            GeolocationStorageState storageState,
            GeolocationAnchor? storedAnchor = null,
            double nativeLatDeg = 42.3601,
            double nativeLonDeg = -71.0589)
        {
            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            return new TilesViewerDocumentContext
            {
                DocumentTitle = "LocateTest.rvt",
                ActiveViewUniqueId = "view-1",
                EligibleViews = new[] { view },
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = storageState,
                    StoredSchemaVersion = storedAnchor?.SchemaVersion ?? (storageState == GeolocationStorageState.Valid ? 1 : 0),
                    StoredAnchor = storedAnchor,
                    NativeLatitudeDegrees = nativeLatDeg,
                    NativeLongitudeDegrees = nativeLonDeg
                }
            };
        }

        [Test]
        public void InitializeSession_Unlocated_SetsNotYetLocatedBadgeAndDisablesSync()
        {
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0, nativeLonDeg: 0)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();

            Assert.AreEqual("Not Yet Located", coordinator.LocateDrawer.StatusBadgeText);
            Assert.IsFalse(coordinator.LocateDrawer.HasSavedAnchor);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.SaveLocationCommand.CanExecute(null));
            Assert.IsFalse(coordinator.LocateDrawer.SyncToRevitCommand.CanExecute(null));
        }

        [Test]
        public void TrueNorthChange_PushesMatrixOnlyUpdatePlacementWithoutReExportingGlb()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 10.0
            };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual("Located", coordinator.LocateDrawer.StatusBadgeText);
            Assert.AreEqual(1, adapter.ExportedViewIds.Count);
            Assert.IsEmpty(host.SentUpdatePlacements);

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 45.0;

            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(1, adapter.ExportedViewIds.Count, "True North change must not re-export .glb.");
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.AreNotEqual(
                host.SentLoadModels[0].Payload.Placement.InternalToEnuYawRad,
                host.SentUpdatePlacements[0].Placement.InternalToEnuYawRad);
        }

        [Test]
        public void SaveAndResetAndClear_ManageDraftAndPersistenceCleanly()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 15.0
            };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Edit True North then Reset -> reverts to 15.0 and clears IsDirty
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 90.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            coordinator.LocateDrawer.ResetLocationCommand.Execute(null);

            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(15.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.AreEqual(2, host.SentUpdatePlacements.Count);

            // Edit True North then Save -> persists via adapter and clears IsDirty
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 120.0;
            Assert.IsTrue(coordinator.LocateDrawer.SaveLocationCommand.CanExecute(null));
            coordinator.LocateDrawer.SaveLocationCommand.Execute(null);

            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.AreEqual(120.0, adapter.SavedAnchors[0].TrueNorthAngleDegrees, 1e-6);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.HasSavedAnchor);
            Assert.AreEqual("Located", coordinator.LocateDrawer.StatusBadgeText);

            // Clear Saved Location -> deletes via adapter and transitions to Not Yet Located
            Assert.IsTrue(coordinator.LocateDrawer.ClearSavedLocationCommand.CanExecute(null));
            coordinator.LocateDrawer.ClearSavedLocationCommand.Execute(null);

            Assert.AreEqual(1, adapter.DeleteAnchorCallCount);
            Assert.IsFalse(coordinator.LocateDrawer.HasSavedAnchor);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual("Not Yet Located", coordinator.LocateDrawer.StatusBadgeText);
        }

        [Test]
        public void DirtyDraft_PreservedAcrossViewRefreshAndProcessFailedReplay()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 0.0
            };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.TrueNorthAngleDegrees = 75.0;
            double expectedYaw = host.SentUpdatePlacements[0].Placement.InternalToEnuYawRad;

            // Refresh view while dirty -> must preserve 75.0 draft and use it in LoadModel
            coordinator.RefreshCommand.Execute(null);
            Assert.AreEqual(75.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(2, host.SentLoadModels.Count);
            Assert.AreEqual(expectedYaw, host.SentLoadModels[1].Payload.Placement.InternalToEnuYawRad, 1e-9);

            // ProcessFailed replay -> replays active draft placement
            host.RaiseProcessFailed("RenderProcessExited");
            host.RaiseReady();
            host.RaiseInitialized();
            Assert.AreEqual(3, host.SentLoadModels.Count);
            Assert.AreEqual(expectedYaw, host.SentLoadModels[2].Payload.Placement.InternalToEnuYawRad, 1e-9);
        }

        [Test]
        public void CorruptAnchor_LoadsBostonFallback_DisablesEditsAndAllowsClearThenFreshSave()
        {
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.CorruptAnchor, nativeLatDeg: 37.7749, nativeLonDeg: -122.4194)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var prompt = new FakeUserPromptService { ConfirmationResult = false };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: prompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            Assert.IsTrue(vm.IsCorruptAnchor);
            Assert.IsFalse(vm.IsNewerSchemaVersion);
            Assert.IsTrue(vm.HasSchemaWarningBanner);
            StringAssert.Contains("corrupt", vm.SchemaWarningBannerMessage.ToLowerInvariant());
            Assert.IsFalse(vm.CanEditLocation);
            Assert.IsFalse(vm.CanAcquireLocation);
            Assert.IsFalse(vm.SaveLocationCommand.CanExecute(null));
            Assert.IsFalse(vm.SyncToRevitCommand.CanExecute(null));
            Assert.IsFalse(vm.KeepSyntheticCommand.CanExecute(null));
            Assert.IsFalse(vm.AdoptRevitChangesCommand.CanExecute(null));
            Assert.IsTrue(vm.ClearSavedLocationCommand.CanExecute(null));

            // Cancelling confirmation leaves corrupt state intact
            vm.ClearSavedLocationCommand.Execute(null);
            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            Assert.AreEqual(0, adapter.DeleteAnchorCallCount);
            Assert.IsTrue(vm.IsCorruptAnchor);

            // Confirming clear removes corrupt anchor and enables fresh locate/save
            prompt.ConfirmationResult = true;
            vm.ClearSavedLocationCommand.Execute(null);
            Assert.AreEqual(1, adapter.DeleteAnchorCallCount);
            Assert.IsFalse(vm.IsCorruptAnchor);
            Assert.IsFalse(vm.HasSchemaWarningBanner);
            Assert.IsFalse(coordinator.HasDiagnostic);
            Assert.IsTrue(vm.CanEditLocation);
            Assert.IsTrue(vm.CanAcquireLocation);

            vm.TrueNorthAngleDegrees = 33.0;
            Assert.IsTrue(vm.IsDirty);
            Assert.IsTrue(vm.SaveLocationCommand.CanExecute(null));
            vm.SaveLocationCommand.Execute(null);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.AreEqual(33.0, adapter.SavedAnchors[0].TrueNorthAngleDegrees, 1e-6);
            Assert.IsTrue(vm.HasSavedAnchor);
        }

        [Test]
        public void NewerSchemaVersion_LoadsReadOnlyBostonFallback_RequiresDataLossConfirmationToClear()
        {
            TilesViewerDocumentContext ctx = BuildContext(GeolocationStorageState.NewerSchemaVersion, nativeLatDeg: 37.7749, nativeLonDeg: -122.4194);
            ctx.GeolocationContext!.StoredSchemaVersion = 3;

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var prompt = new FakeUserPromptService { ConfirmationResult = false };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: prompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            Assert.IsTrue(vm.IsNewerSchemaVersion);
            Assert.IsFalse(vm.IsCorruptAnchor);
            Assert.AreEqual(3, vm.StoredSchemaVersion);
            Assert.IsTrue(vm.HasSchemaWarningBanner);
            StringAssert.Contains("v3", vm.SchemaWarningBannerMessage);
            Assert.IsFalse(vm.CanEditLocation);
            Assert.IsFalse(vm.CanAcquireLocation);
            Assert.IsFalse(vm.SaveLocationCommand.CanExecute(null));
            Assert.IsFalse(vm.SyncToRevitCommand.CanExecute(null));
            Assert.IsFalse(vm.KeepSyntheticCommand.CanExecute(null));
            Assert.IsFalse(vm.AdoptRevitChangesCommand.CanExecute(null));
            Assert.IsTrue(vm.ClearSavedLocationCommand.CanExecute(null));

            // Declining data-loss confirmation leaves newer-schema anchor untouched
            vm.ClearSavedLocationCommand.Execute(null);
            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            StringAssert.Contains("Schema v3", prompt.ConfirmedPrompts[0]);
            StringAssert.Contains("permanently delete", prompt.ConfirmedPrompts[0].ToLowerInvariant());
            Assert.AreEqual(0, adapter.DeleteAnchorCallCount);
            Assert.IsTrue(vm.IsNewerSchemaVersion);

            // Confirming clears the newer-schema anchor
            prompt.ConfirmationResult = true;
            vm.ClearSavedLocationCommand.Execute(null);
            Assert.AreEqual(1, adapter.DeleteAnchorCallCount);
            Assert.IsFalse(vm.IsNewerSchemaVersion);
            Assert.IsFalse(vm.HasSchemaWarningBanner);
            Assert.IsTrue(vm.CanEditLocation);
        }

        private static TilesViewerDocumentContext BuildDriftedContext()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                TrueNorthAngleDegrees = 10.0,
                AnchorSharedEastFeet = 100.0,
                AnchorSharedNorthFeet = 200.0,
                LotBoundaries = new[]
                {
                    new LotBoundaryPolygon
                    {
                        Id = "lot-1",
                        Name = "Parcel A",
                        Vertices = new[]
                        {
                            new LotBoundaryVertex(0, 0),
                            new LotBoundaryVertex(50, 0),
                            new LotBoundaryVertex(50, 50)
                        }
                    }
                },
                NativeBaseline = new NativeRevitBaseline
                {
                    LatitudeDegrees = 37.7749,
                    LongitudeDegrees = -122.4194,
                    TrueNorthAngleDegrees = 10.0,
                    SurveyPointSharedEastFeet = 100.0,
                    SurveyPointSharedNorthFeet = 200.0,
                    SurveyPointSharedElevationFeet = 0.0,
                    InternalOriginSharedEastFeet = 0.0,
                    InternalOriginSharedNorthFeet = 0.0,
                    InternalOriginSharedElevationFeet = 0.0,
                    ActiveSiteName = "Internal",
                    GeoCoordinateSystemId = "EPSG:2227"
                }
            };

            var view = new TilesViewerViewOption("view-1", "Perspective 1", isDefault3D: false, isPerspective: true, isActive: true);
            return new TilesViewerDocumentContext
            {
                DocumentTitle = "DriftedProject.rvt",
                ActiveViewUniqueId = "view-1",
                EligibleViews = new[] { view },
                GeolocationContext = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = savedAnchor,
                    NativeLatitudeDegrees = 37.8000,
                    NativeLongitudeDegrees = -122.4500,
                    NativeTrueNorthDegrees = 22.5,
                    SurveyPointSharedEastFeet = 125.0,
                    SurveyPointSharedNorthFeet = 250.0,
                    SurveyPointSharedElevationFeet = 0.0,
                    ActiveLocationEastWestFeet = 15.0,
                    ActiveLocationNorthSouthFeet = 25.0,
                    ActiveLocationElevationFeet = 0.0,
                    ActiveSiteName = "Site B",
                    GeoCoordinateSystemId = "EPSG:2227",
                    SiblingSiteCount = 2
                }
            };
        }

        [Test]
        public void NativeDrift_DetectedOnContextHarvest_ShowsDriftBannerAndDisablesKeepSyntheticWhenDirty()
        {
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildDriftedContext() };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            Assert.IsTrue(vm.NativeDrifted);
            Assert.IsNotEmpty(vm.DriftBannerMessage);
            Assert.AreEqual("Revit Location Changed", vm.StatusBadgeText);
            Assert.IsTrue(vm.KeepSyntheticCommand.CanExecute(null));
            Assert.IsTrue(vm.AdoptRevitChangesCommand.CanExecute(null));

            // Dirty draft disables Keep Synthetic while leaving Adopt Revit Changes enabled
            vm.TrueNorthAngleDegrees = 55.0;
            Assert.IsTrue(vm.IsDirty);
            Assert.IsFalse(vm.KeepSyntheticCommand.CanExecute(null));
            Assert.IsTrue(vm.AdoptRevitChangesCommand.CanExecute(null));

            // Re-harvesting non-drifted context clears drift banner
            TilesViewerDocumentContext cleanCtx = BuildContext(
                GeolocationStorageState.Valid,
                new GeolocationAnchor
                {
                    SchemaVersion = 1,
                    LatitudeDegrees = 37.8000,
                    LongitudeDegrees = -122.4500,
                    TrueNorthAngleDegrees = 22.5,
                    NativeBaseline = new NativeRevitBaseline
                    {
                        LatitudeDegrees = 37.8000,
                        LongitudeDegrees = -122.4500,
                        TrueNorthAngleDegrees = 22.5
                    }
                },
                nativeLatDeg: 37.8000,
                nativeLonDeg: -122.4500);
            cleanCtx.GeolocationContext!.NativeTrueNorthDegrees = 22.5;
            adapter.ContextToReturn = cleanCtx;
            coordinator.RefreshCommand.Execute(null);

            Assert.IsFalse(vm.NativeDrifted);
            Assert.AreEqual(string.Empty, vm.DriftBannerMessage);
        }

        [Test]
        public void KeepSyntheticCommand_PersistsUpdatedNativeBaselineAndPreservesLotBoundaries()
        {
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildDriftedContext() };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            Assert.IsTrue(vm.NativeDrifted);

            vm.KeepSyntheticCommand.Execute(null);

            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            GeolocationAnchor saved = adapter.SavedAnchors[0];
            Assert.AreEqual(37.7749, saved.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4194, saved.LongitudeDegrees, 1e-9);
            Assert.AreEqual(10.0, saved.TrueNorthAngleDegrees, 1e-9);
            Assert.AreEqual(1, saved.LotBoundaries.Count);
            Assert.AreEqual("lot-1", saved.LotBoundaries[0].Id);
            Assert.IsNotNull(saved.NativeBaseline);
            Assert.AreEqual(37.8000, saved.NativeBaseline!.LatitudeDegrees, 1e-9);
            Assert.AreEqual(125.0, saved.NativeBaseline.SurveyPointSharedEastFeet, 1e-9);
            Assert.AreEqual(15.0, saved.NativeBaseline.InternalOriginSharedEastFeet, 1e-9);
            Assert.IsFalse(vm.NativeDrifted);
            Assert.AreEqual(string.Empty, vm.DriftBannerMessage);
            Assert.IsFalse(vm.IsDirty);
            Assert.AreEqual("Located", vm.StatusBadgeText);
        }

        [Test]
        public void AdoptRevitChangesCommand_WhenDirtyConfirmsFirst_AndPreservesLotBoundaries()
        {
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildDriftedContext() };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var prompt = new FakeUserPromptService { ConfirmationResult = false };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: prompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            vm.TrueNorthAngleDegrees = 88.0;
            Assert.IsTrue(vm.IsDirty);

            // Declining confirmation preserves dirty draft
            vm.AdoptRevitChangesCommand.Execute(null);
            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            Assert.AreEqual(88.0, vm.TrueNorthAngleDegrees, 1e-6);

            // Confirming adopts live Revit coordinates & True North while preserving LotBoundaries
            prompt.ConfirmationResult = true;
            vm.AdoptRevitChangesCommand.Execute(null);

            Assert.AreEqual(2, prompt.ConfirmedPrompts.Count);
            Assert.AreEqual(22.5, vm.TrueNorthAngleDegrees, 1e-6);
            StringAssert.Contains("37.800000", vm.CoordinatesSummary);
            StringAssert.Contains("-122.450000", vm.CoordinatesSummary);
            Assert.IsTrue(vm.IsDirty);
            Assert.IsNotEmpty(host.SentUpdatePlacements);

            vm.SaveLocationCommand.Execute(null);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.AreEqual(37.8000, adapter.SavedAnchors[0].LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4500, adapter.SavedAnchors[0].LongitudeDegrees, 1e-9);
            Assert.AreEqual(22.5, adapter.SavedAnchors[0].TrueNorthAngleDegrees, 1e-9);
            Assert.AreEqual(1, adapter.SavedAnchors[0].LotBoundaries.Count);
            Assert.AreEqual("lot-1", adapter.SavedAnchors[0].LotBoundaries[0].Id);
        }

        [Test]
        public void SyncToRevitCommand_EnabledOnlyWhenSavedAndClean_AndUpdatesTooltip()
        {
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0, nativeLonDeg: 0)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            Assert.IsFalse(vm.HasSavedAnchor);
            Assert.IsFalse(vm.SyncToRevitCommand.CanExecute(null));
            Assert.AreEqual("Save location first before syncing to Revit Site", vm.SyncToRevitToolTip);

            vm.TrueNorthAngleDegrees = 18.0;
            Assert.IsTrue(vm.IsDirty);
            Assert.IsFalse(vm.SyncToRevitCommand.CanExecute(null));

            vm.SaveLocationCommand.Execute(null);
            Assert.IsTrue(vm.HasSavedAnchor);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.SyncToRevitCommand.CanExecute(null));
            Assert.AreNotEqual("Save location first before syncing to Revit Site", vm.SyncToRevitToolTip);

            vm.TrueNorthAngleDegrees = 25.0;
            Assert.IsTrue(vm.IsDirty);
            Assert.IsFalse(vm.SyncToRevitCommand.CanExecute(null));
            Assert.AreEqual("Save location first before syncing to Revit Site", vm.SyncToRevitToolTip);

            vm.ResetLocationCommand.Execute(null);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.SyncToRevitCommand.CanExecute(null));
        }

        [Test]
        public void SyncToRevitCommand_EvaluatesPreflightAndConfirmsBeforeDispatching_AndClearsDriftOnSuccess()
        {
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildDriftedContext() };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var prompt = new FakeUserPromptService { ConfirmationResult = false };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: prompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            Assert.IsTrue(vm.NativeDrifted);
            Assert.IsTrue(vm.SyncToRevitCommand.CanExecute(null));

            // Cancel confirmation -> does not dispatch SyncGeolocationToRevit
            vm.SyncToRevitCommand.Execute(null);
            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            StringAssert.Contains("Sibling Shared Sites: 2", prompt.ConfirmedPrompts[0]);
            StringAssert.Contains("EPSG:2227", prompt.ConfirmedPrompts[0]);
            Assert.AreEqual(0, adapter.SyncCallCount);
            Assert.IsTrue(vm.NativeDrifted);

            // Confirm -> dispatches SyncGeolocationToRevit and clears drift
            prompt.ConfirmationResult = true;
            vm.SyncToRevitCommand.Execute(null);
            Assert.AreEqual(1, adapter.SyncCallCount);
            Assert.AreEqual(1, adapter.SyncedAnchors.Count);
            Assert.AreEqual(37.7749, adapter.SyncedAnchors[0].LatitudeDegrees, 1e-9);
            Assert.IsFalse(vm.NativeDrifted);
            Assert.AreEqual(string.Empty, vm.DriftBannerMessage);
            Assert.AreEqual("Located", vm.StatusBadgeText);
            Assert.IsFalse(vm.IsDirty);
        }

        [Test]
        public void SyncToRevitCommand_WhenPreflightBlockedOrAdapterFails_SurfacesErrorAndPreservesDrift()
        {
            TilesViewerDocumentContext ctx = BuildDriftedContext();
            ctx.GeolocationContext!.IsReadOnly = true;

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var prompt = new FakeUserPromptService { ConfirmationResult = true };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: prompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            vm.SyncToRevitCommand.Execute(null);
            Assert.AreEqual(0, adapter.SyncCallCount);
            Assert.AreEqual(0, prompt.ConfirmedPrompts.Count);
            Assert.IsTrue(vm.HasErrorBanner);
            StringAssert.Contains("read-only", vm.ErrorBannerMessage.ToLowerInvariant());

            // Writable doc but adapter fails
            ctx.GeolocationContext.IsReadOnly = false;
            adapter.SyncOutcomeOverride = new GeolocationSyncOutcome
            {
                Succeeded = false,
                ErrorMessage = "Worksharing conflict."
            };
            coordinator.RefreshCommand.Execute(null);

            vm.SyncToRevitCommand.Execute(null);
            Assert.AreEqual(1, adapter.SyncCallCount);
            Assert.IsTrue(vm.NativeDrifted);
            Assert.IsTrue(vm.HasErrorBanner);
            StringAssert.Contains("Worksharing conflict.", vm.ErrorBannerMessage);
        }

        [Test]
        public void BusyRejected_OnKeepSyntheticSyncAndClear_SurfacesNonModalNoticeAndPreservesState()
        {
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = BuildDriftedContext() };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var prompt = new FakeUserPromptService { ConfirmationResult = true };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: prompt);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            LocateDrawerViewModel vm = coordinator.LocateDrawer;
            dispatcher.SimulatedStatus = Synthetic.Platform.UI.DispatchStatus.BusyRejected;

            vm.KeepSyntheticCommand.Execute(null);
            Assert.IsTrue(vm.HasErrorBanner);
            StringAssert.Contains("busy", vm.ErrorBannerMessage.ToLowerInvariant());
            Assert.IsTrue(vm.NativeDrifted);

            vm.SyncToRevitCommand.Execute(null);
            Assert.IsTrue(vm.HasErrorBanner);
            StringAssert.Contains("busy", vm.ErrorBannerMessage.ToLowerInvariant());
            Assert.IsTrue(vm.NativeDrifted);

            vm.ClearSavedLocationCommand.Execute(null);
            Assert.IsTrue(vm.HasErrorBanner);
            StringAssert.Contains("busy", vm.ErrorBannerMessage.ToLowerInvariant());
            Assert.IsTrue(vm.HasSavedAnchor);
        }
    }
}
