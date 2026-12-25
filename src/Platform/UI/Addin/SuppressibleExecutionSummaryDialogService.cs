using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Decorator for <see cref="IExecutionSummaryDialogService"/> that suppresses modal execution
    /// summary dialogs when UI is suppressed (for example during automated or headless Revit test runs).
    /// </summary>
    public sealed class SuppressibleExecutionSummaryDialogService : IExecutionSummaryDialogService
    {
        private readonly Func<bool> _isSuppressed;
        private readonly IExecutionSummaryDialogService _inner;

        /// <summary>
        /// Initializes a new instance of the <see cref="SuppressibleExecutionSummaryDialogService"/> class.
        /// </summary>
        public SuppressibleExecutionSummaryDialogService(
            Func<bool> isSuppressed,
            IExecutionSummaryDialogService inner)
        {
            _isSuppressed = isSuppressed ?? throw new ArgumentNullException(nameof(isSuppressed));
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <inheritdoc />
        public void Show(ExecutionSummaryViewModel viewModel)
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            if (_isSuppressed())
            {
                return;
            }

            _inner.Show(viewModel);
        }
    }
}
