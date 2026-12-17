using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Production <see cref="ITextInputPromptService"/> presenting <see cref="TextInputPromptWindow"/>.
    /// </summary>
    public class WindowsTextInputPromptService : ITextInputPromptService
    {
        private readonly IntPtr _parentHandle;
        private readonly Func<IntPtr>? _ownerHandleProvider;

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsTextInputPromptService"/> class.
        /// </summary>
        public WindowsTextInputPromptService(IntPtr parentHandle = default)
        {
            _parentHandle = parentHandle;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsTextInputPromptService"/> class
        /// using a dynamic owner window handle provider.
        /// </summary>
        public WindowsTextInputPromptService(Func<IntPtr>? ownerHandleProvider)
        {
            _ownerHandleProvider = ownerHandleProvider;
        }

        /// <inheritdoc />
        public string? PromptText(
            string title,
            string promptMessage,
            string? initialValue = null,
            Func<string, string?>? validator = null)
        {
            IntPtr ownerHandle = ResolveOwnerHandle();
            var window = new TextInputPromptWindow(title, promptMessage, initialValue, validator, ownerHandle);
            bool? result = window.ShowDialog();
            return result == true ? window.ConfirmedText : null;
        }

        /// <summary>
        /// Resolves the owner window handle, falling back to <see cref="RevitWindowHelper.MainWindowHandle"/>
        /// when no explicit handle is supplied.
        /// </summary>
        public IntPtr ResolveOwnerHandle()
        {
            IntPtr handle = _ownerHandleProvider?.Invoke() ?? _parentHandle;
            return handle != IntPtr.Zero ? handle : RevitWindowHelper.MainWindowHandle;
        }
    }
}
