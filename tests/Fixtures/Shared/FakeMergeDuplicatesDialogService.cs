using System;
using System.Collections.Generic;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Features.MergeDuplicates.Services;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.Fixtures
{
    public sealed class FakeMergeDuplicatesDialogService : IMergeDuplicatesDialogService
    {
        public IReadOnlyList<string>? StragglersToReturn { get; set; }
        public string? ItemKeyToMoveToReturn { get; set; }
        public string? TargetClusterKeyToReturn { get; set; }

        public List<DuplicateClusterModel> DetailedReviewRequests { get; } = new List<DuplicateClusterModel>();
        public Action<DuplicateClusterModel>? LastOnCommitCallback { get; private set; }
        public Action<DuplicateClusterModel>? LastOnMoveItemCallback { get; private set; }
        public List<bool> ChildWindowsEnabledHistory { get; } = new List<bool>();
        public int CloseAllChildWindowsCallCount { get; private set; }

        public IReadOnlyList<string>? SelectStragglers(
            string clusterName,
            string categoryName,
            IReadOnlyList<StragglerOption> options)
        {
            return StragglersToReturn;
        }

        public string? SelectItemToMove(
            string sourceClusterName,
            IReadOnlyList<(string DisplayName, string Key)> items)
        {
            return ItemKeyToMoveToReturn;
        }

        public string? SelectTargetCluster(
            string itemName,
            IReadOnlyList<(string DisplayName, string Key)> targetClusters)
        {
            return TargetClusterKeyToReturn;
        }

        public void ShowDetailedReview(
            DuplicateClusterModel cluster,
            Action<DuplicateClusterModel> onCommit,
            Action<DuplicateClusterModel> onMoveItem)
        {
            DetailedReviewRequests.Add(cluster);
            LastOnCommitCallback = onCommit;
            LastOnMoveItemCallback = onMoveItem;
        }

        public void SetChildWindowsEnabled(bool isEnabled)
        {
            ChildWindowsEnabledHistory.Add(isEnabled);
        }

        public void CloseAllChildWindows()
        {
            CloseAllChildWindowsCallCount++;
        }
    }
}
