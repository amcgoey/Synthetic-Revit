using System;
using System.Collections.Generic;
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

        #region Workset Checkout

        private static readonly TimeSpan DefaultWorksetLockTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Checks out all distinct, currently unowned worksets associated with <paramref name="families"/>
        /// using the 3-argument <see cref="WorksharingUtils.CheckoutWorksets(Document, ISet{WorksetId}, TransactWithCentralOptions)"/>
        /// overload with a bounded-wait central lock callback.
        /// </summary>
        /// <param name="doc">The host Revit document.</param>
        /// <param name="families">The families whose worksets should be checked out.</param>
        /// <param name="lockTimeout">
        /// Optional maximum duration to wait on central contention. Defaults to 5 seconds when <c>null</c>.
        /// <see cref="TimeSpan.Zero"/> aborts immediately on lock contention.
        /// </param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="doc"/> or <paramref name="families"/> is <c>null</c>.</exception>
        /// <exception cref="ArgumentException">Thrown when <paramref name="doc"/> is a linked document.</exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <paramref name="doc"/> is invalid, read-only, has an open <see cref="Transaction"/>,
        /// has an open <see cref="TransactionGroup"/> tracked by <see cref="DocumentTransactionExtensions"/>,
        /// or when one or more requested worksets could not be acquired.
        /// </exception>
        /// <remarks>
        /// External raw <see cref="TransactionGroup"/> instances started outside <see cref="DocumentTransactionExtensions"/>
        /// are not visible to <see cref="DocumentTransactionExtensions.HasOpenTransactionGroup(Document)"/>; in Revit 2027,
        /// invoking <c>WorksharingUtils.CheckoutWorksets</c> with non-empty unowned worksets inside such a group throws
        /// <see cref="Autodesk.Revit.Exceptions.InternalException"/> even when <see cref="Document.IsModifiable"/> is <c>false</c>.
        /// </remarks>
        public static void CheckoutFamilyWorksets(
            this Document doc,
            IEnumerable<Family> families,
            TimeSpan? lockTimeout = null)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (families == null) throw new ArgumentNullException(nameof(families));

            if (!doc.IsValidObject)
            {
                throw new InvalidOperationException(
                    "Cannot check out family worksets because the document is no longer valid.");
            }

            if (doc.IsLinked)
            {
                throw new ArgumentException(
                    "Cannot check out family worksets on a linked document.",
                    nameof(doc));
            }

            DocumentTransactionExtensions.EnsureDocumentWritableForEntry(doc, nameof(CheckoutFamilyWorksets));

            if (doc.HasOpenTransactionGroup())
            {
                throw new InvalidOperationException(
                    $"Cannot start '{nameof(CheckoutFamilyWorksets)}' while a TransactionGroup is open on the document.");
            }

            if (!doc.IsWorkshared)
            {
                return;
            }

            ModelPath? centralModelPath = doc.GetWorksharingCentralModelPath();
            if (centralModelPath == null || centralModelPath.Empty)
            {
                return;
            }

            WorksetTable worksetTable = doc.GetWorksetTable();
            var seenWorksetIds = new HashSet<int>();
            var toAcquire = new HashSet<WorksetId>();
            var requestedNumericIds = new List<int>();
            var worksetNames = new Dictionary<int, string?>();

            foreach (Family? family in families)
            {
                if (family == null || !family.IsValidObject)
                {
                    continue;
                }

                WorksetId? worksetId = family.WorksetId;
                if (worksetId == null || worksetId == WorksetId.InvalidWorksetId)
                {
                    continue;
                }

                int numericId = worksetId.ToInt();
                if (!seenWorksetIds.Add(numericId))
                {
                    continue;
                }

                Workset? workset = worksetTable.GetWorkset(worksetId);
                if (workset == null || workset.IsEditable)
                {
                    continue;
                }

                toAcquire.Add(worksetId);
                requestedNumericIds.Add(numericId);
                worksetNames[numericId] = workset.Name;
            }

            if (toAcquire.Count == 0)
            {
                return;
            }

            TimeSpan effectiveTimeout = lockTimeout ?? DefaultWorksetLockTimeout;
            ISet<WorksetId>? acquired;
            using (var options = new TransactWithCentralOptions())
            {
                options.SetLockCallback(new BoundedWaitCentralLockedCallback(effectiveTimeout));
                acquired = WorksharingUtils.CheckoutWorksets(doc, toAcquire, options);
            }

            var acquiredNumericIds = new List<int>(acquired?.Count ?? 0);
            if (acquired != null)
            {
                foreach (WorksetId acquiredId in acquired)
                {
                    if (acquiredId != null && acquiredId != WorksetId.InvalidWorksetId)
                    {
                        acquiredNumericIds.Add(acquiredId.ToInt());
                    }
                }
            }

            IReadOnlyList<int> unacquiredIds = WorksetCheckoutPolicy.FindUnacquiredWorksetIds(
                requestedNumericIds,
                acquiredNumericIds);
            if (unacquiredIds.Count > 0)
            {
                string message = WorksetCheckoutPolicy.FormatUnacquiredWorksetsMessage(unacquiredIds, worksetNames);
                throw new WorksetOwnershipIncompleteException(message);
            }
        }

        /// <summary>
        /// Attempts to check out family worksets via <see cref="CheckoutFamilyWorksets(Document, IEnumerable{Family}, TimeSpan?)"/>,
        /// translating only exogenous central/worksharing/server exceptions and incomplete ownership into <c>false</c>
        /// with a diagnostic <paramref name="errorMessage"/>.
        /// </summary>
        /// <param name="doc">The host Revit document.</param>
        /// <param name="families">The families whose worksets should be checked out.</param>
        /// <param name="errorMessage">Populated with the diagnostic error message on exogenous or incomplete checkout failure; otherwise <c>null</c>.</param>
        /// <param name="lockTimeout">
        /// Optional maximum duration to wait on central contention. Defaults to 5 seconds when <c>null</c>.
        /// <see cref="TimeSpan.Zero"/> aborts immediately on lock contention.
        /// </param>
        /// <returns><c>true</c> if checkout succeeded or was not needed; <c>false</c> on exogenous central/worksharing/server or partial ownership failure.</returns>
        /// <remarks>
        /// Programmer-error usage guards (<see cref="ArgumentNullException"/>, <see cref="ArgumentException"/>,
        /// non-ownership <see cref="InvalidOperationException"/>) and unexpected external raw <see cref="TransactionGroup"/>
        /// <see cref="Autodesk.Revit.Exceptions.InternalException"/> errors propagate loudly.
        /// </remarks>
        public static bool TryCheckoutFamilyWorksets(
            this Document doc,
            IEnumerable<Family> families,
            out string? errorMessage,
            TimeSpan? lockTimeout = null)
        {
            errorMessage = null;
            try
            {
                doc.CheckoutFamilyWorksets(families, lockTimeout);
                return true;
            }
            catch (Exception ex) when (
                ex is Autodesk.Revit.Exceptions.CentralFileCommunicationException
                || ex is Autodesk.Revit.Exceptions.CentralModelAccessDeniedException
                || ex is Autodesk.Revit.Exceptions.CentralModelContentionException
                || ex is Autodesk.Revit.Exceptions.CentralModelException
                || ex is Autodesk.Revit.Exceptions.CentralModelVersionArchivedException
                || ex is Autodesk.Revit.Exceptions.RevitServerCommunicationException
                || ex is WorksetOwnershipIncompleteException)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        internal sealed class WorksetOwnershipIncompleteException : InvalidOperationException
        {
            public WorksetOwnershipIncompleteException(string message)
                : base(message)
            {
            }
        }

        private sealed class BoundedWaitCentralLockedCallback : ICentralLockedCallback
        {
            private readonly Stopwatch _stopwatch;
            private readonly TimeSpan _timeout;

            public BoundedWaitCentralLockedCallback(TimeSpan timeout)
            {
                _timeout = timeout;
                _stopwatch = Stopwatch.StartNew();
            }

            public bool ShouldWaitForLockAvailability()
            {
                return WorksetCheckoutPolicy.ShouldWait(_stopwatch.Elapsed, _timeout);
            }
        }

        #endregion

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
