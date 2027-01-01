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
