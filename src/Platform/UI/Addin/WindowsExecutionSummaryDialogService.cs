using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Production implementation of <see cref="IExecutionSummaryDialogService"/> displaying
    /// <see cref="ExecutionSummaryWindow"/> modally with dynamic owner-handle resolution.
    /// </summary>
    public class WindowsExecutionSummaryDialogService : IExecutionSummaryDialogService
    {
        private readonly Func<IntPtr>? _resolveOwnerHandle;

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsExecutionSummaryDialogService"/> class
        /// using a dynamic owner-handle provider.
        /// </summary>
        /// <param name="resolveOwnerHandle">
        /// Optional callback returning the preferred owner window handle. When <c>null</c> or returning
        /// <see cref="IntPtr.Zero"/>, falls back to <see cref="RevitWindowHelper.MainWindowHandle"/>.
        /// </param>
        public WindowsExecutionSummaryDialogService(Func<IntPtr>? resolveOwnerHandle = null)
        {
            _resolveOwnerHandle = resolveOwnerHandle;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsExecutionSummaryDialogService"/> class
        /// with a fixed owner window handle.
        /// </summary>
        /// <param name="ownerHandle">Fixed native parent window handle.</param>
        public WindowsExecutionSummaryDialogService(IntPtr ownerHandle)
            : this(() => ownerHandle)
        {
        }

        /// <inheritdoc />
        public void Show(ExecutionSummaryViewModel viewModel)
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            var window = new ExecutionSummaryWindow(viewModel, ResolveOwnerHandle());
            window.ShowDialog();
        }

        internal IntPtr ResolveOwnerHandle()
        {
            IntPtr ownerHandle = _resolveOwnerHandle?.Invoke() ?? IntPtr.Zero;
            return ownerHandle != IntPtr.Zero ? ownerHandle : RevitWindowHelper.MainWindowHandle;
        }
    }
}
