// THROWAWAY PROTOTYPE CODE FOR WAYFINDER #343 — DO NOT MERGE TO MAIN/DEVELOP
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Synthetic.Features.Prototype3DTilesSpike.Addin
{
    public sealed class PrototypeAnchorSpec
    {
        public double LatitudeDeg { get; set; }
        public double LongitudeDeg { get; set; }
        public double HeightEllipsoidMeters { get; set; }
        public double TrueNorthDeg { get; set; }
    }

    public sealed class PrototypeCameraPose
    {
        public double[] EyeEnu { get; set; } = new double[3];
        public double[] ForwardEnu { get; set; } = new double[3];
        public double[] UpEnu { get; set; } = new double[3];
        public double HfovDeg { get; set; } = 70.0;
        public double VfovDeg { get; set; } = 45.0;
    }

    /// <summary>
    /// Throwaway camera and coordinate bridge between Revit View3D and CesiumJS ENU meters.
    /// </summary>
    public static class PrototypeCameraBridge
    {
        private const double FeetToMeters = 0.3048;
        private const double MetersToFeet = 1.0 / 0.3048;

        private sealed class CameraProbeContext : IModelExportContext
        {
            public bool HasCamera { get; private set; }
            public double HfovDeg { get; private set; } = 70.0;
            public double VfovDeg { get; private set; } = 45.0;

            public bool Start() => true;
            public void Finish() { }
            public bool IsCanceled() => false;

            public RenderNodeAction OnViewBegin(ViewNode node)
            {
                CameraInfo cam = node.GetCameraInfo();
                if (cam != null && cam.IsPerspective && cam.TargetDistance > 1e-6)
                {
                    double hfovRad = 2.0 * Math.Atan((cam.HorizontalExtent * 0.5) / cam.TargetDistance);
                    double vfovRad = 2.0 * Math.Atan((cam.VerticalExtent * 0.5) / cam.TargetDistance);
                    HfovDeg = hfovRad * (180.0 / Math.PI);
                    VfovDeg = vfovRad * (180.0 / Math.PI);
                    HasCamera = true;
                }
                return RenderNodeAction.Skip;
            }

            public void OnViewEnd(ElementId elementId) { }
            public RenderNodeAction OnElementBegin(ElementId elementId) => RenderNodeAction.Skip;
            public void OnElementEnd(ElementId elementId) { }
            public RenderNodeAction OnInstanceBegin(InstanceNode node) => RenderNodeAction.Skip;
            public void OnInstanceEnd(InstanceNode node) { }
            public RenderNodeAction OnLinkBegin(LinkNode node) => RenderNodeAction.Skip;
            public void OnLinkEnd(LinkNode node) { }
            public RenderNodeAction OnFaceBegin(FaceNode node) => RenderNodeAction.Skip;
            public void OnFaceEnd(FaceNode node) { }
            public void OnLight(LightNode node) { }
            public void OnRPC(RPCNode node) { }
            public void OnMaterial(MaterialNode node) { }
            public void OnPolymesh(PolymeshTopology node) { }
            public RenderNodeAction OnCurve(CurveNode node) => RenderNodeAction.Skip;
            public RenderNodeAction OnPolyline(PolylineNode node) => RenderNodeAction.Skip;
            public void OnText(TextNode node) { }
            public void OnLineSegment(LineSegment segment) { }
            public void OnPolylineSegments(PolylineSegments segments) { }
            public RenderNodeAction OnPoint(PointNode node) => RenderNodeAction.Skip;
        }

        public static PrototypeAnchorSpec SeedAnchorFromRevit(Document doc)
        {
            SiteLocation site = doc.SiteLocation;
            double latDeg = site.Latitude * (180.0 / Math.PI);
            double lonDeg = site.Longitude * (180.0 / Math.PI);

            double trueNorthDeg = 0.0;
            try
            {
                ProjectPosition pos = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero);
                trueNorthDeg = pos.Angle * (180.0 / Math.PI);
            }
            catch
            {
                trueNorthDeg = 0.0;
            }

            // Default fallback if Revit has default Boston/zeroed site
            if (Math.Abs(latDeg) < 1e-6 && Math.Abs(lonDeg) < 1e-6)
            {
                latDeg = 40.7580;
                lonDeg = -73.9855;
            }

            return new PrototypeAnchorSpec
            {
                LatitudeDeg = latDeg,
                LongitudeDeg = lonDeg,
                HeightEllipsoidMeters = 0.0,
                TrueNorthDeg = trueNorthDeg
            };
        }

        public static PrototypeCameraPose ReadFromView3D(Document doc, View3D view, PrototypeAnchorSpec anchor)
        {
            var probe = new CameraProbeContext();
            using (var exporter = new CustomExporter(doc, probe))
            {
                exporter.IncludeGeometricObjects = false;
                exporter.ShouldStopOnError = false;
                exporter.Export(view);
            }

            ViewOrientation3D orient = view.GetOrientation();
            double angleRad = anchor.TrueNorthDeg * (Math.PI / 180.0);

            return new PrototypeCameraPose
            {
                EyeEnu = RotateZ(orient.EyePosition * FeetToMeters, angleRad),
                ForwardEnu = RotateZ(orient.ForwardDirection.Normalize(), angleRad),
                UpEnu = RotateZ(orient.UpDirection.Normalize(), angleRad),
                HfovDeg = probe.HasCamera ? probe.HfovDeg : 70.0,
                VfovDeg = probe.HasCamera ? probe.VfovDeg : 45.0
            };
        }

        public static View3D SaveToRevitView3D(
            UIDocument uidoc,
            View3D? targetView,
            PrototypeCameraPose pose,
            PrototypeAnchorSpec anchor,
            out string statusMessage)
        {
            Document doc = uidoc.Document;
            double invAngleRad = -anchor.TrueNorthDeg * (Math.PI / 180.0);

            XYZ eye = ToXyz(RotateZ(pose.EyeEnu, invAngleRad)) * MetersToFeet;
            XYZ fwd = ToXyz(RotateZ(pose.ForwardEnu, invAngleRad)).Normalize();
            XYZ up = ToXyz(RotateZ(pose.UpEnu, invAngleRad)).Normalize();

            // Orthonormalize
            XYZ right = fwd.CrossProduct(up).Normalize();
            up = right.CrossProduct(fwd).Normalize();

            View3D? viewToUpdate = targetView;
            bool createNew = viewToUpdate == null
                || !viewToUpdate.IsPerspective
                || viewToUpdate.IsLocked
                || !viewToUpdate.CanSaveOrientation();

            using (var tx = new Transaction(doc, "Prototype 3D Tiles Camera Round-Trip"))
            {
                tx.Start();

                if (createNew)
                {
                    ViewFamilyType? vft = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .FirstOrDefault(v => v.ViewFamily == ViewFamily.ThreeDimensional);

                    if (vft == null)
                    {
                        throw new InvalidOperationException("No ThreeDimensional ViewFamilyType found.");
                    }

                    viewToUpdate = View3D.CreatePerspective(doc, vft.Id);
                    viewToUpdate.Name = "Prototype_3DTiles_" + DateTime.Now.ToString("HHmmss");
                }

                viewToUpdate!.SetOrientation(new ViewOrientation3D(eye, up, fwd));

                // Sync symmetric perspective CropBox at near plane z = -0.1 ft
                const double nearFt = 0.1;
                const double farFt = 5000.0;
                double halfW = nearFt * Math.Tan((pose.HfovDeg * Math.PI / 180.0) * 0.5);
                double halfH = nearFt * Math.Tan((pose.VfovDeg * Math.PI / 180.0) * 0.5);

                BoundingBoxXYZ crop = viewToUpdate.CropBox;
                crop.Min = new XYZ(-halfW, -halfH, -farFt);
                crop.Max = new XYZ(halfW, halfH, -nearFt);
                viewToUpdate.CropBox = crop;
                viewToUpdate.CropBoxActive = true;

                if (viewToUpdate.CanSaveOrientation())
                {
                    viewToUpdate.SaveOrientation();
                }

                tx.Commit();
            }

            // CRITICAL: Call RequestViewChange ONLY after tx.Commit() when doc.IsModifiable == false
            uidoc.RequestViewChange(viewToUpdate!);
            statusMessage = createNew
                ? $"Created & activated '{viewToUpdate!.Name}'"
                : $"Updated & activated '{viewToUpdate!.Name}'";
            return viewToUpdate!;
        }

        private static double[] RotateZ(XYZ v, double angleRad)
        {
            double c = Math.Cos(angleRad);
            double s = Math.Sin(angleRad);
            return new[]
            {
                v.X * c - v.Y * s,
                v.X * s + v.Y * c,
                v.Z
            };
        }

        private static double[] RotateZ(double[] v, double angleRad)
        {
            double c = Math.Cos(angleRad);
            double s = Math.Sin(angleRad);
            return new[]
            {
                v[0] * c - v[1] * s,
                v[0] * s + v[1] * c,
                v[2]
            };
        }

        private static XYZ ToXyz(double[] v) => new XYZ(v[0], v[1], v[2]);
    }
}
