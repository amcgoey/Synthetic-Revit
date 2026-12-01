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

        public bool? ShowDocumentPicker(SelectRevitDocumentViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));
            ShownDocumentPickers.Add(viewModel);
            ConfigureDocumentPicker?.Invoke(viewModel);
            return DocumentPickerResult;
        }
    }
}
