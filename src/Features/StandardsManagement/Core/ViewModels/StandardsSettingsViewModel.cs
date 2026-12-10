using System;
using System.Windows.Input;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// Settings Dashboard ViewModel for managing Standards configuration settings
    /// over <see cref="ISettingModuleStore"/> and <see cref="IFileDialogService"/>.
    /// </summary>
    public class StandardsSettingsViewModel : ViewModelBase, ISettingModuleViewModel
    {
        private readonly ISettingModuleStore _store;
        private readonly IFileDialogService? _fileDialogService;
        private StandardsSettings _settings = new StandardsSettings();
        private StandardsSettings _firmwideDefaults = new StandardsSettings();
        private bool _isOverridden;
        private bool _isDirty;
        private string _standardsFilePath = string.Empty;

        /// <summary>
        /// Initializes a new instance of the <see cref="StandardsSettingsViewModel"/> class.
        /// </summary>
        /// <param name="store">The settings module store.</param>
        /// <param name="fileDialogService">Optional file dialog service for browsing standards JSON files.</param>
        public StandardsSettingsViewModel(
            ISettingModuleStore store,
            IFileDialogService? fileDialogService = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _fileDialogService = fileDialogService;

            BrowseCommand = new RelayCommand(_ => OnBrowse(), _ => IsOverridden);

            Reload();
        }

        /// <inheritdoc />
        public string ModuleName => "Standards";

        /// <summary>
        /// Gets the unique settings module key (<c>"Standards"</c>).
        /// </summary>
        public string ModuleKey => StandardsSettings.Name;

        /// <inheritdoc />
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

        /// <inheritdoc />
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
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <inheritdoc />
        public bool IsValid
        {
            get
            {
                if (!IsOverridden)
                {
                    return true;
                }

                return _settings != null && _settings.IsValid();
            }
        }

        /// <summary>
        /// Gets or sets the path to the standards JSON file.
        /// </summary>
        public string StandardsFilePath
        {
            get => _standardsFilePath;
            set
            {
                string normalized = value ?? string.Empty;
                if (SetProperty(ref _standardsFilePath, normalized))
                {
                    _settings.StandardsFilePath = normalized;
                    IsDirty = true;
                    OnPropertyChanged(nameof(SummaryText));
                    OnPropertyChanged(nameof(IsValid));
                }
            }
        }

        /// <inheritdoc />
        public string SummaryText
        {
            get
            {
                string prefix;
                string filePath;

                if (!IsOverridden)
                {
                    prefix = "Using Firmwide Defaults:\n\n";
                    filePath = _firmwideDefaults?.StandardsFilePath ?? string.Empty;
                }
                else
                {
                    prefix = "Overridden for Project:\n\n";
                    filePath = StandardsFilePath;
                }

                if (string.IsNullOrEmpty(filePath))
                {
                    return prefix + "(No standards file path configured)";
                }

                return prefix + $"Standards File Path:\n{filePath}";
            }
        }

        /// <inheritdoc />
        public ICommand? ConfigureCommand => null;

        /// <summary>
        /// Gets the command that allows browsing for a standards JSON file.
        /// </summary>
        public ICommand BrowseCommand { get; }

        /// <inheritdoc />
        public void Save()
        {
            if (IsOverridden)
            {
                _store.Save(CloneSettings(_settings));
            }
            else
            {
                _store.Delete(StandardsSettings.Name);
            }
        }

        /// <inheritdoc />
        public void Reload()
        {
            _settings = CloneSettings(_store.Get<StandardsSettings>());
            _firmwideDefaults = CloneSettings(_store.GetFirmwideDefault<StandardsSettings>());
            _standardsFilePath = _settings.StandardsFilePath ?? string.Empty;
            _isOverridden = _store.IsOverridden(StandardsSettings.Name);
            _isDirty = false;

            OnPropertyChanged(nameof(IsOverridden));
            OnPropertyChanged(nameof(StandardsFilePath));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsValid));
            OnPropertyChanged(nameof(IsDirty));
            CommandManager.InvalidateRequerySuggested();
        }

        private void OnBrowse()
        {
            if (!IsOverridden || _fileDialogService == null)
            {
                return;
            }

            string? filePath = _fileDialogService.OpenFileDialog("JSON files (*.json)|*.json", "Select Standards File", string.Empty);
            if (!string.IsNullOrEmpty(filePath))
            {
                StandardsFilePath = filePath!;
            }
        }

        private static StandardsSettings CloneSettings(StandardsSettings? source)
        {
            return new StandardsSettings
            {
                StandardsFilePath = source?.StandardsFilePath ?? string.Empty
            };
        }
    }
}
