using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Revit
{
    [TestFixture]
    [RevitAdapterTest]
    public class ElementUtilPaintRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void PaintElementFaces_SingleSolidWall_PaintsEachFaceOnce()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);
                ElementId materialId = ElementId.InvalidElementId;
                Wall? wall = null;

                doc.ExecuteTransaction("Setup Wall and Material", FailurePipelines.ObserveOnly(), () =>
                {
                    materialId = Material.Create(doc, "PaintTest_WallMat");
                    wall = Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                });

                Assert.IsNotNull(wall);
                int expectedFaces = GetDirectFaces(wall!).Count;
                Assert.Greater(expectedFaces, 0, "Expected wall to have direct solid faces.");

                ElementFacePaintOutcome? outcome = null;
                doc.ExecuteTransaction("Paint Wall", FailurePipelines.ObserveOnly(), () =>
                {
                    outcome = ElementUtil.PaintElementFaces(wall!, materialId);
                });

                Assert.IsNotNull(outcome);
                Assert.IsTrue(outcome!.HasGeometry);
                Assert.AreEqual(expectedFaces, outcome.CollectedFaceCount);
                Assert.AreEqual(expectedFaces, outcome.AppliedFaceCount);

                foreach (Face face in GetDirectFaces(wall!))
                {
                    Assert.IsTrue(doc.IsPainted(wall!.Id, face), "Expected every direct wall face to be painted.");
                    Assert.AreEqual(materialId, doc.GetPaintedMaterial(wall.Id, face));
                }
            });
        }

        [Test]
        public void PaintElementFaces_MultiSolidDirectShape_PaintsEachFaceAtMostOnce()
        {
            WithRolledBackDocument(doc =>
            {
                ElementId materialId = ElementId.InvalidElementId;
                DirectShape? ds = null;

                doc.ExecuteTransaction("Setup Multi-Solid DirectShape", FailurePipelines.ObserveOnly(), () =>
                {
                    materialId = Material.Create(doc, "PaintTest_MultiSolidMat");
                    ds = CreateTwoSolidDirectShape(doc);
                });

                Assert.IsNotNull(ds);
                int solidCount = CountDirectSolids(ds!);
                Assert.GreaterOrEqual(solidCount, 2, "Test fixture DirectShape must contain at least 2 direct solids.");

                int expectedFaces = GetDirectFaces(ds!).Count;
                Assert.AreEqual(12, expectedFaces, "Expected 12 faces across two disjoint extruded boxes.");

                ElementFacePaintOutcome? outcome = null;
                doc.ExecuteTransaction("Paint Multi-Solid DirectShape", FailurePipelines.ObserveOnly(), () =>
                {
                    outcome = ElementUtil.PaintElementFaces(ds!, materialId);
                });

                Assert.IsNotNull(outcome);
                Assert.IsTrue(outcome!.HasGeometry);
                Assert.AreEqual(expectedFaces, outcome.CollectedFaceCount);
                Assert.AreEqual(expectedFaces, outcome.AppliedFaceCount, "Each direct face must be painted exactly once.");

                foreach (Face face in GetDirectFaces(ds!))
                {
                    Assert.IsTrue(doc.IsPainted(ds!.Id, face), "Expected every direct face to be painted.");
                    Assert.AreEqual(materialId, doc.GetPaintedMaterial(ds.Id, face));
                }
            });
        }

        [Test]
        public void RemovePaintElementFaces_MultiSolidDirectShape_RemovesPaintEachFaceAtMostOnce()
        {
            WithRolledBackDocument(doc =>
            {
                ElementId materialId = ElementId.InvalidElementId;
                DirectShape? ds = null;

                doc.ExecuteTransaction("Setup Multi-Solid DirectShape", FailurePipelines.ObserveOnly(), () =>
                {
                    materialId = Material.Create(doc, "RemovePaintTest_MultiSolidMat");
                    ds = CreateTwoSolidDirectShape(doc);
                });

                Assert.IsNotNull(ds);
                Assert.GreaterOrEqual(CountDirectSolids(ds!), 2, "Test fixture DirectShape must contain at least 2 direct solids.");

                doc.ExecuteTransaction("Paint Multi-Solid DirectShape", FailurePipelines.ObserveOnly(), () =>
                {
                    ElementUtil.PaintElementFaces(ds!, materialId);
                });

                int expectedFaces = GetDirectFaces(ds!).Count;
                Assert.AreEqual(12, expectedFaces, "Expected 12 faces across two disjoint extruded boxes.");
                foreach (Face face in GetDirectFaces(ds!))
                {
                    Assert.IsTrue(doc.IsPainted(ds!.Id, face), "Precondition failed: expected DirectShape faces to be painted.");
                }

                ElementFacePaintOutcome? outcome = null;
                doc.ExecuteTransaction("Remove Paint Multi-Solid DirectShape", FailurePipelines.ObserveOnly(), () =>
                {
                    outcome = ElementUtil.RemovePaintElementFaces(ds!);
                });

                Assert.IsNotNull(outcome);
                Assert.IsTrue(outcome!.HasGeometry);
                Assert.AreEqual(expectedFaces, outcome.CollectedFaceCount);
                Assert.AreEqual(expectedFaces, outcome.AppliedFaceCount, "Each direct face must be unpainted once.");

                foreach (Face face in GetDirectFaces(ds!))
                {
                    Assert.IsFalse(doc.IsPainted(ds!.Id, face), "Expected all painted faces on DirectShape to be removed.");
                }
            });
        }

        [Test]
        public void PaintElement_And_RemovePaintElement_NullGeometry_DoesNotThrow()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);
                ElementId materialId = ElementId.InvalidElementId;

                doc.ExecuteTransaction("Create Material for Null Geometry Test", FailurePipelines.ObserveOnly(), () =>
                {
                    materialId = Material.Create(doc, "PaintTest_NullGeoMat");
                });

                Assert.Throws<ArgumentNullException>(() => ElementUtil.PaintElementFaces(null!, materialId));
                Assert.Throws<ArgumentNullException>(() => ElementUtil.PaintElementFaces(level, null!));
                Assert.Throws<ArgumentNullException>(() => ElementUtil.RemovePaintElementFaces(null!));
                Assert.Throws<ArgumentNullException>(() => ElementUtil.PaintElement(null!, materialId));
                Assert.Throws<ArgumentNullException>(() => ElementUtil.PaintElement(level, null!));
                Assert.Throws<ArgumentNullException>(() => ElementUtil.RemovePaintElement(null!));

                using (Options op = new Options())
                {
                    Assert.IsNull(level.get_Geometry(op), "Precondition failed: Level should return null GeometryElement.");
                }

                doc.ExecuteTransaction("Paint and RemovePaint Null Geometry Level", FailurePipelines.ObserveOnly(), () =>
                {
                    ElementFacePaintOutcome paintOutcome = ElementUtil.PaintElementFaces(level, materialId);
                    Assert.IsFalse(paintOutcome.HasGeometry);
                    Assert.AreEqual(0, paintOutcome.CollectedFaceCount);
                    Assert.AreEqual(0, paintOutcome.AppliedFaceCount);

                    ElementFacePaintOutcome removeOutcome = ElementUtil.RemovePaintElementFaces(level);
                    Assert.IsFalse(removeOutcome.HasGeometry);
                    Assert.AreEqual(0, removeOutcome.CollectedFaceCount);
                    Assert.AreEqual(0, removeOutcome.AppliedFaceCount);

                    Assert.AreSame(level, ElementUtil.PaintElement(level, materialId));
                    Assert.AreSame(level, ElementUtil.RemovePaintElement(level));
                });
            });
        }

        private static Level FindFirstLevel(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .First();
        }

        private static DirectShape CreateTwoSolidDirectShape(Document doc)
        {
            Solid box1 = CreateExtrudedBox(0, 0, 5, 5, 4.0);
            Solid box2 = CreateExtrudedBox(20, 0, 25, 5, 4.0);

            DirectShape ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
            ds.SetShape(new GeometryObject[] { box1, box2 });
            doc.Regenerate();
            return ds;
        }

        private static Solid CreateExtrudedBox(double minX, double minY, double maxX, double maxY, double height)
        {
            var loop = new CurveLoop();
            var p0 = new XYZ(minX, minY, 0);
            var p1 = new XYZ(maxX, minY, 0);
            var p2 = new XYZ(maxX, maxY, 0);
            var p3 = new XYZ(minX, maxY, 0);
            loop.Append(Line.CreateBound(p0, p1));
            loop.Append(Line.CreateBound(p1, p2));
            loop.Append(Line.CreateBound(p2, p3));
            loop.Append(Line.CreateBound(p3, p0));

            return GeometryCreationUtilities.CreateExtrusionGeometry(
                new List<CurveLoop> { loop },
                XYZ.BasisZ,
                height);
        }

        private static int CountDirectSolids(Element element)
        {
            int count = 0;
            using (Options op = new Options())
            {
                GeometryElement? geoElem = element.get_Geometry(op);
                if (geoElem == null)
                {
                    return 0;
                }

                foreach (GeometryObject geo in geoElem)
                {
                    if (geo is Solid solid && solid.Faces.Size > 0)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        private static List<Face> GetDirectFaces(Element element)
        {
            var faces = new List<Face>();
            using (Options op = new Options())
            {
                GeometryElement? geoElem = element.get_Geometry(op);
                if (geoElem == null)
                {
                    return faces;
                }

                foreach (GeometryObject geo in geoElem)
                {
                    if (geo is Solid solid)
                    {
                        foreach (Face face in solid.Faces)
                        {
                            faces.Add(face);
                        }
                    }
                    else if (geo is Face face)
                    {
                        faces.Add(face);
                    }
                }
            }

            return faces;
        }
    }
}
