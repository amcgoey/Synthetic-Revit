using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;

namespace SyntheticTests.Fixtures
{
    public sealed class FakeStandardsDialogService : IStandardsDialogService
    {
        public bool? DocumentPickerResult { get; set; } = true;
        public Action<SelectRevitDocumentViewModel>? ConfigureDocumentPicker { get; set; }
        public List<SelectRevitDocumentViewModel> ShownDocumentPickers { get; } = new List<SelectRevitDocumentViewModel>();

        public bool? NestedDataEditorResult { get; set; } = true;
        public Action<NestedDataEditorViewModel>? ConfigureNestedDataEditor { get; set; }
        public List<NestedDataEditorViewModel> ShownNestedDataEditors { get; } = new List<NestedDataEditorViewModel>();

        public bool? MergeTargetDialogResult { get; set; } = true;
        public Action<SingleItemSelectionViewModel<QueueItemModel>>? ConfigureMergeTargetDialog { get; set; }
        public List<SingleItemSelectionViewModel<QueueItemModel>> ShownMergeTargetDialogs { get; } = new List<SingleItemSelectionViewModel<QueueItemModel>>();

        public List<ImportSummaryViewModel> ShownImportSummaries { get; } = new List<ImportSummaryViewModel>();
        public Action<ImportSummaryViewModel>? ConfigureImportSummary { get; set; }

        public bool? ShowDocumentPicker(SelectRevitDocumentViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));
            ShownDocumentPickers.Add(viewModel);
            ConfigureDocumentPicker?.Invoke(viewModel);
            return DocumentPickerResult;
        }

        public bool? ShowNestedDataEditor(NestedDataEditorViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));
            ShownNestedDataEditors.Add(viewModel);
            ConfigureNestedDataEditor?.Invoke(viewModel);
            return NestedDataEditorResult;
        }

        public bool? ShowMergeTargetDialog(SingleItemSelectionViewModel<QueueItemModel> viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));
            ShownMergeTargetDialogs.Add(viewModel);
            if (ConfigureMergeTargetDialog != null)
            {
                ConfigureMergeTargetDialog(viewModel);
            }
            else if (viewModel.SelectedItem == null)
            {
                viewModel.SelectedItem = viewModel.Items?.FirstOrDefault();
            }
            return MergeTargetDialogResult;
        }

        public void ShowImportSummary(ImportSummaryViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));
            ShownImportSummaries.Add(viewModel);
            ConfigureImportSummary?.Invoke(viewModel);
        }
    }
}
