using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Synthetic.Platform.UI;

namespace Synthetic.Features.ViewManagement.Settings
{
    /// <summary>
    /// ViewModel for the View Autonumbering Configuration Wizard.
    /// </summary>
    public class ViewAutoNumWizardViewModel : ViewModelBase
    {
        private readonly Func<IReadOnlyList<string>> _getAnnotationFamilies;
        private readonly Func<string, IReadOnlyList<string>> _getAnnotationTypesForFamily;
        private string _selectedFamily = string.Empty;
        private string _selectedType = string.Empty;
        private string _xGridName;
        private string _yGridName;

        /// <summary>
        /// Occurs when the wizard requests its host window to close with a dialog result.
        /// </summary>
        public event Action<bool>? RequestClose;

        /// <summary>
        /// Gets the collection of available annotation families.
        /// </summary>
        public ObservableCollection<string> AvailableFamilies { get; } = new ObservableCollection<string>();

        /// <summary>
        /// Gets the collection of available types for the selected family.
        /// </summary>
        public ObservableCollection<string> AvailableTypes { get; } = new ObservableCollection<string>();

        /// <summary>
        /// Gets or sets the selected annotation family name.
        /// </summary>
        public string SelectedFamily
        {
            get => _selectedFamily;
            set
            {
                string normalized = value ?? string.Empty;
                if (SetProperty(ref _selectedFamily, normalized))
                {
                    LoadAvailableTypes();
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets or sets the selected family type name.
        /// </summary>
        public string SelectedType
        {
            get => _selectedType;
            set
            {
                if (SetProperty(ref _selectedType, value ?? string.Empty))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets or sets the X Grid parameter name.
        /// </summary>
        public string XGridName
        {
            get => _xGridName;
            set
            {
                if (SetProperty(ref _xGridName, value ?? string.Empty))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets or sets the Y Grid parameter name.
        /// </summary>
        public string YGridName
        {
            get => _yGridName;
            set
            {
                if (SetProperty(ref _yGridName, value ?? string.Empty))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Gets the OK command.
        /// </summary>
        public ICommand OkCommand { get; }

        /// <summary>
        /// Gets the Cancel command.
        /// </summary>
        public ICommand CancelCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ViewAutoNumWizardViewModel"/> class.
        /// </summary>
        /// <param name="settings">The ViewAutoNum settings to edit.</param>
        /// <param name="getAnnotationFamilies">Lookup delegate returning available annotation family names.</param>
        /// <param name="getAnnotationTypesForFamily">Lookup delegate returning available type names for a family.</param>
        public ViewAutoNumWizardViewModel(
            ViewAutoNumSettings settings,
            Func<IReadOnlyList<string>> getAnnotationFamilies,
            Func<string, IReadOnlyList<string>> getAnnotationTypesForFamily)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _getAnnotationFamilies = getAnnotationFamilies ?? throw new ArgumentNullException(nameof(getAnnotationFamilies));
            _getAnnotationTypesForFamily = getAnnotationTypesForFamily ?? throw new ArgumentNullException(nameof(getAnnotationTypesForFamily));

            _xGridName = settings.ViewAutoNumXGridName ?? string.Empty;
            _yGridName = settings.ViewAutoNumYGridName ?? string.Empty;

            OkCommand = new RelayCommand(_ => RequestClose?.Invoke(true), _ => CanOk());
            CancelCommand = new RelayCommand(_ => RequestClose?.Invoke(false));

            LoadAvailableFamilies(settings.ViewAutoNumFamily, settings.ViewAutoNumFamilyType);
        }

        private void LoadAvailableFamilies(string? targetFamily, string? targetType)
        {
            IReadOnlyList<string> rawFamilies = _getAnnotationFamilies() ?? Array.Empty<string>();
            var families = rawFamilies
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();

            AvailableFamilies.Clear();
            foreach (string family in families)
            {
                AvailableFamilies.Add(family);
            }

            if (targetFamily != null && AvailableFamilies.Contains(targetFamily))
            {
                SelectedFamily = targetFamily;

                if (targetType != null && AvailableTypes.Contains(targetType))
                {
                    SelectedType = targetType;
                }
            }
            else if (AvailableFamilies.Count > 0)
            {
                SelectedFamily = AvailableFamilies[0];
            }
        }

        private void LoadAvailableTypes()
        {
            AvailableTypes.Clear();
            if (string.IsNullOrEmpty(SelectedFamily))
            {
                SelectedType = string.Empty;
                return;
            }

            IReadOnlyList<string> rawTypes = _getAnnotationTypesForFamily(SelectedFamily) ?? Array.Empty<string>();
            var types = rawTypes
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();

            foreach (string type in types)
            {
                AvailableTypes.Add(type);
            }

            if (AvailableTypes.Count > 0)
            {
                if (!AvailableTypes.Contains(SelectedType))
                {
                    SelectedType = AvailableTypes[0];
                }
            }
            else
            {
                SelectedType = string.Empty;
            }
        }

        private bool CanOk()
        {
            return !string.IsNullOrEmpty(SelectedFamily) &&
                   !string.IsNullOrEmpty(SelectedType) &&
                   !string.IsNullOrEmpty(XGridName) &&
                   !string.IsNullOrEmpty(YGridName);
        }
    }
}
