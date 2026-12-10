using System;
using System.Windows;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.Views
{
    /// <summary>
    /// Interaction logic for NetworkPathsWizardWindow.xaml.
    /// </summary>
    public partial class NetworkPathsWizardWindow : Window
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="NetworkPathsWizardWindow"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">The parent Revit main window handle.</param>
        public NetworkPathsWizardWindow(IntPtr mainWindowHandle)
        {
            InitializeComponent();
            RevitWindowHelper.SetOwner(this, mainWindowHandle);
            DataContextChanged += OnDataContextChanged;
            Closed += OnClosed;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is NetworkPathsWizardViewModel oldVm)
            {
                oldVm.RequestClose -= OnRequestClose;
            }

            if (e.NewValue is NetworkPathsWizardViewModel newVm)
            {
                newVm.RequestClose += OnRequestClose;
            }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            if (DataContext is NetworkPathsWizardViewModel vm)
            {
                vm.RequestClose -= OnRequestClose;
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
                Close();
            }
        }
    }
}
