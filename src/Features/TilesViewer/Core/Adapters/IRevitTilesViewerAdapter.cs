using System.Threading;
using Synthetic.Features.TilesViewer.Models;

namespace Synthetic.Features.TilesViewer.Adapters
{
    /// <summary>
    /// Narrow Band-4 seam isolating Revit <c>View3D</c> enumeration, geolocation harvesting,
    /// and <c>.glb</c> geometry export behind <c>ICoalescedRevitDispatcher&lt;IRevitTilesViewerAdapter&gt;</c>.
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
    }
}
