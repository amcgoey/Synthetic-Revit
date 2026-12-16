using System;
using System.Collections.Generic;
using System.Threading;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Models;

namespace SyntheticTests.Fixtures
{
    public sealed class FakeTilesViewerAdapter : IRevitTilesViewerAdapter
    {
        public TilesViewerDocumentContext ContextToReturn { get; set; } = new TilesViewerDocumentContext();
        public Dictionary<string, GlbExportResult> ExportResultsByViewId { get; } = new Dictionary<string, GlbExportResult>(StringComparer.Ordinal);
        public List<string> ExportedViewIds { get; } = new List<string>();

        public TilesViewerDocumentContext HarvestViewerContext() => ContextToReturn;

        public GlbExportResult ExportViewToGlb(string viewUniqueId, CancellationToken cancellationToken)
        {
            ExportedViewIds.Add(viewUniqueId);
            if (ExportResultsByViewId.TryGetValue(viewUniqueId, out GlbExportResult? result))
            {
                return result;
            }

            return GlbExportResult.Succeeded(new byte[] { 0x67, 0x6C, 0x54, 0x46 }, 1, 3, 1);
        }
    }
}
