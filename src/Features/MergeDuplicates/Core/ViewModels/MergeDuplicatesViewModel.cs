using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.MergeDuplicates.Adapters;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Features.MergeDuplicates.Services;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates.ViewModels
{
    /// <summary>
    /// Pure <c>Core</c> ViewModel for scanning, triaging, queuing, and merging duplicate elements
    /// over <see cref="ICoalescedRevitDispatcher{IMergeDuplicatesAdapter}"/>.
    /// </summary>
    public class MergeDuplicatesViewModel : ViewModelBase, IDisposable
    {
        private readonly ICoalescedRevitDispatcher<IMergeDuplicatesAdapter> _dispatcher;
        private readonly IMergeDuplicatesDialogService _dialogService;
        private readonly IUserPromptService _userPromptService;
        private readonly IExecutionSummaryDialogService _executionSummaryDialogService;
        private readonly IFileDialogService _fileDialogService;

        private ObservableCollection<DuplicateClusterModel> _scannedClusters;
        private MergeQueueViewModel _queueVM;
        private double _progressValue;
        private double _progressMax = 100;
        private bool _isExecutingMutation;
        private string _statusMessage = string.Empty;
        private bool _disposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="MergeDuplicatesViewModel"/> class.
        /// </summary>
        /// <param name="dispatcher">Coalesced Revit dispatcher bound to <see cref="IMergeDuplicatesAdapter"/>.</param>
        /// <param name="dialogService">Dialog and modeless review window service.</param>
        /// <param name="userPromptService">User prompt service for notifications.</param>
        /// <param name="executionSummaryDialogService">Shared execution summary dialog service.</param>
        /// <param name="fileDialogService">File dialog service for exporting summary logs.</param>
        /// <param name="initialClusters">Optional pre-scanned clusters from command startup.</param>
        public MergeDuplicatesViewModel(
            ICoalescedRevitDispatcher<IMergeDuplicatesAdapter> dispatcher,
            IMergeDuplicatesDialogService dialogService,
            IUserPromptService userPromptService,
            IExecutionSummaryDialogService executionSummaryDialogService,
            IFileDialogService fileDialogService,
            IEnumerable<DuplicateClusterModel>? initialClusters = null)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _userPromptService = userPromptService ?? throw new ArgumentNullException(nameof(userPromptService));
            _executionSummaryDialogService = executionSummaryDialogService ?? throw new ArgumentNullException(nameof(executionSummaryDialogService));
            _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));

            _dispatcher.IsBusyChanged += OnDispatcherIsBusyChanged;

            _scannedClusters = initialClusters != null
                ? new ObservableCollection<DuplicateClusterModel>(initialClusters)
                : new ObservableCollection<DuplicateClusterModel>();

            _queueVM = new MergeQueueViewModel(cluster =>
            {
                if (cluster != null && !_scannedClusters.Contains(cluster))
                {
                    _scannedClusters.Add(cluster);
                }
            });

            CmdScanModel = new RelayCommand(_ => _ = ExecuteScanModelAsync(), _ => !IsExecutingMutation);
            CmdLoadSelection = new RelayCommand(_ => _ = ExecuteLoadSelectionAsync(), _ => !IsExecutingMutation);
            CmdAddToQueue = new RelayCommand(ExecuteAddToQueue, _ => !IsBusy && !IsExecutingMutation);
            CmdProcessMerge = new RelayCommand(_ => _ = ExecuteProcessMergeAsync(), _ => !IsBusy && !IsExecutingMutation);
            CmdCancelScan = new RelayCommand(_ => ExecuteCancelScan(), _ => IsBusy);
            CmdMoveItem = new RelayCommand(ExecuteMoveItem, _ => !IsBusy && !IsExecutingMutation);
            CmdDetailedReview = new RelayCommand(ExecuteDetailedReview, _ => !IsExecutingMutation);
            CmdAddStragglers = new RelayCommand(p => _ = ExecuteAddStragglersAsync(p), _ => !IsBusy && !IsExecutingMutation);
            CmdRemoveFromQueue = new RelayCommand(ExecuteRemoveFromQueue, _ => !IsBusy && !IsExecutingMutation);
        }

        /// <summary>
        /// Gets a value indicating whether the dispatcher currently has an active or pending turn.
        /// </summary>
        public bool IsBusy => _dispatcher.IsBusy;

        /// <summary>
        /// Gets a value indicating whether an atomic merge mutation is currently executing.
        /// </summary>
        public bool IsExecutingMutation
        {
            get => _isExecutingMutation;
            private set
            {
                if (SetProperty(ref _isExecutingMutation, value))
                {
                    _dialogService.SetChildWindowsEnabled(!value);
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets the latest status message for the current session.
        /// </summary>
        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetProperty(ref _statusMessage, value);
        }

        /// <summary>
        /// Gets or sets the list of scanned duplicate clusters.
        /// </summary>
        public ObservableCollection<DuplicateClusterModel> ScannedClusters
        {
            get => _scannedClusters;
            set => SetProperty(ref _scannedClusters, value);
        }

        /// <summary>
        /// Gets or sets the merge queue view model.
        /// </summary>
        public MergeQueueViewModel QueueVM
        {
            get => _queueVM;
            set
            {
                if (SetProperty(ref _queueVM, value))
                {
                    OnPropertyChanged(nameof(QueuedClusters));
                }
            }
        }

        /// <summary>
        /// Gets the collection of duplicate clusters queued for merging.
        /// </summary>
        public ObservableCollection<DuplicateClusterModel>? QueuedClusters => QueueVM?.QueuedClusters;

        /// <summary>
        /// Gets or sets the current progress value.
        /// </summary>
        public double ProgressValue
        {
            get => _progressValue;
            set => SetProperty(ref _progressValue, value);
        }

        /// <summary>
        /// Gets or sets the maximum progress value.
        /// </summary>
        public double ProgressMax
        {
            get => _progressMax;
            set => SetProperty(ref _progressMax, value);
        }

        /// <summary>Gets the command to scan the model for duplicates.</summary>
        public ICommand CmdScanModel { get; }

        /// <summary>Gets the command to load the current Revit selection.</summary>
        public ICommand CmdLoadSelection { get; }

        /// <summary>Gets the command to add a cluster to the merge queue.</summary>
        public ICommand CmdAddToQueue { get; }

        /// <summary>Gets the command to remove a cluster from the merge queue.</summary>
        public ICommand CmdRemoveFromQueue { get; }

        /// <summary>Gets the command to execute the merge queue.</summary>
        public ICommand CmdProcessMerge { get; }

        /// <summary>Gets the command to cancel an active turn.</summary>
        public ICommand CmdCancelScan { get; }

        /// <summary>Gets the command to move an item from one cluster to another.</summary>
        public ICommand CmdMoveItem { get; }

        /// <summary>Gets the command to launch the detailed review window for a cluster.</summary>
        public ICommand CmdDetailedReview { get; }

        /// <summary>Gets the command to add straggler elements to a duplicate cluster.</summary>
        public ICommand CmdAddStragglers { get; }

        private void OnDispatcherIsBusyChanged(object? sender, EventArgs e)
        {
            OnPropertyChanged(nameof(IsBusy));
            CommandManager.InvalidateRequerySuggested();
        }

        private HashSet<string> GetQueuedClusterKeys()
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (QueuedClusters == null) return keys;

            foreach (DuplicateClusterModel cluster in QueuedClusters)
            {
                keys.Add(MergePlanRequest.GetClusterKey(cluster));
            }

            return keys;
        }

        private void ProcessAndLoadCandidates(IReadOnlyList<ElementModel> candidates)
        {
            ObservableCollection<DuplicateClusterModel> built =
                MergeAnalysisEngine.BuildClustersFromModels(candidates, CancellationToken.None);

            HashSet<string> queuedKeys = GetQueuedClusterKeys();
            var processedList = new List<DuplicateClusterModel>();

            foreach (DuplicateClusterModel cluster in built)
            {
                MergeAnalysisEngine.RunDeepScan(cluster, CancellationToken.None);
                MergeAnalysisEngine.GenerateRecommendations(cluster);

                string key = MergePlanRequest.GetClusterKey(cluster);
                if (!queuedKeys.Contains(key))
                {
                    processedList.Add(cluster);
                }
            }

            ScannedClusters = new ObservableCollection<DuplicateClusterModel>(processedList);
        }

        private async Task ExecuteScanModelAsync()
        {
            RevitDispatchOutcome<IReadOnlyList<ElementModel>> outcome = await _dispatcher.DispatchAsync(
                (adapter, ct) => adapter.HarvestAllCandidates(ct),
                RevitDispatchMode.CoalesceLatest);

            if (!outcome.IsSuccess)
            {
                HandleNonSuccessDispatch(outcome.Status, outcome.ErrorMessage, "Scan Model");
                return;
            }

            IReadOnlyList<ElementModel> candidates = outcome.Value ?? Array.Empty<ElementModel>();
            ProcessAndLoadCandidates(candidates);
            StatusMessage = $"Scan complete: {ScannedClusters.Count} cluster(s) ready for triage.";
        }

        private async Task ExecuteLoadSelectionAsync()
        {
            RevitDispatchOutcome<SelectedCandidatesHarvestResult> outcome = await _dispatcher.DispatchAsync(
                (adapter, ct) => adapter.HarvestSelectedCandidates(ct),
                RevitDispatchMode.CoalesceLatest);

            if (!outcome.IsSuccess)
            {
                HandleNonSuccessDispatch(outcome.Status, outcome.ErrorMessage, "Load Selection");
                return;
            }

            SelectedCandidatesHarvestResult? result = outcome.Value;
            if (result == null || result.SelectedElementCount == 0)
            {
                _userPromptService.ShowMessage(
                    "Please select one or more elements in the Revit document first.",
                    "Load Selection");
                return;
            }

            ProcessAndLoadCandidates(result.CandidateElements);
            if (ScannedClusters.Count == 0)
            {
                _userPromptService.ShowMessage(
                    "No duplicate clusters were found in the current selection.",
                    "Load Selection");
            }
            else
            {
                StatusMessage = $"Loaded {ScannedClusters.Count} cluster(s) from selection.";
            }
        }

        private void ExecuteAddToQueue(object? parameter)
        {
            if (parameter is not DuplicateClusterModel cluster) return;

            MergeAnalysisEngine.RunDeepScan(cluster, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(cluster);

            bool hasSchemaMismatch = cluster.HasSchemaMismatch;
            bool hasConflicts = false;

            foreach (TypeMappingModel mapping in cluster.TypeMappings)
            {
                if (mapping.ParameterResolutions.Any(r => r.HasConflict || r.IsSchemaMismatch))
                {
                    hasConflicts = true;
                }
            }

            int resolutionsCount = cluster.ParameterResolutions?.Count ?? 0;
            bool isBlocked = (hasSchemaMismatch || hasConflicts) && (resolutionsCount == 0);

            if (isBlocked)
            {
                cluster.IsBlocked = true;
                ExecuteDetailedReview(cluster);
                return;
            }

            cluster.IsBlocked = false;
            if (QueueVM != null && !QueueVM.QueuedClusters.Contains(cluster))
            {
                QueueVM.QueuedClusters.Add(cluster);
                ScannedClusters.Remove(cluster);
            }
        }

        private void ExecuteMoveItem(object? parameter)
        {
            if (parameter is not DuplicateClusterModel sourceCluster) return;
            if (sourceCluster.Items == null || sourceCluster.Items.Count == 0) return;

            var itemEntries = sourceCluster.Items
                .Select((item, idx) => (
                    Model: item,
                    DisplayName: item.ItemName,
                    Key: item.RevitElementId?.UniqueId ?? $"item-{idx}"))
                .ToList();

            string? selectedItemKey = _dialogService.SelectItemToMove(
                sourceCluster.ClusterName,
                itemEntries.Select(e => (e.DisplayName, e.Key)).ToList());
            if (string.IsNullOrEmpty(selectedItemKey)) return;

            DuplicateItemModel? itemToMove = itemEntries
                .FirstOrDefault(e => string.Equals(e.Key, selectedItemKey, StringComparison.Ordinal))
                .Model;

            if (itemToMove == null) return;

            var targetEntries = ScannedClusters
                .Where(c => !ReferenceEquals(c, sourceCluster))
                .Select((c, idx) => (
                    Model: c,
                    DisplayName: c.ClusterName,
                    Key: $"{MergePlanRequest.GetClusterKey(c)}#{idx}"))
                .ToList();

            if (targetEntries.Count == 0)
            {
                _userPromptService.ShowMessage(
                    "There are no other clusters available to move this item to.",
                    "Move Item");
                return;
            }

            string? selectedTargetKey = _dialogService.SelectTargetCluster(
                itemToMove.ItemName,
                targetEntries.Select(e => (e.DisplayName, e.Key)).ToList());
            if (string.IsNullOrEmpty(selectedTargetKey)) return;

            DuplicateClusterModel? targetCluster = targetEntries
                .FirstOrDefault(e => string.Equals(e.Key, selectedTargetKey, StringComparison.Ordinal))
                .Model;

            if (targetCluster == null) return;

            sourceCluster.Items.Remove(itemToMove);
            targetCluster.Items.Add(itemToMove);

            if (itemToMove.IsPrimary && sourceCluster.Items.Count > 0)
            {
                DuplicateItemModel newPrimary = sourceCluster.Items.OrderBy(i => i.ItemName.Length).First();
                sourceCluster.UpdatePrimaryItem(newPrimary);
            }

            if (itemToMove.IsPrimary)
            {
                targetCluster.UpdatePrimaryItem(itemToMove);
            }
            else if (targetCluster.SelectedPrimary == null && targetCluster.Items.Count > 0)
            {
                DuplicateItemModel newPrimary = targetCluster.Items.OrderBy(i => i.ItemName.Length).First();
                targetCluster.UpdatePrimaryItem(newPrimary);
            }

            MergeAnalysisEngine.RunDeepScan(sourceCluster, CancellationToken.None);
            MergeAnalysisEngine.RunDeepScan(targetCluster, CancellationToken.None);

            if (sourceCluster.Items.Count <= 1)
            {
                ScannedClusters.Remove(sourceCluster);
            }
        }

        private void ExecuteDetailedReview(object? parameter)
        {
            if (parameter is not DuplicateClusterModel cluster) return;

            if (cluster.TypeMappings == null || cluster.TypeMappings.Count == 0)
            {
                MergeAnalysisEngine.RunDeepScan(cluster, CancellationToken.None);
                MergeAnalysisEngine.GenerateRecommendations(cluster);
            }

            _dialogService.ShowDetailedReview(
                cluster,
                onCommit: c =>
                {
                    c.IsBlocked = false;
                    if (QueueVM != null && !QueueVM.QueuedClusters.Contains(c))
                    {
                        QueueVM.QueuedClusters.Add(c);
                        ScannedClusters.Remove(c);
                    }
                },
                onMoveItem: c => ExecuteMoveItem(c));
        }

        private async Task ExecuteProcessMergeAsync()
        {
            if (QueueVM == null || QueueVM.QueuedClusters.Count == 0)
            {
                _userPromptService.ShowMessage("No merges in the queue to process.", "Merge Duplicates");
                return;
            }

            var request = new MergePlanRequest(QueueVM.QueuedClusters);
            ProgressValue = 0;
            ProgressMax = Math.Max(1, request.Clusters.Count);

            var progress = new Progress<ProgressState>(state =>
            {
                if (state == null) return;
                ProgressMax = Math.Max(1, state.MaximumBounds);
                ProgressValue = state.ProgressIndex;
                if (!string.IsNullOrWhiteSpace(state.TaskDescription))
                {
                    StatusMessage = state.TaskDescription;
                }
            });

            IsExecutingMutation = true;
            RevitDispatchOutcome<MergeBatchOutcome> outcome;
            try
            {
                outcome = await _dispatcher.DispatchAsync(
                    request,
                    (adapter, req, ct, prog) => adapter.ExecuteMergePlan(req, ct, prog),
                    RevitDispatchMode.RejectIfBusy,
                    progress);
            }
            finally
            {
                if (!_disposed)
                {
                    IsExecutingMutation = false;
                }
            }

            if (_disposed)
            {
                return;
            }

            if (!outcome.IsSuccess)
            {
                HandleNonSuccessDispatch(outcome.Status, outcome.ErrorMessage, "Merge Duplicates");
                return;
            }

            MergeBatchOutcome? batch = outcome.Value;
            if (batch == null)
            {
                _userPromptService.ShowMessage("Merge execution returned no outcome.", "Merge Duplicates");
                return;
            }

            if (batch.SucceededClusterKeys.Count > 0)
            {
                var succeededKeys = new HashSet<string>(batch.SucceededClusterKeys, StringComparer.Ordinal);
                List<DuplicateClusterModel> toRemove = QueueVM.QueuedClusters
                    .Where(c => succeededKeys.Contains(MergePlanRequest.GetClusterKey(c)))
                    .ToList();

                foreach (DuplicateClusterModel cluster in toRemove)
                {
                    QueueVM.QueuedClusters.Remove(cluster);
                }
            }

            if (batch.WasCancelled)
            {
                StatusMessage = "Merge cancelled and rolled back.";
                _userPromptService.ShowMessage(
                    batch.ErrorMessage ?? "Merge was cancelled and all changes were rolled back.",
                    "Merge Cancelled");
                return;
            }

            if (!batch.Succeeded)
            {
                StatusMessage = batch.ErrorMessage ?? "Merge completed with errors.";
                ExecutionSummaryViewModel errorSummaryVm = MergeExecutionSummaryBuilder.Build(batch, _fileDialogService);
                _executionSummaryDialogService.Show(errorSummaryVm);
                return;
            }

            ProgressValue = ProgressMax;
            StatusMessage = $"Successfully merged {batch.SucceededClusterKeys.Count} cluster(s).";
            ExecutionSummaryViewModel summaryVm = MergeExecutionSummaryBuilder.Build(batch, _fileDialogService);
            _executionSummaryDialogService.Show(summaryVm);
        }

        private void ExecuteCancelScan()
        {
            _dispatcher.CancelCurrent();
        }

        private void ExecuteRemoveFromQueue(object? parameter)
        {
            if (parameter is DuplicateClusterModel cluster)
            {
                QueueVM?.RemoveFromQueue(cluster);
            }
        }

        private async Task ExecuteAddStragglersAsync(object? parameter)
        {
            if (parameter is not DuplicateClusterModel cluster) return;

            string? categoryName = cluster.Items.FirstOrDefault()?.CategoryName;
            if (string.IsNullOrEmpty(categoryName)) return;

            List<string> existingKeys = cluster.Items
                .Select(i => i.RevitElementId?.UniqueId)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k!)
                .ToList();

            RevitDispatchOutcome<IReadOnlyList<StragglerOption>> optionsOutcome = await _dispatcher.DispatchAsync(
                (adapter, ct) => adapter.GetStragglerOptions(categoryName!, existingKeys, ct),
                RevitDispatchMode.RejectIfBusy);

            if (!optionsOutcome.IsSuccess)
            {
                HandleNonSuccessDispatch(optionsOutcome.Status, optionsOutcome.ErrorMessage, "Add Stragglers");
                return;
            }

            IReadOnlyList<StragglerOption> options = optionsOutcome.Value ?? Array.Empty<StragglerOption>();
            if (options.Count == 0)
            {
                _userPromptService.ShowMessage(
                    $"No other elements of category '{categoryName}' found in the document.",
                    "Add Stragglers");
                return;
            }

            IReadOnlyList<string>? selectedKeys = _dialogService.SelectStragglers(
                cluster.ClusterName,
                categoryName!,
                options);

            if (selectedKeys == null || selectedKeys.Count == 0) return;

            RevitDispatchOutcome<IReadOnlyList<ElementModel>> harvestOutcome = await _dispatcher.DispatchAsync(
                (adapter, ct) => adapter.HarvestCandidatesByIds(selectedKeys, ct),
                RevitDispatchMode.RejectIfBusy);

            if (!harvestOutcome.IsSuccess)
            {
                HandleNonSuccessDispatch(harvestOutcome.Status, harvestOutcome.ErrorMessage, "Add Stragglers");
                return;
            }

            IReadOnlyList<ElementModel> addedModels = harvestOutcome.Value ?? Array.Empty<ElementModel>();
            foreach (ElementModel elementModel in addedModels)
            {
                DuplicateItemModel item = MergeAnalysisEngine.CreateItemFromModel(elementModel, categoryName!);
                cluster.Items.Add(item);
            }

            MergeAnalysisEngine.RunDeepScan(cluster, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(cluster);
            cluster.IsBlocked = false;
        }

        private void HandleNonSuccessDispatch(DispatchStatus status, string? errorMessage, string title)
        {
            string message = status switch
            {
                DispatchStatus.Cancelled => "The operation was cancelled.",
                DispatchStatus.Superseded => "The previous scan request was superseded by a newer request.",
                DispatchStatus.BusyRejected => "Revit is currently busy with another operation. Please try again.",
                DispatchStatus.RaiseDenied => "Revit declined the external event request. Please ensure no modal dialog is open and try again.",
                DispatchStatus.DocumentClosed => "The pinned Revit document has been closed. Please close and reopen Duplicate Merging on an active project.",
                DispatchStatus.DocumentMismatch => "Another Revit document is currently active. Switch back to the pinned project document and try again.",
                DispatchStatus.NoActiveDocument => "No active Revit document is available.",
                DispatchStatus.Faulted => string.IsNullOrWhiteSpace(errorMessage) ? "An unexpected error occurred during Revit execution." : errorMessage!,
                _ => string.IsNullOrWhiteSpace(errorMessage) ? $"Operation did not complete ({status})." : errorMessage!
            };

            StatusMessage = message;

            if (status != DispatchStatus.Superseded)
            {
                _userPromptService.ShowMessage(message, title);
            }
        }

        /// <summary>
        /// Unsubscribes from dispatcher events and closes tracked child review windows.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _dispatcher.IsBusyChanged -= OnDispatcherIsBusyChanged;
            _dialogService.CloseAllChildWindows();
        }
    }
}
