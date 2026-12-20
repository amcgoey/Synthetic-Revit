using System;
using System.Windows.Input;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.ViewModels
{
    /// <summary>
    /// Settings Dashboard ViewModel for managing Workset configuration settings
    /// over <see cref="ISettingModuleStore"/> and a DAG-safe wizard launcher delegate.
    /// </summary>
    public class WorksetSettingsViewModel : ViewModelBase, ISettingModuleViewModel
    {
        private readonly ISettingModuleStore _store;
        private readonly Func<WorksetSettings, WorksetSettings?>? _launchWizard;
        private WorksetSettings _settings = new WorksetSettings().Defaults();
        private WorksetSettings _firmwideDefaults = new WorksetSettings().Defaults();
        private bool _isOverridden;
        private bool _isDirty;

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetSettingsViewModel"/> class.
        /// </summary>
        /// <param name="store">The settings module store.</param>
        /// <param name="launchWizard">Optional wizard launcher delegate accepting draft settings and returning updated settings on OK, or <c>null</c> on cancel.</param>
        public WorksetSettingsViewModel(
            ISettingModuleStore store,
            Func<WorksetSettings, WorksetSettings?>? launchWizard = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _launchWizard = launchWizard;

            ConfigureCommand = new RelayCommand(_ => OnConfigure(), _ => IsOverridden);

            Reload();
        }

        /// <inheritdoc />
        public string ModuleName => "Worksets";

        /// <summary>
        /// Gets the unique settings module key (<c>"Worksets"</c>).
        /// </summary>
        public string ModuleKey => WorksetSettings.Name;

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

                return _settings != null && _settings.IsValid(_firmwideDefaults);
            }
        }

        /// <inheritdoc />
        public string SummaryText
        {
            get
            {
                if (!IsOverridden)
                {
                    return $"Using Firmwide Defaults:\nFile: {_firmwideDefaults.WorksetFile}\nGroup: {_firmwideDefaults.WorksetGroup}";
                }

                return $"Overridden for Project:\nFile: {_settings.WorksetFile}\nGroup: {_settings.WorksetGroup}\nPath: {_settings.PathOrDefault(_firmwideDefaults)}\nFull Path: {_settings.FullPath(_firmwideDefaults)}";
            }
        }

        /// <inheritdoc />
        public ICommand ConfigureCommand { get; }

        /// <inheritdoc />
        public void Save()
        {
            if (IsOverridden)
            {
                _store.Save(CloneSettings(_settings));
            }
            else
            {
                _store.Delete(WorksetSettings.Name);
            }
        }

        /// <inheritdoc />
        public void Reload()
        {
            _settings = CloneSettings(_store.Get<WorksetSettings>());
            _firmwideDefaults = CloneSettings(_store.GetFirmwideDefault<WorksetSettings>());
            _isOverridden = _store.IsOverridden(WorksetSettings.Name);
            _isDirty = false;

            OnPropertyChanged(nameof(IsOverridden));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsValid));
            OnPropertyChanged(nameof(IsDirty));
            CommandManager.InvalidateRequerySuggested();
        }

        private void OnConfigure()
        {
            if (!IsOverridden || _launchWizard == null)
            {
                return;
            }

            WorksetSettings draft = CloneSettings(_settings);
            WorksetSettings? updated = _launchWizard(draft);
            if (updated != null)
            {
                _settings = CloneSettings(updated);
                IsDirty = true;
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(IsValid));
            }
        }

        private static WorksetSettings CloneSettings(WorksetSettings? source)
        {
            if (source == null)
            {
                return new WorksetSettings().Defaults();
            }

            return new WorksetSettings(source.WorksetFile, source.WorksetPath, source.WorksetGroup);
        }
    }
}
