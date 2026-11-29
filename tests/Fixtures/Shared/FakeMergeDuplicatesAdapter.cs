using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Synthetic.Features.MergeDuplicates.Adapters;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.Fixtures
{
    public sealed class FakeMergeDuplicatesAdapter : IMergeDuplicatesAdapter
    {
        public List<ElementModel> AllCandidates { get; } = new List<ElementModel>();
        public SelectedCandidatesHarvestResult? SelectedCandidatesResult { get; set; }
        public List<StragglerOption> StragglerOptions { get; } = new List<StragglerOption>();
        public List<ElementModel> StragglerCandidates { get; } = new List<ElementModel>();

        public Func<MergePlanRequest, CancellationToken, IProgress<ProgressState>?, MergeBatchOutcome>? ExecuteMergePlanHandler { get; set; }

        public int HarvestAllCallCount { get; private set; }
        public int HarvestSelectedCallCount { get; private set; }
        public int GetStragglerOptionsCallCount { get; private set; }
        public int HarvestByIdsCallCount { get; private set; }
        public List<MergePlanRequest> ExecutedRequests { get; } = new List<MergePlanRequest>();

        public IReadOnlyList<ElementModel> HarvestAllCandidates(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HarvestAllCallCount++;
            return AllCandidates.ToList().AsReadOnly();
        }

        public SelectedCandidatesHarvestResult HarvestSelectedCandidates(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HarvestSelectedCallCount++;
            return SelectedCandidatesResult ?? new SelectedCandidatesHarvestResult(0, Array.Empty<ElementModel>());
        }

        public IReadOnlyList<StragglerOption> GetStragglerOptions(
            string categoryName,
            IReadOnlyCollection<string> existingKeys,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetStragglerOptionsCallCount++;
            return StragglerOptions
                .Where(o => existingKeys == null || !existingKeys.Contains(o.Key))
                .ToList()
                .AsReadOnly();
        }

        public IReadOnlyList<ElementModel> HarvestCandidatesByIds(
            IReadOnlyCollection<string> keys,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HarvestByIdsCallCount++;
            if (keys == null || keys.Count == 0)
            {
                return Array.Empty<ElementModel>();
            }

            var keySet = new HashSet<string>(keys, StringComparer.Ordinal);
            return StragglerCandidates
                .Concat(AllCandidates)
                .Where(m => m.ElementId?.UniqueId != null && keySet.Contains(m.ElementId.UniqueId))
                .ToList()
                .AsReadOnly();
        }

        public MergeBatchOutcome ExecuteMergePlan(
            MergePlanRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null)
        {
            ExecutedRequests.Add(request);

            if (ExecuteMergePlanHandler != null)
            {
                return ExecuteMergePlanHandler(request, cancellationToken, progress);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return new MergeBatchOutcome(
                    succeeded: false,
                    wasCancelled: true,
                    succeededClusterKeys: Array.Empty<string>(),
                    clusterReports: Array.Empty<MergeExecutionReport>(),
                    failureRecords: Array.Empty<FailureRecord>(),
                    step6LogPath: null,
                    deletionErrorLogPath: null,
                    errorMessage: "Merge cancelled.");
            }

            progress?.Report(new ProgressState { ProgressIndex = 1, MaximumBounds = 1, TaskDescription = "Merged", IsCompleted = true });
            var keys = request.Clusters.Select(MergePlanRequest.GetClusterKey).ToList();
            return new MergeBatchOutcome(
                succeeded: true,
                wasCancelled: false,
                succeededClusterKeys: keys,
                clusterReports: Array.Empty<MergeExecutionReport>(),
                failureRecords: Array.Empty<FailureRecord>(),
                step6LogPath: null,
                deletionErrorLogPath: null);
        }
    }
}
