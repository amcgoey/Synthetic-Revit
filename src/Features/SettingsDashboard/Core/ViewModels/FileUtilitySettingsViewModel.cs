using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Input;
using Synthetic.Features.SettingsDashboard.Services;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.ViewModels
{
    /// <summary>
    /// ViewModel for managing File Utility and Network Path configuration settings in the Dashboard.
    /// </summary>
    public class FileUtilitySettingsViewModel : ViewModelBase, ISettingModuleViewModel
    {
        private readonly ISettingModuleStore _store;
        private readonly IFolderDialogService _folderDialogService;
        private readonly IUserPromptService _userPromptService;
        private readonly ISettingsDashboardDialogService _dialogService;
        private readonly IPathValidationService? _pathValidationService;
        private FileUtilitySettings _settings = new FileUtilitySettings().Defaults();
        private bool _isOverridden;
        private bool _isDirty;

        /// <inheritdoc/>
        public string ModuleName => "Firm Network Paths";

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
                FileUtilitySettings displaySettings;
                string prefix;

                if (!IsOverridden)
                {
                    prefix = "Using Firmwide Defaults:\n\n";
                    displaySettings = _store.GetFirmwideDefault<FileUtilitySettings>();
                }
                else
                {
                    prefix = "Overridden for Project:\n\n";
                    displaySettings = _settings;
                }

                if (displaySettings == null)
                {
                    return prefix + "(No settings configured)";
                }

                var sb = new StringBuilder(prefix);
                sb.AppendLine("Archive Directories:");
                if (displaySettings.ArchiveDirectories != null && displaySettings.ArchiveDirectories.Count > 0)
                {
                    foreach (var dir in displaySettings.ArchiveDirectories)
                    {
                        sb.AppendLine($"  - {dir}");
                    }
                }
                else
                {
                    sb.AppendLine("  (None)");
                }

                sb.AppendLine("\nAlternate Paths:");
                if (displaySettings.AlternatePaths != null && displaySettings.AlternatePaths.Count > 0)
                {
                    foreach (var kvp in displaySettings.AlternatePaths)
                    {
                        string mapped = kvp.Value != null && kvp.Value.Count > 0 ? kvp.Value[0] : string.Empty;
                        sb.AppendLine($"  - {kvp.Key} -> {mapped}");
                    }
                }
                else
                {
                    sb.AppendLine("  (None)");
                }

                return sb.ToString();
            }
        }

        /// <inheritdoc/>
        public ICommand ConfigureCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="FileUtilitySettingsViewModel"/> class.
        /// </summary>
        /// <param name="store">The settings module store.</param>
        /// <param name="folderDialogService">The folder browser dialog service.</param>
        /// <param name="userPromptService">The user prompt service.</param>
        /// <param name="dialogService">The Settings Dashboard child window dialog service.</param>
        /// <param name="pathValidationService">Optional path accessibility validator.</param>
        public FileUtilitySettingsViewModel(
            ISettingModuleStore store,
            IFolderDialogService folderDialogService,
            IUserPromptService userPromptService,
            ISettingsDashboardDialogService dialogService,
            IPathValidationService? pathValidationService = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _folderDialogService = folderDialogService ?? throw new ArgumentNullException(nameof(folderDialogService));
            _userPromptService = userPromptService ?? throw new ArgumentNullException(nameof(userPromptService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _pathValidationService = pathValidationService;

            ConfigureCommand = new RelayCommand(OnConfigure, _ => IsOverridden);

            Reload();
        }

        private void OnConfigure(object parameter)
        {
            var draftSettings = new FileUtilitySettings
            {
                ArchiveDirectories = _settings.ArchiveDirectories != null ? _settings.ArchiveDirectories.ToList() : new List<string>(),
                AlternatePaths = _settings.AlternatePaths != null
                    ? _settings.AlternatePaths.ToDictionary(kvp => kvp.Key, kvp => kvp.Value != null ? kvp.Value.ToList() : new List<string>())
                    : new Dictionary<string, List<string>>()
            };

            var wizardVM = new NetworkPathsWizardViewModel(
                draftSettings,
                _folderDialogService,
                _userPromptService,
                _pathValidationService);

            if (_dialogService.ShowNetworkPathsWizard(wizardVM) == true)
            {
                _settings.ArchiveDirectories = wizardVM.ArchiveDirectories.ToList();
                _settings.AlternatePaths = wizardVM.AlternateMappings.ToDictionary(
                    m => m.OriginalServerPath,
                    m => new List<string> { m.LocalMappedPath }
                );

                IsDirty = true;
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(IsValid));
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
                _store.Delete(FileUtilitySettings.Name);
            }
        }

        /// <inheritdoc/>
        public void Reload()
        {
            _settings = _store.Get<FileUtilitySettings>() ?? new FileUtilitySettings().Defaults();
            _isOverridden = _store.IsOverridden(FileUtilitySettings.Name);
            _isDirty = false;

            OnPropertyChanged(nameof(IsOverridden));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsValid));
        }
    }
}
