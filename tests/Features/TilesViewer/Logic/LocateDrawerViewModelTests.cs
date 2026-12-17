using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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
        public async Task InitializeSession_SavedAnchorOrSurveyedAslOrLinkedModel_SkipsOnlineAutoSeed()
        {
            var configProvider = new FakeGoogleMapsConfigProvider();
            var restClient = new FakeGoogleMapsRestClient();
            using var quotaGuard = new GoogleMapsQuotaGuard(restClient, configProvider);
            var host = new Fake3DTilesViewerHost();

            // 1. Saved anchor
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

            // 2. SurveyedAsl native SiteLocation (non-zero ActiveLocationElevationFeet)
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
            }

            // 3. Linked model anchor candidate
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
            Assert.AreEqual(0, restClient.ElevationCoords.Count);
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
    }
}
