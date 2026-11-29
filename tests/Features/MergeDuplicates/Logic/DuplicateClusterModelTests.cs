using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;
using Synthetic.Features.MergeDuplicates.ViewModels;

namespace SyntheticTests.Features.MergeDuplicates
{
    [TestFixture]
    [UnitTest]
    public class DuplicateClusterModelTests
    {
        [Test]
        public void CommitToQueue_ShouldUpdateClusterParameterResolutions_WithWinningValues()
        {
            // Arrange
            var cluster = new DuplicateClusterModel();
            var detailVM = new MergeDetailedReviewViewModel(cluster);

            var mapping = new TypeMappingModel();
            var row = new ParameterDiffRowModel
            {
                ParameterName = "LineWidth",
                IsApproved = true
            };

            var elementId1 = new ElementIdModel { Id = 101 };
            var elementId2 = new ElementIdModel { Id = 102 };

            // Add options for source and target values
            row.Options.Add(new ParameterValueOption { ElementId = elementId1, DisplayText = "1" });
            row.Options.Add(new ParameterValueOption { ElementId = elementId2, DisplayText = "2" });

            // Simulate target value winning
            row.WinningValueElementId = elementId2;

            mapping.ParameterResolutions.Add(row);
            cluster.TypeMappings.Add(mapping);

            // Act
            detailVM.CmdCommitToQueue.Execute(null);

            // Assert
            Assert.IsFalse(cluster.IsBlocked, "Cluster should be unblocked after committing.");
            Assert.IsTrue(cluster.ParameterResolutions.ContainsKey("LineWidth"), "Cluster resolutions dictionary should contain the parameter.");
            Assert.AreEqual(elementId2, cluster.ParameterResolutions["LineWidth"], "Winning value ElementId should match selection.");
        }

        [Test]
        public void CommitToQueue_ShouldInvokeCommitCallbackAndCloseAction()
        {
            // Arrange
            var cluster = new DuplicateClusterModel();
            DuplicateClusterModel? committedCluster = null;
            bool closed = false;
            var detailVM = new MergeDetailedReviewViewModel(
                cluster,
                commitCallback: c => committedCluster = c);
            detailVM.CloseAction = () => closed = true;

            // Act
            detailVM.CmdCommitToQueue.Execute(null);

            // Assert
            Assert.AreSame(cluster, committedCluster);
            Assert.IsTrue(closed);
        }

        [Test]
        public void MoveItem_WhenOneOrFewerItemsRemain_ShouldInvokeCloseAction()
        {
            // Arrange
            var cluster = new DuplicateClusterModel();
            cluster.Items.Add(new DuplicateItemModel { ItemName = "OnlyItem" });

            bool moved = false;
            bool closed = false;
            var detailVM = new MergeDetailedReviewViewModel(
                cluster,
                moveItemCallback: _ => moved = true);
            detailVM.CloseAction = () => closed = true;

            // Act
            detailVM.CmdMoveItem.Execute(null);

            // Assert
            Assert.IsTrue(moved);
            Assert.IsTrue(closed);
        }

        [Test]
        public void MergeQueueViewModel_RemoveAndClear_ShouldInvokeOnRemovedCallback()
        {
            // Arrange
            var removed = new List<DuplicateClusterModel>();
            var queueVM = new MergeQueueViewModel(c => removed.Add(c));
            var c1 = new DuplicateClusterModel { ClusterName = "Cluster1" };
            var c2 = new DuplicateClusterModel { ClusterName = "Cluster2" };
            var c3 = new DuplicateClusterModel { ClusterName = "Cluster3" };
            queueVM.QueuedClusters.Add(c1);
            queueVM.QueuedClusters.Add(c2);
            queueVM.QueuedClusters.Add(c3);

            // Act
            queueVM.CmdRemoveFromQueue.Execute(c2);

            // Assert
            Assert.AreEqual(2, queueVM.QueuedClusters.Count);
            Assert.AreEqual(1, removed.Count);
            Assert.AreSame(c2, removed[0]);

            // Act
            queueVM.CmdClearQueue.Execute(null);

            // Assert
            Assert.AreEqual(0, queueVM.QueuedClusters.Count);
            Assert.AreEqual(3, removed.Count);
            Assert.AreSame(c1, removed[1]);
            Assert.AreSame(c3, removed[2]);
        }
    }
}
