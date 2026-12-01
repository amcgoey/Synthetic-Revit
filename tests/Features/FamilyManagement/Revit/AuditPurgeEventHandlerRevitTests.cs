using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Features.FamilyManagement.Handlers;
using Synthetic.Platform.Host;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.FamilyManagement
{
    /// <summary>
    /// Live Revit smoke tests for <c>FamilyManagement</c> handlers.
    /// </summary>
    [TestFixture]
    [RevitSmokeTest]
    public class AuditPurgeEventHandlerRevitTests
    {
        private UIApplication? _uiapp;
        private int _initialDocCount;

        [OneTimeSetUp]
        public void OneTimeSetUp(UIApplication uiapp)
        {
            _uiapp = uiapp;
            HostSettingsRegistrar.EnsureRegistered();
            TestWorkerJournalMarker.EnsureWritten(uiapp);
            _initialDocCount = uiapp.Application.Documents.Size;
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            if (_uiapp?.Application != null)
            {
                Assert.AreEqual(
                    _initialDocCount,
                    _uiapp.Application.Documents.Size,
                    "AuditPurgeEventHandlerRevitTests leaked open Revit document(s).");
            }
        }

        [Test]
        public void AuditPurgeEventHandler_CanInstantiateAndHasDefaultProperties()
        {
            var handler = new AuditPurgeEventHandler();

            Assert.IsNotNull(handler);
            Assert.IsFalse(handler.Purge);
            Assert.IsFalse(handler.PurgeSchema);
            Assert.AreEqual("Audit & Purge Families Async Handler", handler.GetName());
        }
    }
}
