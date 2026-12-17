using System;
using System.Collections.Generic;
using System.Threading;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Geolocation;

namespace SyntheticTests.Fixtures
{
    public sealed class FakeTilesViewerAdapter : IRevitTilesViewerAdapter
    {
        public TilesViewerDocumentContext ContextToReturn { get; set; } = new TilesViewerDocumentContext();
        public Dictionary<string, GlbExportResult> ExportResultsByViewId { get; } = new Dictionary<string, GlbExportResult>(StringComparer.Ordinal);
        public List<string> ExportedViewIds { get; } = new List<string>();
        public List<GeolocationAnchor> SavedAnchors { get; } = new List<GeolocationAnchor>();
        public int HarvestCallCount { get; private set; }
        public int DeleteAnchorCallCount { get; private set; }
        public GeolocationMutationOutcome? MutationOutcomeOverride { get; set; }

        public TilesViewerDocumentContext HarvestViewerContext()
        {
            HarvestCallCount++;
            return ContextToReturn;
        }

        public GlbExportResult ExportViewToGlb(string viewUniqueId, CancellationToken cancellationToken)
        {
            ExportedViewIds.Add(viewUniqueId);
            if (ExportResultsByViewId.TryGetValue(viewUniqueId, out GlbExportResult? result))
            {
                return result;
            }

            return GlbExportResult.Succeeded(new byte[] { 0x67, 0x6C, 0x54, 0x46 }, 1, 3, 1);
        }

        public TilesViewerGeolocationMutationOutcome SaveGeolocationAnchor(GeolocationAnchor anchor)
        {
            if (MutationOutcomeOverride != null && !MutationOutcomeOverride.Succeeded)
            {
                return new TilesViewerGeolocationMutationOutcome
                {
                    Mutation = MutationOutcomeOverride,
                    RefreshedContext = ContextToReturn
                };
            }

            GeolocationAnchor saved = anchor.Clone();
            saved.SchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
            SavedAnchors.Add(saved);

            if (ContextToReturn.GeolocationContext != null)
            {
                ContextToReturn.GeolocationContext.StorageState = GeolocationStorageState.Valid;
                ContextToReturn.GeolocationContext.StoredSchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
                ContextToReturn.GeolocationContext.StoredAnchor = saved.Clone();
            }

            return new TilesViewerGeolocationMutationOutcome
            {
                Mutation = MutationOutcomeOverride ?? new GeolocationMutationOutcome { Succeeded = true },
                RefreshedContext = ContextToReturn
            };
        }

        public TilesViewerGeolocationMutationOutcome DeleteGeolocationAnchor()
        {
            DeleteAnchorCallCount++;
            if (MutationOutcomeOverride != null && !MutationOutcomeOverride.Succeeded)
            {
                return new TilesViewerGeolocationMutationOutcome
                {
                    Mutation = MutationOutcomeOverride,
                    RefreshedContext = ContextToReturn
                };
            }

            if (ContextToReturn.GeolocationContext != null)
            {
                ContextToReturn.GeolocationContext.StorageState = GeolocationStorageState.None;
                ContextToReturn.GeolocationContext.StoredSchemaVersion = 0;
                ContextToReturn.GeolocationContext.StoredAnchor = null;
            }

            return new TilesViewerGeolocationMutationOutcome
            {
                Mutation = MutationOutcomeOverride ?? new GeolocationMutationOutcome { Succeeded = true },
                RefreshedContext = ContextToReturn
            };
        }
    }
}
