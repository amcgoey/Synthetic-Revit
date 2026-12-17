using System.Threading;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Adapters
{
    /// <summary>
    /// Narrow Band-4 seam isolating Revit <c>View3D</c> enumeration, geolocation harvesting,
    /// geolocation persistence, and <c>.glb</c> geometry export behind <c>ICoalescedRevitDispatcher&lt;IRevitTilesViewerAdapter&gt;</c>.
    /// </summary>
    public interface IRevitTilesViewerAdapter
    {
        /// <summary>
        /// Harvests eligible <c>View3D</c> options and project geolocation context without mutating Revit.
        /// </summary>
        TilesViewerDocumentContext HarvestViewerContext();

        /// <summary>
        /// Exports the specified <c>View3D</c> (<paramref name="viewUniqueId"/>) to glTF 2.0 binary (<c>.glb</c>).
        /// </summary>
        GlbExportResult ExportViewToGlb(string viewUniqueId, CancellationToken cancellationToken);

        /// <summary>
        /// Saves the specified <see cref="GeolocationAnchor"/> to project DataStorage and returns refreshed context.
        /// </summary>
        TilesViewerGeolocationMutationOutcome SaveGeolocationAnchor(GeolocationAnchor anchor);

        /// <summary>
        /// Deletes the saved <see cref="GeolocationAnchor"/> from project DataStorage and returns refreshed context.
        /// </summary>
        TilesViewerGeolocationMutationOutcome DeleteGeolocationAnchor();

        /// <summary>
        /// Syncs the saved <see cref="GeolocationAnchor"/> to native Revit <c>SiteLocation</c> and
        /// <c>ActiveProjectLocation</c> and returns refreshed context.
        /// </summary>
        TilesViewerGeolocationSyncOutcome SyncGeolocationToRevit(GeolocationAnchor anchor);

        /// <summary>
        /// Reads active Revit <c>PropertyLine</c> selections, validates closed 2D loops in Shared Coordinates,
        /// and returns normalized <see cref="LotBoundaryPolygon"/> instances plus per-element warnings.
        /// </summary>
        PropertyLineImportOutcome ImportSelectedPropertyLines();
    }
}
