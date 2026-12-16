using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class RevitGlbExportContextRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ExportView_WithHostWall_ReturnsSuccessAndValidGlb()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D view3d = CreateWallAndView3D(doc, 0, 0, 20, 0);

            GlbExportResult result = RevitGlbExportContext.ExportView(doc, view3d);

            Assert.AreEqual(GlbExportStatus.Success, result.Status);
            Assert.Greater(result.TriangleCount, 0);
            Assert.Greater(result.VertexCount, 0);
            Assert.GreaterOrEqual(result.MaterialCount, 1);
            Assert.Greater(result.GlbBytes.Length, 20);
            Assert.AreEqual(0x46546C67u, BitConverter.ToUInt32(result.GlbBytes, 0));
            Assert.AreEqual(2u, BitConverter.ToUInt32(result.GlbBytes, 4));
        }

        [Test]
        public void ExportView_WithSectionBox_ClipsGeometryToSectionBounds()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D view3d = CreateWallAndView3D(doc, 0, 0, 20, 0);

            doc.ExecuteTransaction("Apply SectionBox", FailurePipelines.ObserveOnly(), () =>
            {
                var box = new BoundingBoxXYZ
                {
                    Min = new XYZ(-5, -5, -1),
                    Max = new XYZ(10, 5, 20)
                };
                view3d.SetSectionBox(box);
                view3d.IsSectionBoxActive = true;
            });

            GlbExportResult clipped = RevitGlbExportContext.ExportView(doc, view3d);
            Assert.AreEqual(GlbExportStatus.Success, clipped.Status);

            float maxGlTfX = ReadMaxPositionX(clipped.GlbBytes);
            Assert.LessOrEqual(maxGlTfX, 10.0f * 0.3048f + 0.05f);
        }

        [Test]
        public void ExportView_WithLinkedModel_BakesLinkNodeTransform()
        {
            string linkPath = GetTempFilePath("TilesViewerLink.rvt");
            Document linkDoc = NewTrackedProjectDocument(UnitSystem.Imperial);
            CreateWallAndView3D(linkDoc, 0, 0, 10, 0);
            linkDoc.SaveAs(linkPath);
            linkDoc.Close(false);

            Document hostDoc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D hostView = null!;

            hostDoc.ExecuteTransaction("Load And Move Link", FailurePipelines.ObserveOnly(), () =>
            {
                Level level = GetFirstLevel(hostDoc);
                hostView = CreateIsometricView3D(hostDoc);

                ModelPath mp = ModelPathUtils.ConvertUserVisiblePathToModelPath(linkPath);
                LinkLoadResult load = RevitLinkType.Create(hostDoc, mp, new RevitLinkOptions(false));
                RevitLinkInstance linkInstance = RevitLinkInstance.Create(hostDoc, load.ElementId);
                ElementTransformUtils.MoveElement(hostDoc, linkInstance.Id, new XYZ(100, 0, 0));
            });

            GlbExportResult result = RevitGlbExportContext.ExportView(hostDoc, hostView);

            Assert.AreEqual(GlbExportStatus.Success, result.Status);
            Assert.Greater(result.TriangleCount, 0);
            float minGlTfX = ReadMinPositionX(result.GlbBytes);
            Assert.GreaterOrEqual(minGlTfX, 99.0f * 0.3048f);
        }

        [Test]
        public void ExportView_WhenCanceledOrViewNull_ReturnsExpectedStatus()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                GlbExportResult canceled = RevitGlbExportContext.ExportView(doc, null, cts.Token);
                Assert.AreEqual(GlbExportStatus.Canceled, canceled.Status);
            }

            GlbExportResult notFound = RevitGlbExportContext.ExportView(doc, null);
            Assert.AreEqual(GlbExportStatus.ViewNotFound, notFound.Status);
        }

        private static View3D CreateWallAndView3D(Document doc, double x1, double y1, double x2, double y2)
        {
            View3D view3d = null!;
            doc.ExecuteTransaction("Create Wall And View3D", FailurePipelines.ObserveOnly(), () =>
            {
                Level level = GetFirstLevel(doc);
                Line line = Line.CreateBound(new XYZ(x1, y1, 0), new XYZ(x2, y2, 0));
                Wall.Create(doc, line, level.Id, false);
                view3d = CreateIsometricView3D(doc);
            });
            return view3d;
        }

        private static Level GetFirstLevel(Document doc) =>
            new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .First();

        private static View3D CreateIsometricView3D(Document doc)
        {
            ViewFamilyType viewFamilyType = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .First(vft => vft.ViewFamily == ViewFamily.ThreeDimensional);
            return View3D.CreateIsometric(doc, viewFamilyType.Id);
        }

        private static float ReadMaxPositionX(byte[] glbBytes) => ReadPositionBoundX(glbBytes, "max");
        private static float ReadMinPositionX(byte[] glbBytes) => ReadPositionBoundX(glbBytes, "min");

        private static float ReadPositionBoundX(byte[] glbBytes, string boundKey)
        {
            using (var ms = new MemoryStream(glbBytes))
            using (var br = new BinaryReader(ms))
            {
                br.ReadUInt32(); // magic
                br.ReadUInt32(); // version
                br.ReadUInt32(); // length
                uint jsonLen = br.ReadUInt32();
                br.ReadUInt32(); // JSON
                byte[] jsonBytes = br.ReadBytes((int)jsonLen);
                JObject json = JObject.Parse(Encoding.UTF8.GetString(jsonBytes));
                JArray primitives = (JArray)json["meshes"]![0]!["primitives"]!;
                float result = boundKey == "max" ? float.MinValue : float.MaxValue;
                foreach (JToken prim in primitives)
                {
                    int posAcc = prim["attributes"]!["POSITION"]!.Value<int>();
                    float val = json["accessors"]![posAcc]![boundKey]![0]!.Value<float>();
                    result = boundKey == "max" ? Math.Max(result, val) : Math.Min(result, val);
                }
                return result;
            }
        }
    }
}
