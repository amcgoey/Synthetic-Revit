using System;
using Microsoft.Win32;
using NUnit.Framework;
using Synthetic.Installer.CustomActions;

namespace Synthetic.Installer.CustomActions.Tests
{
    [TestFixture]
    public class GoogleMapsRegistryServiceTests
    {
        private string _testRootSubKey = string.Empty;
        private string _testGoogleMapsSubKey = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _testRootSubKey = @"Software\SyntheticCaGoogleMapsTest_" + Guid.NewGuid().ToString("N");
            _testGoogleMapsSubKey = _testRootSubKey + @"\GoogleMaps";
        }

        [TearDown]
        public void TearDown()
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            baseKey.DeleteSubKeyTree(_testRootSubKey, throwOnMissingSubKey: false);
        }

        [Test]
        public void WriteApiKey_ValidKey_WritesTrimmedValueTo64BitRegistry()
        {
            var written = GoogleMapsRegistryService.WriteApiKey(
                "  AIzaSyTestKey123  ",
                RegistryHive.CurrentUser,
                _testGoogleMapsSubKey);

            Assert.That(written, Is.True);

            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(_testGoogleMapsSubKey, writable: false);
            Assert.That(key, Is.Not.Null);
            Assert.That(key!.GetValue("ApiKey"), Is.EqualTo("AIzaSyTestKey123"));
            Assert.That(key.GetValueKind("ApiKey"), Is.EqualTo(RegistryValueKind.String));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   \t\r\n  ")]
        public void WriteApiKey_EmptyOrWhitespace_ReturnsFalseAndPreservesExistingKeyAndGuardrails(string? blankInput)
        {
            using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            using (var existing = baseKey.CreateSubKey(_testGoogleMapsSubKey, writable: true)!)
            {
                existing.SetValue("ApiKey", "ExistingKey", RegistryValueKind.String);
                existing.SetValue("TileCacheMaxMb", 2800, RegistryValueKind.DWord);
            }

            var written = GoogleMapsRegistryService.WriteApiKey(
                blankInput,
                RegistryHive.CurrentUser,
                _testGoogleMapsSubKey);

            Assert.That(written, Is.False);

            using var verifyBase = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = verifyBase.OpenSubKey(_testGoogleMapsSubKey, writable: false);
            Assert.That(key, Is.Not.Null);
            Assert.That(key!.GetValue("ApiKey"), Is.EqualTo("ExistingKey"));
            Assert.That(key.GetValue("TileCacheMaxMb"), Is.EqualTo(2800));
        }

        [Test]
        public void WriteApiKey_NewKey_RotatesApiKeyAndPreservesGuardrails()
        {
            using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            using (var existing = baseKey.CreateSubKey(_testGoogleMapsSubKey, writable: true)!)
            {
                existing.SetValue("ApiKey", "OldKey", RegistryValueKind.String);
                existing.SetValue("TileCacheMaxMb", 2048, RegistryValueKind.DWord);
                existing.SetValue("MaxGeocodingRequestsPerSession", 25, RegistryValueKind.DWord);
            }

            var written = GoogleMapsRegistryService.WriteApiKey(
                "RotatedKey",
                RegistryHive.CurrentUser,
                _testGoogleMapsSubKey);

            Assert.That(written, Is.True);

            using var verifyBase = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = verifyBase.OpenSubKey(_testGoogleMapsSubKey, writable: false);
            Assert.That(key, Is.Not.Null);
            Assert.That(key!.GetValue("ApiKey"), Is.EqualTo("RotatedKey"));
            Assert.That(key.GetValue("TileCacheMaxMb"), Is.EqualTo(2048));
            Assert.That(key.GetValue("MaxGeocodingRequestsPerSession"), Is.EqualTo(25));
        }

        [Test]
        public void RemoveGoogleMapsKey_DeletesGoogleMapsSubKeyCleanly()
        {
            GoogleMapsRegistryService.WriteApiKey("KeyToRemove", RegistryHive.CurrentUser, _testGoogleMapsSubKey);

            GoogleMapsRegistryService.RemoveGoogleMapsKey(RegistryHive.CurrentUser, _testGoogleMapsSubKey);

            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(_testGoogleMapsSubKey, writable: false);
            Assert.That(key, Is.Null);
        }

        [Test]
        public void RemoveGoogleMapsKey_WhenMissing_DoesNotThrow()
        {
            Assert.DoesNotThrow(() =>
                GoogleMapsRegistryService.RemoveGoogleMapsKey(RegistryHive.CurrentUser, _testGoogleMapsSubKey));
        }
    }
}
