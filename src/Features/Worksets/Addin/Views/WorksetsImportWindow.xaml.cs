using System;
using System.Windows;
using Synthetic.Features.Worksets.ViewModels;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.Views
{
    /// <summary>
    /// Interaction logic for WorksetsImportWindow.xaml.
    /// </summary>
    public partial class WorksetsImportWindow : Window
    {
        private WorksetsImportViewModel? _boundViewModel;

        /// <summary>
        /// Gets the typed close result produced when the user confirms or cancels the dialog.
        /// </summary>
        public WorksetsImportCloseResult? Result { get; private set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetsImportWindow"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">The parent Revit main window handle.</param>
        public WorksetsImportWindow(IntPtr mainWindowHandle)
        {
            InitializeComponent();
            RevitWindowHelper.SetOwner(this, mainWindowHandle);

            DataContextChanged += OnDataContextChanged;
            Closed += OnWindowClosed;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DetachViewModel(_boundViewModel);
            _boundViewModel = e.NewValue as WorksetsImportViewModel;
            if (_boundViewModel != null)
            {
                _boundViewModel.CloseRequested += OnCloseRequested;
            }
        }

        private void OnCloseRequested(WorksetsImportCloseResult closeResult)
        {
            Result = closeResult;
            try
            {
                DialogResult = closeResult.Action != WorksetsImportDialogAction.Cancel;
            }
            catch (InvalidOperationException)
            {
                // Window is closing or was shown modelessly.
            }

            Close();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            DetachViewModel(_boundViewModel);
            _boundViewModel = null;
            DataContextChanged -= OnDataContextChanged;
            Closed -= OnWindowClosed;
        }

        private void DetachViewModel(WorksetsImportViewModel? vm)
        {
            if (vm != null)
            {
                vm.CloseRequested -= OnCloseRequested;
            }
        }
    }
}
