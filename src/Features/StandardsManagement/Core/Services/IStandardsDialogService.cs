using Synthetic.Features.StandardsManagement.ViewModels;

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
    }
}
