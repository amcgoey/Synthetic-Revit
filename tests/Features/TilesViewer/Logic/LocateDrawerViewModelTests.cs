using System;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.ViewModels;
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
        public void AcquireFromModel_DispatchesFreshHarvestViewerContextBeforeOpeningPicker_AndAppliesSharedCandidateWithFlyTo()
        {
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var picker = new FakeSingleItemSelectionService { OptionIndexToReturn = 0 };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                selectionService: picker);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Populate fresh candidate after initial harvest so stale context would miss it.
            TilesViewerDocumentContext refreshed = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0);
            refreshed.GeolocationContext!.AcquireCandidates = new[]
            {
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.LinkedModel,
                    DocumentTitle = "Site.rvt",
                    DocumentUniqueId = "site-uid",
                    LinkInstanceName = "Site Link 1",
                    IsSharedCoordinates = true,
                    SharedSiteName = "Survey Site",
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = new GeolocationAnchor
                    {
                        SchemaVersion = 1,
                        LatitudeDegrees = 37.7749,
                        LongitudeDegrees = -122.4194,
                        AnchorSharedEastFeet = 100.0,
                        AnchorSharedNorthFeet = 200.0,
                        TrueNorthAngleDegrees = 25.0,
                        ReferenceLevelInternalZFeet = 10.0,
                        GroundElevationAslMeters = 15.0
                    },
                    LinkInstanceTransform = new GeolocationTransform3D(
                        new GeolocationVector3D(0.0, 0.0, 5.0),
                        GeolocationVector3D.UnitX,
                        GeolocationVector3D.UnitY,
                        GeolocationVector3D.UnitZ)
                }
            };
            adapter.ContextToReturn = refreshed;
            int harvestsBeforeAcquire = adapter.HarvestCallCount;

            coordinator.LocateDrawer.AcquireFromModelCommand.Execute(null);

            Assert.AreEqual(harvestsBeforeAcquire + 1, adapter.HarvestCallCount);
            Assert.AreEqual(1, picker.CallCount);
            Assert.AreEqual(1, picker.LastOptions.Count);
            StringAssert.Contains("Site.rvt", picker.LastOptions[0].Label);
            Assert.IsFalse(string.IsNullOrWhiteSpace(picker.LastOptions[0].Description));
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.NeedsRefinement);
            Assert.AreEqual(25.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.AreEqual("37.774900°, -122.419400°", coordinator.LocateDrawer.CoordinatesSummary);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.AreEqual(true, host.SentUpdatePlacements[0].FlyTo);
            Assert.AreEqual(37.7749, host.SentUpdatePlacements[0].Placement.Origin.LatDeg, 1e-6);
            Assert.AreEqual(-122.4194, host.SentUpdatePlacements[0].Placement.Origin.LonDeg, 1e-6);
        }

        [Test]
        public void AcquireFromModel_UnsharedLink_ProjectsCoordinatesSetsNeedsRefinementTrueAndPushesFlyToPlacement()
        {
            var hostContext = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0);
            hostContext.GeolocationContext!.NativeTrueNorthDegrees = 0.0;
            hostContext.GeolocationContext.SharedToInternalTransform = GeolocationTransform3D.Identity;
            // Link rotated +90 deg CCW around Z (BasisX = UnitY, BasisY = -UnitX) and translated (100, 50, 12)
            hostContext.GeolocationContext.AcquireCandidates = new[]
            {
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.LinkedModel,
                    DocumentTitle = "UnsharedLink.rvt",
                    DocumentUniqueId = "unshared-uid",
                    IsSharedCoordinates = false,
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    NativeTrueNorthDegrees = 0.0,
                    SharedToInternalTransform = GeolocationTransform3D.Identity,
                    LinkInstanceTransform = new GeolocationTransform3D(
                        new GeolocationVector3D(100.0, 50.0, 12.0),
                        new GeolocationVector3D(0.0, 1.0, 0.0),
                        new GeolocationVector3D(-1.0, 0.0, 0.0),
                        GeolocationVector3D.UnitZ),
                    StoredAnchor = new GeolocationAnchor
                    {
                        SchemaVersion = 1,
                        LatitudeDegrees = 40.7128,
                        LongitudeDegrees = -74.0060,
                        AnchorSharedEastFeet = 10.0,
                        AnchorSharedNorthFeet = 20.0,
                        TrueNorthAngleDegrees = 10.0,
                        ReferenceLevelInternalZFeet = 5.0,
                        GroundElevationAslMeters = 8.0
                    }
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = hostContext };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var picker = new FakeSingleItemSelectionService { OptionIndexToReturn = 0 };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                selectionService: picker);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.AcquireFromModelCommand.Execute(null);

            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.NeedsRefinement);
            Assert.AreEqual(LocateStatusBadge.NeedsReview, coordinator.LocateDrawer.StatusBadgeKind);
            Assert.AreEqual("Needs Review", coordinator.LocateDrawer.StatusBadgeText);
            Assert.AreEqual("UnsharedLink.rvt", coordinator.LocateDrawer.SourceModelTitle);
            // 10 deg in link + 90 deg CCW link rotation -> 100 deg in host
            Assert.AreEqual(100.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.AreEqual(true, host.SentUpdatePlacements[0].FlyTo);
            Assert.AreEqual(40.7128, host.SentUpdatePlacements[0].Placement.Origin.LatDeg, 1e-6);
            Assert.AreEqual(-74.0060, host.SentUpdatePlacements[0].Placement.Origin.LonDeg, 1e-6);

            // Persist draft -> verifies projected AnchorSharedEast/North and NeedsRefinement parity
            coordinator.LocateDrawer.SaveLocationCommand.Execute(null);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.IsTrue(adapter.SavedAnchors[0].NeedsRefinement);
            // (10, 20) rotated +90 deg CCW = (-20, 10) + (100, 50) = (80, 60)
            Assert.AreEqual(80.0, adapter.SavedAnchors[0].AnchorSharedEastFeet, 1e-6);
            Assert.AreEqual(60.0, adapter.SavedAnchors[0].AnchorSharedNorthFeet, 1e-6);
            Assert.AreEqual(17.0, adapter.SavedAnchors[0].ReferenceLevelInternalZFeet, 1e-6);
            Assert.AreEqual("Needs Review", coordinator.LocateDrawer.StatusBadgeText);
        }

        [Test]
        public void AcquireFromModel_WhenPickerCancelled_PerformsCleanNoOp()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                TrueNorthAngleDegrees = 12.0
            };
            TilesViewerDocumentContext ctx = BuildContext(GeolocationStorageState.Valid, savedAnchor);
            ctx.GeolocationContext!.AcquireCandidates = new[]
            {
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.LinkedModel,
                    DocumentTitle = "Site.rvt",
                    IsSharedCoordinates = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = new GeolocationAnchor { SchemaVersion = 1, LatitudeDegrees = 37.7749, LongitudeDegrees = -122.4194 }
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var picker = new FakeSingleItemSelectionService { OptionIndexToReturn = null };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                selectionService: picker);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();
            int harvestsBefore = adapter.HarvestCallCount;

            coordinator.LocateDrawer.AcquireFromModelCommand.Execute(null);

            Assert.AreEqual(harvestsBefore + 1, adapter.HarvestCallCount);
            Assert.AreEqual(1, picker.CallCount);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.NeedsRefinement);
            Assert.AreEqual(12.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.AreEqual("42.360100°, -71.058900°", coordinator.LocateDrawer.CoordinatesSummary);
            Assert.IsEmpty(host.SentUpdatePlacements);
            Assert.IsFalse(coordinator.LocateDrawer.HasErrorBanner);
        }

        [Test]
        public void AcquireFromModel_OpenUnlinkedDocument_ConfirmsAndAppliesOrCancelsCleanly()
        {
            TilesViewerDocumentContext ctx = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0);
            ctx.GeolocationContext!.AcquireCandidates = new[]
            {
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.OpenUnlinkedDocument,
                    DocumentTitle = "OpenSite.rvt",
                    DocumentUniqueId = "open-uid",
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = new GeolocationAnchor
                    {
                        SchemaVersion = 1,
                        LatitudeDegrees = 34.0522,
                        LongitudeDegrees = -118.2437,
                        TrueNorthAngleDegrees = 33.0
                    }
                }
            };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var prompt = new FakeUserPromptService { ConfirmationResult = false };
            var picker = new FakeSingleItemSelectionService { OptionIndexToReturn = 0 };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                promptService: prompt,
                selectionService: picker);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Decline unlinked confirmation -> clean no-op
            coordinator.LocateDrawer.AcquireFromModelCommand.Execute(null);
            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            StringAssert.Contains(GeolocationAcquireEngine.UnlinkedModelConfirmationWarning, prompt.ConfirmedPrompts[0]);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.NeedsRefinement);
            Assert.IsEmpty(host.SentUpdatePlacements);

            // Accept unlinked confirmation -> applies draft with NeedsRefinement = true and flyTo = true
            prompt.ConfirmationResult = true;
            coordinator.LocateDrawer.AcquireFromModelCommand.Execute(null);
            Assert.AreEqual(2, prompt.ConfirmedPrompts.Count);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.NeedsRefinement);
            Assert.AreEqual("Needs Review", coordinator.LocateDrawer.StatusBadgeText);
            Assert.AreEqual("34.052200°, -118.243700°", coordinator.LocateDrawer.CoordinatesSummary);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.AreEqual(true, host.SentUpdatePlacements[0].FlyTo);
        }

        [Test]
        public void AcquireFromModel_EmptyCandidates_MirroredLink_AndBusyRejected_SurfaceErrorsWithoutMutatingDraft()
        {
            TilesViewerDocumentContext ctx = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0);
            var adapter = new FakeTilesViewerAdapter { ContextToReturn = ctx };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);
            var picker = new FakeSingleItemSelectionService { OptionIndexToReturn = 0 };

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                new FakeGoogleMapsConfigProvider(),
                selectionService: picker);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // 1. No selectable candidates -> error banner, picker not opened
            coordinator.LocateDrawer.AcquireFromModelCommand.Execute(null);
            Assert.AreEqual(0, picker.CallCount);
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsEmpty(host.SentUpdatePlacements);

            // 2. Mirrored link -> error banner mentioning mirror, draft untouched
            ctx.GeolocationContext!.AcquireCandidates = new[]
            {
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.LinkedModel,
                    DocumentTitle = "Mirrored.rvt",
                    HasReflection = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = new GeolocationAnchor { SchemaVersion = 1, LatitudeDegrees = 35.0, LongitudeDegrees = -80.0 }
                }
            };
            coordinator.LocateDrawer.AcquireFromModelCommand.Execute(null);
            Assert.AreEqual(1, picker.CallCount);
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains("mirror", coordinator.LocateDrawer.ErrorBannerMessage.ToLowerInvariant());
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsEmpty(host.SentUpdatePlacements);

            // 3. BusyRejected during fresh HarvestViewerContext -> error banner, picker not opened again
            dispatcher.SimulatedStatus = DispatchStatus.BusyRejected;
            coordinator.LocateDrawer.AcquireFromModelCommand.Execute(null);
            Assert.AreEqual(1, picker.CallCount);
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsEmpty(host.SentUpdatePlacements);
        }
    }
}
