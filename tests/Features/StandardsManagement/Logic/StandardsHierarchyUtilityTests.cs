using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.RevitDOM.Models;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class StandardsHierarchyUtilityTests
    {
        [Test]
        public void BuildHierarchy_ShouldGroupAndSortHeterogeneousListCorrectly()
        {
            var elements = new List<ElementModel>
            {
                new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Cherry wood" },
                new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Oak wood" },
                new LinePatternElementModel { Class = "Autodesk.Revit.DB.LinePatternElement", Name = "DashDot" },
                new FilledRegionTypeModel { Class = "Autodesk.Revit.DB.FilledRegionType", Name = "Diagonal Cross" },
                new HostObjTypeModel { Class = "Autodesk.Revit.DB.CurtainSystemType", Name = "5x10 system" },
                new ParameterElementModel { Class = "Autodesk.Revit.DB.SharedParameterElement", Name = "BIM_Maint_Schedule" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.TextNoteType", Name = "1/8 Arial" },
                new ElementModel { Class = "Autodesk.Revit.DB.DirectShapeType", Name = "Custom Shape" }
            };

            var hierarchy = StandardsHierarchyUtility.BuildHierarchy(elements);

            Assert.IsNotNull(hierarchy);

            var expectedGroups = new[] { "Annotations", "Materials & Assets", "Other", "Standards & Categories", "System Types" };
            var actualGroups = hierarchy.Select(g => g.Name).ToArray();
            Assert.AreEqual(expectedGroups, actualGroups);

            var annotationsGroup = hierarchy[0];
            Assert.IsTrue(annotationsGroup.IsExpanded);
            var annotationsClasses = annotationsGroup.Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Filled Region Types", "Text Note Types" }, annotationsClasses);

            var filledRegionClass = annotationsGroup.Children.Cast<StandardClassModel>().First(c => c.Name == "Filled Region Types");
            Assert.AreEqual(annotationsGroup, filledRegionClass.Parent);
            Assert.AreEqual(1, filledRegionClass.Children.Count);
            Assert.AreEqual("Diagonal Cross", filledRegionClass.Children[0].Name);
            Assert.AreEqual(filledRegionClass, filledRegionClass.Children[0].Parent);

            var matGroup = hierarchy[1];
            var matClasses = matGroup.Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Line Patterns", "Materials" }, matClasses);

            var materialClass = matGroup.Children.Cast<StandardClassModel>().First(c => c.Name == "Materials");
            var materialsElements = materialClass.Children.Cast<StandardElementModel>().Select(e => e.Name).ToArray();
            Assert.AreEqual(new[] { "Cherry wood", "Oak wood" }, materialsElements);

            var otherGroup = hierarchy[2];
            var otherClasses = otherGroup.Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Autodesk.Revit.DB.DirectShapeType" }, otherClasses);

            var stdGroup = hierarchy[3];
            var stdClasses = stdGroup.Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Shared Parameters" }, stdClasses);

            var sysGroup = hierarchy[4];
            var sysClasses = sysGroup.Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Curtain System Types" }, sysClasses);
        }

        [Test]
        public void GenerateTemplateHierarchy_ShouldCreateCorrectStructure()
        {
            var hierarchy = StandardsHierarchyUtility.GenerateTemplateHierarchy();

            Assert.IsNotNull(hierarchy);

            var expectedGroups = new[] { "Annotations", "Materials & Assets", "Other", "Standards & Categories", "System Types", "Views" };
            var actualGroups = hierarchy.Select(g => g.Name).ToArray();
            Assert.AreEqual(expectedGroups, actualGroups);

            var annotationsGroup = hierarchy[0];
            Assert.IsTrue(annotationsGroup.IsExpanded);
            var annotationsClasses = annotationsGroup.Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            var expectedAnnotationsClasses = new[]
            {
                "Detail Items",
                "Dimension Types",
                "Filled Region Types",
                "Grid Types",
                "Label Types",
                "Level Types",
                "Model Text Types",
                "Spot Dimension Types",
                "Text Note Types",
                "Title Blocks"
            };
            Assert.AreEqual(expectedAnnotationsClasses, annotationsClasses);

            foreach (var child in annotationsGroup.Children)
            {
                Assert.AreEqual(annotationsGroup, child.Parent);
                Assert.AreEqual(0, child.Children.Count);
            }

            var matClasses = hierarchy[1].Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Appearance Assets", "Fill Patterns", "Line Patterns", "Materials" }, matClasses);

            var otherClasses = hierarchy[2].Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Unknown Class" }, otherClasses);

            var stdClasses = hierarchy[3].Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Categories", "Element Types", "Filters", "Shared Parameters" }, stdClasses);

            var sysClasses = hierarchy[4].Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            var expectedSysClasses = new[]
            {
                "Ceiling Types",
                "Curtain System Types",
                "Fascia Types",
                "Floor Types",
                "Gutter Types",
                "Host Object Types",
                "Mullion Types",
                "Profiles",
                "Railing Types",
                "Roof Types",
                "Stairs Types",
                "Toposolid Types",
                "Wall Types"
            };
            Assert.AreEqual(expectedSysClasses, sysClasses);

            var viewsClasses = hierarchy[5].Children.Cast<StandardClassModel>().Select(c => c.Name).ToArray();
            Assert.AreEqual(new[] { "Browser Organizations", "View Family Types", "View Templates", "Views" }, viewsClasses);
        }

        [Test]
        public void BuildHierarchy_ShouldFollow5WayFamilySymbolTaxonomy()
        {
            var elements = new List<ElementModel>
            {
                new ElementTypeModel { Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Title Blocks", Name = "E1 30x42" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Detail Items", Name = "Breakline" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Profiles", Name = "Fascia Profile" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Room Tags", Name = "Room Tag with Area" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Generic Annotations", Name = "North Arrow" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Doors", Name = "Single Flush 36x84" }
            };

            var hierarchy = StandardsHierarchyUtility.BuildHierarchy(elements);

            var annClasses = hierarchy.First(g => g.Name == "Annotations").Children.Cast<StandardClassModel>().Select(c => c.Name).ToList();
            Assert.IsTrue(annClasses.Contains("Title Blocks"));
            Assert.IsTrue(annClasses.Contains("Detail Items"));
            Assert.IsTrue(annClasses.Contains("Label Types"));

            var sysClasses = hierarchy.First(g => g.Name == "System Types").Children.Cast<StandardClassModel>().Select(c => c.Name).ToList();
            Assert.IsTrue(sysClasses.Contains("Profiles"));

            var stdClasses = hierarchy.First(g => g.Name == "Standards & Categories").Children.Cast<StandardClassModel>().Select(c => c.Name).ToList();
            Assert.IsTrue(stdClasses.Contains("Element Types"));
        }
    }
}
