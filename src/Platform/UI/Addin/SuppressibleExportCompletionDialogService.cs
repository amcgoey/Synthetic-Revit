using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Decorator for <see cref="IExportCompletionDialogService"/> that suppresses modal completion
    /// dialogs when UI is suppressed (for example during automated or headless Revit test runs).
    /// </summary>
    public sealed class SuppressibleExportCompletionDialogService : IExportCompletionDialogService
    {
        private readonly Func<bool> _isSuppressed;
        private readonly IExportCompletionDialogService _inner;

        /// <summary>
        /// Initializes a new instance of the <see cref="SuppressibleExportCompletionDialogService"/> class.
        /// </summary>
        public SuppressibleExportCompletionDialogService(
            Func<bool> isSuppressed,
            IExportCompletionDialogService inner)
        {
            _isSuppressed = isSuppressed ?? throw new ArgumentNullException(nameof(isSuppressed));
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <inheritdoc />
        public void Show(ExportCompletionViewModel viewModel)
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
