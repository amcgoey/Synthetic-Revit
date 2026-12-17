using System;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Zero-geometry <see cref="IModelExportContext"/> that reads <see cref="CameraInfo"/> inside
    /// <see cref="OnViewBegin"/> and immediately returns <see cref="RenderNodeAction.Skip"/> without
    /// traversing elements or calling <c>UIView.GetZoomCorners()</c>.
    /// </summary>
    public sealed class CameraProbeExportContext : IModelExportContext
    {
        public bool HasCameraInfo { get; private set; }
        public bool CameraInfoIsPerspective { get; private set; }
        public double HorizontalExtentFeet { get; private set; }
        public double VerticalExtentFeet { get; private set; }
        public double TargetDistanceFeet { get; private set; }
        public int GeometryCallbackCount { get; private set; }

        /// <summary>
        /// Probes <paramref name="view"/> for camera frustum metrics without exporting any geometry.
        /// </summary>
        public static ProbedCameraMetrics ProbeView(Document doc, View3D view)
        {
            return ProbeView(doc, view, out _);
        }

        /// <summary>
        /// Probes <paramref name="view"/> for camera frustum metrics without exporting any geometry,
        /// returning the probe context for diagnostic verification.
        /// </summary>
        public static ProbedCameraMetrics ProbeView(Document doc, View3D view, out CameraProbeExportContext probeContext)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (view == null) throw new ArgumentNullException(nameof(view));

            probeContext = new CameraProbeExportContext();

            using (var exporter = new CustomExporter(doc, probeContext))
            {
                exporter.IncludeGeometricObjects = false;
                exporter.ShouldStopOnError = false;
                exporter.Export(view);
            }

            bool hasActiveCropBox = view.CropBoxActive;
            double cropBoxWidthFeet = 0.0;
            double cropBoxHeightFeet = 0.0;
            if (hasActiveCropBox)
            {
                BoundingBoxXYZ? crop = view.CropBox;
                if (crop != null)
                {
                    cropBoxWidthFeet = Math.Abs(crop.Max.X - crop.Min.X);
                    cropBoxHeightFeet = Math.Abs(crop.Max.Y - crop.Min.Y);
                }
            }

            return CameraFovMath.ResolveProbedCameraMetrics(
                viewIsPerspective: view.IsPerspective,
                hasCameraInfo: probeContext.HasCameraInfo,
                cameraInfoIsPerspective: probeContext.CameraInfoIsPerspective,
                horizontalExtentFeet: probeContext.HorizontalExtentFeet,
                verticalExtentFeet: probeContext.VerticalExtentFeet,
                targetDistanceFeet: probeContext.TargetDistanceFeet,
                hasActiveCropBox: hasActiveCropBox,
                cropBoxWidthFeet: cropBoxWidthFeet,
                cropBoxHeightFeet: cropBoxHeightFeet);
        }

        public bool Start() => true;

        public void Finish() { }

        public bool IsCanceled() => false;

        public RenderNodeAction OnViewBegin(ViewNode node)
        {
            using (CameraInfo? cam = node.GetCameraInfo())
            {
                if (cam != null && cam.IsValidObject)
                {
                    HasCameraInfo = true;
                    CameraInfoIsPerspective = cam.IsPerspective;
                    HorizontalExtentFeet = cam.HorizontalExtent;
                    VerticalExtentFeet = cam.VerticalExtent;
                    TargetDistanceFeet = cam.TargetDistance;
                }
            }

            return RenderNodeAction.Skip;
        }

        public void OnViewEnd(ElementId elementId) { }

        public RenderNodeAction OnElementBegin(ElementId elementId)
        {
            GeometryCallbackCount++;
            return RenderNodeAction.Skip;
        }

        public void OnElementEnd(ElementId elementId) { }

        public RenderNodeAction OnInstanceBegin(InstanceNode node)
        {
            GeometryCallbackCount++;
            return RenderNodeAction.Skip;
        }

        public void OnInstanceEnd(InstanceNode node) { }

        public RenderNodeAction OnLinkBegin(LinkNode node)
        {
            GeometryCallbackCount++;
            return RenderNodeAction.Skip;
        }

        public void OnLinkEnd(LinkNode node) { }

        public RenderNodeAction OnFaceBegin(FaceNode node)
        {
            GeometryCallbackCount++;
            return RenderNodeAction.Skip;
        }

        public void OnFaceEnd(FaceNode node) { }

        public void OnLight(LightNode node) { }

        public void OnRPC(RPCNode node) { }

        public RenderNodeAction OnCurve(CurveNode node) => RenderNodeAction.Skip;

        public RenderNodeAction OnPolyline(PolylineNode node) => RenderNodeAction.Skip;

        public void OnText(TextNode node) { }

        public void OnLineSegment(LineSegment segment) { }

        public void OnPolylineSegments(PolylineSegments segments) { }

        public RenderNodeAction OnPoint(PointNode node) => RenderNodeAction.Skip;

        public void OnMaterial(MaterialNode node) { }

        public void OnPolymesh(PolymeshTopology node)
        {
            GeometryCallbackCount++;
        }
    }
}
