using System;
using Autodesk.Revit.DB;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Camera;

namespace Synthetic.Features.TilesViewer.Adapters
{
    /// <summary>
    /// Synchronous Revit seam helper used during document switches inside <c>CmdTilesViewer.Execute</c>
    /// to save dirty <b>Locate</b> and/or <b>Views</b> drafts directly to the still-open pinned document
    /// without routing through <c>CoalescedExternalEventDispatcher</c> (preserving its <c>PinnedDocument</c> guard).
    /// </summary>
    public static class RevitPinnedDocumentSaveHelper
    {
        /// <summary>
        /// Synchronously validates <paramref name="pinnedDocument"/> and persists any requested geolocation anchor
        /// and/or camera view sidecar store directly on that document, returning a structured outcome without throwing.
        /// </summary>
        public static TilesViewerPinnedDocumentSaveOutcome Save(
            Document? pinnedDocument,
            TilesViewerPinnedDocumentSaveRequest request,
            Func<IDisposable>? suppressDocumentChanged = null)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            var outcome = new TilesViewerPinnedDocumentSaveOutcome();

            if (!request.HasGeolocationAnchor && !request.HasSidecarStore)
            {
                outcome.Succeeded = true;
                return outcome;
            }

            if (pinnedDocument == null || !pinnedDocument.IsValidObject)
            {
                outcome.Succeeded = false;
                outcome.ErrorMessage = "The pinned Revit document is closed or no longer valid and cannot be saved.";
                return outcome;
            }

            if (pinnedDocument.IsFamilyDocument)
            {
                outcome.Succeeded = false;
                outcome.ErrorMessage = $"Document '{pinnedDocument.Title}' is a family document and cannot save 3D Tiles Viewer settings.";
                return outcome;
            }

            if (pinnedDocument.IsReadOnly || pinnedDocument.IsReadOnlyFile)
            {
                outcome.Succeeded = false;
                outcome.ErrorMessage = $"Document '{pinnedDocument.Title}' is read-only and cannot be saved.";
                return outcome;
            }

            try
            {
                var adapter = new RevitTilesViewerAdapter(
                    pinnedDocument,
                    suppressDocumentChanged: suppressDocumentChanged);

                if (request.HasGeolocationAnchor)
                {
                    outcome.LocateAttempted = true;
                    TilesViewerGeolocationMutationOutcome geoResult = adapter.SaveGeolocationAnchor(request.GeolocationAnchor!);
                    outcome.LocateOutcome = geoResult;
                    outcome.LocateSucceeded = geoResult.Mutation != null && geoResult.Mutation.Succeeded;
                    if (!outcome.LocateSucceeded)
                    {
                        outcome.LocateErrorMessage = geoResult.Mutation?.ErrorMessage ?? "Failed to save Geolocation Anchor.";
                        outcome.ErrorMessage = outcome.LocateErrorMessage;
                        outcome.Succeeded = false;
                        return outcome;
                    }
                }

                if (request.HasSidecarStore)
                {
                    outcome.ViewsAttempted = true;
                    CameraSidecarSaveOutcome viewsResult = adapter.SaveViewSidecars(request.SidecarStore!);
                    outcome.ViewsOutcome = viewsResult;
                    outcome.ViewsSucceeded = viewsResult.Succeeded;
                    outcome.ViewsIsReadOnlySchema = viewsResult.IsReadOnlySchema;
                    outcome.ViewsStoredSchemaVersion = viewsResult.StoredSchemaVersion;
                    if (!outcome.ViewsSucceeded)
                    {
                        outcome.ViewsErrorMessage = viewsResult.ErrorMessage ?? "Failed to save view settings.";
                        outcome.ErrorMessage = outcome.ViewsErrorMessage;
                        outcome.Succeeded = false;
                        return outcome;
                    }
                }

                outcome.Succeeded = true;
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.Succeeded = false;
                outcome.ErrorMessage = $"Failed to save changes to '{pinnedDocument.Title}': {ex.Message}";
                if (outcome.LocateAttempted && !outcome.LocateSucceeded && string.IsNullOrEmpty(outcome.LocateErrorMessage))
                {
                    outcome.LocateErrorMessage = outcome.ErrorMessage;
                }

                if (outcome.ViewsAttempted && !outcome.ViewsSucceeded && string.IsNullOrEmpty(outcome.ViewsErrorMessage))
                {
                    outcome.ViewsErrorMessage = outcome.ErrorMessage;
                }

                return outcome;
            }
        }
    }
}
