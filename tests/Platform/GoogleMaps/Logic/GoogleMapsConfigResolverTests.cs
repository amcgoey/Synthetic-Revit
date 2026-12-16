using NUnit.Framework;
using Synthetic.Platform.GoogleMaps;

namespace SyntheticTests.Platform.GoogleMaps
{
    [TestFixture]
    [UnitTest]
    public class GoogleMapsConfigResolverTests
    {
        [Test]
        public void Resolve_PrefersEnvironmentVariableOverMachineRegistryAndTrimsKey()
        {
            var customGuardrails = new GoogleMapsGuardrails(2048, 256);

            GoogleMapsRuntimeConfig config = GoogleMapsConfigResolver.Resolve(
                envApiKey: "  AIzaEnvKey123  ",
                registryApiKey: "AIzaRegKey456",
                guardrails: customGuardrails);

            Assert.IsTrue(config.IsConfigured);
            Assert.AreEqual("AIzaEnvKey123", config.ApiKey);
            Assert.AreEqual(GoogleMapsConfigSource.EnvironmentVariable, config.Source);
            Assert.AreEqual("Active (Env Override)", config.StatusLabel);
            Assert.AreSame(customGuardrails, config.Guardrails);
        }

        [Test]
        public void Resolve_FallsBackToMachineRegistryWhenEnvironmentVariableBlank()
        {
            GoogleMapsRuntimeConfig config = GoogleMapsConfigResolver.Resolve(
                envApiKey: "   ",
                registryApiKey: "  AIzaRegKey456  ");

            Assert.IsTrue(config.IsConfigured);
            Assert.AreEqual("AIzaRegKey456", config.ApiKey);
            Assert.AreEqual(GoogleMapsConfigSource.MachineRegistry, config.Source);
            Assert.AreEqual("Active (Studio Registry)", config.StatusLabel);
            Assert.AreEqual(2800, config.Guardrails.TileCacheMaxMb);
            Assert.AreEqual(512, config.Guardrails.TileCacheOverflowMb);
        }

        [Test]
        public void Resolve_ReturnsUnconfiguredWhenBothSourcesEmptyOrNull()
        {
            GoogleMapsRuntimeConfig config = GoogleMapsConfigResolver.Resolve(
                envApiKey: null,
                registryApiKey: "  ");

            Assert.IsFalse(config.IsConfigured);
            Assert.AreEqual(string.Empty, config.ApiKey);
            Assert.AreEqual(GoogleMapsConfigSource.None, config.Source);
            Assert.AreEqual("Not Configured", config.StatusLabel);
            Assert.IsNotNull(config.Guardrails);
        }
    }
}
