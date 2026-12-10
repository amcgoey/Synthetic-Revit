using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.Features.MergeDuplicates.Logic
{
    [TestFixture]
    [UnitTest]
    [Parallelizable(ParallelScope.All)]
    public class MergeDuplicatesModelsTests
    {
        [Test]
        public void SelectedCandidatesHarvestResult_DistinguishesEmptySelectionFromNonEmpty()
        {
            var empty = new SelectedCandidatesHarvestResult(0, Array.Empty<ElementModel>());
            Assert.That(empty.SelectedElementCount, Is.EqualTo(0));
            Assert.That(empty.CandidateElements, Is.Empty);

            var nonEmptyNoDupes = new SelectedCandidatesHarvestResult(3, Array.Empty<ElementModel>());
            Assert.That(nonEmptyNoDupes.SelectedElementCount, Is.EqualTo(3));
            Assert.That(nonEmptyNoDupes.CandidateElements, Is.Empty);
        }

        [Test]
        public void StragglerOption_ValidatesDisplayNameAndKey()
        {
            var option = new StragglerOption("Door A (Family)", "uid-123");
            Assert.That(option.DisplayName, Is.EqualTo("Door A (Family)"));
            Assert.That(option.Key, Is.EqualTo("uid-123"));

            Assert.Throws<ArgumentException>(() => new StragglerOption("", "uid-123"));
            Assert.Throws<ArgumentException>(() => new StragglerOption("Door A", " "));
        }

        [Test]
        public void MergePlanRequest_CapturesImmutableSnapshotAndDeterministicClusterKey()
        {
            var cluster = new DuplicateClusterModel
            {
                ClusterName = "Doors: Single-Flush Duplicates"
            };
            var primary = new DuplicateItemModel
            {
                ItemName = "Single-Flush",
                RevitElementId = new ElementIdModel { UniqueId = "uid-primary-1" }
            };
            cluster.Items.Add(primary);
            cluster.UpdatePrimaryItem(primary);

            var sourceList = new List<DuplicateClusterModel> { cluster };
            var request = new MergePlanRequest(sourceList);
            sourceList.Clear();

            Assert.That(request.Clusters.Count, Is.EqualTo(1));
            Assert.That(
                MergePlanRequest.GetClusterKey(cluster),
                Is.EqualTo("Doors: Single-Flush Duplicates::uid-primary-1"));
        }

        [Test]
        public void MergeBatchOutcome_PreservesImmutableCollections()
        {
            var keys = new List<string> { "k1" };
            var reports = new List<MergeExecutionReport>
            {
                new MergeExecutionReport { ClusterName = "C1", ExecutionSuccessStatus = true }
            };
            var failures = new List<FailureRecord>();

            var outcome = new MergeBatchOutcome(
                succeeded: true,
                wasCancelled: false,
                succeededClusterKeys: keys,
                clusterReports: reports,
                failureRecords: failures,
                step6LogPath: "step6.json",
                deletionErrorLogPath: null);

            keys.Add("k2");
            reports.Clear();

            Assert.That(outcome.Succeeded, Is.True);
            Assert.That(outcome.WasCancelled, Is.False);
            Assert.That(outcome.SucceededClusterKeys, Is.EquivalentTo(new[] { "k1" }));
            Assert.That(outcome.ClusterReports.Count, Is.EqualTo(1));
            Assert.That(outcome.Step6LogPath, Is.EqualTo("step6.json"));
            Assert.That(outcome.DeletionErrorLogPath, Is.Null);
        }
    }
}
