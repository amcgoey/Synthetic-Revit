using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using Synthetic.Features.Worksets.Models;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.ViewModels
{
    /// <summary>
    /// Action requested when <see cref="WorksetsImportViewModel"/> closes.
    /// </summary>
    public enum WorksetsImportDialogAction
    {
        Cancel,
        Import,
        Configure
    }

    /// <summary>
    /// Typed close payload raised by <see cref="WorksetsImportViewModel.CloseRequested"/>.
    /// </summary>
    public sealed class WorksetsImportCloseResult
    {
        /// <summary>
        /// Gets the dialog action requested by the user.
        /// </summary>
        public WorksetsImportDialogAction Action { get; }

        /// <summary>
        /// Gets the selected workset models to import.
        /// </summary>
        public IReadOnlyList<WorksetModel> SelectedWorksets { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetsImportCloseResult"/> class.
        /// </summary>
        public WorksetsImportCloseResult(WorksetsImportDialogAction action, IReadOnlyList<WorksetModel> selectedWorksets)
        {
            Action = action;
            SelectedWorksets = selectedWorksets ?? Array.Empty<WorksetModel>();
        }
    }

    /// <summary>
    /// Selectable row view model for a workset in <see cref="WorksetsImportViewModel"/>.
    /// </summary>
    public sealed class WorksetImportSelectionItem : ViewModelBase
    {
        private bool _isSelected;

        /// <summary>
        /// Gets the underlying workset model.
        /// </summary>
        public WorksetModel Model { get; }

        /// <summary>
        /// Gets the workset name.
        /// </summary>
        public string Name => Model.Name;

        /// <summary>
        /// Gets the default visibility state.
        /// </summary>
        public bool Visibility => Model.Visibility;

        /// <summary>
        /// Gets the display string for default visibility.
        /// </summary>
        public string VisibilityDisplay => Model.Visibility ? "Visible" : "Hidden";

        /// <summary>
        /// Gets the display string for alias.
        /// </summary>
        public string AliasDisplay => string.IsNullOrWhiteSpace(Model.Alias) ? "—" : Model.Alias!;

        /// <summary>
        /// Gets the workset description.
        /// </summary>
        public string Description => Model.Description ?? string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether this workset is selected for import.
        /// </summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetImportSelectionItem"/> class.
        /// </summary>
        public WorksetImportSelectionItem(WorksetModel model, bool isSelected = true)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            _isSelected = isSelected;
        }
    }

    /// <summary>
    /// Pure Core ViewModel for selecting worksets from the active Workset Group for import.
    /// </summary>
    public sealed class WorksetsImportViewModel : ViewModelBase
    {
        private bool _isBulkUpdating;

        /// <summary>
        /// Raised when the user requests to close the dialog with a typed action and selection.
        /// </summary>
        public event Action<WorksetsImportCloseResult>? CloseRequested;

        /// <summary>
        /// Gets the active Workset Group name.
        /// </summary>
        public string WorksetGroupName { get; }

        /// <summary>
        /// Gets the workbook file name for display.
        /// </summary>
        public string WorkbookFileName { get; }

        /// <summary>
        /// Gets the selectable workset rows.
        /// </summary>
        public ObservableCollection<WorksetImportSelectionItem> Worksets { get; }

        /// <summary>
        /// Gets or sets the tri-state header checkbox value (<c>true</c> = all, <c>false</c> = none, <c>null</c> = partial).
        /// </summary>
        public bool? AllSelected
        {
            get
            {
                if (Worksets.Count == 0)
                {
                    return false;
                }

                int selected = SelectedCount;
                if (selected == 0)
                {
                    return false;
                }

                return selected == Worksets.Count ? (bool?)true : null;
            }
            set => SetAllSelected(value == true);
        }

        /// <summary>
        /// Gets the count of selected worksets.
        /// </summary>
        public int SelectedCount => Worksets.Count(w => w.IsSelected);

        /// <summary>
        /// Gets the total count of worksets.
        /// </summary>
        public int TotalCount => Worksets.Count;

        /// <summary>
        /// Gets a human-readable selection summary.
        /// </summary>
        public string SelectionSummary => $"{SelectedCount} of {TotalCount} worksets selected for import";

        /// <summary>
        /// Gets a value indicating whether at least one workset is selected for import.
        /// </summary>
        public bool CanImport => SelectedCount > 0;

        /// <summary>
        /// Gets the command that selects all worksets.
        /// </summary>
        public ICommand SelectAllCommand { get; }

        /// <summary>
        /// Gets the command that deselects all worksets.
        /// </summary>
        public ICommand SelectNoneCommand { get; }

        /// <summary>
        /// Gets the command that confirms import of selected worksets.
        /// </summary>
        public ICommand ImportCommand { get; }

        /// <summary>
        /// Gets the command that cancels the import dialog.
        /// </summary>
        public ICommand CancelCommand { get; }

        /// <summary>
        /// Gets the command that transitions to the workset configuration wizard.
        /// </summary>
        public ICommand ConfigureCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetsImportViewModel"/> class.
        /// </summary>
        public WorksetsImportViewModel(
            IEnumerable<WorksetModel>? worksets,
            string? worksetGroupName,
            string? workbookFileName = null)
        {
            WorksetGroupName = string.IsNullOrWhiteSpace(worksetGroupName) ? "Worksets" : worksetGroupName!.Trim();
            WorkbookFileName = workbookFileName?.Trim() ?? string.Empty;

            Worksets = new ObservableCollection<WorksetImportSelectionItem>();
            if (worksets != null)
            {
                foreach (WorksetModel? model in worksets)
                {
                    if (model == null)
                    {
                        continue;
                    }

                    var item = new WorksetImportSelectionItem(model, isSelected: true);
                    item.PropertyChanged += OnItemPropertyChanged;
                    Worksets.Add(item);
                }
            }

            SelectAllCommand = new RelayCommand(_ => SetAllSelected(true), _ => Worksets.Count > 0);
            SelectNoneCommand = new RelayCommand(_ => SetAllSelected(false), _ => Worksets.Count > 0);
            ImportCommand = new RelayCommand(
                _ => CloseRequested?.Invoke(new WorksetsImportCloseResult(WorksetsImportDialogAction.Import, GetSelectedWorksets())),
                _ => CanImport);
            CancelCommand = new RelayCommand(
                _ => CloseRequested?.Invoke(new WorksetsImportCloseResult(WorksetsImportDialogAction.Cancel, Array.Empty<WorksetModel>())));
            ConfigureCommand = new RelayCommand(
                _ => CloseRequested?.Invoke(new WorksetsImportCloseResult(WorksetsImportDialogAction.Configure, Array.Empty<WorksetModel>())));
        }

        /// <summary>
        /// Returns the currently selected <see cref="WorksetModel"/> entries in table order.
        /// </summary>
        public IReadOnlyList<WorksetModel> GetSelectedWorksets()
        {
            return Worksets.Where(w => w.IsSelected).Select(w => w.Model).ToList();
        }

        private void SetAllSelected(bool isSelected)
        {
            _isBulkUpdating = true;
            try
            {
                foreach (WorksetImportSelectionItem item in Worksets)
                {
                    item.IsSelected = isSelected;
                }
            }
            finally
            {
                _isBulkUpdating = false;
            }

            NotifySelectionChanged();
        }

        private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!_isBulkUpdating && e.PropertyName == nameof(WorksetImportSelectionItem.IsSelected))
            {
                NotifySelectionChanged();
            }
        }

        private void NotifySelectionChanged()
        {
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(AllSelected));
            OnPropertyChanged(nameof(SelectionSummary));
            OnPropertyChanged(nameof(CanImport));
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
