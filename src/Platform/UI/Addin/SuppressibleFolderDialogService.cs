using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Decorator for <see cref="IFolderDialogService"/> that suppresses modal folder browser dialogs
    /// when UI is suppressed (for example during automated or headless Revit test runs).
    /// </summary>
    public sealed class SuppressibleFolderDialogService : IFolderDialogService
    {
        private readonly Func<bool> _isSuppressed;
        private readonly IFolderDialogService _inner;

        /// <summary>
        /// Initializes a new instance of the <see cref="SuppressibleFolderDialogService"/> class.
        /// </summary>
        public SuppressibleFolderDialogService(Func<bool> isSuppressed, IFolderDialogService inner)
        {
            _isSuppressed = isSuppressed ?? throw new ArgumentNullException(nameof(isSuppressed));
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <inheritdoc />
        public string? SelectFolder(string title, string? initialPath = null)
        {
            if (_isSuppressed())
            {
                return null;
            }

            return _inner.SelectFolder(title, initialPath);
        }
    }
}
