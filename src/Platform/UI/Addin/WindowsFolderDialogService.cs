using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Production implementation of <see cref="IFolderDialogService"/> delegating to <see cref="FileDialogHelper"/>.
    /// </summary>
    public class WindowsFolderDialogService : IFolderDialogService
    {
        private readonly Func<IntPtr>? _ownerHandleProvider;

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsFolderDialogService"/> class.
        /// </summary>
        /// <param name="ownerHandle">Optional native parent window handle.</param>
        public WindowsFolderDialogService(IntPtr ownerHandle = default)
            : this(() => ownerHandle)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsFolderDialogService"/> class
        /// using a dynamic owner-handle provider.
        /// </summary>
        /// <param name="ownerHandleProvider">
        /// Optional callback returning the preferred owner window handle. When <c>null</c> or returning
        /// <see cref="IntPtr.Zero"/>, falls back to <see cref="RevitWindowHelper.MainWindowHandle"/>.
        /// </param>
        public WindowsFolderDialogService(Func<IntPtr>? ownerHandleProvider)
        {
            _ownerHandleProvider = ownerHandleProvider;
        }

        /// <inheritdoc />
        public string? SelectFolder(string title, string? initialPath = null)
        {
            string selected = FileDialogHelper.SelectFolder(ResolveOwnerHandle(), title, initialPath);
            return string.IsNullOrWhiteSpace(selected) ? null : selected;
        }

        internal IntPtr ResolveOwnerHandle()
        {
            IntPtr ownerHandle = _ownerHandleProvider?.Invoke() ?? IntPtr.Zero;
            return ownerHandle != IntPtr.Zero ? ownerHandle : RevitWindowHelper.MainWindowHandle;
        }
    }
}
