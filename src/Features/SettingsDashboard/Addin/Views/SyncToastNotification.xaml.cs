using System;
using System.Windows;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.Views
{
    /// <summary>
    /// Interaction logic for SyncToastNotification.xaml.
    /// </summary>
    public partial class SyncToastNotification : Window
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SyncToastNotification"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">The parent Revit main window handle.</param>
        public SyncToastNotification(IntPtr mainWindowHandle)
        {
            InitializeComponent();
            RevitWindowHelper.SetOwner(this, mainWindowHandle);
            DataContextChanged += OnDataContextChanged;
            Closed += OnClosed;
        }

        /// <inheritdoc/>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            try
            {
                // Position the toast in the bottom-right corner of the working area
                var workArea = SystemParameters.WorkArea;
                this.Left = workArea.Right - this.Width - 10;
                this.Top = workArea.Bottom - this.Height - 10;
            }
            catch (Exception)
            {
                // Safe positioning fallback
                this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is SyncToastViewModel oldVm)
            {
                oldVm.RequestClose -= OnRequestClose;
            }

            if (e.NewValue is SyncToastViewModel newVm)
            {
                newVm.RequestClose += OnRequestClose;
            }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            if (DataContext is SyncToastViewModel vm)
            {
                vm.RequestClose -= OnRequestClose;
                vm.Dispose();
            }

            DataContext = null;
        }

        private void OnRequestClose()
        {
            Close();
        }
    }
}
