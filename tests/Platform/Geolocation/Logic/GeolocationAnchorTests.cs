using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Platform.Geolocation;

namespace SyntheticTests.Platform.Geolocation
{
    [TestFixture]
    [UnitTest]
    public class GeolocationAnchorTests
    {
        [Test]
        public void Serialize_AndDeserialize_RoundTripsAllFieldsIncludingLotBoundariesProvenanceAndBaseline()
        {
            var anchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 37.7749295,
                LongitudeDegrees = -122.4194155,
                AnchorSharedEastFeet = 1234.5,
                AnchorSharedNorthFeet = 6789.25,
                TrueNorthAngleDegrees = 14.75,
                HeadingOverrideDegrees = -2.5,
                GridConvergenceDegrees = 1.25,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Level 1",
                ReferenceLevelInternalZFeet = 10.5,
                GroundElevationAslMeters = 42.25,
                VerticalNudgeMeters = -0.35,
                NeedsRefinement = true,
                Provenance = "NativeSiteLocation",
                SourceModelTitle = "SiteModel.rvt",
                SourceDocumentUniqueId = "doc-guid-1234",
                SavedUtc = new DateTime(2026, 12, 16, 1, 30, 0, DateTimeKind.Utc),
                LotBoundaries = new[]
                {
                    new LotBoundaryPolygon
                    {
                        Id = "lot-1",
                        Name = "Main Parcel",
                        Vertices = new[]
                        {
                            new LotBoundaryVertex(0.0, 0.0),
                            new LotBoundaryVertex(100.0, 0.0),
                            new LotBoundaryVertex(100.0, 80.0),
                            new LotBoundaryVertex(0.0, 80.0)
                        }
                    }
                },
                NativeBaseline = new NativeRevitBaseline
                {
                    LatitudeDegrees = 37.7749,
                    LongitudeDegrees = -122.4194,
                    TrueNorthAngleDegrees = 14.75,
                    SurveyPointSharedEastFeet = 1234.5,
                    SurveyPointSharedNorthFeet = 6789.25,
                    SurveyPointSharedElevationFeet = 0.0,
                    InternalOriginSharedEastFeet = 10.0,
                    InternalOriginSharedNorthFeet = 20.0,
                    InternalOriginSharedElevationFeet = 0.0,
                    GeoCoordinateSystemId = "EPSG:2227"
                }
            };

            string json = GeolocationAnchorSerializer.Serialize(anchor);
            GeolocationAnchorParseResult parsed = GeolocationAnchorSerializer.Deserialize(json);

            Assert.AreEqual(GeolocationStorageState.Valid, parsed.State);
            Assert.IsNotNull(parsed.Anchor);
            GeolocationAnchor roundTripped = parsed.Anchor!;
            Assert.AreEqual(1, roundTripped.SchemaVersion);
            Assert.AreEqual(37.7749295, roundTripped.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4194155, roundTripped.LongitudeDegrees, 1e-9);
            Assert.AreEqual(1234.5, roundTripped.AnchorSharedEastFeet, 1e-9);
            Assert.AreEqual(6789.25, roundTripped.AnchorSharedNorthFeet, 1e-9);
            Assert.AreEqual(14.75, roundTripped.TrueNorthAngleDegrees, 1e-9);
            Assert.AreEqual(-2.5, roundTripped.HeadingOverrideDegrees);
            Assert.AreEqual(1.25, roundTripped.GridConvergenceDegrees);
            Assert.AreEqual(VerticalDatumMode.LocalReference, roundTripped.VerticalDatumMode);
            Assert.AreEqual("Level 1", roundTripped.ReferenceLevelName);
            Assert.AreEqual(10.5, roundTripped.ReferenceLevelInternalZFeet, 1e-9);
            Assert.AreEqual(42.25, roundTripped.GroundElevationAslMeters, 1e-9);
            Assert.AreEqual(-0.35, roundTripped.VerticalNudgeMeters, 1e-9);
            Assert.IsTrue(roundTripped.NeedsRefinement);
            Assert.AreEqual("NativeSiteLocation", roundTripped.Provenance);
            Assert.AreEqual("SiteModel.rvt", roundTripped.SourceModelTitle);
            Assert.AreEqual("doc-guid-1234", roundTripped.SourceDocumentUniqueId);
            Assert.AreEqual(new DateTime(2026, 12, 16, 1, 30, 0, DateTimeKind.Utc), roundTripped.SavedUtc);

            Assert.AreEqual(1, roundTripped.LotBoundaries.Count);
            Assert.AreEqual("lot-1", roundTripped.LotBoundaries[0].Id);
            Assert.AreEqual("Main Parcel", roundTripped.LotBoundaries[0].Name);
            Assert.AreEqual(4, roundTripped.LotBoundaries[0].Vertices.Count);
            Assert.AreEqual(100.0, roundTripped.LotBoundaries[0].Vertices[1].EastFeet, 1e-9);

            Assert.IsNotNull(roundTripped.NativeBaseline);
            Assert.AreEqual("EPSG:2227", roundTripped.NativeBaseline!.GeoCoordinateSystemId);
            Assert.AreEqual(10.0, roundTripped.NativeBaseline.InternalOriginSharedEastFeet, 1e-9);
        }

        [Test]
        public void Deserialize_WithCorruptJson_ReturnsCorruptAnchorResult()
        {
            GeolocationAnchorParseResult parsed = GeolocationAnchorSerializer.Deserialize("{ not valid json");

            Assert.AreEqual(GeolocationStorageState.CorruptAnchor, parsed.State);
            Assert.IsNull(parsed.Anchor);
            Assert.IsNotEmpty(parsed.ErrorMessage);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void Deserialize_WithEmptyOrNullJson_ReturnsCorruptAnchorResult(string? json)
        {
            GeolocationAnchorParseResult parsed = GeolocationAnchorSerializer.Deserialize(json);

            Assert.AreEqual(GeolocationStorageState.CorruptAnchor, parsed.State);
            Assert.IsNull(parsed.Anchor);
        }

        [Test]
        public void Deserialize_WithNewerSchemaVersion_ReturnsNewerSchemaVersionResult()
        {
            string futureJson = "{\"SchemaVersion\":2,\"LatitudeDegrees\":45.0,\"LongitudeDegrees\":-93.0}";

            GeolocationAnchorParseResult parsed = GeolocationAnchorSerializer.Deserialize(futureJson);

            Assert.AreEqual(GeolocationStorageState.NewerSchemaVersion, parsed.State);
            Assert.AreEqual(2, parsed.SchemaVersion);
            Assert.IsNull(parsed.Anchor);
        }

        [Test]
        public void Serialize_WithoutLotBoundaries_PreservesEmptyNonNullList()
        {
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060
            };

            string json = GeolocationAnchorSerializer.Serialize(anchor);
            GeolocationAnchorParseResult parsed = GeolocationAnchorSerializer.Deserialize(json);

            Assert.AreEqual(GeolocationStorageState.Valid, parsed.State);
            Assert.IsNotNull(parsed.Anchor);
            Assert.IsNotNull(parsed.Anchor!.LotBoundaries);
            Assert.AreEqual(0, parsed.Anchor.LotBoundaries.Count);
            Assert.IsNull(parsed.Anchor.HeadingOverrideDegrees);
            Assert.IsNull(parsed.Anchor.GridConvergenceDegrees);
            Assert.IsNull(parsed.Anchor.Provenance);
        }

        [Test]
        public void Clone_DeepCopiesAllFieldsLotBoundariesAndNativeBaseline()
        {
            var original = new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                HeadingOverrideDegrees = 3.5,
                GridConvergenceDegrees = -0.75,
                Provenance = "Acquired",
                LotBoundaries = new[]
                {
                    new LotBoundaryPolygon
                    {
                        Id = "lot-1",
                        Name = "Parcel",
                        Vertices = new[] { new LotBoundaryVertex(10.0, 20.0) }
                    }
                },
                NativeBaseline = new NativeRevitBaseline { ActiveSiteName = "Internal" }
            };

            GeolocationAnchor clone = original.Clone();
            clone.LotBoundaries[0].Vertices[0].EastFeet = 999.0;
            clone.NativeBaseline!.ActiveSiteName = "Mutated";

            Assert.AreEqual(3.5, clone.HeadingOverrideDegrees);
            Assert.AreEqual(-0.75, clone.GridConvergenceDegrees);
            Assert.AreEqual("Acquired", clone.Provenance);
            Assert.AreEqual(10.0, original.LotBoundaries[0].Vertices[0].EastFeet, 1e-9);
            Assert.AreEqual("Internal", original.NativeBaseline!.ActiveSiteName);
        }

        [Test]
        public void LotBoundariesEnabled_AndPolygonIsEnabled_DefaultTrueWhenOmitted_AndRoundTripExplicitFalseAndClone()
        {
            const string legacyJson = @"{
  ""SchemaVersion"": 1,
  ""LatitudeDegrees"": 42.3601,
  ""LongitudeDegrees"": -71.0589,
  ""LotBoundaries"": [
    {
      ""Id"": ""lot-legacy"",
      ""Name"": ""Legacy Parcel"",
      ""Vertices"": [
        { ""EastFeet"": 0.0, ""NorthFeet"": 0.0 },
        { ""EastFeet"": 50.0, ""NorthFeet"": 0.0 },
        { ""EastFeet"": 50.0, ""NorthFeet"": 50.0 }
      ]
    }
  ]
}";

            GeolocationAnchorParseResult legacyParsed = GeolocationAnchorSerializer.Deserialize(legacyJson);
            Assert.AreEqual(GeolocationStorageState.Valid, legacyParsed.State);
            Assert.IsTrue(legacyParsed.Anchor!.LotBoundariesEnabled);
            Assert.IsTrue(legacyParsed.Anchor.LotBoundaries[0].IsEnabled);

            legacyParsed.Anchor.LotBoundariesEnabled = false;
            legacyParsed.Anchor.LotBoundaries[0].IsEnabled = false;

            GeolocationAnchor cloned = legacyParsed.Anchor.Clone();
            Assert.IsFalse(cloned.LotBoundariesEnabled);
            Assert.IsFalse(cloned.LotBoundaries[0].IsEnabled);

            string serialized = GeolocationAnchorSerializer.Serialize(cloned);
            GeolocationAnchorParseResult roundTripped = GeolocationAnchorSerializer.Deserialize(serialized);
            Assert.AreEqual(GeolocationStorageState.Valid, roundTripped.State);
            Assert.IsFalse(roundTripped.Anchor!.LotBoundariesEnabled);
            Assert.IsFalse(roundTripped.Anchor.LotBoundaries[0].IsEnabled);
        }
    }
}
