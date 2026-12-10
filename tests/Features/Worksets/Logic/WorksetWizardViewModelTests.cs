using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Settings;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [UnitTest]
    public class WorksetWizardViewModelTests
    {
        private sealed class StubWorkbookReader : IWorksetWorkbookReader
        {
            private readonly Func<string, string?, CancellationToken, Task<WorksetWorkbookReadResult>> _handler;

            public List<(string FilePath, string? WorksheetName)> Calls { get; } = new List<(string, string?)>();

            public StubWorkbookReader(Func<string, string?, CancellationToken, Task<WorksetWorkbookReadResult>> handler)
            {
                _handler = handler;
            }

            public WorksetWorkbookReadResult ReadWorksheet(string filePath, string? worksheetName, CancellationToken cancellationToken = default)
            {
                return ReadWorksheetAsync(filePath, worksheetName, cancellationToken).GetAwaiter().GetResult();
            }

            public Task<WorksetWorkbookReadResult> ReadWorksheetAsync(string filePath, string? worksheetName, CancellationToken cancellationToken = default)
            {
                Calls.Add((filePath, worksheetName));
                return _handler(filePath, worksheetName, cancellationToken);
            }
        }

        private static WorksetWizardSourceContext CreateContext(
            string firmwidePath = @"C:\Firmwide\SyntheticWorksets.xlsx",
            WorksetSourceCardDescriptor? projectCard = null,
            WorksetSourceCardDescriptor? customCard = null)
        {
            var firmwide = WorksetSourceCardDescriptor.Ready(
                WorksetWorkbookSourceKind.FirmwideStandard,
                "Firmwide Standard",
                "SyntheticWorksets.xlsx",
                null,
                firmwidePath);

            var project = projectCard ?? WorksetSourceCardDescriptor.Ready(
                WorksetWorkbookSourceKind.ProjectFolder,
                "Project Folder",
                "ProjectA Worksets.xlsx",
                @"C:\Projects\ProjectA",
                @"C:\Projects\ProjectA\ProjectA Worksets.xlsx");

            var custom = customCard ?? WorksetSourceCardDescriptor.Unselected(
                WorksetWorkbookSourceKind.CustomLocation,
                "Custom Location");

            return new WorksetWizardSourceContext(firmwide, project, custom);
        }

        private static IReadOnlyList<IReadOnlyList<object>> SampleCells(string worksetName, bool visible = true, string alias = "")
        {
            return new IReadOnlyList<object>[]
            {
                new object[] { worksetName, visible ? "True" : "False", alias, $"{worksetName} description" }
            };
        }

        [Test]
        public async Task Constructor_WithNullWorksetPath_SelectsFirmwideStandardAndLoadsGroups()
        {
            var reader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.Success(
                    new[] { "Worksets", "MEP" },
                    SampleCells("A-Wall", true, "Wall"))));

            var settings = new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets");
            var vm = new WorksetWizardViewModel(
                settings,
                CreateContext(),
                new FakeFileDialogService(),
                reader);

            await vm.WaitForPendingLoadAsync();

            Assert.AreEqual(WorksetWorkbookSourceKind.FirmwideStandard, vm.SelectedSourceKind);
            CollectionAssert.AreEqual(new[] { "Worksets", "MEP" }, vm.AvailableGroups);
            Assert.AreEqual("Worksets", vm.SelectedGroup);
            Assert.AreEqual(1, vm.Worksets.Count);
            Assert.AreEqual("A-Wall", vm.Worksets[0].Name);
            Assert.AreEqual("Visible", vm.Worksets[0].VisibilityText);
            Assert.AreEqual("Wall", vm.Worksets[0].AliasText);
            Assert.IsTrue(vm.SaveCommand.CanExecute(null));
        }

        [Test]
        public void ProjectFolder_CloudAndUnsavedStates_AreMarkedUnavailableWithBadges()
        {
            var cloudCard = WorksetSourceCardDescriptor.Unavailable(
                WorksetWorkbookSourceKind.ProjectFolder,
                "Project Folder",
                WorksetSourceStatus.CloudModel,
                "Cloud Model",
                "Unavailable for cloud models");

            var unsavedCard = WorksetSourceCardDescriptor.Unavailable(
                WorksetWorkbookSourceKind.ProjectFolder,
                "Project Folder",
                WorksetSourceStatus.Unsaved,
                "Unsaved",
                "Requires saved project");

            var reader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.Success(new[] { "Worksets" }, SampleCells("Shared"))));

            var cloudVm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(projectCard: cloudCard),
                new FakeFileDialogService(),
                reader);

            Assert.IsFalse(cloudVm.ProjectFolderCard.IsAvailable);
            Assert.AreEqual("Cloud Model", cloudVm.ProjectFolderCard.StatusBadge);
            cloudVm.SelectSourceCommand.Execute(WorksetWorkbookSourceKind.ProjectFolder);
            Assert.AreEqual(WorksetWorkbookSourceKind.FirmwideStandard, cloudVm.SelectedSourceKind);

            var unsavedVm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(projectCard: unsavedCard),
                new FakeFileDialogService(),
                reader);

            Assert.IsFalse(unsavedVm.ProjectFolderCard.IsAvailable);
            Assert.AreEqual("Unsaved", unsavedVm.ProjectFolderCard.StatusBadge);
        }

        [Test]
        public async Task LoadWorkbook_MissingFileAndComError_SetErrorStateAndDisableSave()
        {
            var missingReader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.FileNotFound(path)));

            var missingVm = new WorksetWizardViewModel(
                new WorksetSettings("Missing.xlsx", @"C:\Missing", "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                missingReader);

            await missingVm.WaitForPendingLoadAsync();

            Assert.IsTrue(missingVm.HasError);
            Assert.IsFalse(missingVm.SaveCommand.CanExecute(null));
            Assert.IsEmpty(missingVm.AvailableGroups);
            Assert.IsEmpty(missingVm.Worksets);

            var comErrorReader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.ComError("Excel COM failed")));

            var comVm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                comErrorReader);

            await comVm.WaitForPendingLoadAsync();

            Assert.IsTrue(comVm.HasError);
            StringAssert.Contains("Excel COM failed", comVm.StatusMessage);
            Assert.IsFalse(comVm.SaveCommand.CanExecute(null));
        }

        [Test]
        public async Task SwitchingTabs_CachesByFilePathAndGroupName()
        {
            var reader = new StubWorkbookReader((path, sheet, ct) =>
            {
                string wsName = string.Equals(sheet, "MEP", StringComparison.Ordinal) ? "M-HVAC" : "A-Wall";
                return Task.FromResult(WorksetWorkbookReadResult.Success(
                    new[] { "Worksets", "MEP" },
                    SampleCells(wsName)));
            });

            var vm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                reader);

            await vm.WaitForPendingLoadAsync();
            Assert.AreEqual(1, reader.Calls.Count);
            Assert.AreEqual("A-Wall", vm.Worksets[0].Name);

            vm.SelectedGroup = "MEP";
            await vm.WaitForPendingLoadAsync();
            Assert.AreEqual(2, reader.Calls.Count);
            Assert.AreEqual("M-HVAC", vm.Worksets[0].Name);

            // Switch back to "Worksets" -> should hit cache (no new reader call)
            vm.SelectedGroup = "Worksets";
            await vm.WaitForPendingLoadAsync();
            Assert.AreEqual(2, reader.Calls.Count);
            Assert.AreEqual("A-Wall", vm.Worksets[0].Name);
        }

        [Test]
        public async Task SwitchingSourceWhileLoadInFlight_CancelsPreviousAndDiscardsStaleResult()
        {
            var firstStarted = new TaskCompletionSource<bool>();
            var releaseFirst = new TaskCompletionSource<bool>();
            CancellationToken? firstToken = null;

            var reader = new StubWorkbookReader(async (path, sheet, ct) =>
            {
                if (path.Contains("Firmwide"))
                {
                    firstToken = ct;
                    firstStarted.TrySetResult(true);
                    await releaseFirst.Task.ConfigureAwait(false);
                    return WorksetWorkbookReadResult.Success(new[] { "StaleGroup" }, SampleCells("Stale-Workset"));
                }

                return WorksetWorkbookReadResult.Success(new[] { "ProjectGroup" }, SampleCells("Project-Workset"));
            });

            var vm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                reader);

            await firstStarted.Task;

            // Switch to ProjectFolder while Firmwide load is still pending
            vm.SelectSourceCommand.Execute(WorksetWorkbookSourceKind.ProjectFolder);
            await vm.WaitForPendingLoadAsync();

            Assert.IsTrue(firstToken.HasValue && firstToken.Value.IsCancellationRequested);
            Assert.AreEqual("ProjectGroup", vm.SelectedGroup);
            Assert.AreEqual("Project-Workset", vm.Worksets[0].Name);

            // Release the stale task and ensure it does not overwrite current state
            releaseFirst.TrySetResult(true);
            await Task.Delay(20);

            Assert.AreEqual("ProjectGroup", vm.SelectedGroup);
            Assert.AreEqual("Project-Workset", vm.Worksets[0].Name);
        }

        [Test]
        public async Task BrowseCommand_SelectsCustomLocation_AndDashboardSaveRaisesCloseRequested()
        {
            var reader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.Success(
                    new[] { "CustomGroup" },
                    SampleCells("C-Site", false, ""))));

            var fileDialog = new FakeFileDialogService
            {
                PresetPath = @"D:\Custom\StudioWorksets.xlsx"
            };

            var vm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                fileDialog,
                reader,
                isDashboardMode: true);

            await vm.WaitForPendingLoadAsync();
            Assert.IsTrue(vm.IsDashboardMode);

            vm.BrowseCommand.Execute(null);
            await vm.WaitForPendingLoadAsync();

            Assert.AreEqual(WorksetWorkbookSourceKind.CustomLocation, vm.SelectedSourceKind);
            Assert.AreEqual("StudioWorksets.xlsx", vm.WorksetFile);
            Assert.AreEqual(@"D:\Custom", vm.WorksetPath);
            Assert.AreEqual("CustomGroup", vm.SelectedGroup);
            Assert.AreEqual("Hidden", vm.Worksets[0].VisibilityText);
            Assert.AreEqual("—", vm.Worksets[0].AliasText);

            WorksetWizardResult? captured = null;
            vm.CloseRequested += r => captured = r;

            vm.SaveCommand.Execute(null);

            Assert.IsNotNull(captured);
            Assert.IsTrue(captured!.Confirmed);
            Assert.IsNotNull(captured.Settings);
            Assert.AreEqual("StudioWorksets.xlsx", captured.Settings!.WorksetFile);
            Assert.AreEqual(@"D:\Custom", captured.Settings.WorksetPath);
            Assert.AreEqual("CustomGroup", captured.Settings.WorksetGroup);

            vm.CancelCommand.Execute(null);
            Assert.IsNotNull(captured);
            Assert.IsFalse(captured!.Confirmed);
            Assert.IsNull(captured.Settings);
        }

        [Test]
        public async Task RibbonMode_DefaultsAllWorksetsChecked_AndSupportsSelectAllNoneAndTriState()
        {
            var reader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.Success(
                    new[] { "Worksets" },
                    new IReadOnlyList<object>[]
                    {
                        new object[] { "A-Walls", "True", "Wall", "Wall elements" },
                        new object[] { "A-Doors", "False", "", "Door elements" }
                    })));

            var vm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                reader,
                isDashboardMode: false,
                isWorkshared: true);

            await vm.WaitForPendingLoadAsync();

            Assert.IsTrue(vm.ShowSelectionCheckboxes);
            Assert.AreEqual(2, vm.SelectedCount);
            Assert.AreEqual(true, vm.AllSelected);
            Assert.AreEqual("Save & Import (2)", vm.SaveAndImportLabel);
            Assert.IsTrue(vm.CanSaveAndImport);
            Assert.IsTrue(vm.SaveAndImportCommand.CanExecute(null));

            // Uncheck one row -> partial state
            vm.Worksets[1].IsSelected = false;
            Assert.IsNull(vm.AllSelected);
            Assert.AreEqual(1, vm.SelectedCount);
            Assert.AreEqual("Save & Import (1)", vm.SaveAndImportLabel);
            Assert.IsTrue(vm.CanSaveAndImport);

            // Select none -> disables Save & Import while keeping Save enabled
            vm.SelectNoneCommand.Execute(null);
            Assert.AreEqual(false, vm.AllSelected);
            Assert.AreEqual(0, vm.SelectedCount);
            Assert.AreEqual("Save & Import (0)", vm.SaveAndImportLabel);
            Assert.IsFalse(vm.CanSaveAndImport);
            Assert.IsFalse(vm.SaveAndImportCommand.CanExecute(null));
            Assert.IsTrue(vm.CanSave);

            // Select all restores checked state
            vm.SelectAllCommand.Execute(null);
            Assert.AreEqual(true, vm.AllSelected);
            Assert.AreEqual(2, vm.SelectedCount);
            Assert.IsTrue(vm.CanSaveAndImport);
        }

        [Test]
        public async Task SaveAndImport_EnablementMatrix_RespectsDashboardModeAndNonWorksharedState()
        {
            var reader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.Success(
                    new[] { "Worksets" },
                    SampleCells("A-Walls"))));

            var dashboardVm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                reader,
                isDashboardMode: true,
                isWorkshared: true);

            await dashboardVm.WaitForPendingLoadAsync();

            Assert.IsFalse(dashboardVm.ShowSelectionCheckboxes);
            Assert.IsFalse(dashboardVm.CanSaveAndImport);
            Assert.IsFalse(dashboardVm.SaveAndImportCommand.CanExecute(null));
            Assert.IsTrue(dashboardVm.CanSave);

            var nonWorksharedVm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                reader,
                isDashboardMode: false,
                isWorkshared: false);

            await nonWorksharedVm.WaitForPendingLoadAsync();

            Assert.IsTrue(nonWorksharedVm.ShowSelectionCheckboxes);
            Assert.IsFalse(nonWorksharedVm.CanSaveAndImport);
            Assert.IsFalse(nonWorksharedVm.SaveAndImportCommand.CanExecute(null));
            Assert.IsTrue(nonWorksharedVm.CanSave);
            StringAssert.Contains("not workshared", nonWorksharedVm.FooterHint);
        }

        [Test]
        public async Task SaveAndImportCommand_RaisesCloseRequestedWithSettingsAndSelectedWorksets()
        {
            var reader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.Success(
                    new[] { "Worksets" },
                    new IReadOnlyList<object>[]
                    {
                        new object[] { "A-Walls", "True", "Wall", "Wall elements" },
                        new object[] { "A-Doors", "False", "", "Door elements" }
                    })));

            var vm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                reader,
                isDashboardMode: false,
                isWorkshared: true);

            await vm.WaitForPendingLoadAsync();
            vm.Worksets[1].IsSelected = false;

            WorksetWizardResult? captured = null;
            vm.CloseRequested += r => captured = r;

            vm.SaveAndImportCommand.Execute(null);

            Assert.IsNotNull(captured);
            Assert.IsTrue(captured!.Confirmed);
            Assert.AreEqual(WorksetWizardAction.SaveAndImport, captured.Action);
            Assert.IsNotNull(captured.Settings);
            Assert.AreEqual("Worksets", captured.Settings!.WorksetGroup);
            Assert.AreEqual(1, captured.SelectedWorksets.Count);
            Assert.AreEqual("A-Walls", captured.SelectedWorksets[0].Name);
        }

        [Test]
        public async Task CancelPendingLoad_CancelsInFlightTokenAndDiscardsStaleResults()
        {
            var loadStarted = new TaskCompletionSource<bool>();
            var releaseLoad = new TaskCompletionSource<bool>();
            CancellationToken? capturedToken = null;

            var reader = new StubWorkbookReader(async (path, sheet, ct) =>
            {
                capturedToken = ct;
                loadStarted.TrySetResult(true);
                await releaseLoad.Task.ConfigureAwait(false);
                return WorksetWorkbookReadResult.Success(new[] { "StaleGroup" }, SampleCells("Stale-Workset"));
            });

            var vm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                reader);

            await loadStarted.Task;

            vm.CancelPendingLoad();

            Assert.IsTrue(capturedToken.HasValue && capturedToken.Value.IsCancellationRequested);

            releaseLoad.TrySetResult(true);
            await vm.WaitForPendingLoadAsync();

            Assert.IsEmpty(vm.AvailableGroups);
            Assert.IsEmpty(vm.Worksets);
            Assert.AreEqual("Worksets", vm.SelectedGroup);
            Assert.IsFalse(vm.IsLoading);
        }

        [Test]
        public async Task StatusPillText_ReflectsLoadingErrorAndIdleStates()
        {
            var loadStarted = new TaskCompletionSource<bool>();
            var releaseLoad = new TaskCompletionSource<bool>();

            var loadingReader = new StubWorkbookReader(async (path, sheet, ct) =>
            {
                loadStarted.TrySetResult(true);
                await releaseLoad.Task.ConfigureAwait(false);
                return WorksetWorkbookReadResult.Success(new[] { "Worksets" }, SampleCells("A-Wall"));
            });

            var vm = new WorksetWizardViewModel(
                new WorksetSettings("SyntheticWorksets.xlsx", null, "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                loadingReader);

            await loadStarted.Task;
            Assert.AreEqual("Reading Workset Groups...", vm.StatusPillText);

            releaseLoad.TrySetResult(true);
            await vm.WaitForPendingLoadAsync();
            Assert.AreEqual(string.Empty, vm.StatusPillText);

            var errorReader = new StubWorkbookReader((path, sheet, ct) =>
                Task.FromResult(WorksetWorkbookReadResult.FileNotFound(path)));

            var errorVm = new WorksetWizardViewModel(
                new WorksetSettings("Missing.xlsx", @"C:\Missing", "Worksets"),
                CreateContext(),
                new FakeFileDialogService(),
                errorReader);

            await errorVm.WaitForPendingLoadAsync();
            Assert.AreEqual("Error", errorVm.StatusPillText);
        }
    }
}
