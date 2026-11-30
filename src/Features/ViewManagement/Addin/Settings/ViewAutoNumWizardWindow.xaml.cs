using System;
using System.Windows;
using Synthetic.Platform.UI;

namespace Synthetic.Features.ViewManagement.Settings
{
    /// <summary>
    /// Interaction logic for ViewAutoNumWizardWindow.xaml.
    /// </summary>
    public partial class ViewAutoNumWizardWindow : Window
    {
        private ViewAutoNumWizardViewModel? _boundViewModel;

        /// <summary>
        /// Initializes a new instance of the <see cref="ViewAutoNumWizardWindow"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">The parent Revit main window handle.</param>
        public ViewAutoNumWizardWindow(IntPtr mainWindowHandle)
        {
            InitializeComponent();
            RevitWindowHelper.SetOwner(this, mainWindowHandle);

            DataContextChanged += OnDataContextChanged;
            Closed += OnWindowClosed;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            DetachViewModel(_boundViewModel);
            _boundViewModel = e.NewValue as ViewAutoNumWizardViewModel;
            if (_boundViewModel != null)
            {
                _boundViewModel.RequestClose += OnRequestClose;
            }
        }

        private void OnRequestClose(bool dialogResult)
        {
            try
            {
                DialogResult = dialogResult;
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

        private void DetachViewModel(ViewAutoNumWizardViewModel? vm)
        {
            if (vm != null)
            {
                vm.RequestClose -= OnRequestClose;
            }
        }
    }
}
