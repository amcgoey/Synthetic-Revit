using System;
using System.Collections.Generic;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates.Services
{
    /// <summary>
    /// Port abstracting child dialogs and modeless review windows for <c>MergeDuplicatesViewModel</c>.
    /// </summary>
    public interface IMergeDuplicatesDialogService
    {
        /// <summary>
        /// Prompts the user to select straggler candidates to add to <paramref name="clusterName"/>.
        /// Returns the selected <see cref="StragglerOption.Key"/> values, or <c>null</c> if cancelled.
        /// </summary>
        IReadOnlyList<string>? SelectStragglers(
            string clusterName,
            string categoryName,
            IReadOnlyList<StragglerOption> options);

        /// <summary>
        /// Prompts the user to pick an item to move from <paramref name="sourceClusterName"/>.
        /// Returns the selected item's key, or <c>null</c> if cancelled.
        /// </summary>
        string? SelectItemToMove(
            string sourceClusterName,
            IReadOnlyList<(string DisplayName, string Key)> items);

        /// <summary>
        /// Prompts the user to pick a target cluster for <paramref name="itemName"/>.
        /// Returns the selected target cluster's key, or <c>null</c> if cancelled.
        /// </summary>
        string? SelectTargetCluster(
            string itemName,
            IReadOnlyList<(string DisplayName, string Key)> targetClusters);

        /// <summary>
        /// Opens or focuses a modeless detailed review window for <paramref name="cluster"/>,
        /// deduplicating open windows per cluster.
        /// </summary>
        void ShowDetailedReview(
            DuplicateClusterModel cluster,
            Action<DuplicateClusterModel> onCommit,
            Action<DuplicateClusterModel> onMoveItem);

        /// <summary>
        /// Enables or disables all currently tracked open child review windows (e.g. during atomic merge mutations).
        /// </summary>
        void SetChildWindowsEnabled(bool isEnabled);

        /// <summary>
        /// Closes all tracked open child review windows (e.g. when the parent window closes).
        /// </summary>
        void CloseAllChildWindows();
    }
}
