using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Decorator for <see cref="IUserPromptService"/> that suppresses modal prompts when UI is suppressed.
    /// </summary>
    public sealed class SuppressibleUserPromptService : IUserPromptService
    {
        private readonly Func<bool> _isSuppressed;
        private readonly IUserPromptService _inner;

        /// <summary>
        /// Initializes a new instance of the <see cref="SuppressibleUserPromptService"/> class.
        /// </summary>
        public SuppressibleUserPromptService(Func<bool> isSuppressed, IUserPromptService inner)
        {
            _isSuppressed = isSuppressed ?? throw new ArgumentNullException(nameof(isSuppressed));
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <inheritdoc />
        public void ShowMessage(string message, string title)
        {
            if (_isSuppressed())
            {
                return;
            }

            _inner.ShowMessage(message, title);
        }

        /// <inheritdoc />
        public bool ConfirmAction(string message, string title)
        {
            if (_isSuppressed())
            {
                return false;
            }

            return _inner.ConfirmAction(message, title);
        }

        /// <inheritdoc />
        public UnsavedChangesChoice PromptSaveDiscardCancel(string message, string title)
        {
            if (_isSuppressed())
            {
                return UnsavedChangesChoice.Discard;
            }

            return _inner.PromptSaveDiscardCancel(message, title);
        }
    }
}
