using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class ViewTemplateFactoryRevitTests : RevitIsolatedDocumentFixture
    {
        private static ElementId GetBuiltInCategoryId(BuiltInCategory bic)
        {
#if REVIT2023
            return new ElementId((int)bic);
#else
            return new ElementId((long)bic);
#endif
        }

        private static ViewFamilyType GetRequiredViewFamilyType(Document doc, ViewFamily family)
        {
            ViewFamilyType? vft = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == family);

            Assert.IsNotNull(vft, $"Document must contain a ViewFamilyType for {family}.");
            return vft!;
        }

        private static List<View> CreateAllElevenTemplateTypes(Document doc, string prefix)
        {
            var created = new List<View>();

            using (var tx = new Transaction(doc, "Create All 11 View Template Types"))
            {
                tx.Start();

                Level level = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .FirstOrDefault() ?? Level.Create(doc, 0.0);

                AreaScheme areaScheme = new FilteredElementCollector(doc)
                    .OfClass(typeof(AreaScheme))
                    .Cast<AreaScheme>()
                    .FirstOrDefault() ?? throw new InvalidOperationException("No AreaScheme found in document.");

                ViewFamilyType floorVft = GetRequiredViewFamilyType(doc, ViewFamily.FloorPlan);
                ViewFamilyType ceilingVft = GetRequiredViewFamilyType(doc, ViewFamily.CeilingPlan);
                ViewFamilyType structuralVft = GetRequiredViewFamilyType(doc, ViewFamily.StructuralPlan);
                ViewFamilyType sectionVft = GetRequiredViewFamilyType(doc, ViewFamily.Section);
                ViewFamilyType elevationVft = GetRequiredViewFamilyType(doc, ViewFamily.Elevation);
                ViewFamilyType detailVft = GetRequiredViewFamilyType(doc, ViewFamily.Detail);
                ViewFamilyType draftingVft = GetRequiredViewFamilyType(doc, ViewFamily.Drafting);
                ViewFamilyType threeDVft = GetRequiredViewFamilyType(doc, ViewFamily.ThreeDimensional);

                ViewPlan floorSrc = ViewPlan.Create(doc, floorVft.Id, level.Id);
                View floorTpl = floorSrc.CreateViewTemplate();
                floorTpl.Name = $"{prefix}_FloorPlan";
                created.Add(floorTpl);

                ViewPlan ceilingSrc = ViewPlan.Create(doc, ceilingVft.Id, level.Id);
                View ceilingTpl = ceilingSrc.CreateViewTemplate();
                ceilingTpl.Name = $"{prefix}_CeilingPlan";
                created.Add(ceilingTpl);

                ViewPlan engSrc = ViewPlan.Create(doc, structuralVft.Id, level.Id);
                View engTpl = engSrc.CreateViewTemplate();
                engTpl.Name = $"{prefix}_EngineeringPlan";
                created.Add(engTpl);

                ViewPlan areaSrc = ViewPlan.CreateAreaPlan(doc, areaScheme.Id, level.Id);
                View areaTpl = areaSrc.CreateViewTemplate();
                areaTpl.Name = $"{prefix}_AreaPlan";
                created.Add(areaTpl);

                var box = new BoundingBoxXYZ { Min = new XYZ(-10, -10, -10), Max = new XYZ(10, 10, 10) };

                ViewSection sectionSrc = ViewSection.CreateSection(doc, sectionVft.Id, box);
                View sectionTpl = sectionSrc.CreateViewTemplate();
                sectionTpl.Name = $"{prefix}_Section";
                created.Add(sectionTpl);

                ElevationMarker marker = ElevationMarker.CreateElevationMarker(doc, elevationVft.Id, XYZ.Zero, 100);
                ViewSection elevSrc = marker.CreateElevation(doc, floorSrc.Id, 0);
                View elevTpl = elevSrc.CreateViewTemplate();
                elevTpl.Name = $"{prefix}_Elevation";
                created.Add(elevTpl);

                ViewSection detailSrc = ViewSection.CreateDetail(doc, detailVft.Id, box);
                View detailTpl = detailSrc.CreateViewTemplate();
                detailTpl.Name = $"{prefix}_Detail";
                created.Add(detailTpl);

                ViewDrafting draftingSrc = ViewDrafting.Create(doc, draftingVft.Id);
                View draftingTpl = draftingSrc.CreateViewTemplate();
                draftingTpl.Name = $"{prefix}_DraftingView";
                created.Add(draftingTpl);

                View3D isoSrc = View3D.CreateIsometric(doc, threeDVft.Id);
                isoSrc.IsSectionBoxActive = true;
                View3D isoTpl = (View3D)isoSrc.CreateViewTemplate();
                isoTpl.Name = $"{prefix}_ThreeD_Isometric";
                created.Add(isoTpl);

                View3D perspSrc = View3D.CreatePerspective(doc, threeDVft.Id);
                View3D perspTpl = (View3D)perspSrc.CreateViewTemplate();
                perspTpl.Name = $"{prefix}_ThreeD_Perspective";
                created.Add(perspTpl);

                ViewSchedule schedSrc = ViewSchedule.CreateSchedule(doc, GetBuiltInCategoryId(BuiltInCategory.OST_Walls));
                View schedTpl = schedSrc.CreateViewTemplate();
                schedTpl.Name = $"{prefix}_Schedule";
                created.Add(schedTpl);

                tx.Commit();
            }

            return created;
        }

        [Test]
        public void ToRevit_AllElevenViewTemplateTypes_TwoDocZeroSeed_RoundTripCleanly()
        {
            Document docA = NewTrackedProjectDocument(UnitSystem.Metric);
            Document docB = NewTrackedProjectDocument(UnitSystem.Metric);

            string prefix = "T326_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            List<View> templatesA = CreateAllElevenTemplateTypes(docA, prefix);
            var expectedNames = new HashSet<string>(templatesA.Select(t => t.Name), StringComparer.Ordinal);

            // Clear all templates, non-browser/system views, and elevation markers in docB for true zero-seed creation
            using (var txClean = new Transaction(docB, "Clear Views and Markers in DocB"))
            {
                txClean.Start();

                var allViewIds = new FilteredElementCollector(docB)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .Where(v => v.ViewType != ViewType.ProjectBrowser && v.ViewType != ViewType.SystemBrowser && v.ViewType != ViewType.Internal)
                    .Select(v => v.Id)
                    .ToList();
                if (allViewIds.Count > 0)
                {
                    docB.Delete(allViewIds);
                }

                var markerIds = new FilteredElementCollector(docB)
                    .OfClass(typeof(ElevationMarker))
                    .Select(m => m.Id)
                    .ToList();
                if (markerIds.Count > 0)
                {
                    docB.Delete(markerIds);
                }

                txClean.Commit();
            }

            var engine = new StandardSerializationEngine();

            // Verify StandardTypeRegistry harvests all 11 templates (including View3D Isometric and Perspective)
            var collectedElementsA = StandardTypeRegistry.GatherRootElements(docA, new[] { "View Templates" });
            var allHarvestedA = engine.ByRevit(collectedElementsA, docA, isTemplate: true)
                .OfType<ViewModel>()
                .Where(v => expectedNames.Contains(v.Name))
                .ToList();
            Assert.AreEqual(11, allHarvestedA.Count, "All 11 View Template types must be harvested by View Templates collector.");

            string json = StandardSerializationEngine.ToJson(allHarvestedA);
            var rehydrated = StandardSerializationEngine.FromJson(json).ToList();
            Assert.AreEqual(11, rehydrated.Count);

            var results = engine.ToRevit(rehydrated, docB).ToList();
            Assert.AreEqual(11, results.Count);

            foreach (var res in results)
            {
                string? name = (res.Model as ElementModel)?.Name;
                Assert.IsTrue(res.Success, $"Template '{name}' failed: {res.Message}");
                Assert.AreEqual("Created", res.Action, $"Template '{name}' should be Created in zero-seed docB.");
            }

            // Verify all 11 templates exist in docB with exact ViewType and zero leaked markers/temp views
            var docBTemplates = new FilteredElementCollector(docB)
                .OfClass(typeof(View))
                .Cast<View>()
                .Where(v => v.IsTemplate && expectedNames.Contains(v.Name))
                .ToDictionary(v => v.Name, StringComparer.Ordinal);

            var docATemplates = templatesA.ToDictionary(v => v.Name, StringComparer.Ordinal);
            Assert.AreEqual(11, docBTemplates.Count, "All 11 templates must exist in docB.");
            Assert.AreEqual(docATemplates[$"{prefix}_FloorPlan"].ViewType, docBTemplates[$"{prefix}_FloorPlan"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_CeilingPlan"].ViewType, docBTemplates[$"{prefix}_CeilingPlan"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_EngineeringPlan"].ViewType, docBTemplates[$"{prefix}_EngineeringPlan"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_AreaPlan"].ViewType, docBTemplates[$"{prefix}_AreaPlan"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_Section"].ViewType, docBTemplates[$"{prefix}_Section"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_Elevation"].ViewType, docBTemplates[$"{prefix}_Elevation"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_Detail"].ViewType, docBTemplates[$"{prefix}_Detail"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_DraftingView"].ViewType, docBTemplates[$"{prefix}_DraftingView"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_ThreeD_Isometric"].ViewType, docBTemplates[$"{prefix}_ThreeD_Isometric"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_ThreeD_Perspective"].ViewType, docBTemplates[$"{prefix}_ThreeD_Perspective"].ViewType);
            Assert.AreEqual(docATemplates[$"{prefix}_Schedule"].ViewType, docBTemplates[$"{prefix}_Schedule"].ViewType);

            var isoB = docBTemplates[$"{prefix}_ThreeD_Isometric"] as View3D;
            var perspB = docBTemplates[$"{prefix}_ThreeD_Perspective"] as View3D;
            Assert.IsNotNull(isoB);
            Assert.IsNotNull(perspB);
            Assert.IsTrue(isoB!.IsTemplate);
            Assert.IsTrue(perspB!.IsTemplate);

            int remainingMarkers = new FilteredElementCollector(docB).OfClass(typeof(ElevationMarker)).GetElementCount();
            Assert.AreEqual(0, remainingMarkers, "Elevation template seed-and-clean must leave zero orphaned ElevationMarker elements.");

            int remainingTempViews = new FilteredElementCollector(docB)
                .OfClass(typeof(View))
                .Cast<View>()
                .Count(v => !v.IsTemplate && v.ViewType != ViewType.ProjectBrowser && v.ViewType != ViewType.SystemBrowser && v.ViewType != ViewType.Internal);
            Assert.AreEqual(0, remainingTempViews, "Seed-and-clean must leave zero temporary non-template views behind.");
        }

        [Test]
        public void View3D_TemplateAndLiveView_RespectsTemplateOnlyApiGuardsAndThreeDSettings()
        {
            Document docA = NewTrackedProjectDocument(UnitSystem.Metric);
            Document docB = NewTrackedProjectDocument(UnitSystem.Metric);

            View3D isoTemplateA;
            View3D perspTemplateA;
            using (var tx = new Transaction(docA, "Create 3D Templates"))
            {
                tx.Start();
                ViewFamilyType threeDVft = GetRequiredViewFamilyType(docA, ViewFamily.ThreeDimensional);
                View3D isoView = View3D.CreateIsometric(docA, threeDVft.Id);
                isoView.IsSectionBoxActive = true;
                isoTemplateA = (View3D)isoView.CreateViewTemplate();
                isoTemplateA.Name = "T326_Guard_Iso";

                View3D perspView = View3D.CreatePerspective(docA, threeDVft.Id);
                perspTemplateA = (View3D)perspView.CreateViewTemplate();
                perspTemplateA.Name = "T326_Guard_Persp";
                tx.Commit();
            }

            var engine = new StandardSerializationEngine();
            var models = engine.ByRevit(new Element[] { isoTemplateA, perspTemplateA }, docA, isTemplate: true).OfType<ViewModel>().ToList();
            Assert.AreEqual(2, models.Count, "Warnings: " + string.Join(" | ", SerializationResultModel.CurrentThreadWarnings));

            var isoModel = models.First(m => m.Name == "T326_Guard_Iso");
            Assert.IsNotNull(isoModel.ThreeDSettings);
            Assert.IsNull(isoModel.ThreeDSettings!.SectionBox, "View3D templates must not call GetSectionBox().");

            var perspModel = models.First(m => m.Name == "T326_Guard_Persp");
            Assert.IsNotNull(perspModel.ThreeDSettings);
            Assert.IsNull(perspModel.ThreeDSettings!.SectionBox);

            var rehydrated = StandardSerializationEngine.FromJson(StandardSerializationEngine.ToJson(models)).ToList();
            var results = engine.ToRevit(rehydrated, docB).ToList();
            Assert.AreEqual(2, results.Count);
            foreach (var r in results)
            {
                Assert.IsTrue(r.Success, $"3D template '{(r.Model as ElementModel)?.Name}' failed: {r.Message}");
            }

            // Also verify live non-template View3D Isometric & Perspective ThreeDSettings extraction/injection
            View3D liveIsoA;
            View3D livePerspA;
            using (var tx = new Transaction(docA, "Create Live 3D Views"))
            {
                tx.Start();
                ViewFamilyType threeDVft = GetRequiredViewFamilyType(docA, ViewFamily.ThreeDimensional);
                liveIsoA = View3D.CreateIsometric(docA, threeDVft.Id);
                liveIsoA.IsSectionBoxActive = true;
                liveIsoA.SetSectionBox(new BoundingBoxXYZ { Min = new XYZ(-5, -5, -5), Max = new XYZ(5, 5, 5) });
                liveIsoA.SaveOrientationAndLock();

                livePerspA = View3D.CreatePerspective(docA, threeDVft.Id);
                tx.Commit();
            }

            var liveModels = engine.ByRevit(new Element[] { liveIsoA, livePerspA }, docA, isTemplate: false).OfType<ViewModel>().ToList();
            Assert.AreEqual(2, liveModels.Count);

            var liveIsoModel = liveModels.First(m => m.Id == (
#if REVIT2023
                (long)liveIsoA.Id.IntegerValue
#else
                liveIsoA.Id.Value
#endif
            ));
            Assert.IsNotNull(liveIsoModel.ThreeDSettings);
            Assert.IsFalse(liveIsoModel.ThreeDSettings!.IsPerspective);
            Assert.IsTrue(liveIsoModel.ThreeDSettings.IsLocked);
            Assert.IsTrue(liveIsoModel.ThreeDSettings.IsSectionBoxActive);
            Assert.IsNotNull(liveIsoModel.ThreeDSettings.SectionBox);

            var livePerspModel = liveModels.First(m => m.Id == (
#if REVIT2023
                (long)livePerspA.Id.IntegerValue
#else
                livePerspA.Id.Value
#endif
            ));
            Assert.IsNotNull(livePerspModel.ThreeDSettings);
            Assert.IsTrue(livePerspModel.ThreeDSettings!.IsPerspective);
            Assert.IsFalse(livePerspModel.ThreeDSettings.IsLocked);
            Assert.IsNull(livePerspModel.ThreeDSettings.SectionBox, "Perspective View3D must not call GetSectionBox().");
        }
    }
}
