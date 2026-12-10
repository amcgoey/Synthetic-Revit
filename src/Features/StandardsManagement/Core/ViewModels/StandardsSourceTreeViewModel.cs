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
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Operations;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// ViewModel that manages the standard source tabs, tree hierarchies, search filtering, and document extraction.
    /// </summary>
    public class StandardsSourceTreeViewModel : ViewModelBase
    {
        private readonly IFileDialogService _fileDialogService;
        private readonly IStandardsDialogService? _standardsDialogService;
        private readonly IUserPromptService? _userPromptService;
        private readonly ICoalescedRevitDispatcher<IStandardsManagementAdapter>? _dispatcher;
        private readonly Func<bool>? _isBusyProvider;
        private readonly Action<ActiveDocumentContext>? _onActiveDocumentContextUpdated;

        private ObservableCollection<ProjectStandardsSourceViewModel> _availableSources = new ObservableCollection<ProjectStandardsSourceViewModel>();
        private ProjectStandardsSourceViewModel? _selectedSource;
        private string _searchText = string.Empty;

        /// <summary>
        /// Gets or sets the collection of loaded standard sources (tabs).
        /// </summary>
        public ObservableCollection<ProjectStandardsSourceViewModel> AvailableSources
        {
            get => _availableSources;
            set => SetProperty(ref _availableSources, value);
        }

        /// <summary>
        /// Gets or sets the currently active source tab.
        /// </summary>
        public ProjectStandardsSourceViewModel? SelectedSource
        {
            get => _selectedSource;
            set => SetProperty(ref _selectedSource, value);
        }

        /// <summary>
        /// Gets or sets the search filter text.
        /// </summary>
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    ApplySearchFilter();
                }
            }
        }

        /// <summary>
        /// Gets the command to load a JSON standards file as a source tab.
        /// </summary>
        public ICommand AddFileSourceCommand { get; }

        /// <summary>
        /// Gets the command to pick and extract standards from open Revit models.
        /// </summary>
        public ICommand AddRevitModelCommand { get; }

        /// <summary>
        /// Gets the command to close a source tab.
        /// </summary>
        public ICommand CloseSourceCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="StandardsSourceTreeViewModel"/> class.
        /// </summary>
        public StandardsSourceTreeViewModel(
            IFileDialogService fileDialogService,
            IStandardsDialogService? standardsDialogService = null,
            IUserPromptService? userPromptService = null,
            ICoalescedRevitDispatcher<IStandardsManagementAdapter>? dispatcher = null,
            Func<bool>? isBusyProvider = null,
            Action<ActiveDocumentContext>? onActiveDocumentContextUpdated = null)
        {
            _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
            _standardsDialogService = standardsDialogService;
            _userPromptService = userPromptService;
            _dispatcher = dispatcher;
            _isBusyProvider = isBusyProvider;
            _onActiveDocumentContextUpdated = onActiveDocumentContextUpdated;

            AddFileSourceCommand = new RelayCommand(ExecuteAddFileSource);
            AddRevitModelCommand = new RelayCommand(_ => _ = ExecuteAddRevitModelAsync(), _ => CanExecuteAddRevitModel());
            CloseSourceCommand = new RelayCommand(ExecuteCloseSource, CanExecuteCloseSource);
        }

        /// <summary>
        /// Loads a JSON standard file and appends it as a new source tab.
        /// </summary>
        public void LoadFileSource(string path, string displayName)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            try
            {
                string json = File.ReadAllText(path);
                var elements = PocoJsonSerializer.FromJson(json);
                var hierarchy = StandardsHierarchyUtility.BuildHierarchy(elements);

                var source = new ProjectStandardsSourceViewModel
                {
                    DisplayName = displayName,
                    SourcePath = path,
                    IsRevitSource = false
                };

                foreach (var group in hierarchy)
                {
                    source.SourceHierarchy.Add(group);
                }

                AvailableSources.Add(source);
                SelectedSource = source;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Failed to load standards file '{path}': {ex.Message}");
            }
        }

        private bool IsBusy => (_dispatcher?.IsBusy ?? false) || (_isBusyProvider?.Invoke() ?? false);

        private bool CanExecuteAddRevitModel()
        {
            return _dispatcher != null && _standardsDialogService != null && !IsBusy;
        }

        private void ExecuteAddFileSource(object? parameter)
        {
            string? path = _fileDialogService.OpenFileDialog("JSON files (*.json)|*.json", "Load Standards File", "");
            if (!string.IsNullOrEmpty(path))
            {
                LoadFileSource(path, Path.GetFileName(path));
            }
        }

        /// <summary>
        /// Enumerates open Revit documents, prompts the user to select documents and filters,
        /// and extracts their standards onto new source tabs.
        /// </summary>
        public async Task ExecuteAddRevitModelAsync()
        {
            if (!CanExecuteAddRevitModel()) return;

            RevitDispatchOutcome<StandardsSessionSnapshot> sessionOutcome = await _dispatcher!.DispatchAsync(
                (adapter, ct) => adapter.GetOpenDocuments(ct),
                RevitDispatchMode.RejectIfBusy);

            if (!sessionOutcome.IsSuccess)
            {
                HandleNonSuccessDispatch(sessionOutcome.Status, sessionOutcome.ErrorMessage, "Load Revit Model");
                return;
            }

            StandardsSessionSnapshot? snapshot = sessionOutcome.Value;
            if (snapshot == null) return;

            _onActiveDocumentContextUpdated?.Invoke(snapshot.ActiveDocument);

            var dialogVm = new SelectRevitDocumentViewModel(snapshot.OpenDocuments);
            bool? dialogResult = _standardsDialogService!.ShowDocumentPicker(dialogVm);
            if (dialogResult != true) return;

            IReadOnlyList<string> selectedKeys = dialogVm.SelectedDocumentKeys;
            if (selectedKeys.Count == 0) return;

            var request = new StandardsExtractionRequest
            {
                DocumentKeys = selectedKeys,
                SelectedGroupings = dialogVm.SelectedFamilyGroupings,
                ScanFamilies = dialogVm.ScanFamilies,
                IncludeNestedFamilies = dialogVm.IncludeNestedFamilies
            };

            RevitDispatchOutcome<StandardsExtractionOutcome> extractionOutcome = await _dispatcher.DispatchAsync(
                request,
                (adapter, req, ct, progress) => adapter.ExtractStandards(req, ct, progress),
                RevitDispatchMode.RejectIfBusy);

            if (!extractionOutcome.IsSuccess)
            {
                HandleNonSuccessDispatch(extractionOutcome.Status, extractionOutcome.ErrorMessage, "Extract Revit Standards");
                return;
            }

            StandardsExtractionOutcome? outcome = extractionOutcome.Value;
            if (outcome == null) return;

            _onActiveDocumentContextUpdated?.Invoke(outcome.ActiveDocument);

            foreach (StandardsExtractedSource extracted in outcome.Sources)
            {
                var hierarchy = StandardsHierarchyUtility.BuildHierarchy(extracted.Elements);
                var source = new ProjectStandardsSourceViewModel
                {
                    DisplayName = extracted.DisplayName,
                    SourcePath = extracted.SourcePath,
                    IsRevitSource = true
                };

                foreach (var group in hierarchy)
                {
                    source.SourceHierarchy.Add(group);
                }

                AvailableSources.Add(source);
                SelectedSource = source;
            }

            if (outcome.SkippedDocumentWarnings.Count > 0)
            {
                _userPromptService?.ShowMessage(
                    string.Join(Environment.NewLine, outcome.SkippedDocumentWarnings),
                    "Skipped Revit Documents");
            }
        }

        private void HandleNonSuccessDispatch(DispatchStatus status, string? errorMessage, string operationTitle)
        {
            if (status == DispatchStatus.Cancelled || status == DispatchStatus.BusyRejected)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(errorMessage))
            {
                _userPromptService?.ShowMessage(errorMessage!, operationTitle);
            }
        }

        private bool CanExecuteCloseSource(object? parameter)
        {
            if (parameter is ProjectStandardsSourceViewModel source)
            {
                return source.DisplayName != "Default Firm Standard";
            }
            return false;
        }

        private void ExecuteCloseSource(object? parameter)
        {
            if (parameter is ProjectStandardsSourceViewModel source)
            {
                ClearSourceDataRecursive(source);
                AvailableSources.Remove(source);

                if (SelectedSource == source)
                {
                    SelectedSource = AvailableSources.FirstOrDefault();
                }
            }
        }

        private static void ClearSourceDataRecursive(ProjectStandardsSourceViewModel source)
        {
            foreach (var group in source.SourceHierarchy)
            {
                ClearTreeItemRecursive(group);
            }
            source.SourceHierarchy.Clear();
        }

        private static void ClearTreeItemRecursive(SourceTreeItemViewModel item)
        {
            foreach (var child in item.Children)
            {
                ClearTreeItemRecursive(child);
            }
            item.Children.Clear();
            item.Parent = null;
        }

        private void ApplySearchFilter()
        {
            foreach (var source in AvailableSources)
            {
                if (source != null)
                {
                    foreach (var group in source.SourceHierarchy)
                    {
                        UpdateVisibilityRecursive(group, SearchText);
                    }
                }
            }
        }

        private static bool UpdateVisibilityRecursive(SourceTreeItemViewModel node, string query)
        {
            if (string.IsNullOrEmpty(query))
            {
                node.IsVisible = true;
                node.IsExpanded = node is StandardGroupModel;
                foreach (var child in node.Children)
                {
                    UpdateVisibilityRecursive(child, query);
                }
                return true;
            }

            bool anyChildVisible = false;
            foreach (var child in node.Children)
            {
                if (UpdateVisibilityRecursive(child, query))
                {
                    anyChildVisible = true;
                }
            }

            bool selfMatches = node.Name != null && node.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            node.IsVisible = selfMatches || anyChildVisible;
            if (anyChildVisible)
            {
                node.IsExpanded = true;
            }
            return node.IsVisible;
        }
    }
}
