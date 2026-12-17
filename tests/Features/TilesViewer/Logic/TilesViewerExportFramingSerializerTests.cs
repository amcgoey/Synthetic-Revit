using NUnit.Framework;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class TilesViewerExportFramingSerializerTests
    {
        [Test]
        public void Serialize_AndTryDeserialize_RoundTripsAllPresetsAndExcludesMachineLocalFields()
        {
            var cases = new[]
            {
                new TilesViewerExportFraming(ExportResolutionPreset.Viewport, 1280, 720, true),
                new TilesViewerExportFraming(ExportResolutionPreset.FullHd, 1920, 1080, true),
                new TilesViewerExportFraming(ExportResolutionPreset.UltraHd, 3840, 2160, true),
                new TilesViewerExportFraming(ExportResolutionPreset.Custom, 2560, 1440, false)
            };

            foreach (TilesViewerExportFraming original in cases)
            {
                string json = TilesViewerExportFramingSerializer.Serialize(original);

                StringAssert.Contains("\"schemaVersion\":1", json);
                StringAssert.Contains("\"exportPreset\":", json);
                StringAssert.DoesNotContain("OutputFolder", json);
                StringAssert.DoesNotContain("outputFolder", json);
                StringAssert.DoesNotContain("ShowSafeFrame", json);
                StringAssert.DoesNotContain("showSafeFrame", json);

                bool parsed = TilesViewerExportFramingSerializer.TryDeserialize(
                    json,
                    out TilesViewerExportFraming? roundTripped,
                    out string? warningReason);

                Assert.IsTrue(parsed, $"Expected valid JSON for {original.Preset}: {warningReason}");
                Assert.IsNull(warningReason);
                Assert.IsNotNull(roundTripped);
                Assert.IsTrue(TilesViewerExportFraming.AreEquivalent(original, roundTripped));
            }
        }

        [Test]
        [TestCase("", "empty")]
        [TestCase("{not-json", "JSON")]
        [TestCase("[]", "object")]
        [TestCase("{\"schemaVersion\":2,\"exportPreset\":\"fullHd\",\"widthPx\":1920,\"heightPx\":1080,\"lockAspectRatio\":true}", "schemaVersion")]
        [TestCase("{\"schemaVersion\":0,\"exportPreset\":\"fullHd\",\"widthPx\":1920,\"heightPx\":1080,\"lockAspectRatio\":true}", "schemaVersion")]
        [TestCase("{\"schemaVersion\":1,\"exportPreset\":\"bogus\",\"widthPx\":1920,\"heightPx\":1080,\"lockAspectRatio\":true}", "exportPreset")]
        [TestCase("{\"schemaVersion\":1,\"exportPreset\":\"custom\",\"widthPx\":0,\"heightPx\":1080,\"lockAspectRatio\":true}", "widthPx")]
        [TestCase("{\"schemaVersion\":1,\"exportPreset\":\"custom\",\"widthPx\":1920,\"heightPx\":-5,\"lockAspectRatio\":true}", "heightPx")]
        public void TryDeserialize_WhenMalformedOrUnsupported_ReturnsFalseWithSingleLineWarning(
            string rawJson,
            string expectedKeyword)
        {
            bool parsed = TilesViewerExportFramingSerializer.TryDeserialize(
                rawJson,
                out TilesViewerExportFraming? framing,
                out string? warningReason);

            Assert.IsFalse(parsed);
            Assert.IsNull(framing);
            Assert.IsFalse(string.IsNullOrWhiteSpace(warningReason));
            StringAssert.DoesNotContain("\n", warningReason);
            StringAssert.DoesNotContain("\r", warningReason);
            StringAssert.Contains(expectedKeyword, warningReason);
        }

        [Test]
        public void Normalize_ClampsCustomDimensionsAndEnforcesCanonicalPresetDimensions()
        {
            var custom = new TilesViewerExportFraming(ExportResolutionPreset.Custom, 100, 9999, false).Normalize();
            Assert.AreEqual(TilesViewerUserPrefs.MinWidthPx, custom.WidthPx);
            Assert.AreEqual(TilesViewerUserPrefs.MaxHeightPx, custom.HeightPx);

            var fullHd = new TilesViewerExportFraming(ExportResolutionPreset.FullHd, 800, 600, true).Normalize();
            Assert.AreEqual(1920, fullHd.WidthPx);
            Assert.AreEqual(1080, fullHd.HeightPx);

            var ultraHd = new TilesViewerExportFraming(ExportResolutionPreset.UltraHd, 800, 600, true).Normalize();
            Assert.AreEqual(3840, ultraHd.WidthPx);
            Assert.AreEqual(2160, ultraHd.HeightPx);
        }
    }
}
