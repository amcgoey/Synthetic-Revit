using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Adapters
{
    /// <summary>
    /// Thin <c>Addin/</c> implementation of <see cref="IRevitTilesViewerAdapter"/> bound to a pinned Revit <see cref="Document"/>.
    /// </summary>
    public sealed class RevitTilesViewerAdapter : IRevitTilesViewerAdapter
    {
        private readonly Document _document;
        private readonly Func<IDisposable>? _suppressDocumentChanged;

        public RevitTilesViewerAdapter(
            Document document,
            Func<IDisposable>? suppressDocumentChanged = null)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
            _suppressDocumentChanged = suppressDocumentChanged;
        }

        public TilesViewerDocumentContext HarvestViewerContext()
        {
            string? activeViewUniqueId = _document.ActiveView != null && _document.ActiveView.IsValidObject
                ? _document.ActiveView.UniqueId
                : null;

            var eligibleViews = new List<TilesViewerViewOption>();
            using (var collector = new FilteredElementCollector(_document))
            {
                foreach (View3D view in collector.OfClass(typeof(View3D)).Cast<View3D>())
                {
                    if (!view.IsValidObject || view.IsTemplate)
                    {
                        continue;
                    }

                    bool isDefault3D = string.Equals(view.Name, "{3D}", StringComparison.Ordinal);
                    bool isActive = activeViewUniqueId != null &&
                                    string.Equals(view.UniqueId, activeViewUniqueId, StringComparison.Ordinal);

                    eligibleViews.Add(new TilesViewerViewOption(
                        uniqueId: view.UniqueId,
                        name: view.Name,
                        isDefault3D: isDefault3D,
                        isPerspective: view.IsPerspective,
                        isActive: isActive));
                }
            }

            eligibleViews.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            var geoAdapter = new RevitGeolocationAdapter(_document);
            GeolocationReadContextOutcome geoContext = geoAdapter.ReadContext();

            return new TilesViewerDocumentContext
            {
                DocumentTitle = _document.Title,
                EligibleViews = eligibleViews,
                ActiveViewUniqueId = activeViewUniqueId,
                DefaultDisplayUnit = DetectDefaultDisplayUnit(_document),
                GeolocationContext = geoContext
            };
        }

        internal static ViewerDisplayUnit DetectDefaultDisplayUnit(Document document)
        {
            try
            {
                Units units = document.GetUnits();
                ForgeTypeId unitTypeId = units.GetFormatOptions(SpecTypeId.Length).GetUnitTypeId();
                return MapRevitLengthUnit(unitTypeId);
            }
            catch
            {
                return ViewerDisplayUnit.ArchitecturalFeetInches;
            }
        }

        internal static ViewerDisplayUnit MapRevitLengthUnit(ForgeTypeId? unitTypeId)
        {
            if (unitTypeId == null)
            {
                return ViewerDisplayUnit.ArchitecturalFeetInches;
            }

            if (unitTypeId.Equals(UnitTypeId.FeetFractionalInches))
            {
                return ViewerDisplayUnit.ArchitecturalFeetInches;
            }

            if (unitTypeId.Equals(UnitTypeId.Feet) ||
                unitTypeId.Equals(UnitTypeId.Inches) ||
                unitTypeId.Equals(UnitTypeId.FractionalInches))
            {
                return ViewerDisplayUnit.DecimalFeet;
            }

            if (unitTypeId.Equals(UnitTypeId.Meters) ||
                unitTypeId.Equals(UnitTypeId.Centimeters) ||
                unitTypeId.Equals(UnitTypeId.Millimeters) ||
                unitTypeId.Equals(UnitTypeId.Decimeters))
            {
                return ViewerDisplayUnit.Metric;
            }

            return ViewerDisplayUnit.ArchitecturalFeetInches;
        }

        public GlbExportResult ExportViewToGlb(string viewUniqueId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(viewUniqueId))
            {
                return GlbExportResult.ViewNotFound();
            }

            View3D? view = _document.GetElement(viewUniqueId) as View3D;
            return RevitGlbExportContext.ExportView(_document, view, cancellationToken);
        }

        public TilesViewerGeolocationMutationOutcome SaveGeolocationAnchor(GeolocationAnchor anchor)
        {
            if (anchor == null) throw new ArgumentNullException(nameof(anchor));

            using (_suppressDocumentChanged?.Invoke())
            {
                var geoAdapter = new RevitGeolocationAdapter(_document);
                GeolocationMutationOutcome mutation = geoAdapter.SaveAnchor(anchor);
                return new TilesViewerGeolocationMutationOutcome
                {
                    Mutation = mutation,
                    RefreshedContext = HarvestViewerContext()
                };
            }
        }

        public TilesViewerGeolocationMutationOutcome DeleteGeolocationAnchor()
        {
            using (_suppressDocumentChanged?.Invoke())
            {
                var geoAdapter = new RevitGeolocationAdapter(_document);
                GeolocationMutationOutcome mutation = geoAdapter.DeleteAnchor();
                return new TilesViewerGeolocationMutationOutcome
                {
                    Mutation = mutation,
                    RefreshedContext = HarvestViewerContext()
                };
            }
        }

        public TilesViewerGeolocationSyncOutcome SyncGeolocationToRevit(GeolocationAnchor anchor)
        {
            if (anchor == null) throw new ArgumentNullException(nameof(anchor));

            using (_suppressDocumentChanged?.Invoke())
            {
                var geoAdapter = new RevitGeolocationAdapter(_document);
                GeolocationSyncOutcome sync = geoAdapter.SyncToRevit(anchor);
                return new TilesViewerGeolocationSyncOutcome
                {
                    Sync = sync,
                    RefreshedContext = HarvestViewerContext()
                };
            }
        }
    }
}
