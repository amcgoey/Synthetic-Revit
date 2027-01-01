using System;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using RevitView = Autodesk.Revit.DB.View;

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

        #region MarkChanged

        /// <summary>
        /// Marks an editable family document as modified by creating and deleting a temporary
        /// <see cref="TextNote"/> atomically inside a single rollback-safe transaction group.
        /// </summary>
        /// <param name="familyDoc">The editable family document to mark as changed.</param>
        /// <returns>
        /// <c>true</c> if the temporary <see cref="TextNote"/> create/delete group was assimilated;
        /// <c>false</c> if no valid non-template view or <see cref="TextNoteType"/> exists, or if the operation failed and rolled back.
        /// </returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="familyDoc"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <paramref name="familyDoc"/> is invalid/closed, not a family document, read-only, or currently modifiable.
        /// </exception>
        public static bool MarkChanged(this Document familyDoc)
        {
            ValidateFamilyDocumentForMarkChanged(familyDoc);

            ElementId? viewId = new FilteredElementCollector(familyDoc)
                .OfClass(typeof(ViewPlan))
                .Cast<RevitView>()
                .Where(v => !v.IsTemplate)
                .Select(v => v.Id)
                .FirstOrDefault();

            if (viewId == null || viewId == ElementId.InvalidElementId)
            {
                viewId = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<RevitView>()
                    .Where(v => !v.IsTemplate)
                    .Select(v => v.Id)
                    .FirstOrDefault();
            }

            if (viewId == null || viewId == ElementId.InvalidElementId)
            {
                viewId = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(RevitView))
                    .Cast<RevitView>()
                    .Where(v => !v.IsTemplate)
                    .Select(v => v.Id)
                    .FirstOrDefault();
            }

            ElementId textTypeId = new FilteredElementCollector(familyDoc)
                .OfClass(typeof(TextNoteType))
                .ToElementIds()
                .FirstOrDefault() ?? ElementId.InvalidElementId;

            return MarkChangedWithElements(familyDoc, viewId, textTypeId);
        }

        internal static bool MarkChangedWithElements(Document familyDoc, ElementId? viewId, ElementId textTypeId)
        {
            ValidateFamilyDocumentForMarkChanged(familyDoc);

            if (viewId == null || viewId == ElementId.InvalidElementId)
            {
                return false;
            }

            if (textTypeId == null || textTypeId == ElementId.InvalidElementId)
            {
                return false;
            }

            try
            {
                return familyDoc.ExecuteCommittedBatchGroup("Mark Family Changed", () =>
                {
                    ElementId? noteId = null;
                    familyDoc.ExecuteTransaction("Temp text note", FailurePipelines.ObserveOnly(), () =>
                    {
                        TextNote note = TextNote.Create(familyDoc, viewId, XYZ.Zero, "test", textTypeId);
                        noteId = note.Id;
                    });

                    if (noteId == null || noteId == ElementId.InvalidElementId)
                    {
                        return false;
                    }

                    familyDoc.ExecuteTransaction("Delete temp text note", FailurePipelines.ObserveOnly(), () =>
                    {
                        familyDoc.Delete(noteId);
                    });

                    return true;
                });
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[Platform.Revit] Failed to mark family document as changed: {ex.Message}");
                return false;
            }
        }

        private static void ValidateFamilyDocumentForMarkChanged(Document familyDoc)
        {
            if (familyDoc == null)
            {
                throw new ArgumentNullException(nameof(familyDoc));
            }

            if (!familyDoc.IsValidObject)
            {
                throw new InvalidOperationException("Cannot mark an invalid or closed family document as changed.");
            }

            if (!familyDoc.IsFamilyDocument)
            {
                throw new InvalidOperationException("Cannot mark a non-family document as changed.");
            }

            if (familyDoc.IsReadOnly)
            {
                throw new InvalidOperationException("Cannot mark a read-only family document as changed.");
            }

            if (familyDoc.IsModifiable)
            {
                throw new InvalidOperationException("Cannot mark a family document as changed while a transaction is already open.");
            }
        }

        #endregion
    }
}
