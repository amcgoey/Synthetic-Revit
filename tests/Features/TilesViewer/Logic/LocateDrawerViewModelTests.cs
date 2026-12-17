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
        public void ToggleMoveModelCommand_TogglesInteractionModeAndSyncsFromHostEscapeWithoutEcho()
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

            Assert.IsFalse(coordinator.LocateDrawer.IsMoveModelActive);
            Assert.AreEqual("Move Model on Map", coordinator.LocateDrawer.MoveModelButtonText);
            Assert.IsTrue(coordinator.LocateDrawer.ToggleMoveModelCommand.CanExecute(null));

            // Toggle on -> sends setInteractionMode("moveModel")
            coordinator.LocateDrawer.ToggleMoveModelCommand.Execute(null);
            Assert.IsTrue(coordinator.LocateDrawer.IsMoveModelActive);
            Assert.AreEqual("Done Moving Model", coordinator.LocateDrawer.MoveModelButtonText);
            Assert.AreEqual(1, host.SentInteractionModes.Count);
            Assert.AreEqual("moveModel", host.SentInteractionModes[0].Mode);

            // Viewer exits via Escape -> updates drawer state without echoing setInteractionMode back
            host.RaiseInteractionModeChanged("navigate");
            Assert.IsFalse(coordinator.LocateDrawer.IsMoveModelActive);
            Assert.AreEqual("Move Model on Map", coordinator.LocateDrawer.MoveModelButtonText);
            Assert.AreEqual(1, host.SentInteractionModes.Count);

            // Toggle on then off via button -> sends moveModel then navigate
            coordinator.LocateDrawer.ToggleMoveModelCommand.Execute(null);
            coordinator.LocateDrawer.ToggleMoveModelCommand.Execute(null);
            Assert.IsFalse(coordinator.LocateDrawer.IsMoveModelActive);
            Assert.AreEqual(3, host.SentInteractionModes.Count);
            Assert.AreEqual("navigate", host.SentInteractionModes[2].Mode);
        }

        [Test]
        public void ModelMoved_AppliesCumulativeOffsetsAgainstDragStartSnapshot_SetsManualProvenance_AndPreservesElevation()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 15.0,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                GroundElevationAslMeters = 14.5,
                VerticalNudgeMeters = 0.75,
                Provenance = "NativeSiteLocation"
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

            // First drag: intermediate (100m E, 0m N), then cumulative (150m E, 50m N), then final (150m E, 50m N)
            host.RaiseModelMoved(100.0, 0.0, final: false);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(1, adapter.ExportedViewIds.Count, "Interactive drag must not re-export .glb.");
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);

            host.RaiseModelMoved(150.0, 50.0, final: false);
            host.RaiseModelMoved(150.0, 50.0, final: true);
            Assert.AreEqual(3, host.SentUpdatePlacements.Count);

            // Save and verify coordinates are 150m East, 50m North of savedAnchor (NOT 100+150=250m)
            coordinator.LocateDrawer.SaveLocationCommand.Execute(null);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            GeolocationAnchor saved1 = adapter.SavedAnchors[0];

            var baselineFrame = new GeolocationFrame(savedAnchor);
            Wgs84Coordinate expected1 = baselineFrame.EnuToWgs84(new EnuPointMeters(150.0, 50.0, 0.0));

            Assert.AreEqual(expected1.LatitudeDegrees, saved1.LatitudeDegrees, 1e-7);
            Assert.AreEqual(expected1.LongitudeDegrees, saved1.LongitudeDegrees, 1e-7);
            Assert.AreEqual("Manual", saved1.Provenance);
            Assert.AreEqual(14.5, saved1.GroundElevationAslMeters, 1e-9);
            Assert.AreEqual(0.75, saved1.VerticalNudgeMeters, 1e-9);

            // Second independent drag: 30m South from new saved position
            host.RaiseModelMoved(0.0, -30.0, final: true);
            coordinator.LocateDrawer.SaveLocationCommand.Execute(null);
            GeolocationAnchor saved2 = adapter.SavedAnchors[1];
            Wgs84Coordinate expected2 = new GeolocationFrame(saved1).EnuToWgs84(new EnuPointMeters(0.0, -30.0, 0.0));

            Assert.AreEqual(expected2.LatitudeDegrees, saved2.LatitudeDegrees, 1e-7);
            Assert.AreEqual(expected2.LongitudeDegrees, saved2.LongitudeDegrees, 1e-7);
            Assert.AreEqual("Manual", saved2.Provenance);
        }

        [Test]
        public void ModelMoved_EscapeZeroFinalAndProcessFailed_RestorePreDragSnapshotAndResetMode()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 10.0,
                Provenance = "NativeSiteLocation"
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

            // Drag while clean, then cancel via (0, 0, final: true) -> restores clean state
            host.RaiseModelMoved(40.0, 20.0, final: false);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            host.RaiseModelMoved(0.0, 0.0, final: true);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual("42.360100°, -71.058900°", coordinator.LocateDrawer.CoordinatesSummary);

            // Dirty True North edit before drag -> Escape mid-drag preserves True North and IsDirty
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 45.0;
            coordinator.LocateDrawer.ToggleMoveModelCommand.Execute(null);
            host.RaiseModelMoved(25.0, -10.0, final: false);
            host.RaiseModelMoved(0.0, 0.0, final: true);
            host.RaiseInteractionModeChanged("navigate");

            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(45.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.AreEqual("42.360100°, -71.058900°", coordinator.LocateDrawer.CoordinatesSummary);

            // ProcessFailed resets active moveModel mode back to navigate
            coordinator.LocateDrawer.ToggleMoveModelCommand.Execute(null);
            Assert.IsTrue(coordinator.LocateDrawer.IsMoveModelActive);
            host.RaiseProcessFailed("RenderProcessExited");
            Assert.IsFalse(coordinator.LocateDrawer.IsMoveModelActive);
        }
    }
}
