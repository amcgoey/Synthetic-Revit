using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Synthetic.Features.FamilyManagement.Utilities
{
    /// <summary>
    /// Shared batch helpers for family workset checkout and family document cleanup.
    /// </summary>
    internal static class FamilyBatchHelper
    {
        /// <summary>
        /// Checks out all distinct valid worksets associated with <paramref name="families"/> when <paramref name="doc"/> is workshared.
        /// </summary>
        /// <param name="doc">The host Revit project document.</param>
        /// <param name="families">The families whose worksets should be checked out.</param>
        /// <param name="errorMessage">Populated with the exception message if checkout fails; otherwise <c>null</c>.</param>
        /// <returns><c>true</c> if checkout succeeded or was not needed; otherwise <c>false</c>.</returns>
        public static bool TryCheckoutFamilyWorksets(
            Document doc,
            IEnumerable<Family> families,
            out string? errorMessage)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (families == null) throw new ArgumentNullException(nameof(families));

            errorMessage = null;
            if (!doc.IsWorkshared)
            {
                return true;
            }

            List<WorksetId> worksetIds = families
                .Select(f => f.WorksetId)
                .Where(id => id != null && id != WorksetId.InvalidWorksetId)
                .Distinct()
                .ToList();

            if (worksetIds.Count == 0)
            {
                return true;
            }

            try
            {
                WorksharingUtils.CheckoutWorksets(doc, worksetIds);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Safely closes (without saving) and disposes a family document if non-null.
        /// </summary>
        /// <param name="familyDoc">The family document to close and dispose, or <c>null</c>.</param>
        public static void CloseAndDisposeFamilyDocument(Document? familyDoc)
        {
            if (familyDoc == null)
            {
                return;
            }

            if (familyDoc.IsValidObject)
            {
                familyDoc.Close(false);
            }

            familyDoc.Dispose();
        }
    }
}
