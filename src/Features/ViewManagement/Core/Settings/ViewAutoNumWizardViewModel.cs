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
        private readonly Func<string, string, IReadOnlyList<string>> _getGridParametersForSymbol;
        private string _selectedFamily = string.Empty;
        private string _selectedType = string.Empty;
        private string _xGridName = string.Empty;
        private string _yGridName = string.Empty;
        private bool _isReconcilingSelection;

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
        /// Gets the collection of available grid spacing parameters for the selected symbol.
        /// </summary>
        public ObservableCollection<string> AvailableGridParameters { get; } = new ObservableCollection<string>();

        /// <summary>
        /// Gets or sets the selected annotation family name.
        /// </summary>
        public string SelectedFamily
        {
            get => _selectedFamily;
            set
            {
                string normalized = value ?? string.Empty;
                if (SetProperty(ref _selectedFamily, normalized) && !_isReconcilingSelection)
                {
                    ReconcileSelection(reloadFamilies: false, reloadTypes: true, SelectedType, XGridName, YGridName);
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
                string normalized = value ?? string.Empty;
                if (SetProperty(ref _selectedType, normalized) && !_isReconcilingSelection)
                {
                    ReconcileSelection(reloadFamilies: false, reloadTypes: false, normalized, XGridName, YGridName);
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
                if (SetProperty(ref _xGridName, value ?? string.Empty) && !_isReconcilingSelection)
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
                if (SetProperty(ref _yGridName, value ?? string.Empty) && !_isReconcilingSelection)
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
        /// <param name="getGridParametersForSymbol">Lookup delegate returning available double parameter names for a family and type.</param>
        public ViewAutoNumWizardViewModel(
            ViewAutoNumSettings settings,
            Func<IReadOnlyList<string>> getAnnotationFamilies,
            Func<string, IReadOnlyList<string>> getAnnotationTypesForFamily,
            Func<string, string, IReadOnlyList<string>> getGridParametersForSymbol)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _getAnnotationFamilies = getAnnotationFamilies ?? throw new ArgumentNullException(nameof(getAnnotationFamilies));
            _getAnnotationTypesForFamily = getAnnotationTypesForFamily ?? throw new ArgumentNullException(nameof(getAnnotationTypesForFamily));
            _getGridParametersForSymbol = getGridParametersForSymbol ?? throw new ArgumentNullException(nameof(getGridParametersForSymbol));

            OkCommand = new RelayCommand(_ => RequestClose?.Invoke(true), _ => CanOk());
            CancelCommand = new RelayCommand(_ => RequestClose?.Invoke(false));

            ReconcileSelection(
                reloadFamilies: true,
                reloadTypes: true,
                targetType: settings.ViewAutoNumFamilyType,
                targetX: settings.ViewAutoNumXGridName,
                targetY: settings.ViewAutoNumYGridName,
                targetFamily: settings.ViewAutoNumFamily);
        }

        private void ReconcileSelection(
            bool reloadFamilies,
            bool reloadTypes,
            string? targetType,
            string? targetX,
            string? targetY,
            string? targetFamily = null)
        {
            _isReconcilingSelection = true;
            try
            {
                if (reloadFamilies)
                {
                    ReloadSortedCollection(AvailableFamilies, _getAnnotationFamilies());
                    SelectedFamily = FindMatch(AvailableFamilies, targetFamily)
                        ?? (AvailableFamilies.Count > 0 ? AvailableFamilies[0] : string.Empty);
                }

                if (reloadTypes)
                {
                    IReadOnlyList<string>? rawTypes = string.IsNullOrWhiteSpace(SelectedFamily)
                        ? Array.Empty<string>()
                        : _getAnnotationTypesForFamily(SelectedFamily);
                    ReloadSortedCollection(AvailableTypes, rawTypes);
                    SelectedType = FindMatch(AvailableTypes, targetType)
                        ?? (AvailableTypes.Count > 0 ? AvailableTypes[0] : string.Empty);
                }

                IReadOnlyList<string>? rawParameters =
                    string.IsNullOrWhiteSpace(SelectedFamily) || string.IsNullOrWhiteSpace(SelectedType)
                        ? Array.Empty<string>()
                        : _getGridParametersForSymbol(SelectedFamily, SelectedType);
                ReloadSortedCollection(AvailableGridParameters, rawParameters);

                XGridName = FindMatch(AvailableGridParameters, targetX) ?? string.Empty;
                YGridName = FindMatch(AvailableGridParameters, targetY) ?? string.Empty;
            }
            finally
            {
                _isReconcilingSelection = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private static void ReloadSortedCollection(ObservableCollection<string> target, IReadOnlyList<string>? rawItems)
        {
            target.Clear();
            if (rawItems == null || rawItems.Count == 0)
            {
                return;
            }

            List<string> sorted = rawItems
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();

            foreach (string item in sorted)
            {
                target.Add(item);
            }
        }

        private static string? FindMatch(IReadOnlyList<string> items, string? target)
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                return null;
            }

            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i], target, StringComparison.Ordinal))
                {
                    return items[i];
                }
            }

            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i], target, StringComparison.OrdinalIgnoreCase))
                {
                    return items[i];
                }
            }

            return null;
        }

        private bool CanOk()
        {
            return !string.IsNullOrWhiteSpace(SelectedFamily) &&
                   !string.IsNullOrWhiteSpace(SelectedType) &&
                   !string.IsNullOrWhiteSpace(XGridName) &&
                   !string.IsNullOrWhiteSpace(YGridName);
        }
    }
}
