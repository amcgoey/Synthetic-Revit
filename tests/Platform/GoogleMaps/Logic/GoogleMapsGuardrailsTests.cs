using NUnit.Framework;
using Synthetic.Platform.GoogleMaps;

namespace SyntheticTests.Platform.GoogleMaps
{
    [TestFixture]
    [UnitTest]
    public class GoogleMapsGuardrailsTests
    {
        [Test]
        public void Default_Uses2800MaxAnd512OverflowWithin4095Budget()
        {
            GoogleMapsGuardrails guardrails = GoogleMapsGuardrails.Default;

            Assert.AreEqual(2800, guardrails.TileCacheMaxMb);
            Assert.AreEqual(512, guardrails.TileCacheOverflowMb);
            Assert.Greater(guardrails.TileCacheMaxMb, 0);
            Assert.Greater(guardrails.TileCacheOverflowMb, 0);
            Assert.LessOrEqual(guardrails.TileCacheMaxMb + guardrails.TileCacheOverflowMb, 4095);
            Assert.AreEqual(50, guardrails.MaxGeocodingRequestsPerSession);
            Assert.AreEqual(50, guardrails.MaxElevationRequestsPerSession);
            Assert.AreEqual(500, guardrails.GeocodingMinIntervalMs);
        }

        [Test]
        public void Create_ClampsValuesToKeepBothPositiveAndSumAtMost4095Mb()
        {
            var valid = new GoogleMapsGuardrails(1024, 256);
            Assert.AreEqual(1024, valid.TileCacheMaxMb);
            Assert.AreEqual(256, valid.TileCacheOverflowMb);

            var overflowExceeds = new GoogleMapsGuardrails(3800, 512);
            Assert.AreEqual(3800, overflowExceeds.TileCacheMaxMb);
            Assert.AreEqual(295, overflowExceeds.TileCacheOverflowMb);
            Assert.LessOrEqual(overflowExceeds.TileCacheMaxMb + overflowExceeds.TileCacheOverflowMb, 4095);

            var maxExceedsBudget = new GoogleMapsGuardrails(5000, 512);
            Assert.AreEqual(4094, maxExceedsBudget.TileCacheMaxMb);
            Assert.AreEqual(1, maxExceedsBudget.TileCacheOverflowMb);
            Assert.AreEqual(4095, maxExceedsBudget.TileCacheMaxMb + maxExceedsBudget.TileCacheOverflowMb);

            var zeroOrNegative = new GoogleMapsGuardrails(0, -10, 0, -5, 100);
            Assert.AreEqual(2800, zeroOrNegative.TileCacheMaxMb);
            Assert.AreEqual(512, zeroOrNegative.TileCacheOverflowMb);
            Assert.AreEqual(50, zeroOrNegative.MaxGeocodingRequestsPerSession);
            Assert.AreEqual(50, zeroOrNegative.MaxElevationRequestsPerSession);
            Assert.AreEqual(500, zeroOrNegative.GeocodingMinIntervalMs);
        }
    }
}
