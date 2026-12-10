using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.ViewModels;
using Synthetic.Features.Worksets.Views;
using Synthetic.Platform.Host;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.Worksets
{
    /// <summary>
    /// Live Revit STA smoke test verifying WPF theme and binding cleanliness for <see cref="WorksetWizardWindow"/>.
    /// </summary>
    [TestFixture]
    [RevitSmokeTest]
    public class WorksetsSmokeRevitTests
    {
        private sealed class EmptyWorkbookReader : IWorksetWorkbookReader
        {
            public WorksetWorkbookReadResult ReadWorksheet(string filePath, string? worksheetName, CancellationToken cancellationToken = default)
            {
                return WorksetWorkbookReadResult.Success(
                    new[] { "Worksets" },
                    new IReadOnlyList<object>[]
                    {
                        new object[] { "Shared Levels and Grids", "True", "", "Datum" }
                    });
            }

            public Task<WorksetWorkbookReadResult> ReadWorksheetAsync(string filePath, string? worksheetName, CancellationToken cancellationToken = default)
            {
                return Task.FromResult(ReadWorksheet(filePath, worksheetName, cancellationToken));
            }
        }

        private UIApplication? _uiapp;
        private int _initialDocCount;

        [OneTimeSetUp]
        public void Setup(UIApplication uiapp)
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
                    "WorksetsSmokeRevitTests leaked open Revit document(s).");
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void WorksetWizardWindow_ConstructsShowsAndBinds_WithoutIOExceptionOrBindingErrors(bool isDashboardMode)
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            IntPtr ownerHandle = _uiapp!.MainWindowHandle;

            var context = new WorksetWizardSourceContext(
                WorksetSourceCardDescriptor.Ready(
                    WorksetWorkbookSourceKind.FirmwideStandard,
                    "Firmwide Standard",
                    "SyntheticWorksets.xlsx",
                    null,
                    @"C:\Firmwide\SyntheticWorksets.xlsx"),
                WorksetSourceCardDescriptor.Unavailable(
                    WorksetWorkbookSourceKind.ProjectFolder,
                    "Project Folder",
                    WorksetSourceStatus.Unsaved,
                    "Unsaved",
                    "Requires saved project"),
                WorksetSourceCardDescriptor.Unselected(
                    WorksetWorkbookSourceKind.CustomLocation,
                    "Custom Location"));

            using (var harness = new WpfBindingSmokeHarness())
            {
                var vm = new WorksetWizardViewModel(
                    new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                    context,
                    new FakeFileDialogService(),
                    new EmptyWorkbookReader(),
                    isDashboardMode: isDashboardMode);

                WpfBindingSmokeHarness.ExerciseWindow(
                    new WorksetWizardWindow(ownerHandle) { DataContext = vm },
                    clearDataContextOnClose: true);
                harness.AssertNoBindingErrors($"WorksetWizardWindow (Dashboard={isDashboardMode})");
            }
        }

        [Test]
        public void WorksetsImportWindow_ConstructsShowsAndBinds_WithoutIOExceptionOrBindingErrors()
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            IntPtr ownerHandle = _uiapp!.MainWindowHandle;

            using (var harness = new WpfBindingSmokeHarness())
            {
                var vm = new WorksetsImportViewModel(
                    new[]
                    {
                        new WorksetModel("A-Walls", true, "Wall", "Wall elements"),
                        new WorksetModel("A-Doors", false)
                    },
                    "Architecture",
                    "SyntheticWorksets.xlsx");

                WpfBindingSmokeHarness.ExerciseWindow(
                    new WorksetsImportWindow(ownerHandle) { DataContext = vm },
                    clearDataContextOnClose: true);
                harness.AssertNoBindingErrors("WorksetsImportWindow");
            }
        }
    }
}
