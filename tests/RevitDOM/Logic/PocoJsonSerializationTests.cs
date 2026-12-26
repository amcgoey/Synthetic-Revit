using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Platform.IO;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [UnitTest]
    public class PocoJsonSerializationTests
    {
        [SetUp]
        public void SetUp()
        {
            SerializationResultModel.ClearWarnings();
        }

        [TearDown]
        public void TearDown()
        {
            SerializationResultModel.ClearWarnings();
        }

        [Test]
        public void ViewSheet_Serialization_OmitsGraphicalPropertiesWhenNull()
        {
            // Arrange
            var sheetModel = new ViewModel
            {
                Name = "Sheet_Test",
                Class = "Autodesk.Revit.DB.ViewSheet",
                Id = 12345
            };

            // Act
            var json = Json.Encode(sheetModel);

            // Assert
            Assert.IsNotNull(json);
            Assert.IsFalse(json.Contains("\"Scale\""), "JSON should not contain Scale.");
            Assert.IsFalse(json.Contains("\"DetailLevel\""), "JSON should not contain DetailLevel.");
            Assert.IsFalse(json.Contains("\"DisplayStyle\""), "JSON should not contain DisplayStyle.");
            Assert.IsFalse(json.Contains("\"SunlightIntensity\""), "JSON should not contain SunlightIntensity.");
            Assert.IsFalse(json.Contains("\"ShadowIntensity\""), "JSON should not contain ShadowIntensity.");
            Assert.IsFalse(json.Contains("\"CropBoxActive\""), "JSON should not contain CropBoxActive.");
            Assert.IsFalse(json.Contains("\"ScheduleSettings\""), "JSON should not contain ScheduleSettings when null.");
        }

        [Test]
        public void ViewSchedule_Serialization_OmitsGraphicalPropertiesWhenNull()
        {
            // Arrange
            var scheduleModel = new ViewModel
            {
                Name = "Schedule_Test",
                Class = "Autodesk.Revit.DB.ViewSchedule",
                Id = 67890
            };

            // Act
            var json = Json.Encode(scheduleModel);

            // Assert
            Assert.IsNotNull(json);
            Assert.IsFalse(json.Contains("\"Scale\""), "JSON should not contain Scale.");
            Assert.IsFalse(json.Contains("\"DetailLevel\""), "JSON should not contain DetailLevel.");
            Assert.IsFalse(json.Contains("\"DisplayStyle\""), "JSON should not contain DisplayStyle.");
            Assert.IsFalse(json.Contains("\"SunlightIntensity\""), "JSON should not contain SunlightIntensity.");
            Assert.IsFalse(json.Contains("\"ShadowIntensity\""), "JSON should not contain ShadowIntensity.");
            Assert.IsFalse(json.Contains("\"CropBoxActive\""), "JSON should not contain CropBoxActive.");
            Assert.IsFalse(json.Contains("\"ScheduleSettings\""), "JSON should not contain ScheduleSettings when null.");
        }

        [Test]
        public void ScheduleSettings_RoundTripsThroughPocoJsonSerializer_AndScansDependencies()
        {
            var model = new ViewModel
            {
                Name = "Door Schedule",
                Class = "Autodesk.Revit.DB.ViewSchedule",
                IsViewTemplate = false,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "Schedule"),
                ScheduleSettings = new ScheduleSettingsModel
                {
                    CategoryId = new CategoryIdModel { Name = "OST_Doors", BuiltInCategoryName = "OST_Doors", Id = -2000023, IsTemplate = true },
                    Kind = ScheduleKind.SingleCategory,
                    IsMaterialTakeoff = false,
                    IsKeySchedule = false,
                    IsItemized = true,
                    Fields = new System.Collections.Generic.List<ScheduleFieldModel>
                    {
                        new ScheduleFieldModel
                        {
                            FieldType = new EnumModel("Autodesk.Revit.DB.ScheduleFieldType", "Instance"),
                            ParameterId = new ParameterIdModel { BuiltInParameterName = "ALL_MODEL_MARK", Id = -1001203, IsTemplate = true },
                            FieldName = "Mark",
                            ColumnHeading = "Door Mark",
                            IsHidden = false
                        }
                    },
                    SortGroupFields = new System.Collections.Generic.List<ScheduleSortGroupFieldModel>
                    {
                        new ScheduleSortGroupFieldModel
                        {
                            FieldIndex = 0,
                            FieldName = "Mark",
                            SortOrder = new EnumModel("Autodesk.Revit.DB.ScheduleSortOrder", "Ascending"),
                            ShowHeader = true
                        }
                    },
                    Filters = new System.Collections.Generic.List<ScheduleFilterModel>
                    {
                        new ScheduleFilterModel
                        {
                            FieldIndex = 0,
                            FieldName = "Mark",
                            FilterType = new EnumModel("Autodesk.Revit.DB.ScheduleFilterType", "HasValue"),
                            ValueType = "None"
                        }
                    },
                    Appearance = new ScheduleAppearanceModel
                    {
                        ShowTitle = true,
                        ShowHeaders = true,
                        ShowGrandTotal = true,
                        ShowGrandTotalTitle = true,
                        ShowGrandTotalCount = true,
                        GrandTotalTitle = "Total Doors",
                        TitleTextTypeId = new ElementIdModel { Name = "Schedule Title", Class = "Autodesk.Revit.DB.TextNoteType", IsTemplate = true }
                    }
                }
            };

            string json = PocoJsonSerializer.ToJson(new ObjectModel[] { model });
            var hydrated = new System.Collections.Generic.List<ElementModel>(PocoJsonSerializer.FromJson(json));

            Assert.AreEqual(1, hydrated.Count);
            var roundTripped = hydrated[0] as ViewModel;
            Assert.IsNotNull(roundTripped);
            Assert.IsNotNull(roundTripped!.ScheduleSettings);
            Assert.AreEqual(ScheduleKind.SingleCategory, roundTripped.ScheduleSettings!.Kind);
            Assert.AreEqual("OST_Doors", roundTripped.ScheduleSettings.CategoryId?.BuiltInCategoryName);
            Assert.AreEqual(-2000023, roundTripped.ScheduleSettings.CategoryId?.Id);
            Assert.AreEqual(1, roundTripped.ScheduleSettings.Fields.Count);
            Assert.AreEqual("ALL_MODEL_MARK", roundTripped.ScheduleSettings.Fields[0].ParameterId?.BuiltInParameterName);
            Assert.AreEqual(-1001203L, roundTripped.ScheduleSettings.Fields[0].ParameterId?.Id);
            Assert.AreEqual("Door Mark", roundTripped.ScheduleSettings.Fields[0].ColumnHeading);
            Assert.AreEqual(1, roundTripped.ScheduleSettings.SortGroupFields.Count);
            Assert.AreEqual("Ascending", roundTripped.ScheduleSettings.SortGroupFields[0].SortOrder?.Value);
            Assert.AreEqual(1, roundTripped.ScheduleSettings.Filters.Count);
            Assert.AreEqual("HasValue", roundTripped.ScheduleSettings.Filters[0].FilterType?.Value);
            Assert.AreEqual("Total Doors", roundTripped.ScheduleSettings.Appearance?.GrandTotalTitle);

            var deps = new System.Collections.Generic.List<ElementIdModel>(RevitDomDependencyScanner.Scan(roundTripped));
            Assert.IsFalse(deps.Exists(d => d.Name == "OST_Doors"), "CategoryIdModel must not be emitted as an ElementIdModel dependency.");
            Assert.IsFalse(deps.Exists(d => d.Name == "ALL_MODEL_MARK"), "ParameterIdModel must not be emitted as an ElementIdModel dependency.");
            Assert.IsTrue(deps.Exists(d => d.Name == "Schedule Title"));
        }

        [Test]
        public void ScheduleFilterModel_IntValue_SerializesAndDeserializesAsIntegerValueJsonProperty()
        {
            var filter = new ScheduleFilterModel
            {
                FieldIndex = 1,
                FieldName = "Level",
                ValueType = "Integer",
                IntValue = 42
            };

            string json = Newtonsoft.Json.JsonConvert.SerializeObject(filter);
            StringAssert.Contains("\"IntegerValue\":42", json);
            StringAssert.DoesNotContain("\"IntValue\"", json);

            var roundTripped = Newtonsoft.Json.JsonConvert.DeserializeObject<ScheduleFilterModel>(json);
            Assert.IsNotNull(roundTripped);
            Assert.AreEqual(42, roundTripped!.IntValue);

            var fromLegacyJson = Newtonsoft.Json.JsonConvert.DeserializeObject<ScheduleFilterModel>("{\"FieldIndex\":0,\"ValueType\":\"Integer\",\"IntegerValue\":-7}");
            Assert.IsNotNull(fromLegacyJson);
            Assert.AreEqual(-7, fromLegacyJson!.IntValue);
        }

        [Test]
        public void PocoJsonSerializer_FromJson_RoutesModelTextAndSpotDimensionCorrectly()
        {
            // Arrange
            var json = @"{
                ""ModelTextTypes"": {
                    ""TestModelText"": {
                        ""Class"": ""Autodesk.Revit.DB.ModelTextType"",
                        ""Name"": ""TestModelText"",
                        ""Id"": 1010
                    }
                },
                ""SpotDimensionTypes"": {
                    ""TestSpotDimension"": {
                        ""Class"": ""Autodesk.Revit.DB.SpotDimensionType"",
                        ""Name"": ""TestSpotDimension"",
                        ""Id"": 2020
                    }
                }
            }";

            // Act
            var flatList = PocoJsonSerializer.FromJson(json).ToList();

            // Assert
            Assert.AreEqual(2, flatList.Count, "Flat list should contain exactly 2 element models.");

            var modelText = flatList.Find(x => x.Class == "Autodesk.Revit.DB.ModelTextType");
            var spotDim = flatList.Find(x => x.Class == "Autodesk.Revit.DB.SpotDimensionType");

            Assert.IsNotNull(modelText, "ModelTextType element model should be found in flat list.");
            Assert.IsNotNull(spotDim, "SpotDimensionType element model should be found in flat list.");
            Assert.AreEqual("TestModelText", modelText!.Name);
            Assert.AreEqual("TestSpotDimension", spotDim!.Name);
        }

        [Test]
        public void PocoJsonSerializer_ToJson_SortsModelTextAndSpotDimensionCorrectly()
        {
            // Arrange
            var modelText = new ElementTypeModel
            {
                Class = "Autodesk.Revit.DB.ModelTextType",
                Name = "TestModelText",
                Id = 1010
            };
            var spotDim = new ElementTypeModel
            {
                Class = "Autodesk.Revit.DB.SpotDimensionType",
                Name = "TestSpotDimension",
                Id = 2020
            };

            var list = new List<ObjectModel> { modelText, spotDim };

            // Act
            var json = PocoJsonSerializer.ToJson(list);

            // Assert
            Assert.IsNotNull(json);
            Assert.IsTrue(json.Contains("\"ModelTextTypes\""), "JSON should contain ModelTextTypes property.");
            Assert.IsTrue(json.Contains("\"SpotDimensionTypes\""), "JSON should contain SpotDimensionTypes property.");
            Assert.IsTrue(json.Contains("\"TestModelText\""), "JSON should contain TestModelText.");
            Assert.IsTrue(json.Contains("\"TestSpotDimension\""), "JSON should contain TestSpotDimension.");
        }

        [Test]
        public void PocoJsonSerializer_SerializationAndDeserialization_RoutesToposolidTypeCorrectly()
        {
            // Arrange
            var topoType = new HostObjTypeModel
            {
                Class = "Autodesk.Revit.DB.ToposolidType",
                Name = "TestToposolidType",
                Id = 3030
            };
            var list = new List<ObjectModel> { topoType };

            // Act - Serialize
            var json = PocoJsonSerializer.ToJson(list);

            // Assert - Serialization
            Assert.IsNotNull(json);
            Assert.IsTrue(json.Contains("\"ToposolidTypes\""), "JSON should contain ToposolidTypes property.");
            Assert.IsTrue(json.Contains("\"TestToposolidType\""), "JSON should contain TestToposolidType.");

            // Act - Deserialize
            var flatList = PocoJsonSerializer.FromJson(json).ToList();

            // Assert - Deserialization
            Assert.AreEqual(1, flatList.Count);
            var deserialized = flatList[0];
            Assert.IsInstanceOf<HostObjTypeModel>(deserialized);
            Assert.AreEqual("Autodesk.Revit.DB.ToposolidType", deserialized.Class);
            Assert.AreEqual("TestToposolidType", deserialized.Name);
        }

        [Test]
        public void PocoJsonSerializer_ToJson_EmitsCanonicalOrderAndFilledRegionTypesAndOmitsEmptyBuckets()
        {
            // Arrange
            var fillPattern = new FillPatternElementModel { Name = "PatternA", Class = "Autodesk.Revit.DB.FillPatternElement" };
            var material = new MaterialModel { Name = "MaterialA", Class = "Autodesk.Revit.DB.Material" };
            var region = new FilledRegionTypeModel { Name = "RegionA", Class = "Autodesk.Revit.DB.FilledRegionType" };
            var genericElem = new ElementModel { Name = "DirectShapeA", Class = "Autodesk.Revit.DB.DirectShape" };

            var list = new List<ObjectModel> { genericElem, region, material, fillPattern };

            // Act
            string json = PocoJsonSerializer.ToJson(list);

            // Assert
            Assert.IsNotNull(json);
            Assert.IsTrue(json.Contains("\"FilledRegionTypes\""), "Must use 'FilledRegionTypes' bucket name.");
            Assert.IsFalse(json.Contains("\"FillRegionTypes\""), "Must never emit 'FillRegionTypes'.");
            Assert.IsFalse(json.Contains("\"LinePatternElements\""), "Must omit empty buckets.");
            Assert.IsFalse(json.Contains("\"HostObjTypes\""), "Must omit empty buckets.");
            Assert.IsTrue(json.Contains("\"Elements\""), "Must preserve non-empty Elements list.");

            // Check canonical ordering in JSON: FillPatternElements (order 1) before Materials (order 4) before FilledRegionTypes (order 8) before Elements
            int idxPattern = json.IndexOf("\"FillPatternElements\"");
            int idxMat = json.IndexOf("\"Materials\"");
            int idxRegion = json.IndexOf("\"FilledRegionTypes\"");
            int idxElements = json.IndexOf("\"Elements\"");

            Assert.IsTrue(idxPattern < idxMat, "FillPatternElements must precede Materials.");
            Assert.IsTrue(idxMat < idxRegion, "Materials must precede FilledRegionTypes.");
            Assert.IsTrue(idxRegion < idxElements, "FilledRegionTypes must precede Elements.");
        }

        [Test]
        public void PocoJsonSerializer_ToJson_SortsBucketKeysDeterministicallyAndHandlesDuplicatesLastInWins()
        {
            // Arrange
            SerializationResultModel.LogWarning("Stale warning from earlier call");
            var matB = new MaterialModel { Name = "b_Material", Class = "Autodesk.Revit.DB.Material" };
            var matA = new MaterialModel { Name = "a_Material", Class = "Autodesk.Revit.DB.Material" };
            var matADup = new MaterialModel { Name = "a_Material", Class = "Autodesk.Revit.DB.Material", UniqueId = "last-in-wins-uid" };

            var list = new List<ObjectModel> { matB, matA, matADup };

            // Act
            string json = PocoJsonSerializer.ToJson(list);

            // Assert
            Assert.IsNotNull(json);
            Assert.AreEqual(1, SerializationResultModel.CurrentThreadWarnings.Count, "Warning must be logged only for current ToJson call without leaking stale warnings.");
            Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings[0].Contains("Duplicate key 'a_Material'"), "Warning must mention duplicate key.");
            Assert.IsTrue(json.Contains("\"last-in-wins-uid\""), "Last-in-wins entry must be preserved.");

            int idxA = json.IndexOf("\"a_Material\"");
            int idxB = json.IndexOf("\"b_Material\"");
            Assert.IsTrue(idxA < idxB, "Keys must be sorted deterministically OrdinalIgnoreCase.");
        }

        [Test]
        public void PocoJsonSerializer_FromJson_HandlesLegacyBucketsAndHydratesPolymorphically()
        {
            // Arrange - JSON with legacy 'FillRegionTypes', legacy 'GridTypes', legacy TextElementType inside 'ElementTypes', and ViewTemplates
            string json = @"{
                ""FillRegionTypes"": {
                    ""LegacyRegion"": {
                        ""Name"": ""LegacyRegion"",
                        ""Id"": 101
                    }
                },
                ""GridTypes"": {
                    ""LegacyGrid"": {
                        ""Name"": ""LegacyGrid"",
                        ""Id"": 102
                    }
                },
                ""ElementTypes"": {
                    ""LegacyTextElement"": {
                        ""Class"": ""Autodesk.Revit.DB.TextElementType"",
                        ""Name"": ""LegacyTextElement"",
                        ""Id"": 103
                    }
                },
                ""ViewTemplates"": {
                    ""PlanTemplate"": {
                        ""Class"": ""Autodesk.Revit.DB.ViewPlan"",
                        ""Name"": ""PlanTemplate"",
                        ""Id"": 104
                    }
                }
            }";

            // Act
            var models = PocoJsonSerializer.FromJson(json).ToList();

            // Assert
            Assert.AreEqual(4, models.Count, "All 4 entries across legacy and current buckets must be deserialized.");

            var region = models.Find(m => m.Name == "LegacyRegion");
            Assert.IsNotNull(region);
            Assert.IsInstanceOf<FilledRegionTypeModel>(region, "FillRegionTypes must hydrate to FilledRegionTypeModel.");
            Assert.AreEqual("Autodesk.Revit.DB.FilledRegionType", region!.Class, "Default Class must be inferred when omitted.");

            var grid = models.Find(m => m.Name == "LegacyGrid");
            Assert.IsNotNull(grid);
            Assert.IsInstanceOf<ElementTypeModel>(grid, "GridTypes must hydrate to ElementTypeModel.");
            Assert.AreEqual("Autodesk.Revit.DB.GridType", grid!.Class, "Default GridType class must be inferred when omitted.");

            var textElem = models.Find(m => m.Name == "LegacyTextElement");
            Assert.IsNotNull(textElem);
            Assert.AreEqual("Autodesk.Revit.DB.TextElementType", textElem!.Class, "TextElementType must be preserved from ElementTypes.");

            var template = models.Find(m => m.Name == "PlanTemplate") as ViewModel;
            Assert.IsNotNull(template, "ViewPlan class in ViewTemplates must hydrate to ViewModel.");
            Assert.IsTrue(template!.IsViewTemplate, "IsViewTemplate must be forced to true for ViewTemplates entries.");
            Assert.IsTrue(((ElementModel)template).IsTemplate, "ElementModel.IsTemplate must be forced to true for ViewTemplates entries.");
        }

        [Test]
        public void PocoJsonSerializer_FromJson_MigratesAll26LegacyBucketsWithPolymorphicSubclassesAndInferredClass()
        {
            // Arrange - Legacy JSON with all 26 legacy bucket names, plain Name keys, omitted .Class,
            // legacy 'FillRegionTypes' bucket, retired marker buckets, and specialized subclass properties.
            string json = @"{
                ""FillPatternElements"": {
                    ""Pattern1"": { ""Name"": ""Pattern1"", ""Pattern"": { ""Target"": ""Model"" } }
                },
                ""LinePatternElements"": {
                    ""Line1"": { ""Name"": ""Line1"", ""Segments"": [ { ""Type"": ""Dash"", ""Length"": 0.5 } ] }
                },
                ""PropertySetElements"": {
                    ""Asset1"": { ""Name"": ""Asset1"" }
                },
                ""Materials"": {
                    ""Material1"": { ""Name"": ""Material1"", ""Color"": { ""Red"": 255, ""Green"": 0, ""Blue"": 0 } }
                },
                ""ElementTypes"": {
                    ""LegacyTextLabel"": { ""Class"": ""Autodesk.Revit.DB.TextElementType"", ""Name"": ""LegacyTextLabel"" },
                    ""DoorSymbol"": { ""Name"": ""DoorSymbol"", ""FamilyName"": ""Single-Flush"" }
                },
                ""Categories"": {
                    ""Walls"": { ""Name"": ""Walls"", ""CategoryType"": ""Model"" }
                },
                ""HostObjTypes"": {
                    ""Wall1"": { ""Name"": ""Wall1"", ""Structure"": { ""Layers"": [ { ""Width"": 0.8, ""Priority"": 3 } ] } }
                },
                ""FillRegionTypes"": {
                    ""LegacyRegion"": { ""Name"": ""LegacyRegion"", ""ForegroundPatternId"": { ""Id"": 123 } }
                },
                ""DimensionTypes"": {
                    ""Dim1"": { ""Name"": ""Dim1"", ""DimensionStyle"": ""Linear"" }
                },
                ""TextNoteTypes"": {
                    ""Note1"": { ""Name"": ""Note1"" }
                },
                ""ViewTemplates"": {
                    ""PlanTemplate"": { ""Class"": ""Autodesk.Revit.DB.ViewPlan"", ""Name"": ""PlanTemplate"" }
                },
                ""Views"": {
                    ""Sheet1"": { ""Class"": ""Autodesk.Revit.DB.ViewSheet"", ""Name"": ""Sheet1"" },
                    ""Schedule1"": { ""Class"": ""Autodesk.Revit.DB.ViewSchedule"", ""Name"": ""Schedule1"" }
                },
                ""GridTypes"": {
                    ""Grid1"": { ""Name"": ""Grid1"" }
                },
                ""LevelTypes"": {
                    ""Level1"": { ""Name"": ""Level1"" }
                },
                ""CurtainSystemTypes"": {
                    ""Curtain1"": { ""Name"": ""Curtain1"", ""Structure"": { ""Layers"": [ { ""Width"": 0.5 } ] } }
                },
                ""MullionTypes"": {
                    ""Mullion1"": { ""Name"": ""Mullion1"" }
                },
                ""FasciaTypes"": {
                    ""Fascia1"": { ""Name"": ""Fascia1"" }
                },
                ""GutterTypes"": {
                    ""Gutter1"": { ""Name"": ""Gutter1"" }
                },
                ""ViewFamilyTypes"": {
                    ""VFT1"": { ""Name"": ""VFT1"" }
                },
                ""BrowserOrganizations"": {
                    ""Org1"": { ""Name"": ""Org1"" }
                },
                ""ParameterElements"": {
                    ""Param1"": { ""Name"": ""Param1"", ""IsInstanceBinding"": true }
                },
                ""TextElementTypes"": {
                    ""TextLabel1"": { ""Name"": ""TextLabel1"" }
                },
                ""ModelTextTypes"": {
                    ""ModelText1"": { ""Name"": ""ModelText1"" }
                },
                ""ParameterFilters"": {
                    ""Filter1"": { ""Name"": ""Filter1"" }
                },
                ""SpotDimensionTypes"": {
                    ""Spot1"": { ""Name"": ""Spot1"" }
                },
                ""ToposolidTypes"": {
                    ""Topo1"": { ""Name"": ""Topo1"", ""Structure"": { ""Layers"": [ { ""Width"": 1.2 } ] } }
                }
            }";

            // Act
            var models = PocoJsonSerializer.FromJson(json).ToList();

            // Assert - All 28 entries across all 26 buckets must be deserialized
            Assert.AreEqual(28, models.Count, "All 28 entries across 26 buckets must deserialize.");

            // 1. FillPatternElementModel
            var pattern = models.Find(m => m.Name == "Pattern1") as FillPatternElementModel;
            Assert.IsNotNull(pattern);
            Assert.AreEqual("Autodesk.Revit.DB.FillPatternElement", pattern!.Class);
            Assert.IsNotNull(pattern.Pattern);
            Assert.AreEqual("Model", pattern.Pattern!.Target);

            // 2. LinePatternElementModel
            var line = models.Find(m => m.Name == "Line1") as LinePatternElementModel;
            Assert.IsNotNull(line);
            Assert.AreEqual("Autodesk.Revit.DB.LinePatternElement", line!.Class);
            Assert.AreEqual(1, line.Segments.Count);

            // 3. PropertySetElementModel
            var asset = models.Find(m => m.Name == "Asset1") as PropertySetElementModel;
            Assert.IsNotNull(asset);
            Assert.AreEqual("Autodesk.Revit.DB.PropertySetElement", asset!.Class);

            // 4. MaterialModel
            var mat = models.Find(m => m.Name == "Material1") as MaterialModel;
            Assert.IsNotNull(mat);
            Assert.AreEqual("Autodesk.Revit.DB.Material", mat!.Class);
            Assert.AreEqual(255, mat.Color?.Red);

            // 5. ElementTypes: DoorSymbol & LegacyTextLabel
            var door = models.Find(m => m.Name == "DoorSymbol") as ElementTypeModel;
            Assert.IsNotNull(door);
            Assert.AreEqual("Autodesk.Revit.DB.FamilySymbol", door!.Class, "Default Class for ElementTypes must be FamilySymbol.");

            var textLabel = models.Find(m => m.Name == "LegacyTextLabel") as ElementTypeModel;
            Assert.IsNotNull(textLabel);
            Assert.AreEqual("Autodesk.Revit.DB.TextElementType", textLabel!.Class, "TextElementType must be preserved from ElementTypes.");

            // 6. CategoryModel
            var cat = models.Find(m => m.Name == "Walls") as CategoryModel;
            Assert.IsNotNull(cat);
            Assert.AreEqual("Built-In Categories", cat!.Class);

            // 7. HostObjTypeModel (Wall) with Structure + unconditional Priority preserved
            var wall = models.Find(m => m.Name == "Wall1") as HostObjTypeModel;
            Assert.IsNotNull(wall);
            Assert.AreEqual("Autodesk.Revit.DB.WallType", wall!.Class);
            Assert.IsNotNull(wall.Structure, "HostObjTypeModel.Structure must be preserved.");
            Assert.AreEqual(1, wall.Structure!.Layers.Count);
            Assert.AreEqual(0.8, wall.Structure!.Layers[0].Width);
            Assert.AreEqual(3, wall.Structure!.Layers[0].Priority);

            // 8. FilledRegionTypeModel (from legacy 'FillRegionTypes' bucket)
            var region = models.Find(m => m.Name == "LegacyRegion") as FilledRegionTypeModel;
            Assert.IsNotNull(region, "FillRegionTypes must hydrate to FilledRegionTypeModel.");
            Assert.AreEqual("Autodesk.Revit.DB.FilledRegionType", region!.Class);
            Assert.IsNotNull(region.ForegroundPatternId, "ForegroundPatternId must be preserved on FilledRegionTypeModel.");
            Assert.AreEqual(123, region.ForegroundPatternId!.Id);

            // 9. DimensionTypeModel with DimensionStyle preserved
            var dim = models.Find(m => m.Name == "Dim1") as DimensionTypeModel;
            Assert.IsNotNull(dim);
            Assert.AreEqual("Autodesk.Revit.DB.DimensionType", dim!.Class);
            Assert.AreEqual("Linear", dim.DimensionStyle, "DimensionStyle must be preserved on DimensionTypeModel.");

            // 10. TextNoteType (ElementTypeModel)
            var note = models.Find(m => m.Name == "Note1") as ElementTypeModel;
            Assert.IsNotNull(note);
            Assert.AreEqual("Autodesk.Revit.DB.TextNoteType", note!.Class);

            // 11. ViewTemplates: unified ViewModel with IsViewTemplate = true and ElementModel.IsTemplate = true
            var planTemplate = models.Find(m => m.Name == "PlanTemplate") as ViewModel;
            Assert.IsNotNull(planTemplate, "ViewPlan in ViewTemplates must hydrate to ViewModel.");
            Assert.IsTrue(planTemplate!.IsViewTemplate, "IsViewTemplate must be true for ViewTemplates.");
            Assert.IsTrue(((ElementModel)planTemplate).IsTemplate, "ElementModel.IsTemplate must be true for ViewTemplates.");

            // 12. Views: unified ViewModel for Sheet and Schedule
            var sheet = models.Find(m => m.Name == "Sheet1") as ViewModel;
            Assert.IsNotNull(sheet, "ViewSheet must hydrate to ViewModel.");
            Assert.AreEqual("Autodesk.Revit.DB.ViewSheet", sheet!.Class);
            Assert.IsFalse(sheet.IsViewTemplate);

            var schedule = models.Find(m => m.Name == "Schedule1") as ViewModel;
            Assert.IsNotNull(schedule, "ViewSchedule must hydrate to ViewModel.");
            Assert.IsFalse(schedule!.IsViewTemplate);

            // 13. GridTypes (retired marker -> ElementTypeModel)
            var grid = models.Find(m => m.Name == "Grid1") as ElementTypeModel;
            Assert.IsNotNull(grid);
            Assert.AreEqual("Autodesk.Revit.DB.GridType", grid!.Class);

            // 14. LevelTypes (retired marker -> ElementTypeModel)
            var level = models.Find(m => m.Name == "Level1") as ElementTypeModel;
            Assert.IsNotNull(level);
            Assert.AreEqual("Autodesk.Revit.DB.LevelType", level!.Class);

            // 15. CurtainSystemTypes (retired marker -> HostObjTypeModel with Structure)
            var curtain = models.Find(m => m.Name == "Curtain1") as HostObjTypeModel;
            Assert.IsNotNull(curtain);
            Assert.AreEqual("Autodesk.Revit.DB.CurtainSystemType", curtain!.Class);
            Assert.IsNotNull(curtain.Structure);
            Assert.AreEqual(1, curtain.Structure!.Layers.Count);
            Assert.AreEqual(0.5, curtain.Structure!.Layers[0].Width);

            // 16. MullionTypes (retired marker -> HostObjTypeModel)
            var mullion = models.Find(m => m.Name == "Mullion1") as HostObjTypeModel;
            Assert.IsNotNull(mullion);
            Assert.AreEqual("Autodesk.Revit.DB.MullionType", mullion!.Class);

            // 17. FasciaTypes (retired marker -> HostObjTypeModel)
            var fascia = models.Find(m => m.Name == "Fascia1") as HostObjTypeModel;
            Assert.IsNotNull(fascia);
            Assert.AreEqual("Autodesk.Revit.DB.Architecture.FasciaType", fascia!.Class);

            // 18. GutterTypes (retired marker -> HostObjTypeModel)
            var gutter = models.Find(m => m.Name == "Gutter1") as HostObjTypeModel;
            Assert.IsNotNull(gutter);
            Assert.AreEqual("Autodesk.Revit.DB.Architecture.GutterType", gutter!.Class);

            // 19. ViewFamilyTypes (retired marker -> ElementTypeModel)
            var vft = models.Find(m => m.Name == "VFT1") as ElementTypeModel;
            Assert.IsNotNull(vft);
            Assert.AreEqual("Autodesk.Revit.DB.ViewFamilyType", vft!.Class);

            // 20. BrowserOrganizations
            var org = models.Find(m => m.Name == "Org1") as BrowserOrganizationModel;
            Assert.IsNotNull(org);
            Assert.AreEqual("Autodesk.Revit.DB.BrowserOrganization", org!.Class);

            // 21. ParameterElements
            var param = models.Find(m => m.Name == "Param1") as ParameterElementModel;
            Assert.IsNotNull(param);
            Assert.AreEqual("Autodesk.Revit.DB.ParameterElement", param!.Class);
            Assert.IsTrue(param.IsInstanceBinding);

            // 22. TextElementTypes
            var textElem = models.Find(m => m.Name == "TextLabel1") as ElementTypeModel;
            Assert.IsNotNull(textElem);
            Assert.AreEqual("Autodesk.Revit.DB.TextElementType", textElem!.Class);

            // 23. ModelTextTypes
            var modelText = models.Find(m => m.Name == "ModelText1") as ElementTypeModel;
            Assert.IsNotNull(modelText);
            Assert.AreEqual("Autodesk.Revit.DB.ModelTextType", modelText!.Class);

            // 24. ParameterFilters
            var filter = models.Find(m => m.Name == "Filter1") as ParameterFilterElementModel;
            Assert.IsNotNull(filter);
            Assert.AreEqual("Autodesk.Revit.DB.ParameterFilterElement", filter!.Class);

            // 25. SpotDimensionTypes
            var spot = models.Find(m => m.Name == "Spot1") as ElementTypeModel;
            Assert.IsNotNull(spot);
            Assert.AreEqual("Autodesk.Revit.DB.SpotDimensionType", spot!.Class);

            // 26. ToposolidTypes
            var topo = models.Find(m => m.Name == "Topo1") as HostObjTypeModel;
            Assert.IsNotNull(topo);
            Assert.AreEqual("Autodesk.Revit.DB.ToposolidType", topo!.Class);
            Assert.IsNotNull(topo.Structure);
            Assert.AreEqual(1, topo.Structure!.Layers.Count);
            Assert.AreEqual(1.2, topo.Structure!.Layers[0].Width);
        }

        [Test]
        public void PocoJsonSerializer_FromJson_HandlesCorruptAndEmptyJsonCleanly_AndResetsWarningsPerCall()
        {
            SerializationResultModel.LogWarning("Stale prior warning");

            // Empty / whitespace / null / invalid strings
            Assert.IsEmpty(PocoJsonSerializer.FromJson(string.Empty));
            Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings, "FromJson must clear prior thread warnings on each call.");
            Assert.IsEmpty(PocoJsonSerializer.FromJson("   "));
            Assert.IsEmpty(PocoJsonSerializer.FromJson(null!));
            Assert.IsEmpty(PocoJsonSerializer.FromJson("{}"));
            Assert.IsEmpty(PocoJsonSerializer.FromJson("[]"));
            Assert.IsEmpty(PocoJsonSerializer.FromJson("not valid json at all"));

            // JSON with null property values, non-JObject dictionary values, and a corrupt item alongside valid items
            string mixedJson = @"{
                ""NullBucket"": null,
                ""PrimitiveBucket"": 12345,
                ""TextNoteTypes"": {
                    ""ValidNote"": { ""Name"": ""ValidNote"", ""Id"": 10 },
                    ""CorruptNote"": ""just a string value instead of an object"",
                    ""CorruptIdNote"": { ""Name"": ""CorruptIdNote"", ""Id"": ""not_a_long"" },
                    ""AnotherValid"": { ""Name"": ""AnotherValid"", ""Id"": 20 }
                }
            }";

            var results = PocoJsonSerializer.FromJson(mixedJson).ToList();
            Assert.AreEqual(2, results.Count, "Should recover cleanly and deserialize only valid entries.");
            Assert.IsTrue(results.Any(m => m.Name == "ValidNote"));
            Assert.IsTrue(results.Any(m => m.Name == "AnotherValid"));
            Assert.AreEqual(1, SerializationResultModel.CurrentThreadWarnings.Count, "Corrupt entry must log a single warning.");

            // Constructing SerializationResultModel must drain thread warnings so subsequent results do not inherit them
            var firstResult = new SerializationResultModel(results[0]);
            Assert.AreEqual(1, firstResult.Warnings.Count);
            Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings);

            var secondResult = new SerializationResultModel(results[1]);
            Assert.IsEmpty(secondResult.Warnings, "Subsequent SerializationResultModel must not inherit warnings from previous operations.");
        }

        [Test]
        public void ToJson_FromJson_PreservesCollidingNamesAcrossBucketsAndCompositeKeys()
        {
            // Arrange
            // 1. DimensionTypes: Linear vs Angular "Standard" + internal "Linear Dimension Style" (which must be excluded)
            var dimLinear = new DimensionTypeModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.DimensionType",
                DimensionStyle = "Linear"
            };
            var dimAngular = new DimensionTypeModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.DimensionType",
                DimensionStyle = "Angular"
            };
            var dimInternal = new DimensionTypeModel
            {
                Name = DimensionTypeModel.InternalDimStyleName,
                Class = "Autodesk.Revit.DB.DimensionType",
                DimensionStyle = "Linear"
            };

            // 2. FillPatternElements: Drafting vs Model "Crosshatch"
            var fpDrafting = new FillPatternElementModel
            {
                Name = "Crosshatch",
                Class = "Autodesk.Revit.DB.FillPatternElement",
                Pattern = new FillPatternModel { Name = "Crosshatch", Target = "Drafting", HostOrientation = "ToHost" }
            };
            var fpModel = new FillPatternElementModel
            {
                Name = "Crosshatch",
                Class = "Autodesk.Revit.DB.FillPatternElement",
                Pattern = new FillPatternModel { Name = "Crosshatch", Target = "Model", HostOrientation = "ToHost" }
            };

            // 3. Categories: "SubA" across "Walls" vs "Floors" + empty parent category fallback
            var catWalls = new CategoryModel
            {
                Name = "SubA",
                Class = "Autodesk.Revit.DB.Category",
                CategoryId = new CategoryIdModel
                {
                    Name = "SubA",
                    ParentCategory = new CategoryIdModel { Name = "Walls", BuiltInCategoryName = "OST_Walls", Id = -2000011 }
                }
            };
            var catFloors = new CategoryModel
            {
                Name = "SubA",
                Class = "Autodesk.Revit.DB.Category",
                CategoryId = new CategoryIdModel
                {
                    Name = "SubA",
                    ParentCategory = new CategoryIdModel { Name = "Floors", BuiltInCategoryName = "OST_Floors", Id = -2000032 }
                }
            };
            var catTopLevel = new CategoryModel
            {
                Name = "TopLevelCat",
                Class = "Autodesk.Revit.DB.Category",
                CategoryId = new CategoryIdModel { Name = "TopLevelCat" }
            };

            // 4. Multi-family system buckets: HostObjTypes "Partition" (Basic Wall vs Curtain Wall) + empty FamilyName fallback
            var hostBasic = new HostObjTypeModel
            {
                Name = "Partition",
                Class = "Autodesk.Revit.DB.WallType",
                FamilyName = "Basic Wall"
            };
            var hostCurtain = new HostObjTypeModel
            {
                Name = "Partition",
                Class = "Autodesk.Revit.DB.WallType",
                FamilyName = "Curtain Wall"
            };
            var hostEmptyFamily = new HostObjTypeModel
            {
                Name = "BareWall",
                Class = "Autodesk.Revit.DB.WallType",
                FamilyName = "" // empty prefix fallback to bare "{Name}"
            };

            // 5. SpotDimensionTypes: "Standard" across "Spot Elevations" vs "Spot Coordinates"
            var spotElevation = new ElementTypeModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.SpotDimensionType",
                FamilyName = "Spot Elevations"
            };
            var spotCoord = new ElementTypeModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.SpotDimensionType",
                FamilyName = "Spot Coordinates"
            };

            var inputModels = new List<ObjectModel>
            {
                dimLinear, dimAngular, dimInternal,
                fpDrafting, fpModel,
                catWalls, catFloors, catTopLevel,
                hostBasic, hostCurtain, hostEmptyFamily,
                spotElevation, spotCoord
            };

            // Act: ToJson
            string json = PocoJsonSerializer.ToJson(inputModels);

            // Assert: verify JSON keys and exclusion
            var root = JObject.Parse(json);

            // DimensionTypes
            Assert.IsNotNull(root["DimensionTypes"]);
            var dimDict = (JObject)root["DimensionTypes"]!;
            Assert.IsTrue(dimDict.ContainsKey("[Linear]_Standard"), "DimensionTypes must have [Linear]_Standard key.");
            Assert.IsTrue(dimDict.ContainsKey("[Angular]_Standard"), "DimensionTypes must have [Angular]_Standard key.");
            Assert.IsFalse(dimDict.ContainsKey(DimensionTypeModel.InternalDimStyleName), "Internal dimension style must be excluded.");
            Assert.AreEqual(2, dimDict.Count);

            // FillPatternElements
            Assert.IsNotNull(root["FillPatternElements"]);
            var fpDict = (JObject)root["FillPatternElements"]!;
            Assert.IsTrue(fpDict.ContainsKey("[Drafting]_Crosshatch"), "FillPatternElements must have [Drafting]_Crosshatch key.");
            Assert.IsTrue(fpDict.ContainsKey("[Model]_Crosshatch"), "FillPatternElements must have [Model]_Crosshatch key.");
            Assert.AreEqual(2, fpDict.Count);

            // Categories
            Assert.IsNotNull(root["Categories"]);
            var catDict = (JObject)root["Categories"]!;
            Assert.IsTrue(catDict.ContainsKey("[Walls]_SubA"), "Categories must have [Walls]_SubA key.");
            Assert.IsTrue(catDict.ContainsKey("[Floors]_SubA"), "Categories must have [Floors]_SubA key.");
            Assert.IsTrue(catDict.ContainsKey("TopLevelCat"), "Category with empty prefix must fall back to bare '{Name}'.");
            Assert.AreEqual(3, catDict.Count);

            // HostObjTypes
            Assert.IsNotNull(root["HostObjTypes"]);
            var hostDict = (JObject)root["HostObjTypes"]!;
            Assert.IsTrue(hostDict.ContainsKey("[Basic Wall]_Partition"), "HostObjTypes must have [Basic Wall]_Partition key.");
            Assert.IsTrue(hostDict.ContainsKey("[Curtain Wall]_Partition"), "HostObjTypes must have [Curtain Wall]_Partition key.");
            Assert.IsTrue(hostDict.ContainsKey("BareWall"), "HostObjType with empty FamilyName must fall back to bare '{Name}'.");
            Assert.AreEqual(3, hostDict.Count);

            // SpotDimensionTypes
            Assert.IsNotNull(root["SpotDimensionTypes"]);
            var spotDict = (JObject)root["SpotDimensionTypes"]!;
            Assert.IsTrue(spotDict.ContainsKey("[Spot Elevations]_Standard"), "SpotDimensionTypes must have [Spot Elevations]_Standard key.");
            Assert.IsTrue(spotDict.ContainsKey("[Spot Coordinates]_Standard"), "SpotDimensionTypes must have [Spot Coordinates]_Standard key.");
            Assert.AreEqual(2, spotDict.Count);

            // Act: FromJson
            var deserialized = PocoJsonSerializer.FromJson(json).ToList();

            // Assert: verify polymorphic hydration and count preservation
            Assert.AreEqual(12, deserialized.Count, "All 12 valid entries must deserialize without collision drops.");

            var deserializedDims = deserialized.OfType<DimensionTypeModel>().ToList();
            Assert.AreEqual(2, deserializedDims.Count);
            Assert.IsTrue(deserializedDims.Any(d => d.DimensionStyle == "Linear" && d.Name == "Standard"));
            Assert.IsTrue(deserializedDims.Any(d => d.DimensionStyle == "Angular" && d.Name == "Standard"));

            var deserializedFps = deserialized.OfType<FillPatternElementModel>().ToList();
            Assert.AreEqual(2, deserializedFps.Count);
            Assert.IsTrue(deserializedFps.Any(f => f.Pattern?.Target == "Drafting" && f.Name == "Crosshatch"));
            Assert.IsTrue(deserializedFps.Any(f => f.Pattern?.Target == "Model" && f.Name == "Crosshatch"));

            var deserializedCats = deserialized.OfType<CategoryModel>().ToList();
            Assert.AreEqual(3, deserializedCats.Count);
            Assert.IsTrue(deserializedCats.Any(c => c.CategoryId?.ParentCategory?.Name == "Walls" && c.Name == "SubA"));
            Assert.IsTrue(deserializedCats.Any(c => c.CategoryId?.ParentCategory?.Name == "Floors" && c.Name == "SubA"));
            Assert.IsTrue(deserializedCats.Any(c => c.Name == "TopLevelCat"));

            var deserializedHosts = deserialized.OfType<HostObjTypeModel>().ToList();
            Assert.AreEqual(3, deserializedHosts.Count);
            Assert.IsTrue(deserializedHosts.Any(h => h.FamilyName == "Basic Wall" && h.Name == "Partition"));
            Assert.IsTrue(deserializedHosts.Any(h => h.FamilyName == "Curtain Wall" && h.Name == "Partition"));
            Assert.IsTrue(deserializedHosts.Any(h => h.Name == "BareWall"));

            var deserializedSpots = deserialized.Where(m => m.Class == "Autodesk.Revit.DB.SpotDimensionType").OfType<ElementTypeModel>().ToList();
            Assert.AreEqual(2, deserializedSpots.Count);
            Assert.IsTrue(deserializedSpots.Any(s => s.FamilyName == "Spot Elevations" && s.Name == "Standard"));
            Assert.IsTrue(deserializedSpots.Any(s => s.FamilyName == "Spot Coordinates" && s.Name == "Standard"));
        }

        [Test]
        public void PocoJsonSerializer_ToJson_FamilySymbolCompositeKeysAndFallbacksAndRoundTrip()
        {
            var models = new List<ObjectModel>
            {
                new ElementTypeModel
                {
                    Name = "Standard",
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = "Doors",
                    FamilyName = "Single-Flush"
                },
                new ElementTypeModel
                {
                    Name = "Standard",
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = "Doors",
                    FamilyName = "Double-Flush"
                },
                new ElementTypeModel
                {
                    Name = "Standard",
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = "Windows",
                    FamilyName = "Single-Flush"
                },
                new ElementTypeModel
                {
                    Name = "CatOnlySymbol",
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = "Furniture",
                    FamilyName = ""
                },
                new ElementTypeModel
                {
                    Name = "FamOnlySymbol",
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = "",
                    FamilyName = "Casework"
                },
                new ElementTypeModel
                {
                    Name = "BareSymbol",
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = "",
                    FamilyName = ""
                }
            };

            string json = PocoJsonSerializer.ToJson(models);
            var root = JObject.Parse(json);
            var elemTypes = (JObject)root["ElementTypes"]!;
            Assert.IsNotNull(elemTypes);
            Assert.AreEqual(6, elemTypes.Count);
            Assert.IsTrue(elemTypes.ContainsKey("[Doors | Single-Flush]_Standard"));
            Assert.IsTrue(elemTypes.ContainsKey("[Doors | Double-Flush]_Standard"));
            Assert.IsTrue(elemTypes.ContainsKey("[Windows | Single-Flush]_Standard"));
            Assert.IsTrue(elemTypes.ContainsKey("[Furniture]_CatOnlySymbol"));
            Assert.IsTrue(elemTypes.ContainsKey("[Casework]_FamOnlySymbol"));
            Assert.IsTrue(elemTypes.ContainsKey("BareSymbol"));

            var roundTripped = PocoJsonSerializer.FromJson(json).OfType<ElementTypeModel>().ToList();
            Assert.AreEqual(6, roundTripped.Count);
            Assert.IsTrue(roundTripped.Any(m => m.Category == "Doors" && m.FamilyName == "Single-Flush" && m.Name == "Standard"));
            Assert.IsTrue(roundTripped.Any(m => m.Category == "Doors" && m.FamilyName == "Double-Flush" && m.Name == "Standard"));
            Assert.IsTrue(roundTripped.Any(m => m.Category == "Windows" && m.FamilyName == "Single-Flush" && m.Name == "Standard"));
        }

        [Test]
        public void PocoJsonSerializer_ToJson_ViewFamilyTypeCompositeKeysAndNullOmissionAndRoundTrip()
        {
            var vftFloor = new ElementTypeModel
            {
                Name = "Architectural Plan",
                Class = "Autodesk.Revit.DB.ViewFamilyType",
                FamilyName = "Floor Plan",
                ViewFamily = "FloorPlan"
            };
            var vftCeiling = new ElementTypeModel
            {
                Name = "Architectural Plan",
                Class = "Autodesk.Revit.DB.ViewFamilyType",
                FamilyName = "Ceiling Plan",
                ViewFamily = "CeilingPlan"
            };
            var vftLegacyFallback = new ElementTypeModel
            {
                Name = "Legacy Detail",
                Class = "Autodesk.Revit.DB.ViewFamilyType",
                FamilyName = "Detail",
                ViewFamily = null
            };
            var nonVft = new ElementTypeModel
            {
                Name = "Grid 1",
                Class = "Autodesk.Revit.DB.GridType",
                ViewFamily = null
            };

            string json = PocoJsonSerializer.ToJson(new ObjectModel[] { vftFloor, vftCeiling, vftLegacyFallback, nonVft });
            var root = JObject.Parse(json);

            // Null ViewFamily must be omitted from JSON
            var gridEntry = (JObject)root["GridTypes"]!["Grid 1"]!;
            Assert.IsFalse(gridEntry.ContainsKey("ViewFamily"), "ViewFamily must be omitted from JSON when null.");

            var vftDict = (JObject)root["ViewFamilyTypes"]!;
            Assert.AreEqual(3, vftDict.Count);
            Assert.IsTrue(vftDict.ContainsKey("[FloorPlan]_Architectural Plan"));
            Assert.IsTrue(vftDict.ContainsKey("[CeilingPlan]_Architectural Plan"));
            Assert.IsTrue(vftDict.ContainsKey("[Detail]_Legacy Detail"));
            Assert.AreEqual("FloorPlan", vftDict["[FloorPlan]_Architectural Plan"]!["ViewFamily"]?.ToString());
            Assert.IsFalse(((JObject)vftDict["[Detail]_Legacy Detail"]!).ContainsKey("ViewFamily"));

            var roundTripped = PocoJsonSerializer.FromJson(json).OfType<ElementTypeModel>().ToList();
            Assert.AreEqual(4, roundTripped.Count);
            Assert.IsTrue(roundTripped.Any(m => m.ViewFamily == "FloorPlan" && m.Name == "Architectural Plan"));
            Assert.IsTrue(roundTripped.Any(m => m.ViewFamily == "CeilingPlan" && m.Name == "Architectural Plan"));
            Assert.IsTrue(roundTripped.Any(m => m.ViewFamily == null && m.FamilyName == "Detail" && m.Name == "Legacy Detail"));
        }

        [Test]
        public void PocoJsonSerializer_FromJson_HydratesCanonicalViewModelWithParameterIdModels()
        {
            string sharedGuid = "a1b2c3d4-e5f6-4789-9012-abcdef123456";
            string json = $@"{{
                ""ViewTemplates"": {{
                    ""Canonical Plan Template"": {{
                        ""Class"": ""Autodesk.Revit.DB.ViewPlan"",
                        ""Name"": ""Canonical Plan Template"",
                        ""IsViewTemplate"": true,
                        ""PlanSettings"": {{
                            ""ViewRange"": {{
                                ""TopOffset"": 7.5,
                                ""CutPlaneOffset"": 4.0,
                                ""BottomOffset"": 0.0,
                                ""ViewDepthOffset"": 0.0
                            }},
                            ""UnderlayOrientation"": {{
                                ""Type"": ""Autodesk.Revit.DB.UnderlayOrientation"",
                                ""Value"": ""LookUp""
                            }}
                        }},
                        ""NonControlledParameterIds"": [
                            {{ ""BuiltInParameterName"": ""VIEW_SCALE"", ""Id"": -1005150 }},
                            {{ ""SharedGuid"": ""{sharedGuid}"", ""Name"": ""Studio_Note"" }}
                        ]
                    }}
                }}
            }}";

            var models = PocoJsonSerializer.FromJson(json).ToList();
            Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings);
            Assert.AreEqual(1, models.Count);

            var planTemplate = models.OfType<ViewModel>().Single();
            Assert.AreEqual("Autodesk.Revit.DB.ViewPlan", planTemplate.Class);
            Assert.IsTrue(planTemplate.IsViewTemplate);
            Assert.IsTrue(((ElementModel)planTemplate).IsTemplate);
            Assert.AreEqual(2, planTemplate.NonControlledParameterIds.Count);
            Assert.AreEqual("VIEW_SCALE", planTemplate.NonControlledParameterIds[0].BuiltInParameterName);
            Assert.AreEqual(-1005150L, planTemplate.NonControlledParameterIds[0].Id);
            Assert.AreEqual(sharedGuid, planTemplate.NonControlledParameterIds[1].SharedGuid);
            Assert.AreEqual("Studio_Note", planTemplate.NonControlledParameterIds[1].Name);
        }

        [Test]
        public void PocoJsonSerializer_FromJson_DoesNotMigrateLegacyIntegerNonControlledParameterIds()
        {
            string legacyJson = @"{
                ""ViewTemplates"": {
                    ""Legacy Plan Template"": {
                        ""Class"": ""ViewPlan"",
                        ""Name"": ""Legacy Plan Template"",
                        ""NonControlledParameterIds"": [-1005150]
                    }
                }
            }";

            var models = PocoJsonSerializer.FromJson(legacyJson).ToList();
            Assert.IsEmpty(models, "Legacy integer NonControlledParameterIds must fail hydration without MigrateLegacyViewJObject.");
            Assert.IsNotEmpty(SerializationResultModel.CurrentThreadWarnings);
        }

        [Test]
        public void ElementModel_ByJSON_HydratesCanonicalViewJsonWithParameterIdModel()
        {
            string canonicalViewJson = @"{
                ""Class"": ""Autodesk.Revit.DB.ViewPlan"",
                ""Name"": ""Canonical Single Plan"",
                ""IsViewTemplate"": true,
                ""PlanSettings"": {
                    ""ViewRange"": { ""TopOffset"": 9.0, ""CutPlaneOffset"": 4.0, ""BottomOffset"": 0.0, ""ViewDepthOffset"": 0.0 },
                    ""UnderlayOrientation"": { ""Type"": ""Autodesk.Revit.DB.UnderlayOrientation"", ""Value"": ""LookDown"" }
                },
                ""NonControlledParameterIds"": [
                    { ""BuiltInParameterName"": ""VIEW_SCALE"", ""Id"": -1005150 }
                ]
            }";

            ElementModel hydrated = ElementModel.ByJSON(canonicalViewJson);

            Assert.IsInstanceOf<ViewModel>(hydrated);
            var vm = (ViewModel)hydrated;
            Assert.AreEqual("Autodesk.Revit.DB.ViewPlan", vm.Class);
            Assert.IsTrue(vm.IsViewTemplate);
            Assert.IsNotNull(vm.PlanSettings);
            Assert.AreEqual(9.0, vm.PlanSettings!.ViewRange!.TopOffset);
            Assert.AreEqual("LookDown", vm.PlanSettings.UnderlayOrientation?.Value);
            Assert.AreEqual(1, vm.NonControlledParameterIds.Count);
            Assert.AreEqual("VIEW_SCALE", vm.NonControlledParameterIds[0].BuiltInParameterName);
            Assert.AreEqual(-1005150L, vm.NonControlledParameterIds[0].Id);
        }

        [Test]
        public void ViewModel_ThreeDSettings_RoundTripsCleanlyAndIsNullIgnoredWhenAbsent()
        {
            var threeDTemplate = new ViewModel
            {
                Name = "3D Isometric Template",
                Class = "Autodesk.Revit.DB.View3D",
                IsViewTemplate = true,
                IsTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "ThreeD"),
                ThreeDSettings = new ThreeDSettingsModel
                {
                    IsPerspective = false,
                    IsLocked = true,
                    IsSectionBoxActive = true,
                    SectionBox = new BoundingBoxXYZModel
                    {
                        Min = new XYZModel { X = -10.0, Y = -20.0, Z = -5.0 },
                        Max = new XYZModel { X = 10.0, Y = 20.0, Z = 15.0 }
                    }
                }
            };

            var floorPlanTemplate = new ViewModel
            {
                Name = "Floor Plan Template",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = true,
                IsTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "FloorPlan")
            };

            string json = PocoJsonSerializer.ToJson(new ObjectModel[] { threeDTemplate, floorPlanTemplate });
            Assert.IsTrue(json.Contains("\"ThreeDSettings\""), "ThreeDSettings should be serialized when present.");

            string floorPlanOnlyJson = PocoJsonSerializer.ToJson(new ObjectModel[] { floorPlanTemplate });
            Assert.IsFalse(floorPlanOnlyJson.Contains("\"ThreeDSettings\""), "ThreeDSettings should be omitted when null.");

            var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().ToList();
            var hydrated3D = hydrated.FirstOrDefault(v => v.Name == "3D Isometric Template");
            var hydratedPlan = hydrated.FirstOrDefault(v => v.Name == "Floor Plan Template");

            Assert.IsNotNull(hydrated3D);
            Assert.IsNotNull(hydrated3D!.ThreeDSettings);
            Assert.IsFalse(hydrated3D.ThreeDSettings!.IsPerspective);
            Assert.IsTrue(hydrated3D.ThreeDSettings.IsLocked);
            Assert.IsTrue(hydrated3D.ThreeDSettings.IsSectionBoxActive);
            Assert.IsNotNull(hydrated3D.ThreeDSettings.SectionBox);
            Assert.AreEqual(-10.0, hydrated3D.ThreeDSettings.SectionBox!.Min!.X);
            Assert.AreEqual(15.0, hydrated3D.ThreeDSettings.SectionBox.Max!.Z);

            Assert.IsNotNull(hydratedPlan);
            Assert.IsNull(hydratedPlan!.ThreeDSettings);
        }

        [Test]
        public void CategoryIdModel_ShouldSerializeId_PreservesNegativeBuiltInIdsAndOmitsPositiveIdsInTemplateMode()
        {
            var builtInTemplate = new CategoryIdModel { Name = "Walls", Id = -2000011, IsTemplate = true };
            var customSubcatTemplate = new CategoryIdModel { Name = "CustomSubcat", Id = 12345, IsTemplate = true };
            var customSubcatLive = new CategoryIdModel { Name = "CustomSubcat", Id = 12345, IsTemplate = false };

            var builtInObj = JObject.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(builtInTemplate));
            var customTemplateObj = JObject.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(customSubcatTemplate));
            var customLiveObj = JObject.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(customSubcatLive));

            Assert.IsTrue(builtInObj.ContainsKey("Id"), "Negative built-in CategoryIdModel.Id must be preserved in template mode.");
            Assert.AreEqual(-2000011L, (long)builtInObj["Id"]!);
            Assert.IsFalse(customTemplateObj.ContainsKey("Id"), "Positive custom CategoryIdModel.Id must be omitted in template mode.");
            Assert.IsTrue(customLiveObj.ContainsKey("Id"), "Positive CategoryIdModel.Id must be serialized in live-doc mode.");
            Assert.AreEqual(12345L, (long)customLiveObj["Id"]!);
        }

        [Test]
        public void ViewModel_NonControlledParameterIds_SerializesOnlyForViewTemplatesWhenNonEmpty()
        {
            var liveView = new ViewModel
            {
                Name = "Live Schedule",
                Class = "Autodesk.Revit.DB.ViewSchedule",
                IsViewTemplate = false,
                IsTemplate = true,
                NonControlledParameterIds = new List<ParameterIdModel>
                {
                    new ParameterIdModel { Id = -1005150L, BuiltInParameterName = "VIEW_SCALE", IsTemplate = true }
                }
            };
            var emptyTemplate = new ViewModel
            {
                Name = "Empty Template",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = true,
                IsTemplate = true
            };
            var populatedTemplate = new ViewModel
            {
                Name = "Populated Template",
                Class = "Autodesk.Revit.DB.ViewPlan",
                IsViewTemplate = true,
                IsTemplate = true,
                NonControlledParameterIds = new List<ParameterIdModel>
                {
                    new ParameterIdModel { Id = -1005150L, BuiltInParameterName = "VIEW_SCALE", IsTemplate = true }
                }
            };

            string liveJson = PocoJsonSerializer.ToJson(new ObjectModel[] { liveView });
            string emptyJson = PocoJsonSerializer.ToJson(new ObjectModel[] { emptyTemplate });
            string populatedJson = PocoJsonSerializer.ToJson(new ObjectModel[] { populatedTemplate });

            Assert.IsFalse(liveJson.Contains("\"NonControlledParameterIds\""), "Non-template ViewModels must not serialize NonControlledParameterIds.");
            Assert.IsFalse(emptyJson.Contains("\"NonControlledParameterIds\""), "Empty View Templates must not serialize NonControlledParameterIds.");
            Assert.IsTrue(populatedJson.Contains("\"NonControlledParameterIds\""), "Non-empty View Templates must serialize NonControlledParameterIds.");
        }

        [Test]
        public void ElementIdModel_ShouldSerializeUniqueId_PreservesSharedParameterGuidInTemplateMode()
        {
            string sharedGuid = "a1b2c3d4-e5f6-4789-9012-abcdef123456";
            var sharedParamId = new ElementIdModel
            {
                Id = 54321L,
                Name = "Studio_View_Discipline_Note",
                Class = "Autodesk.Revit.DB.SharedParameterElement",
                UniqueId = sharedGuid,
                IsTemplate = true
            };
            var regularElementId = new ElementIdModel
            {
                Id = 12345L,
                Name = "Level 1",
                Class = "Autodesk.Revit.DB.Level",
                UniqueId = "doc-local-unique-id",
                IsTemplate = true
            };

            var sharedObj = JObject.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(sharedParamId));
            var regularObj = JObject.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(regularElementId));

            Assert.IsTrue(sharedObj.ContainsKey("UniqueId"), "SharedParameterElement GuidValue in UniqueId must be preserved in template mode.");
            Assert.AreEqual(sharedGuid, (string)sharedObj["UniqueId"]!);
            Assert.IsFalse(sharedObj.ContainsKey("Id"), "Positive SharedParameterElement Id must still be omitted in template mode.");
            Assert.IsFalse(regularObj.ContainsKey("UniqueId"), "Non-shared ElementIdModel.UniqueId must be omitted in template mode.");
        }

        [Test]
        public void FilterRuleModel_RoundTripsParameterIdModel_RuleElementId_IsInverted_AndHasValueRules()
        {
            var filter = new ParameterFilterElementModel
            {
                Name = "CrossDoc_Filter",
                Class = "Autodesk.Revit.DB.ParameterFilterElement",
                IsTemplate = true,
                RootRule = new FilterRuleModel
                {
                    RuleType = "LogicalAnd",
                    InnerRules = new List<FilterRuleModel>
                    {
                        new FilterRuleModel
                        {
                            RuleType = "ParameterFilter",
                            ParameterId = new ParameterIdModel
                            {
                                BuiltInParameterName = "SYMBOL_ID_PARAM",
                                Id = -1002050L,
                                IsTemplate = true
                            },
                            Evaluator = "FilterElementIdRule:FilterNumericEquals",
                            RuleElementId = new ElementIdModel
                            {
                                Name = "Standard",
                                Class = "Autodesk.Revit.DB.FamilySymbol",
                                Category = "Doors",
                                FamilyName = "Single-Flush",
                                Id = 99999L,
                                IsTemplate = true
                            },
                            IsInverted = true
                        },
                        new FilterRuleModel
                        {
                            RuleType = "HasValue",
                            ParameterId = new ParameterIdModel
                            {
                                SharedGuid = "12345678-1234-1234-1234-1234567890ab",
                                Name = "FireRating",
                                StorageType = "String",
                                Id = 55555L,
                                IsTemplate = true
                            }
                        },
                        new FilterRuleModel
                        {
                            RuleType = "HasNoValue",
                            ParameterId = new ParameterIdModel
                            {
                                BuiltInParameterName = "ALL_MODEL_INSTANCE_COMMENTS",
                                Id = -1001103L,
                                IsTemplate = true
                            }
                        }
                    }
                }
            };

            string json = PocoJsonSerializer.ToJson(new ObjectModel[] { filter });
            var jRoot = JObject.Parse(json);
            var jInner = (JArray)jRoot["ParameterFilters"]!["CrossDoc_Filter"]!["RootRule"]!["InnerRules"]!;

            // Rule 0: FilterElementIdRule with IsInverted = true
            var jRule0 = (JObject)jInner[0];
            Assert.IsTrue((bool)jRule0["IsInverted"]!);
            Assert.AreEqual("Single-Flush", (string)jRule0["RuleElementId"]!["FamilyName"]!);
            Assert.IsFalse(((JObject)jRule0["RuleElementId"]!).ContainsKey("Id"), "Template RuleElementId positive Id must be omitted.");

            // Rule 1: HasValue omits IsInverted (false) and RuleElementId (null)
            var jRule1 = (JObject)jInner[1];
            Assert.AreEqual("HasValue", (string)jRule1["RuleType"]!);
            Assert.IsFalse(jRule1.ContainsKey("IsInverted"), "IsInverted must be omitted when false.");
            Assert.IsFalse(jRule1.ContainsKey("RuleElementId"), "RuleElementId must be omitted when null.");
            Assert.IsTrue(jRule1["Evaluator"] == null || jRule1["Evaluator"]!.Type == JTokenType.Null);
            Assert.IsTrue(jRule1["RuleValue"] == null || jRule1["RuleValue"]!.Type == JTokenType.Null);

            // Round-trip hydration
            var hydrated = PocoJsonSerializer.FromJson(json).OfType<ParameterFilterElementModel>().Single();
            Assert.AreEqual(3, hydrated.RootRule!.InnerRules.Count);
            Assert.AreEqual("SYMBOL_ID_PARAM", hydrated.RootRule.InnerRules[0].ParameterId?.BuiltInParameterName);
            Assert.AreEqual("Single-Flush", hydrated.RootRule.InnerRules[0].RuleElementId?.FamilyName);
            Assert.IsTrue(hydrated.RootRule.InnerRules[0].IsInverted);
            Assert.AreEqual("HasValue", hydrated.RootRule.InnerRules[1].RuleType);
            Assert.AreEqual("12345678-1234-1234-1234-1234567890ab", hydrated.RootRule.InnerRules[1].ParameterId?.SharedGuid);
            Assert.AreEqual("HasNoValue", hydrated.RootRule.InnerRules[2].RuleType);
            Assert.AreEqual("ALL_MODEL_INSTANCE_COMMENTS", hydrated.RootRule.InnerRules[2].ParameterId?.BuiltInParameterName);
        }
    }
}
