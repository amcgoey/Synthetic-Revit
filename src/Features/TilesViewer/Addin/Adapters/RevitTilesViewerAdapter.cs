using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Platform.Camera;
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
        private readonly UIDocument? _uiDocument;
        private readonly IReadOnlyCollection<ElementId>? _selectedIdsOverride;
        private readonly IRevitCameraAdapter _cameraAdapter;

        public RevitTilesViewerAdapter(
            Document document,
            Func<IDisposable>? suppressDocumentChanged = null,
            UIDocument? uiDocument = null,
            IReadOnlyCollection<ElementId>? selectedIdsOverride = null,
            IRevitCameraAdapter? cameraAdapter = null)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
            _suppressDocumentChanged = suppressDocumentChanged;
            _uiDocument = uiDocument;
            _selectedIdsOverride = selectedIdsOverride;
            _cameraAdapter = cameraAdapter ?? new RevitCameraAdapter(_document, _uiDocument);
        }

        public TilesViewerDocumentContext HarvestViewerContext()
        {
            CameraViewsAndSidecarsOutcome cameraContext = _cameraAdapter.ReadViewsAndSidecars();
            LogMalformedFramingExtensions(cameraContext);
            string? activeViewUniqueId = cameraContext.ActiveViewUniqueId
                ?? (_document.ActiveView != null && _document.ActiveView.IsValidObject
                    ? _document.ActiveView.UniqueId
                    : null);

            var eligibleViews = new List<TilesViewerViewOption>();
            if (cameraContext.Succeeded && cameraContext.Views != null)
            {
                foreach (RevitCameraViewInfo view in cameraContext.Views)
                {
                    eligibleViews.Add(new TilesViewerViewOption(
                        uniqueId: view.ViewUniqueId,
                        name: view.ViewName,
                        isDefault3D: view.IsDefault3D,
                        isPerspective: view.IsPerspective,
                        isActive: view.IsActive));
                }
            }

            var geoAdapter = new RevitGeolocationAdapter(_document);
            GeolocationReadContextOutcome geoContext = geoAdapter.ReadContext();

            return new TilesViewerDocumentContext
            {
                DocumentTitle = _document.Title,
                EligibleViews = eligibleViews,
                ActiveViewUniqueId = activeViewUniqueId,
                DefaultDisplayUnit = DetectDefaultDisplayUnit(_document),
                GeolocationContext = geoContext,
                CameraContext = cameraContext
            };
        }

        public CameraViewsAndSidecarsOutcome ReadCameraContext()
        {
            CameraViewsAndSidecarsOutcome cameraContext = _cameraAdapter.ReadViewsAndSidecars();
            LogMalformedFramingExtensions(cameraContext);
            return cameraContext;
        }

        private void LogMalformedFramingExtensions(CameraViewsAndSidecarsOutcome? cameraContext)
        {
            if (cameraContext == null || !cameraContext.Succeeded || cameraContext.SidecarStore?.Sidecars == null)
            {
                return;
            }

            foreach (KeyValuePair<string, ViewCameraSidecar> kvp in cameraContext.SidecarStore.Sidecars)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value?.Extensions == null)
                {
                    continue;
                }

                if (!kvp.Value.Extensions.TryGetValue(ViewsDrawerViewModel.TilesViewerExtensionKey, out string? rawJson))
                {
                    continue;
                }

                if (!TilesViewerExportFramingSerializer.TryDeserialize(rawJson, out _, out string? warningReason))
                {
                    string reason = (warningReason ?? "Malformed payload").Replace('\r', ' ').Replace('\n', ' ').Trim();
                    string line = $"[TILES_VIEWER_WARNING] Malformed export framing sidecar for view '{kvp.Key}': {reason}";
                    try
                    {
                        _document.Application.WriteJournalComment(line, false);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[TilesViewer] Failed to write Revit Journal warning: {ex.Message}");
                    }
                }
            }
        }

        public CameraSnapshotOutcome ReadViewCameraSnapshot(string viewUniqueId, GeolocationFrame frame)
        {
            return _cameraAdapter.ReadCameraSnapshot(viewUniqueId, frame);
        }

        public CameraSidecarSaveOutcome SaveViewSidecars(ViewCameraSidecarStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));

            using (_suppressDocumentChanged?.Invoke())
            {
                return _cameraAdapter.SaveViewSidecars(store);
            }
        }

        public CameraWriteOutcome UpdateRevitView(UpdateRevitViewRequest request, GeolocationFrame frame)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            using (_suppressDocumentChanged?.Invoke())
            {
                return _cameraAdapter.UpdateRevitView(request, frame);
            }
        }

        public CameraWriteOutcome SaveAsNewView3D(SaveAsNewViewRequest request, GeolocationFrame frame)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            using (_suppressDocumentChanged?.Invoke())
            {
                return _cameraAdapter.SaveAsNewView3D(request, frame);
            }
        }

        public TilesViewerCameraAndExportOutcome ReadViewCameraSnapshotAndExportGlb(
            string viewUniqueId,
            GeolocationFrame? frame,
            CancellationToken cancellationToken)
        {
            TilesViewerDocumentContext context = HarvestViewerContext();
            GeolocationFrame? effectiveFrame = frame ?? TilesViewerPlacementBuilder.Build(context.GeolocationContext).ResolvedFrame;

            CameraSnapshotOutcome cameraSnapshot = effectiveFrame != null
                ? _cameraAdapter.ReadCameraSnapshot(viewUniqueId, effectiveFrame)
                : new CameraSnapshotOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Geolocation frame is unavailable for camera alignment."
                };

            GlbExportResult glbExport = ExportViewToGlb(viewUniqueId, cancellationToken);

            return new TilesViewerCameraAndExportOutcome
            {
                Context = context,
                CameraSnapshot = cameraSnapshot,
                GlbExport = glbExport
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

        public PropertyLineImportOutcome ImportSelectedPropertyLines()
        {
            if (!_document.IsValidObject)
            {
                return new PropertyLineImportOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Revit document is no longer valid."
                };
            }

            IReadOnlyCollection<ElementId>? selectedIds = _selectedIdsOverride;
            if (selectedIds == null)
            {
                if (_uiDocument == null || _uiDocument.Document == null || !_uiDocument.Document.IsValidObject)
                {
                    return new PropertyLineImportOutcome
                    {
                        Succeeded = false,
                        ErrorMessage = "No active Revit UI document is available to read the selection."
                    };
                }

                ICollection<ElementId> selectionIds = _uiDocument.Selection.GetElementIds();
                selectedIds = selectionIds as IReadOnlyCollection<ElementId> ?? selectionIds.ToArray();
            }

            if (selectedIds.Count == 0)
            {
                return new PropertyLineImportOutcome
                {
                    Succeeded = true,
                    SelectedCount = 0
                };
            }

            ProjectLocation? activeLocation = _document.ActiveProjectLocation;
            Transform internalToShared = activeLocation != null
                ? activeLocation.GetTotalTransform().Inverse
                : Transform.Identity;

            var importedPolygons = new List<LotBoundaryPolygon>();
            var warnings = new List<string>();
            var seenIds = new HashSet<long>();
            int ignoredNonPropertyLineCount = 0;

            using var geomOptions = new Options
            {
                ComputeReferences = false,
                IncludeNonVisibleObjects = false
            };

            foreach (ElementId id in selectedIds)
            {
                if (id == null || id == ElementId.InvalidElementId)
                {
                    continue;
                }

                long numericId = GetElementIdValue(id);
                if (!seenIds.Add(numericId))
                {
                    continue;
                }

                Element? element = _document.GetElement(id);
                if (element == null || !element.IsValidObject)
                {
                    ignoredNonPropertyLineCount++;
                    continue;
                }

                if (!(element is PropertyLine propertyLine))
                {
                    ignoredNonPropertyLineCount++;
                    continue;
                }

                var segments = new List<PropertyLineSegment>();
                GeometryElement? geometry = propertyLine.get_Geometry(geomOptions);
                if (geometry != null)
                {
                    CollectGeometrySegments(geometry, internalToShared, segments);
                }

                PropertyLineValidationResult validation = PropertyLineLoopValidator.ValidateAndNormalize(
                    segments,
                    propertyLine.Name,
                    numericId.ToString(CultureInfo.InvariantCulture));

                if (validation.IsValid)
                {
                    importedPolygons.AddRange(validation.Polygons);
                }
                else if (!string.IsNullOrWhiteSpace(validation.WarningMessage))
                {
                    warnings.Add(validation.WarningMessage!);
                }
            }

            return new PropertyLineImportOutcome
            {
                Succeeded = true,
                SelectedCount = seenIds.Count,
                ImportedPolygons = importedPolygons,
                IgnoredNonPropertyLineCount = ignoredNonPropertyLineCount,
                Warnings = warnings
            };
        }

        private static void CollectGeometrySegments(
            GeometryElement geometry,
            Transform currentTransform,
            List<PropertyLineSegment> segments)
        {
            foreach (GeometryObject obj in geometry)
            {
                if (obj is Curve curve)
                {
                    AppendTransformedSegments(curve.Tessellate(), currentTransform, segments);
                }
                else if (obj is PolyLine polyLine)
                {
                    AppendTransformedSegments(polyLine.GetCoordinates(), currentTransform, segments);
                }
                else if (obj is GeometryInstance instance)
                {
                    GeometryElement? symbolGeometry = instance.GetSymbolGeometry();
                    if (symbolGeometry != null)
                    {
                        Transform nestedTransform = currentTransform.Multiply(instance.Transform);
                        CollectGeometrySegments(symbolGeometry, nestedTransform, segments);
                    }
                    else
                    {
                        GeometryElement? instanceGeometry = instance.GetInstanceGeometry();
                        if (instanceGeometry != null)
                        {
                            CollectGeometrySegments(instanceGeometry, currentTransform, segments);
                        }
                    }
                }
                else if (obj is GeometryElement nestedElement)
                {
                    CollectGeometrySegments(nestedElement, currentTransform, segments);
                }
            }
        }

        private static void AppendTransformedSegments(
            IList<XYZ>? points,
            Transform currentTransform,
            List<PropertyLineSegment> segments)
        {
            if (points == null || points.Count < 2)
            {
                return;
            }

            XYZ prev = currentTransform.OfPoint(points[0]);
            for (int i = 1; i < points.Count; i++)
            {
                XYZ next = currentTransform.OfPoint(points[i]);
                segments.Add(new PropertyLineSegment(
                    new GeoPoint3D(prev.X, prev.Y, prev.Z),
                    new GeoPoint3D(next.X, next.Y, next.Z)));
                prev = next;
            }
        }

        private static long GetElementIdValue(ElementId id)
        {
#if REVIT2023
            return id.IntegerValue;
#else
            return id.Value;
#endif
        }
    }
}
