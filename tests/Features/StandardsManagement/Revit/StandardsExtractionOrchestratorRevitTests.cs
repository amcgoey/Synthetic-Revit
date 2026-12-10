using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using Synthetic.Features.StandardsManagement;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [RevitAdapterTest]
    public class StandardsExtractionOrchestratorRevitTests : RevitTemplateRollbackFixture
    {
        private Material CreateMaterial(Document doc, string name)
        {
            ElementId matId = Material.Create(doc, name);
            return (Material)doc.GetElement(matId);
        }

        [Test]
        public void Extract_DeepDependencyRetrieval_WallTypeAndMaterial()
        {
            WithRolledBackDocument(doc =>
            {
                Material testMaterial;
                WallType wallType;

                using (var t = new Transaction(doc, "Create Test Environment"))
                {
                    t.Start();
                    testMaterial = CreateMaterial(doc, "OrchestratorTestMaterial");

                    wallType = new FilteredElementCollector(doc)
                        .OfClass(typeof(WallType))
                        .Cast<WallType>()
                        .First();

                    // Assign material to compound structure of wall type
                    CompoundStructure cs = wallType.GetCompoundStructure();
                    if (cs != null)
                    {
                        var layers = cs.GetLayers();
                        if (layers.Count > 0)
                        {
                            layers[0].MaterialId = testMaterial.Id;
                            cs.SetLayers(layers);
                            wallType.SetCompoundStructure(cs);
                        }
                    }
                    t.Commit();
                }

                var identityService = new RevitIdentityService();
                var orchestrator = new StandardsExtractionOrchestrator(identityService);

                // Act: Extract starting ONLY with the WallType
                var rootElements = new List<Element> { wallType };
                var results = orchestrator.Extract(doc, rootElements, null, false);

                // Assert
                Assert.IsNotNull(results, "Extraction results should not be null.");

                // Find WallType POCO and Material POCO in the output list
                var wallTypePoco = results.OfType<HostObjTypeModel>().FirstOrDefault(w => w.Name == wallType.Name);
                var materialPoco = results.OfType<MaterialModel>().FirstOrDefault(m => m.Name == "OrchestratorTestMaterial");

                Assert.IsNotNull(wallTypePoco, "WallType POCO should be extracted.");
                Assert.IsNotNull(materialPoco, "Material POCO should be extracted as a nested dependency.");

                // Assert DependencyOrigin is set correctly
                Assert.AreEqual(wallType.Name, materialPoco!.DependencyOrigin,
                    "Material's DependencyOrigin should match the WallType's Name that pulled it in.");
            });
        }

        [Test]
        public void Extract_WhenViewReferencesSameNamedViewTemplateInTemplateMode_ExtractsTemplateWithoutCollision()
        {
            WithRolledBackDocument(doc =>
            {
                const string sharedName = "OrchestratorSharedViewName";
                ViewPlan liveView;
                Autodesk.Revit.DB.View templateView;

                using (var t = new Transaction(doc, "Create Same-Named View and ViewTemplate"))
                {
                    t.Start();
                    var vft = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(x => x.ViewFamily == ViewFamily.FloorPlan);
                    var level = new FilteredElementCollector(doc)
                        .OfClass(typeof(Level))
                        .Cast<Level>()
                        .First();

                    liveView = ViewPlan.Create(doc, vft.Id, level.Id);
                    liveView.Name = sharedName;

                    var seedForTemplate = ViewPlan.Create(doc, vft.Id, level.Id);
                    templateView = seedForTemplate.CreateViewTemplate();
                    templateView.Name = sharedName;
                    doc.Delete(seedForTemplate.Id);

                    liveView.ViewTemplateId = templateView.Id;
                    t.Commit();
                }

                var orchestrator = new StandardsExtractionOrchestrator(new RevitIdentityService());

                // Act: Extract starting ONLY with the live View in standards/template mode (UniqueIds stripped)
                var results = orchestrator.Extract(doc, new List<Element> { liveView }, null, isTemplate: true);

                var viewModels = results.OfType<ViewModel>().Where(v => v.Name == sharedName).ToList();
                Assert.IsTrue(viewModels.Any(v => !v.IsViewTemplate), "Live View POCO should be extracted.");
                var extractedTemplate = viewModels.FirstOrDefault(v => v.IsViewTemplate);
                Assert.IsNotNull(extractedTemplate, "Same-named View Template dependency should be extracted without colliding with the live View.");
                Assert.AreEqual(sharedName, extractedTemplate!.DependencyOrigin,
                    "Extracted View Template's DependencyOrigin should reference the parent View's Name.");
            });
        }
    }
}
