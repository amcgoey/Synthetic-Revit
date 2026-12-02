using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.Settings
{
    /// <summary>
    /// Headless-safe ViewModel for the Master-Detail Workset Configuration Wizard.
    /// </summary>
    public class WorksetWizardViewModel : ViewModelBase
    {
        private sealed class CacheKeyComparer : IEqualityComparer<(string FilePath, string GroupName)>
        {
            public bool Equals((string FilePath, string GroupName) x, (string FilePath, string GroupName) y)
            {
                return string.Equals(x.FilePath, y.FilePath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(x.GroupName, y.GroupName, StringComparison.Ordinal);
            }

            public int GetHashCode((string FilePath, string GroupName) obj)
            {
                int h1 = obj.FilePath != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FilePath) : 0;
                int h2 = obj.GroupName != null ? StringComparer.Ordinal.GetHashCode(obj.GroupName) : 0;
                unchecked
                {
                    return (h1 * 397) ^ h2;
                }
            }
        }

        private readonly IFileDialogService _fileDialogService;
        private readonly IWorksetWorkbookReader _workbookReader;
        private readonly Dictionary<string, IReadOnlyList<string>> _sheetNamesCache =
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string FilePath, string GroupName), IReadOnlyList<WorksetModel>> _worksetsCache =
            new Dictionary<(string FilePath, string GroupName), IReadOnlyList<WorksetModel>>(new CacheKeyComparer());

        private WorksetSourceCardDescriptor _firmwideCard;
        private WorksetSourceCardDescriptor _projectFolderCard;
        private WorksetSourceCardDescriptor _customLocationCard;
        private WorksetWorkbookSourceKind _selectedSourceKind;
        private string? _selectedGroup;
        private bool _isLoading;
        private bool _hasError;
        private string _statusMessage = string.Empty;
        private CancellationTokenSource? _loadCts;
        private Task _pendingLoadTask = Task.CompletedTask;
        private int _loadGeneration;
        private bool _suppressGroupReload;
        private bool _isBulkUpdating;

        /// <summary>
        /// Occurs when the wizard requests its host window to close with a <see cref="WorksetWizardResult"/>.
        /// </summary>
        public event Action<WorksetWizardResult>? CloseRequested;

        /// <summary>
        /// Gets a value indicating whether the wizard was launched from the Settings Dashboard.
        /// </summary>
        public bool IsDashboardMode { get; }

        /// <summary>
        /// Gets a value indicating whether the active Revit document is workshared.
        /// </summary>
        public bool IsWorkshared { get; }

        /// <summary>
        /// Gets a value indicating whether selection checkboxes and Save &amp; Import are shown.
        /// </summary>
        public bool ShowSelectionCheckboxes => !IsDashboardMode;

        /// <summary>
        /// Gets the Firmwide Standard source card descriptor.
        /// </summary>
        public WorksetSourceCardDescriptor FirmwideCard
        {
            get => _firmwideCard;
            private set => SetProperty(ref _firmwideCard, value);
        }

        /// <summary>
        /// Gets the Project Folder source card descriptor.
        /// </summary>
        public WorksetSourceCardDescriptor ProjectFolderCard
        {
            get => _projectFolderCard;
            private set => SetProperty(ref _projectFolderCard, value);
        }

        /// <summary>
        /// Gets the Custom Location source card descriptor.
        /// </summary>
        public WorksetSourceCardDescriptor CustomLocationCard
        {
            get => _customLocationCard;
            private set => SetProperty(ref _customLocationCard, value);
        }

        /// <summary>
        /// Gets the currently selected workbook source kind.
        /// </summary>
        public WorksetWorkbookSourceKind SelectedSourceKind
        {
            get => _selectedSourceKind;
            private set
            {
                if (SetProperty(ref _selectedSourceKind, value))
                {
                    OnPropertyChanged(nameof(IsFirmwideSelected));
                    OnPropertyChanged(nameof(IsProjectFolderSelected));
                    OnPropertyChanged(nameof(IsCustomLocationSelected));
                    OnPropertyChanged(nameof(WorksetFile));
                    OnPropertyChanged(nameof(WorksetPath));
                    OnPropertyChanged(nameof(FullPath));
                    OnPropertyChanged(nameof(CanSave));
                    OnPropertyChanged(nameof(CanSaveAndImport));
                }
            }
        }

        /// <summary>
        /// Gets a value indicating whether <see cref="WorksetWorkbookSourceKind.FirmwideStandard"/> is selected.
        /// </summary>
        public bool IsFirmwideSelected => SelectedSourceKind == WorksetWorkbookSourceKind.FirmwideStandard;

        /// <summary>
        /// Gets a value indicating whether <see cref="WorksetWorkbookSourceKind.ProjectFolder"/> is selected.
        /// </summary>
        public bool IsProjectFolderSelected => SelectedSourceKind == WorksetWorkbookSourceKind.ProjectFolder;

        /// <summary>
        /// Gets a value indicating whether <see cref="WorksetWorkbookSourceKind.CustomLocation"/> is selected.
        /// </summary>
        public bool IsCustomLocationSelected => SelectedSourceKind == WorksetWorkbookSourceKind.CustomLocation;

        /// <summary>
        /// Gets the active workbook filename.
        /// </summary>
        public string? WorksetFile => GetActiveCard().WorksetFile;

        /// <summary>
        /// Gets the active workbook directory path (<c>null</c> for Firmwide Standard).
        /// </summary>
        public string? WorksetPath => GetActiveCard().WorksetPath;

        /// <summary>
        /// Gets the resolved full path of the active workbook.
        /// </summary>
        public string FullPath => GetActiveCard().ResolvedFullPath;

        /// <summary>
        /// Gets or sets the selected workset group (worksheet tab).
        /// </summary>
        public string? SelectedGroup
        {
            get => _selectedGroup;
            set
            {
                if (SetProperty(ref _selectedGroup, value))
                {
                    OnPropertyChanged(nameof(CanSave));
                    OnPropertyChanged(nameof(CanSaveAndImport));
                    CommandManager.InvalidateRequerySuggested();
                    if (!_suppressGroupReload && !string.IsNullOrWhiteSpace(value))
                    {
                        StartLoad(FullPath, value);
                    }
                }
            }
        }

        /// <summary>
        /// Gets a value indicating whether a workbook read is currently in progress.
        /// </summary>
        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    OnPropertyChanged(nameof(StatusPillText));
                    OnPropertyChanged(nameof(CanSave));
                    OnPropertyChanged(nameof(CanSaveAndImport));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets a value indicating whether the last workbook load failed.
        /// </summary>
        public bool HasError
        {
            get => _hasError;
            private set
            {
                if (SetProperty(ref _hasError, value))
                {
                    OnPropertyChanged(nameof(StatusPillText));
                    OnPropertyChanged(nameof(CanSave));
                    OnPropertyChanged(nameof(CanSaveAndImport));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets the current diagnostic or error message.
        /// </summary>
        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetProperty(ref _statusMessage, value);
        }

        /// <summary>
        /// Gets the short status pill text for the detail pane header.
        /// </summary>
        public string StatusPillText
        {
            get
            {
                if (IsLoading) return "Reading Workset Groups...";
                if (HasError) return "Error";
                return string.IsNullOrEmpty(SelectedGroup) ? "No Group" : "Ready";
            }
        }

        /// <summary>
        /// Gets the footer guidance text.
        /// </summary>
        public string FooterHint
        {
            get
            {
                if (IsDashboardMode)
                {
                    return "Launched from Settings Dashboard: Save returns draft settings.";
                }

                if (!IsWorkshared)
                {
                    return "Document is not workshared — Save works now; enable worksharing to import.";
                }

                return $"{SelectedCount} of {TotalCount} worksets selected for import";
            }
        }

        /// <summary>
        /// Gets a value indicating whether the Save action is enabled.
        /// </summary>
        public bool CanSave =>
            !IsLoading
            && !HasError
            && !string.IsNullOrWhiteSpace(WorksetFile)
            && !string.IsNullOrWhiteSpace(FullPath)
            && !string.IsNullOrWhiteSpace(SelectedGroup);

        /// <summary>
        /// Gets a value indicating whether the Save &amp; Import action is enabled.
        /// </summary>
        public bool CanSaveAndImport =>
            !IsDashboardMode
            && IsWorkshared
            && CanSave
            && SelectedCount > 0;

        /// <summary>
        /// Gets the count of selected workset rows.
        /// </summary>
        public int SelectedCount => Worksets.Count(w => w.IsSelected);

        /// <summary>
        /// Gets the total count of workset rows in the current group.
        /// </summary>
        public int TotalCount => Worksets.Count;

        /// <summary>
        /// Gets the dynamic label for the Save &amp; Import button.
        /// </summary>
        public string SaveAndImportLabel => $"Save & Import ({SelectedCount})";

        /// <summary>
        /// Gets or sets the tri-state header checkbox value (<c>true</c> = all, <c>false</c> = none, <c>null</c> = partial).
        /// </summary>
        public bool? AllSelected
        {
            get
            {
                if (Worksets.Count == 0)
                {
                    return false;
                }

                int selected = SelectedCount;
                if (selected == 0)
                {
                    return false;
                }

                return selected == Worksets.Count ? (bool?)true : null;
            }
            set => SetAllSelected(value == true);
        }

        /// <summary>
        /// Gets the available workset group tabs discovered in the active workbook.
        /// </summary>
        public ObservableCollection<string> AvailableGroups { get; } = new ObservableCollection<string>();

        /// <summary>
        /// Gets the workset rows for the currently selected workset group.
        /// </summary>
        public ObservableCollection<WorksetWizardRow> Worksets { get; } = new ObservableCollection<WorksetWizardRow>();

        /// <summary>
        /// Gets the command that selects a workbook source card.
        /// </summary>
        public ICommand SelectSourceCommand { get; }

        /// <summary>
        /// Gets the command that selects a workset group tab.
        /// </summary>
        public ICommand SelectGroupCommand { get; }

        /// <summary>
        /// Gets the command that browses for a custom Excel workbook.
        /// </summary>
        public ICommand BrowseCommand { get; }

        /// <summary>
        /// Gets the Save command.
        /// </summary>
        public ICommand SaveCommand { get; }

        /// <summary>
        /// Gets the Save &amp; Import command.
        /// </summary>
        public ICommand SaveAndImportCommand { get; }

        /// <summary>
        /// Gets the Select All worksets command.
        /// </summary>
        public ICommand SelectAllCommand { get; }

        /// <summary>
        /// Gets the Select None worksets command.
        /// </summary>
        public ICommand SelectNoneCommand { get; }

        /// <summary>
        /// Gets the Cancel command.
        /// </summary>
        public ICommand CancelCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetWizardViewModel"/> class.
        /// </summary>
        public WorksetWizardViewModel(
            WorksetSettings settings,
            WorksetWizardSourceContext sourceContext,
            IFileDialogService fileDialogService,
            IWorksetWorkbookReader workbookReader,
            bool isDashboardMode = false,
            bool isWorkshared = true)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (sourceContext == null) throw new ArgumentNullException(nameof(sourceContext));
            _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
            _workbookReader = workbookReader ?? throw new ArgumentNullException(nameof(workbookReader));
            IsDashboardMode = isDashboardMode;
            IsWorkshared = isWorkshared;

            _firmwideCard = sourceContext.FirmwideStandard;
            _projectFolderCard = sourceContext.ProjectFolder;
            _customLocationCard = sourceContext.CustomLocation;

            SelectSourceCommand = new RelayCommand(OnSelectSource);
            SelectGroupCommand = new RelayCommand(OnSelectGroup);
            BrowseCommand = new RelayCommand(OnBrowse);
            SaveCommand = new RelayCommand(_ => OnSave(), _ => CanSave);
            SaveAndImportCommand = new RelayCommand(_ => OnSaveAndImport(), _ => CanSaveAndImport);
            SelectAllCommand = new RelayCommand(_ => SetAllSelected(true), _ => Worksets.Count > 0);
            SelectNoneCommand = new RelayCommand(_ => SetAllSelected(false), _ => Worksets.Count > 0);
            CancelCommand = new RelayCommand(_ => OnCancel());

            _selectedSourceKind = DetermineInitialSource(settings);
            _selectedGroup = settings.WorksetGroup;

            StartLoad(FullPath, _selectedGroup);
        }

        /// <summary>
        /// Awaits any in-flight workbook load operation (intended for deterministic async tests).
        /// </summary>
        public Task WaitForPendingLoadAsync() => _pendingLoadTask;

        private WorksetWorkbookSourceKind DetermineInitialSource(WorksetSettings settings)
        {
            if (string.IsNullOrWhiteSpace(settings.WorksetPath))
            {
                return WorksetWorkbookSourceKind.FirmwideStandard;
            }

            if (_projectFolderCard.IsAvailable
                && string.Equals(_projectFolderCard.WorksetPath, settings.WorksetPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_projectFolderCard.WorksetFile, settings.WorksetFile, StringComparison.OrdinalIgnoreCase))
            {
                return WorksetWorkbookSourceKind.ProjectFolder;
            }

            if (_customLocationCard.Status == WorksetSourceStatus.Unselected && !string.IsNullOrWhiteSpace(settings.WorksetFile))
            {
                string resolved = Path.Combine(settings.WorksetPath!, settings.WorksetFile!);
                _customLocationCard = WorksetSourceCardDescriptor.Ready(
                    WorksetWorkbookSourceKind.CustomLocation,
                    "Custom Location",
                    settings.WorksetFile!,
                    settings.WorksetPath,
                    resolved);
            }

            return WorksetWorkbookSourceKind.CustomLocation;
        }

        private WorksetSourceCardDescriptor GetActiveCard()
        {
            switch (SelectedSourceKind)
            {
                case WorksetWorkbookSourceKind.ProjectFolder:
                    return ProjectFolderCard;
                case WorksetWorkbookSourceKind.CustomLocation:
                    return CustomLocationCard;
                default:
                    return FirmwideCard;
            }
        }

        private void OnSelectSource(object? parameter)
        {
            if (!TryParseSourceKind(parameter, out WorksetWorkbookSourceKind kind))
            {
                return;
            }

            WorksetSourceCardDescriptor target = kind == WorksetWorkbookSourceKind.ProjectFolder
                ? ProjectFolderCard
                : kind == WorksetWorkbookSourceKind.CustomLocation
                    ? CustomLocationCard
                    : FirmwideCard;

            if (!target.IsAvailable)
            {
                return;
            }

            if (kind == WorksetWorkbookSourceKind.CustomLocation && string.IsNullOrWhiteSpace(target.ResolvedFullPath))
            {
                OnBrowse(null);
                return;
            }

            if (SelectedSourceKind != kind)
            {
                SelectedSourceKind = kind;
                StartLoad(FullPath, SelectedGroup);
            }
        }

        private static bool TryParseSourceKind(object? parameter, out WorksetWorkbookSourceKind kind)
        {
            if (parameter is WorksetWorkbookSourceKind typed)
            {
                kind = typed;
                return true;
            }

            if (parameter is string text && Enum.TryParse(text, ignoreCase: true, out kind))
            {
                return true;
            }

            kind = default;
            return false;
        }

        private void OnSelectGroup(object? parameter)
        {
            if (parameter is string group && !string.IsNullOrWhiteSpace(group))
            {
                SelectedGroup = group;
            }
        }

        private void OnBrowse(object? parameter)
        {
            string? filePath = _fileDialogService.OpenFileDialog(
                "Excel Files (*.xlsx)|*.xlsx",
                "Select Workset Configuration Excel File",
                string.Empty);

            if (string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            string? directory = Path.GetDirectoryName(filePath);
            string fileName = Path.GetFileName(filePath!);

            CustomLocationCard = WorksetSourceCardDescriptor.Ready(
                WorksetWorkbookSourceKind.CustomLocation,
                "Custom Location",
                fileName,
                directory,
                filePath!);

            SelectedSourceKind = WorksetWorkbookSourceKind.CustomLocation;
            OnPropertyChanged(nameof(WorksetFile));
            OnPropertyChanged(nameof(WorksetPath));
            OnPropertyChanged(nameof(FullPath));
            StartLoad(FullPath, SelectedGroup);
        }

        private void OnSave()
        {
            if (!CanSave)
            {
                return;
            }

            var settings = new WorksetSettings(WorksetFile, WorksetPath, SelectedGroup);
            CloseRequested?.Invoke(WorksetWizardResult.Saved(settings));
        }

        private void OnSaveAndImport()
        {
            if (!CanSaveAndImport)
            {
                return;
            }

            var settings = new WorksetSettings(WorksetFile, WorksetPath, SelectedGroup);
            List<WorksetModel> selected = Worksets.Where(w => w.IsSelected).Select(w => w.Model).ToList();
            CloseRequested?.Invoke(WorksetWizardResult.SavedAndImport(settings, selected));
        }

        private void OnCancel()
        {
            CancelPendingLoad();
            CloseRequested?.Invoke(WorksetWizardResult.Cancelled());
        }

        /// <summary>
        /// Cancels and disposes any in-flight workbook load operation.
        /// </summary>
        public void CancelPendingLoad()
        {
            if (_loadCts != null)
            {
                _loadCts.Cancel();
                _loadCts.Dispose();
                _loadCts = null;
            }
        }

        private void StartLoad(string filePath, string? preferredGroup)
        {
            CancelPendingLoad();
            int generation = Interlocked.Increment(ref _loadGeneration);

            if (string.IsNullOrWhiteSpace(filePath))
            {
                SetGroupsWithoutReload(Array.Empty<string>(), null);
                ClearWorksets();
                HasError = true;
                StatusMessage = "No workbook path selected.";
                IsLoading = false;
                _pendingLoadTask = Task.CompletedTask;
                return;
            }

            if (_sheetNamesCache.TryGetValue(filePath, out IReadOnlyList<string>? cachedSheets)
                && cachedSheets.Count > 0)
            {
                string resolvedGroup = !string.IsNullOrWhiteSpace(preferredGroup) && cachedSheets.Contains(preferredGroup!)
                    ? preferredGroup!
                    : cachedSheets[0];

                if (_worksetsCache.TryGetValue((filePath, resolvedGroup), out IReadOnlyList<WorksetModel>? cachedWorksets))
                {
                    SetGroupsWithoutReload(cachedSheets, resolvedGroup);
                    ApplyWorksets(cachedWorksets);
                    HasError = false;
                    StatusMessage = string.Empty;
                    IsLoading = false;
                    _pendingLoadTask = Task.CompletedTask;
                    return;
                }
            }

            _loadCts = new CancellationTokenSource();
            CancellationToken token = _loadCts.Token;
            _pendingLoadTask = LoadWorkbookAsync(filePath, preferredGroup, generation, token);
        }

        private async Task LoadWorkbookAsync(string filePath, string? preferredGroup, int generation, CancellationToken token)
        {
            IsLoading = true;
            HasError = false;
            StatusMessage = string.Empty;

            try
            {
                WorksetWorkbookReadResult result = await _workbookReader.ReadWorksheetAsync(filePath, preferredGroup, token);
                if (token.IsCancellationRequested || generation != _loadGeneration)
                {
                    return;
                }

                if (result.Status == WorksetWorkbookReadStatus.WorksheetNotFound && result.WorksheetNames.Count > 0)
                {
                    _sheetNamesCache[filePath] = result.WorksheetNames;
                    string fallbackGroup = result.WorksheetNames[0];
                    result = await _workbookReader.ReadWorksheetAsync(filePath, fallbackGroup, token);
                    if (token.IsCancellationRequested || generation != _loadGeneration)
                    {
                        return;
                    }

                    preferredGroup = fallbackGroup;
                }

                if (!result.IsSuccess)
                {
                    SetGroupsWithoutReload(result.WorksheetNames, null);
                    ClearWorksets();
                    HasError = true;
                    StatusMessage = result.ErrorMessage ?? "Failed to read workset workbook.";
                    return;
                }

                IReadOnlyList<string> sheets = result.WorksheetNames;
                _sheetNamesCache[filePath] = sheets;

                string activeGroup = !string.IsNullOrWhiteSpace(preferredGroup) && sheets.Contains(preferredGroup!)
                    ? preferredGroup!
                    : (sheets.Count > 0 ? sheets[0] : string.Empty);

                WorksetCatalogParseResult parsed = WorksetCatalogEngine.Parse(result.Cells);
                if (!string.IsNullOrEmpty(activeGroup))
                {
                    _worksetsCache[(filePath, activeGroup)] = parsed.Worksets;
                }

                SetGroupsWithoutReload(sheets, string.IsNullOrEmpty(activeGroup) ? null : activeGroup);
                ApplyWorksets(parsed.Worksets);
                HasError = false;
                StatusMessage = parsed.Warnings.Count > 0 ? parsed.Warnings[0] : string.Empty;
            }
            catch (OperationCanceledException)
            {
                // Cancelled by a newer selection or dialog close; discard silently.
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested && generation == _loadGeneration)
                {
                    SetGroupsWithoutReload(Array.Empty<string>(), null);
                    ClearWorksets();
                    HasError = true;
                    StatusMessage = ex.Message;
                }
            }
            finally
            {
                if (generation == _loadGeneration)
                {
                    IsLoading = false;
                }
            }
        }

        private void SetGroupsWithoutReload(IReadOnlyList<string> groups, string? selectedGroup)
        {
            _suppressGroupReload = true;
            try
            {
                AvailableGroups.Clear();
                foreach (string group in groups)
                {
                    AvailableGroups.Add(group);
                }

                SelectedGroup = selectedGroup;
            }
            finally
            {
                _suppressGroupReload = false;
            }
        }

        private void ClearWorksets()
        {
            foreach (WorksetWizardRow existing in Worksets)
            {
                existing.PropertyChanged -= OnRowPropertyChanged;
            }

            Worksets.Clear();
            NotifySelectionChanged();
        }

        private void ApplyWorksets(IReadOnlyList<WorksetModel> models)
        {
            foreach (WorksetWizardRow existing in Worksets)
            {
                existing.PropertyChanged -= OnRowPropertyChanged;
            }

            Worksets.Clear();
            foreach (WorksetModel model in models)
            {
                var row = new WorksetWizardRow(model, isSelected: true);
                row.PropertyChanged += OnRowPropertyChanged;
                Worksets.Add(row);
            }

            NotifySelectionChanged();
        }

        private void SetAllSelected(bool isSelected)
        {
            _isBulkUpdating = true;
            try
            {
                foreach (WorksetWizardRow row in Worksets)
                {
                    row.IsSelected = isSelected;
                }
            }
            finally
            {
                _isBulkUpdating = false;
            }

            NotifySelectionChanged();
        }

        private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!_isBulkUpdating && e.PropertyName == nameof(WorksetWizardRow.IsSelected))
            {
                NotifySelectionChanged();
            }
        }

        private void NotifySelectionChanged()
        {
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(AllSelected));
            OnPropertyChanged(nameof(SaveAndImportLabel));
            OnPropertyChanged(nameof(CanSaveAndImport));
            OnPropertyChanged(nameof(FooterHint));
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
