using System;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Features.SettingsDashboard.Views;

namespace Synthetic.Features.SettingsDashboard.Services
{
    /// <summary>
    /// WPF implementation of <see cref="ISettingsDashboardDialogService"/> for Settings Dashboard custom child windows.
    /// </summary>
    public sealed class SettingsDashboardDialogService : ISettingsDashboardDialogService
    {
        private readonly IntPtr _mainWindowHandle;

        /// <summary>
        /// Initializes a new instance of the <see cref="SettingsDashboardDialogService"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">The parent Revit main window handle.</param>
        public SettingsDashboardDialogService(IntPtr mainWindowHandle)
        {
            _mainWindowHandle = mainWindowHandle;
        }

        /// <inheritdoc />
        public bool? ShowNetworkPathsWizard(NetworkPathsWizardViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            var wizardWindow = new NetworkPathsWizardWindow(_mainWindowHandle)
            {
                DataContext = viewModel
            };

            try
            {
                return wizardWindow.ShowDialog();
            }
            finally
            {
                wizardWindow.DataContext = null;
            }
        }

        /// <inheritdoc />
        public bool? ShowSyncResolution(SyncResolutionViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            var resolutionWindow = new SyncResolutionWindow(_mainWindowHandle)
            {
                DataContext = viewModel
            };

            try
            {
                return resolutionWindow.ShowDialog();
            }
            finally
            {
                resolutionWindow.DataContext = null;
            }
        }
    }
}
