using System;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.Geolocation.ViewModels;
using Synthetic.Features.Geolocation.Views;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.Geolocation
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class ProjectGeolocationSmokeRevitTests : RevitIsolatedDocumentFixture
    {
        [SetUp]
        public void SetUpSuppressUi()
        {
            ProgressCoordinator.SuppressUI = true;
        }

        [TearDown]
        public void TearDownSuppressUi()
        {
            ProgressCoordinator.SuppressUI = false;
        }

        [Test]
        public void ProjectGeolocationWindow_BindsAndClosesWithZeroWpfBindingErrors()
        {
            Document doc = NewTrackedProjectDocument();
            var adapter = new RevitGeolocationAdapter(doc);
            IUserPromptService promptService = new SuppressibleUserPromptService(
                () => ProgressCoordinator.SuppressUI,
                new WindowsUserPromptService());

            var vm = new ProjectGeolocationViewModel(adapter, promptService);
            var window = new ProjectGeolocationWindow(IntPtr.Zero)
            {
                DataContext = vm
            };

            using (var harness = new WpfBindingSmokeHarness())
            {
                WpfBindingSmokeHarness.ExerciseWindow(window, clearDataContextOnClose: true);
                harness.AssertNoBindingErrors("ProjectGeolocationWindow");
            }
        }
    }
}
