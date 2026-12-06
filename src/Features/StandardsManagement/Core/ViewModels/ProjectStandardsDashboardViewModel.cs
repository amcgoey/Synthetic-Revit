using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// ViewModel that manages the Project Standards Dashboard modeless window.
    /// Orchestrates multiple source tabs, hierarchical trees, search filtering, staging, and execution.
    /// </summary>
    public class ProjectStandardsDashboardViewModel : ViewModelBase, IProjectStandardsDashboard, IDisposable
    {
        private readonly ICoalescedRevitDispatcher<IStandardsManagementAdapter>? _dispatcher;
        private readonly IStandardsDialogService _standardsDialogService;
        private readonly IFileDialogService _dialogService;
        private readonly IStandardsExportService _exportService;
        private readonly IUserPromptService _userPromptService;
        private readonly IFindReplaceService _findReplaceService;
        private readonly IPocoIdentityService _pocoIdentityService;

        private readonly StandardsSourceTreeViewModel _sourceTreeViewModel;
        private readonly StagingQueueViewModel _stagingQueueViewModel;
        private readonly StandardsExecutionPipelineViewModel _standardsExecutionViewModel;

        private ActiveDocumentContext _activeDocumentContext = new ActiveDocumentContext();
        private WorkspaceMode _activeWorkspace = WorkspaceMode.Idle;
        private bool _disposed;

        public IPocoIdentityService PocoIdentityService => _pocoIdentityService;
        public IFindReplaceService FindReplaceService => _findReplaceService;
        public IFileDialogService DialogService => _dialogService;

        public StandardsSourceTreeViewModel SourceTreeViewModel => _sourceTreeViewModel;
        public StagingQueueViewModel StagingQueueViewModel => _stagingQueueViewModel;
        public StandardsExecutionPipelineViewModel StandardsExecutionPipelineViewModel => _standardsExecutionViewModel;

        /// <summary>
        /// Gets a value indicating whether an asynchronous Revit external event operation is currently pending or executing.
        /// </summary>
        public bool IsBusy => _dispatcher?.IsBusy ?? false;

        /// <summary>
        /// Gets a value indicating whether this ViewModel has been disposed.
        /// </summary>
        public bool IsDisposed => _disposed;

        /// <summary>
        /// Gets the active document context tracked across adapter turns.
        /// </summary>
        public ActiveDocumentContext ActiveDocumentContext => _activeDocumentContext;

        /// <summary>
        /// Gets the session-scoped key of the active Revit document.
        /// </summary>
        public string ActiveDocumentKey => _activeDocumentContext.DocumentKey;

        /// <summary>
        /// Gets the active document's standards settings, if available.
        /// </summary>
        public StandardsSettings? Settings => _activeDocumentContext.StandardsSettings;

        /// <summary>
        /// Gets the staging queue collection.
        /// </summary>
        public ObservableCollection<QueueItemModel> StagingQueue => _stagingQueueViewModel.StagingQueue;

        /// <summary>
        /// Gets the grouped collection view of the staging queue.
        /// </summary>
        public ICollectionView StagingQueueView => _stagingQueueViewModel.StagingQueueView;

        public ObservableCollection<ParameterWrapperVM> DisplayParameters => _stagingQueueViewModel.DisplayParameters;
        public ElementTypeWrapperVM? SelectedElement => _stagingQueueViewModel.SelectedElement;
        public bool IsSingleElementSelected => _stagingQueueViewModel.IsSingleElementSelected;

        public string SelectedNameOrCount
        {
            get => _stagingQueueViewModel.SelectedNameOrCount;
            set => _stagingQueueViewModel.SelectedNameOrCount = value;
        }

        public string SelectedDisplayClass => _stagingQueueViewModel.SelectedDisplayClass;

        public string SelectedAliasesString
        {
            get => _stagingQueueViewModel.SelectedAliasesString;
            set => _stagingQueueViewModel.SelectedAliasesString = value;
        }

        public IEnumerable<ElementTypeWrapperVM> WrappedElements => AllWrappedElements;

        public IEnumerable<ElementTypeWrapperVM> AllWrappedElements
        {
            get
            {
                var list = new List<ElementTypeWrapperVM>();
                foreach (var qItem in StagingQueue)
                {
                    list.Add(qItem.GetWrapper(_userPromptService, _standardsDialogService));
                }
                if (SelectedSource != null)
                {
                    var sourceElements = new List<ElementModel>();
                    foreach (var node in SelectedSource.SourceHierarchy)
                    {
                        GetElementModelsFromHierarchy(node, sourceElements);
                    }
                    foreach (var elem in sourceElements)
                    {
                        list.Add(new ElementTypeWrapperVM(elem, null, _userPromptService, _standardsDialogService));
                    }
                }
                return list;
            }
        }

        /// <summary>
        /// Gets or sets the active right pane sub-workspace mode.
        /// </summary>
        public WorkspaceMode ActiveWorkspace
        {
            get => _activeWorkspace;
            set => SetProperty(ref _activeWorkspace, value);
        }

        /// <summary>
        /// Gets or sets the target file path for save actions.
        /// </summary>
        public string? SaveFilePath
        {
            get => _standardsExecutionViewModel.SaveFilePath;
            set => _standardsExecutionViewModel.SaveFilePath = value;
        }

        /// <summary>
        /// Gets whether the save path panel should be active/visible in the UI.
        /// </summary>
        public bool IsSavePathActive => _standardsExecutionViewModel.IsSavePathActive;

        public string FindText
        {
            get => _stagingQueueViewModel.FindText;
            set => _stagingQueueViewModel.FindText = value;
        }

        public string ReplaceText
        {
            get => _stagingQueueViewModel.ReplaceText;
            set => _stagingQueueViewModel.ReplaceText = value;
        }

        public SearchScope FindReplaceScope
        {
            get => _stagingQueueViewModel.FindReplaceScope;
            set => _stagingQueueViewModel.FindReplaceScope = value;
        }

        public IEnumerable<SearchScope> AvailableSearchScopes => Enum.GetValues(typeof(SearchScope)).Cast<SearchScope>();

        public string SelectedItemName
        {
            get => _stagingQueueViewModel.SelectedItemName;
            set => _stagingQueueViewModel.SelectedItemName = value;
        }

        public string? SelectedItemErrorMessage => _stagingQueueViewModel.SelectedItemErrorMessage;
        public ObservableCollection<QueueItemModel> SelectedQueueItems => _stagingQueueViewModel.SelectedQueueItems;
        public ObservableCollection<DuplicateClusterModel> ActiveDiffClusters => _stagingQueueViewModel.ActiveDiffClusters;
        public List<SerializationResultModel> LastExecutionResults { get; } = new List<SerializationResultModel>();

        public ObservableCollection<ProjectStandardsSourceViewModel> AvailableSources
        {
            get => _sourceTreeViewModel.AvailableSources;
            set => _sourceTreeViewModel.AvailableSources = value;
        }

        public ProjectStandardsSourceViewModel? SelectedSource
        {
            get => _sourceTreeViewModel.SelectedSource;
            set => _sourceTreeViewModel.SelectedSource = value;
        }

        public string SearchText
        {
            get => _sourceTreeViewModel.SearchText;
            set => _sourceTreeViewModel.SearchText = value;
        }

        public bool UpdateFamilies
        {
            get => _standardsExecutionViewModel.UpdateFamilies;
            set => _standardsExecutionViewModel.UpdateFamilies = value;
        }

        public bool ProcessNestedRecursive
        {
            get => _standardsExecutionViewModel.ProcessNestedRecursive;
            set => _standardsExecutionViewModel.ProcessNestedRecursive = value;
        }

        public bool PurgeUnusedStyleTypes
        {
            get => _standardsExecutionViewModel.PurgeUnusedStyleTypes;
            set => _standardsExecutionViewModel.PurgeUnusedStyleTypes = value;
        }

        public string CategoryFilter
        {
            get => _standardsExecutionViewModel.CategoryFilter;
            set => _standardsExecutionViewModel.CategoryFilter = value;
        }

        public List<string> AvailableCategoryFilters => _standardsExecutionViewModel.AvailableCategoryFilters;

        #region Commands
        public ICommand AddFileSourceCommand => _sourceTreeViewModel.AddFileSourceCommand;
        public ICommand AddRevitModelCommand => _sourceTreeViewModel.AddRevitModelCommand;
        public ICommand CloseSourceCommand => _sourceTreeViewModel.CloseSourceCommand;
        public ICommand EnforceCommand => _standardsExecutionViewModel.EnforceCommand;
        public ICommand SaveCommand => _standardsExecutionViewModel.SaveCommand;
        public ICommand SaveAndEnforceCommand => _standardsExecutionViewModel.SaveAndEnforceCommand;
        public ICommand BrowseSavePathCommand => _standardsExecutionViewModel.BrowseSavePathCommand;
        public ICommand PushToQueueCommand => _stagingQueueViewModel.PushToQueueCommand;
        public ICommand RemoveFromQueueCommand => _stagingQueueViewModel.RemoveFromQueueCommand;
        public ICommand MergeQueueCommand => _stagingQueueViewModel.MergeQueueCommand;
        public ICommand EditCommand => _stagingQueueViewModel.EditCommand;
        public ICommand DiffCommand => _stagingQueueViewModel.DiffCommand;
        public ICommand RunQueueCommand => _standardsExecutionViewModel.RunQueueCommand;
        public ICommand BatchFindReplaceCommand => _stagingQueueViewModel.BatchFindReplaceCommand;
        public ICommand ApplyEditsCommand => _stagingQueueViewModel.ApplyEditsCommand;
        public ICommand CancelEditsCommand => _stagingQueueViewModel.CancelEditsCommand;
        public ICommand ResolveConflictCommand => _stagingQueueViewModel.ResolveConflictCommand;
        #endregion

        /// <summary>
        /// Initializes a new instance of the <see cref="ProjectStandardsDashboardViewModel"/> class.
        /// </summary>
        public ProjectStandardsDashboardViewModel(
            ICoalescedRevitDispatcher<IStandardsManagementAdapter>? standardsDispatcher,
            IStandardsDialogService standardsDialogService,
            IFileDialogService dialogService,
            IStandardsExportService exportService,
            IUserPromptService userPromptService,
            IFindReplaceService findReplaceService,
            IPocoIdentityService pocoIdentityService,
            ActiveDocumentContext? initialActiveDocument = null)
        {
            _dispatcher = standardsDispatcher;
            _standardsDialogService = standardsDialogService ?? throw new ArgumentNullException(nameof(standardsDialogService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
            _userPromptService = userPromptService ?? throw new ArgumentNullException(nameof(userPromptService));
            _findReplaceService = findReplaceService ?? throw new ArgumentNullException(nameof(findReplaceService));
            _pocoIdentityService = pocoIdentityService ?? throw new ArgumentNullException(nameof(pocoIdentityService));

            if (_dispatcher != null)
            {
                _dispatcher.IsBusyChanged += OnDispatcherIsBusyChanged;
            }

            _sourceTreeViewModel = new StandardsSourceTreeViewModel(
                dialogService,
                standardsDialogService,
                userPromptService,
                standardsDispatcher,
                () => IsBusy,
                ApplyActiveDocumentContext);

            _stagingQueueViewModel = new StagingQueueViewModel(
                this,
                _pocoIdentityService,
                standardsDispatcher,
                standardsDialogService,
                userPromptService,
                () => AllWrappedElements,
                ApplyActiveDocumentContext);

            _standardsExecutionViewModel = new StandardsExecutionPipelineViewModel(
                this,
                dialogService,
                exportService,
                standardsDialogService,
                userPromptService,
                standardsDispatcher,
                () => _activeDocumentContext,
                ApplyActiveDocumentContext);

            RegisterPropertyChangedHandlers();
            Initialize(initialActiveDocument);
        }

        private void Initialize(ActiveDocumentContext? initialActiveDocument)
        {
            if (initialActiveDocument != null)
            {
                _activeDocumentContext = initialActiveDocument;

                StandardsSettings? settings = initialActiveDocument.StandardsSettings;
                if (settings != null && !string.IsNullOrEmpty(settings.StandardsFilePath))
                {
                    _sourceTreeViewModel.LoadFileSource(settings.StandardsFilePath, "Default Firm Standard");
                    if (SelectedSource != null)
                    {
                        foreach (var group in SelectedSource.SourceHierarchy)
                        {
                            group.IsChecked = true;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(initialActiveDocument.DefaultSaveFilePath))
                {
                    SaveFilePath = initialActiveDocument.DefaultSaveFilePath;
                    return;
                }
            }

            string fallbackDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            SaveFilePath = Path.Combine(fallbackDirectory, "Project Standards.json");
        }

        private void ApplyActiveDocumentContext(ActiveDocumentContext? context)
        {
            if (_disposed || context == null)
            {
                return;
            }

            bool keyChanged = !string.Equals(_activeDocumentContext.DocumentKey, context.DocumentKey, StringComparison.Ordinal);
            _activeDocumentContext = context;

            if (keyChanged)
            {
                ActiveDiffClusters.Clear();
                if (!string.IsNullOrEmpty(context.DefaultSaveFilePath))
                {
                    SaveFilePath = context.DefaultSaveFilePath;
                }
                OnPropertyChanged(nameof(ActiveDocumentKey));
                OnPropertyChanged(nameof(Settings));
                OnPropertyChanged(nameof(ActiveDocumentContext));
            }
        }

        private void OnDispatcherIsBusyChanged(object? sender, EventArgs e)
        {
            if (_disposed)
            {
                return;
            }

            OnPropertyChanged(nameof(IsBusy));
            if (System.Windows.Application.Current != null)
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public void GetElementModelsFromHierarchy(SourceTreeItemViewModel node, List<ElementModel> list)
        {
            if (node == null) return;
            if (node is StandardElementModel sem && sem.Element != null)
            {
                list.Add(sem.Element);
            }
            if (node.Children != null)
            {
                foreach (var child in node.Children)
                {
                    GetElementModelsFromHierarchy(child, list);
                }
            }
        }

        public List<StandardElementModel> GetCheckedElements()
        {
            var list = new List<StandardElementModel>();
            if (SelectedSource == null) return list;

            foreach (var group in SelectedSource.SourceHierarchy)
            {
                foreach (var classNode in group.Children.OfType<StandardClassModel>())
                {
                    foreach (var elemNode in classNode.Children.OfType<StandardElementModel>())
                    {
                        if (elemNode.IsChecked == true)
                        {
                            list.Add(elemNode);
                        }
                    }
                }
            }

            return list;
        }

        public void ReplaceReferences(ObjectModel oldElement, string oldName, string newName)
        {
            var nameAndAliases = new List<string> { oldName };
            if (oldElement is ElementModel oldEl && oldEl.Aliases != null)
            {
                nameAndAliases.AddRange(oldEl.Aliases);
            }

            foreach (var qItem in StagingQueue)
            {
                var el = qItem.TargetModel;
                if (el == oldElement) continue;

                UpdateModelReferences(el, oldElement as ElementModel, nameAndAliases, newName);
            }
        }

        public void ReplaceQueueReferences(List<QueueItemModel> oldElements, string newName)
        {
            var nameAndAliases = new List<string>();
            foreach (var oldEl in oldElements)
            {
                nameAndAliases.Add(oldEl.Name);
                if (oldEl.Model is ElementModel oldElementModel && oldElementModel.Aliases != null)
                {
                    nameAndAliases.AddRange(oldElementModel.Aliases);
                }
            }

            ElementModel? sourceElement = oldElements.FirstOrDefault()?.Model as ElementModel;

            foreach (var qItem in StagingQueue)
            {
                var el = qItem.TargetModel;
                if (oldElements.Contains(qItem)) continue;

                UpdateModelReferences(el, sourceElement, nameAndAliases, newName);
            }
        }

        private static void UpdateModelReferences(
            ObjectModel el,
            ElementModel? sourceElement,
            List<string> nameAndAliases,
            string newName)
        {
            string? sourceClass = sourceElement?.Class;
            ViewModel? sourceView = sourceElement as ViewModel;
            bool isSourceView = sourceView != null;
            bool isSourceViewTemplate = sourceView?.IsViewTemplate == true;
            string? sourceViewType = sourceView?.ViewType?.Value;

            bool IsClassCompatible(string? targetClass)
            {
                if (string.IsNullOrEmpty(targetClass) || string.IsNullOrEmpty(sourceClass))
                {
                    return true;
                }

                if (string.Equals(targetClass, sourceClass, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var sourceDesc = StandardTypeMetadataRegistry.GetDescriptorByClass(sourceClass);
                var targetDesc = StandardTypeMetadataRegistry.GetDescriptorByClass(targetClass);
                if (sourceDesc != null && targetDesc != null)
                {
                    return string.Equals(sourceDesc.BucketName, targetDesc.BucketName, StringComparison.OrdinalIgnoreCase);
                }

                return false;
            }

            bool ShouldRewriteIdModel(ElementIdModel? idModel, bool isTemplateSlot, string? expectedTargetViewType)
            {
                if (idModel == null || !nameAndAliases.Contains(idModel.Name, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (isTemplateSlot)
                {
                    if (!isSourceView || !isSourceViewTemplate)
                    {
                        return false;
                    }

                    if (!string.IsNullOrEmpty(sourceViewType) &&
                        !string.IsNullOrEmpty(expectedTargetViewType) &&
                        !string.Equals(sourceViewType, expectedTargetViewType, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                else if (isSourceView)
                {
                    // A ViewModel cannot match non-view slots (MaterialId, FillPatternId, LevelId, TitleBlockTypeId, etc.)
                    return false;
                }

                return IsClassCompatible(idModel.Class);
            }

            static void RewriteIdModel(ElementIdModel idModel, string updatedName)
            {
                idModel.Name = updatedName;
                idModel.Id = 0;
                idModel.UniqueId = null;
            }

            var handledIdModels = new HashSet<ElementIdModel>(ReferenceEqualityComparer.Instance);
            string? hostViewType = (el as ViewModel)?.ViewType?.Value;

            if (el is ElementModel elModel && elModel.Parameters != null)
            {
                foreach (var param in elModel.Parameters)
                {
                    if (param.ValueElemId != null)
                    {
                        handledIdModels.Add(param.ValueElemId);
                    }

                    if (param.StorageType != "ElementId") continue;

                    bool isTemplateParam = param.Id == -1006905 ||
                                           string.Equals(param.Name, "View Template", StringComparison.OrdinalIgnoreCase) ||
                                           string.Equals(param.Name, "Default Template applied to new views", StringComparison.OrdinalIgnoreCase);

                    if (isTemplateParam && (!isSourceView || !isSourceViewTemplate))
                    {
                        continue;
                    }

                    if (isTemplateParam &&
                        !string.IsNullOrEmpty(sourceViewType) &&
                        !string.IsNullOrEmpty(hostViewType) &&
                        !string.Equals(sourceViewType, hostViewType, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    bool valueMatches = !string.IsNullOrEmpty(param.Value) &&
                                        nameAndAliases.Contains(param.Value, StringComparer.OrdinalIgnoreCase) &&
                                        (!isSourceView || isTemplateParam);
                    bool elemIdMatches = ShouldRewriteIdModel(param.ValueElemId, isTemplateParam, hostViewType);

                    if (valueMatches || elemIdMatches)
                    {
                        if (valueMatches)
                        {
                            param.Value = newName;
                        }

                        if (param.ValueElemId != null &&
                            (elemIdMatches || (string.IsNullOrEmpty(param.ValueElemId.Class) &&
                                               nameAndAliases.Contains(param.ValueElemId.Name, StringComparer.OrdinalIgnoreCase))))
                        {
                            RewriteIdModel(param.ValueElemId, newName);
                        }
                    }
                }
            }

            if (el is ViewModel targetView && targetView.ViewTemplateId != null)
            {
                handledIdModels.Add(targetView.ViewTemplateId);
                if (ShouldRewriteIdModel(targetView.ViewTemplateId, isTemplateSlot: true, expectedTargetViewType: targetView.ViewType?.Value))
                {
                    RewriteIdModel(targetView.ViewTemplateId, newName);
                }
            }

            // Traverse all remaining ElementIdModel fields across ViewModel, capability bags, HostObjTypeModel, MaterialModel, etc.
            var allIdModels = new List<ElementIdModel>();
            CollectIdModels(el, new HashSet<object>(ReferenceEqualityComparer.Instance), allIdModels);
            foreach (var idModel in allIdModels)
            {
                if (handledIdModels.Contains(idModel)) continue;
                if (ShouldRewriteIdModel(idModel, isTemplateSlot: false, expectedTargetViewType: null))
                {
                    RewriteIdModel(idModel, newName);
                }
            }
        }

        private static void CollectIdModels(object? obj, HashSet<object> visited, List<ElementIdModel> results)
        {
            if (obj == null) return;
            if (obj is string || obj.GetType().IsValueType) return;
            if (!visited.Add(obj)) return;

            if (obj is ElementIdModel idModel)
            {
                results.Add(idModel);
                return;
            }

            if (obj is System.Collections.IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    CollectIdModels(item, visited, results);
                }
                return;
            }

            string? ns = obj.GetType().Namespace;
            if (ns != null && ns.StartsWith("Synthetic", StringComparison.OrdinalIgnoreCase))
            {
                var properties = obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
                foreach (var prop in properties)
                {
                    if (prop.GetIndexParameters().Length > 0) continue;
                    if (prop.PropertyType == typeof(string) || prop.PropertyType.IsValueType) continue;

                    try
                    {
                        var val = prop.GetValue(obj);
                        if (val != null)
                        {
                            CollectIdModels(val, visited, results);
                        }
                    }
                    catch
                    {
                        // Ignore properties that throw
                    }
                }
            }
        }

        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();

            public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private void RegisterPropertyChangedHandlers()
        {
            _sourceTreeViewModel.PropertyChanged += OnSubViewModelPropertyChanged;
            _stagingQueueViewModel.PropertyChanged += OnSubViewModelPropertyChanged;
            _standardsExecutionViewModel.PropertyChanged += OnSubViewModelPropertyChanged;
        }

        private void OnSubViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender == _sourceTreeViewModel)
            {
                if (e.PropertyName == nameof(StandardsSourceTreeViewModel.AvailableSources) ||
                    e.PropertyName == nameof(StandardsSourceTreeViewModel.SelectedSource) ||
                    e.PropertyName == nameof(StandardsSourceTreeViewModel.SearchText))
                {
                    OnPropertyChanged(e.PropertyName);
                }
            }
            else if (sender == _stagingQueueViewModel)
            {
                if (e.PropertyName == nameof(StagingQueueViewModel.StagingQueue) ||
                    e.PropertyName == nameof(StagingQueueViewModel.StagingQueueView) ||
                    e.PropertyName == nameof(StagingQueueViewModel.SelectedQueueItems) ||
                    e.PropertyName == nameof(StagingQueueViewModel.SelectedNameOrCount) ||
                    e.PropertyName == nameof(StagingQueueViewModel.SelectedDisplayClass) ||
                    e.PropertyName == nameof(StagingQueueViewModel.SelectedAliasesString) ||
                    e.PropertyName == nameof(StagingQueueViewModel.SelectedElement) ||
                    e.PropertyName == nameof(StagingQueueViewModel.IsSingleElementSelected) ||
                    e.PropertyName == nameof(StagingQueueViewModel.SelectedItemErrorMessage))
                {
                    OnPropertyChanged(e.PropertyName);
                }
            }
            else if (sender == _standardsExecutionViewModel)
            {
                if (e.PropertyName == nameof(StandardsExecutionPipelineViewModel.UpdateFamilies) ||
                    e.PropertyName == nameof(StandardsExecutionPipelineViewModel.ProcessNestedRecursive) ||
                    e.PropertyName == nameof(StandardsExecutionPipelineViewModel.PurgeUnusedStyleTypes) ||
                    e.PropertyName == nameof(StandardsExecutionPipelineViewModel.CategoryFilter) ||
                    e.PropertyName == nameof(StandardsExecutionPipelineViewModel.AvailableCategoryFilters) ||
                    e.PropertyName == nameof(StandardsExecutionPipelineViewModel.SaveFilePath) ||
                    e.PropertyName == nameof(StandardsExecutionPipelineViewModel.IsSavePathActive))
                {
                    OnPropertyChanged(e.PropertyName);
                }
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_dispatcher != null)
            {
                _dispatcher.IsBusyChanged -= OnDispatcherIsBusyChanged;
            }

            _sourceTreeViewModel.PropertyChanged -= OnSubViewModelPropertyChanged;
            _stagingQueueViewModel.PropertyChanged -= OnSubViewModelPropertyChanged;
            _standardsExecutionViewModel.PropertyChanged -= OnSubViewModelPropertyChanged;
        }
    }
}
