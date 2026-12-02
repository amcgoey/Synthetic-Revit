using System;
using System.Windows;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.Settings
{
    /// <summary>
    /// Interaction logic for WorksetWizardWindow.xaml.
    /// </summary>
    public partial class WorksetWizardWindow : Window
    {
        private WorksetWizardViewModel? _boundViewModel;

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetWizardWindow"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">The parent Revit main window handle.</param>
        public WorksetWizardWindow(IntPtr mainWindowHandle)
        {
            InitializeComponent();
            RevitWindowHelper.SetOwner(this, mainWindowHandle);

            DataContextChanged += OnDataContextChanged;
            Closed += OnWindowClosed;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DetachViewModel(_boundViewModel);
            _boundViewModel = e.NewValue as WorksetWizardViewModel;
            if (_boundViewModel != null)
            {
                _boundViewModel.CloseRequested += OnCloseRequested;
            }
        }

        private void OnCloseRequested(WorksetWizardResult result)
        {
            try
            {
                DialogResult = result.Confirmed;
            }
            catch (InvalidOperationException)
            {
                // Window is closing or was shown modelessly.
            }

            Close();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _boundViewModel?.CancelPendingLoad();
            DetachViewModel(_boundViewModel);
            _boundViewModel = null;
            DataContextChanged -= OnDataContextChanged;
            Closed -= OnWindowClosed;
        }

        private void DetachViewModel(WorksetWizardViewModel? vm)
        {
            if (vm != null)
            {
                vm.CloseRequested -= OnCloseRequested;
            }
        }
    }
}
