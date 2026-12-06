using System.Linq;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [UnitTest]
    public class StandardTypeMetadataRegistryTests
    {
        [Test]
        public void GetDocumentScope_ResolvesCorrectScopeForEachStandardType()
        {
            // Universal types
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new LinePatternElementModel { Class = "Autodesk.Revit.DB.LinePatternElement" }));
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new FillPatternElementModel { Class = "Autodesk.Revit.DB.FillPatternElement" }));
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new PropertySetElementModel { Class = "Autodesk.Revit.DB.PropertySetElement" }));
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new MaterialModel { Class = "Autodesk.Revit.DB.Material" }));
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new CategoryModel { Class = "Autodesk.Revit.DB.Category" }));
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new DimensionTypeModel { Class = "Autodesk.Revit.DB.DimensionType" }));
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new FilledRegionTypeModel { Class = "Autodesk.Revit.DB.FilledRegionType" }));
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new ElementTypeModel { Class = "Autodesk.Revit.DB.TextNoteType" }));
            Assert.AreEqual(DocumentScope.Universal, StandardTypeMetadataRegistry.GetDocumentScope(new ElementTypeModel { Class = "Autodesk.Revit.DB.ModelTextType" }));

            // FamilyOnly types
            Assert.AreEqual(DocumentScope.FamilyOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ElementTypeModel { Class = "Autodesk.Revit.DB.TextElementType" }));

            // ProjectOnly types
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.WallType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.FloorType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.RoofType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.CeilingType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.BuildingPadType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.ToposolidType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.CurtainSystemType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.MullionType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.Architecture.FasciaType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new HostObjTypeModel { Class = "Autodesk.Revit.DB.Architecture.GutterType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ElementTypeModel { Class = "Autodesk.Revit.DB.GridType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ElementTypeModel { Class = "Autodesk.Revit.DB.LevelType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ElementTypeModel { Class = "Autodesk.Revit.DB.SpotDimensionType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ParameterElementModel { Class = "Autodesk.Revit.DB.ParameterElement" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ParameterElementModel { Class = "Autodesk.Revit.DB.SharedParameterElement" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ElementTypeModel { Class = "Autodesk.Revit.DB.FamilySymbol" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ElementTypeModel { Class = "Autodesk.Revit.DB.ViewFamilyType" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ParameterFilterElementModel { Class = "Autodesk.Revit.DB.ParameterFilterElement" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new BrowserOrganizationModel { Class = "Autodesk.Revit.DB.BrowserOrganization" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ViewModel { Class = "Autodesk.Revit.DB.View" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ViewModel { Class = "Autodesk.Revit.DB.ViewDrafting" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ViewModel { Class = "Autodesk.Revit.DB.ViewSection" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ViewModel { Class = "Autodesk.Revit.DB.ViewPlan" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ViewModel { Class = "Autodesk.Revit.DB.ViewSheet" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ViewModel { Class = "Autodesk.Revit.DB.ViewSchedule" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ViewModel { Class = "Autodesk.Revit.DB.View3D" }));

            // Unknown / fallback classes treat as ProjectOnly
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ElementModel { Class = "Custom.Unknown.LegacyClass" }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(new ElementModel { Class = null! }));
            Assert.AreEqual(DocumentScope.ProjectOnly, StandardTypeMetadataRegistry.GetDocumentScope(null));
        }

        [Test]
        public void IsInDocumentScope_CorrectlyFiltersForProjectAndFamilyDocuments()
        {
            var universalModel = new MaterialModel { Class = "Autodesk.Revit.DB.Material" };
            var familyOnlyModel = new ElementTypeModel { Class = "Autodesk.Revit.DB.TextElementType" };
            var projectOnlyModel = new HostObjTypeModel { Class = "Autodesk.Revit.DB.WallType" };
            var unknownModel = new ElementModel { Class = "Unknown.Class" };
            var nullClassModel = new ElementModel { Class = null! };

            // Family Document (isFamilyDocument = true)
            Assert.IsTrue(StandardTypeMetadataRegistry.IsInDocumentScope(universalModel, isFamilyDocument: true), "Universal models must be in scope in family documents.");
            Assert.IsTrue(StandardTypeMetadataRegistry.IsInDocumentScope(familyOnlyModel, isFamilyDocument: true), "FamilyOnly models must be in scope in family documents.");
            Assert.IsFalse(StandardTypeMetadataRegistry.IsInDocumentScope(projectOnlyModel, isFamilyDocument: true), "ProjectOnly models must NOT be in scope in family documents.");
            Assert.IsFalse(StandardTypeMetadataRegistry.IsInDocumentScope(unknownModel, isFamilyDocument: true), "Unknown classes must NOT be in scope in family documents.");
            Assert.IsFalse(StandardTypeMetadataRegistry.IsInDocumentScope(nullClassModel, isFamilyDocument: true), "Null-class models must NOT be in scope in family documents.");

            // Project Document (isFamilyDocument = false)
            Assert.IsTrue(StandardTypeMetadataRegistry.IsInDocumentScope(universalModel, isFamilyDocument: false), "Universal models must be in scope in project documents.");
            Assert.IsFalse(StandardTypeMetadataRegistry.IsInDocumentScope(familyOnlyModel, isFamilyDocument: false), "FamilyOnly models must NOT be in scope in project documents.");
            Assert.IsTrue(StandardTypeMetadataRegistry.IsInDocumentScope(projectOnlyModel, isFamilyDocument: false), "ProjectOnly models must be in scope in project documents.");
            Assert.IsTrue(StandardTypeMetadataRegistry.IsInDocumentScope(unknownModel, isFamilyDocument: false), "Unknown classes remain in scope in project documents.");
            Assert.IsTrue(StandardTypeMetadataRegistry.IsInDocumentScope(nullClassModel, isFamilyDocument: false), "Null-class models remain in scope in project documents.");
        }

        [Test]
        public void GetDescriptorByModel_RoutesViewModelStrictlyOnIsViewTemplate_IgnoringElementModelIsTemplate()
        {
            var standardsExportedLiveView = new ViewModel
            {
                Name = "Floor Plan 1",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = false,
                IsTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "FloorPlan"),
                ViewTemplateId = new ElementIdModel { Name = "Arch Plan Template", Class = "Autodesk.Revit.DB.View" },
                PlanSettings = new PlanSettingsModel
                {
                    ViewRange = new PlanViewRangeModel { TopOffset = 8.0 },
                    UnderlayOrientation = new EnumModel("Autodesk.Revit.DB.UnderlayOrientation", "LookDown")
                }
            };

            var liveDocViewTemplate = new ViewModel
            {
                Name = "Arch Plan Template",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = true,
                IsTemplate = false
            };

            var filterOverride = new ViewFilterOverrideModel();

            Assert.AreEqual("Views", StandardTypeMetadataRegistry.GetDescriptorByModel(standardsExportedLiveView)?.BucketName);
            Assert.AreEqual("ViewTemplates", StandardTypeMetadataRegistry.GetDescriptorByModel(liveDocViewTemplate)?.BucketName);
            Assert.IsTrue(filterOverride.IsEnabled, "ViewFilterOverrideModel.IsEnabled must default to true.");
        }

        [Test]
        public void GetCanonicalKey_ViewAndViewTemplateAndViewTypes_ProduceDistinctKeys()
        {
            var floorPlanView = new ViewModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = false,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "FloorPlan")
            };
            var floorPlanTemplate = new ViewModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "FloorPlan")
            };
            var ceilingPlanTemplate = new ViewModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "CeilingPlan")
            };
            var legacyTemplate = new ViewModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = true,
                ViewType = null
            };

            Assert.AreEqual("Views::[FloorPlan]_Standard", StandardTypeMetadataRegistry.GetCanonicalKey(floorPlanView));
            Assert.AreEqual("ViewTemplates::[FloorPlan]_Standard", StandardTypeMetadataRegistry.GetCanonicalKey(floorPlanTemplate));
            Assert.AreEqual("ViewTemplates::[CeilingPlan]_Standard", StandardTypeMetadataRegistry.GetCanonicalKey(ceilingPlanTemplate));
            Assert.AreEqual("ViewTemplates::Standard", StandardTypeMetadataRegistry.GetCanonicalKey(legacyTemplate));

            string json = PocoJsonSerializer.ToJson(new ObjectModel[] { floorPlanView, floorPlanTemplate, ceilingPlanTemplate });
            Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings, "Distinct ViewType/IsViewTemplate keys must not trigger duplicate key warnings.");

            var hydrated = PocoJsonSerializer.FromJson(json);
            Assert.AreEqual(3, hydrated.Count(), "All three Views/ViewTemplates must survive JSON round-trip without overwriting each other.");
        }

        [Test]
        public void SheetSettings_RoundTripsThroughPocoJsonSerializer_AndDisambiguatesUnnamedSheetsBySheetNumber()
        {
            var sheetA101 = new ViewModel
            {
                Name = "",
                Class = "Autodesk.Revit.DB.ViewSheet",
                IsViewTemplate = false,
                IsTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DrawingSheet"),
                SheetSettings = new SheetSettingsModel
                {
                    SheetNumber = "A101",
                    TitleBlockTypeId = new ElementIdModel
                    {
                        Name = "E1 30x42 Horizontal",
                        Class = "Autodesk.Revit.DB.FamilySymbol",
                        Category = "Title Blocks",
                        IsTemplate = true
                    }
                }
            };

            var sheetA102 = new ViewModel
            {
                Name = "",
                Class = "Autodesk.Revit.DB.ViewSheet",
                IsViewTemplate = false,
                IsTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DrawingSheet"),
                SheetSettings = new SheetSettingsModel
                {
                    SheetNumber = "A102"
                }
            };

            var legacySheet = new ViewModel
            {
                Name = "Legacy Sheet",
                Class = "Autodesk.Revit.DB.ViewSheet",
                IsViewTemplate = false,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DrawingSheet"),
                SheetSettings = null
            };

            Assert.AreEqual("Views::[DrawingSheet]_A101", StandardTypeMetadataRegistry.GetCanonicalKey(sheetA101));
            Assert.AreEqual("Views::[DrawingSheet]_A102", StandardTypeMetadataRegistry.GetCanonicalKey(sheetA102));
            Assert.AreEqual("Views::[DrawingSheet]_Legacy Sheet", StandardTypeMetadataRegistry.GetCanonicalKey(legacySheet));

            SerializationResultModel.ClearWarnings();
            string json = PocoJsonSerializer.ToJson(new ObjectModel[] { sheetA101, sheetA102, legacySheet });
            Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings, "Distinct SheetNumber keys must not trigger duplicate key warnings.");

            var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().ToList();
            Assert.AreEqual(3, hydrated.Count);

            var roundTrippedA101 = hydrated.FirstOrDefault(v => v.SheetSettings?.SheetNumber == "A101");
            Assert.IsNotNull(roundTrippedA101);
            Assert.AreEqual("E1 30x42 Horizontal", roundTrippedA101!.SheetSettings!.TitleBlockTypeId?.Name);
            Assert.AreEqual("Title Blocks", roundTrippedA101.SheetSettings.TitleBlockTypeId?.Category);

            var roundTrippedA102 = hydrated.FirstOrDefault(v => v.SheetSettings?.SheetNumber == "A102");
            Assert.IsNotNull(roundTrippedA102);
            Assert.IsNull(roundTrippedA102!.SheetSettings!.TitleBlockTypeId);
        }
    }
}
