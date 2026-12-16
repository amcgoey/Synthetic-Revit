using NUnit.Framework;
using Synthetic.Platform.GoogleMaps;

namespace SyntheticTests.Platform.GoogleMaps
{
    [TestFixture]
    [UnitTest]
    public class SecretRedactorTests
    {
        [Test]
        public void Redact_ScrubsQueryKeyParametersCaseInsensitivelyAndPreservesOtherParams()
        {
            const string input = "GET https://tile.googleapis.com/v1/3dtiles/root.json?key=AIzaSySecret123&session=abc&KEY=AnotherSecret#frag failed with 403";

            string redacted = SecretRedactor.Redact(input);

            Assert.AreEqual(
                "GET https://tile.googleapis.com/v1/3dtiles/root.json?key=REDACTED&session=abc&key=REDACTED#frag failed with 403",
                redacted);
        }

        [Test]
        public void Redact_ScrubsActiveApiKeyLiteralAcrossMessagesAndHandlesNullOrEmpty()
        {
            const string activeKey = "AIzaSyLiveKey-987654321";
            string input = $"[DISPATCH_FAULT] Request failed for key {activeKey} on https://maps.googleapis.com/maps/api/geocode/json?address=Boston&key={activeKey}";

            string redacted = SecretRedactor.Redact(input, activeKey);

            Assert.IsFalse(redacted.Contains(activeKey));
            Assert.IsTrue(redacted.Contains("REDACTED"));
            Assert.IsTrue(redacted.Contains("?address=Boston&key=REDACTED"));
            Assert.AreEqual(string.Empty, SecretRedactor.Redact(null, activeKey));
            Assert.AreEqual(string.Empty, SecretRedactor.Redact(string.Empty, activeKey));
        }

        [Test]
        public void Redact_IgnoresWhitespaceSecretsAndDoesNotMatchPartialWordsLikeMonkey()
        {
            const string input = "monkey=123&api_key=keepme&session=ok";

            string redacted = SecretRedactor.Redact(input, null, "   ");

            Assert.AreEqual(input, redacted);
        }
    }
}
