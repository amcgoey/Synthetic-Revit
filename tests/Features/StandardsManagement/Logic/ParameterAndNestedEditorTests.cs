using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.RevitDOM.Models;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class ParameterAndNestedEditorTests
    {
        [Test]
        public void Value_WhenLinePatternSetToSolid_UsesAdr0014SolidSentinel()
        {
            var param = new ParameterModel(
                "LinePattern",
                "Dash",
                new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement", Name = "Dash", Id = 123 },
                "ElementId",
                1,
                null,
                false,
                false);

            var vm = new ParameterWrapperVM(param);
            vm.Value = "Solid";

            Assert.AreEqual("Solid", vm.Value);
            Assert.AreEqual(-3000010L, vm.ValueElemId!.Id);
            Assert.AreEqual("Solid", vm.ValueElemId.Name);
        }

        [Test]
        public void AvailableReferences_CombinesEditorCatalogAndWrappedElementsPool()
        {
            var catalog = new StandardsEditorCatalogSnapshot
            {
                AvailableMaterials = new[] { "Concrete", "Steel" },
                AvailablePatterns = new[] { "Diagonal" },
                AvailableLinePatterns = new[] { "Center" },
                ElementReferenceNamesByClass = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Autodesk.Revit.DB.WallType"] = new[] { "Generic - 8\"" }
                }
            };

            var pool = new[]
            {
                new ElementTypeWrapperVM(new ElementModel { Class = "Autodesk.Revit.DB.Material", Name = "Brick" }),
                new ElementTypeWrapperVM(new ElementModel { Class = "Autodesk.Revit.DB.WallType", Name = "Exterior - 12\"" })
            };

            var matParam = new ParameterModel(
                "Structural Material",
                "Concrete",
                new ElementIdModel { Class = "Autodesk.Revit.DB.Material", Category = "Materials", Name = "Concrete" },
                "ElementId",
                1,
                null,
                false,
                false);

            var matVm = new ParameterWrapperVM(matParam, null, null, null, null, catalog, () => pool);
            List<string> matRefs = matVm.AvailableReferences.ToList();

            Assert.AreEqual("<By Category>", matRefs[0]);
            CollectionAssert.Contains(matRefs, "Concrete");
            CollectionAssert.Contains(matRefs, "Steel");
            CollectionAssert.Contains(matRefs, "Brick");

            var wallTypeParam = new ParameterModel(
                "Base Wall Type",
                "",
                new ElementIdModel { Class = "Autodesk.Revit.DB.WallType", Name = "" },
                "ElementId",
                2,
                null,
                false,
                false);

            var wallTypeVm = new ParameterWrapperVM(wallTypeParam, null, null, null, null, catalog, () => pool);
            List<string> wallRefs = wallTypeVm.AvailableReferences.ToList();

            Assert.AreEqual("<None>", wallRefs[0]);
            CollectionAssert.Contains(wallRefs, "Generic - 8\"");
            CollectionAssert.Contains(wallRefs, "Exterior - 12\"");
        }

        [Test]
        public void EditNestedDataCommand_OpensDialogViaIStandardsDialogService_AndUpdatesCompoundStructureOnSave()
        {
            var wallModel = new HostObjTypeModel
            {
                Class = "Autodesk.Revit.DB.WallType",
                Name = "Basic Wall",
                Structure = new CompoundStructureModel
                {
                    Layers = new List<SerialCompoundStructureLayer>
                    {
                        new SerialCompoundStructureLayer
                        {
                            Function = "Structure",
                            Width = 0.5,
                            Priority = 1,
                            MaterialId = new ElementIdModel { Class = "Autodesk.Revit.DB.Material", Name = "Concrete" }
                        }
                    }
                }
            };

            var catalog = new StandardsEditorCatalogSnapshot
            {
                AvailableMaterials = new[] { "Concrete", "Gypsum" }
            };
            var dialogService = new FakeStandardsDialogService
            {
                NestedDataEditorResult = true,
                ConfigureNestedDataEditor = editorVm =>
                {
                    Assert.IsTrue(editorVm.IsLayersMode);
                    CollectionAssert.Contains(editorVm.AvailableMaterials, "Gypsum");
                    editorVm.Layers[0].SelectedMaterial = "Gypsum";
                    editorVm.Layers[0].Priority = 3;
                    editorVm.SaveCommand.Execute(null);
                }
            };

            var wrapper = new ElementTypeWrapperVM(wallModel, null, null, dialogService, catalog);
            ParameterWrapperVM compoundParam = wrapper.Parameters.First(p => p.Name == "CompoundStructure");

            compoundParam.EditNestedDataCommand.Execute(null);

            Assert.AreEqual(1, dialogService.ShownNestedDataEditors.Count);
            Assert.AreEqual("Gypsum", wallModel.Structure.Layers[0].MaterialId!.Name);
            Assert.AreEqual(3, wallModel.Structure.Layers[0].Priority);
        }

        [Test]
        public void EditNestedDataCommand_PopulatesVisibilityOverridesFromCatalogDefaultCategoryOverrides()
        {
            var viewModel = new ViewModel
            {
                Class = "Autodesk.Revit.DB.ViewPlan",
                Name = "Floor Plan",
                CategoryGraphicOverrides = new List<CategoryGraphicOverridesModel>
                {
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel { Name = "Walls", Id = -2000011 },
                        IsHidden = true
                    }
                }
            };

            var catalog = new StandardsEditorCatalogSnapshot
            {
                AvailablePatterns = new[] { "Solid fill" },
                AvailableLinePatterns = new[] { "Dash" },
                DefaultCategoryOverrides = new[]
                {
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel { Name = "Walls", Id = -2000011 },
                        IsHidden = false
                    },
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel { Name = "Doors", Id = -2000023 },
                        IsHidden = false
                    }
                }
            };

            var dialogService = new FakeStandardsDialogService
            {
                NestedDataEditorResult = true,
                ConfigureNestedDataEditor = editorVm =>
                {
                    Assert.IsTrue(editorVm.IsOverridesMode);
                    Assert.AreEqual(2, editorVm.Overrides.Count);
                    VisibilityOverrideRowVM wallsRow = editorVm.Overrides.First(r => r.CategoryName == "Walls");
                    VisibilityOverrideRowVM doorsRow = editorVm.Overrides.First(r => r.CategoryName == "Doors");

                    Assert.IsFalse(wallsRow.IsVisible);
                    Assert.IsTrue(doorsRow.IsVisible);

                    doorsRow.Halftone = true;
                    editorVm.SaveCommand.Execute(null);
                }
            };

            var wrapper = new ElementTypeWrapperVM(viewModel, null, null, dialogService, catalog);
            ParameterWrapperVM vgParam = wrapper.Parameters.First(p => p.Name == "VisibilityGraphics");

            vgParam.EditNestedDataCommand.Execute(null);

            Assert.AreEqual(2, viewModel.CategoryGraphicOverrides.Count);
            Assert.IsTrue(viewModel.CategoryGraphicOverrides.Any(o => o.Category?.Name == "Doors" && o.GraphicOverride?.Halftone == true));
            Assert.IsFalse(catalog.DefaultCategoryOverrides[1].GraphicOverride?.Halftone ?? false);
        }

        [Test]
        public void EditNestedDataCommand_WhenUnsupported_PromptsViaIUserPromptService()
        {
            var promptService = new FakeUserPromptService();
            var param = new ParameterModel("Comments", "Test", null, "String", 1, null, false, false);
            var parent = new ElementModel { Class = "Autodesk.Revit.DB.WallType", Name = "Wall" };
            var vm = new ParameterWrapperVM(param, parent, null, promptService);

            vm.EditNestedDataCommand.Execute(null);

            Assert.AreEqual(1, promptService.ShownMessages.Count);
            StringAssert.Contains("not supported in the offline editor", promptService.ShownMessages[0]);
        }

        [Test]
        public void UnsupportedViewCapabilityBags_AreReadOnly_AndPromptWithoutOpeningEditor()
        {
            var promptService = new FakeUserPromptService();
            var dialogService = new FakeStandardsDialogService();
            var viewModel = new ViewModel
            {
                Class = "Autodesk.Revit.DB.ViewPlan",
                Name = "Floor Plan Template",
                IsViewTemplate = true,
                PlanSettings = new PlanSettingsModel()
            };

            var wrapper = new ElementTypeWrapperVM(viewModel, null, promptService, dialogService);
            ParameterWrapperVM planSettingsParam = wrapper.Parameters.First(p => p.Name == "PlanSettings");

            Assert.IsTrue(planSettingsParam.IsReadOnly);

            planSettingsParam.Value = "mutated";
            Assert.AreEqual("[Complex Nested Data]", planSettingsParam.Value);
            Assert.IsFalse(planSettingsParam.IsDirty);

            planSettingsParam.EditNestedDataCommand.Execute(null);
            Assert.AreEqual(0, dialogService.ShownNestedDataEditors.Count);
            Assert.AreEqual(1, promptService.ShownMessages.Count);
            StringAssert.Contains("not supported in the offline editor", promptService.ShownMessages[0]);
        }

        [Test]
        public void EditNestedDataCommand_PopulateOverrides_KeysSubcategoriesByParentAndCategoryWithoutCollision()
        {
            var viewModel = new ViewModel
            {
                Class = "Autodesk.Revit.DB.ViewPlan",
                Name = "Floor Plan",
                CategoryGraphicOverrides = new List<CategoryGraphicOverridesModel>
                {
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel
                        {
                            Name = "Hidden Lines",
                            Id = -2000012,
                            ParentCategory = new CategoryIdModel { Name = "Walls", Id = -2000011 }
                        },
                        IsHidden = true
                    }
                }
            };

            var wallParentTemplate = new CategoryIdModel { Name = "Walls", Id = -2000011 };
            var doorParentTemplate = new CategoryIdModel { Name = "Doors", Id = -2000023 };
            var catalog = new StandardsEditorCatalogSnapshot
            {
                DefaultCategoryOverrides = new[]
                {
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel { Name = "Walls", Id = -2000011 },
                        IsHidden = false
                    },
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel
                        {
                            Name = "Hidden Lines",
                            Id = -2000012,
                            ParentCategory = wallParentTemplate
                        },
                        IsHidden = false
                    },
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel { Name = "Doors", Id = -2000023 },
                        IsHidden = false
                    },
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel
                        {
                            Name = "Hidden Lines",
                            Id = -2000024,
                            ParentCategory = doorParentTemplate
                        },
                        IsHidden = false
                    }
                }
            };

            var dialogService = new FakeStandardsDialogService
            {
                NestedDataEditorResult = true,
                ConfigureNestedDataEditor = editorVm =>
                {
                    VisibilityOverrideRowVM wallHidden = editorVm.Overrides.First(r => r.ParentCategoryName == "Walls" && r.CategoryName == "Hidden Lines");
                    VisibilityOverrideRowVM doorHidden = editorVm.Overrides.First(r => r.ParentCategoryName == "Doors" && r.CategoryName == "Hidden Lines");

                    Assert.IsFalse(wallHidden.IsVisible);
                    Assert.IsTrue(doorHidden.IsVisible);

                    doorHidden.Halftone = true;
                    editorVm.SaveCommand.Execute(null);
                }
            };

            var wrapper = new ElementTypeWrapperVM(viewModel, null, null, dialogService, catalog);
            ParameterWrapperVM vgParam = wrapper.Parameters.First(p => p.Name == "VisibilityGraphics");

            vgParam.EditNestedDataCommand.Execute(null);

            Assert.AreEqual(2, viewModel.CategoryGraphicOverrides.Count);
            CategoryGraphicOverridesModel savedWallHidden = viewModel.CategoryGraphicOverrides.First(o =>
                o.Category?.ParentCategory?.Name == "Walls" && o.Category?.Name == "Hidden Lines" && o.IsHidden);
            CategoryGraphicOverridesModel savedDoorHidden = viewModel.CategoryGraphicOverrides.First(o =>
                o.Category?.ParentCategory?.Name == "Doors" && o.Category?.Name == "Hidden Lines" && !o.IsHidden && o.GraphicOverride?.Halftone == true);
            Assert.IsNotNull(savedWallHidden);
            Assert.IsNotNull(savedDoorHidden);
            Assert.AreNotSame(doorParentTemplate, savedDoorHidden.Category.ParentCategory,
                "CloneOverrideTemplate must deep-clone Category.ParentCategory.");
            savedDoorHidden.Category.ParentCategory!.Name = "MutatedDoors";
            Assert.AreEqual("Doors", doorParentTemplate.Name,
                "Mutating a cloned override's ParentCategory must not mutate the source catalog template.");
            Assert.AreEqual(0, viewModel.Parameters.Count);
        }
    }
}
