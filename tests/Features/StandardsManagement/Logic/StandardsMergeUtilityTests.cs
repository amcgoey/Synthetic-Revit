using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class StandardsMergeUtilityTests
    {
        [Test]
        public void Merge_SameNamedViewAndViewTemplate_CoexistWithoutOverwriting()
        {
            var liveView = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            };
            var viewTemplate = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            };

            var merged = StandardsMergeUtility.Merge(
                new List<ElementModel> { liveView },
                new List<ElementModel> { viewTemplate },
                overwriteDuplicates: true);

            Assert.AreEqual(2, merged.Count);
            Assert.IsTrue(merged.OfType<ViewModel>().Any(v => !v.IsViewTemplate && v.Name == "Standard"));
            Assert.IsTrue(merged.OfType<ViewModel>().Any(v => v.IsViewTemplate && v.Name == "Standard"));
        }

        [Test]
        public void Merge_UnnamedViewSheetsWithDistinctSheetNumbers_ArePreservedAndCoexist()
        {
            var sheetA101 = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = string.Empty,
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "DrawingSheet"),
                SheetSettings = new SheetSettingsModel { SheetNumber = "A101" }
            };
            var sheetA102 = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = string.Empty,
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "DrawingSheet"),
                SheetSettings = new SheetSettingsModel { SheetNumber = "A102" }
            };

            var merged = StandardsMergeUtility.Merge(
                new List<ElementModel> { sheetA101 },
                new List<ElementModel> { sheetA102 },
                overwriteDuplicates: true);

            Assert.AreEqual(2, merged.Count);
            Assert.IsTrue(merged.OfType<ViewModel>().Any(v => v.SheetSettings?.SheetNumber == "A101"));
            Assert.IsTrue(merged.OfType<ViewModel>().Any(v => v.SheetSettings?.SheetNumber == "A102"));
        }
    }
}
