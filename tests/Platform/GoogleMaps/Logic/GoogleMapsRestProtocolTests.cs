using NUnit.Framework;
using Synthetic.Platform.GoogleMaps;

namespace SyntheticTests.Platform.GoogleMaps
{
    [TestFixture]
    [UnitTest]
    public class GoogleMapsRestProtocolTests
    {
        [Test]
        public void BuildGeocodeUrl_EncodesAddressAndApiKey()
        {
            string url = GoogleMapsRestProtocol.BuildGeocodeUrl("1600 Amphitheatre Pkwy, Mountain View, CA", "AIzaKey+123&x=1");

            Assert.AreEqual(
                "https://maps.googleapis.com/maps/api/geocode/json?address=1600%20Amphitheatre%20Pkwy%2C%20Mountain%20View%2C%20CA&key=AIzaKey%2B123%26x%3D1",
                url);
        }

        [Test]
        public void BuildElevationUrl_FormatsInvariantCoordinatesAndEncodesApiKey()
        {
            string url = GoogleMapsRestProtocol.BuildElevationUrl(42.360081, -71.058884, "AIzaKey123");

            Assert.AreEqual(
                "https://maps.googleapis.com/maps/api/elevation/json?locations=42.360081%2C-71.058884&key=AIzaKey123",
                url);
        }

        [Test]
        public void ParseGeocodeResponse_ReturnsCandidatesWhenOk()
        {
            const string json = @"{
                ""status"": ""OK"",
                ""results"": [
                    {
                        ""formatted_address"": ""1600 Amphitheatre Pkwy, Mountain View, CA 94043, USA"",
                        ""place_id"": ""ChIJ2eUgeAK6j4ARbn5u_wAGqWA"",
                        ""geometry"": {
                            ""location"": { ""lat"": 37.4224764, ""lng"": -122.0842499 }
                        }
                    },
                    {
                        ""formatted_address"": ""1600 Amphitheatre Pkwy, Mountain View, CA, USA"",
                        ""geometry"": {
                            ""location"": { ""lat"": 37.4220, ""lng"": -122.0841 }
                        }
                    }
                ]
            }";

            GoogleMapsGeocodeOutcome outcome = GoogleMapsRestProtocol.ParseGeocodeResponse(200, json, "AIzaSecret");

            Assert.IsTrue(outcome.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.None, outcome.ErrorKind);
            Assert.AreEqual(2, outcome.Candidates.Count);
            Assert.AreEqual("1600 Amphitheatre Pkwy, Mountain View, CA 94043, USA", outcome.Candidates[0].FormattedAddress);
            Assert.AreEqual(37.4224764, outcome.Candidates[0].LatitudeDegrees, 1e-7);
            Assert.AreEqual(-122.0842499, outcome.Candidates[0].LongitudeDegrees, 1e-7);
            Assert.AreEqual("ChIJ2eUgeAK6j4ARbn5u_wAGqWA", outcome.Candidates[0].PlaceId);
            Assert.AreEqual(string.Empty, outcome.Candidates[1].PlaceId);
        }

        [TestCase("ZERO_RESULTS", GoogleMapsApiErrorKind.ZeroResults)]
        [TestCase("REQUEST_DENIED", GoogleMapsApiErrorKind.RequestDenied)]
        [TestCase("OVER_QUERY_LIMIT", GoogleMapsApiErrorKind.OverQueryLimit)]
        [TestCase("OVER_DAILY_LIMIT", GoogleMapsApiErrorKind.OverQueryLimit)]
        [TestCase("INVALID_REQUEST", GoogleMapsApiErrorKind.UnexpectedError)]
        [TestCase("UNKNOWN_ERROR", GoogleMapsApiErrorKind.OfflineOrTimeout)]
        public void ParseGeocodeResponse_MapsGoogleApiStatusesAndRedactsErrorMessage(
            string apiStatus,
            GoogleMapsApiErrorKind expectedKind)
        {
            const string secret = "AIzaLiveSecret999";
            string json = $@"{{
                ""status"": ""{apiStatus}"",
                ""error_message"": ""The provided API key {secret} at ?key={secret} is invalid.""
            }}";

            GoogleMapsGeocodeOutcome outcome = GoogleMapsRestProtocol.ParseGeocodeResponse(200, json, secret);

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(expectedKind, outcome.ErrorKind);
            Assert.AreEqual(0, outcome.Candidates.Count);
            Assert.IsFalse(outcome.ErrorMessage.Contains(secret));
            Assert.IsTrue(outcome.ErrorMessage.Contains("REDACTED"));
        }

        [TestCase(403, GoogleMapsApiErrorKind.RequestDenied)]
        [TestCase(429, GoogleMapsApiErrorKind.OverQueryLimit)]
        [TestCase(408, GoogleMapsApiErrorKind.OfflineOrTimeout)]
        [TestCase(503, GoogleMapsApiErrorKind.OfflineOrTimeout)]
        [TestCase(400, GoogleMapsApiErrorKind.UnexpectedError)]
        public void ParseGeocodeResponse_MapsHttpFailureWhenBodyIsNotGoogleJson(
            int httpStatus,
            GoogleMapsApiErrorKind expectedKind)
        {
            const string secret = "AIzaHttpSecret";
            GoogleMapsGeocodeOutcome outcome = GoogleMapsRestProtocol.ParseGeocodeResponse(
                httpStatus,
                $"Gateway error for key={secret}",
                secret);

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(expectedKind, outcome.ErrorKind);
            Assert.IsFalse(outcome.ErrorMessage.Contains(secret));
        }

        [Test]
        public void ParseGeocodeResponse_ReturnsUnexpectedErrorOnMalformedJson()
        {
            GoogleMapsGeocodeOutcome outcome = GoogleMapsRestProtocol.ParseGeocodeResponse(200, "{not-valid-json", "AIzaKey");

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.UnexpectedError, outcome.ErrorKind);
            Assert.IsNotEmpty(outcome.ErrorMessage);
        }

        [Test]
        public void ParseElevationResponse_ReturnsElevationAndResolutionWhenOk()
        {
            const string json = @"{
                ""status"": ""OK"",
                ""results"": [
                    {
                        ""elevation"": 12.345,
                        ""location"": { ""lat"": 42.360081, ""lng"": -71.058884 },
                        ""resolution"": 4.771975994110107
                    }
                ]
            }";

            GoogleMapsElevationOutcome outcome = GoogleMapsRestProtocol.ParseElevationResponse(200, json, "AIzaSecret");

            Assert.IsTrue(outcome.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.None, outcome.ErrorKind);
            Assert.AreEqual(12.345, outcome.ElevationMeters!.Value, 1e-6);
            Assert.AreEqual(4.771975994110107, outcome.ResolutionMeters!.Value, 1e-9);
        }

        [Test]
        public void ParseElevationResponse_MapsApiErrorAndRedactsKey()
        {
            const string secret = "AIzaElevSecret";
            string json = $@"{{
                ""status"": ""REQUEST_DENIED"",
                ""error_message"": ""Key {secret} is not authorized for Elevation API.""
            }}";

            GoogleMapsElevationOutcome outcome = GoogleMapsRestProtocol.ParseElevationResponse(200, json, secret);

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.RequestDenied, outcome.ErrorKind);
            Assert.IsNull(outcome.ElevationMeters);
            Assert.IsFalse(outcome.ErrorMessage.Contains(secret));
            Assert.IsTrue(outcome.ErrorMessage.Contains("REDACTED"));
        }

        [Test]
        public void ParseElevationResponse_ReturnsZeroResultsWhenResultsArrayEmpty()
        {
            const string json = @"{ ""status"": ""OK"", ""results"": [] }";

            GoogleMapsElevationOutcome outcome = GoogleMapsRestProtocol.ParseElevationResponse(200, json, "AIzaKey");

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.ZeroResults, outcome.ErrorKind);
        }
    }
}
