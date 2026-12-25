using System;
using System.Diagnostics;
using System.Threading;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Platform.Host;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.UI
{
    /// <summary>
    /// Live Revit STA smoke tests verifying that all shared <c>Platform/UI</c> views
    /// resolve <see cref="SyntheticThemeDictionary"/> BAML resources inside <c>Revit.exe</c>
    /// without <see cref="System.IO.IOException"/> resource failures or WPF
    /// <c>BindingExpression</c> errors.
    /// </summary>
    [TestFixture]
    [RevitSmokeTest]
    public class PlatformViewsSmokeRevitTests
    {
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
                    "PlatformViewsSmokeRevitTests leaked open Revit document(s).");
            }
        }

        [Test]
        public void SharedPlatformViews_ConstructShowAndBind_WithoutThemeIOExceptionOrBindingErrors()
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            IntPtr ownerHandle = _uiapp!.MainWindowHandle;

            using (var harness = new WpfBindingSmokeHarness())
            {
                // 1. DropdownSelectionView
                var dropdownVm = new DropdownSelectionViewModel
                {
                    Title = "Smoke Dropdown",
                    Instruction = "Select an option:",
                    ItemLabel = "Option",
                    Items = new[] { "Option A", "Option B" }
                };
                WpfBindingSmokeHarness.ExerciseWindow(new DropdownSelectionView(ownerHandle) { DataContext = dropdownVm });

                // 2. ExecutionSummaryWindow (grouped DataGrid, phase timings, truncation, failures)
                var summaryVm = new ExecutionSummaryViewModel(
                    windowTitle: "Smoke Execution Summary",
                    headerTitle: "Merge Execution Summary",
                    summaryText: "Processed 1 cluster in 0.1 s.",
                    kpiCards: new[]
                    {
                        new SummaryKpiCard { Label = "Swapped", Value = 4, SemanticKind = "Success" },
                        new SummaryKpiCard { Label = "Warnings", Value = 1, SemanticKind = "Warning" },
                        new SummaryKpiCard { Label = "Errors", Value = 0, SemanticKind = "Error" }
                    },
                    rows: new[]
                    {
                        new ExecutionSummaryRow
                        {
                            GroupKey = "Cluster A",
                            Category = "Walls",
                            ItemName = "Wall-Ext-01",
                            ActionOrStatus = "Swapped",
                            Details = "101 -> 202",
                            ReferenceSummary = "Type"
                        },
                        new ExecutionSummaryRow
                        {
                            GroupKey = "Cluster A",
                            Category = "Doors",
                            ItemName = "Door-Int-01",
                            ActionOrStatus = "Warning",
                            Details = "Missing optional parameter",
                            ReferenceSummary = "Parameter"
                        }
                    },
                    phaseMetrics: new[]
                    {
                        new ExecutionPhaseMetric
                        {
                            PhaseName = "Parameters",
                            SwappedCount = 4,
                            Duration = TimeSpan.FromMilliseconds(42.5)
                        }
                    },
                    failureNotices: new[]
                    {
                        new ExecutionFailureNotice
                        {
                            Severity = "Warning",
                            ActionTaken = "Deleted",
                            ElementIdsDisplay = "101",
                            Description = "Duplicate mark."
                        }
                    },
                    truncatedItemCount: 10);
                WpfBindingSmokeHarness.ExerciseWindow(new ExecutionSummaryWindow(summaryVm, ownerHandle));

                // 3. ExportCompletionWindow (batch & single-file legacy constructor)
                var exportVm = ExportCompletionViewModel.ForBatch(
                    outputFolder: @"C:\Temp\SyntheticSmoke",
                    generatedCount: 2,
                    primaryFilePath: @"C:\Temp\SyntheticSmoke\Output.png",
                    warningNotices: new[] { "Sample smoke notice." });
                WpfBindingSmokeHarness.ExerciseWindow(new ExportCompletionWindow(exportVm, ownerHandle));

                var singleFileWindow = new ExportCompletionWindow(@"C:\Temp\SyntheticSmoke\Dot Sheet Index.xlsx", ownerHandle);
                Assert.IsNotNull(singleFileWindow.ViewModel);
                Assert.AreEqual("Open File", singleFileWindow.ViewModel.PrimaryActionLabel);
                Assert.AreEqual(@"C:\Temp\SyntheticSmoke\Dot Sheet Index.xlsx", singleFileWindow.ViewModel.DestinationPath);
                WpfBindingSmokeHarness.ExerciseWindow(singleFileWindow);

                // 3. GuardrailPromptWindow
                WpfBindingSmokeHarness.ExerciseWindow(new GuardrailPromptWindow(@"C:\Temp\SyntheticSmoke\Master.json", ownerHandle));

                // 4. ListByCheckboxView
                var listVm = new ListByCheckboxViewModel
                {
                    Title = "Smoke Checklist",
                    Instruction = "Check items:"
                };
                listVm.SetItems(new[] { "First", "Second" }, checkAll: true);
                WpfBindingSmokeHarness.ExerciseWindow(new ListByCheckboxView(ownerHandle) { DataContext = listVm });

                // 5. SelectSearchPathsView
                var searchPathsVm = new SelectSearchPathsViewModel
                {
                    Title = "Smoke Search Paths"
                };
                searchPathsVm.UserPaths.Add(new CheckableItem(@"C:\Temp\UserPath", true));
                searchPathsVm.DefaultPaths.Add(new CheckableItem(@"C:\Temp\DefaultPath", false));
                WpfBindingSmokeHarness.ExerciseWindow(new SelectSearchPathsView(ownerHandle) { DataContext = searchPathsVm });

                // 6. SharedProgressWindow
                using (var cts = new CancellationTokenSource())
                {
                    var progressVm = new SharedProgressViewModel(cts)
                    {
                        WindowTitle = "Smoke Progress",
                        MainTaskDescription = "Verifying theme & bindings...",
                        MaximumValue = 10,
                        CurrentValue = 5,
                        CurrentItemName = "Item 5"
                    };
                    var progressWindow = new SharedProgressWindow(ownerHandle, progressVm)
                    {
                        AllowProgrammaticClose = true
                    };
                    WpfBindingSmokeHarness.ExerciseWindow(progressWindow);
                }

                // 7. SingleItemSelectionWindow
                var singleVm = new SingleItemSelectionViewModel<string>(
                    new[] { "Alpha", "Beta" },
                    "Pick one item:",
                    s => s)
                {
                    Title = "Smoke Single Selection"
                };
                WpfBindingSmokeHarness.ExerciseWindow(new SingleItemSelectionWindow(ownerHandle) { DataContext = singleVm });

                // 8. TextInputPromptWindow
                WpfBindingSmokeHarness.ExerciseWindow(new TextInputPromptWindow(
                    title: "Smoke Input",
                    promptMessage: "Enter value:",
                    initialValue: "Initial",
                    parentHandle: ownerHandle));

                harness.AssertNoBindingErrors("shared Platform/UI views");
            }
        }

        [Test]
        public void RevitWindowHelper_MainWindowHandle_FallsBackToCurrentProcessAndSupportsExplicitSeed()
        {
            IntPtr original = RevitWindowHelper.MainWindowHandle;
            try
            {
                RevitWindowHelper.MainWindowHandle = IntPtr.Zero;
                Assert.AreEqual(
                    Process.GetCurrentProcess().MainWindowHandle,
                    RevitWindowHelper.MainWindowHandle,
                    "RevitWindowHelper.MainWindowHandle must fall back to the current process handle when unset.");

                Assert.IsNotNull(_uiapp);
                RevitWindowHelper.MainWindowHandle = _uiapp!.MainWindowHandle;
                Assert.AreEqual(_uiapp.MainWindowHandle, RevitWindowHelper.MainWindowHandle);
            }
            finally
            {
                RevitWindowHelper.MainWindowHandle = original;
            }
        }

        [Test]
        public void SharedProgressWindow_UserClose_TriggersCancellation()
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            using var cts = new CancellationTokenSource();
            var vm = new SharedProgressViewModel(cts);
            var window = new SharedProgressWindow(_uiapp!.MainWindowHandle, vm);
            window.Show();

            window.Close();

            Assert.IsTrue(vm.IsCancellationRequested, "User closing SharedProgressWindow must trigger cancellation.");
            Assert.IsTrue(cts.IsCancellationRequested, "CancellationTokenSource must be cancelled on user close.");
        }

        [Test]
        public void SharedProgressWindow_ProgrammaticClose_DoesNotTriggerCancellation()
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            using var cts = new CancellationTokenSource();
            var vm = new SharedProgressViewModel(cts);
            var window = new SharedProgressWindow(_uiapp!.MainWindowHandle, vm)
            {
                AllowProgrammaticClose = true
            };
            window.Show();

            window.Close();

            Assert.IsFalse(vm.IsCancellationRequested, "Programmatic close must not trigger cancellation.");
            Assert.IsFalse(cts.IsCancellationRequested, "CancellationTokenSource must remain active on programmatic close.");
        }

        [Test]
        public void WindowsDialogServices_ResolveOwnerHandleDynamicallyAndFallBackToRevitMainWindow()
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            IntPtr original = RevitWindowHelper.MainWindowHandle;
            try
            {
                RevitWindowHelper.MainWindowHandle = _uiapp!.MainWindowHandle;
                var preferredHandle = new IntPtr(0x123456);
                IntPtr dynamicHandle = preferredHandle;

                var completionService = new WindowsExportCompletionDialogService(() => dynamicHandle);
                var summaryService = new WindowsExecutionSummaryDialogService(() => dynamicHandle);
                var folderService = new WindowsFolderDialogService(() => dynamicHandle);

                Assert.AreEqual(preferredHandle, completionService.ResolveOwnerHandle());
                Assert.AreEqual(preferredHandle, summaryService.ResolveOwnerHandle());
                Assert.AreEqual(preferredHandle, folderService.ResolveOwnerHandle());

                dynamicHandle = IntPtr.Zero;

                Assert.AreEqual(_uiapp.MainWindowHandle, completionService.ResolveOwnerHandle());
                Assert.AreEqual(_uiapp.MainWindowHandle, summaryService.ResolveOwnerHandle());
                Assert.AreEqual(_uiapp.MainWindowHandle, folderService.ResolveOwnerHandle());

                var nullProviderCompletion = new WindowsExportCompletionDialogService((Func<IntPtr>?)null);
                var nullProviderSummary = new WindowsExecutionSummaryDialogService((Func<IntPtr>?)null);
                var nullProviderFolder = new WindowsFolderDialogService((Func<IntPtr>?)null);

                Assert.AreEqual(_uiapp.MainWindowHandle, nullProviderCompletion.ResolveOwnerHandle());
                Assert.AreEqual(_uiapp.MainWindowHandle, nullProviderSummary.ResolveOwnerHandle());
                Assert.AreEqual(_uiapp.MainWindowHandle, nullProviderFolder.ResolveOwnerHandle());
            }
            finally
            {
                RevitWindowHelper.MainWindowHandle = original;
            }
        }

        [Test]
        public void SuppressibleDialogDecorators_RespectSuppressionFlagAndDelegateOtherwise()
        {
            bool suppressed = true;

            var fakeCompletion = new FakeExportCompletionDialogService();
            var suppressibleCompletion = new SuppressibleExportCompletionDialogService(() => suppressed, fakeCompletion);
            var vm = ExportCompletionViewModel.ForSingleFile(@"C:\Exports\Site.png");

            suppressibleCompletion.Show(vm);
            Assert.AreEqual(0, fakeCompletion.ShownDialogs.Count);

            suppressed = false;
            suppressibleCompletion.Show(vm);
            Assert.AreEqual(1, fakeCompletion.ShownDialogs.Count);
            Assert.AreSame(vm, fakeCompletion.ShownDialogs[0]);

            suppressed = true;
            var fakeSummary = new FakeExecutionSummaryDialogService();
            var suppressibleSummary = new SuppressibleExecutionSummaryDialogService(() => suppressed, fakeSummary);
            var summaryVm = new ExecutionSummaryViewModel("T", "H", "S");

            suppressibleSummary.Show(summaryVm);
            Assert.AreEqual(0, fakeSummary.ShownDialogs.Count);

            suppressed = false;
            suppressibleSummary.Show(summaryVm);
            Assert.AreEqual(1, fakeSummary.ShownDialogs.Count);
            Assert.AreSame(summaryVm, fakeSummary.ShownDialogs[0]);

            suppressed = true;
            var fakeFolder = new FakeFolderDialogService { NextResult = @"C:\Exports" };
            var suppressibleFolder = new SuppressibleFolderDialogService(() => suppressed, fakeFolder);

            Assert.IsNull(suppressibleFolder.SelectFolder("Select Folder", @"C:\Initial"));
            Assert.AreEqual(0, fakeFolder.Calls.Count);

            suppressed = false;
            Assert.AreEqual(@"C:\Exports", suppressibleFolder.SelectFolder("Select Folder", @"C:\Initial"));
            Assert.AreEqual(1, fakeFolder.Calls.Count);
        }
    }
}
