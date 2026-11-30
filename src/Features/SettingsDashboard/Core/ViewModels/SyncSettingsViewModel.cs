using System;
using System.Windows.Input;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.ViewModels
{
    /// <summary>
    /// ViewModel for managing Sync Configuration and Link settings.
    /// </summary>
    public class SyncSettingsViewModel : ViewModelBase, ISettingModuleViewModel
    {
        private readonly ISettingModuleStore _store;
        private readonly IFileDialogService _fileDialogService;
        private readonly IUserPromptService _userPromptService;
        private SyncSettings _settings = new SyncSettings();
        private bool _isOverridden;
        private bool _isDirty;

        /// <summary>
        /// Raised after <see cref="ImportCommand"/> successfully imports settings from a file,
        /// allowing the host dashboard to reload all tabs and clear dirty flags.
        /// </summary>
        public event Action? ImportCompleted;

        /// <inheritdoc/>
        public string ModuleName => "Sync & Link";

        /// <inheritdoc/>
        public bool IsDirty
        {
            get => _isDirty;
            set
            {
                if (SetProperty(ref _isDirty, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <inheritdoc/>
        public bool IsOverridden
        {
            get => _isOverridden;
            set
            {
                if (SetProperty(ref _isOverridden, value))
                {
                    IsDirty = true;
                    OnPropertyChanged(nameof(SummaryText));
                    OnPropertyChanged(nameof(IsValid));
                }
            }
        }

        /// <inheritdoc/>
        public bool IsValid
        {
            get
            {
                if (!IsOverridden) return true;
                return _settings != null && _settings.IsValid();
            }
        }

        /// <inheritdoc/>
        public string SummaryText
        {
            get
            {
                if (!IsOverridden)
                {
                    return "Sync Settings are disabled by default. Enable overrides to link this project to an external configuration file.";
                }

                if (string.IsNullOrEmpty(_settings.LinkedFilePath))
                {
                    return "Overridden for Project:\nLinked File: (Not configured yet)";
                }

                return $"Overridden for Project:\nLinked File: {_settings.LinkedFilePath}";
            }
        }

        /// <summary>
        /// Gets or sets the path to the linked settings configuration JSON file.
        /// </summary>
        public string LinkedFilePath
        {
            get => _settings.LinkedFilePath;
            set
            {
                if (_settings != null && _settings.LinkedFilePath != value)
                {
                    _settings.LinkedFilePath = value ?? string.Empty;
                    OnPropertyChanged(nameof(LinkedFilePath));
                    OnPropertyChanged(nameof(SummaryText));
                    OnPropertyChanged(nameof(IsValid));
                }
            }
        }

        /// <inheritdoc/>
        public ICommand? ConfigureCommand => null;

        /// <summary>
        /// Gets the link file command.
        /// </summary>
        public ICommand LinkFileCommand { get; }

        /// <summary>
        /// Gets the export settings command.
        /// </summary>
        public ICommand ExportCommand { get; }

        /// <summary>
        /// Gets the import settings command.
        /// </summary>
        public ICommand ImportCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="SyncSettingsViewModel"/> class.
        /// </summary>
        /// <param name="store">The settings module store.</param>
        /// <param name="fileDialogService">The file dialog service.</param>
        /// <param name="userPromptService">The user prompt service.</param>
        public SyncSettingsViewModel(
            ISettingModuleStore store,
            IFileDialogService fileDialogService,
            IUserPromptService userPromptService)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
            _userPromptService = userPromptService ?? throw new ArgumentNullException(nameof(userPromptService));

            LinkFileCommand = new RelayCommand(OnLinkFile, _ => IsOverridden);
            ExportCommand = new RelayCommand(OnExport);
            ImportCommand = new RelayCommand(OnImport);

            Reload();
        }

        private void OnLinkFile(object parameter)
        {
            var filePath = _fileDialogService.OpenFileDialog("JSON Files (*.json)|*.json|All Files (*.*)|*.*", "Select Linked Settings JSON File", "");
            if (!string.IsNullOrEmpty(filePath))
            {
                LinkedFilePath = filePath!;
                IsDirty = true;
            }
        }

        private void OnExport(object parameter)
        {
            var filePath = _fileDialogService.SaveFileDialog("JSON Files (*.json)|*.json|All Files (*.*)|*.*", "Export Settings to JSON File", "");
            if (!string.IsNullOrEmpty(filePath))
            {
                try
                {
                    _store.ExportAllToFile(filePath!);
                    _userPromptService.ShowMessage("Successfully exported active project settings.", "Export Succeeded");
                }
                catch (Exception ex)
                {
                    _userPromptService.ShowMessage($"Failed to export settings: {ex.Message}", "Export Failed");
                }
            }
        }

        private void OnImport(object parameter)
        {
            var filePath = _fileDialogService.OpenFileDialog("JSON Files (*.json)|*.json|All Files (*.*)|*.*", "Import Settings from JSON File", "");
            if (!string.IsNullOrEmpty(filePath))
            {
                try
                {
                    _store.ImportAllFromFile(filePath!);

                    Reload();
                    IsDirty = false;
                    ImportCompleted?.Invoke();

                    _userPromptService.ShowMessage("Successfully imported project settings. Dashboard UI has been updated.", "Import Succeeded");
                }
                catch (Exception ex)
                {
                    _userPromptService.ShowMessage($"Failed to import settings: {ex.Message}", "Import Failed");
                }
            }
        }

        /// <inheritdoc/>
        public void Save()
        {
            if (IsOverridden)
            {
                _store.Save(_settings);
            }
            else
            {
                _store.Delete(SyncSettings.Name);
            }
        }

        /// <inheritdoc/>
        public void Reload()
        {
            _settings = _store.Get<SyncSettings>() ?? new SyncSettings();
            _isOverridden = _store.IsOverridden(SyncSettings.Name);
            _isDirty = false;

            OnPropertyChanged(nameof(IsOverridden));
            OnPropertyChanged(nameof(LinkedFilePath));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsValid));
        }
    }
}
