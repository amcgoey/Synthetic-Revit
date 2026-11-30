using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.ViewModels
{
    /// <summary>
    /// Main ViewModel for the Unified Settings Dashboard.
    /// </summary>
    public class SettingsDashboardViewModel : ViewModelBase
    {
        private readonly Func<bool> _isDocumentValid;
        private readonly IUserPromptService? _userPromptService;
        private ISettingModuleViewModel? _selectedModule;
        private bool _isCancelled;

        /// <summary>
        /// Raised when the dashboard requests closing its host window with a dialog result (<c>true</c> for Save, <c>false</c> for Cancel).
        /// </summary>
        public event Action<bool>? RequestClose;

        /// <summary>
        /// Gets the list of settings modules.
        /// </summary>
        public ObservableCollection<ISettingModuleViewModel> SettingModules { get; }

        /// <summary>
        /// Gets or sets the selected settings module.
        /// </summary>
        public ISettingModuleViewModel? SelectedModule
        {
            get => _selectedModule;
            set => SetProperty(ref _selectedModule, value);
        }

        /// <summary>
        /// Gets the save command.
        /// </summary>
        public ICommand SaveCommand { get; }

        /// <summary>
        /// Gets the cancel command.
        /// </summary>
        public ICommand CancelCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="SettingsDashboardViewModel"/> class.
        /// </summary>
        /// <param name="settingModules">Materialized tab ViewModels for the dashboard.</param>
        /// <param name="isDocumentValid">Predicate indicating whether the backing document is still valid.</param>
        /// <param name="userPromptService">Optional user prompt service for surfacing save errors.</param>
        public SettingsDashboardViewModel(
            IEnumerable<ISettingModuleViewModel> settingModules,
            Func<bool>? isDocumentValid = null,
            IUserPromptService? userPromptService = null)
        {
            if (settingModules == null) throw new ArgumentNullException(nameof(settingModules));

            _isDocumentValid = isDocumentValid ?? (() => true);
            _userPromptService = userPromptService;

            SettingModules = new ObservableCollection<ISettingModuleViewModel>(settingModules);

            foreach (var module in SettingModules)
            {
                module.PropertyChanged += Module_PropertyChanged;
                if (module is SyncSettingsViewModel syncVm)
                {
                    syncVm.ImportCompleted += OnSyncImportCompleted;
                }
            }

            SelectedModule = SettingModules.FirstOrDefault();

            SaveCommand = new RelayCommand(OnSave, _ => CanSave());
            CancelCommand = new RelayCommand(OnCancel);
        }

        private void Module_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ISettingModuleViewModel.IsDirty) || e.PropertyName == nameof(ISettingModuleViewModel.IsValid))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void OnSyncImportCompleted()
        {
            foreach (var module in SettingModules)
            {
                module.Reload();
                module.IsDirty = false;
            }

            CommandManager.InvalidateRequerySuggested();
        }

        private bool CanSave()
        {
            if (!_isDocumentValid())
            {
                return false;
            }

            bool anyDirty = SettingModules.Any(m => m.IsDirty);
            bool allDirtyValid = SettingModules.Where(m => m.IsDirty).All(m => m.IsValid);

            return anyDirty && allDirtyValid;
        }

        private void OnSave(object parameter)
        {
            try
            {
                foreach (var module in SettingModules)
                {
                    if (module.IsDirty)
                    {
                        module.Save();
                        module.IsDirty = false;
                    }
                }

                CommandManager.InvalidateRequerySuggested();
                RequestClose?.Invoke(true);
            }
            catch (Exception ex)
            {
                _userPromptService?.ShowMessage($"Failed to save configurations: {ex.Message}", "Settings Error");
            }
        }

        private void OnCancel(object parameter)
        {
            if (_isCancelled)
            {
                return;
            }

            _isCancelled = true;
            RequestClose?.Invoke(false);
        }
    }
}
