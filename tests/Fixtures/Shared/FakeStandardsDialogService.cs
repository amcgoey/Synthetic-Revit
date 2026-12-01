using System;
using System.Collections.Generic;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Features.StandardsManagement.ViewModels;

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
    }
}
