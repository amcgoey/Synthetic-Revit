using System;
using System.Collections.ObjectModel;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class ImportSummaryViewModelTests
    {
        [Test]
        public void CountsAndWarnings_ReflectLogItemsAndFailureReport()
        {
            var logItems = new ObservableCollection<ImportLogItem>
            {
                new ImportLogItem { Action = StandardsPipelineConstants.ActionCreated, Class = "Material", ElementName = "MatA" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionUpdated, Class = "Material", ElementName = "MatB" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionRolledBack, Class = "WallType", ElementName = "WallA" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionFailed, Class = "TextNoteType", ElementName = "TxtA" }
            };

            var report = new FailureProcessingReport();
            report.AddRecord(new FailureRecord(
                Guid.NewGuid(),
                FailureSeverityLevel.Warning,
                "Test warning",
                new[] { 101L },
                FailureHandlingAction.Deleted,
                "Host"));

            var vm = new ImportSummaryViewModel(logItems, new FakeFileDialogService(), report);

            Assert.AreEqual(1, vm.CreatedCount);
            Assert.AreEqual(1, vm.UpdatedCount);
            Assert.AreEqual(2, vm.ErrorsCount);
            Assert.AreEqual(1, vm.WarningsCount);
            Assert.IsTrue(vm.HasWarnings);
            Assert.IsTrue(vm.GenerateMarkdown().Contains("Test warning"));
        }

        [Test]
        public void ExportLogCommand_WritesMarkdownToSelectedPath()
        {
            string tempMd = Path.Combine(Path.GetTempPath(), $"SummaryLog_{Guid.NewGuid():N}.md");
            try
            {
                var fileDialog = new FakeFileDialogService { PresetPath = tempMd };
                var logItems = new ObservableCollection<ImportLogItem>
                {
                    new ImportLogItem { Action = StandardsPipelineConstants.ActionSaved, Class = "Material", ElementName = "MatSave" }
                };

                var vm = new ImportSummaryViewModel(logItems, fileDialog);
                Assert.IsTrue(vm.ExportLogCommand.CanExecute(null!));

                vm.ExportLogCommand.Execute(null!);

                Assert.IsTrue(File.Exists(tempMd));
                string content = File.ReadAllText(tempMd);
                Assert.IsTrue(content.Contains("MatSave"));
            }
            finally
            {
                if (File.Exists(tempMd))
                {
                    try { File.Delete(tempMd); } catch { }
                }
            }
        }
    }
}
