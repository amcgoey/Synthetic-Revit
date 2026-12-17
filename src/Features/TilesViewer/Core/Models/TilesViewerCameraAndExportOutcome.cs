using Synthetic.Platform.Camera;

namespace Synthetic.Features.TilesViewer.Models
{
    /// <summary>
    /// Bundled single-turn outcome of refreshing viewer context, reading a <c>View3D</c>'s camera snapshot,
    /// and exporting its <c>.glb</c> geometry under one serialized Revit dispatcher turn.
    /// </summary>
    public sealed class TilesViewerCameraAndExportOutcome
    {
        public TilesViewerDocumentContext Context { get; set; } = new TilesViewerDocumentContext();
        public CameraSnapshotOutcome CameraSnapshot { get; set; } = new CameraSnapshotOutcome();
        public GlbExportResult GlbExport { get; set; } = GlbExportResult.ViewNotFound();
    }
}
