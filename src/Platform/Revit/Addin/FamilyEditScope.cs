using System;
using System.Diagnostics;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Sealed disposable scope owning an opened Revit family <see cref="Autodesk.Revit.DB.Document"/>.
    /// Guarantees idempotent <c>Close(false)</c> and <c>Dispose()</c> cleanup without masking primary exceptions.
    /// </summary>
    public sealed class FamilyEditScope : IDisposable
    {
        private Document? _document;
        private bool _isDisposed;

        /// <summary>
        /// Initializes a new <see cref="FamilyEditScope"/> wrapping an opened family document.
        /// </summary>
        /// <param name="document">The opened, valid family document.</param>
        internal FamilyEditScope(Document document)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
        }

        /// <summary>
        /// Gets the live family <see cref="Autodesk.Revit.DB.Document"/> owned by this scope.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown when accessed after the scope has been disposed.</exception>
        public Document Document
        {
            get
            {
                if (_isDisposed || _document == null)
                {
                    throw new ObjectDisposedException(nameof(FamilyEditScope));
                }

                return _document;
            }
        }

        /// <summary>
        /// Gets a value indicating whether this scope has been closed and disposed.
        /// </summary>
        public bool IsDisposed => _isDisposed;

        /// <summary>
        /// Idempotently closes (without saving) and disposes the owned family document.
        /// Safe to call early (for example, to unlock a saved <c>.rfa</c> file before reloading from disk);
        /// subsequent calls including <see cref="Dispose"/> are no-ops.
        /// </summary>
        public void CloseAndDispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            Document? document = _document;
            _document = null;

            try
            {
                document.CloseAndDispose();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[Platform.Revit] Failed to close and dispose family edit scope: {ex.Message}");
            }
        }

        /// <summary>
        /// Closes (without saving) and disposes the owned family document.
        /// </summary>
        public void Dispose()
        {
            CloseAndDispose();
        }
    }
}
