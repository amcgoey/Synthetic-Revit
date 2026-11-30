using System;
using System.IO;
using System.Windows.Input;
using Synthetic.Features.MaterialManagement.Settings;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.MaterialManagement.ViewModels
{
    /// <summary>
    /// Headless ViewModel for managing Material Library configuration settings.
    /// </summary>
    public class MaterialLibraryViewModel : ViewModelBase, ISettingModuleViewModel
    {
        private readonly ISettingModuleStore _store;
        private readonly IFolderDialogService? _folderDialogService;
        private MaterialLibrarySettings _settings = new MaterialLibrarySettings().Defaults();
        private bool _isOverridden;
        private bool _isDirty;

        /// <summary>
        /// Initializes a new instance of the <see cref="MaterialLibraryViewModel"/> class.
        /// </summary>
        /// <param name="store">The document-scoped settings store.</param>
        /// <param name="folderDialogService">Optional folder browser dialog service.</param>
        public MaterialLibraryViewModel(
            ISettingModuleStore store,
            IFolderDialogService? folderDialogService = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _folderDialogService = folderDialogService;

            ConfigureCommand = new RelayCommand(_ => OnConfigure(), _ => IsOverridden);

            Reload();
        }

        /// <inheritdoc/>
        public string ModuleName => "Material Library";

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
                if (!IsOverridden)
                {
                    return true;
                }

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
                    MaterialLibrarySettings defaultSettings = _store.GetFirmwideDefault<MaterialLibrarySettings>();
                    return $"Using Firmwide Defaults:\nLibrary Directory: {defaultSettings.LibraryFolderPath}";
                }

                return $"Overridden for Project:\nLibrary Directory: {_settings.LibraryFolderPath}";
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
                _store.Delete(MaterialLibrarySettings.Name);
            }
        }

        /// <inheritdoc/>
        public void Reload()
        {
            _settings = _store.Get<MaterialLibrarySettings>() ?? new MaterialLibrarySettings().Defaults();
            _isOverridden = _store.IsOverridden(MaterialLibrarySettings.Name);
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

            string initialPath = _settings.LibraryFolderPath;
            if (string.IsNullOrEmpty(initialPath) || !Directory.Exists(initialPath))
            {
                initialPath = "C:\\Materials\\";
            }

            string? selectedPath = _folderDialogService.SelectFolder("Select Material Library Folder", initialPath);
            if (!string.IsNullOrEmpty(selectedPath))
            {
                _settings.LibraryFolderPath = selectedPath!;
                IsDirty = true;

                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(IsValid));
            }
        }
    }
}
