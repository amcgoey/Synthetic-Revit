using System;
using System.Collections.Generic;
using System.Threading;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates.Adapters
{
    /// <summary>
    /// Single-seam CQS adapter isolating all Revit database harvesting and duplicate-merge execution
    /// behind pure POCO snapshots and typed outcome objects.
    /// </summary>
    public interface IMergeDuplicatesAdapter
    {
        /// <summary>
        /// Performs full-model Duplicate Candidate Harvesting, returning pure POCO <see cref="ElementModel"/>s
        /// with live Revit references (<c>Element</c> and <c>Document</c>) stripped.
        /// </summary>
        IReadOnlyList<ElementModel> HarvestAllCandidates(CancellationToken cancellationToken = default);

        /// <summary>
        /// Performs Duplicate Candidate Harvesting over the active Revit selection,
        /// distinguishing an empty selection from a non-empty selection with zero duplicates.
        /// </summary>
        SelectedCandidatesHarvestResult HarvestSelectedCandidates(CancellationToken cancellationToken = default);

        /// <summary>
        /// Returns candidate straggler options matching <paramref name="categoryName"/>,
        /// excluding elements whose <c>UniqueId</c> is in <paramref name="existingKeys"/>.
        /// </summary>
        IReadOnlyList<StragglerOption> GetStragglerOptions(
            string categoryName,
            IReadOnlyCollection<string> existingKeys,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Harvests pure POCO <see cref="ElementModel"/>s for the specified <c>UniqueId</c> keys.
        /// </summary>
        IReadOnlyList<ElementModel> HarvestCandidatesByIds(
            IReadOnlyCollection<string> keys,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Executes the merge plan atomically inside a guarded <c>TransactionGroup</c>
        /// with per-cluster failure isolation and full rollback on cancellation.
        /// </summary>
        MergeBatchOutcome ExecuteMergePlan(
            MergePlanRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null);
    }
}
