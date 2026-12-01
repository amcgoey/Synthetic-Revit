using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;

namespace Synthetic.Features.StandardsManagement.Services
{
    /// <summary>
    /// Port abstracting modal child dialogs for <c>StandardsManagement</c> ViewModels.
    /// </summary>
    public interface IStandardsDialogService
    {
        /// <summary>
        /// Shows the Revit document and standards filter picker dialog.
        /// </summary>
        bool? ShowDocumentPicker(SelectRevitDocumentViewModel viewModel);

        /// <summary>
        /// Shows the nested data editor modal dialog.
        /// </summary>
        bool? ShowNestedDataEditor(NestedDataEditorViewModel viewModel);

        /// <summary>
        /// Shows the single-item merge target selection modal dialog.
        /// </summary>
        bool? ShowMergeTargetDialog(SingleItemSelectionViewModel<QueueItemModel> viewModel);

        /// <summary>
        /// Shows the import summary modal dialog.
        /// </summary>
        void ShowImportSummary(ImportSummaryViewModel viewModel);
    }
}
