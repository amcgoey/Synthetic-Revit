using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Decorator for <see cref="ITextInputPromptService"/> that suppresses modal text-input dialogs
    /// when UI is suppressed (for example during automated or headless Revit test runs).
    /// </summary>
    public sealed class SuppressibleTextInputPromptService : ITextInputPromptService
    {
        private readonly Func<bool> _isSuppressed;
        private readonly ITextInputPromptService _inner;

        /// <summary>
        /// Initializes a new instance of the <see cref="SuppressibleTextInputPromptService"/> class.
        /// </summary>
        public SuppressibleTextInputPromptService(Func<bool> isSuppressed, ITextInputPromptService inner)
        {
            _isSuppressed = isSuppressed ?? throw new ArgumentNullException(nameof(isSuppressed));
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <inheritdoc />
        public string? PromptText(
            string title,
            string promptMessage,
            string? initialValue = null,
            Func<string, string?>? validator = null)
        {
            if (_isSuppressed())
            {
                return null;
            }

            return _inner.PromptText(title, promptMessage, initialValue, validator);
        }
    }
}
