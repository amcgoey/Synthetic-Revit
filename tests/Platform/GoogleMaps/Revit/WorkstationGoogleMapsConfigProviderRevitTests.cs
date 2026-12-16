using System;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Platform.GoogleMaps;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.GoogleMaps
{
    [TestFixture]
    [RevitSmokeTest]
    public class WorkstationGoogleMapsConfigProviderRevitTests
    {
        [OneTimeSetUp]
        public void Setup(UIApplication uiapp)
        {
            TestWorkerJournalMarker.EnsureWritten(uiapp);
        }
        [Test]
        public void GetConfig_CachesForTenSecondsAndRefreshesAfterTtlOrInvalidate()
        {
            DateTime now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
            string? envKey = null;
            string? regKey = "AIzaStudioRegKey1";
            int envReads = 0;
            int regReads = 0;

            var provider = new WorkstationGoogleMapsConfigProvider(
                utcNowProvider: () => now,
                cacheTtl: WorkstationGoogleMapsConfigProvider.DefaultCacheTtl,
                envApiKeyReader: () =>
                {
                    envReads++;
                    return envKey;
                },
                registryReader: () =>
                {
                    regReads++;
                    return new WorkstationRegistrySnapshot(regKey, 2048, 256);
                });

            GoogleMapsRuntimeConfig first = provider.GetConfig();
            Assert.IsTrue(first.IsConfigured);
            Assert.AreEqual("AIzaStudioRegKey1", first.ApiKey);
            Assert.AreEqual(GoogleMapsConfigSource.MachineRegistry, first.Source);
            Assert.AreEqual(2048, first.Guardrails.TileCacheMaxMb);
            Assert.AreEqual(256, first.Guardrails.TileCacheOverflowMb);
            Assert.AreEqual(1, envReads);
            Assert.AreEqual(1, regReads);

            // Within 10s TTL: returns cached value without re-reading sources
            now = now.AddSeconds(9);
            envKey = "AIzaEnvOverride";
            GoogleMapsRuntimeConfig cached = provider.GetConfig();
            Assert.AreSame(first, cached);
            Assert.AreEqual(1, envReads);
            Assert.AreEqual(1, regReads);

            // At 10s TTL expiration: re-reads and picks up env override
            now = now.AddSeconds(1);
            GoogleMapsRuntimeConfig refreshed = provider.GetConfig();
            Assert.AreEqual("AIzaEnvOverride", refreshed.ApiKey);
            Assert.AreEqual(GoogleMapsConfigSource.EnvironmentVariable, refreshed.Source);
            Assert.AreEqual(2, envReads);
            Assert.AreEqual(2, regReads);

            // InvalidateCache forces immediate re-read without waiting for TTL
            envKey = null;
            regKey = "AIzaRotatedRegKey2";
            provider.InvalidateCache();
            GoogleMapsRuntimeConfig afterInvalidate = provider.GetConfig();
            Assert.AreEqual("AIzaRotatedRegKey2", afterInvalidate.ApiKey);
            Assert.AreEqual(GoogleMapsConfigSource.MachineRegistry, afterInvalidate.Source);
            Assert.AreEqual(3, envReads);
            Assert.AreEqual(3, regReads);
        }

        [Test]
        public void Shared_GetConfig_CompletesWithoutThrowingAndReturnsValidGuardrails()
        {
            WorkstationGoogleMapsConfigProvider.Shared.InvalidateCache();
            GoogleMapsRuntimeConfig config = WorkstationGoogleMapsConfigProvider.Shared.GetConfig();

            Assert.IsNotNull(config);
            Assert.IsNotNull(config.Guardrails);
            Assert.Greater(config.Guardrails.TileCacheMaxMb, 0);
            Assert.Greater(config.Guardrails.TileCacheOverflowMb, 0);
            Assert.LessOrEqual(config.Guardrails.TileCacheMaxMb + config.Guardrails.TileCacheOverflowMb, 4095);
        }
    }
}
