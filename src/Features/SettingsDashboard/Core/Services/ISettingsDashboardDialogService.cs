using Synthetic.Features.SettingsDashboard.ViewModels;

namespace Synthetic.Features.SettingsDashboard.Services
{
    /// <summary>
    /// Dialog service for Settings Dashboard custom child windows.
    /// </summary>
    public interface ISettingsDashboardDialogService
    {
        /// <summary>
        /// Displays the Network Paths configuration wizard for <paramref name="viewModel"/>.
        /// </summary>
        /// <param name="viewModel">The wizard ViewModel to bind.</param>
        /// <returns><c>true</c> if the user committed changes; <c>false</c> or <c>null</c> if cancelled.</returns>
        bool? ShowNetworkPathsWizard(NetworkPathsWizardViewModel viewModel);

        /// <summary>
        /// Displays the Sync Resolution modal dialog for <paramref name="viewModel"/>.
        /// </summary>
        /// <param name="viewModel">The sync resolution ViewModel to bind.</param>
        /// <returns><c>true</c> if a sync operation was dispatched; <c>false</c> or <c>null</c> if ignored.</returns>
        bool? ShowSyncResolution(SyncResolutionViewModel viewModel);
    }
}
