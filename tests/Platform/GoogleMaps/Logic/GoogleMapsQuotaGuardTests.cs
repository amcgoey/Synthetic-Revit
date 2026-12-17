using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Platform.GoogleMaps;

namespace SyntheticTests.Platform.GoogleMaps
{
    [TestFixture]
    [UnitTest]
    public class GoogleMapsQuotaGuardTests
    {
        private sealed class StubConfigProvider : IGoogleMapsConfigProvider
        {
            public GoogleMapsRuntimeConfig Current { get; set; } =
                new GoogleMapsRuntimeConfig("AIzaTestKey123", GoogleMapsConfigSource.MachineRegistry);

            public int GetConfigCallCount { get; private set; }

            public GoogleMapsRuntimeConfig GetConfig()
            {
                GetConfigCallCount++;
                return Current;
            }

            public void InvalidateCache()
            {
            }
        }

        private sealed class StubRestClient : IGoogleMapsRestClient
        {
            public int GeocodeCalls { get; private set; }
            public int ElevationCalls { get; private set; }
            public string? LastApiKey { get; private set; }

            public Func<string, string, GoogleMapsGeocodeOutcome> GeocodeHandler { get; set; } =
                (address, _) => GoogleMapsGeocodeOutcome.Success(new[]
                {
                    new GoogleMapsGeocodeCandidate(address, 42.3601, -71.0589)
                });

            public Func<double, double, string, GoogleMapsElevationOutcome> ElevationHandler { get; set; } =
                (_, _, _) => GoogleMapsElevationOutcome.Success(14.5, 4.7);

            public Task<GoogleMapsGeocodeOutcome> GeocodeAddressAsync(
                string address,
                string apiKey,
                CancellationToken cancellationToken = default)
            {
                GeocodeCalls++;
                LastApiKey = apiKey;
                return Task.FromResult(GeocodeHandler(address, apiKey));
            }

            public Task<GoogleMapsElevationOutcome> GetElevationAsync(
                double latitudeDegrees,
                double longitudeDegrees,
                string apiKey,
                CancellationToken cancellationToken = default)
            {
                ElevationCalls++;
                LastApiKey = apiKey;
                return Task.FromResult(ElevationHandler(latitudeDegrees, longitudeDegrees, apiKey));
            }
        }

        [Test]
        public async Task GeocodeAddressAsync_ReturnsNotConfiguredWhenApiKeyMissing()
        {
            var configProvider = new StubConfigProvider
            {
                Current = new GoogleMapsRuntimeConfig(null, GoogleMapsConfigSource.None)
            };
            var restClient = new StubRestClient();
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider);

            GoogleMapsGeocodeOutcome outcome = await guard.GeocodeAddressAsync("Boston, MA");

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.NotConfigured, outcome.ErrorKind);
            Assert.AreEqual(0, restClient.GeocodeCalls);
        }

        [Test]
        public async Task GeocodeAddressAsync_CachesTerminalSuccessByNormalizedAddress()
        {
            var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var configProvider = new StubConfigProvider();
            var restClient = new StubRestClient();
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider, () => now);

            GoogleMapsGeocodeOutcome first = await guard.GeocodeAddressAsync("  1600   Amphitheatre   Pkwy  ");
            // Immediate second call with different casing/whitespace must hit cache, not cooldown
            GoogleMapsGeocodeOutcome second = await guard.GeocodeAddressAsync("1600 amphitheatre pkwy");

            Assert.IsTrue(first.IsSuccess);
            Assert.IsFalse(first.FromCache);
            Assert.IsTrue(second.IsSuccess);
            Assert.IsTrue(second.FromCache);
            Assert.AreEqual(1, restClient.GeocodeCalls);
            Assert.AreEqual(first.Candidates[0].FormattedAddress, second.Candidates[0].FormattedAddress);
        }

        [Test]
        public async Task GetElevationAsync_CachesTerminalSuccessByRoundedCoordinates()
        {
            var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var configProvider = new StubConfigProvider();
            var restClient = new StubRestClient();
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider, () => now);

            GoogleMapsElevationOutcome first = await guard.GetElevationAsync(42.360081, -71.058884);
            // Within 1e-5 degree rounding bucket (42.36008, -71.05888)
            GoogleMapsElevationOutcome second = await guard.GetElevationAsync(42.360084, -71.058881);

            Assert.IsTrue(first.IsSuccess);
            Assert.IsFalse(first.FromCache);
            Assert.IsTrue(second.IsSuccess);
            Assert.IsTrue(second.FromCache);
            Assert.AreEqual(14.5, second.ElevationMeters!.Value, 1e-6);
            Assert.AreEqual(1, restClient.ElevationCalls);
        }

        [Test]
        public async Task ColdGeocodeFollowedImmediatelyByElevation_SucceedsWithoutThrottling()
        {
            var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var configProvider = new StubConfigProvider();
            var restClient = new StubRestClient();
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider, () => now);

            GoogleMapsGeocodeOutcome geo = await guard.GeocodeAddressAsync("Boston, MA");
            GoogleMapsElevationOutcome elev = await guard.GetElevationAsync(42.3601, -71.0589);

            Assert.IsTrue(geo.IsSuccess);
            Assert.IsTrue(elev.IsSuccess);
            Assert.AreEqual(1, restClient.GeocodeCalls);
            Assert.AreEqual(1, restClient.ElevationCalls);
        }

        [Test]
        public async Task SameEndpointBurstWithinCooldown_ReturnsThrottledWithoutConsumingQuota()
        {
            var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var configProvider = new StubConfigProvider
            {
                Current = new GoogleMapsRuntimeConfig(
                    "AIzaTestKey123",
                    GoogleMapsConfigSource.MachineRegistry,
                    new GoogleMapsGuardrails(maxGeocodingRequestsPerSession: 2, geocodingMinIntervalMs: 500))
            };
            var restClient = new StubRestClient();
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider, () => now);

            GoogleMapsGeocodeOutcome first = await guard.GeocodeAddressAsync("Address 1");
            now = now.AddMilliseconds(499);
            GoogleMapsGeocodeOutcome throttled = await guard.GeocodeAddressAsync("Address 2");
            now = now.AddMilliseconds(1); // 500ms after first
            GoogleMapsGeocodeOutcome second = await guard.GeocodeAddressAsync("Address 2");

            Assert.IsTrue(first.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.Throttled, throttled.ErrorKind);
            Assert.IsTrue(second.IsSuccess);
            Assert.AreEqual(2, restClient.GeocodeCalls);
        }

        [Test]
        public async Task SessionQuotaCap_EnforcedPerEndpointAndIgnoresCacheHits()
        {
            var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var configProvider = new StubConfigProvider
            {
                Current = new GoogleMapsRuntimeConfig(
                    "AIzaTestKey123",
                    GoogleMapsConfigSource.MachineRegistry,
                    new GoogleMapsGuardrails(
                        maxGeocodingRequestsPerSession: 2,
                        maxElevationRequestsPerSession: 1,
                        geocodingMinIntervalMs: 500))
            };
            var restClient = new StubRestClient();
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider, () => now);

            Assert.IsTrue((await guard.GeocodeAddressAsync("Addr 1")).IsSuccess);
            Assert.IsTrue((await guard.GeocodeAddressAsync("addr 1")).FromCache); // cache hit does not consume quota
            now = now.AddSeconds(1);
            Assert.IsTrue((await guard.GeocodeAddressAsync("Addr 2")).IsSuccess);
            now = now.AddSeconds(1);
            GoogleMapsGeocodeOutcome overGeo = await guard.GeocodeAddressAsync("Addr 3");

            Assert.AreEqual(GoogleMapsApiErrorKind.QuotaExceeded, overGeo.ErrorKind);
            Assert.AreEqual(2, restClient.GeocodeCalls);

            // Elevation has independent cap of 1
            Assert.IsTrue((await guard.GetElevationAsync(10.0, 20.0)).IsSuccess);
            now = now.AddSeconds(1);
            GoogleMapsElevationOutcome overElev = await guard.GetElevationAsync(11.0, 21.0);

            Assert.AreEqual(GoogleMapsApiErrorKind.QuotaExceeded, overElev.ErrorKind);
            Assert.AreEqual(1, restClient.ElevationCalls);
        }

        [Test]
        public async Task LiveKeyRotation_TakesEffectOnNextNonCachedCall()
        {
            var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var configProvider = new StubConfigProvider
            {
                Current = new GoogleMapsRuntimeConfig("AIzaKeyOne", GoogleMapsConfigSource.MachineRegistry)
            };
            var restClient = new StubRestClient();
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider, () => now);

            await guard.GeocodeAddressAsync("Addr 1");
            Assert.AreEqual("AIzaKeyOne", restClient.LastApiKey);

            configProvider.Current = new GoogleMapsRuntimeConfig("AIzaKeyTwo", GoogleMapsConfigSource.EnvironmentVariable);
            now = now.AddSeconds(1);
            await guard.GeocodeAddressAsync("Addr 2");
            Assert.AreEqual("AIzaKeyTwo", restClient.LastApiKey);
        }

        [TestCase(GoogleMapsApiErrorKind.OfflineOrTimeout)]
        [TestCase(GoogleMapsApiErrorKind.OverQueryLimit)]
        [TestCase(GoogleMapsApiErrorKind.RequestDenied)]
        public async Task TransientErrors_AreNeverCachedAndScrubActiveApiKey(GoogleMapsApiErrorKind errorKind)
        {
            const string secret = "AIzaSecretLeak999";
            var now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var configProvider = new StubConfigProvider
            {
                Current = new GoogleMapsRuntimeConfig(secret, GoogleMapsConfigSource.MachineRegistry)
            };
            int attempt = 0;
            var restClient = new StubRestClient
            {
                GeocodeHandler = (addr, key) =>
                {
                    attempt++;
                    return attempt == 1
                        ? GoogleMapsGeocodeOutcome.Failure(errorKind, $"Failed for {key} at ?key={key}")
                        : GoogleMapsGeocodeOutcome.Success(new[] { new GoogleMapsGeocodeCandidate(addr, 1.0, 2.0) });
                }
            };
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider, () => now);

            GoogleMapsGeocodeOutcome first = await guard.GeocodeAddressAsync("Boston, MA");
            Assert.IsFalse(first.IsSuccess);
            Assert.AreEqual(errorKind, first.ErrorKind);
            Assert.IsFalse(first.ErrorMessage.Contains(secret));
            Assert.IsTrue(first.ErrorMessage.Contains("REDACTED"));

            now = now.AddSeconds(1);
            GoogleMapsGeocodeOutcome second = await guard.GeocodeAddressAsync("Boston, MA");
            Assert.IsTrue(second.IsSuccess);
            Assert.IsFalse(second.FromCache);
            Assert.AreEqual(2, restClient.GeocodeCalls);
        }

        [Test]
        public async Task RestClientException_IsCaughtAndScrubbedWithActiveKey()
        {
            const string secret = "AIzaThrownSecret";
            var configProvider = new StubConfigProvider
            {
                Current = new GoogleMapsRuntimeConfig(secret, GoogleMapsConfigSource.MachineRegistry)
            };
            var restClient = new StubRestClient
            {
                ElevationHandler = (_, _, key) => throw new InvalidOperationException($"GET https://maps.googleapis.com/?key={key} failed")
            };
            using var guard = new GoogleMapsQuotaGuard(restClient, configProvider);

            GoogleMapsElevationOutcome outcome = await guard.GetElevationAsync(42.36, -71.06);

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.UnexpectedError, outcome.ErrorKind);
            Assert.IsFalse(outcome.ErrorMessage.Contains(secret));
            Assert.IsTrue(outcome.ErrorMessage.Contains("REDACTED"));
        }
    }
}
