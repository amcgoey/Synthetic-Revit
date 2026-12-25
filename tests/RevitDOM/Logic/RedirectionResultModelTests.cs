using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [UnitTest]
    public class RedirectionResultModelTests
    {
        [Test]
        public void DefaultConstructor_PreInitializesAllSixZeroedPhaseMetrics()
        {
            var result = new RedirectionResultModel();

            Assert.IsNotNull(result.PhaseMetrics);
            Assert.AreEqual(6, result.PhaseMetrics.Count);

            var expectedPhases = new[]
            {
                RedirectionPhase.InstanceAndTypeRemapping,
                RedirectionPhase.Parameters,
                RedirectionPhase.CategoryDefaultStyles,
                RedirectionPhase.CompoundStructures,
                RedirectionPhase.ViewCategoryOverrides,
                RedirectionPhase.ViewFilterAndElementOverrides
            };

            CollectionAssert.AreEqual(expectedPhases, result.PhaseMetrics.Select(m => m.Phase).ToList());
            Assert.IsTrue(result.PhaseMetrics.All(m => m.SwappedCount == 0 && m.Duration == TimeSpan.Zero));
            Assert.AreEqual(TimeSpan.Zero, result.TotalDuration);
            Assert.AreEqual(5000, RedirectionResultModel.DefaultMaxItems);
            Assert.IsNotNull(result.Items);
            Assert.IsEmpty(result.Items);
            Assert.AreEqual(0, result.TruncatedItemCount);
        }

        [Test]
        public void Totals_PreserveTotalSwappedCount_AndExposeCombinedTotalRedirectsCount()
        {
            var result = new RedirectionResultModel
            {
                InstancesCount = 7,
                ParametersCount = 5,
                CategoryStylesCount = 3,
                CompoundStructureLayersCount = 2,
                ViewGraphicOverridesCount = 11
            };

            Assert.AreEqual(21, result.TotalSwappedCount);
            Assert.AreEqual(28, result.TotalRedirectsCount);
        }

        [Test]
        public void RecordAuditItem_Itemized_CapsSwappedAtMaxItems_TracksTruncated_AndRetainsAllWarningsAndFailures()
        {
            var result = new RedirectionResultModel();

            for (int i = 0; i < 5; i++)
            {
                result.RecordAuditItem(new RedirectionAuditItem
                {
                    TargetElementId = i.ToString(),
                    TargetCategory = "Walls",
                    ReferenceLocation = "Parameter:Type",
                    OldId = "10",
                    NewId = "20",
                    Phase = RedirectionPhase.Parameters,
                    Status = RedirectionItemStatus.Swapped,
                    Message = $"Swapped {i}"
                }, RedirectionDetailLevel.Itemized, maxItems: 3);
            }

            result.RecordAuditItem(new RedirectionAuditItem
            {
                TargetElementId = "99",
                Phase = RedirectionPhase.Parameters,
                Status = RedirectionItemStatus.Warning,
                Message = "Warn 1"
            }, RedirectionDetailLevel.Itemized, maxItems: 3);

            result.RecordAuditItem(new RedirectionAuditItem
            {
                TargetElementId = "100",
                Phase = RedirectionPhase.CompoundStructures,
                Status = RedirectionItemStatus.Failed,
                Message = "Fail 1"
            }, RedirectionDetailLevel.Itemized, maxItems: 3);

            Assert.AreEqual(2, result.TruncatedItemCount);
            Assert.AreEqual(3, result.Items.Count(i => i.Status == RedirectionItemStatus.Swapped));
            Assert.AreEqual(1, result.Items.Count(i => i.Status == RedirectionItemStatus.Warning));
            Assert.AreEqual(1, result.Items.Count(i => i.Status == RedirectionItemStatus.Failed));
            Assert.AreEqual(5, result.Items.Count);
        }

        [Test]
        public void RecordAuditItem_SummaryOnly_OmitsSwappedWithoutTruncating_AndRetainsWarningsAndFailures()
        {
            var result = new RedirectionResultModel();

            result.RecordAuditItem(new RedirectionAuditItem
            {
                TargetElementId = "1",
                Phase = RedirectionPhase.InstanceAndTypeRemapping,
                Status = RedirectionItemStatus.Swapped,
                Message = "Instance swapped"
            }, RedirectionDetailLevel.SummaryOnly, maxItems: 0);

            result.RecordAuditItem(new RedirectionAuditItem
            {
                TargetElementId = "2",
                Phase = RedirectionPhase.ViewCategoryOverrides,
                Status = RedirectionItemStatus.Warning,
                Message = "Override warning"
            }, RedirectionDetailLevel.SummaryOnly, maxItems: 0);

            result.RecordAuditItem(new RedirectionAuditItem
            {
                TargetElementId = "3",
                Phase = RedirectionPhase.CompoundStructures,
                Status = RedirectionItemStatus.Failed,
                Message = "Compound structure failure"
            }, RedirectionDetailLevel.SummaryOnly, maxItems: 0);

            Assert.AreEqual(0, result.TruncatedItemCount);
            Assert.AreEqual(0, result.Items.Count(i => i.Status == RedirectionItemStatus.Swapped));
            Assert.AreEqual(1, result.Items.Count(i => i.Status == RedirectionItemStatus.Warning));
            Assert.AreEqual(1, result.Items.Count(i => i.Status == RedirectionItemStatus.Failed));
        }

        [Test]
        public void RecordAuditItem_NegativeMaxItems_ThrowsArgumentOutOfRangeException()
        {
            var result = new RedirectionResultModel();
            var item = new RedirectionAuditItem { Status = RedirectionItemStatus.Swapped };

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                result.RecordAuditItem(item, RedirectionDetailLevel.Itemized, maxItems: -1));
        }

        [Test]
        public void RecordAuditItem_NullItem_ThrowsArgumentNullException()
        {
            var result = new RedirectionResultModel();

            Assert.Throws<ArgumentNullException>(() =>
                result.RecordAuditItem(null!, RedirectionDetailLevel.Itemized));
        }

        [Test]
        public void JsonRoundTrip_IgnoresItems_PreservesExactlySixPhaseMetrics_AndSerializesEnumsAsStrings()
        {
            var original = new RedirectionResultModel
            {
                InstancesCount = 2,
                ParametersCount = 4,
                CategoryStylesCount = 1,
                CompoundStructureLayersCount = 3,
                ViewGraphicOverridesCount = 5,
                TotalDuration = TimeSpan.FromMilliseconds(125),
                TruncatedItemCount = 7
            };
            original.PhaseMetrics[0].SwappedCount = 2;
            original.PhaseMetrics[0].Duration = TimeSpan.FromMilliseconds(15);
            original.PhaseMetrics[1].SwappedCount = 4;
            original.PhaseMetrics[1].Duration = TimeSpan.FromMilliseconds(40);
            original.Warnings.Add("warn");
            original.Errors.Add("err");
            original.Items.Add(new RedirectionAuditItem
            {
                TargetElementId = "42",
                TargetCategory = "Walls",
                ReferenceLocation = "Parameter:Base Constraint",
                OldId = "101",
                NewId = "202",
                Phase = RedirectionPhase.Parameters,
                Status = RedirectionItemStatus.Swapped,
                Message = "Should not be serialized"
            });

            var settings = new JsonSerializerSettings
            {
                Converters = new List<JsonConverter> { new StringEnumConverter() }
            };

            string json = JsonConvert.SerializeObject(original, settings);
            Assert.That(json, Does.Not.Contain("\"Items\""));
            Assert.That(json, Does.Not.Contain("Should not be serialized"));
            Assert.That(json, Does.Contain("InstanceAndTypeRemapping"));
            Assert.That(json, Does.Contain("ViewFilterAndElementOverrides"));

            var roundTripped = JsonConvert.DeserializeObject<RedirectionResultModel>(json, settings);
            Assert.IsNotNull(roundTripped);
            Assert.AreEqual(6, roundTripped!.PhaseMetrics.Count);
            Assert.AreEqual(2, roundTripped.InstancesCount);
            Assert.AreEqual(4, roundTripped.ParametersCount);
            Assert.AreEqual(1, roundTripped.CategoryStylesCount);
            Assert.AreEqual(3, roundTripped.CompoundStructureLayersCount);
            Assert.AreEqual(5, roundTripped.ViewGraphicOverridesCount);
            Assert.AreEqual(13, roundTripped.TotalSwappedCount);
            Assert.AreEqual(15, roundTripped.TotalRedirectsCount);
            Assert.AreEqual(TimeSpan.FromMilliseconds(125), roundTripped.TotalDuration);
            Assert.AreEqual(7, roundTripped.TruncatedItemCount);
            Assert.AreEqual(2, roundTripped.PhaseMetrics[0].SwappedCount);
            Assert.AreEqual(TimeSpan.FromMilliseconds(15), roundTripped.PhaseMetrics[0].Duration);
            Assert.AreEqual(4, roundTripped.PhaseMetrics[1].SwappedCount);
            Assert.AreEqual(TimeSpan.FromMilliseconds(40), roundTripped.PhaseMetrics[1].Duration);
            Assert.IsEmpty(roundTripped.Items);
            CollectionAssert.AreEqual(new[] { "warn" }, roundTripped.Warnings);
            CollectionAssert.AreEqual(new[] { "err" }, roundTripped.Errors);
        }

        [Test]
        public void JsonDeserialize_LegacyJsonWithoutPhaseMetrics_RetainsSixZeroedDefaults()
        {
            const string legacyJson = "{\"InstancesCount\":3,\"ParametersCount\":2,\"CategoryStylesCount\":0,\"CompoundStructureLayersCount\":0,\"ViewGraphicOverridesCount\":0,\"Warnings\":[],\"Errors\":[]}";

            var result = JsonConvert.DeserializeObject<RedirectionResultModel>(legacyJson);

            Assert.IsNotNull(result);
            Assert.AreEqual(6, result!.PhaseMetrics.Count);
            Assert.AreEqual(3, result.InstancesCount);
            Assert.AreEqual(2, result.ParametersCount);
            Assert.AreEqual(5, result.TotalRedirectsCount);
            Assert.IsTrue(result.PhaseMetrics.All(m => m.SwappedCount == 0 && m.Duration == TimeSpan.Zero));
        }

        [Test]
        public void JsonRoundTrip_RedirectionAuditItem_PreservesAllFields()
        {
            var item = new RedirectionAuditItem
            {
                TargetElementId = "12345",
                TargetCategory = "Walls",
                ReferenceLocation = "Layer[0].MaterialId",
                OldId = "100",
                NewId = "200",
                Phase = RedirectionPhase.CompoundStructures,
                Status = RedirectionItemStatus.Warning,
                Message = "Sample warning"
            };

            string json = JsonConvert.SerializeObject(item);
            var roundTripped = JsonConvert.DeserializeObject<RedirectionAuditItem>(json);

            Assert.IsNotNull(roundTripped);
            Assert.AreEqual("12345", roundTripped!.TargetElementId);
            Assert.AreEqual("Walls", roundTripped.TargetCategory);
            Assert.AreEqual("Layer[0].MaterialId", roundTripped.ReferenceLocation);
            Assert.AreEqual("100", roundTripped.OldId);
            Assert.AreEqual("200", roundTripped.NewId);
            Assert.AreEqual(RedirectionPhase.CompoundStructures, roundTripped.Phase);
            Assert.AreEqual(RedirectionItemStatus.Warning, roundTripped.Status);
            Assert.AreEqual("Sample warning", roundTripped.Message);
        }
    }
}
