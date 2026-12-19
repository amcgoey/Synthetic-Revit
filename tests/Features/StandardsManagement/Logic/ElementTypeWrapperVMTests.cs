using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.RevitDOM.Models;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class ElementTypeWrapperVMTests
    {
        [Test]
        public void IsDirty_ShouldBeTrue_WhenParameterValueAltered()
        {
            var paramModel = new ParameterModel(new ParameterIdModel { Name = "LineWidth", StorageType = "Integer", Id = 12345 }, "1", null, false);
            var elementModel = new ElementModel
            {
                Class = "Autodesk.Revit.DB.LinePatternElement",
                Name = "Dash",
                Parameters = new List<ParameterModel> { paramModel }
            };

            var wrapperVM = new ElementTypeWrapperVM(elementModel);
            Assert.IsFalse(wrapperVM.IsDirty, "Initially the wrapper should not be dirty.");

            wrapperVM.Parameters[0].Value = "2";

            Assert.IsTrue(wrapperVM.Parameters[0].IsDirty, "Parameter should be marked dirty.");
            Assert.IsTrue(wrapperVM.IsDirty, "ElementTypeWrapperVM should be dirty when a parameter is dirty.");
        }

        [Test]
        public void IsDirty_ShouldBeTrue_WhenNameAltered()
        {
            var elementModel = new ElementModel
            {
                Class = "Autodesk.Revit.DB.LinePatternElement",
                Name = "Dash",
                Parameters = new List<ParameterModel>()
            };

            var wrapperVM = new ElementTypeWrapperVM(elementModel);
            Assert.IsFalse(wrapperVM.IsDirty, "Initially the wrapper should not be dirty.");

            wrapperVM.Name = "New Dash Name";

            Assert.IsTrue(wrapperVM.IsDirty, "ElementTypeWrapperVM should be dirty when the name is altered.");
        }

        [Test]
        public void SpecializedParameterExtraction_ShouldPopulateSegmentAndOrientationMetadata()
        {
            var lpModel = new LinePatternElementModel
            {
                Class = "Autodesk.Revit.DB.LinePatternElement",
                Name = "DashDot",
                Segments = new List<LinePatternSegmentModel>
                {
                    new LinePatternSegmentModel { Type = "Dash", Length = 0.5 },
                    new LinePatternSegmentModel { Type = "Space", Length = 0.25 }
                }
            };

            var lpWrapper = new ElementTypeWrapperVM(lpModel);
            ParameterWrapperVM? segmentCountParam = lpWrapper.Parameters.FirstOrDefault(p => p.Name == "SegmentCount");
            ParameterWrapperVM? segmentsParam = lpWrapper.Parameters.FirstOrDefault(p => p.Name == "Segments");

            Assert.IsNotNull(segmentCountParam);
            Assert.AreEqual("2", segmentCountParam!.Value);
            Assert.IsNotNull(segmentsParam);
            Assert.AreEqual("Dash: 0.5, Space: 0.25", segmentsParam!.Value);

            var fpModel = new FillPatternElementModel
            {
                Class = "Autodesk.Revit.DB.FillPatternElement",
                Name = "Diagonal",
                Pattern = new FillPatternModel
                {
                    Target = "Drafting",
                    HostOrientation = "ToHost",
                    FillGrids = new List<FillGridModel> { new FillGridModel(), new FillGridModel() }
                }
            };

            var fpWrapper = new ElementTypeWrapperVM(fpModel);
            ParameterWrapperVM? targetParam = fpWrapper.Parameters.FirstOrDefault(p => p.Name == "Target");
            ParameterWrapperVM? orientationParam = fpWrapper.Parameters.FirstOrDefault(p => p.Name == "HostOrientation");
            ParameterWrapperVM? gridCountParam = fpWrapper.Parameters.FirstOrDefault(p => p.Name == "GridCount");

            Assert.IsNotNull(targetParam);
            Assert.AreEqual("Drafting", targetParam!.Value);
            Assert.IsNotNull(orientationParam);
            Assert.AreEqual("ToHost", orientationParam!.Value);
            Assert.IsNotNull(gridCountParam);
            Assert.AreEqual("2", gridCountParam!.Value);
        }

        [Test]
        public void SharedParameterElement_PopulatesMetadataFromParameterElementModel_AndFallsBackWhenMissing()
        {
            var sharedModel = new ParameterElementModel
            {
                Class = "Autodesk.Revit.DB.SharedParameterElement",
                Name = "FireRating",
                SharedParameterGuid = "11111111-2222-3333-4444-555555555555",
                ParameterGroup = "autodesk.parameter.group:fireProtection-1.0.0",
                ParameterType = "autodesk.spec.aec:string-2.0.0"
            };

            var wrapper = new ElementTypeWrapperVM(sharedModel);

            Assert.AreEqual("11111111-2222-3333-4444-555555555555", wrapper.Parameters.First(p => p.Name == "GUID").Value);
            Assert.AreEqual("FireRating", wrapper.Parameters.First(p => p.Name == "ParameterName").Value);
            Assert.AreEqual("autodesk.parameter.group:fireProtection-1.0.0", wrapper.Parameters.First(p => p.Name == "ParameterGroup").Value);
            Assert.AreEqual("autodesk.spec.aec:string-2.0.0", wrapper.Parameters.First(p => p.Name == "ParameterType").Value);

            var offlineModel = new ParameterElementModel
            {
                Class = "Autodesk.Revit.DB.SharedParameterElement",
                Name = "UnloadedParam",
                SharedParameterGuid = null
            };

            var offlineWrapper = new ElementTypeWrapperVM(offlineModel);
            Assert.AreEqual("Offline / Not loaded", offlineWrapper.Parameters.First(p => p.Name == "GUID").Value);
        }

        [Test]
        public void ParameterFilterElement_PopulatesFilterCategoriesFromModel()
        {
            var filterModel = new ParameterFilterElementModel
            {
                Class = "Autodesk.Revit.DB.ParameterFilterElement",
                Name = "Fire Walls",
                Categories = new List<CategoryIdModel>
                {
                    new CategoryIdModel { Name = "Walls" },
                    new CategoryIdModel { Name = "Doors" }
                }
            };

            var wrapper = new ElementTypeWrapperVM(filterModel);
            ParameterWrapperVM? categoriesParam = wrapper.Parameters.FirstOrDefault(p => p.Name == "FilterCategories");

            Assert.IsNotNull(categoriesParam);
            Assert.AreEqual("Walls, Doors", categoriesParam!.Value);
        }

        [Test]
        public void GetUpdatedModel_ViewModel_PreservesRealParametersWithoutLeakingSyntheticWrappers()
        {
            var realParam = new ParameterModel(new ParameterIdModel { Name = "View Scale", StorageType = "Integer", Id = -1006900 }, "48", null, false);
            var viewModel = new ViewModel
            {
                Class = "Autodesk.Revit.DB.ViewPlan",
                Name = "Architectural Floor Plan",
                IsViewTemplate = true,
                ViewType = new EnumModel { Value = "FloorPlan", Type = "Autodesk.Revit.DB.ViewType" },
                Scale = 48,
                PlanSettings = new PlanSettingsModel(),
                CategoryGraphicOverrides = new List<CategoryGraphicOverridesModel>(),
                Parameters = new List<ParameterModel> { realParam }
            };

            var wrapper = new ElementTypeWrapperVM(viewModel);

            // UI still exposes synthetic VisibilityGraphics and harvested ViewModel properties
            Assert.IsTrue(wrapper.Parameters.Any(p => p.Name == "VisibilityGraphics"));
            Assert.IsTrue(wrapper.Parameters.Any(p => p.Name == "Scale"));

            var updated = (ViewModel)wrapper.GetUpdatedModel();

            Assert.AreEqual(1, updated.Parameters.Count);
            Assert.AreEqual("View Scale", updated.Parameters[0].ParameterId.Name);
            Assert.AreEqual("48", updated.Parameters[0].Value);
        }

        [Test]
        public void HarvestPocoProperties_ViewModel_ExcludesIsViewTemplateAndViewType()
        {
            var viewModel = new ViewModel
            {
                Class = "Autodesk.Revit.DB.ViewPlan",
                Name = "Floor Plan Template",
                IsViewTemplate = true,
                ViewType = new EnumModel { Value = "FloorPlan", Type = "Autodesk.Revit.DB.ViewType" },
                Scale = 96
            };

            var wrapper = new ElementTypeWrapperVM(viewModel);

            Assert.IsFalse(wrapper.Parameters.Any(p => p.Name == "IsViewTemplate"));
            Assert.IsFalse(wrapper.Parameters.Any(p => p.Name == "ViewType"));
            Assert.IsTrue(wrapper.Parameters.Any(p => p.Name == "Scale"));
        }
    }
}
