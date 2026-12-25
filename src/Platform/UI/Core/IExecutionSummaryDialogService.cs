namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Service interface for displaying the shared execution summary dialog.
    /// </summary>
    public interface IExecutionSummaryDialogService
    {
        /// <summary>
        /// Displays the execution summary dialog for the specified ViewModel.
        /// </summary>
        /// <param name="viewModel">The execution summary presentation ViewModel.</param>
        void Show(ExecutionSummaryViewModel viewModel);
    }
}
