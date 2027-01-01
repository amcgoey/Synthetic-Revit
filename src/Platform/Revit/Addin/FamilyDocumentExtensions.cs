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
