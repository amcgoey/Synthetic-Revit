using System;
using System.Collections.Generic;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Production <see cref="ISingleItemSelectionService"/> presenting <see cref="SingleItemSelectionWindow"/>.
    /// </summary>
    public sealed class WindowsSingleItemSelectionService : ISingleItemSelectionService
    {
        private readonly Func<IntPtr>? _ownerHandleProvider;

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsSingleItemSelectionService"/> class.
        /// </summary>
        public WindowsSingleItemSelectionService(Func<IntPtr>? ownerHandleProvider = null)
        {
            _ownerHandleProvider = ownerHandleProvider;
        }

        /// <inheritdoc />
        public UserPickerOption? PickOption(
            string title,
            string prompt,
            IReadOnlyList<UserPickerOption> options)
        {
            if (options == null || options.Count == 0)
            {
                return null;
            }

            SingleItemSelectionWindow window = CreateWindow(title, prompt, options);
            bool? result = window.ShowDialog();
            return result == true && window.DataContext is SingleItemSelectionViewModel<UserPickerOption> vm
                ? vm.SelectedItem
                : null;
        }

        /// <summary>
        /// Builds the configured <see cref="SingleItemSelectionWindow"/> with resolved owner HWND.
        /// </summary>
        public SingleItemSelectionWindow CreateWindow(
            string title,
            string prompt,
            IReadOnlyList<UserPickerOption> options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            IntPtr ownerHandle = ResolveOwnerHandle();
            string resolvedTitle = string.IsNullOrWhiteSpace(title) ? "Select Item" : title;
            string resolvedPrompt = string.IsNullOrWhiteSpace(prompt)
                ? "Select an item from the list below:"
                : prompt;

            var vm = new SingleItemSelectionViewModel<UserPickerOption>(
                options,
                resolvedPrompt,
                FormatOptionDisplay)
            {
                Title = resolvedTitle
            };

            return new SingleItemSelectionWindow(ownerHandle)
            {
                DataContext = vm
            };
        }

        /// <summary>
        /// Resolves the owner window handle, falling back to <see cref="RevitWindowHelper.MainWindowHandle"/>
        /// when no active owner handle is supplied.
        /// </summary>
        public IntPtr ResolveOwnerHandle()
        {
            IntPtr handle = _ownerHandleProvider?.Invoke() ?? IntPtr.Zero;
            return handle != IntPtr.Zero ? handle : RevitWindowHelper.MainWindowHandle;
        }

        private static string FormatOptionDisplay(UserPickerOption option)
        {
            return string.IsNullOrWhiteSpace(option.Description)
                ? option.Label
                : $"{option.Label}\n{option.Description}";
        }
    }
}
