namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Service interface for displaying the shared export completion dialog.
    /// </summary>
    public interface IExportCompletionDialogService
    {
        /// <summary>
        /// Displays the export completion dialog for the specified ViewModel.
        /// </summary>
        /// <param name="viewModel">The export completion presentation ViewModel.</param>
        void Show(ExportCompletionViewModel viewModel);
    }
}
