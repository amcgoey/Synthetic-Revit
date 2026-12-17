using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Production implementation of <see cref="IExportCompletionDialogService"/> displaying
    /// <see cref="ExportCompletionWindow"/> modally with dynamic owner-handle resolution.
    /// </summary>
    public class WindowsExportCompletionDialogService : IExportCompletionDialogService
    {
        private readonly Func<IntPtr>? _resolveOwnerHandle;

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsExportCompletionDialogService"/> class
        /// using a dynamic owner-handle provider.
        /// </summary>
        /// <param name="resolveOwnerHandle">
        /// Optional callback returning the preferred owner window handle. When <c>null</c> or returning
        /// <see cref="IntPtr.Zero"/>, falls back to <see cref="RevitWindowHelper.MainWindowHandle"/>.
        /// </param>
        public WindowsExportCompletionDialogService(Func<IntPtr>? resolveOwnerHandle = null)
        {
            _resolveOwnerHandle = resolveOwnerHandle;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsExportCompletionDialogService"/> class
        /// with a fixed owner window handle.
        /// </summary>
        /// <param name="ownerHandle">Fixed native parent window handle.</param>
        public WindowsExportCompletionDialogService(IntPtr ownerHandle)
            : this(() => ownerHandle)
        {
        }

        /// <inheritdoc />
        public void Show(ExportCompletionViewModel viewModel)
        {
            if (viewModel == null)
            {
                throw new ArgumentNullException(nameof(viewModel));
            }

            var window = new ExportCompletionWindow(viewModel, ResolveOwnerHandle());
            window.ShowDialog();
        }

        internal IntPtr ResolveOwnerHandle()
        {
            IntPtr ownerHandle = _resolveOwnerHandle?.Invoke() ?? IntPtr.Zero;
            return ownerHandle != IntPtr.Zero ? ownerHandle : RevitWindowHelper.MainWindowHandle;
        }
    }
}
