using System;
using System.IO;
using System.Windows.Input;
using Synthetic.Features.MaterialManagement.Settings;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.MaterialManagement.ViewModels
{
    /// <summary>
    /// Headless ViewModel for managing Project-specific Material paths.
    /// </summary>
    public class ProjectMaterialsViewModel : ViewModelBase, ISettingModuleViewModel
    {
        private readonly ISettingModuleStore _store;
        private readonly Func<ProjectMaterialSettings, string?> _resolvePath;
        private readonly Func<bool> _isDocumentValid;
        private readonly Func<bool> _isModelInCloud;
        private readonly IFolderDialogService? _folderDialogService;

        private ProjectMaterialSettings _settings = new ProjectMaterialSettings().Defaults();
        private bool _isOverridden;
        private bool _isDirty;

        /// <summary>
        /// Initializes a new instance of the <see cref="ProjectMaterialsViewModel"/> class.
        /// </summary>
        /// <param name="store">The document-scoped settings store.</param>
        /// <param name="resolvePath">Delegate resolving the absolute project materials folder path.</param>
        /// <param name="isDocumentValid">Optional delegate returning whether the host document is valid/open.</param>
        /// <param name="isModelInCloud">Optional delegate returning whether the host document is a cloud model.</param>
        /// <param name="folderDialogService">Optional folder browser dialog service.</param>
        public ProjectMaterialsViewModel(
            ISettingModuleStore store,
            Func<ProjectMaterialSettings, string?> resolvePath,
            Func<bool>? isDocumentValid = null,
            Func<bool>? isModelInCloud = null,
            IFolderDialogService? folderDialogService = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _resolvePath = resolvePath ?? throw new ArgumentNullException(nameof(resolvePath));
            _isDocumentValid = isDocumentValid ?? (() => true);
            _isModelInCloud = isModelInCloud ?? (() => false);
            _folderDialogService = folderDialogService;

            ConfigureCommand = new RelayCommand(_ => OnConfigure(), _ => IsOverridden);

            Reload();
        }

        /// <inheritdoc/>
        public string ModuleName => "Project Materials";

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
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <inheritdoc/>
        public bool IsValid
        {
            get
            {
                if (!_isDocumentValid())
                {
                    return false;
                }

                if (!IsOverridden)
                {
                    if (_isModelInCloud())
                    {
                        return false;
                    }

                    return true;
                }

                if (_settings == null)
                {
                    return false;
                }

                string? resolved = _resolvePath(_settings);
                return !string.IsNullOrEmpty(resolved) && Directory.Exists(resolved);
            }
        }

        /// <inheritdoc/>
        public string SummaryText
        {
            get
            {
                if (!_isDocumentValid())
                {
                    return "Unresolved (Document is closed)";
                }

                if (!IsOverridden && _isModelInCloud())
                {
                    return "⚠️ Cloud model detected.\nYou must override and set an absolute project-specific path for materials.";
                }

                string? resolved = _resolvePath(_settings);
                string resolvedText = string.IsNullOrEmpty(resolved) ? "Unresolved (Document is unsaved)" : resolved!;

                if (!IsOverridden)
                {
                    ProjectMaterialSettings defaultSettings = _store.GetFirmwideDefault<ProjectMaterialSettings>();
                    return $"Using Firmwide Defaults:\nDefault Relative Path: {defaultSettings.DefaultRelativePath}\nResolved Path: {resolvedText}";
                }

                return $"Overridden for Project:\nDefault Relative Path: {_settings.DefaultRelativePath}\nOverride Folder Path: {string.Join("", _settings.OverrideFolderPath)}\nResolved Path: {resolvedText}";
            }
        }

        /// <inheritdoc/>
        public ICommand ConfigureCommand { get; }

        /// <inheritdoc/>
        public void Save()
        {
            if (IsOverridden)
            {
                _store.Save(_settings);
            }
            else
            {
                _store.Delete(ProjectMaterialSettings.Name);
            }
        }

        /// <inheritdoc/>
        public void Reload()
        {
            _settings = _store.Get<ProjectMaterialSettings>() ?? new ProjectMaterialSettings().Defaults();
            _isOverridden = _store.IsOverridden(ProjectMaterialSettings.Name);
            _isDirty = false;

            OnPropertyChanged(nameof(IsOverridden));
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsValid));
            CommandManager.InvalidateRequerySuggested();
        }

        private void OnConfigure()
        {
            if (!IsOverridden || _folderDialogService == null)
            {
                return;
            }

            string? initialPath = _settings.OverrideFolderPath;
            if (string.IsNullOrEmpty(initialPath) || !Directory.Exists(initialPath))
            {
                initialPath = _resolvePath(_settings);
            }

            string? selectedPath = _folderDialogService.SelectFolder("Select Project Materials Folder", initialPath);
            if (!string.IsNullOrEmpty(selectedPath))
            {
                _settings.OverrideFolderPath = selectedPath!;
                IsDirty = true;

                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(IsValid));
            }
        }
    }
}
