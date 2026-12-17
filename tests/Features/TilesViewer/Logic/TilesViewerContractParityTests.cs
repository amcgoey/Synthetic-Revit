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
        [TestCase("host.requestCameraState.json")]
        [TestCase("host.setCamera.json")]
        [TestCase("host.setSun.json")]
        [TestCase("host.setSafeFrame.json")]
        [TestCase("host.captureImage.json")]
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
        [TestCase("viewer.cameraState.json")]
        [TestCase("viewer.cameraChanged.json")]
        [TestCase("viewer.captureResult.json")]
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

        [Test]
        public void SetCameraMessage_PreservePositionTrue_RoundTripsCleanly()
        {
            var message = new SetCameraMessage
            {
                RequestId = "req-cam-preserve",
                Payload = new SetCameraPayload
                {
                    Pose = new CameraPoseEnuPayload
                    {
                        PositionEnu = new EnuVec3Payload { East = 1.0, North = 2.0, Up = 3.0 },
                        ForwardEnu = new EnuVec3Payload { East = 0.0, North = 1.0, Up = 0.0 },
                        UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                    },
                    HfovDeg = 85.0,
                    VfovDeg = 52.0,
                    FovMode = ViewerCameraFovModes.Vfov,
                    Projection = ViewerCameraProjections.ThreePoint,
                    VerticalShiftRad = 0.0,
                    OrthoWidthMeters = 50.0,
                    PreservePosition = true,
                    IsProjectionOverride = true
                }
            };

            string json = TilesViewerContractSerializer.Serialize(message);
            TilesViewerIpcEnvelope? parsed = TilesViewerContractSerializer.DeserializeHostMessage(json);
            Assert.IsInstanceOf<SetCameraMessage>(parsed);
            var roundTripped = (SetCameraMessage)parsed!;
            Assert.AreEqual("req-cam-preserve", roundTripped.RequestId);
            Assert.AreEqual(85.0, roundTripped.Payload.HfovDeg, 1e-9);
            Assert.AreEqual(52.0, roundTripped.Payload.VfovDeg, 1e-9);
            Assert.AreEqual(ViewerCameraFovModes.Vfov, roundTripped.Payload.FovMode);
            Assert.AreEqual(ViewerCameraProjections.ThreePoint, roundTripped.Payload.Projection);
            Assert.AreEqual(true, roundTripped.Payload.PreservePosition);
            Assert.AreEqual(true, roundTripped.Payload.IsProjectionOverride);
        }

        [Test]
        public void SetSunMessage_ManualOverride_RoundTripsCleanly()
        {
            var message = new SetSunMessage
            {
                RequestId = "req-sun-override",
                Payload = new SetSunPayload
                {
                    IsoUtc = "2026-06-21T19:30:00Z",
                    SourceLabel = "Manual 15:30",
                    IsOverride = true
                }
            };

            string json = TilesViewerContractSerializer.Serialize(message);
            TilesViewerIpcEnvelope? parsed = TilesViewerContractSerializer.DeserializeHostMessage(json);
            Assert.IsInstanceOf<SetSunMessage>(parsed);

            var roundTripped = (SetSunMessage)parsed!;
            Assert.AreEqual("req-sun-override", roundTripped.RequestId);
            Assert.AreEqual("2026-06-21T19:30:00Z", roundTripped.Payload.IsoUtc);
            Assert.AreEqual("Manual 15:30", roundTripped.Payload.SourceLabel);
            Assert.IsTrue(roundTripped.Payload.IsOverride);
        }

        [Test]
        public void RequestCameraStateAndCameraState_RoundTripPreservingTopLevelRequestId()
        {
            var request = new RequestCameraStateMessage
            {
                RequestId = "req-capture-99"
            };
            string reqJson = TilesViewerContractSerializer.Serialize(request);
            TilesViewerIpcEnvelope? parsedReq = TilesViewerContractSerializer.DeserializeHostMessage(reqJson);
            Assert.IsInstanceOf<RequestCameraStateMessage>(parsedReq);
            Assert.AreEqual("req-capture-99", parsedReq!.RequestId);

            var response = new CameraStateMessage
            {
                RequestId = "req-capture-99",
                Payload = new CameraStatePayload
                {
                    Pose = new CameraPoseEnuPayload
                    {
                        PositionEnu = new EnuVec3Payload { East = 10.5, North = -20.25, Up = 5.0 },
                        ForwardEnu = new EnuVec3Payload { East = 0.0, North = 1.0, Up = 0.0 },
                        UpEnu = new EnuVec3Payload { East = 0.0, North = 0.0, Up = 1.0 }
                    },
                    HfovDeg = 72.0,
                    VfovDeg = 44.5,
                    Projection = ViewerCameraProjections.TwoPoint,
                    VerticalShiftRad = 0.18,
                    OrthoWidthMeters = 62.5
                }
            };
            string respJson = TilesViewerContractSerializer.Serialize(response);
            TilesViewerIpcEnvelope? parsedResp = TilesViewerContractSerializer.DeserializeViewerMessage(respJson);
            Assert.IsInstanceOf<CameraStateMessage>(parsedResp);
            var typedResp = (CameraStateMessage)parsedResp!;
            Assert.AreEqual("req-capture-99", typedResp.RequestId);
            Assert.AreEqual(72.0, typedResp.Payload.HfovDeg, 1e-9);
            Assert.AreEqual(44.5, typedResp.Payload.VfovDeg, 1e-9);
            Assert.AreEqual(ViewerCameraProjections.TwoPoint, typedResp.Payload.Projection);
            Assert.AreEqual(0.18, typedResp.Payload.VerticalShiftRad, 1e-9);
            Assert.AreEqual(62.5, typedResp.Payload.OrthoWidthMeters, 1e-9);
        }

        [Test]
        public void CaptureResult_ExceedingMaxBase64Length_ThrowsInvalidOperationException()
        {
            string oversized = new string('A', TilesViewerContractSerializer.MaxCaptureBase64Length + 1);
            string json = "{\"schemaVersion\":1,\"type\":\"captureResult\",\"requestId\":\"req-big\",\"payload\":{\"pngBase64\":\"" +
                          oversized +
                          "\",\"widthPx\":1920,\"heightPx\":1080,\"tilesTimedOut\":false,\"tilesDegraded\":false,\"attributionText\":\"Map data © Google\"}}";

            Assert.Throws<InvalidOperationException>(() =>
                TilesViewerContractSerializer.DeserializeViewerMessage(json));
        }
    }
}
