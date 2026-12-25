using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.MergeDuplicates;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.Features.MergeDuplicates.Logic
{
    [TestFixture]
    [UnitTest]
    [Parallelizable(ParallelScope.All)]
    public class MergeExecutionSummaryBuilderTests
    {
        private static RedirectionResultModel CreatePopulatedRedirectionResult(
            int instances = 2,
            int parameters = 3,
            int categoryStyles = 1,
            int compoundLayers = 0,
            int viewOverrides = 1,
            int truncated = 0,
            TimeSpan? phaseDuration = null)
        {
            TimeSpan duration = phaseDuration ?? TimeSpan.FromMilliseconds(15);
            var result = new RedirectionResultModel
            {
                InstancesCount = instances,
                ParametersCount = parameters,
                CategoryStylesCount = categoryStyles,
                CompoundStructureLayersCount = compoundLayers,
                ViewGraphicOverridesCount = viewOverrides,
                TruncatedItemCount = truncated,
                TotalDuration = TimeSpan.FromTicks(duration.Ticks * 6)
            };

            for (int i = 0; i < result.PhaseMetrics.Count; i++)
            {
                result.PhaseMetrics[i].Duration = duration;
                if (result.PhaseMetrics[i].Phase == RedirectionPhase.InstanceAndTypeRemapping)
                {
                    result.PhaseMetrics[i].SwappedCount = instances;
                }
                else if (result.PhaseMetrics[i].Phase == RedirectionPhase.Parameters)
                {
                    result.PhaseMetrics[i].SwappedCount = parameters;
                }
                else if (result.PhaseMetrics[i].Phase == RedirectionPhase.CategoryDefaultStyles)
                {
                    result.PhaseMetrics[i].SwappedCount = categoryStyles;
                }
                else if (result.PhaseMetrics[i].Phase == RedirectionPhase.CompoundStructures)
                {
                    result.PhaseMetrics[i].SwappedCount = compoundLayers;
                }
                else if (result.PhaseMetrics[i].Phase == RedirectionPhase.ViewCategoryOverrides)
                {
                    result.PhaseMetrics[i].SwappedCount = viewOverrides;
                }
            }

            return result;
        }

        [Test]
        public void Build_ZeroClusterBatch_ProducesValidSummaryWithoutThrowing()
        {
            var outcome = new MergeBatchOutcome(
                succeeded: true,
                wasCancelled: false,
                succeededClusterKeys: Array.Empty<string>(),
                clusterReports: Array.Empty<MergeExecutionReport>(),
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: null,
                deletionErrorLogPath: null);

            ExecutionSummaryViewModel vm = MergeExecutionSummaryBuilder.Build(outcome);

            Assert.AreEqual("Merge Execution Summary", vm.WindowTitle);
            Assert.AreEqual("Merge Complete", vm.HeaderTitle);
            Assert.That(vm.SummaryText, Does.Contain("No duplicate clusters"));
            Assert.That(vm.KpiCards.Count, Is.InRange(3, 5));
            Assert.IsTrue(vm.KpiCards.All(c => c.Value == 0));
            Assert.IsEmpty(vm.Rows);
            Assert.IsEmpty(vm.PhaseMetrics);
            Assert.IsEmpty(vm.FailureNotices);
            Assert.IsFalse(vm.HasPhaseMetrics);
            Assert.IsFalse(vm.HasWarnings);
            Assert.IsFalse(vm.HasTruncatedNotice);
            Assert.AreEqual("MergeDuplicatesSummary.md", vm.DefaultFileName);
            StringAssert.Contains("# Merge Complete", vm.GenerateMarkdown());
        }

        [Test]
        public void Build_NullRedirectionResult_HandlesGracefullyAndEmitsClusterRow()
        {
            var report = new MergeExecutionReport
            {
                ClusterName = "Doors: Flush",
                InstancesSwappedCount = 0,
                DuplicateTypesPurged = 1,
                ExecutionSuccessStatus = true,
                Duration = TimeSpan.FromMilliseconds(42.5),
                RedirectionResult = null
            };

            var outcome = new MergeBatchOutcome(
                succeeded: true,
                wasCancelled: false,
                succeededClusterKeys: new[] { "Doors: Flush::uid-1" },
                clusterReports: new[] { report },
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: @"C:\temp\step6.json",
                deletionErrorLogPath: null);

            ExecutionSummaryViewModel vm = MergeExecutionSummaryBuilder.Build(outcome);

            Assert.AreEqual(1, vm.Rows.Count);
            ExecutionSummaryRow clusterRow = vm.Rows[0];
            Assert.AreEqual("Doors: Flush", clusterRow.GroupKey);
            Assert.AreEqual("Cluster", clusterRow.Category);
            Assert.AreEqual("Merged", clusterRow.ActionOrStatus);
            Assert.IsEmpty(vm.PhaseMetrics);
            Assert.IsFalse(vm.HasPhaseMetrics);
            Assert.AreEqual(1, vm.KpiCards.Single(c => c.Label == "Types Purged").Value);
            StringAssert.Contains("step6.json", vm.SummaryText);
        }

        [Test]
        public void Build_AggregatesSixPhases_TruncatesSwappedItemsGlobally_AndRetainsWarningsErrorsAndFailures()
        {
            RedirectionResultModel r1 = CreatePopulatedRedirectionResult(instances: 2, parameters: 3, truncated: 7, phaseDuration: TimeSpan.FromMilliseconds(10));
            r1.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "101",
                TargetCategory = "Doors",
                ReferenceLocation = "Type",
                OldId = "10",
                NewId = "20",
                Phase = RedirectionPhase.InstanceAndTypeRemapping,
                Status = RedirectionItemStatus.Swapped,
                Message = "Remapped symbol"
            });
            r1.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "102",
                TargetCategory = "Doors",
                ReferenceLocation = "Material",
                OldId = "11",
                NewId = "21",
                Phase = RedirectionPhase.Parameters,
                Status = RedirectionItemStatus.Warning,
                Message = "Read-only parameter skipped"
            });

            RedirectionResultModel r2 = CreatePopulatedRedirectionResult(instances: 1, parameters: 4, truncated: 3, phaseDuration: TimeSpan.FromMilliseconds(20));
            // Simulate hitting cross-cluster cap across r1 (1 swapped) + r2 (5005 swapped) => 6 omitted by global cap + 7 + 3 = 16 total truncated
            for (int i = 0; i < RedirectionResultModel.DefaultMaxItems + 5; i++)
            {
                r2.Items.Add(new RedirectionAuditItem
                {
                    TargetElementId = (200 + i).ToString(),
                    TargetCategory = "Walls",
                    ReferenceLocation = $"Param_{i}",
                    OldId = "30",
                    NewId = "40",
                    Phase = RedirectionPhase.Parameters,
                    Status = RedirectionItemStatus.Swapped,
                    Message = "Swapped parameter"
                });
            }
            r2.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "9999",
                TargetCategory = "Walls",
                ReferenceLocation = "CompoundStructure",
                OldId = "31",
                NewId = "41",
                Phase = RedirectionPhase.CompoundStructures,
                Status = RedirectionItemStatus.Failed,
                Message = "SetCompoundStructure threw"
            });

            var outcome = new MergeBatchOutcome(
                succeeded: true,
                wasCancelled: false,
                succeededClusterKeys: new[] { "c1", "c2" },
                clusterReports: new[]
                {
                    new MergeExecutionReport
                    {
                        ClusterName = "Cluster A",
                        InstancesSwappedCount = 2,
                        DuplicateTypesPurged = 1,
                        ExecutionSuccessStatus = true,
                        Duration = TimeSpan.FromMilliseconds(100),
                        RedirectionResult = r1
                    },
                    new MergeExecutionReport
                    {
                        ClusterName = "Cluster B",
                        InstancesSwappedCount = 1,
                        DuplicateTypesPurged = 2,
                        ExecutionSuccessStatus = true,
                        Duration = TimeSpan.FromMilliseconds(200),
                        RedirectionResult = r2
                    }
                },
                failureRecords: new[]
                {
                    new FailureRecord(
                        Guid.NewGuid(),
                        FailureSeverityLevel.Warning,
                        "Duplicate Mark value",
                        new long[] { 101, 102 },
                        FailureHandlingAction.Deleted,
                        "Cluster A")
                },
                step6LogPath: null,
                deletionErrorLogPath: null);

            ExecutionSummaryViewModel vm = MergeExecutionSummaryBuilder.Build(outcome);

            Assert.AreEqual(6, vm.PhaseMetrics.Count);
            Assert.AreEqual(3, vm.PhaseMetrics[0].SwappedCount, "InstanceAndTypeRemapping swapped counts should aggregate.");
            Assert.AreEqual(TimeSpan.FromMilliseconds(30), vm.PhaseMetrics[0].Duration);
            Assert.AreEqual(7, vm.PhaseMetrics[1].SwappedCount, "Parameters swapped counts should aggregate.");
            Assert.AreEqual(TimeSpan.FromMilliseconds(180), vm.TotalDuration);

            // Global cap on Swapped rows == 5000; Warning + Failed + 2 Cluster rows are all retained
            int swappedRows = vm.Rows.Count(r => r.ActionOrStatus == "Swapped");
            Assert.AreEqual(RedirectionResultModel.DefaultMaxItems, swappedRows);
            Assert.AreEqual(1, vm.Rows.Count(r => r.ActionOrStatus == "Warning"));
            Assert.AreEqual(1, vm.Rows.Count(r => r.ActionOrStatus == "Failed"));
            Assert.AreEqual(2, vm.Rows.Count(r => r.Category == "Cluster"));

            Assert.AreEqual(7 + 3 + 6, vm.TruncatedItemCount);
            Assert.IsTrue(vm.HasTruncatedNotice);

            Assert.AreEqual(1, vm.FailureNotices.Count);
            Assert.AreEqual("Warning", vm.FailureNotices[0].Severity);
            Assert.AreEqual("Deleted", vm.FailureNotices[0].ActionTaken);
            Assert.AreEqual("101, 102", vm.FailureNotices[0].ElementIdsDisplay);
            StringAssert.Contains("[Cluster A]", vm.FailureNotices[0].Description);
            StringAssert.Contains("Duplicate Mark value", vm.FailureNotices[0].Description);

            Assert.AreEqual(2, vm.KpiCards.Single(c => c.Label == "Clusters").Value);
            Assert.AreEqual(2, vm.KpiCards.Single(c => c.Label == "Succeeded").Value);
            Assert.AreEqual(3, vm.KpiCards.Single(c => c.Label == "Instances").Value);
            Assert.AreEqual(3, vm.KpiCards.Single(c => c.Label == "Types Purged").Value);
            Assert.AreEqual(0, vm.KpiCards.Single(c => c.Label == "Failed").Value);
        }

        [Test]
        public void Build_PartialFailureBatch_HighlightsErrorsAndRetainsMetrics()
        {
            var outcome = new MergeBatchOutcome(
                succeeded: false,
                wasCancelled: false,
                succeededClusterKeys: new[] { "c1" },
                clusterReports: new[]
                {
                    new MergeExecutionReport
                    {
                        ClusterName = "Succeeded Cluster",
                        InstancesSwappedCount = 4,
                        DuplicateTypesPurged = 1,
                        ExecutionSuccessStatus = true,
                        Duration = TimeSpan.FromMilliseconds(50),
                        RedirectionResult = CreatePopulatedRedirectionResult(instances: 4, parameters: 2)
                    },
                    new MergeExecutionReport
                    {
                        ClusterName = "Failed Cluster",
                        InstancesSwappedCount = 0,
                        DuplicateTypesPurged = 0,
                        ExecutionSuccessStatus = false,
                        ErrorMessage = "Primary element missing.",
                        Duration = TimeSpan.FromMilliseconds(5),
                        RedirectionResult = null
                    }
                },
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: null,
                deletionErrorLogPath: null,
                errorMessage: "One cluster failed.");

            ExecutionSummaryViewModel vm = MergeExecutionSummaryBuilder.Build(outcome);

            Assert.AreEqual("Merge Completed with Errors", vm.HeaderTitle);
            StringAssert.Contains("1 of 2", vm.SummaryText);
            StringAssert.Contains("One cluster failed.", vm.SummaryText);
            Assert.AreEqual(1, vm.KpiCards.Single(c => c.Label == "Succeeded").Value);
            Assert.AreEqual(1, vm.KpiCards.Single(c => c.Label == "Failed").Value);
            Assert.AreEqual("Error", vm.KpiCards.Single(c => c.Label == "Failed").SemanticKind);

            ExecutionSummaryRow failedRow = vm.Rows.Single(r => r.GroupKey == "Failed Cluster" && r.Category == "Cluster");
            Assert.AreEqual("Failed", failedRow.ActionOrStatus);
            StringAssert.Contains("Primary element missing.", failedRow.Details);
            Assert.AreEqual(6, vm.PhaseMetrics.Count);
        }

        [Test]
        public void Build_RolledBackCancelledBatch_ProjectsRollbackContextWithoutThrowing()
        {
            var outcome = new MergeBatchOutcome(
                succeeded: false,
                wasCancelled: true,
                succeededClusterKeys: Array.Empty<string>(),
                clusterReports: new[]
                {
                    new MergeExecutionReport
                    {
                        ClusterName = "Cancelled Cluster",
                        InstancesSwappedCount = 1,
                        DuplicateTypesPurged = 0,
                        ExecutionSuccessStatus = false,
                        ErrorMessage = "Rolled back due to batch cancellation.",
                        Duration = TimeSpan.FromMilliseconds(35),
                        RedirectionResult = CreatePopulatedRedirectionResult(instances: 1, parameters: 0)
                    }
                },
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: null,
                deletionErrorLogPath: null,
                errorMessage: "Cancelled by user.");

            ExecutionSummaryViewModel vm = MergeExecutionSummaryBuilder.Build(outcome);

            Assert.AreEqual("Merge Cancelled", vm.WindowTitle);
            Assert.AreEqual("Merge Cancelled & Rolled Back", vm.HeaderTitle);
            StringAssert.Contains("Cancelled by user.", vm.SummaryText);
            Assert.AreEqual(0, vm.KpiCards.Single(c => c.Label == "Succeeded").Value);
            Assert.AreEqual(1, vm.KpiCards.Single(c => c.Label == "Failed").Value);
            ExecutionSummaryRow clusterRow = vm.Rows.Single(r => r.Category == "Cluster");
            Assert.AreEqual("Failed", clusterRow.ActionOrStatus);
            StringAssert.Contains("Rolled back", clusterRow.Details);
        }

        [Test]
        public void JsonConvert_RoundTripsListOfMergeExecutionReport_WithStringEnumsAndIgnoringItems()
        {
            RedirectionResultModel redirection = CreatePopulatedRedirectionResult(instances: 3, parameters: 5, truncated: 2);
            redirection.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "500",
                TargetCategory = "Doors",
                ReferenceLocation = "Type",
                OldId = "1",
                NewId = "2",
                Phase = RedirectionPhase.InstanceAndTypeRemapping,
                Status = RedirectionItemStatus.Swapped,
                Message = "Should not be serialized"
            });
            redirection.Warnings.Add("Minor warning");
            redirection.Errors.Add("Sample error");

            var original = new List<MergeExecutionReport>
            {
                new MergeExecutionReport
                {
                    ClusterName = "Doors: Test",
                    InstancesSwappedCount = 3,
                    DuplicateTypesPurged = 1,
                    ExecutionSuccessStatus = false,
                    ErrorMessage = "Sample error",
                    Duration = TimeSpan.FromMilliseconds(125.5),
                    RedirectionResult = redirection
                }
            };

            var settings = new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                Converters = new List<JsonConverter> { new StringEnumConverter() }
            };

            string json = JsonConvert.SerializeObject(original, settings);
            JArray parsed = JArray.Parse(json);
            JObject reportObj = (JObject)parsed[0];
            JObject redirObj = (JObject)reportObj["RedirectionResult"]!;

            // Items must be excluded via [JsonIgnore]
            Assert.IsNull(redirObj["Items"]);
            // Enums must serialize as strings
            Assert.AreEqual("InstanceAndTypeRemapping", redirObj["PhaseMetrics"]![0]!["Phase"]!.Value<string>());

            // Round-trip deserialization
            List<MergeExecutionReport>? roundTripped =
                JsonConvert.DeserializeObject<List<MergeExecutionReport>>(json, settings);

            Assert.IsNotNull(roundTripped);
            Assert.AreEqual(1, roundTripped!.Count);
            MergeExecutionReport report = roundTripped[0];
            Assert.AreEqual("Doors: Test", report.ClusterName);
            Assert.AreEqual(3, report.InstancesSwappedCount);
            Assert.AreEqual(1, report.DuplicateTypesPurged);
            Assert.IsFalse(report.ExecutionSuccessStatus);
            Assert.AreEqual("Sample error", report.ErrorMessage);
            Assert.AreEqual(TimeSpan.FromMilliseconds(125.5), report.Duration);
            Assert.IsNotNull(report.RedirectionResult);
            Assert.AreEqual(6, report.RedirectionResult!.PhaseMetrics.Count);
            Assert.AreEqual(RedirectionPhase.InstanceAndTypeRemapping, report.RedirectionResult.PhaseMetrics[0].Phase);
            Assert.AreEqual(3, report.RedirectionResult.PhaseMetrics[0].SwappedCount);
            Assert.AreEqual(2, report.RedirectionResult.TruncatedItemCount);
            Assert.IsEmpty(report.RedirectionResult.Items);
            CollectionAssert.AreEqual(new[] { "Minor warning" }, report.RedirectionResult.Warnings);
            CollectionAssert.AreEqual(new[] { "Sample error" }, report.RedirectionResult.Errors);
        }

        [Test]
        public void JsonConvert_DeserializesLegacyStep6Json_WithoutNewFields()
        {
            const string legacyJson = @"[
              {
                ""ClusterName"": ""Legacy Cluster"",
                ""InstancesSwappedCount"": 5,
                ""DuplicateTypesPurged"": 2,
                ""ExecutionSuccessStatus"": true,
                ""ErrorMessage"": null
              }
            ]";

            List<MergeExecutionReport>? reports = JsonConvert.DeserializeObject<List<MergeExecutionReport>>(legacyJson);

            Assert.IsNotNull(reports);
            Assert.AreEqual(1, reports!.Count);
            Assert.AreEqual("Legacy Cluster", reports[0].ClusterName);
            Assert.AreEqual(5, reports[0].InstancesSwappedCount);
            Assert.AreEqual(2, reports[0].DuplicateTypesPurged);
            Assert.IsTrue(reports[0].ExecutionSuccessStatus);
            Assert.IsNull(reports[0].ErrorMessage);
            Assert.IsNull(reports[0].RedirectionResult);
            Assert.AreEqual(TimeSpan.Zero, reports[0].Duration);
        }
    }
}
