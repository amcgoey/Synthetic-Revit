using System;
using System.Collections.Generic;
using Synthetic.Platform.UI;

namespace SyntheticTests.Fixtures
{
    /// <summary>
    /// Headless test double for <see cref="IExecutionSummaryDialogService"/> recording shown ViewModels.
    /// </summary>
    public class FakeExecutionSummaryDialogService : IExecutionSummaryDialogService
    {
        public List<ExecutionSummaryViewModel> ShownDialogs { get; } = new List<ExecutionSummaryViewModel>();

        public void Show(ExecutionSummaryViewModel viewModel)
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            ShownDialogs.Add(viewModel);
        }
    }
}
