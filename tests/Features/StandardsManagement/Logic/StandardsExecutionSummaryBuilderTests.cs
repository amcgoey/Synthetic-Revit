using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class StandardsExecutionSummaryBuilderTests
    {
        [Test]
        public void Build_EmitsExactFiveKpiCards_FoldingLegacyRenamedAndAllErrorActions()
        {
            var logItems = new List<ImportLogItem>
            {
                new ImportLogItem { Action = StandardsPipelineConstants.ActionCreated, Class = "Material", ElementName = "MatCreated" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionUpdated, Class = "Material", ElementName = "MatUpdated" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionUnchanged, Class = "Material", ElementName = "MatUnchanged" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionMergedAlias, Class = "Material", ElementName = "MatAlias" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionLegacyRenamed, Class = "Material", ElementName = "MatLegacyRenamed" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionAliasFail, Class = "Material", ElementName = "MatAliasFail" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionRolledBack, Class = "WallType", ElementName = "WallRolledBack" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionSaveFailed, Class = "TextNoteType", ElementName = "TxtSaveFail" },
                new ImportLogItem { Action = StandardsPipelineConstants.ActionFailed, Class = "LinePatternElement", ElementName = "LineFail" }
            };

            ExecutionSummaryViewModel vm = StandardsExecutionSummaryBuilder.Build(
                logItems,
                Array.Empty<SerializationResultModel>(),
                failureReport: null,
                fileDialogService: new FakeFileDialogService());

            Assert.AreEqual(5, vm.KpiCards.Count, "Standards summary must emit exactly 5 KPI cards.");
            Assert.AreEqual("Created", vm.KpiCards[0].Label);
            Assert.AreEqual(1, vm.KpiCards[0].Value);
            Assert.AreEqual("Updated", vm.KpiCards[1].Label);
            Assert.AreEqual(1, vm.KpiCards[1].Value);
            Assert.AreEqual("Unchanged", vm.KpiCards[2].Label);
            Assert.AreEqual(1, vm.KpiCards[2].Value);
            Assert.AreEqual("Merged Alias", vm.KpiCards[3].Label);
            Assert.AreEqual(2, vm.KpiCards[3].Value, "Legacy 'Renamed' must fold into 'Merged Alias'.");
            Assert.AreEqual("Errors", vm.KpiCards[4].Label);
            Assert.AreEqual(4, vm.KpiCards[4].Value, "'Errors' must include Alias Fail, Rolled Back, Save Failed, and Failed.");

            Assert.AreEqual(0, vm.PhaseMetrics.Count, "PhaseMetrics must be empty when no RedirectionResult is present.");
            Assert.IsFalse(vm.HasPhaseMetrics);
            Assert.AreEqual(logItems.Count, vm.Rows.Count);
        }

        [Test]
        public void Build_AggregatesSixPhaseMetrics_AndEmitsGroupedRedirectionRowsAndTruncationCount()
        {
            var model1 = new MaterialModel { Name = "PrimaryMat1", Class = "Autodesk.Revit.DB.Material" };
            var model2 = new MaterialModel { Name = "PrimaryMat2", Class = "Autodesk.Revit.DB.Material" };

            var redir1 = new RedirectionResultModel
            {
                InstancesCount = 2,
                ParametersCount = 1,
                TruncatedItemCount = 3
            };
            redir1.PhaseMetrics[0].SwappedCount = 2;
            redir1.PhaseMetrics[0].Duration = TimeSpan.FromMilliseconds(15);
            redir1.PhaseMetrics[1].SwappedCount = 1;
            redir1.PhaseMetrics[1].Duration = TimeSpan.FromMilliseconds(25);
            redir1.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "101",
                TargetCategory = "Walls",
                ReferenceLocation = "Parameter:Material",
                OldId = "200",
                NewId = "300",
                Phase = RedirectionPhase.Parameters,
                Status = RedirectionItemStatus.Swapped,
                Message = "Swapped material parameter"
            });

            var redir2 = new RedirectionResultModel
            {
                CategoryStylesCount = 4,
                TruncatedItemCount = 2
            };
            redir2.PhaseMetrics[1].SwappedCount = 3;
            redir2.PhaseMetrics[1].Duration = TimeSpan.FromMilliseconds(10);
            redir2.PhaseMetrics[2].SwappedCount = 4;
            redir2.PhaseMetrics[2].Duration = TimeSpan.FromMilliseconds(40);
            redir2.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "102",
                TargetCategory = "Floors",
                ReferenceLocation = "Category:Material",
                OldId = "201",
                NewId = "301",
                Phase = RedirectionPhase.CategoryDefaultStyles,
                Status = RedirectionItemStatus.Warning,
                Message = "Read-only style skipped"
            });

            var results = new List<SerializationResultModel>
            {
                new SerializationResultModel(model1) { RedirectionResult = redir1 },
                new SerializationResultModel(model2) { RedirectionResult = redir2 }
            };

            var logItems = new List<ImportLogItem>
            {
                new ImportLogItem
                {
                    Action = StandardsPipelineConstants.ActionMergedAlias,
                    Class = "Material",
                    ElementName = "PrimaryMat1",
                    Message = "Merged alias"
                }
            };

            ExecutionSummaryViewModel vm = StandardsExecutionSummaryBuilder.Build(
                logItems,
                results,
                failureReport: null,
                fileDialogService: new FakeFileDialogService());

            Assert.AreEqual(6, vm.PhaseMetrics.Count, "Should aggregate all 6 ADR 0022 phases.");
            Assert.IsTrue(vm.HasPhaseMetrics);
            Assert.AreEqual(2, vm.PhaseMetrics[0].SwappedCount);
            Assert.AreEqual(TimeSpan.FromMilliseconds(15), vm.PhaseMetrics[0].Duration);
            Assert.AreEqual(4, vm.PhaseMetrics[1].SwappedCount);
            Assert.AreEqual(TimeSpan.FromMilliseconds(35), vm.PhaseMetrics[1].Duration);
            Assert.AreEqual(4, vm.PhaseMetrics[2].SwappedCount);
            Assert.AreEqual(TimeSpan.FromMilliseconds(40), vm.PhaseMetrics[2].Duration);
            Assert.AreEqual(0, vm.PhaseMetrics[3].SwappedCount);
            Assert.AreEqual(0, vm.PhaseMetrics[4].SwappedCount);
            Assert.AreEqual(0, vm.PhaseMetrics[5].SwappedCount);

            Assert.AreEqual(5, vm.TruncatedItemCount, "TruncatedItemCount must sum across all RedirectionResults.");
            Assert.IsTrue(vm.HasTruncatedNotice);

            List<ExecutionSummaryRow> redirectionRows = vm.Rows
                .Where(r => r.GroupKey.StartsWith("Alias Swapping", StringComparison.Ordinal))
                .ToList();
            Assert.AreEqual(2, redirectionRows.Count);
            Assert.AreEqual("Walls", redirectionRows[0].Category);
            Assert.AreEqual("Swapped", redirectionRows[0].ActionOrStatus);
            Assert.AreEqual("Swapped material parameter", redirectionRows[0].Details);
            Assert.That(redirectionRows[0].ReferenceSummary, Does.Contain("101"));
            Assert.That(redirectionRows[0].ReferenceSummary, Does.Contain("200"));
            Assert.That(redirectionRows[0].ReferenceSummary, Does.Contain("300"));
            Assert.AreEqual("Floors", redirectionRows[1].Category);
            Assert.AreEqual("Warning", redirectionRows[1].ActionOrStatus);
            Assert.AreNotEqual(redirectionRows[0].GroupKey, redirectionRows[1].GroupKey, "Redirection rows should be grouped by phase.");
        }

        [Test]
        public void Build_ProjectsFailureReportIntoFailureNotices_AndUsesStandardsMarkdownExportOverride()
        {
            var logItems = new List<ImportLogItem>
            {
                new ImportLogItem
                {
                    Action = StandardsPipelineConstants.ActionCreated,
                    Class = "Material",
                    ElementName = "MatA",
                    Message = "Created successfully."
                }
            };

            var failureReport = new FailureProcessingReport();
            failureReport.AddRecord(new FailureRecord(
                Guid.NewGuid(),
                FailureSeverityLevel.Warning,
                "Test failure warning",
                new[] { 101L, 202L },
                FailureHandlingAction.Deleted,
                "Host:MatA"));

            string tempMd = Path.Combine(Path.GetTempPath(), $"StandardsReport_{Guid.NewGuid():N}.md");
            try
            {
                var fileDialog = new FakeFileDialogService { PresetPath = tempMd };

                ExecutionSummaryViewModel vm = StandardsExecutionSummaryBuilder.Build(
                    logItems,
                    Array.Empty<SerializationResultModel>(),
                    failureReport,
                    fileDialog);

                Assert.IsTrue(vm.HasWarnings);
                Assert.AreEqual(1, vm.WarningsCount);
                Assert.AreEqual("Warning", vm.FailureNotices[0].Severity);
                Assert.AreEqual("Deleted", vm.FailureNotices[0].ActionTaken);
                Assert.AreEqual("101, 202", vm.FailureNotices[0].ElementIdsDisplay);
                Assert.That(vm.FailureNotices[0].Description, Does.Contain("Test failure warning"));
                Assert.That(vm.FailureNotices[0].Description, Does.Contain("Host:MatA"));

                string expectedMarkdown = StandardsReportGenerator.GenerateMarkdown(logItems, failureReport);
                string actualMarkdown = vm.GenerateMarkdown();
                Assert.That(actualMarkdown, Does.StartWith("# Project Standards Consolidation Execution Report"));
                Assert.That(actualMarkdown, Does.Contain("| **Elements Created** | 1 |"));
                Assert.That(actualMarkdown, Does.Contain("| **Aliases Merged** | 0 |"));
                Assert.That(actualMarkdown, Does.Contain("MatA"));
                Assert.That(actualMarkdown, Does.Contain("Test failure warning"));
                Assert.AreEqual(
                    expectedMarkdown.Substring(expectedMarkdown.IndexOf("## Summary Statistics", StringComparison.Ordinal)),
                    actualMarkdown.Substring(actualMarkdown.IndexOf("## Summary Statistics", StringComparison.Ordinal)));

                Assert.IsTrue(vm.ExportLogCommand.CanExecute(null!));
                vm.ExportLogCommand.Execute(null!);
                Assert.IsTrue(File.Exists(tempMd));
                string writtenContent = File.ReadAllText(tempMd);
                Assert.That(writtenContent, Does.StartWith("# Project Standards Consolidation Execution Report"));
            }
            finally
            {
                if (File.Exists(tempMd))
                {
                    try { File.Delete(tempMd); } catch { }
                }
            }
        }

        [Test]
        public void Build_CapsNonAlertRedirectionRowsGlobally_RetainsAllAlerts_AndAccumulatesTruncatedCount()
        {
            int maxItems = RedirectionResultModel.DefaultMaxItems;
            int firstSwappedCount = maxItems - 2;
            int secondSwappedCount = 7;
            int expectedOmitted = (firstSwappedCount + secondSwappedCount) - maxItems;

            var model1 = new MaterialModel { Name = "Mat1", Class = "Autodesk.Revit.DB.Material" };
            var model2 = new MaterialModel { Name = "Mat2", Class = "Autodesk.Revit.DB.Material" };

            var redir1 = new RedirectionResultModel { TruncatedItemCount = 2 };
            for (int i = 0; i < firstSwappedCount; i++)
            {
                redir1.Items.Add(new RedirectionAuditItem
                {
                    TargetElementId = (1000 + i).ToString(),
                    TargetCategory = "Walls",
                    ReferenceLocation = $"Param:{i}",
                    OldId = "10",
                    NewId = "20",
                    Phase = RedirectionPhase.Parameters,
                    Status = RedirectionItemStatus.Swapped,
                    Message = "Swapped"
                });
            }
            redir1.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "9001",
                TargetCategory = "Walls",
                ReferenceLocation = "Param:Warn1",
                OldId = "10",
                NewId = "20",
                Phase = RedirectionPhase.Parameters,
                Status = RedirectionItemStatus.Warning,
                Message = "First warning"
            });

            var redir2 = new RedirectionResultModel { TruncatedItemCount = 1 };
            for (int i = 0; i < secondSwappedCount; i++)
            {
                redir2.Items.Add(new RedirectionAuditItem
                {
                    TargetElementId = (5000 + i).ToString(),
                    TargetCategory = "Floors",
                    ReferenceLocation = $"Param:R2_{i}",
                    OldId = "30",
                    NewId = "40",
                    Phase = RedirectionPhase.Parameters,
                    Status = RedirectionItemStatus.Swapped,
                    Message = "Swapped"
                });
            }
            redir2.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "9002",
                TargetCategory = "Floors",
                ReferenceLocation = "Param:Fail1",
                OldId = "30",
                NewId = "40",
                Phase = RedirectionPhase.Parameters,
                Status = RedirectionItemStatus.Failed,
                Message = "Second failure"
            });

            var results = new List<SerializationResultModel>
            {
                new SerializationResultModel(model1) { RedirectionResult = redir1 },
                new SerializationResultModel(model2) { RedirectionResult = redir2 }
            };

            ExecutionSummaryViewModel vm = StandardsExecutionSummaryBuilder.Build(
                Array.Empty<ImportLogItem>(),
                results,
                failureReport: null,
                fileDialogService: new FakeFileDialogService());

            int swappedRows = vm.Rows.Count(r => r.ActionOrStatus == nameof(RedirectionItemStatus.Swapped));
            int warningRows = vm.Rows.Count(r => r.ActionOrStatus == nameof(RedirectionItemStatus.Warning));
            int failedRows = vm.Rows.Count(r => r.ActionOrStatus == nameof(RedirectionItemStatus.Failed));

            Assert.AreEqual(maxItems, swappedRows, "Non-alert rows must be capped globally at DefaultMaxItems.");
            Assert.AreEqual(1, warningRows, "Warning rows must always be retained.");
            Assert.AreEqual(1, failedRows, "Failed rows must always be retained.");
            Assert.AreEqual(maxItems + 2, vm.Rows.Count);
            Assert.AreEqual(2 + 1 + expectedOmitted, vm.TruncatedItemCount,
                "TruncatedItemCount must combine upstream counts with globally omitted non-alert rows.");
            Assert.IsTrue(vm.HasTruncatedNotice);
            Assert.That(vm.TruncatedNotice, Does.Contain((2 + 1 + expectedOmitted).ToString()));
        }
    }
}
