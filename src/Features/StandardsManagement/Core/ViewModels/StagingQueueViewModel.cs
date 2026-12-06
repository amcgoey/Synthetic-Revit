using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Input;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// ViewModel that manages the staging queue collection, queue manipulation commands,
    /// and the staging elements editing/batch find-replace/diff workflow.
    /// </summary>
    public class StagingQueueViewModel : ViewModelBase
    {
        private readonly IProjectStandardsDashboard _parent;
        private readonly IPocoIdentityService _pocoIdentityService;
        private readonly ICoalescedRevitDispatcher<IStandardsManagementAdapter>? _dispatcher;
        private readonly IStandardsDialogService? _standardsDialogService;
        private readonly IUserPromptService? _userPromptService;
        private readonly Func<IEnumerable<ElementTypeWrapperVM>>? _wrappedElementsProvider;
        private readonly Action<ActiveDocumentContext>? _onActiveDocumentContextUpdated;

        private ObservableCollection<QueueItemModel> _stagingQueue = new ObservableCollection<QueueItemModel>();
        private ObservableCollection<QueueItemModel> _selectedQueueItems = new ObservableCollection<QueueItemModel>();
        private ObservableCollection<ParameterWrapperVM> _displayParameters = new ObservableCollection<ParameterWrapperVM>();
        private ObservableCollection<DuplicateClusterModel> _activeDiffClusters = new ObservableCollection<DuplicateClusterModel>();

        private List<ElementTypeWrapperVM> _activeWrappers = new List<ElementTypeWrapperVM>();
        private StandardsEditorCatalogSnapshot? _activeEditorCatalog;
        private string? _lastActiveDocumentKey;

        private class QueueItemStateBackup
        {
            public bool WillEnforce { get; set; }
            public bool WillSave { get; set; }
            public bool IsEdited { get; set; }
            public bool IsDiffed { get; set; }
        }
        private Dictionary<QueueItemModel, QueueItemStateBackup> _originalIntents = new Dictionary<QueueItemModel, QueueItemStateBackup>();

        private string _lastSelectedName = string.Empty;
        private ElementTypeWrapperVM? _subscribedWrapper;

        private string _findText = string.Empty;
        private string _replaceText = string.Empty;
        private SearchScope _findReplaceScope = SearchScope.Both;

        /// <summary>
        /// Gets the staging queue collection.
        /// </summary>
        public ObservableCollection<QueueItemModel> StagingQueue => _stagingQueue;

        /// <summary>
        /// Gets the grouped collection view of the staging queue.
        /// </summary>
        public ICollectionView StagingQueueView { get; }

        /// <summary>
        /// Gets the collection of staged elements currently selected for editing/diffing.
        /// </summary>
        public ObservableCollection<QueueItemModel> SelectedQueueItems => _selectedQueueItems;

        /// <summary>
        /// Gets the parameters collection currently displayed in the property grid.
        /// </summary>
        public ObservableCollection<ParameterWrapperVM> DisplayParameters => _displayParameters;

        /// <summary>
        /// Gets the duplicate and diff clusters populated by the comparison engine.
        /// </summary>
        public ObservableCollection<DuplicateClusterModel> ActiveDiffClusters => _activeDiffClusters;

        public ICommand PushToQueueCommand { get; }
        public ICommand RemoveFromQueueCommand { get; }
        public ICommand MergeQueueCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand DiffCommand { get; }
        public ICommand BatchFindReplaceCommand { get; }
        public ICommand ApplyEditsCommand { get; }
        public ICommand CancelEditsCommand { get; }
        public ICommand ResolveConflictCommand { get; }

        /// <summary>
        /// Gets or sets the search string for batch find-and-replace edits.
        /// </summary>
        public string FindText
        {
            get => _findText;
            set => SetProperty(ref _findText, value);
        }

        /// <summary>
        /// Gets or sets the replacement string for batch find-and-replace edits.
        /// </summary>
        public string ReplaceText
        {
            get => _replaceText;
            set => SetProperty(ref _replaceText, value);
        }

        /// <summary>
        /// Gets or sets the search scope for batch find-and-replace edits.
        /// </summary>
        public SearchScope FindReplaceScope
        {
            get => _findReplaceScope;
            set => SetProperty(ref _findReplaceScope, value);
        }

        /// <summary>
        /// Gets the single selected element wrapper when exactly one element is selected.
        /// </summary>
        public ElementTypeWrapperVM? SelectedElement
        {
            get
            {
                if (_activeWrappers != null && _activeWrappers.Count == 1)
                {
                    return _activeWrappers[0];
                }
                return null;
            }
        }

        /// <summary>
        /// Gets whether exactly one element is currently selected.
        /// </summary>
        public bool IsSingleElementSelected => SelectedQueueItems.Count == 1;

        /// <summary>
        /// Gets or sets the name of the selected element, or a count description if multiple elements are selected.
        /// </summary>
        public string SelectedNameOrCount
        {
            get
            {
                if (SelectedQueueItems.Count == 1)
                {
                    return SelectedElement?.Name ?? string.Empty;
                }
                return SelectedQueueItems.Count > 1 ? $"Editing {SelectedQueueItems.Count} elements" : string.Empty;
            }
            set
            {
                if (SelectedQueueItems.Count == 1 && SelectedElement != null)
                {
                    SelectedElement.Name = value;
                    OnPropertyChanged(nameof(SelectedNameOrCount));
                }
            }
        }

        /// <summary>
        /// Gets a comma-separated concatenated list of stripped classes for the selected elements.
        /// </summary>
        public string SelectedDisplayClass
        {
            get
            {
                if (SelectedQueueItems.Count == 0) return string.Empty;

                var classes = SelectedQueueItems
                    .Select(q => q.ClassName)
                    .Select(c => c.StartsWith("Autodesk.Revit.DB.") ? c.Substring("Autodesk.Revit.DB.".Length) : c)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return string.Join(", ", classes);
            }
        }

        /// <summary>
        /// Gets or sets the aliases string of the selected element, or &lt;Varies&gt; if multiple elements are selected.
        /// </summary>
        public string SelectedAliasesString
        {
            get
            {
                if (SelectedQueueItems.Count == 1)
                {
                    return SelectedElement?.AliasesString ?? string.Empty;
                }
                return SelectedQueueItems.Count > 1 ? "<Varies>" : string.Empty;
            }
            set
            {
                if (SelectedQueueItems.Count == 1 && SelectedElement != null)
                {
                    SelectedElement.AliasesString = value;
                    OnPropertyChanged(nameof(SelectedAliasesString));
                }
            }
        }

        /// <summary>
        /// Gets or sets the name of the selected item in the queue.
        /// </summary>
        public string SelectedItemName
        {
            get
            {
                if (SelectedQueueItems.Count == 1)
                {
                    return SelectedQueueItems[0].Name;
                }
                return SelectedQueueItems.Count > 1 ? "<Varies>" : string.Empty;
            }
            set
            {
                if (SelectedQueueItems.Count == 1 && SelectedQueueItems[0].Name != value)
                {
                    string oldName = SelectedQueueItems[0].Name;
                    _parent.ReplaceReferences(SelectedQueueItems[0].TargetModel, oldName, value);

                    if (SelectedQueueItems[0].TargetModel is ElementModel el)
                    {
                        el.Name = value;
                    }

                    SelectedQueueItems[0].IsEdited = true;
                    SelectedQueueItems[0].ErrorMessage = null;
                    SelectedQueueItems[0].RaisePropertyChanged(nameof(QueueItemModel.Name));
                    SelectedQueueItems[0].RaisePropertyChanged(nameof(QueueItemModel.Model));

                    RefreshUIState(false);
                }
            }
        }

        /// <summary>
        /// Gets the error message of the currently selected queue item if it has an error.
        /// </summary>
        public string? SelectedItemErrorMessage
        {
            get
            {
                if (SelectedQueueItems.Count == 1)
                {
                    return SelectedQueueItems[0].ErrorMessage;
                }
                return null;
            }
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="StagingQueueViewModel"/> class.
        /// </summary>
        public StagingQueueViewModel(
            IProjectStandardsDashboard parent,
            IPocoIdentityService pocoIdentityService,
            ICoalescedRevitDispatcher<IStandardsManagementAdapter>? dispatcher = null,
            IStandardsDialogService? standardsDialogService = null,
            IUserPromptService? userPromptService = null,
            Func<IEnumerable<ElementTypeWrapperVM>>? wrappedElementsProvider = null,
            Action<ActiveDocumentContext>? onActiveDocumentContextUpdated = null)
        {
            _parent = parent ?? throw new ArgumentNullException(nameof(parent));
            _pocoIdentityService = pocoIdentityService ?? throw new ArgumentNullException(nameof(pocoIdentityService));
            _dispatcher = dispatcher;
            _standardsDialogService = standardsDialogService;
            _userPromptService = userPromptService;
            _wrappedElementsProvider = wrappedElementsProvider;
            _onActiveDocumentContextUpdated = onActiveDocumentContextUpdated;

            StagingQueueView = CollectionViewSource.GetDefaultView(StagingQueue);
            StagingQueueView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(QueueItemModel.GroupName)));

            PushToQueueCommand = new RelayCommand(ExecutePushToQueue, CanExecuteActions);
            RemoveFromQueueCommand = new RelayCommand(ExecuteRemoveFromQueue, CanExecuteRemove);
            MergeQueueCommand = new RelayCommand(ExecuteMergeQueue, CanExecuteMergeQueue);
            EditCommand = new RelayCommand(p => _ = ExecuteEditAsync(p), CanExecuteQueueActions);
            DiffCommand = new RelayCommand(p => _ = ExecuteDiffAsync(p), CanExecuteQueueActions);
            BatchFindReplaceCommand = new RelayCommand(ExecuteBatchFindReplace, CanExecuteQueueActions);
            ApplyEditsCommand = new RelayCommand(ExecuteApplyEdits, CanExecuteQueueActions);
            CancelEditsCommand = new RelayCommand(ExecuteCancelEdits, CanExecuteCancelEdits);
            ResolveConflictCommand = new RelayCommand(ExecuteResolveConflict, CanExecuteQueueActions);
        }

        private bool IsBusy => (_dispatcher?.IsBusy ?? false) || _parent.IsBusy;
        private bool CanExecuteActions(object? parameter) => !IsBusy && _parent.SelectedSource != null;
        private bool CanExecuteQueueActions(object? parameter) => !IsBusy && StagingQueue.Count > 0;
        private bool CanExecuteCancelEdits(object? parameter) => !IsBusy;

        private void ExecutePushToQueue(object? parameter)
        {
            if (IsBusy) return;

            bool willEnforce = true;
            bool willSave = false;

            string action = parameter?.ToString() ?? "Enforce";
            if (action.Equals("Save", StringComparison.OrdinalIgnoreCase))
            {
                willEnforce = false;
                willSave = true;
            }
            else if (action.Equals("SaveAndEnforce", StringComparison.OrdinalIgnoreCase) || action.Equals("Save & Enforce", StringComparison.OrdinalIgnoreCase))
            {
                willEnforce = true;
                willSave = true;
            }
            else
            {
                willEnforce = true;
                willSave = false;
            }

            var checkedItems = _parent.GetCheckedElements();
            if (checkedItems == null || checkedItems.Count == 0) return;

            // 1. Flatten SelectedSource.SourceHierarchy to build sourceElements list
            var sourceElements = new List<ElementModel>();
            if (_parent.SelectedSource != null)
            {
                foreach (var node in _parent.SelectedSource.SourceHierarchy)
                {
                    _parent.GetElementModelsFromHierarchy(node, sourceElements);
                }
            }

            // 2. Track already staged keys in StagingQueue to prevent duplicates
            var existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in StagingQueue)
            {
                AddStagingKeys(item.Model, existingKeys);
            }

            // A queue of newly staged items to scan recursively
            var stagingQueue = new Queue<QueueItemModel>();

            // First, stage explicitly checked items
            foreach (var item in checkedItems)
            {
                if (item.Element == null) continue;

                string key = GetStagingKey(item.Element);

                if (!string.IsNullOrEmpty(key) && !existingKeys.Contains(key))
                {
                    var clonedPoco = item.Element.DeepClone();
                    if (clonedPoco != null)
                    {
                        var queueItem = new QueueItemModel(clonedPoco, willEnforce, willSave);
                        StagingQueue.Add(queueItem);

                        AddStagingKeys(item.Element, existingKeys);

                        stagingQueue.Enqueue(queueItem);
                    }
                }
            }

            // Recursively stage dependencies
            while (stagingQueue.Count > 0)
            {
                var stagedItem = stagingQueue.Dequeue();

                // Scan the staged item's model for dependencies
                var dependencies = RevitDomDependencyScanner.Scan(stagedItem.Model);

                foreach (var dep in dependencies)
                {
                    if (dep == null) continue;

                    // Resolve the dependency using the 5-step fallback PocoIdentityService
                    var sourcePoco = _pocoIdentityService.ResolveElement(dep, sourceElements);
                    if (sourcePoco != null)
                    {
                        string depKey = GetStagingKey(sourcePoco);

                        if (!string.IsNullOrEmpty(depKey) && !existingKeys.Contains(depKey))
                        {
                            var clonedDep = sourcePoco.DeepClone();
                            if (clonedDep != null)
                            {
                                string parentName = string.Empty;
                                if (stagedItem.Model is ElementModel em)
                                {
                                    parentName = em.Name;
                                }

                                clonedDep.DependencyOrigin = parentName;

                                var queueItem = new QueueItemModel(clonedDep, willEnforce, willSave);
                                queueItem.DependencyOrigin = parentName;
                                StagingQueue.Add(queueItem);

                                AddStagingKeys(sourcePoco, existingKeys);

                                stagingQueue.Enqueue(queueItem);
                            }
                        }
                    }
                }
            }
        }

        private static string GetStagingKey(ObjectModel? model)
        {
            if (model is ElementModel elem && !string.IsNullOrEmpty(elem.UniqueId))
            {
                return elem.UniqueId;
            }
            return StandardTypeMetadataRegistry.GetCanonicalKey(model);
        }

        private static void AddStagingKeys(ObjectModel? model, HashSet<string> keys)
        {
            if (model is ElementModel elem && !string.IsNullOrEmpty(elem.UniqueId))
            {
                keys.Add(elem.UniqueId);
            }

            string canonicalKey = StandardTypeMetadataRegistry.GetCanonicalKey(model);
            if (!string.IsNullOrEmpty(canonicalKey))
            {
                keys.Add(canonicalKey);
            }
        }

        private bool CanExecuteRemove(object? parameter)
        {
            if (IsBusy) return false;

            if (parameter is System.Collections.IList list)
            {
                return list.Count > 0;
            }
            return false;
        }

        private void ExecuteRemoveFromQueue(object? parameter)
        {
            if (IsBusy) return;

            if (parameter is System.Collections.IList list)
            {
                var itemsToRemove = list.Cast<QueueItemModel>().ToList();
                foreach (var item in itemsToRemove)
                {
                    StagingQueue.Remove(item);
                }
            }
        }

        private bool CanExecuteMergeQueue(object? parameter)
        {
            if (IsBusy) return false;

            if (parameter is System.Collections.IList list && list.Count >= 2)
            {
                var items = list.Cast<QueueItemModel>().ToList();

                // Block merge if any selected item is a root/built-in category (CategoryModel with ParentCategoryName null/empty)
                if (items.Any(e => e.Model is CategoryModel cat && string.IsNullOrEmpty(cat.ParentCategoryName)))
                {
                    return false;
                }

                if (items.Any(e => e.Model is ViewModel))
                {
                    if (!items.All(e => e.Model is ViewModel))
                    {
                        return false;
                    }

                    var firstView = (ViewModel)items[0].Model;
                    string? firstViewType = firstView.ViewType?.Value;

                    if (!items.All(e => e.Model is ViewModel vm &&
                                        vm.IsViewTemplate == firstView.IsViewTemplate &&
                                        string.Equals(vm.ViewType?.Value, firstViewType, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }
                }

                string firstCategory = items[0].Category;
                string firstClass = items[0].ClassName;

                return items.All(e => string.Equals(e.Category, firstCategory, StringComparison.OrdinalIgnoreCase) &&
                                     string.Equals(e.ClassName, firstClass, StringComparison.OrdinalIgnoreCase));
            }
            return false;
        }

        private void ExecuteMergeQueue(object? parameter)
        {
            if (parameter is System.Collections.IList list && CanExecuteMergeQueue(parameter))
            {
                var selectedItems = list.Cast<QueueItemModel>().ToList();
                var vm = new SingleItemSelectionViewModel<QueueItemModel>(
                    selectedItems,
                    "Select the primary survivor element. The other selected elements will be deleted, and their names will be appended to the survivor's Aliases list.",
                    q => q.Name)
                {
                    Title = "Consolidate Element Types"
                };

                bool? dialogResult = _standardsDialogService?.ShowMergeTargetDialog(vm);
                if (dialogResult == true)
                {
                    var primaryItem = vm.SelectedItem;
                    if (primaryItem == null) return;

                    var nonPrimaries = selectedItems.Where(q => q != primaryItem).ToList();

                    if (primaryItem.Model is ElementModel primaryElementModel)
                    {
                        var currentAliases = primaryElementModel.Aliases ?? new List<string>();
                        var aliasesList = new List<string>(currentAliases);

                        foreach (var np in nonPrimaries)
                        {
                            if (!aliasesList.Contains(np.Name, StringComparer.OrdinalIgnoreCase))
                            {
                                aliasesList.Add(np.Name);
                            }

                            if (np.Model is ElementModel npElementModel && npElementModel.Aliases != null)
                            {
                                foreach (var npAlias in npElementModel.Aliases)
                                {
                                    if (!aliasesList.Contains(npAlias, StringComparer.OrdinalIgnoreCase))
                                    {
                                        aliasesList.Add(npAlias);
                                    }
                                }
                            }
                        }

                        // Update the primary's Aliases property
                        primaryElementModel.Aliases = aliasesList;
                        primaryItem.IsEdited = true;

                        // Merge execution actions (WillEnforce, WillSave)
                        foreach (var np in nonPrimaries)
                        {
                            if (np.WillEnforce)
                            {
                                primaryItem.WillEnforce = true;
                            }
                            if (np.WillSave)
                            {
                                primaryItem.WillSave = true;
                            }
                        }

                        primaryItem.RaisePropertyChanged(nameof(QueueItemModel.Model));

                        // Scan all other elements in the Staging Queue and replace references
                        _parent.ReplaceQueueReferences(nonPrimaries, primaryItem.Name);

                        // Purge consumed items
                        foreach (var np in nonPrimaries)
                        {
                            StagingQueue.Remove(np);
                        }

                        // Reset workspace back to idle post-merge to prevent ghost references
                        _parent.ActiveWorkspace = WorkspaceMode.Idle;
                    }
                }
            }
        }

        /// <summary>
        /// Enters Edit workspace mode for the selected queue items, refreshing the editor catalog when online.
        /// </summary>
        public async Task ExecuteEditAsync(object? parameter)
        {
            if (IsBusy) return;

            if (parameter is System.Collections.IList list)
            {
                SelectedQueueItems.Clear();
                foreach (var item in list.Cast<QueueItemModel>())
                {
                    SelectedQueueItems.Add(item);
                }

                _originalIntents.Clear();
                foreach (var item in SelectedQueueItems)
                {
                    _originalIntents[item] = new QueueItemStateBackup
                    {
                        WillEnforce = item.WillEnforce,
                        WillSave = item.WillSave,
                        IsEdited = item.IsEdited,
                        IsDiffed = item.IsDiffed
                    };
                }

                if (_dispatcher != null)
                {
                    var requestedClasses = SelectedQueueItems
                        .Select(q => q.TargetModel)
                        .OfType<ElementModel>()
                        .Where(m => m.Parameters != null)
                        .SelectMany(m => m.Parameters!)
                        .Select(p => p.ValueElemId?.Class)
                        .Where(c => !string.IsNullOrWhiteSpace(c))
                        .Cast<string>()
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    RevitDispatchOutcome<StandardsEditorCatalogSnapshot> catalogOutcome = await _dispatcher.DispatchAsync(
                        requestedClasses,
                        (adapter, classes, ct, _) => adapter.GetEditorCatalog(classes, ct),
                        RevitDispatchMode.RejectIfBusy);

                    if (_parent.IsDisposed) return;

                    if (catalogOutcome.IsSuccess && catalogOutcome.Value != null)
                    {
                        _activeEditorCatalog = catalogOutcome.Value;
                        HandleActiveDocumentContext(catalogOutcome.Value.ActiveDocument);
                    }
                }

                RefreshUIState(false);
            }

            _parent.ActiveWorkspace = WorkspaceMode.Edit;
        }

        /// <summary>
        /// Enters Diff workspace mode and dispatches deep diff analysis against the active Revit document.
        /// </summary>
        public async Task ExecuteDiffAsync(object? parameter)
        {
            if (IsBusy) return;

            if (parameter is System.Collections.IList list)
            {
                SelectedQueueItems.Clear();
                foreach (var item in list.Cast<QueueItemModel>())
                {
                    SelectedQueueItems.Add(item);
                }

                if (_dispatcher != null)
                {
                    List<ObjectModel> clonedModels = SelectedQueueItems
                        .Select(q => q.Model)
                        .OfType<ElementModel>()
                        .Select(m => (ObjectModel)m.DeepClone())
                        .ToList();

                    RevitDispatchOutcome<StandardsDiffOutcome> diffOutcome = await _dispatcher.DispatchAsync(
                        clonedModels,
                        (adapter, models, ct, _) => adapter.AnalyzeDiff(models, ct),
                        RevitDispatchMode.RejectIfBusy);

                    if (_parent.IsDisposed) return;

                    if (diffOutcome.Status == DispatchStatus.Cancelled || diffOutcome.Status == DispatchStatus.BusyRejected)
                    {
                        return;
                    }

                    if (!diffOutcome.IsSuccess)
                    {
                        if (!string.IsNullOrWhiteSpace(diffOutcome.ErrorMessage))
                        {
                            _userPromptService?.ShowMessage(diffOutcome.ErrorMessage!, "Analyze Diff");
                        }
                        return;
                    }

                    if (diffOutcome.Value != null)
                    {
                        HandleActiveDocumentContext(diffOutcome.Value.ActiveDocument);

                        ActiveDiffClusters.Clear();
                        foreach (var cluster in diffOutcome.Value.Clusters)
                        {
                            ActiveDiffClusters.Add(cluster);
                        }
                    }
                }

                _parent.ActiveWorkspace = WorkspaceMode.Diff;
            }
        }

        private void HandleActiveDocumentContext(ActiveDocumentContext? context)
        {
            if (context == null) return;

            if (!string.IsNullOrEmpty(_lastActiveDocumentKey) &&
                !string.Equals(_lastActiveDocumentKey, context.DocumentKey, StringComparison.Ordinal))
            {
                ActiveDiffClusters.Clear();
            }

            if (!string.IsNullOrEmpty(context.DocumentKey))
            {
                _lastActiveDocumentKey = context.DocumentKey;
            }

            _onActiveDocumentContextUpdated?.Invoke(context);
        }

        private void ExecuteResolveConflict(object? parameter)
        {
            if (IsBusy) return;

            foreach (var cluster in ActiveDiffClusters)
            {
                foreach (var mapping in cluster.TypeMappings)
                {
                    var targetCanonicalKey = mapping.TargetType?.CanonicalKey;
                    var targetName = mapping.TargetType?.Name;
                    var queueItem = !string.IsNullOrEmpty(targetCanonicalKey)
                        ? SelectedQueueItems.FirstOrDefault(q => string.Equals(q.CanonicalKey, targetCanonicalKey, StringComparison.OrdinalIgnoreCase))
                        : SelectedQueueItems.FirstOrDefault(q => q.Name == targetName);
                    if (queueItem != null && queueItem.Model is ElementModel element)
                    {
                        foreach (var row in mapping.ParameterResolutions)
                        {
                            if (!row.IsSourceWinning || row.Options == null || row.Options.Count == 0) continue;

                            if (row.PropertyKind != DiffPropertyKind.Parameter && element is ViewModel viewModel)
                            {
                                ApplyTypedViewDiffRow(viewModel, row.PropertyKind, row.Options[0]);
                            }
                            else
                            {
                                var param = element.Parameters?.FirstOrDefault(p => p.Name == row.ParameterName);
                                if (param != null)
                                {
                                    param.Value = row.Options[0].DisplayText;
                                }
                            }
                        }
                        queueItem.IsDiffed = true;
                    }
                }
            }

            _parent.ActiveWorkspace = WorkspaceMode.Idle;
            ActiveDiffClusters.Clear();
        }

        private static void ApplyTypedViewDiffRow(ViewModel viewModel, DiffPropertyKind kind, ParameterValueOption winningOption)
        {
            object? typed = winningOption.TypedValue;
            string text = winningOption.DisplayText ?? string.Empty;

            switch (kind)
            {
                case DiffPropertyKind.ViewScale:
                    if (typed is int scaleInt) viewModel.Scale = scaleInt;
                    else if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedScale)) viewModel.Scale = parsedScale;
                    break;
                case DiffPropertyKind.ViewDetailLevel:
                    viewModel.DetailLevel = CloneOrWrapEnum(typed, text, "Autodesk.Revit.DB.ViewDetailLevel");
                    break;
                case DiffPropertyKind.ViewDisplayStyle:
                    viewModel.DisplayStyle = CloneOrWrapEnum(typed, text, "Autodesk.Revit.DB.DisplayStyle");
                    break;
                case DiffPropertyKind.ViewDiscipline:
                    viewModel.Discipline = CloneOrWrapEnum(typed, text, "Autodesk.Revit.DB.ViewDiscipline");
                    break;
                case DiffPropertyKind.ViewPartsVisibility:
                    viewModel.PartsVisibility = CloneOrWrapEnum(typed, text, "Autodesk.Revit.DB.PartsVisibility");
                    break;
                case DiffPropertyKind.ViewTemplateId:
                    viewModel.ViewTemplateId = CloneOrNull<ElementIdModel>(typed);
                    break;
                case DiffPropertyKind.ViewPhase:
                    viewModel.Phase = CloneOrNull<ElementIdModel>(typed);
                    break;
                case DiffPropertyKind.ViewPhaseFilter:
                    viewModel.PhaseFilter = CloneOrNull<ElementIdModel>(typed);
                    break;
                case DiffPropertyKind.ViewFarClipSettings:
                    if (typed is int farClipInt) viewModel.FarClipSettings = farClipInt;
                    else if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedFarClip)) viewModel.FarClipSettings = parsedFarClip;
                    break;
                case DiffPropertyKind.ViewFarClipOffset:
                    if (typed is double farOffset) viewModel.FarClipOffset = farOffset;
                    else if (double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out double parsedOffset)) viewModel.FarClipOffset = parsedOffset;
                    break;
                case DiffPropertyKind.ViewShadowIntensity:
                    if (typed is int shadowInt) viewModel.ShadowIntensity = shadowInt;
                    else if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedShadow)) viewModel.ShadowIntensity = parsedShadow;
                    break;
                case DiffPropertyKind.ViewSunlightIntensity:
                    if (typed is int sunInt) viewModel.SunlightIntensity = sunInt;
                    else if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSun)) viewModel.SunlightIntensity = parsedSun;
                    break;
                case DiffPropertyKind.ViewCropBoxActive:
                    if (typed is bool cropActive) viewModel.CropBoxActive = cropActive;
                    else if (bool.TryParse(text, out bool parsedCropActive)) viewModel.CropBoxActive = parsedCropActive;
                    break;
                case DiffPropertyKind.ViewCropBoxVisible:
                    if (typed is bool cropVisible) viewModel.CropBoxVisible = cropVisible;
                    else if (bool.TryParse(text, out bool parsedCropVisible)) viewModel.CropBoxVisible = parsedCropVisible;
                    break;
                case DiffPropertyKind.ViewAnnotationCropActive:
                    if (typed is bool annoActive) viewModel.AnnotationCropActive = annoActive;
                    else if (bool.TryParse(text, out bool parsedAnnoActive)) viewModel.AnnotationCropActive = parsedAnnoActive;
                    break;
                case DiffPropertyKind.ViewCategoryGraphicOverrides:
                    viewModel.CategoryGraphicOverrides = CloneList<CategoryGraphicOverridesModel>(typed);
                    break;
                case DiffPropertyKind.ViewFilterOverrides:
                    viewModel.ViewFilterOverrides = CloneList<ViewFilterOverrideModel>(typed);
                    break;
                case DiffPropertyKind.ViewNonControlledParameterIds:
                    viewModel.NonControlledParameterIds = CloneList<ElementIdModel>(typed) ?? new List<ElementIdModel>();
                    break;
                case DiffPropertyKind.ViewPlanSettings:
                    viewModel.PlanSettings = CloneOrNull<PlanSettingsModel>(typed);
                    break;
                case DiffPropertyKind.ViewThreeDSettings:
                    viewModel.ThreeDSettings = CloneOrNull<ThreeDSettingsModel>(typed);
                    break;
                case DiffPropertyKind.ViewScheduleSettings:
                    viewModel.ScheduleSettings = CloneOrNull<ScheduleSettingsModel>(typed);
                    break;
                case DiffPropertyKind.ViewSheetSettings:
                    viewModel.SheetSettings = CloneOrNull<SheetSettingsModel>(typed);
                    break;
            }
        }

        private static EnumModel? CloneOrWrapEnum(object? typed, string displayText, string defaultTypeName)
        {
            if (typed is EnumModel enumModel)
            {
                return new EnumModel(enumModel.Type, enumModel.Value);
            }
            return string.IsNullOrWhiteSpace(displayText) ? null : new EnumModel(defaultTypeName, displayText);
        }

        private static T? CloneOrNull<T>(object? typed) where T : ObjectModel
        {
            if (typed is T model)
            {
                string json = Newtonsoft.Json.JsonConvert.SerializeObject(model);
                return Newtonsoft.Json.JsonConvert.DeserializeObject<T>(json);
            }
            return null;
        }

        private static List<T>? CloneList<T>(object? typed) where T : ObjectModel
        {
            if (typed is IEnumerable<T> items)
            {
                string json = Newtonsoft.Json.JsonConvert.SerializeObject(items);
                return Newtonsoft.Json.JsonConvert.DeserializeObject<List<T>>(json);
            }
            return null;
        }

        private void ExecuteBatchFindReplace(object? parameter)
        {
            if (IsBusy || string.IsNullOrEmpty(FindText)) return;

            string findText = FindText;
            string replaceText = ReplaceText ?? string.Empty;
            var scope = FindReplaceScope;

            bool searchNames = scope == SearchScope.ElementNames || scope == SearchScope.Both;
            bool searchParams = scope == SearchScope.ParameterValues || scope == SearchScope.Both;

            var elements = SelectedQueueItems.Select(q => q.Model).OfType<ElementModel>().ToList();
            var modifiedElements = _parent.FindReplaceService.Execute(elements, findText, replaceText, searchNames, searchParams);

            foreach (var item in SelectedQueueItems)
            {
                if (item.Model is ElementModel el && modifiedElements.Contains(el))
                {
                    item.IsEdited = true;
                    item.RaisePropertyChanged(nameof(QueueItemModel.Name));
                    item.RaisePropertyChanged(nameof(QueueItemModel.Model));
                }
            }

            RefreshUIState(false);
            StagingQueueView?.Refresh();
        }

        private void ExecuteApplyEdits(object? parameter)
        {
            if (IsBusy) return;

            foreach (var item in SelectedQueueItems)
            {
                item.IsEdited = true;
            }
            RefreshUIState(true);
            _parent.ActiveWorkspace = WorkspaceMode.Idle;
        }

        private void ExecuteCancelEdits(object? parameter)
        {
            if (IsBusy) return;

            foreach (var item in SelectedQueueItems)
            {
                item.Revert();
                if (_originalIntents.TryGetValue(item, out var backup))
                {
                    item.WillEnforce = backup.WillEnforce;
                    item.WillSave = backup.WillSave;
                    item.IsEdited = backup.IsEdited;
                    item.IsDiffed = backup.IsDiffed;
                }
            }
            RefreshUIState(true);
            _parent.ActiveWorkspace = WorkspaceMode.Idle;
        }

        private void RefreshUIState(bool clearWrappers = false)
        {
            if (clearWrappers)
            {
                _activeWrappers.Clear();
                _activeEditorCatalog = null;
                foreach (var param in DisplayParameters)
                {
                    param.PropertyChanged -= DisplayParam_PropertyChanged;
                }
                DisplayParameters.Clear();
            }
            else
            {
                _activeWrappers = SelectedQueueItems.Select(q => q.GetWrapper(
                    _userPromptService,
                    _standardsDialogService,
                    _activeEditorCatalog,
                    _wrappedElementsProvider)).ToList();
            }

            OnPropertyChanged(nameof(SelectedElement));
            UpdateSelectedElementSubscription();
            RaiseIdentityHeaderStateChanged();

            if (!clearWrappers)
            {
                CalculateParameterIntersection();
            }

            OnPropertyChanged(nameof(SelectedItemName));
            OnPropertyChanged(nameof(SelectedItemErrorMessage));
        }

        private void UpdateSelectedElementSubscription()
        {
            if (_subscribedWrapper != null)
            {
                _subscribedWrapper.PropertyChanged -= SelectedElementWrapper_PropertyChanged;
            }

            _subscribedWrapper = SelectedElement;

            if (_subscribedWrapper != null)
            {
                _subscribedWrapper.PropertyChanged += SelectedElementWrapper_PropertyChanged;
                _lastSelectedName = _subscribedWrapper.Name;
            }
            else
            {
                _lastSelectedName = string.Empty;
            }
        }

        private void SelectedElementWrapper_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is ElementTypeWrapperVM wrapper && wrapper == _subscribedWrapper)
            {
                var queueItem = SelectedQueueItems.FirstOrDefault(q => q.Model == wrapper.GetUpdatedModel());
                if (queueItem != null)
                {
                    if (e.PropertyName == nameof(ElementTypeWrapperVM.Name))
                    {
                        string oldName = _lastSelectedName;
                        string newName = wrapper.Name;
                        if (oldName != newName)
                        {
                            _parent.ReplaceReferences(queueItem.TargetModel, oldName, newName);
                            _lastSelectedName = newName;

                            queueItem.IsEdited = true;
                            queueItem.ErrorMessage = null;
                            queueItem.RaisePropertyChanged(nameof(QueueItemModel.Name));
                            queueItem.RaisePropertyChanged(nameof(QueueItemModel.Model));

                            OnPropertyChanged(nameof(SelectedItemName));
                            OnPropertyChanged(nameof(SelectedNameOrCount));
                        }
                    }
                    else if (e.PropertyName == nameof(ElementTypeWrapperVM.AliasesString))
                    {
                        queueItem.IsEdited = true;
                        queueItem.ErrorMessage = null;
                        queueItem.RaisePropertyChanged(nameof(QueueItemModel.Model));
                        OnPropertyChanged(nameof(SelectedAliasesString));
                    }
                }
            }
        }

        private void RaiseIdentityHeaderStateChanged()
        {
            OnPropertyChanged(nameof(IsSingleElementSelected));
            OnPropertyChanged(nameof(SelectedNameOrCount));
            OnPropertyChanged(nameof(SelectedDisplayClass));
            OnPropertyChanged(nameof(SelectedAliasesString));
        }

        private void CalculateParameterIntersection()
        {
            foreach (var param in DisplayParameters)
            {
                param.PropertyChanged -= DisplayParam_PropertyChanged;
            }
            DisplayParameters.Clear();

            if (SelectedQueueItems.Count == 0 || _activeWrappers.Count == 0)
            {
                return;
            }

            if (_activeWrappers.Count == 1)
            {
                foreach (var param in _activeWrappers[0].Parameters)
                {
                    param.PropertyChanged += DisplayParam_PropertyChanged;
                    DisplayParameters.Add(param);
                }
                return;
            }

            // Multiple elements selected: compute parameter intersection matching Name and StorageType
            var firstElement = _activeWrappers[0];
            var commonParams = firstElement.Parameters
                .Select(p => new { p.Name, p.StorageType })
                .ToList();

            for (int i = 1; i < _activeWrappers.Count; i++)
            {
                var currentElement = _activeWrappers[i];
                commonParams = commonParams
                    .Intersect(currentElement.Parameters.Select(p => new { p.Name, p.StorageType }))
                    .ToList();
            }

            // Create display wrappers representing the intersection states
            foreach (var common in commonParams)
            {
                var matchingParams = _activeWrappers
                    .Select(w => w.Parameters.First(p => p.Name == common.Name))
                    .ToList();

                string firstVal = matchingParams[0].Value;
                bool isMixed = matchingParams.Any(p => p.Value != firstVal || p.IsMixedValue);
                bool isReadOnly = matchingParams.Any(p => p.IsReadOnly);

                string? guid = matchingParams[0].GUID;
                long id = matchingParams[0].Id;
                bool isShared = matchingParams[0].IsShared;

                // Create dummy ParameterModel representing the intersection
                var dummyModel = new ParameterModel(
                    common.Name,
                    isMixed ? "<Varies>" : firstVal,
                    null,
                    common.StorageType,
                    (int)id,
                    guid,
                    isShared,
                    isReadOnly
                );

                var displayParam = new ParameterWrapperVM(
                    dummyModel,
                    matchingParams[0].GetModel() != null ? _activeWrappers[0].GetUpdatedModel() : null,
                    null,
                    _userPromptService,
                    _standardsDialogService,
                    _activeEditorCatalog,
                    _wrappedElementsProvider);
                if (isMixed)
                {
                    displayParam.IsMixedValue = true;
                }

                displayParam.PropertyChanged += DisplayParam_PropertyChanged;
                DisplayParameters.Add(displayParam);
            }
        }

        private void DisplayParam_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ParameterWrapperVM.Value) || e.PropertyName == nameof(ParameterWrapperVM.IsMixedValue))
            {
                if (sender is ParameterWrapperVM displayParam)
                {
                    string newValue = displayParam.Value;
                    string paramName = displayParam.Name;

                    // Propagate modified parameter value to all selected elements in editing wrappers
                    foreach (var wrapper in _activeWrappers)
                    {
                        var targetParam = wrapper.Parameters.FirstOrDefault(p => p.Name == paramName);
                        if (targetParam != null && !targetParam.IsReadOnly)
                        {
                            string oldVal = targetParam.Value;
                            targetParam.Value = newValue;
                            targetParam.IsMixedValue = false;

                            // Cascading element ID updates for swapped values (like Pattern, Material, etc.)
                            if (paramName.EndsWith("Id") && oldVal != newValue)
                            {
                                string oldName = oldVal;
                                _parent.ReplaceReferences(wrapper.GetUpdatedModel(), oldName, newValue);
                            }
                        }
                    }

                    // Update UI state
                    displayParam.IsMixedValue = false;
                    foreach (var item in SelectedQueueItems)
                    {
                        item.IsEdited = true;
                        item.ErrorMessage = null;
                    }
                    OnPropertyChanged(nameof(SelectedItemErrorMessage));
                }
            }
        }
    }
}
