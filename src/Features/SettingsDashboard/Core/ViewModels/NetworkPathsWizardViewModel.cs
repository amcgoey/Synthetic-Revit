using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using Synthetic.Features.SettingsDashboard.Services;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.ViewModels
{
    /// <summary>
    /// ViewModel for the Network Paths and File Utility Configuration Wizard.
    /// </summary>
    public class NetworkPathsWizardViewModel : ViewModelBase
    {
        private readonly IFolderDialogService _folderDialogService;
        private readonly IUserPromptService _userPromptService;
        private readonly IPathValidationService _pathValidationService;
        private string? _selectedArchiveDirectory;
        private PathMappingViewModel? _selectedMapping;
        private bool _isValidating;
        private bool _isCancelled;
        private CancellationTokenSource? _validationCts;

        /// <summary>
        /// Raised when the wizard requests closing its host window with a dialog result.
        /// </summary>
        public event Action<bool>? RequestClose;

        /// <summary>
        /// Gets the collection of archive directories.
        /// </summary>
        public ObservableCollection<string> ArchiveDirectories { get; }

        /// <summary>
        /// Gets the collection of alternate paths mapping views.
        /// </summary>
        public ObservableCollection<PathMappingViewModel> AlternateMappings { get; }

        /// <summary>
        /// Gets or sets the selected archive directory path.
        /// </summary>
        public string? SelectedArchiveDirectory
        {
            get => _selectedArchiveDirectory;
            set => SetProperty(ref _selectedArchiveDirectory, value);
        }

        /// <summary>
        /// Gets or sets the selected path mapping item.
        /// </summary>
        public PathMappingViewModel? SelectedMapping
        {
            get => _selectedMapping;
            set => SetProperty(ref _selectedMapping, value);
        }

        /// <summary>
        /// Gets or sets a value indicating whether paths are currently being validated in the background.
        /// </summary>
        public bool IsValidating
        {
            get => _isValidating;
            set
            {
                if (SetProperty(ref _isValidating, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets the command to add a new archive directory.
        /// </summary>
        public ICommand AddArchiveCommand { get; }

        /// <summary>
        /// Gets the command to remove the selected archive directory.
        /// </summary>
        public ICommand RemoveArchiveCommand { get; }

        /// <summary>
        /// Gets the command to browse and select an archive directory.
        /// </summary>
        public ICommand BrowseArchiveCommand { get; }

        /// <summary>
        /// Gets the command to add a new alternate path mapping row.
        /// </summary>
        public ICommand AddMappingCommand { get; }

        /// <summary>
        /// Gets the command to remove the selected alternate path mapping row.
        /// </summary>
        public ICommand RemoveMappingCommand { get; }

        /// <summary>
        /// Gets the command to browse and select a local mapped path.
        /// </summary>
        public ICommand BrowseMappingCommand { get; }

        /// <summary>
        /// Gets the command to validate paths and close the wizard on success.
        /// </summary>
        public ICommand OkCommand { get; }

        /// <summary>
        /// Gets the command to cancel editing and close the wizard.
        /// </summary>
        public ICommand CancelCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="NetworkPathsWizardViewModel"/> class.
        /// </summary>
        /// <param name="settings">The initial settings copy to edit.</param>
        /// <param name="folderDialogService">The folder browser dialog service.</param>
        /// <param name="userPromptService">The user prompt service.</param>
        /// <param name="pathValidationService">Optional path accessibility validator.</param>
        public NetworkPathsWizardViewModel(
            FileUtilitySettings settings,
            IFolderDialogService folderDialogService,
            IUserPromptService userPromptService,
            IPathValidationService? pathValidationService = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _folderDialogService = folderDialogService ?? throw new ArgumentNullException(nameof(folderDialogService));
            _userPromptService = userPromptService ?? throw new ArgumentNullException(nameof(userPromptService));
            _pathValidationService = pathValidationService ?? new DirectoryPathValidationService();

            ArchiveDirectories = new ObservableCollection<string>(settings.ArchiveDirectories ?? new List<string>());
            AlternateMappings = new ObservableCollection<PathMappingViewModel>();

            if (settings.AlternatePaths != null)
            {
                foreach (var kvp in settings.AlternatePaths)
                {
                    string mapped = kvp.Value != null && kvp.Value.Count > 0 ? kvp.Value[0] : string.Empty;
                    AlternateMappings.Add(new PathMappingViewModel(kvp.Key, mapped));
                }
            }

            AddArchiveCommand = new RelayCommand(OnAddArchive);
            RemoveArchiveCommand = new RelayCommand(OnRemoveArchive, _ => !string.IsNullOrEmpty(SelectedArchiveDirectory));
            BrowseArchiveCommand = new RelayCommand(OnBrowseArchive, _ => !string.IsNullOrEmpty(SelectedArchiveDirectory));

            AddMappingCommand = new RelayCommand(OnAddMapping);
            RemoveMappingCommand = new RelayCommand(OnRemoveMapping, _ => SelectedMapping != null);
            BrowseMappingCommand = new RelayCommand(OnBrowseMapping, _ => SelectedMapping != null);

            OkCommand = new RelayCommand(OnOk, _ => !IsValidating);
            CancelCommand = new RelayCommand(OnCancel);
        }

        private void OnAddArchive(object parameter)
        {
            string? selected = _folderDialogService.SelectFolder("Select Archive Directory");
            if (!string.IsNullOrEmpty(selected))
            {
                ArchiveDirectories.Add(selected!);
                SelectedArchiveDirectory = selected;
            }
        }

        private void OnRemoveArchive(object parameter)
        {
            if (!string.IsNullOrEmpty(SelectedArchiveDirectory))
            {
                ArchiveDirectories.Remove(SelectedArchiveDirectory!);
                SelectedArchiveDirectory = ArchiveDirectories.FirstOrDefault();
            }
        }

        private void OnBrowseArchive(object parameter)
        {
            if (string.IsNullOrEmpty(SelectedArchiveDirectory)) return;

            string? selected = _folderDialogService.SelectFolder("Browse Archive Directory", SelectedArchiveDirectory);
            if (!string.IsNullOrEmpty(selected))
            {
                int index = ArchiveDirectories.IndexOf(SelectedArchiveDirectory!);
                if (index >= 0)
                {
                    ArchiveDirectories[index] = selected!;
                    SelectedArchiveDirectory = selected;
                }
            }
        }

        private void OnAddMapping(object parameter)
        {
            var newMapping = new PathMappingViewModel();
            AlternateMappings.Add(newMapping);
            SelectedMapping = newMapping;
        }

        private void OnRemoveMapping(object parameter)
        {
            if (SelectedMapping != null)
            {
                AlternateMappings.Remove(SelectedMapping);
                SelectedMapping = AlternateMappings.FirstOrDefault();
            }
        }

        private void OnBrowseMapping(object parameter)
        {
            if (SelectedMapping == null) return;

            string initialPath = SelectedMapping.LocalMappedPath;
            string? selected = _folderDialogService.SelectFolder("Select Local Mapped Path", initialPath);
            if (!string.IsNullOrEmpty(selected))
            {
                SelectedMapping.LocalMappedPath = selected!;
            }
        }

        private async void OnOk(object parameter)
        {
            if (IsValidating || _isCancelled)
            {
                return;
            }

            var pathsToCheck = new List<string>();
            foreach (string dir in ArchiveDirectories)
            {
                if (!string.IsNullOrEmpty(dir))
                {
                    pathsToCheck.Add(dir);
                }
            }

            foreach (PathMappingViewModel mapping in AlternateMappings)
            {
                if (!string.IsNullOrEmpty(mapping.LocalMappedPath))
                {
                    pathsToCheck.Add(mapping.LocalMappedPath);
                }
            }

            _validationCts?.Cancel();
            _validationCts?.Dispose();
            var cts = new CancellationTokenSource();
            _validationCts = cts;

            IsValidating = true;
            bool allAccessible;
            try
            {
                allAccessible = await _pathValidationService.AreAllPathsAccessibleAsync(pathsToCheck, cts.Token);
            }
            catch (OperationCanceledException)
            {
                IsValidating = false;
                return;
            }
            finally
            {
                IsValidating = false;
            }

            if (_isCancelled || cts.IsCancellationRequested)
            {
                return;
            }

            if (!allAccessible)
            {
                bool saveAnyway = _userPromptService.ConfirmAction(
                    "One or more network paths cannot be found.\n\nThey may be offline or typed incorrectly.\n\nDo you want to save them anyway?",
                    "Network Path Validation");

                if (!saveAnyway)
                {
                    return;
                }
            }

            RequestClose?.Invoke(true);
        }

        private void OnCancel(object parameter)
        {
            if (_isCancelled)
            {
                return;
            }

            _isCancelled = true;
            _validationCts?.Cancel();
            IsValidating = false;
            RequestClose?.Invoke(false);
        }
    }
}
