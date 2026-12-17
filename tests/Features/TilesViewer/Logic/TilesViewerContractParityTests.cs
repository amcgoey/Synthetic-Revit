using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Contracts;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class TilesViewerContractParityTests
    {
        private static string FixturesDir => Path.Combine(
            TestPathHelper.GetProjectRoot(),
            "web",
            "3d-tiles-viewer",
            "contracts",
            "fixtures");

        [TestCase("host.init.json")]
        [TestCase("host.loadModel.json")]
        [TestCase("host.updatePlacement.json")]
        [TestCase("host.flyToModel.json")]
        [TestCase("host.setInteractionMode.json")]
        [TestCase("host.setLotBoundaries.json")]
        [TestCase("host.setPlanView.json")]
        [TestCase("host.resetNorth.json")]
        public void HostMessages_RoundTrip_MatchesGoldenFixture(string fileName)
        {
            string json = File.ReadAllText(Path.Combine(FixturesDir, fileName));
            TilesViewerIpcEnvelope? parsed = TilesViewerContractSerializer.DeserializeHostMessage(json);
            Assert.IsNotNull(parsed);

            string reserialized = TilesViewerContractSerializer.Serialize(parsed!);
            JToken expectedToken = JToken.Parse(json);
            JToken actualToken = JToken.Parse(reserialized);
            Assert.IsTrue(
                JToken.DeepEquals(expectedToken, actualToken),
                $"Round-trip mismatch for {fileName}.\nExpected:\n{expectedToken}\nActual:\n{actualToken}");
        }

        [TestCase("viewer.ready.json")]
        [TestCase("viewer.initialized.json")]
        [TestCase("viewer.interactionModeChanged.json")]
        [TestCase("viewer.tilesStatus.loading.json")]
        [TestCase("viewer.tilesStatus.loaded.json")]
        [TestCase("viewer.tilesStatus.error.json")]
        [TestCase("viewer.error.json")]
        [TestCase("viewer.log.json")]
        [TestCase("viewer.lotBoundaryDrawn.json")]
        [TestCase("viewer.modelMoved.json")]
        [TestCase("viewer.streetGradePicked.json")]
        public void ViewerMessages_DeserializeAndRoundTrip_MatchesGoldenFixture(string fileName)
        {
            string json = File.ReadAllText(Path.Combine(FixturesDir, fileName));
            TilesViewerIpcEnvelope? parsed = TilesViewerContractSerializer.DeserializeViewerMessage(json);
            Assert.IsNotNull(parsed);

            string reserialized = TilesViewerContractSerializer.Serialize(parsed!);
            JToken expectedToken = JToken.Parse(json);
            JToken actualToken = JToken.Parse(reserialized);
            Assert.IsTrue(
                JToken.DeepEquals(expectedToken, actualToken),
                $"Round-trip mismatch for {fileName}.\nExpected:\n{expectedToken}\nActual:\n{actualToken}");
        }

        [Test]
        public void UpdatePlacementMessage_WithBundledLotBoundaries_RoundTripsCleanly()
        {
            var message = new UpdatePlacementMessage
            {
                RequestId = "req-bundled-1",
                Payload = new UpdatePlacementPayload
                {
                    Placement = new ModelPlacementPayload
                    {
                        Origin = new GeoOriginPayload
                        {
                            LatDeg = 42.3601,
                            LonDeg = -71.0589,
                            EllipsoidHeightMeters = 10.0
                        },
                        InternalToEnuYawRad = 0.25,
                        OriginOffsetEnuMeters = new EnuOffsetMetersPayload { East = 0, North = 0, Up = 0 }
                    },
                    FlyTo = false,
                    LotBoundaries = new SetLotBoundariesPayload
                    {
                        Enabled = true,
                        Polygons = new[]
                        {
                            new LotBoundaryPolygonPayload
                            {
                                Id = "lot-1",
                                Name = "Parcel A",
                                Enabled = true,
                                VerticesEnu = new[]
                                {
                                    new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                                    new EnuPoint2DPayload { East = 10.0, North = 0.0 },
                                    new EnuPoint2DPayload { East = 10.0, North = 10.0 }
                                }
                            }
                        }
                    }
                }
            };

            string json = TilesViewerContractSerializer.Serialize(message);
            TilesViewerIpcEnvelope? parsed = TilesViewerContractSerializer.DeserializeHostMessage(json);
            Assert.IsInstanceOf<UpdatePlacementMessage>(parsed);

            var roundTripped = (UpdatePlacementMessage)parsed!;
            Assert.IsNotNull(roundTripped.Payload.LotBoundaries);
            Assert.IsTrue(roundTripped.Payload.LotBoundaries!.Enabled);
            Assert.AreEqual(1, roundTripped.Payload.LotBoundaries.Polygons.Count);
            Assert.AreEqual("lot-1", roundTripped.Payload.LotBoundaries.Polygons[0].Id);
            Assert.AreEqual(3, roundTripped.Payload.LotBoundaries.Polygons[0].VerticesEnu.Count);
        }

        [Test]
        public void PickStreetGradeInteractionMode_RoundTripsCleanly()
        {
            const string json = "{\"schemaVersion\":1,\"type\":\"setInteractionMode\",\"payload\":{\"mode\":\"pickStreetGrade\"}}";
            TilesViewerIpcEnvelope? parsed = TilesViewerContractSerializer.DeserializeHostMessage(json);
            Assert.IsInstanceOf<SetInteractionModeMessage>(parsed);
            Assert.AreEqual(ViewerInteractionModes.PickStreetGrade, ((SetInteractionModeMessage)parsed!).Payload.Mode);
        }
    }
}
