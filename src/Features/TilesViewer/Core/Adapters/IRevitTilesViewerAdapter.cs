using System.Threading;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Adapters
{
    /// <summary>
    /// Narrow Band-4 seam isolating Revit <c>View3D</c> enumeration, camera reading, geolocation harvesting,
    /// geolocation persistence, and <c>.glb</c> geometry export behind <c>ICoalescedRevitDispatcher&lt;IRevitTilesViewerAdapter&gt;</c>.
    /// </summary>
    public interface IRevitTilesViewerAdapter
    {
        /// <summary>
        /// Harvests eligible <c>View3D</c> options, camera sidecars, and project geolocation context without mutating Revit.
        /// </summary>
        TilesViewerDocumentContext HarvestViewerContext();

        /// <summary>
        /// Reads all non-template <c>View3D</c> camera metadata and project-only sidecars without mutating Revit.
        /// </summary>
        CameraViewsAndSidecarsOutcome ReadCameraContext();

        /// <summary>
        /// Reads the geolocated ENU camera pose and probed FOV for a single <c>View3D</c> using <paramref name="frame"/>.
        /// </summary>
        CameraSnapshotOutcome ReadViewCameraSnapshot(string viewUniqueId, GeolocationFrame frame);

        /// <summary>
        /// Persists the project-only <see cref="ViewCameraSidecarStore"/> without mutating native Revit <c>View3D</c>
        /// orientation, suppressing <c>DocumentChanged</c> for Synthetic's own transaction.
        /// </summary>
        CameraSidecarSaveOutcome SaveViewSidecars(ViewCameraSidecarStore store);

        /// <summary>
        /// Writes a captured viewer camera pose, FOV/orthographic width, and optional sidecar back to a
        /// compatible writable Revit <c>View3D</c>, suppressing <c>DocumentChanged</c> for Synthetic's own transaction.
        /// </summary>
        CameraWriteOutcome UpdateRevitView(UpdateRevitViewRequest request, GeolocationFrame frame);

        /// <summary>
        /// Creates a new Perspective or Isometric Revit <c>View3D</c> from the live viewer camera pose,
        /// optionally copying the source view's active <c>SectionBox</c> and persisting cloned sidecar settings
        /// under the new view's <c>UniqueId</c>, suppressing <c>DocumentChanged</c> for Synthetic's own transaction.
        /// </summary>
        CameraWriteOutcome SaveAsNewView3D(SaveAsNewViewRequest request, GeolocationFrame frame);

        /// <summary>
        /// Executes a single serialized Revit turn that refreshes context, probes the selected <c>View3D</c>'s camera snapshot
        /// aligned to <paramref name="frame"/> (falling back to the harvested placement frame), and exports its <c>.glb</c> geometry.
        /// </summary>
        TilesViewerCameraAndExportOutcome ReadViewCameraSnapshotAndExportGlb(
            string viewUniqueId,
            GeolocationFrame? frame,
            CancellationToken cancellationToken);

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
