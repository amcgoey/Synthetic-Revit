using System;
using System.Windows;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.Views
{
    /// <summary>
    /// Interaction logic for SyncResolutionWindow.xaml.
    /// </summary>
    public partial class SyncResolutionWindow : Window
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SyncResolutionWindow"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">The parent Revit main window handle.</param>
        public SyncResolutionWindow(IntPtr mainWindowHandle)
        {
            InitializeComponent();
            RevitWindowHelper.SetOwner(this, mainWindowHandle);
            DataContextChanged += OnDataContextChanged;
            Closed += OnClosed;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is SyncResolutionViewModel oldVm)
            {
                oldVm.RequestClose -= OnRequestClose;
            }

            if (e.NewValue is SyncResolutionViewModel newVm)
            {
                newVm.RequestClose += OnRequestClose;
            }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            if (DataContext is SyncResolutionViewModel vm)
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
