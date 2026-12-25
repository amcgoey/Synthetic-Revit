using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.UI
{
    [TestFixture]
    [UnitTest]
    [Apartment(ApartmentState.STA)]
    public class ExecutionSummaryViewModelTests
    {
        [Test]
        public void Filtering_ByStatusAndSearch_ReplacesFilteredRowsWithSingleNotificationPerPass()
        {
            var rows = new[]
            {
                new ExecutionSummaryRow
                {
                    GroupKey = "Cluster A",
                    Category = "Walls",
                    ItemName = "Wall-Ext-01",
                    ActionOrStatus = "Swapped",
                    Details = "Replaced duplicate wall type"
                },
                new ExecutionSummaryRow
                {
                    GroupKey = "Cluster A",
                    Category = "Doors",
                    ItemName = "Door-Int-02",
                    ActionOrStatus = "Warning",
                    Details = "Parameter missing on target"
                },
                new ExecutionSummaryRow
                {
                    GroupKey = "Cluster B",
                    Category = "Views",
                    ItemName = "Floor Plan L1",
                    ActionOrStatus = "Failed",
                    Details = "Override rejected by Revit"
                }
            };

            var vm = new ExecutionSummaryViewModel(
                windowTitle: "Execution Summary",
                headerTitle: "Merge Execution Summary",
                summaryText: "Completed 2 clusters.",
                kpiCards: new[]
                {
                    new SummaryKpiCard { Label = "Swapped", Value = 1, SemanticKind = "Success" },
                    new SummaryKpiCard { Label = "Warnings", Value = 1, SemanticKind = "Warning" },
                    new SummaryKpiCard { Label = "Failed", Value = 1, SemanticKind = "Error" }
                },
                rows: rows);

            Assert.AreEqual("All", vm.StatusFilter);
            CollectionAssert.AreEqual(new[] { "All", "Failed", "Swapped", "Warning" }, vm.StatusOptions);
            Assert.AreEqual(3, vm.FilteredRows.Count);

            var filteredRowChanges = new List<IReadOnlyList<ExecutionSummaryRow>>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ExecutionSummaryViewModel.FilteredRows))
                {
                    filteredRowChanges.Add(vm.FilteredRows);
                }
            };

            // Status filter pass -> single notification & replaced instance
            var initialInstance = vm.FilteredRows;
            vm.StatusFilter = "Warning";
            Assert.AreEqual(1, filteredRowChanges.Count);
            Assert.AreNotSame(initialInstance, vm.FilteredRows);
            Assert.AreEqual(1, vm.FilteredRows.Count);
            Assert.AreEqual("Door-Int-02", vm.FilteredRows[0].ItemName);

            // Search pass across Details (case-insensitive)
            filteredRowChanges.Clear();
            vm.StatusFilter = "All";
            Assert.AreEqual(1, filteredRowChanges.Count);

            filteredRowChanges.Clear();
            vm.SearchText = "CLUSTER B";
            Assert.AreEqual(1, filteredRowChanges.Count);
            Assert.AreEqual(1, vm.FilteredRows.Count);
            Assert.AreEqual("Floor Plan L1", vm.FilteredRows[0].ItemName);

            // Search across Category
            filteredRowChanges.Clear();
            vm.SearchText = "walls";
            Assert.AreEqual(1, filteredRowChanges.Count);
            Assert.AreEqual(1, vm.FilteredRows.Count);
            Assert.AreEqual("Wall-Ext-01", vm.FilteredRows[0].ItemName);

            // Search across ItemName
            filteredRowChanges.Clear();
            vm.SearchText = "door-int-02";
            Assert.AreEqual(1, filteredRowChanges.Count);
            Assert.AreEqual(1, vm.FilteredRows.Count);
            Assert.AreEqual("Door-Int-02", vm.FilteredRows[0].ItemName);

            // Search across Details
            filteredRowChanges.Clear();
            vm.SearchText = "rejected by revit";
            Assert.AreEqual(1, filteredRowChanges.Count);
            Assert.AreEqual(1, vm.FilteredRows.Count);
            Assert.AreEqual("Floor Plan L1", vm.FilteredRows[0].ItemName);

            // Setting identical search text does not fire redundant notification
            filteredRowChanges.Clear();
            vm.SearchText = "rejected by revit";
            Assert.AreEqual(0, filteredRowChanges.Count);
        }

        [Test]
        public void ExportLogCommand_WhenFileDialogCancelled_PerformsNoWriteAndLeavesErrorClear()
        {
            var dialogService = new RecordingFileDialogService { NextSavePath = null };
            bool writeCalled = false;

            var vm = new ExecutionSummaryViewModel(
                windowTitle: "Summary",
                headerTitle: "Summary",
                summaryText: "Done.",
                rows: new[]
                {
                    new ExecutionSummaryRow { GroupKey = "G1", ItemName = "Item 1", ActionOrStatus = "Swapped" }
                },
                fileDialogService: dialogService,
                defaultFileName: "CustomReport.md",
                writeFileAction: (_, _) => writeCalled = true);

            Assert.IsTrue(vm.ExportLogCommand.CanExecute(null));
            vm.ExportLogCommand.Execute(null);

            Assert.AreEqual("CustomReport.md", dialogService.LastDefaultFileName);
            Assert.IsFalse(writeCalled);
            Assert.IsFalse(vm.HasError);
            Assert.IsNull(vm.ErrorMessage);
        }

        [Test]
        public void ExportLogCommand_DefaultFormatter_WritesKpisPhasesGroupedRowsTruncationAndFailures()
        {
            var dialogService = new RecordingFileDialogService { NextSavePath = @"C:\Temp\DefaultSummary.md" };
            string? writtenPath = null;
            string? writtenContent = null;

            var vm = new ExecutionSummaryViewModel(
                windowTitle: "Execution Summary",
                headerTitle: "Merge Complete",
                summaryText: "Merged 1 cluster.",
                kpiCards: new[]
                {
                    new SummaryKpiCard { Label = "Total Redirects", Value = 12, SemanticKind = "Success" },
                    new SummaryKpiCard { Label = "Warnings", Value = 1, SemanticKind = "Warning" },
                    new SummaryKpiCard { Label = "Errors", Value = 0, SemanticKind = "Error" }
                },
                rows: new[]
                {
                    new ExecutionSummaryRow
                    {
                        GroupKey = "Cluster 1",
                        Category = "Walls",
                        ItemName = "Wall A",
                        ActionOrStatus = "Swapped",
                        Details = "101 -> 202",
                        ReferenceSummary = "Type"
                    }
                },
                phaseMetrics: new[]
                {
                    new ExecutionPhaseMetric
                    {
                        PhaseName = "Parameters",
                        SwappedCount = 7,
                        Duration = TimeSpan.FromMilliseconds(42.5)
                    }
                },
                failureNotices: new[]
                {
                    new ExecutionFailureNotice
                    {
                        Severity = "Warning",
                        ActionTaken = "Deleted",
                        ElementIdsDisplay = "101, 102",
                        Description = "Duplicate mark value."
                    }
                },
                fileDialogService: dialogService,
                writeFileAction: (path, content) =>
                {
                    writtenPath = path;
                    writtenContent = content;
                },
                truncatedItemCount: 250);

            Assert.IsTrue(vm.HasWarnings);
            Assert.IsTrue(vm.HasPhaseMetrics);
            Assert.IsTrue(vm.HasTruncatedNotice);
            StringAssert.Contains("250", vm.TruncatedNotice);
            Assert.AreEqual("ExecutionSummary.md", vm.DefaultFileName);

            vm.ExportLogCommand.Execute(null);

            Assert.AreEqual(@"C:\Temp\DefaultSummary.md", writtenPath);
            Assert.AreEqual("ExecutionSummary.md", dialogService.LastDefaultFileName);
            Assert.IsNotNull(writtenContent);
            StringAssert.Contains("# Merge Complete", writtenContent);
            StringAssert.Contains("Total Redirects", writtenContent);
            StringAssert.Contains("Parameters", writtenContent);
            StringAssert.Contains("Cluster 1", writtenContent);
            StringAssert.Contains("Wall A", writtenContent);
            StringAssert.Contains("Duplicate mark value.", writtenContent);
            StringAssert.Contains("250", writtenContent);
            Assert.IsFalse(vm.HasError);
        }

        [Test]
        public void ExportLogCommand_WithOverrideFormatter_UsesOverrideOutput()
        {
            var dialogService = new RecordingFileDialogService { NextSavePath = @"C:\Temp\Standards.md" };
            string? writtenContent = null;

            var vm = new ExecutionSummaryViewModel(
                windowTitle: "Standards Import",
                headerTitle: "Standards Summary",
                summaryText: "Imported 3 styles.",
                rows: new[]
                {
                    new ExecutionSummaryRow { GroupKey = "Lines", ItemName = "Solid", ActionOrStatus = "Created" }
                },
                fileDialogService: dialogService,
                defaultFileName: "StandardsImport.md",
                markdownFormatter: model => $"CUSTOM:{model.HeaderTitle}:{model.Rows.Count}",
                writeFileAction: (_, content) => writtenContent = content);

            vm.ExportLogCommand.Execute(null);

            Assert.AreEqual("StandardsImport.md", dialogService.LastDefaultFileName);
            Assert.AreEqual("CUSTOM:Standards Summary:1", writtenContent);
            Assert.IsFalse(vm.HasError);
        }

        [Test]
        public void ExportLogCommand_ZeroRowsWithFailureNoticesOrPhaseMetrics_AllowsExport()
        {
            var dialogService = new RecordingFileDialogService { NextSavePath = @"C:\Temp\FailureOnly.md" };
            string? writtenContent = null;

            var failureOnlyVm = new ExecutionSummaryViewModel(
                windowTitle: "Failed Run",
                headerTitle: "Run Failed",
                summaryText: "0 rows processed.",
                failureNotices: new[]
                {
                    new ExecutionFailureNotice
                    {
                        Severity = "Error",
                        ActionTaken = "RolledBack",
                        ElementIdsDisplay = "555",
                        Description = "Constraint failure."
                    }
                },
                fileDialogService: dialogService,
                writeFileAction: (_, content) => writtenContent = content);

            Assert.AreEqual(0, failureOnlyVm.Rows.Count);
            Assert.IsTrue(failureOnlyVm.HasWarnings);
            Assert.IsTrue(failureOnlyVm.ExportLogCommand.CanExecute(null));

            failureOnlyVm.ExportLogCommand.Execute(null);
            Assert.IsNotNull(writtenContent);
            StringAssert.Contains("Constraint failure.", writtenContent);

            var phaseOnlyVm = new ExecutionSummaryViewModel(
                windowTitle: "Phases Only",
                headerTitle: "Phases Only",
                summaryText: "No items.",
                phaseMetrics: new[]
                {
                    new ExecutionPhaseMetric { PhaseName = "Parameters", SwappedCount = 0, Duration = TimeSpan.FromMilliseconds(5) }
                },
                fileDialogService: dialogService,
                writeFileAction: (_, _) => { });

            Assert.IsTrue(phaseOnlyVm.ExportLogCommand.CanExecute(null));

            var emptyVm = new ExecutionSummaryViewModel(
                windowTitle: "Empty",
                headerTitle: "Empty",
                summaryText: "Nothing happened.",
                fileDialogService: dialogService);

            Assert.IsFalse(emptyVm.ExportLogCommand.CanExecute(null));

            var noDialogVm = new ExecutionSummaryViewModel(
                windowTitle: "No Dialog",
                headerTitle: "No Dialog",
                summaryText: "Rows exist.",
                rows: new[] { new ExecutionSummaryRow { ItemName = "A" } },
                fileDialogService: null);

            Assert.IsFalse(noDialogVm.ExportLogCommand.CanExecute(null));
        }

        [Test]
        public void ExportLogCommand_WhenWriteOrFormatterThrows_SurfacesErrorWithoutSwallowing()
        {
            var dialogService = new RecordingFileDialogService { NextSavePath = @"C:\Temp\Out.md" };

            var ioVm = new ExecutionSummaryViewModel(
                windowTitle: "IO Error",
                headerTitle: "IO Error",
                summaryText: "Summary",
                rows: new[] { new ExecutionSummaryRow { ItemName = "A" } },
                fileDialogService: dialogService,
                writeFileAction: (_, _) => throw new IOException("Disk full."));

            ioVm.ExportLogCommand.Execute(null);
            Assert.IsTrue(ioVm.HasError);
            StringAssert.Contains("Disk full.", ioVm.ErrorMessage);

            var unauthorizedVm = new ExecutionSummaryViewModel(
                windowTitle: "Auth Error",
                headerTitle: "Auth Error",
                summaryText: "Summary",
                rows: new[] { new ExecutionSummaryRow { ItemName = "A" } },
                fileDialogService: dialogService,
                writeFileAction: (_, _) => throw new UnauthorizedAccessException("Access denied."));

            unauthorizedVm.ExportLogCommand.Execute(null);
            Assert.IsTrue(unauthorizedVm.HasError);
            StringAssert.Contains("Access denied.", unauthorizedVm.ErrorMessage);

            var formatterVm = new ExecutionSummaryViewModel(
                windowTitle: "Formatter Error",
                headerTitle: "Formatter Error",
                summaryText: "Summary",
                rows: new[] { new ExecutionSummaryRow { ItemName = "A" } },
                fileDialogService: dialogService,
                markdownFormatter: _ => throw new InvalidOperationException("Bad template."),
                writeFileAction: (_, _) => { });

            formatterVm.ExportLogCommand.Execute(null);
            Assert.IsTrue(formatterVm.HasError);
            StringAssert.Contains("Bad template.", formatterVm.ErrorMessage);
        }

        [Test]
        public void FakeExecutionSummaryDialogService_RecordsShownViewModels()
        {
            var fake = new FakeExecutionSummaryDialogService();
            var vm = new ExecutionSummaryViewModel("T", "H", "S");

            fake.Show(vm);

            Assert.AreEqual(1, fake.ShownDialogs.Count);
            Assert.AreSame(vm, fake.ShownDialogs[0]);
            Assert.Throws<ArgumentNullException>(() => fake.Show(null!));
        }

        private sealed class RecordingFileDialogService : IFileDialogService
        {
            public string? NextSavePath { get; set; }
            public string? LastDefaultFileName { get; private set; }

            public string? SaveFileDialog(string filter, string title, string defaultFileName)
            {
                LastDefaultFileName = defaultFileName;
                return NextSavePath;
            }

            public string? OpenFileDialog(string filter, string title, string defaultFileName)
            {
                LastDefaultFileName = defaultFileName;
                return NextSavePath;
            }
        }
    }
}
