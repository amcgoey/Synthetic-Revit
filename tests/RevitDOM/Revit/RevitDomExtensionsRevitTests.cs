using System;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class RevitDomExtensionsRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ToModel_Material_DecoupledIdentityService_MapsCorrectly()
        {
            WithRolledBackDocument(doc =>
            {
                Material? material = null;
                using (Transaction trans = new Transaction(doc, "Create Material"))
                {
                    trans.Start();
                    var materialId = Material.Create(doc, "ConcreteTestMaterial");
                    material = (Material)doc.GetElement(materialId);
                    
                    // Modify some properties
                    material.Color = new Color(120, 150, 180);
                    trans.Commit();
                }

                Assert.IsNotNull(material);
                
                var identityService = new RevitIdentityService();

                // Act
                var model = material.ToModel(doc, false, identityService);

                // Assert
                Assert.IsNotNull(model);
                Assert.AreEqual("ConcreteTestMaterial", model.Name);
                Assert.AreEqual(120, model.Color.Red);
                Assert.AreEqual(150, model.Color.Green);
                Assert.AreEqual(180, model.Color.Blue);
            });
        }

        [Test]
        public void ToModel_PlanViewRange_MapsOffsetsAndLevelIds()
        {
            WithRolledBackDocument(doc =>
            {
                var viewPlan = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewPlan))
                    .Cast<ViewPlan>()
                    .FirstOrDefault(v => !v.IsTemplate);

                Assert.IsNotNull(viewPlan, "A plan view should exist in the project.");
                PlanViewRange viewRange = viewPlan.GetViewRange();

                // Act
                var model = viewRange.ToModel(doc);

                // Assert
                Assert.IsNotNull(model);
                
                // Assert that the coordinates are mapped
                Assert.IsNotNull(model.TopLevelId);
                Assert.IsNotNull(model.CutPlaneLevelId);
                Assert.IsNotNull(model.BottomLevelId);
                Assert.IsNotNull(model.ViewDepthLevelId);
            });
        }

        [Test]
        public void ToModel_PlanViewRange_PropagatesIsTemplateAndIdentityService()
        {
            WithRolledBackDocument(doc =>
            {
                var viewPlan = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewPlan))
                    .Cast<ViewPlan>()
                    .FirstOrDefault(v => !v.IsTemplate);

                Assert.IsNotNull(viewPlan);
                PlanViewRange viewRange = viewPlan!.GetViewRange();

                var model = viewRange.ToModel(doc, isTemplate: true, identityService: new RevitIdentityService());

                Assert.IsNotNull(model);
                Assert.IsNotNull(model.CutPlaneLevelId);
                Assert.IsTrue(model.CutPlaneLevelId!.IsTemplate, "PlanViewRange.ToModel must propagate isTemplate to level ElementIdModels.");
            });
        }

        [Test]
        public void ToModel_ParameterFilterElement_PropagatesIsTemplateViaBothDirectAndElementOverloads()
        {
            WithRolledBackDocument(doc =>
            {
                ParameterFilterElement? filterElem = null;
                using (var t = new Transaction(doc, "Create Filter For ToModel"))
                {
                    t.Start();
                    var wallCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                    filterElem = ParameterFilterElement.Create(doc, "PropagateTemplate_Filter", new[] { wallCat.Id });
                    ElementId commentsId = BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS.ToElementId();
#if REVIT2023
                    FilterRule rule = ParameterFilterRuleFactory.CreateContainsRule(commentsId, "test", true);
#else
                    FilterRule rule = new FilterStringRule(new ParameterValueProvider(commentsId), new FilterStringContains(), "test");
#endif
                    filterElem.SetElementFilter(new ElementParameterFilter(rule));
                    t.Commit();
                }

                var directModel = filterElem!.ToModel(doc, isTemplate: true, identityService: new RevitIdentityService());
                Assert.IsTrue(directModel.IsTemplate);
                Assert.IsTrue(directModel.ElementId.IsTemplate);
                Assert.IsTrue(directModel.RootRule?.ParameterId?.IsTemplate);

                var elementModel = ((Element)filterElem!).ToModel(isTemplate: true) as ParameterFilterElementModel;
                Assert.IsNotNull(elementModel);
                Assert.IsTrue(elementModel!.IsTemplate);
                Assert.IsTrue(elementModel.ElementId.IsTemplate);
                Assert.IsTrue(elementModel.RootRule?.ParameterId?.IsTemplate);
            });
        }
    }
}
