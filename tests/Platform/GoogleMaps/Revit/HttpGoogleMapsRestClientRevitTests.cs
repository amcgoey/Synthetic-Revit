using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Platform.GoogleMaps;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.GoogleMaps
{
    [TestFixture]
    [RevitSmokeTest]
    public class HttpGoogleMapsRestClientRevitTests
    {
        private sealed class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

            public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
            {
                _handler = handler;
            }

            public Uri? LastRequestUri { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                LastRequestUri = request.RequestUri;
                return _handler(request, cancellationToken);
            }
        }

        [OneTimeSetUp]
        public void Setup(UIApplication uiapp)
        {
            TestWorkerJournalMarker.EnsureWritten(uiapp);
        }

        [Test]
        public void GeocodeAndElevation_ParseResponsesViaProtocolWithInjectableHandler()
        {
            const string geocodeJson = @"{ ""status"": ""OK"", ""results"": [{ ""formatted_address"": ""Boston, MA"", ""geometry"": { ""location"": { ""lat"": 42.36, ""lng"": -71.06 } } }] }";
            const string elevationJson = @"{ ""status"": ""OK"", ""results"": [{ ""elevation"": 8.25, ""resolution"": 4.77 }] }";

            var handler = new StubHttpMessageHandler((req, _) =>
            {
                string json = req.RequestUri!.AbsolutePath.Contains("geocode") ? geocodeJson : elevationJson;
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                return Task.FromResult(resp);
            });

            var client = new HttpGoogleMapsRestClient(handler);

            GoogleMapsGeocodeOutcome geo = client.GeocodeAddressAsync("Boston, MA", "AIzaTestKey").GetAwaiter().GetResult();
            Assert.IsTrue(geo.IsSuccess);
            Assert.AreEqual("Boston, MA", geo.Candidates[0].FormattedAddress);

            GoogleMapsElevationOutcome elev = client.GetElevationAsync(42.36, -71.06, "AIzaTestKey").GetAwaiter().GetResult();
            Assert.IsTrue(elev.IsSuccess);
            Assert.AreEqual(8.25, elev.ElevationMeters!.Value, 1e-6);
        }

        [Test]
        public void TransportException_ReturnsOfflineOrTimeoutAndRedactsApiKey()
        {
            const string secret = "AIzaHttpTransportSecret";
            var handler = new StubHttpMessageHandler((req, _) =>
                throw new HttpRequestException($"Connection failed for {req.RequestUri}"));

            var client = new HttpGoogleMapsRestClient(handler);
            GoogleMapsGeocodeOutcome outcome = client.GeocodeAddressAsync("Boston, MA", secret).GetAwaiter().GetResult();

            Assert.IsFalse(outcome.IsSuccess);
            Assert.AreEqual(GoogleMapsApiErrorKind.OfflineOrTimeout, outcome.ErrorKind);
            Assert.IsFalse(outcome.ErrorMessage.Contains(secret));
            Assert.IsTrue(outcome.ErrorMessage.Contains("REDACTED"));
        }

        [Test]
        public void WorkstationGoogleMapsServices_SharedQuotaGuard_IsInitialized()
        {
            Assert.IsNotNull(WorkstationGoogleMapsServices.SharedQuotaGuard);
        }
    }
}
