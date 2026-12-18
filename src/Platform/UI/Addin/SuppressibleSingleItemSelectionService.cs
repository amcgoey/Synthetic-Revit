using System;
using System.Collections.Generic;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Decorator for <see cref="ISingleItemSelectionService"/> that suppresses modal selection dialogs when UI is suppressed.
    /// </summary>
    public sealed class SuppressibleSingleItemSelectionService : ISingleItemSelectionService
    {
        private readonly Func<bool> _isSuppressed;
        private readonly ISingleItemSelectionService _inner;

        /// <summary>
        /// Initializes a new instance of the <see cref="SuppressibleSingleItemSelectionService"/> class.
        /// </summary>
        public SuppressibleSingleItemSelectionService(Func<bool> isSuppressed, ISingleItemSelectionService inner)
        {
            _isSuppressed = isSuppressed ?? throw new ArgumentNullException(nameof(isSuppressed));
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <inheritdoc />
        public UserPickerOption? PickOption(
            string title,
            string prompt,
            IReadOnlyList<UserPickerOption> options)
        {
            if (_isSuppressed())
            {
                return null;
            }

            return _inner.PickOption(title, prompt, options);
        }
    }
}
