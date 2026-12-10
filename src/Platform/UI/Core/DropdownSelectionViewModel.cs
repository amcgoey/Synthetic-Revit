using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// ViewModel for dropdown selection views.
    /// </summary>
    public class DropdownSelectionViewModel : ViewModelBase
    {
        private string _title = "Title";
        private string _instruction = "Instructions";
        private string _itemLabel = "Label";
        private IEnumerable<string> _items = new List<string>();
        private string? _selectedItem;
        private bool _isSorted;
        private Dictionary<string, string>? _displayToKeyMap;

        /// <summary>
        /// Initializes a new instance of the <see cref="DropdownSelectionViewModel"/> class.
        /// </summary>
        public DropdownSelectionViewModel()
        {
            OkCommand = new RelayCommand(OnOk, CanOk);
            CancelCommand = new RelayCommand(OnCancel);
        }

        /// <summary>
        /// Gets or sets the title of the view.
        /// </summary>
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        /// <summary>
        /// Gets or sets the instructions shown to the user.
        /// </summary>
        public string Instruction
        {
            get => _instruction;
            set => SetProperty(ref _instruction, value);
        }

        /// <summary>
        /// Gets or sets the label for the dropdown.
        /// </summary>
        public string ItemLabel
        {
            get => _itemLabel;
            set => SetProperty(ref _itemLabel, value);
        }

        /// <summary>
        /// Gets or sets the items in the dropdown list.
        /// </summary>
        public IEnumerable<string> Items
        {
            get => _items;
            set
            {
                _displayToKeyMap = null;
                SetItemsInternal(value);
            }
        }

        /// <summary>
        /// Populates the dropdown from keyed items, disambiguating duplicate display names using their unique keys.
        /// </summary>
        /// <param name="items">The display name and unique key pairs.</param>
        public void SetKeyedItems(IEnumerable<(string DisplayName, string Key)> items)
        {
            var source = (items ?? Enumerable.Empty<(string DisplayName, string Key)>()).ToList();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach ((string displayName, _) in source)
            {
                string safeName = displayName ?? string.Empty;
                counts[safeName] = counts.TryGetValue(safeName, out int c) ? c + 1 : 1;
            }

            var displayToKey = new Dictionary<string, string>(StringComparer.Ordinal);
            var displayNames = new List<string>(source.Count);
            foreach ((string displayName, string key) in source)
            {
                string safeName = displayName ?? string.Empty;
                string safeKey = key ?? string.Empty;
                string candidate = counts[safeName] > 1
                    ? $"{safeName} ({safeKey})"
                    : safeName;

                if (displayToKey.ContainsKey(candidate))
                {
                    int suffix = 2;
                    while (displayToKey.ContainsKey($"{candidate} #{suffix}"))
                    {
                        suffix++;
                    }

                    candidate = $"{candidate} #{suffix}";
                }

                displayToKey[candidate] = safeKey;
                displayNames.Add(candidate);
            }

            _displayToKeyMap = displayToKey;
            SetItemsInternal(displayNames);
        }

        private void SetItemsInternal(IEnumerable<string>? value)
        {
            var list = value ?? new List<string>();
            if (_isSorted)
            {
                list = list.OrderBy(x => x).ToList();
            }

            SetProperty(ref _items, list, nameof(Items));

            // Select first item by default if there are items
            if (list.Any())
            {
                SelectedItem = list.First();
            }
            else
            {
                SelectedItem = null;
            }
        }

        /// <summary>
        /// Gets or sets the selected item from the dropdown list.
        /// </summary>
        public string? SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (SetProperty(ref _selectedItem, value))
                {
                    OnPropertyChanged(nameof(SelectedKey));
                }
            }
        }

        /// <summary>
        /// Gets the unique key associated with <see cref="SelectedItem"/>, or <see cref="SelectedItem"/> for unkeyed lists.
        /// </summary>
        public string? SelectedKey
        {
            get
            {
                if (_selectedItem == null)
                {
                    return null;
                }

                if (_displayToKeyMap != null && _displayToKeyMap.TryGetValue(_selectedItem, out string? key))
                {
                    return key;
                }

                return _selectedItem;
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether items are sorted alphabetically.
        /// </summary>
        public bool IsSorted
        {
            get => _isSorted;
            set
            {
                if (SetProperty(ref _isSorted, value) && _items != null)
                {
                    SetItemsInternal(_items); // Trigger re-sorting without clearing _displayToKeyMap
                }
            }
        }

        /// <summary>
        /// Gets or sets the action to close the window, passing a boolean result.
        /// </summary>
        public Action<bool>? CloseAction { get; set; }

        /// <summary>
        /// Gets the OK command.
        /// </summary>
        public ICommand OkCommand { get; }

        /// <summary>
        /// Gets the Cancel command.
        /// </summary>
        public ICommand CancelCommand { get; }

        private bool CanOk(object parameter)
        {
            return !string.IsNullOrEmpty(SelectedItem);
        }

        private void OnOk(object parameter)
        {
            CloseAction?.Invoke(true);
        }

        private void OnCancel(object parameter)
        {
            CloseAction?.Invoke(false);
        }
    }
}
