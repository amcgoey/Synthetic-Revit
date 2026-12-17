using Synthetic.Platform.Geolocation;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Narrow Revit seam for reading <c>View3D</c> camera poses/FOVs and persisting project-only
    /// <see cref="ViewCameraSidecar"/> data.
    /// </summary>
    public interface IRevitCameraAdapter
    {
        /// <summary>
        /// Reads all non-template <c>View3D</c> views and the project-only camera sidecar store without mutating the document.
        /// </summary>
        CameraViewsAndSidecarsOutcome ReadViewsAndSidecars();

        /// <summary>
        /// Reads the geolocated ENU camera pose and probed field of view for a specific <c>View3D</c> without mutating the document.
        /// </summary>
        CameraSnapshotOutcome ReadCameraSnapshot(string viewUniqueId, GeolocationFrame frame);

        /// <summary>
        /// Persists the provided <see cref="ViewCameraSidecarStore"/> to project-only DataStorage, automatically
        /// pruning orphan view keys and refusing to overwrite newer-schema (<c>SchemaVersion &gt; 1</c>) payloads.
        /// </summary>
        CameraSidecarSaveOutcome SaveViewSidecars(ViewCameraSidecarStore store);

        /// <summary>
        /// Writes a modified camera pose, FOV/orthographic width, and optional sidecar back to an existing
        /// compatible writable Revit <c>View3D</c> in a single guarded transaction.
        /// </summary>
        CameraWriteOutcome UpdateRevitView(UpdateRevitViewRequest request, GeolocationFrame frame);
    }
}
