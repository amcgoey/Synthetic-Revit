using System;
using System.Collections.Generic;
using System.Threading;
using Autodesk.Revit.DB;

namespace Synthetic.Features.TilesViewer
{
    /// <summary>
    /// Streams visible Revit <see cref="View3D"/> geometry, <c>SectionBox</c> clipping, and loaded links
    /// into <see cref="GlbWriter"/> relative to Revit <c>InternalOrigin</c>.
    /// </summary>
    public sealed class RevitGlbExportContext : IModelExportContext
    {
        private const int PresentationLevelOfDetail = 8;

        private readonly GlbWriter _writer = new GlbWriter();
        private readonly IRevitMaterialExtractor _materialExtractor;
        private readonly CancellationToken _cancellationToken;
        private readonly Stack<GlbTransform> _transformStack = new Stack<GlbTransform>();
        private GlbMaterial _currentMaterial = GlbMaterial.DefaultFallback;

        public RevitGlbExportContext(
            CancellationToken cancellationToken = default,
            IRevitMaterialExtractor? materialExtractor = null)
        {
            _cancellationToken = cancellationToken;
            _materialExtractor = materialExtractor ?? new ShadedRevitMaterialExtractor();
            _transformStack.Push(GlbTransform.Identity);
        }

        /// <summary>
        /// Exports a <see cref="View3D"/> into a glTF 2.0 binary payload.
        /// </summary>
        public static GlbExportResult ExportView(
            Document doc,
            View3D? view,
            CancellationToken cancellationToken = default,
            IRevitMaterialExtractor? materialExtractor = null)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return GlbExportResult.Canceled();
            }

            if (view == null || !view.IsValidObject || view.IsTemplate)
            {
                return GlbExportResult.ViewNotFound();
            }

            var context = new RevitGlbExportContext(cancellationToken, materialExtractor);
            using (var exporter = new CustomExporter(doc, context))
            {
                exporter.IncludeGeometricObjects = false;
                exporter.ShouldStopOnError = false;
                exporter.Export(view);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return GlbExportResult.Canceled();
            }

            return context._writer.Build();
        }

        public bool Start() => !_cancellationToken.IsCancellationRequested;

        public void Finish() { }

        public bool IsCanceled() => _cancellationToken.IsCancellationRequested;

        public RenderNodeAction OnViewBegin(ViewNode node)
        {
            if (_cancellationToken.IsCancellationRequested)
            {
                return RenderNodeAction.Skip;
            }

            node.LevelOfDetail = PresentationLevelOfDetail;
            return RenderNodeAction.Proceed;
        }

        public void OnViewEnd(ElementId elementId) { }

        public RenderNodeAction OnElementBegin(ElementId elementId) =>
            _cancellationToken.IsCancellationRequested ? RenderNodeAction.Skip : RenderNodeAction.Proceed;

        public void OnElementEnd(ElementId elementId) { }

        public RenderNodeAction OnInstanceBegin(InstanceNode node)
        {
            _transformStack.Push(_transformStack.Peek().Multiply(ToGlbTransform(node.GetTransform())));
            return RenderNodeAction.Proceed;
        }

        public void OnInstanceEnd(InstanceNode node)
        {
            if (_transformStack.Count > 1)
            {
                _transformStack.Pop();
            }
        }

        public RenderNodeAction OnLinkBegin(LinkNode node)
        {
            _transformStack.Push(_transformStack.Peek().Multiply(ToGlbTransform(node.GetTransform())));
            return RenderNodeAction.Proceed;
        }

        public void OnLinkEnd(LinkNode node)
        {
            if (_transformStack.Count > 1)
            {
                _transformStack.Pop();
            }
        }

        public RenderNodeAction OnFaceBegin(FaceNode node) => RenderNodeAction.Proceed;

        public void OnFaceEnd(FaceNode node) { }

        public void OnLight(LightNode node) { }

        public void OnRPC(RPCNode node) { }

        public RenderNodeAction OnCurve(CurveNode node) => RenderNodeAction.Skip;

        public RenderNodeAction OnPolyline(PolylineNode node) => RenderNodeAction.Skip;

        public void OnText(TextNode node) { }

        public void OnLineSegment(LineSegment segment) { }

        public void OnPolylineSegments(PolylineSegments segments) { }

        public RenderNodeAction OnPoint(PointNode node) => RenderNodeAction.Skip;

        public void OnMaterial(MaterialNode node)
        {
            if (_cancellationToken.IsCancellationRequested)
            {
                return;
            }

#if REVIT2023
            long materialId = node.MaterialId.IntegerValue;
#else
            long materialId = node.MaterialId.Value;
#endif
            Autodesk.Revit.DB.Color color = node.Color;
            bool hasValidColor = color != null && color.IsValid;
            var sample = new RevitMaterialSample(
                materialId,
                hasValidColor,
                hasValidColor ? color!.Red : (byte)0,
                hasValidColor ? color!.Green : (byte)0,
                hasValidColor ? color!.Blue : (byte)0,
                node.Transparency,
                node.Smoothness);

            _currentMaterial = _materialExtractor.Extract(sample);
        }

        public void OnPolymesh(PolymeshTopology node)
        {
            if (_cancellationToken.IsCancellationRequested)
            {
                return;
            }

            IList<XYZ> points = node.GetPoints();
            IList<PolymeshFacet> facets = node.GetFacets();
            if (points == null || facets == null || points.Count == 0 || facets.Count == 0)
            {
                return;
            }

            var glbPoints = new GlbVec3[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                XYZ p = points[i];
                glbPoints[i] = new GlbVec3(p.X, p.Y, p.Z);
            }

            var glbTris = new GlbTriangle[facets.Count];
            for (int f = 0; f < facets.Count; f++)
            {
                PolymeshFacet facet = facets[f];
                glbTris[f] = new GlbTriangle(facet.V1, facet.V2, facet.V3);
            }

            IList<XYZ> normals = node.GetNormals();
            GlbVec3[]? glbNormals = null;
            if (normals != null && normals.Count > 0)
            {
                glbNormals = new GlbVec3[normals.Count];
                for (int i = 0; i < normals.Count; i++)
                {
                    XYZ n = normals[i];
                    glbNormals[i] = new GlbVec3(n.X, n.Y, n.Z);
                }
            }

            _writer.AddPolymesh(
                glbPoints,
                glbTris,
                glbNormals,
                MapNormalDistribution(node.DistributionOfNormals),
                _transformStack.Peek(),
                _currentMaterial);
        }

        private static GlbNormalDistribution MapNormalDistribution(DistributionOfNormals distribution)
        {
            switch (distribution)
            {
                case DistributionOfNormals.AtEachPoint:
                    return GlbNormalDistribution.AtEachPoint;
                case DistributionOfNormals.OnEachFacet:
                    return GlbNormalDistribution.OnEachFacet;
                default:
                    return GlbNormalDistribution.OnePerFace;
            }
        }

        private static GlbTransform ToGlbTransform(Transform t)
        {
            XYZ bx = t.BasisX;
            XYZ by = t.BasisY;
            XYZ bz = t.BasisZ;
            XYZ o = t.Origin;

            return new GlbTransform(
                bx.X, by.X, bz.X, o.X,
                bx.Y, by.Y, bz.Y, o.Y,
                bx.Z, by.Z, bz.Z, o.Z);
        }
    }
}
