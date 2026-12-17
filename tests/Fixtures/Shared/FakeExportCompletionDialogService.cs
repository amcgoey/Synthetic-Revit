using System;
using System.Collections.Generic;
using Synthetic.Platform.UI;

namespace SyntheticTests.Fixtures
{
    /// <summary>
    /// Headless test double for <see cref="IExportCompletionDialogService"/> recording shown ViewModels.
    /// </summary>
    public class FakeExportCompletionDialogService : IExportCompletionDialogService
    {
        public List<ExportCompletionViewModel> ShownDialogs { get; } = new List<ExportCompletionViewModel>();

        public void Show(ExportCompletionViewModel viewModel)
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            ShownDialogs.Add(viewModel);
        }
    }
}
