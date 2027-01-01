using System;
using System.Diagnostics;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Lifecycle helpers for editable Revit family documents across Revit 2023–2027.
    /// </summary>
    public static class FamilyDocumentExtensions
    {
        #region EditFamilyScope

        /// <summary>
        /// Opens an editable, non-in-place <see cref="Family"/> for editing inside a disposable <see cref="FamilyEditScope"/>.
        /// </summary>
        /// <param name="doc">The host Revit project document containing <paramref name="family"/>.</param>
        /// <param name="family">The editable, non-in-place family to open.</param>
        /// <returns>A <see cref="FamilyEditScope"/> owning the opened family document.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="doc"/> or <paramref name="family"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <paramref name="doc"/> or <paramref name="family"/> is invalid,
        /// <paramref name="family"/> is not editable or is in-place,
        /// or <see cref="Document.EditFamily"/> returns <c>null</c> or an invalid document.
        /// </exception>
        public static FamilyEditScope EditFamilyScope(this Document doc, Family family)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (family == null)
            {
                throw new ArgumentNullException(nameof(family));
            }

            if (!doc.IsValidObject)
            {
                throw new InvalidOperationException("Host document is no longer valid.");
            }

            if (!family.IsValidObject)
            {
                throw new InvalidOperationException("Family is no longer valid.");
            }

            string familyName = family.Name ?? string.Empty;

            if (family.IsInPlace)
            {
                throw new InvalidOperationException($"In-place family '{familyName}' cannot be opened with EditFamilyScope.");
            }

            if (!family.IsEditable)
            {
                throw new InvalidOperationException($"Family '{familyName}' is not editable.");
            }

            Document? familyDoc = doc.EditFamily(family);
            if (familyDoc == null || !familyDoc.IsValidObject)
            {
                familyDoc.CloseAndDispose();
                throw new InvalidOperationException($"EditFamily returned null or an invalid family document for '{familyName}'.");
            }

            return new FamilyEditScope(familyDoc);
        }

        #endregion

        /// <summary>
        /// Safely closes (without saving) and disposes a family <see cref="Document"/> without masking primary exceptions.
        /// </summary>
        /// <param name="familyDoc">The family document to close and dispose, or <c>null</c>.</param>
        public static void CloseAndDispose(this Document? familyDoc)
        {
            if (familyDoc == null)
            {
                return;
            }

            try
            {
                if (familyDoc.IsValidObject)
                {
                    familyDoc.Close(false);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[Platform.Revit] Failed to close family document: {ex.Message}");
            }
            finally
            {
                try
                {
                    familyDoc.Dispose();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"[Platform.Revit] Failed to dispose family document: {ex.Message}");
                }
            }
        }
    }
}
