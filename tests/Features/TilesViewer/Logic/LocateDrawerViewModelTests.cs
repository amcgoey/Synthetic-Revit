using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Contracts;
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
            public GoogleMapsRuntimeConfig Config { get; set; } = new GoogleMapsRuntimeConfig(
                "AIzaFakeKey1234567890",
                GoogleMapsConfigSource.EnvironmentVariable);

            public GoogleMapsRuntimeConfig GetConfig() => Config;

            public void InvalidateCache() { }
        }

        private sealed class FakeGoogleMapsRestClient : IGoogleMapsRestClient
        {
            public List<string> GeocodeAddresses { get; } = new List<string>();
            public List<(double Lat, double Lon)> ElevationCoords { get; } = new List<(double, double)>();
            public List<CancellationToken> ObservedTokens { get; } = new List<CancellationToken>();

            public Func<string, string, CancellationToken, Task<GoogleMapsGeocodeOutcome>> GeocodeAsyncHandler { get; set; } =
                (address, _, __) => Task.FromResult(GoogleMapsGeocodeOutcome.Success(new[]
                {
                    new GoogleMapsGeocodeCandidate(address, 37.4220, -122.0841)
                }));

            public Func<double, double, string, CancellationToken, Task<GoogleMapsElevationOutcome>> ElevationAsyncHandler { get; set; } =
                (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(12.5, 4.7));

            public Task<GoogleMapsGeocodeOutcome> GeocodeAddressAsync(
                string address,
                string apiKey,
                CancellationToken cancellationToken = default)
            {
                GeocodeAddresses.Add(address);
                ObservedTokens.Add(cancellationToken);
                return GeocodeAsyncHandler(address, apiKey, cancellationToken);
            }

            public Task<GoogleMapsElevationOutcome> GetElevationAsync(
                double latitudeDegrees,
                double longitudeDegrees,
                string apiKey,
                CancellationToken cancellationToken = default)
            {
                ElevationCoords.Add((latitudeDegrees, longitudeDegrees));
                ObservedTokens.Add(cancellationToken);
                return ElevationAsyncHandler(latitudeDegrees, longitudeDegrees, apiKey, cancellationToken);
            }
        }

        private static TilesViewerDocumentContext BuildContext(
            GeolocationStorageState storageState,
            GeolocationAnchor? storedAnchor = null,
            double nativeLatDeg = 42.3601,
            double nativeLonDeg = -71.0589,
            string? projectAddress = null)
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
                    NativeLongitudeDegrees = nativeLonDeg,
                    ProjectAddress = projectAddress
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

        [TestCase(0.0, 0.0)]
        [TestCase(42.36, -71.06)]
        public async Task InitializeSession_UnlocatedOrBostonFilteredWithProjectAddress_RunsOneShotOnlineSmartAutoSeed(
            double nativeLatDeg,
            double nativeLonDeg)
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (address, _, __) => Task.FromResult(GoogleMapsGeocodeOutcome.Success(new[]
                {
                    new GoogleMapsGeocodeCandidate("1600 Amphitheatre Pkwy, Mountain View, CA 94043, USA", 37.4220, -122.0841)
                })),
                ElevationAsyncHandler = (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(12.5, 4.7))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    GeolocationStorageState.None,
                    nativeLatDeg: nativeLatDeg,
                    nativeLonDeg: nativeLonDeg,
                    projectAddress: "1600 Amphitheatre Pkwy, Mountain View, CA")
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(
                dispatcher,
                host,
                configProvider,
                quotaGuard: quotaGuard);

            coordinator.InitializeSession();
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, restClient.GeocodeAddresses.Count, "Expected one-shot Geocoding lookup.");
            Assert.AreEqual(1, restClient.ElevationCoords.Count, "Expected one-shot Elevation lookup.");
            Assert.AreEqual(37.4220, restClient.ElevationCoords[0].Lat, 1e-6);
            Assert.AreEqual(-122.0841, restClient.ElevationCoords[0].Lon, 1e-6);

            Assert.IsFalse(coordinator.LocateDrawer.HasSavedAnchor);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.HasErrorBanner);
            Assert.IsFalse(coordinator.HasDefaultPreviewBanner);
            Assert.IsTrue(coordinator.HasUnsavedLocationBanner);
            Assert.AreEqual("Not Yet Located", coordinator.LocateDrawer.StatusBadgeText);
            StringAssert.Contains("37.422000", coordinator.LocateDrawer.CoordinatesSummary);
            StringAssert.Contains("-122.084100", coordinator.LocateDrawer.CoordinatesSummary);

            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(37.4220, host.SentLoadModels[0].Payload.Placement.Origin.LatDeg, 1e-6);
            Assert.AreEqual(-122.0841, host.SentLoadModels[0].Payload.Placement.Origin.LonDeg, 1e-6);
            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(37.4220, -122.0841);
            Assert.AreEqual(12.5 + expectedUndulation, host.SentLoadModels[0].Payload.Placement.Origin.EllipsoidHeightMeters, 1e-3);

            // Refresh must NOT re-trigger automatic online Smart Auto-Seed
            coordinator.RefreshCommand.Execute(null);
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();
            Assert.AreEqual(1, restClient.GeocodeAddresses.Count);
            Assert.AreEqual(1, restClient.ElevationCoords.Count);
        }

        [Test]
        public async Task InitializeSession_NativeSiteLocationLocalReferenceZeroElevation_QueriesElevationOnce()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(18.2, 4.7))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    GeolocationStorageState.None,
                    nativeLatDeg: 37.7749,
                    nativeLonDeg: -122.4194,
                    projectAddress: "Should Not Geocode When SiteLocation Present")
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(0, restClient.GeocodeAddresses.Count);
            Assert.AreEqual(1, restClient.ElevationCoords.Count);
            Assert.AreEqual(37.7749, restClient.ElevationCoords[0].Lat, 1e-6);
            Assert.AreEqual(-122.4194, restClient.ElevationCoords[0].Lon, 1e-6);
            Assert.AreNotEqual("Needs Review", coordinator.LocateDrawer.StatusBadgeText);

            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(37.7749, -122.4194);
            Assert.AreEqual(18.2 + expectedUndulation, host.SentLoadModels[0].Payload.Placement.Origin.EllipsoidHeightMeters, 1e-3);
        }

        [Test]
        public async Task InitializeSession_SavedAnchorAndLinkedModelSkipAutoSeed_WhileUnsavedNonZeroElevationChecksElevationOnce()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(12.5, 4.7))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);
            var host = new Fake3DTilesViewerHost();

            // 1. Saved anchor skips online auto-seed
            var savedCtx = BuildContext(
                GeolocationStorageState.Valid,
                new GeolocationAnchor { SchemaVersion = 1, LatitudeDegrees = 40.7128, LongitudeDegrees = -74.0060 },
                projectAddress: "1600 Amphitheatre Pkwy");
            using (var c1 = new TilesViewerCoordinator(
                new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(new FakeTilesViewerAdapter { ContextToReturn = savedCtx }),
                host, configProvider, quotaGuard: quotaGuard))
            {
                c1.InitializeSession();
                await c1.LocateDrawer.WaitForPendingOnlineLookupAsync();
            }

            Assert.AreEqual(0, restClient.GeocodeAddresses.Count);
            Assert.AreEqual(0, restClient.ElevationCoords.Count);

            // 2. Unsaved non-zero ActiveLocationElevationFeet (50 ft = 15.24 m) starts LocalReference offline
            //    and runs 1 Elevation API lookup to evaluate ShouldUpgradeToSurveyedAsl (|15.24 - 12.5| <= 50 m -> upgrades).
            var surveyedCtx = BuildContext(
                GeolocationStorageState.None,
                nativeLatDeg: 37.7749,
                nativeLonDeg: -122.4194,
                projectAddress: "1600 Amphitheatre Pkwy");
            surveyedCtx.GeolocationContext!.ActiveLocationElevationFeet = 50.0;
            using (var c2 = new TilesViewerCoordinator(
                new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(new FakeTilesViewerAdapter { ContextToReturn = surveyedCtx }),
                host, configProvider, quotaGuard: quotaGuard))
            {
                c2.InitializeSession();
                await c2.LocateDrawer.WaitForPendingOnlineLookupAsync();
                Assert.AreEqual(VerticalDatumMode.SurveyedAsl, c2.LocateDrawer.VerticalDatumMode);
                Assert.AreEqual(12.5, c2.LocateDrawer.GroundElevationAslMeters, 1e-6);
            }

            Assert.AreEqual(0, restClient.GeocodeAddresses.Count);
            Assert.AreEqual(1, restClient.ElevationCoords.Count);

            // 3. Linked model anchor candidate skips online auto-seed
            var linkedCtx = BuildContext(
                GeolocationStorageState.None,
                nativeLatDeg: 0.0,
                nativeLonDeg: 0.0,
                projectAddress: "1600 Amphitheatre Pkwy");
            linkedCtx.GeolocationContext!.AcquireCandidates = new[]
            {
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.LinkedModel,
                    DocumentTitle = "Site.rvt",
                    IsSharedCoordinates = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = new GeolocationAnchor { SchemaVersion = 1, LatitudeDegrees = 51.5074, LongitudeDegrees = -0.1278 }
                }
            };
            using (var c3 = new TilesViewerCoordinator(
                new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(new FakeTilesViewerAdapter { ContextToReturn = linkedCtx }),
                host, configProvider, quotaGuard: quotaGuard))
            {
                c3.InitializeSession();
                await c3.LocateDrawer.WaitForPendingOnlineLookupAsync();
            }

            Assert.AreEqual(0, restClient.GeocodeAddresses.Count);
            Assert.AreEqual(1, restClient.ElevationCoords.Count);
        }

        [TestCase(GoogleMapsApiErrorKind.RequestDenied, "HTTP 403 REQUEST_DENIED for key=AIzaFakeKey1234567890", "REQUEST_DENIED")]
        [TestCase(GoogleMapsApiErrorKind.OverQueryLimit, "OVER_QUERY_LIMIT key=AIzaFakeKey1234567890", "OVER_QUERY_LIMIT")]
        [TestCase(GoogleMapsApiErrorKind.ZeroResults, "ZERO_RESULTS", "ZERO_RESULTS")]
        [TestCase(GoogleMapsApiErrorKind.OfflineOrTimeout, "Request timed out with AIzaFakeKey1234567890", "timed out")]
        public async Task InitializeSession_WhenGeocodeFails_FallsBackToBostonWithScrubbedErrorBanner(
            GoogleMapsApiErrorKind errorKind,
            string rawErrorMessage,
            string expectedBannerToken)
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (_, __, ___) => Task.FromResult(
                    GoogleMapsGeocodeOutcome.Failure(errorKind, rawErrorMessage))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    GeolocationStorageState.None,
                    nativeLatDeg: 0.0,
                    nativeLonDeg: 0.0,
                    projectAddress: "1600 Amphitheatre Pkwy")
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains(expectedBannerToken, coordinator.LocateDrawer.ErrorBannerMessage);
            StringAssert.DoesNotContain("AIzaFakeKey1234567890", coordinator.LocateDrawer.ErrorBannerMessage);

            Assert.AreEqual(1, host.SentLoadModels.Count);
            Assert.AreEqual(42.36, host.SentLoadModels[0].Payload.Placement.Origin.LatDeg, 1e-4);
            Assert.AreEqual(-71.06, host.SentLoadModels[0].Payload.Placement.Origin.LonDeg, 1e-4);
            Assert.AreNotEqual("Needs Review", coordinator.LocateDrawer.StatusBadgeText);
        }

        [Test]
        public async Task InitializeSession_WhenQuotaExhausted_FallsBackToBostonWithQuotaBanner()
        {
            var configProvider = new FakeGoogleMapsConfigProvider
            {
                Config = new GoogleMapsRuntimeConfig(
                    "AIzaFakeKey1234567890",
                    GoogleMapsConfigSource.EnvironmentVariable,
                    new GoogleMapsGuardrails(maxGeocodingRequestsPerSession: 1, maxElevationRequestsPerSession: 1))
            };
            var restClient = new FakeGoogleMapsRestClient();
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            // Exhaust the 1-request session quota prior to opening the viewer
            GoogleMapsGeocodeOutcome warmup = await quotaGuard.GeocodeAddressAsync("Prior Session Query");
            Assert.IsTrue(warmup.IsSuccess);
            Assert.AreEqual(1, restClient.GeocodeAddresses.Count);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    GeolocationStorageState.None,
                    nativeLatDeg: 0.0,
                    nativeLonDeg: 0.0,
                    projectAddress: "1600 Amphitheatre Pkwy")
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(1, restClient.GeocodeAddresses.Count, "Exhausted quota must not dispatch another network call.");
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains("quota", coordinator.LocateDrawer.ErrorBannerMessage.ToLowerInvariant());
            Assert.AreEqual(42.36, host.SentLoadModels[0].Payload.Placement.Origin.LatDeg, 1e-4);
            Assert.AreEqual(-71.06, host.SentLoadModels[0].Payload.Placement.Origin.LonDeg, 1e-4);
        }

        [Test]
        public async Task RedetectLocationCommand_ReRunsCascadeIntoUnsavedDraft_AndSupportsReset()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (address, _, __) => Task.FromResult(GoogleMapsGeocodeOutcome.Success(new[]
                {
                    new GoogleMapsGeocodeCandidate("1600 Amphitheatre Pkwy", 37.4220, -122.0841)
                })),
                ElevationAsyncHandler = (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(15.0, 4.7))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060,
                TrueNorthAngleDegrees = 5.0
            };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    GeolocationStorageState.Valid,
                    savedAnchor,
                    nativeLatDeg: 0.0,
                    nativeLonDeg: 0.0,
                    projectAddress: "1600 Amphitheatre Pkwy")
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Saved anchor skips launch auto-seed
            Assert.AreEqual(0, restClient.GeocodeAddresses.Count);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);

            // User triggers Re-detect Location from overflow menu
            Assert.IsTrue(coordinator.LocateDrawer.RedetectLocationCommand.CanExecute(null));
            await coordinator.LocateDrawer.RedetectLocationAsync();

            Assert.AreEqual(1, restClient.GeocodeAddresses.Count);
            Assert.AreEqual(1, restClient.ElevationCoords.Count);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.SaveLocationCommand.CanExecute(null));
            Assert.IsTrue(coordinator.LocateDrawer.ResetLocationCommand.CanExecute(null));
            StringAssert.Contains("37.422000", coordinator.LocateDrawer.CoordinatesSummary);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.IsTrue(host.SentUpdatePlacements[0].FlyTo);

            // Reset reverts back to saved anchor
            coordinator.LocateDrawer.ResetLocationCommand.Execute(null);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            StringAssert.Contains("40.712800", coordinator.LocateDrawer.CoordinatesSummary);
        }

        [Test]
        public async Task SearchAddressAsync_SingleHit_AutoAppliesChainsElevationAndFliesToSite()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (query, _, __) => Task.FromResult(GoogleMapsGeocodeOutcome.Success(new[]
                {
                    new GoogleMapsGeocodeCandidate("350 Fifth Ave, New York, NY 10118", 40.74844, -73.98566)
                })),
                ElevationAsyncHandler = (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(14.2, 4.7))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.SearchQuery = "Empire State Building";
            Assert.IsTrue(coordinator.LocateDrawer.SearchAddressCommand.CanExecute(null));
            await coordinator.LocateDrawer.SearchAddressAsync();

            Assert.AreEqual(1, restClient.GeocodeAddresses.Count);
            Assert.AreEqual(1, restClient.ElevationCoords.Count);
            Assert.IsFalse(coordinator.LocateDrawer.HasSearchCandidates);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.HasErrorBanner);
            Assert.AreNotEqual("Needs Review", coordinator.LocateDrawer.StatusBadgeText);
            StringAssert.Contains("40.748440", coordinator.LocateDrawer.CoordinatesSummary);
            StringAssert.Contains("-73.985660", coordinator.LocateDrawer.CoordinatesSummary);

            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.IsTrue(host.SentUpdatePlacements[0].FlyTo);
            Assert.AreEqual(40.74844, host.SentUpdatePlacements[0].Placement.Origin.LatDeg, 1e-6);
            Assert.AreEqual(-73.98566, host.SentUpdatePlacements[0].Placement.Origin.LonDeg, 1e-6);
            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(40.74844, -73.98566);
            Assert.AreEqual(14.2 + expectedUndulation, host.SentUpdatePlacements[0].Placement.Origin.EllipsoidHeightMeters, 1e-3);
        }

        [Test]
        public async Task SearchAddressAsync_MultipleHits_PopulatesCandidatesAndAppliesSelectedCandidate()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (_, __, ___) => Task.FromResult(GoogleMapsGeocodeOutcome.Success(new[]
                {
                    new GoogleMapsGeocodeCandidate("Springfield, IL, USA", 39.7817, -89.6501),
                    new GoogleMapsGeocodeCandidate("Springfield, MA, USA", 42.1015, -72.5898)
                })),
                ElevationAsyncHandler = (lat, _, __, ___) => Task.FromResult(GoogleMapsElevationOutcome.Success(lat > 41.0 ? 21.3 : 180.0, 4.7))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.SearchQuery = "Springfield";
            await coordinator.LocateDrawer.SearchAddressAsync();

            Assert.IsTrue(coordinator.LocateDrawer.HasSearchCandidates);
            Assert.AreEqual(2, coordinator.LocateDrawer.SearchCandidates.Count);
            Assert.AreEqual(0, restClient.ElevationCoords.Count, "Elevation must wait until user picks a candidate.");
            Assert.IsEmpty(host.SentUpdatePlacements, "Model must not move until candidate is selected.");
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);

            GoogleMapsGeocodeCandidate second = coordinator.LocateDrawer.SearchCandidates[1];
            Assert.IsTrue(coordinator.LocateDrawer.SelectSearchCandidateCommand.CanExecute(second));
            await coordinator.LocateDrawer.SelectSearchCandidateAsync(second);

            Assert.IsFalse(coordinator.LocateDrawer.HasSearchCandidates);
            Assert.AreEqual(1, restClient.ElevationCoords.Count);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreNotEqual("Needs Review", coordinator.LocateDrawer.StatusBadgeText);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.IsTrue(host.SentUpdatePlacements[0].FlyTo);
            Assert.AreEqual(42.1015, host.SentUpdatePlacements[0].Placement.Origin.LatDeg, 1e-6);
            Assert.AreEqual(-72.5898, host.SentUpdatePlacements[0].Placement.Origin.LonDeg, 1e-6);
            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(42.1015, -72.5898);
            Assert.AreEqual(21.3 + expectedUndulation, host.SentUpdatePlacements[0].Placement.Origin.EllipsoidHeightMeters, 1e-3);
        }

        [TestCase(GoogleMapsApiErrorKind.RequestDenied, "403 REQUEST_DENIED key=AIzaFakeKey1234567890", "REQUEST_DENIED")]
        [TestCase(GoogleMapsApiErrorKind.OverQueryLimit, "OVER_QUERY_LIMIT key=AIzaFakeKey1234567890", "OVER_QUERY_LIMIT")]
        [TestCase(GoogleMapsApiErrorKind.ZeroResults, "ZERO_RESULTS", "ZERO_RESULTS")]
        [TestCase(GoogleMapsApiErrorKind.OfflineOrTimeout, "Offline failure key=AIzaFakeKey1234567890", "offline")]
        public async Task SearchAddressAsync_WhenApiFails_ShowsScrubbedErrorBannerAndPreservesDraft(
            GoogleMapsApiErrorKind errorKind,
            string rawErrorMessage,
            string expectedToken)
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (_, __, ___) => Task.FromResult(
                    GoogleMapsGeocodeOutcome.Failure(errorKind, rawErrorMessage))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var savedAnchor = new GeolocationAnchor { SchemaVersion = 1, LatitudeDegrees = 40.7128, LongitudeDegrees = -74.0060 };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.SearchQuery = "Invalid Address";
            await coordinator.LocateDrawer.SearchAddressAsync();

            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains(expectedToken.ToLowerInvariant(), coordinator.LocateDrawer.ErrorBannerMessage.ToLowerInvariant());
            StringAssert.DoesNotContain("AIzaFakeKey1234567890", coordinator.LocateDrawer.ErrorBannerMessage);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            StringAssert.Contains("40.712800", coordinator.LocateDrawer.CoordinatesSummary);
            Assert.IsEmpty(host.SentUpdatePlacements);
        }

        [Test]
        public async Task LaunchAutoSeed_WhenUserEditsDraftBeforeResponseArrives_IgnoresStaleResponse()
        {
            var tcs = new TaskCompletionSource<GoogleMapsGeocodeOutcome>();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (_, __, ___) => tcs.Task
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    GeolocationStorageState.None,
                    nativeLatDeg: 0.0,
                    nativeLonDeg: 0.0,
                    projectAddress: "1600 Amphitheatre Pkwy")
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();

            // User edits True North while Smart Auto-Seed Geocode is still in flight
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 135.0;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);

            // Late HTTP response arrives
            tcs.SetResult(GoogleMapsGeocodeOutcome.Success(new[]
            {
                new GoogleMapsGeocodeCandidate("1600 Amphitheatre Pkwy", 37.4220, -122.0841)
            }));
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();

            Assert.AreEqual(135.0, coordinator.LocateDrawer.TrueNorthAngleDegrees, 1e-6);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            StringAssert.Contains("42.360000", coordinator.LocateDrawer.CoordinatesSummary);
            StringAssert.Contains("-71.060000", coordinator.LocateDrawer.CoordinatesSummary);
            Assert.AreEqual(0, restClient.ElevationCoords.Count, "Stale auto-seed must not chain elevation.");
        }

        [Test]
        public async Task SearchAddressAsync_WhenSupersededByNewerSearch_CancelsPriorAndIgnoresStaleResponse()
        {
            var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var tcsFirst = new TaskCompletionSource<GoogleMapsGeocodeOutcome>();
            CancellationToken firstToken = default;

            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (address, _, ct) =>
                {
                    if (address == "Los Angeles")
                    {
                        firstToken = ct;
                        return tcsFirst.Task;
                    }

                    return Task.FromResult(GoogleMapsGeocodeOutcome.Success(new[]
                    {
                        new GoogleMapsGeocodeCandidate("Paris, France", 48.8566, 2.3522)
                    }));
                },
                ElevationAsyncHandler = (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(35.0, 4.7))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider, () => now);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.SearchQuery = "Los Angeles";
            Task firstTask = coordinator.LocateDrawer.SearchAddressAsync();
            Assert.IsFalse(firstToken.IsCancellationRequested);

            // Supersede with second search after cooldown
            now = now.AddSeconds(1);
            coordinator.LocateDrawer.SearchQuery = "Paris";
            Task secondTask = coordinator.LocateDrawer.SearchAddressAsync();

            Assert.IsTrue(firstToken.IsCancellationRequested, "Newer search must cancel prior lookup token.");

            // Even if the first HTTP response resolves with a result instead of throwing OperationCanceledException,
            // the monotonic draft-generation guard must ignore it.
            tcsFirst.SetResult(GoogleMapsGeocodeOutcome.Success(new[]
            {
                new GoogleMapsGeocodeCandidate("Los Angeles, CA", 34.0522, -118.2437)
            }));

            await Task.WhenAll(firstTask, secondTask);

            Assert.IsFalse(coordinator.LocateDrawer.IsSearching);
            Assert.IsFalse(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains("48.856600", coordinator.LocateDrawer.CoordinatesSummary);
            StringAssert.Contains("2.352200", coordinator.LocateDrawer.CoordinatesSummary);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.AreEqual(48.8566, host.SentUpdatePlacements[0].Placement.Origin.LatDeg, 1e-6);
        }

        [Test]
        public async Task SearchAddressAsync_WhenCoordinatorDisposedBeforeResponseArrives_CancelsAndDoesNotMutate()
        {
            var tcs = new TaskCompletionSource<GoogleMapsGeocodeOutcome>();
            CancellationToken capturedToken = default;

            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (_, __, ct) =>
                {
                    capturedToken = ct;
                    return tcs.Task;
                }
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.None, nativeLatDeg: 0.0, nativeLonDeg: 0.0)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.SearchQuery = "Tokyo";
            Task searchTask = coordinator.LocateDrawer.SearchAddressAsync();
            Assert.IsFalse(capturedToken.IsCancellationRequested);

            coordinator.Dispose();
            Assert.IsTrue(capturedToken.IsCancellationRequested, "Dispose must cancel session lookup CancellationToken.");

            tcs.SetResult(GoogleMapsGeocodeOutcome.Success(new[]
            {
                new GoogleMapsGeocodeCandidate("Tokyo, Japan", 35.6762, 139.6503)
            }));

            await searchTask;

            Assert.IsEmpty(host.SentUpdatePlacements);
            StringAssert.Contains("42.360000", coordinator.LocateDrawer.CoordinatesSummary);
            Assert.AreEqual(0, restClient.ElevationCoords.Count);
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

        [Test]
        public void DrawLotBoundary_ConvertsEnuToSharedFeetNormalizesCcwAppendsNamedLotsAndTogglesAndDeletesCleanly()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                AnchorSharedEastFeet = 100.0,
                AnchorSharedNorthFeet = 200.0,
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

            // Toggle draw mode on and off
            Assert.IsFalse(coordinator.LocateDrawer.IsDrawLotBoundaryActive);
            coordinator.LocateDrawer.ToggleDrawLotBoundaryCommand.Execute(null);
            Assert.IsTrue(coordinator.LocateDrawer.IsDrawLotBoundaryActive);
            Assert.AreEqual("Cancel Drawing", coordinator.LocateDrawer.DrawLotBoundaryButtonText);
            Assert.AreEqual("drawLotBoundary", host.SentInteractionModes.Last().Mode);

            // Invalid self-intersecting drawn polygon -> rejected with error banner, not appended
            host.RaiseLotBoundaryDrawn(new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 10.0, North = 10.0 },
                new EnuPoint2DPayload { East = 10.0, North = 0.0 },
                new EnuPoint2DPayload { East = 0.0, North = 10.0 }
            });
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            Assert.AreEqual(0, coordinator.LocateDrawer.LotBoundaries.Count);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);

            // Valid CW drawn polygon (0,0)->(0,30.48)->(30.48,30.48)->(30.48,0) -> normalized CCW & converted to Shared Feet
            host.RaiseLotBoundaryDrawn(new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 0.0, North = 30.48 },
                new EnuPoint2DPayload { East = 30.48, North = 30.48 },
                new EnuPoint2DPayload { East = 30.48, North = 0.0 }
            });
            host.RaiseInteractionModeChanged("navigate");

            Assert.IsFalse(coordinator.LocateDrawer.IsDrawLotBoundaryActive);
            Assert.IsFalse(coordinator.LocateDrawer.HasErrorBanner);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.HasLotBoundaries);
            Assert.AreEqual(1, coordinator.LocateDrawer.LotBoundaries.Count);
            Assert.AreEqual("Drawn Lot 1", coordinator.LocateDrawer.LotBoundaries[0].Name);
            Assert.IsTrue(coordinator.LocateDrawer.LotBoundaries[0].IsEnabled);

            SetLotBoundariesPayload pushed = host.SentLotBoundaries.Last();
            Assert.IsTrue(pushed.Enabled);
            Assert.AreEqual(1, pushed.Polygons.Count);
            Assert.AreEqual("Drawn Lot 1", pushed.Polygons[0].Name);
            // Normalized CCW: (0,0) -> (30.48,0) -> (30.48,30.48) -> (0,30.48)
            Assert.AreEqual(30.48, pushed.Polygons[0].VerticesEnu[1].East, 1e-4);
            Assert.AreEqual(0.0, pushed.Polygons[0].VerticesEnu[1].North, 1e-4);

            // Draw a second polygon -> named Drawn Lot 2
            host.RaiseLotBoundaryDrawn(new[]
            {
                new EnuPoint2DPayload { East = 40.0, North = 0.0 },
                new EnuPoint2DPayload { East = 60.0, North = 0.0 },
                new EnuPoint2DPayload { East = 60.0, North = 20.0 }
            });
            Assert.AreEqual(2, coordinator.LocateDrawer.LotBoundaries.Count);
            Assert.AreEqual("Drawn Lot 2", coordinator.LocateDrawer.LotBoundaries[1].Name);

            // Toggle polygon 1 disabled -> pushes setLotBoundaries with poly[0].Enabled = false
            coordinator.LocateDrawer.LotBoundaries[0].IsEnabled = false;
            Assert.IsFalse(host.SentLotBoundaries.Last().Polygons[0].Enabled);
            Assert.IsTrue(host.SentLotBoundaries.Last().Polygons[1].Enabled);

            // Toggle master LotBoundariesEnabled = false -> pushes enabled = false
            coordinator.LocateDrawer.LotBoundariesEnabled = false;
            Assert.IsFalse(host.SentLotBoundaries.Last().Enabled);

            // True North rotation bundles current lotBoundaries atomically onto updatePlacement
            coordinator.LocateDrawer.TrueNorthAngleDegrees = 35.0;
            UpdatePlacementPayload bundled = host.SentUpdatePlacements.Last();
            Assert.IsNotNull(bundled.LotBoundaries);
            Assert.IsFalse(bundled.LotBoundaries!.Enabled);
            Assert.AreEqual(2, bundled.LotBoundaries.Polygons.Count);

            // Delete polygon 0 -> removes from list and pushes updated setLotBoundaries
            coordinator.LocateDrawer.DeleteLotBoundaryCommand.Execute(coordinator.LocateDrawer.LotBoundaries[0]);
            Assert.AreEqual(1, coordinator.LocateDrawer.LotBoundaries.Count);
            Assert.AreEqual("Drawn Lot 2", coordinator.LocateDrawer.LotBoundaries[0].Name);

            // Save persists Shared Feet (100 + 40/0.3048, 200) and LotBoundariesEnabled = false
            coordinator.LocateDrawer.SaveLocationCommand.Execute(null);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            GeolocationAnchor persisted = adapter.SavedAnchors[0];
            Assert.IsFalse(persisted.LotBoundariesEnabled);
            Assert.AreEqual(1, persisted.LotBoundaries.Count);
            Assert.AreEqual("Drawn Lot 2", persisted.LotBoundaries[0].Name);
            Assert.AreEqual(100.0 + (40.0 / 0.3048), persisted.LotBoundaries[0].Vertices[0].EastFeet, 1e-4);
            Assert.AreEqual(200.0, persisted.LotBoundaries[0].Vertices[0].NorthFeet, 1e-4);
        }

        [Test]
        public void ResetAndClear_RestoreOrEmptyLotBoundariesAndPushUpdate()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                LotBoundariesEnabled = true,
                LotBoundaries = new[]
                {
                    new LotBoundaryPolygon
                    {
                        Id = "saved-lot-1",
                        Name = "Saved Lot",
                        IsEnabled = true,
                        Vertices = new[]
                        {
                            new LotBoundaryVertex(0.0, 0.0),
                            new LotBoundaryVertex(100.0, 0.0),
                            new LotBoundaryVertex(100.0, 100.0)
                        }
                    }
                }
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

            Assert.AreEqual(1, coordinator.LocateDrawer.LotBoundaries.Count);
            Assert.AreEqual("Saved Lot", coordinator.LocateDrawer.LotBoundaries[0].Name);

            // Modify master toggle and delete saved lot -> Reset restores saved lot and toggle
            coordinator.LocateDrawer.LotBoundariesEnabled = false;
            coordinator.LocateDrawer.DeleteLotBoundaryCommand.Execute(coordinator.LocateDrawer.LotBoundaries[0]);
            Assert.AreEqual(0, coordinator.LocateDrawer.LotBoundaries.Count);

            coordinator.LocateDrawer.ResetLocationCommand.Execute(null);
            Assert.IsTrue(coordinator.LocateDrawer.LotBoundariesEnabled);
            Assert.AreEqual(1, coordinator.LocateDrawer.LotBoundaries.Count);
            Assert.AreEqual("Saved Lot", coordinator.LocateDrawer.LotBoundaries[0].Name);
            Assert.AreEqual(1, host.SentUpdatePlacements.Last().LotBoundaries!.Polygons.Count);

            // Clear removes saved anchor and empties lot boundaries
            coordinator.LocateDrawer.ClearSavedLocationCommand.Execute(null);
            Assert.AreEqual(0, coordinator.LocateDrawer.LotBoundaries.Count);
            Assert.IsEmpty(host.SentUpdatePlacements.Last().LotBoundaries!.Polygons);
        }

        [Test]
        public void DefaultDisplayUnit_InitializesFromContextAndAllowsSessionOverrideWithoutMarkingDirty()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                GroundElevationAslMeters = 10.0,
                VerticalNudgeMeters = -0.5
            };
            TilesViewerDocumentContext context = BuildContext(GeolocationStorageState.Valid, savedAnchor);
            context.DefaultDisplayUnit = ViewerDisplayUnit.Metric;

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(ViewerDisplayUnit.Metric, coordinator.LocateDrawer.SelectedDisplayUnit);
            Assert.AreEqual("10.00 m", coordinator.LocateDrawer.GroundElevationAslText);
            Assert.AreEqual("-0.50 m", coordinator.LocateDrawer.VerticalNudgeText);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);

            // Session-level override to DecimalFeet reformats without marking dirty
            coordinator.LocateDrawer.SelectedDisplayUnit = ViewerDisplayUnit.DecimalFeet;
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual("32.81 ft", coordinator.LocateDrawer.GroundElevationAslText);
            Assert.AreEqual("-1.64 ft", coordinator.LocateDrawer.VerticalNudgeText);

            // Refresh preserves user's session override even though harvested context reports Metric
            coordinator.RefreshCommand.Execute(null);
            Assert.AreEqual(ViewerDisplayUnit.DecimalFeet, coordinator.LocateDrawer.SelectedDisplayUnit);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
        }

        [Test]
        public void ElevationModes_LevelSelectionAndValidationRevert_UpdatePlacementWithoutReExportingGlb()
        {
            var level1 = new RevitLevelInfo("Level 1", 0.0);
            var level2 = new RevitLevelInfo("Level 2", 12.0);
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Level 1",
                ReferenceLevelInternalZFeet = 0.0,
                GroundElevationAslMeters = 5.0,
                VerticalNudgeMeters = 0.0
            };
            TilesViewerDocumentContext context = BuildContext(GeolocationStorageState.Valid, savedAnchor);
            context.DefaultDisplayUnit = ViewerDisplayUnit.Metric;
            context.GeolocationContext.Levels = new[] { level1, level2 };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsTrue(coordinator.LocateDrawer.IsGroundLevelMode);
            Assert.IsFalse(coordinator.LocateDrawer.IsSurveyedElevationMode);
            Assert.IsTrue(coordinator.LocateDrawer.CanEditGroundLevel);
            Assert.AreEqual("Level 1", coordinator.LocateDrawer.SelectedLevel?.Name);
            Assert.AreEqual(1, adapter.ExportedViewIds.Count);

            // Select Level 2 -> marks dirty, sends updatePlacement without .glb re-export
            coordinator.LocateDrawer.SelectedLevel = level2;
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(1, adapter.ExportedViewIds.Count);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);

            // Invalid GroundElevationAslText -> reverts to "5.00 m" and sets validation error
            coordinator.LocateDrawer.GroundElevationAslText = "not-a-length";
            Assert.AreEqual("5.00 m", coordinator.LocateDrawer.GroundElevationAslText);
            Assert.IsTrue(coordinator.LocateDrawer.HasGroundElevationValidationError);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);

            // Valid GroundElevationAslText -> clears validation error and updates placement
            coordinator.LocateDrawer.GroundElevationAslText = "12.5";
            Assert.AreEqual("12.50 m", coordinator.LocateDrawer.GroundElevationAslText);
            Assert.IsFalse(coordinator.LocateDrawer.HasGroundElevationValidationError);
            Assert.AreEqual(12.5, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);
            Assert.AreEqual(2, host.SentUpdatePlacements.Count);

            // Invalid VerticalNudgeText -> reverts cleanly
            coordinator.LocateDrawer.VerticalNudgeText = "12'-";
            Assert.AreEqual("0.00 m", coordinator.LocateDrawer.VerticalNudgeText);
            Assert.IsTrue(coordinator.LocateDrawer.HasVerticalNudgeValidationError);

            // Valid VerticalNudgeText -> clears validation error and updates placement
            coordinator.LocateDrawer.VerticalNudgeText = "1.25 m";
            Assert.AreEqual("1.25 m", coordinator.LocateDrawer.VerticalNudgeText);
            Assert.IsFalse(coordinator.LocateDrawer.HasVerticalNudgeValidationError);
            Assert.AreEqual(1.25, coordinator.LocateDrawer.VerticalNudgeMeters, 1e-6);
            Assert.AreEqual(3, host.SentUpdatePlacements.Count);

            // Switch to SurveyedAsl -> disables GroundLevel controls, keeps Fine Height Offset enabled, updates placement
            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.SurveyedAsl;
            Assert.IsFalse(coordinator.LocateDrawer.IsGroundLevelMode);
            Assert.IsTrue(coordinator.LocateDrawer.IsSurveyedElevationMode);
            Assert.IsFalse(coordinator.LocateDrawer.CanEditGroundLevel);
            Assert.AreEqual(4, host.SentUpdatePlacements.Count);

            double expectedUndulation = Egm96GeoidGrid.GetUndulationMeters(42.3601, -71.0589);
            Assert.AreEqual(
                expectedUndulation + 1.25,
                host.SentUpdatePlacements[3].Placement.Origin.EllipsoidHeightMeters,
                1e-6);
        }

        [Test]
        public void PickStreetGrade_AppliesOrthometricGroundElevation_ResetsNudge_AndAutoExitsOnSurveyedElevation()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                GroundElevationAslMeters = 5.0,
                VerticalNudgeMeters = 2.5
            };
            TilesViewerDocumentContext context = BuildContext(GeolocationStorageState.Valid, savedAnchor);
            context.DefaultDisplayUnit = ViewerDisplayUnit.Metric;

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsTrue(coordinator.LocateDrawer.TogglePickStreetGradeCommand.CanExecute(null));
            coordinator.LocateDrawer.TogglePickStreetGradeCommand.Execute(null);
            Assert.IsTrue(coordinator.LocateDrawer.IsPickStreetGradeActive);
            Assert.AreEqual(1, host.SentInteractionModes.Count);
            Assert.AreEqual(ViewerInteractionModes.PickStreetGrade, host.SentInteractionModes[0].Mode);

            // Pick terrain point -> GroundElevationAslMeters = wgs84 - undulation, VerticalNudgeMeters = 0
            const double pickedWgs84Meters = 18.4;
            double undulation = Egm96GeoidGrid.GetUndulationMeters(42.3601, -71.0589);
            double expectedGroundAsl = pickedWgs84Meters - undulation;

            host.RaiseStreetGradePicked(pickedWgs84Meters);

            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(expectedGroundAsl, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);
            Assert.AreEqual(0.0, coordinator.LocateDrawer.VerticalNudgeMeters, 1e-9);
            Assert.AreEqual("0.00 m", coordinator.LocateDrawer.VerticalNudgeText);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.AreEqual(pickedWgs84Meters, host.SentUpdatePlacements[0].Placement.Origin.EllipsoidHeightMeters, 1e-6);

            // Switching to SurveyedAsl automatically exits pickStreetGrade -> navigate
            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.SurveyedAsl;
            Assert.IsFalse(coordinator.LocateDrawer.IsPickStreetGradeActive);
            Assert.AreEqual(ViewerInteractionModes.Navigate, coordinator.LocateDrawer.ActiveInteractionMode);
            Assert.AreEqual(2, host.SentInteractionModes.Count);
            Assert.AreEqual(ViewerInteractionModes.Navigate, host.SentInteractionModes[1].Mode);
            Assert.IsFalse(coordinator.LocateDrawer.TogglePickStreetGradeCommand.CanExecute(null));

            // Late streetGradePicked while in SurveyedAsl is ignored
            host.RaiseStreetGradePicked(99.0);
            Assert.AreEqual(expectedGroundAsl, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);
        }

        [Test]
        public void ImportPropertyLines_AppendsToDraftMarksDirtyPushesSetLotBoundariesAndSurfacesNonBlockingWarnings()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                AnchorSharedEastFeet = 0.0,
                AnchorSharedNorthFeet = 0.0,
                TrueNorthAngleDegrees = 0.0
            };

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor),
                PropertyLineImportOutcomeToReturn = new PropertyLineImportOutcome
                {
                    Succeeded = true,
                    SelectedCount = 4,
                    IgnoredNonPropertyLineCount = 1,
                    Warnings = new[] { "Skipped Property Line 'Open Lot' (ID 22): loop is open or unclosed." },
                    ImportedPolygons = new[]
                    {
                        new LotBoundaryPolygon
                        {
                            Id = "pl-1",
                            Name = "Lot A",
                            IsEnabled = true,
                            Vertices = new[]
                            {
                                new LotBoundaryVertex(0.0, 0.0),
                                new LotBoundaryVertex(100.0, 0.0),
                                new LotBoundaryVertex(100.0, 50.0),
                                new LotBoundaryVertex(0.0, 50.0)
                            }
                        },
                        new LotBoundaryPolygon
                        {
                            Id = "pl-2",
                            Name = "Lot B",
                            IsEnabled = true,
                            Vertices = new[]
                            {
                                new LotBoundaryVertex(200.0, 0.0),
                                new LotBoundaryVertex(300.0, 0.0),
                                new LotBoundaryVertex(300.0, 50.0)
                            }
                        }
                    }
                }
            };

            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            // Pre-existing drawn boundary in the active draft
            host.RaiseLotBoundaryDrawn(new[]
            {
                new EnuPoint2DPayload { East = -20.0, North = 0.0 },
                new EnuPoint2DPayload { East = -5.0, North = 0.0 },
                new EnuPoint2DPayload { East = -5.0, North = 10.0 }
            });
            Assert.AreEqual(1, coordinator.LocateDrawer.LotBoundaries.Count);
            int pushedCountBefore = host.SentLotBoundaries.Count;

            Assert.IsTrue(coordinator.LocateDrawer.ImportPropertyLinesCommand.CanExecute(null));
            coordinator.LocateDrawer.ImportPropertyLinesCommand.Execute(null);

            Assert.AreEqual(1, adapter.ImportPropertyLinesCallCount);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.IsFalse(coordinator.LocateDrawer.HasErrorBanner);
            Assert.IsTrue(coordinator.LocateDrawer.HasWarningBanner);
            StringAssert.Contains("Open Lot", coordinator.LocateDrawer.WarningBannerMessage);
            StringAssert.Contains("1 selected non-PropertyLine", coordinator.LocateDrawer.WarningBannerMessage);

            Assert.AreEqual(3, coordinator.LocateDrawer.LotBoundaries.Count);
            Assert.AreEqual("Drawn Lot 1", coordinator.LocateDrawer.LotBoundaries[0].Name);
            Assert.AreEqual("Lot A", coordinator.LocateDrawer.LotBoundaries[1].Name);
            Assert.AreEqual("Lot B", coordinator.LocateDrawer.LotBoundaries[2].Name);

            Assert.AreEqual(pushedCountBefore + 1, host.SentLotBoundaries.Count);
            SetLotBoundariesPayload pushed = host.SentLotBoundaries.Last();
            Assert.IsTrue(pushed.Enabled);
            Assert.AreEqual(3, pushed.Polygons.Count);
            Assert.AreEqual("Lot A", pushed.Polygons[1].Name);
            Assert.AreEqual(100.0 * 0.3048, pushed.Polygons[1].VerticesEnu[1].East, 1e-4);

            // Saving persists all 3 boundaries and clears non-blocking warning
            coordinator.LocateDrawer.SaveLocationCommand.Execute(null);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.AreEqual(3, adapter.SavedAnchors[0].LotBoundaries.Count);
            Assert.IsFalse(coordinator.LocateDrawer.HasWarningBanner);
        }

        [Test]
        public void ImportPropertyLines_EmptySelectionOnlyNonPropertyLinesOrBusyRejected_DoesNotDirtyDraftOrPush()
        {
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589
            };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor),
                PropertyLineImportOutcomeToReturn = new PropertyLineImportOutcome
                {
                    Succeeded = true,
                    SelectedCount = 0
                }
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();
            int pushedBefore = host.SentLotBoundaries.Count;

            // 1. Empty selection
            coordinator.LocateDrawer.ImportPropertyLinesCommand.Execute(null);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.HasWarningBanner);
            Assert.IsFalse(coordinator.LocateDrawer.HasErrorBanner);
            Assert.AreEqual(pushedBefore, host.SentLotBoundaries.Count);

            // 2. Only non-PropertyLine items selected
            adapter.PropertyLineImportOutcomeToReturn = new PropertyLineImportOutcome
            {
                Succeeded = true,
                SelectedCount = 2,
                IgnoredNonPropertyLineCount = 2
            };
            coordinator.LocateDrawer.ImportPropertyLinesCommand.Execute(null);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.HasWarningBanner);
            StringAssert.Contains("2 selected non-PropertyLine", coordinator.LocateDrawer.WarningBannerMessage);
            Assert.AreEqual(pushedBefore, host.SentLotBoundaries.Count);

            // 3. BusyRejected
            dispatcher.SimulatedStatus = DispatchStatus.BusyRejected;
            coordinator.LocateDrawer.ImportPropertyLinesCommand.Execute(null);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains("busy", coordinator.LocateDrawer.ErrorBannerMessage.ToLowerInvariant());
            Assert.AreEqual(pushedBefore, host.SentLotBoundaries.Count);
        }

        [Test]
        public async Task ApplyContext_WhenWpfCollectionResetPushesNullSelectedLevel_PreservesSavedLevelAndCleanState()
        {
            var level1 = new RevitLevelInfo("Level 1", 0.0);
            var level2 = new RevitLevelInfo("Level 2", 12.0);
            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Level 2",
                ReferenceLevelInternalZFeet = 12.0,
                GroundElevationAslMeters = 5.0,
                VerticalNudgeMeters = 0.0
            };

            TilesViewerDocumentContext context = BuildContext(GeolocationStorageState.Valid, savedAnchor);
            context.GeolocationContext!.Levels = new[] { level1, level2 };

            var adapter = new FakeTilesViewerAdapter { ContextToReturn = context };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, new FakeGoogleMapsConfigProvider());
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual("Level 2", coordinator.LocateDrawer.SelectedLevel?.Name);

            // Simulate WPF ComboBox TwoWay binding pushing SelectedItem = null when ItemsSource resets.
            int resetCount = 0;
            coordinator.LocateDrawer.AvailableLevels.CollectionChanged += (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Reset)
                {
                    resetCount++;
                    coordinator.LocateDrawer.SelectedLevel = null;
                }
            };

            coordinator.LocateDrawer.ApplyContext(context);

            Assert.AreEqual(1, resetCount);
            Assert.IsFalse(coordinator.LocateDrawer.IsDirty);
            Assert.IsNotNull(coordinator.LocateDrawer.SelectedLevel);
            Assert.AreEqual("Level 2", coordinator.LocateDrawer.SelectedLevel!.Name);
            Assert.AreEqual(12.0, coordinator.LocateDrawer.SelectedLevel.InternalElevationFeet, 1e-6);

            bool saved = await coordinator.LocateDrawer.SaveLocationAsync();
            Assert.IsTrue(saved);
            Assert.AreEqual(1, adapter.SavedAnchors.Count);
            Assert.AreEqual("Level 2", adapter.SavedAnchors[0].ReferenceLevelName);
            Assert.AreEqual(12.0, adapter.SavedAnchors[0].ReferenceLevelInternalZFeet, 1e-6);
        }

        private sealed class TrackingSynchronizationContext : SynchronizationContext
        {
            public int PostCount { get; private set; }

            public override void Post(SendOrPostCallback d, object? state)
            {
                PostCount++;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    SynchronizationContext? previous = Current;
                    SetSynchronizationContext(this);
                    try
                    {
                        d(state);
                    }
                    finally
                    {
                        SetSynchronizationContext(previous);
                    }
                });
            }
        }

        [Test]
        public async Task WaitForPendingOnlineLookupAsync_WithTimeout_ResumesOnCallerSynchronizationContext()
        {
            var elevationTcs = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) => elevationTcs.Task
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.None, nativeLatDeg: 40.6374, nativeLonDeg: -111.4783)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);

            var trackingContext = new TrackingSynchronizationContext();
            SynchronizationContext? priorContext = SynchronizationContext.Current;
            SynchronizationContext? contextAfterTimeout = null;
            SynchronizationContext? contextAfterCompletion = null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(trackingContext);
                coordinator.InitializeSession();

                await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync(TimeSpan.FromMilliseconds(25));
                contextAfterTimeout = SynchronizationContext.Current;

                elevationTcs.SetResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7));
                await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync(TimeSpan.FromSeconds(2));
                contextAfterCompletion = SynchronizationContext.Current;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(priorContext);
            }

            Assert.AreSame(trackingContext, contextAfterTimeout);
            Assert.AreSame(trackingContext, contextAfterCompletion);
            Assert.Greater(trackingContext.PostCount, 0);
        }

        [Test]
        public async Task ApplyGeocodeCandidateAsync_WhenInSurveyedAsl_SwitchesToLocalReferenceAppliesTerrainAndKeepsFlyTo()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                GeocodeAsyncHandler = (_, __, ___) => Task.FromResult(GoogleMapsGeocodeOutcome.Success(new[]
                {
                    new GoogleMapsGeocodeCandidate("Deer Valley Resort, Park City, UT", 40.6374, -111.4783)
                })),
                ElevationAsyncHandler = (_, __, ___, ____) => Task.FromResult(GoogleMapsElevationOutcome.Success(2200.0, 4.7))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060,
                VerticalDatumMode = VerticalDatumMode.SurveyedAsl,
                GroundElevationAslMeters = 0.0
            };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, coordinator.LocateDrawer.VerticalDatumMode);

            coordinator.LocateDrawer.SearchQuery = "Deer Valley Resort";
            await coordinator.LocateDrawer.SearchAddressAsync();

            Assert.AreEqual(VerticalDatumMode.LocalReference, coordinator.LocateDrawer.VerticalDatumMode);
            Assert.AreEqual(2200.0, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);
            Assert.IsTrue(coordinator.LocateDrawer.IsDirty);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count);
            Assert.AreEqual(true, host.SentUpdatePlacements[0].FlyTo);
        }

        [Test]
        public async Task ManualToggle_SurveyedAslToLocalReference_AutoFetchesOnceWithSinglePushAndCachesZeroSeaLevelTerrain()
        {
            var elevationTcs = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) => elevationTcs.Task
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 42.3601,
                LongitudeDegrees = -71.0589,
                VerticalDatumMode = VerticalDatumMode.SurveyedAsl,
                GroundElevationAslMeters = 0.0,
                VerticalNudgeMeters = 3.0
            };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            Assert.IsEmpty(host.SentUpdatePlacements);

            // Toggle SurveyedAsl -> LocalReference: suppresses transient 0 m push while lookup is pending
            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.LocalReference;
            Assert.AreEqual(1, restClient.ElevationCoords.Count);
            Assert.IsEmpty(host.SentUpdatePlacements, "Transient 0 m push must be suppressed while fetching terrain.");

            // Return true 0.0 m coastal terrain
            elevationTcs.SetResult(GoogleMapsElevationOutcome.Success(0.0, 4.7));
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();

            Assert.AreEqual(1, host.SentUpdatePlacements.Count, "Expected single placement push after fetch completes.");
            Assert.AreNotEqual(true, host.SentUpdatePlacements[0].FlyTo);
            Assert.AreEqual(0.0, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);
            Assert.AreEqual(0.0, coordinator.LocateDrawer.VerticalNudgeMeters, 1e-6);

            // Toggle back to SurveyedAsl and return to LocalReference: true 0.0 m is cached -> NO second API call
            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.SurveyedAsl;
            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.LocalReference;
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();

            Assert.AreEqual(1, restClient.ElevationCoords.Count, "Cached true 0.0 m coastal terrain must not be re-fetched.");
            Assert.AreEqual(3, host.SentUpdatePlacements.Count);
        }

        [Test]
        public async Task ManualToggle_SurveyedAslToLocalReference_WhenCancelledByRapidToggle_IgnoresStaleResponse()
        {
            var elevationTcs = new TaskCompletionSource<GoogleMapsElevationOutcome>();
            CancellationToken capturedToken = default;
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ct) =>
                {
                    capturedToken = ct;
                    return elevationTcs.Task;
                }
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var savedAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 40.6374,
                LongitudeDegrees = -111.4783,
                VerticalDatumMode = VerticalDatumMode.SurveyedAsl,
                GroundElevationAslMeters = 0.0
            };
            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(GeolocationStorageState.Valid, savedAnchor)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            host.RaiseReady();
            host.RaiseInitialized();

            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.LocalReference;
            Assert.IsFalse(capturedToken.IsCancellationRequested);

            // Rapidly toggle back to SurveyedAsl before fetch finishes
            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.SurveyedAsl;
            Assert.IsTrue(capturedToken.IsCancellationRequested);

            // Late failure arrives after cancellation
            elevationTcs.SetResult(GoogleMapsElevationOutcome.Failure(GoogleMapsApiErrorKind.OfflineOrTimeout, "Timed out"));
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();

            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, coordinator.LocateDrawer.VerticalDatumMode);
            Assert.IsFalse(coordinator.LocateDrawer.HasErrorBanner);
            Assert.AreEqual(1, host.SentUpdatePlacements.Count, "Only the SurveyedAsl push should have been sent.");
        }

        [Test]
        public async Task ElevationLookupFailure_KeepsLocalReferenceFallsBackToZeroAndIncludesFallbackHint()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient
            {
                ElevationAsyncHandler = (_, __, ___, ____) =>
                    Task.FromResult(GoogleMapsElevationOutcome.Failure(GoogleMapsApiErrorKind.OfflineOrTimeout, "Network unreachable"))
            };
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);

            var adapter = new FakeTilesViewerAdapter
            {
                ContextToReturn = BuildContext(
                    GeolocationStorageState.None,
                    nativeLatDeg: 40.6374,
                    nativeLonDeg: -111.4783)
            };
            var host = new Fake3DTilesViewerHost();
            var dispatcher = new SynchronousRevitDispatcher<IRevitTilesViewerAdapter>(adapter);

            using var coordinator = new TilesViewerCoordinator(dispatcher, host, configProvider, quotaGuard: quotaGuard);
            coordinator.InitializeSession();
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();

            Assert.AreEqual(VerticalDatumMode.LocalReference, coordinator.LocateDrawer.VerticalDatumMode);
            Assert.AreEqual(0.0, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);
            Assert.IsTrue(coordinator.LocateDrawer.HasErrorBanner);
            StringAssert.Contains("Using 0 m fallback", coordinator.LocateDrawer.ErrorBannerMessage);
            StringAssert.Contains("Pick Street Grade on Map", coordinator.LocateDrawer.ErrorBannerMessage);

            // Same actionable hint on manual SurveyedAsl -> LocalReference failure
            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.SurveyedAsl;
            coordinator.LocateDrawer.VerticalDatumMode = VerticalDatumMode.LocalReference;
            await coordinator.LocateDrawer.WaitForPendingOnlineLookupAsync();

            Assert.AreEqual(VerticalDatumMode.LocalReference, coordinator.LocateDrawer.VerticalDatumMode);
            Assert.AreEqual(0.0, coordinator.LocateDrawer.GroundElevationAslMeters, 1e-6);
            StringAssert.Contains("Using 0 m fallback", coordinator.LocateDrawer.ErrorBannerMessage);
            StringAssert.Contains("Pick Street Grade on Map", coordinator.LocateDrawer.ErrorBannerMessage);
        }
    }
}
