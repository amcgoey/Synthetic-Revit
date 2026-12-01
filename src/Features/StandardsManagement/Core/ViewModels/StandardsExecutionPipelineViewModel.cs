using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// ViewModel that manages execution options, Phase 1 Revit dispatch, and UI-thread Phase 2 export/reporting.
    /// </summary>
    public class StandardsExecutionPipelineViewModel : ViewModelBase
    {
        private readonly IProjectStandardsDashboard _parent;
        private readonly IFileDialogService _dialogService;
        private readonly IStandardsExportService _exportService;
        private readonly IStandardsDialogService _standardsDialogService;
        private readonly IUserPromptService _userPromptService;
        private readonly ICoalescedRevitDispatcher<IStandardsManagementAdapter>? _dispatcher;
        private readonly Func<ActiveDocumentContext>? _activeDocumentContextProvider;
        private readonly Action<ActiveDocumentContext>? _onActiveDocumentContextUpdated;

        private bool _updateFamilies = false;
        private bool _processNestedRecursive = false;
        private bool _purgeUnusedStyleTypes = false;
        private string _categoryFilter = "All Categories";
        private string? _saveFilePath;

        /// <summary>
        /// Gets or sets whether to update loaded families during queue execution.
        /// </summary>
        public bool UpdateFamilies
        {
            get => _updateFamilies;
            set => SetProperty(ref _updateFamilies, value);
        }

        /// <summary>
        /// Gets or sets whether to process nested families recursively.
        /// </summary>
        public bool ProcessNestedRecursive
        {
            get => _processNestedRecursive;
            set => SetProperty(ref _processNestedRecursive, value);
        }

        /// <summary>
        /// Gets or sets whether to purge unused style types in family documents.
        /// </summary>
        public bool PurgeUnusedStyleTypes
        {
            get => _purgeUnusedStyleTypes;
            set => SetProperty(ref _purgeUnusedStyleTypes, value);
        }

        /// <summary>
        /// Gets or sets the category filter for family updates.
        /// </summary>
        public string CategoryFilter
        {
            get => _categoryFilter;
            set => SetProperty(ref _categoryFilter, value);
        }

        /// <summary>
        /// Gets the list of available category filters.
        /// </summary>
        public List<string> AvailableCategoryFilters { get; } = new List<string>
        {
            "All Categories",
            "Annotations Only",
            "Title Blocks Only"
        };

        /// <summary>
        /// Gets or sets the target file path for save actions.
        /// </summary>
        public string? SaveFilePath
        {
            get => _saveFilePath;
            set
            {
                if (SetProperty(ref _saveFilePath, value))
                {
                    OnPropertyChanged(nameof(IsSavePathActive));
                }
            }
        }

        /// <summary>
        /// Gets whether the save path panel should be active/visible in the UI.
        /// </summary>
        public bool IsSavePathActive => _parent.StagingQueue.Any(item => item.WillSave);

        public ICommand EnforceCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand SaveAndEnforceCommand { get; }
        public ICommand BrowseSavePathCommand { get; }
        public ICommand RunQueueCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="StandardsExecutionPipelineViewModel"/> class.
        /// </summary>
        public StandardsExecutionPipelineViewModel(
            IProjectStandardsDashboard parent,
            IFileDialogService dialogService,
            IStandardsExportService exportService,
            IStandardsDialogService standardsDialogService,
            IUserPromptService userPromptService,
            ICoalescedRevitDispatcher<IStandardsManagementAdapter>? dispatcher = null,
            Func<ActiveDocumentContext>? activeDocumentContextProvider = null,
            Action<ActiveDocumentContext>? onActiveDocumentContextUpdated = null)
        {
            _parent = parent ?? throw new ArgumentNullException(nameof(parent));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
            _standardsDialogService = standardsDialogService ?? throw new ArgumentNullException(nameof(standardsDialogService));
            _userPromptService = userPromptService ?? throw new ArgumentNullException(nameof(userPromptService));
            _dispatcher = dispatcher;
            _activeDocumentContextProvider = activeDocumentContextProvider;
            _onActiveDocumentContextUpdated = onActiveDocumentContextUpdated;

            EnforceCommand = new RelayCommand(ExecuteEnforce, CanExecuteActions);
            SaveCommand = new RelayCommand(ExecuteSave, CanExecuteActions);
            SaveAndEnforceCommand = new RelayCommand(ExecuteSaveAndEnforce, CanExecuteActions);
            BrowseSavePathCommand = new RelayCommand(ExecuteBrowseSavePath);
            RunQueueCommand = new RelayCommand(_ => _ = RunQueueAsync(), CanExecuteQueueActions);

            _parent.StagingQueue.CollectionChanged += (s, e) =>
            {
                OnPropertyChanged(nameof(IsSavePathActive));
            };
        }

        private bool CanExecuteActions(object parameter) => _parent.SelectedSource != null;
        private bool CanExecuteQueueActions(object parameter) => _parent.StagingQueue.Count > 0 && !_parent.IsBusy;

        private void ExecuteEnforce(object parameter)
        {
            // Placeholder: out of scope for this slice
        }

        private void ExecuteSave(object parameter)
        {
            // Placeholder: out of scope for this slice
        }

        private void ExecuteSaveAndEnforce(object parameter)
        {
            // Placeholder: out of scope for this slice
        }

        private void ExecuteBrowseSavePath(object parameter)
        {
            string? defaultFileName = "ProjectStandards.json";
            if (!string.IsNullOrEmpty(SaveFilePath))
            {
                defaultFileName = Path.GetFileName(SaveFilePath);
            }
            string? newPath = _dialogService.SaveFileDialog("JSON Files (*.json)|*.json", "Save Standards JSON File", defaultFileName);
            if (!string.IsNullOrEmpty(newPath))
            {
                SaveFilePath = newPath;
            }
        }

        /// <summary>
        /// Executes Phase 1 Revit enforcement (when needed) via the coalesced dispatcher,
        /// followed by Phase 2 JSON export, markdown log generation, and summary display on the UI thread.
        /// </summary>
        public async Task RunQueueAsync()
        {
            if (_parent.IsDisposed || _parent.IsBusy)
            {
                return;
            }

            var stagedItems = _parent.StagingQueue.ToList();
            if (stagedItems.Count == 0)
            {
                return;
            }

            bool writeRevitDatabase = stagedItems.Any(i => i.WillEnforce);
            bool saveLocalFiles = stagedItems.Any(i => i.WillSave);

            var itemKeyByModel = new Dictionary<ObjectModel, Guid>();
            foreach (var qi in stagedItems)
            {
                itemKeyByModel[qi.Model] = qi.ItemKey;
            }

            var allResults = new List<SerializationResultModel>();
            var dbResults = new List<SerializationResultModel>();
            var failureReport = new FailureProcessingReport();
            bool dbPhaseSucceeded = true;

            if (writeRevitDatabase)
            {
                if (_dispatcher == null)
                {
                    _userPromptService.ShowMessage("No Revit dispatcher is available for database enforcement.", "Standards Execution");
                    return;
                }

                var requestItems = new List<StandardsExecutionItem>(stagedItems.Count);
                foreach (var qi in stagedItems)
                {
                    ObjectModel clonedModel = qi.Model.DeepClone();
                    itemKeyByModel[clonedModel] = qi.ItemKey;
                    requestItems.Add(new StandardsExecutionItem(clonedModel)
                    {
                        ItemKey = qi.ItemKey,
                        WillEnforce = qi.WillEnforce,
                        WillSave = qi.WillSave
                    });
                }

                var request = new StandardsExecutionRequest
                {
                    Items = requestItems,
                    Options = new StandardsExecutionOptions
                    {
                        ProcessFamilies = UpdateFamilies,
                        CategoryFilter = CategoryFilter,
                        PurgeUnusedStyleTypes = PurgeUnusedStyleTypes,
                        StandardsFilePath = string.Empty,
                        WriteRevitDatabase = true,
                        SaveLocalFiles = false,
                        UseTransactionGroup = true
                    }
                };

                RevitDispatchOutcome<StandardsExecutionResult> outcome = await _dispatcher.DispatchAsync(
                    request,
                    (adapter, req, ct, prog) => adapter.ExecuteStandardsPlan(req, ct, prog),
                    RevitDispatchMode.RejectIfBusy);

                if (_parent.IsDisposed)
                {
                    return;
                }

                if (outcome.Status == DispatchStatus.BusyRejected ||
                    outcome.Status == DispatchStatus.Cancelled ||
                    outcome.Status == DispatchStatus.Superseded)
                {
                    return;
                }

                if (outcome.Status != DispatchStatus.Succeeded || outcome.Value == null)
                {
                    _userPromptService.ShowMessage(
                        outcome.ErrorMessage ?? $"Standards execution could not complete ({outcome.Status}).",
                        "Standards Execution");
                    return;
                }

                StandardsExecutionResult result = outcome.Value;
                if (result.ActiveDocument != null)
                {
                    _onActiveDocumentContextUpdated?.Invoke(result.ActiveDocument);
                }

                dbPhaseSucceeded = result.Success;
                failureReport = result.FailureReport ?? new FailureProcessingReport();
                dbResults = result.RawResults ?? new List<SerializationResultModel>();
                allResults.AddRange(dbResults);
            }

            string? finalPathUsed = null;
            if (saveLocalFiles && dbPhaseSucceeded)
            {
                var fileItems = stagedItems.Where(i => i.WillSave).ToList();
                if (fileItems.Count > 0)
                {
                    string? targetPath = ResolveTargetPath();
                    var protectedPaths = BuildProtectedPathSet();

                    List<SerializationResultModel> fileResults = _exportService.Export(
                        fileItems,
                        targetPath,
                        dbResults,
                        protectedPaths,
                        out finalPathUsed);

                    allResults.AddRange(fileResults);
                }
            }

            _parent.LastExecutionResults.Clear();
            _parent.LastExecutionResults.AddRange(allResults);

            ObservableCollection<ImportLogItem> tracker = BuildImportLogItems(allResults, stagedItems, itemKeyByModel);

            if (!string.IsNullOrEmpty(finalPathUsed) && File.Exists(finalPathUsed))
            {
                try
                {
                    string markdown = StandardsReportGenerator.GenerateMarkdown(tracker, failureReport);
                    string logPath = Path.ChangeExtension(finalPathUsed, ".log.md");
                    File.WriteAllText(logPath, markdown);
                }
                catch (Exception logEx)
                {
                    Console.WriteLine($"Error writing automatic Markdown log next to target path: {logEx.Message}");
                }
            }

            if (tracker.Count > 0)
            {
                var summaryVM = new ImportSummaryViewModel(tracker, _dialogService, failureReport);
                _standardsDialogService.ShowImportSummary(summaryVM);
            }

            ReconcileQueueItems(stagedItems, allResults, itemKeyByModel);
            _parent.ActiveWorkspace = WorkspaceMode.Idle;
        }

        private string? ResolveTargetPath()
        {
            if (!string.IsNullOrEmpty(SaveFilePath))
            {
                return SaveFilePath;
            }
            if (_parent.SelectedSource != null && !_parent.SelectedSource.IsRevitSource && !string.IsNullOrEmpty(_parent.SelectedSource.SourcePath))
            {
                return _parent.SelectedSource.SourcePath;
            }
            return _activeDocumentContextProvider?.Invoke().StandardsSettings?.StandardsFilePath;
        }

        private HashSet<string> BuildProtectedPathSet()
        {
            var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ActiveDocumentContext? context = _activeDocumentContextProvider?.Invoke();
            if (context?.ProtectedPaths == null)
            {
                return protectedPaths;
            }

            foreach (string path in context.ProtectedPaths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    protectedPaths.Add(Path.GetFullPath(path));
                }
            }

            return protectedPaths;
        }

        private static ObservableCollection<ImportLogItem> BuildImportLogItems(
            List<SerializationResultModel> allResults,
            List<QueueItemModel> stagedItems,
            Dictionary<ObjectModel, Guid> itemKeyByModel)
        {
            var stagedByKey = stagedItems.ToDictionary(i => i.ItemKey);
            var tracker = new ObservableCollection<ImportLogItem>();

            foreach (SerializationResultModel res in allResults)
            {
                ObjectModel? model = res.Model;
                string action = StandardsPipelineConstants.ActionUpdated;

                if (!res.Success)
                {
                    if (res.Action == "Alias Swap Failed")
                    {
                        action = "Alias Fail";
                    }
                    else if (res.Action == StandardsPipelineConstants.ActionRolledBack)
                    {
                        action = StandardsPipelineConstants.ActionRolledBack;
                    }
                    else
                    {
                        action = res.OperationTarget == StandardsPipelineConstants.TargetFile
                            ? StandardsPipelineConstants.ActionSaveFailed
                            : StandardsPipelineConstants.ActionFailed;
                    }
                }
                else if (!string.IsNullOrEmpty(res.Action))
                {
                    action = res.Action;
                }
                else if (res.OperationTarget == StandardsPipelineConstants.TargetFile)
                {
                    action = StandardsPipelineConstants.ActionSaved;
                }
                else if (model != null && itemKeyByModel.TryGetValue(model, out Guid itemKey) && stagedByKey.TryGetValue(itemKey, out QueueItemModel? queueItem) && queueItem.WillEnforce)
                {
                    action = StandardsPipelineConstants.ActionCreated;
                }

                string name = (model is ElementModel em) ? (em.Name ?? "Unnamed") : (model?.GetType().Name ?? "Unnamed");
                string className = (model is ElementModel emClass) ? (emClass.Class ?? "Unknown") : (model?.GetType().Name ?? "Unknown");
                if (className.Contains("."))
                {
                    className = className.Split('.').Last();
                }

                string message = res.Success ? "Operation completed successfully." : (res.ErrorMessage ?? "Unknown error occurred.");
                if (!string.IsNullOrEmpty(res.Message))
                {
                    message = res.Message;
                }
                if (res.Warnings != null && res.Warnings.Count > 0)
                {
                    message += " Warnings: " + string.Join(", ", res.Warnings);
                }

                tracker.Add(new ImportLogItem
                {
                    Action = action,
                    Class = className,
                    ElementName = name,
                    Message = message
                });
            }

            return tracker;
        }

        private void ReconcileQueueItems(
            List<QueueItemModel> stagedItems,
            List<SerializationResultModel> allResults,
            Dictionary<ObjectModel, Guid> itemKeyByModel)
        {
            var resultsByItemKey = new Dictionary<Guid, List<SerializationResultModel>>();
            foreach (SerializationResultModel res in allResults)
            {
                if (res.Model != null && itemKeyByModel.TryGetValue(res.Model, out Guid key))
                {
                    if (!resultsByItemKey.TryGetValue(key, out List<SerializationResultModel>? list))
                    {
                        list = new List<SerializationResultModel>();
                        resultsByItemKey[key] = list;
                    }
                    list.Add(res);
                }
            }

            foreach (QueueItemModel item in stagedItems)
            {
                if (resultsByItemKey.TryGetValue(item.ItemKey, out List<SerializationResultModel>? resultsForItem) &&
                    resultsForItem.Count > 0 &&
                    resultsForItem.All(r => r.Success))
                {
                    _parent.StagingQueue.Remove(item);
                }
                else
                {
                    SerializationResultModel? failedResult = resultsByItemKey.TryGetValue(item.ItemKey, out List<SerializationResultModel>? itemResults)
                        ? itemResults.FirstOrDefault(r => !r.Success)
                        : null;
                    item.ErrorMessage = failedResult != null
                        ? (failedResult.ErrorMessage ?? "Execution failed.")
                        : "Execution was not completed.";
                }
            }
        }
    }
}
