using System;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Extension methods for activating Revit <see cref="FamilySymbol"/> elements safely inside modifiable documents.
    /// </summary>
    public static class FamilySymbolExtensions
    {
        /// <summary>
        /// Ensures that <paramref name="symbol"/> is active before placement or type swapping,
        /// optionally regenerating its owning <see cref="Document"/> when transitioning from inactive to active.
        /// </summary>
        /// <param name="symbol">The family symbol to activate.</param>
        /// <param name="regenerate">
        /// <c>true</c> to call <see cref="Document.Regenerate"/> immediately after activating an inactive symbol;
        /// <c>false</c> when callers batch multiple activations and invoke regeneration afterward.
        /// </param>
        /// <returns>
        /// <c>true</c> if <paramref name="symbol"/> was inactive and was activated;
        /// <c>false</c> if <paramref name="symbol"/> was already active (with zero side effects).
        /// </returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="symbol"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <paramref name="symbol"/> is invalid, has a <c>null</c> or invalid owning <see cref="Document"/>,
        /// or its owning <see cref="Document"/> is not currently modifiable (no open transaction).
        /// </exception>
        public static bool EnsureActivated(this FamilySymbol symbol, bool regenerate = true)
        {
            if (symbol == null) throw new ArgumentNullException(nameof(symbol));
            if (!symbol.IsValidObject)
            {
                throw new InvalidOperationException("Cannot activate an invalid FamilySymbol.");
            }

            Document? doc = symbol.Document;
            if (doc == null || !doc.IsValidObject)
            {
                throw new InvalidOperationException("Cannot activate a FamilySymbol whose owning Document is null or invalid.");
            }

            if (!doc.IsModifiable)
            {
                throw new InvalidOperationException(
                    $"Cannot activate FamilySymbol '{symbol.Name}' because Document '{doc.Title}' is not modifiable (no open transaction).");
            }

            if (symbol.IsActive)
            {
                return false;
            }

            symbol.Activate();
            if (regenerate)
            {
                doc.Regenerate();
            }

            return true;
        }
    }
}
