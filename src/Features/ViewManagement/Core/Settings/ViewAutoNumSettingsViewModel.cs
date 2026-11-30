using System;
using System.Windows.Input;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.ViewManagement.Settings
{
    /// <summary>
    /// ViewModel for managing View Auto-Numbering configuration settings.
    /// </summary>
    public class ViewAutoNumSettingsViewModel : ViewModelBase, ISettingModuleViewModel
    {
        private readonly ISettingModuleStore _store;
        private readonly Func<ViewAutoNumSettings, ViewAutoNumSettings?>? _launchWizard;
        private readonly Func<ViewAutoNumSettings, bool> _validateSettings;

        private ViewAutoNumSettings _settings = new ViewAutoNumSettings().Defaults();
        private bool _isOverridden;
        private bool _isDirty;

        /// <inheritdoc/>
        public string ModuleName => "View Auto-Numbering";

        /// <summary>
        /// Gets the unique settings module key (<c>"ViewAutoNumber"</c>).
        /// </summary>
        public string ModuleKey => ViewAutoNumSettings.Name;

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
                if (!IsOverridden) return true;
                return _settings != null && _validateSettings(_settings);
            }
        }

        /// <inheritdoc/>
        public string SummaryText
        {
            get
            {
                if (!IsOverridden)
                {
                    ViewAutoNumSettings defaultSettings = _store.GetFirmwideDefault<ViewAutoNumSettings>();
                    return $"Using Firmwide Defaults:\nFamily: {defaultSettings.ViewAutoNumFamily}\nType: {defaultSettings.ViewAutoNumFamilyType}\nGrid X Param: {defaultSettings.ViewAutoNumXGridName}\nGrid Y Param: {defaultSettings.ViewAutoNumYGridName}";
                }

                return $"Overridden for Project:\nFamily: {_settings.ViewAutoNumFamily}\nType: {_settings.ViewAutoNumFamilyType}\nGrid X Param: {_settings.ViewAutoNumXGridName}\nGrid Y Param: {_settings.ViewAutoNumYGridName}";
            }
        }

        /// <inheritdoc/>
        public ICommand ConfigureCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ViewAutoNumSettingsViewModel"/> class.
        /// </summary>
        /// <param name="store">Document-scoped settings store.</param>
        /// <param name="launchWizard">Optional wizard launcher accepting draft settings and returning confirmed settings, or <c>null</c> on cancel.</param>
        /// <param name="validateSettings">Optional settings validation predicate; defaults to <see cref="ViewAutoNumSettings.IsValid()"/>.</param>
        public ViewAutoNumSettingsViewModel(
            ISettingModuleStore store,
            Func<ViewAutoNumSettings, ViewAutoNumSettings?>? launchWizard = null,
            Func<ViewAutoNumSettings, bool>? validateSettings = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _launchWizard = launchWizard;
            _validateSettings = validateSettings ?? (s => s.IsValid());

            ConfigureCommand = new RelayCommand(_ => OnConfigure(), _ => IsOverridden);

            Reload();
        }

        private void OnConfigure()
        {
            if (_launchWizard == null)
            {
                return;
            }

            // Draft vs Commit pattern: Clone settings before opening wizard
            var draftSettings = new ViewAutoNumSettings(
                _settings.ViewAutoNumFamily,
                _settings.ViewAutoNumFamilyType,
                _settings.ViewAutoNumXGridName,
                _settings.ViewAutoNumYGridName);

            ViewAutoNumSettings? updatedSettings = _launchWizard(draftSettings);
            if (updatedSettings != null)
            {
                _settings.ViewAutoNumFamily = updatedSettings.ViewAutoNumFamily;
                _settings.ViewAutoNumFamilyType = updatedSettings.ViewAutoNumFamilyType;
                _settings.ViewAutoNumXGridName = updatedSettings.ViewAutoNumXGridName;
                _settings.ViewAutoNumYGridName = updatedSettings.ViewAutoNumYGridName;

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
                _store.Delete(ViewAutoNumSettings.Name);
            }
        }

        /// <inheritdoc/>
        public void Reload()
        {
            _settings = _store.Get<ViewAutoNumSettings>();
            _isOverridden = _store.IsOverridden(ViewAutoNumSettings.Name);
            _isDirty = false;

            OnPropertyChanged(nameof(IsOverridden));
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsValid));
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
