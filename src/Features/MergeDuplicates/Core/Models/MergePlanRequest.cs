using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates.Models
{
    /// <summary>
    /// Immutable dispatch-time snapshot of queued duplicate clusters to merge atomically.
    /// </summary>
    public sealed class MergePlanRequest
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="MergePlanRequest"/> class.
        /// </summary>
        /// <param name="clusters">The queued duplicate clusters to execute.</param>
        public MergePlanRequest(IEnumerable<DuplicateClusterModel> clusters)
        {
            if (clusters == null)
            {
                throw new ArgumentNullException(nameof(clusters));
            }

            Clusters = clusters.Where(c => c != null).ToList().AsReadOnly();
        }

        /// <summary>
        /// Gets the immutable list of duplicate clusters in this merge batch.
        /// </summary>
        public IReadOnlyList<DuplicateClusterModel> Clusters { get; }

        /// <summary>
        /// Computes the deterministic key used to match a cluster across batch execution and caller queue removal.
        /// </summary>
        /// <param name="cluster">The duplicate cluster.</param>
        /// <returns>A stable cluster key.</returns>
        public static string GetClusterKey(DuplicateClusterModel cluster)
        {
            if (cluster == null)
            {
                throw new ArgumentNullException(nameof(cluster));
            }

            string? primaryUniqueId = cluster.SelectedPrimary?.RevitElementId?.UniqueId;
            if (!string.IsNullOrWhiteSpace(primaryUniqueId))
            {
                return $"{cluster.ClusterName}::{primaryUniqueId}";
            }

            return cluster.ClusterName ?? string.Empty;
        }
    }
}
