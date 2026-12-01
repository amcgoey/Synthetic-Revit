using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Platform.Revit;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class StandardsReportGeneratorTests
    {
        [Test]
        public void GenerateMarkdown_WithoutFailureReport_OmitsFailureTelemetrySection()
        {
            var items = new List<ImportLogItem>
            {
                new ImportLogItem
                {
                    Action = StandardsPipelineConstants.ActionCreated,
                    Class = "TextNoteType",
                    ElementName = "1/8 Arial",
                    Message = "Created successfully."
                }
            };

            string markdown = StandardsReportGenerator.GenerateMarkdown(items);

            Assert.That(markdown, Does.Contain("| **Elements Created** | 1 |"));
            Assert.That(markdown, Does.Contain("| Created | TextNoteType | 1/8 Arial | Created successfully. |"));
            Assert.That(markdown, Does.Not.Contain("## Failure & Warning Telemetry"));
        }

        [Test]
        public void GenerateMarkdown_WithFailureReportRecords_RendersSuppressedWarningsTable()
        {
            var items = new List<ImportLogItem>
            {
                new ImportLogItem
                {
                    Action = StandardsPipelineConstants.ActionUpdated,
                    Class = "Material",
                    ElementName = "Concrete",
                    Message = "Updated."
                }
            };

            var report = new FailureProcessingReport();
            report.AddRecord(new FailureRecord(
                Guid.NewGuid(),
                FailureSeverityLevel.Warning,
                "Duplicate type mark | ignored",
                new[] { 101L, 102L },
                FailureHandlingAction.Deleted,
                "Host:Concrete"));

            string markdown = StandardsReportGenerator.GenerateMarkdown(items, report);

            Assert.That(markdown, Does.Contain("## Failure & Warning Telemetry"));
            Assert.That(markdown, Does.Contain("Warning"));
            Assert.That(markdown, Does.Contain("Deleted"));
            Assert.That(markdown, Does.Contain("Host:Concrete"));
            Assert.That(markdown, Does.Contain("Duplicate type mark \\| ignored"));
        }

        [Test]
        public void GenerateMarkdown_CountsRolledBackItemsInErrors()
        {
            var items = new List<ImportLogItem>
            {
                new ImportLogItem
                {
                    Action = StandardsPipelineConstants.ActionRolledBack,
                    Class = "TextNoteType",
                    ElementName = "1/4 Arial",
                    Message = "Rolled back due to failure in another item."
                }
            };

            string markdown = StandardsReportGenerator.GenerateMarkdown(items);

            Assert.That(markdown, Does.Contain("| **Errors / Failed** | 1 |"));
            Assert.That(markdown, Does.Contain("| Rolled Back | TextNoteType | 1/4 Arial | Rolled back due to failure in another item. |"));
        }
    }
}
