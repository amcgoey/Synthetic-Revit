using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    internal static class ElementIdTestExtensions
    {
        public static long GetIdValue(this ElementId id)
        {
#if REVIT2023
            return id.IntegerValue;
#else
            return id.Value;
#endif
        }
    }

    [TestFixture]
    [RevitAdapterTest]
    public class ViewTranslatorRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ViewPlan_ExtractAndInject_RoundtripsViaStandardSerializationEngine()
        {
            WithRolledBackDocument(doc =>
            {
                Level level;
                ViewFamilyType? floorPlanType;
                ViewPlan initialView;

                using (var t = new Transaction(doc, "Setup ViewPlan"))
                {
                    t.Start();
                    level = Level.Create(doc, 10.0);
                    floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    Assert.IsNotNull(floorPlanType, "FloorPlan ViewFamilyType not found in document.");

                    initialView = ViewPlan.Create(doc, floorPlanType!.Id, level.Id);
                    initialView.Name = "Initial_Test_FloorPlan";
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var model = engine.ByRevit(new Element[] { initialView }, doc, isTemplate: true)
                    .OfType<ViewModel>()
                    .FirstOrDefault();

                Assert.IsNotNull(model);
                Assert.AreEqual("Autodesk.Revit.DB.ViewPlan", model!.Class);
                Assert.AreEqual("Initial_Test_FloorPlan", model.Name);
                Assert.IsFalse(model.IsViewTemplate, "Live ViewPlan must have IsViewTemplate == false.");
                Assert.IsTrue(((ElementModel)model).IsTemplate, "Standards extraction must preserve ElementModel.IsTemplate == true.");
                Assert.AreEqual("FloorPlan", model.ViewType?.Value);
                Assert.IsNotNull(model.LevelId);
                Assert.IsTrue(model.LevelId!.IsTemplate, "Nested LevelId must inherit ElementModel.IsTemplate == true.");
                Assert.IsNotNull(model.ViewFamilyTypeId);
                Assert.IsTrue(model.ViewFamilyTypeId!.IsTemplate, "Nested ViewFamilyTypeId must inherit ElementModel.IsTemplate == true.");
                Assert.IsNotNull(model.PlanSettings);
                Assert.IsNotNull(model.PlanSettings!.ViewRange);
                Assert.IsTrue(model.PlanSettings.ViewRange!.TopLevelId == null || model.PlanSettings.ViewRange.TopLevelId.IsTemplate,
                    "Nested ViewRange level references must inherit ElementModel.IsTemplate.");

                string json = PocoJsonSerializer.ToJson(new ObjectModel[] { model });
                var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().First();
                hydrated.Name = "Duplicated_Test_FloorPlan";
                hydrated.UniqueId = null;
                hydrated.Id = 0;

                var results = engine.ToRevit(new ObjectModel[] { hydrated }, doc).ToList();
                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));

                var createdView = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewPlan))
                    .Cast<ViewPlan>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == "Duplicated_Test_FloorPlan");

                Assert.IsNotNull(createdView,
                    $"Views in doc: {string.Join(", ", new FilteredElementCollector(doc).OfClass(typeof(ViewDrafting)).Cast<ViewDrafting>().Select(v => v.Name))} | Warnings: {string.Join("; ", results[0].Warnings)}");
                Assert.AreEqual(level.Id.GetIdValue(), createdView!.GenLevel.Id.GetIdValue());
                Assert.AreEqual(floorPlanType!.Id.GetIdValue(), createdView.GetTypeId().GetIdValue());
            });
        }

        [Test]
        public void ViewDrafting_ExtractAndInject_RoundtripsViaStandardSerializationEngine()
        {
            WithRolledBackDocument(doc =>
            {
                ViewFamilyType? draftingType;
                ViewDrafting initialView;

                using (var t = new Transaction(doc, "Setup ViewDrafting"))
                {
                    t.Start();
                    draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.Drafting);
                    Assert.IsNotNull(draftingType, "Drafting ViewFamilyType not found in document.");

                    initialView = ViewDrafting.Create(doc, draftingType!.Id);
                    initialView.Name = "Initial_Test_DraftingView";
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var model = engine.ByRevit(new Element[] { initialView }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .FirstOrDefault();

                Assert.IsNotNull(model);
                Assert.AreEqual("Autodesk.Revit.DB.ViewDrafting", model!.Class);
                Assert.AreEqual("Initial_Test_DraftingView", model.Name);
                Assert.IsNull(model.LevelId);
                Assert.IsNotNull(model.ViewFamilyTypeId);
                Assert.AreEqual(draftingType!.Id.GetIdValue(), model.ViewFamilyTypeId!.Id);

                model.Name = "Duplicated_Test_DraftingView";
                model.UniqueId = null;
                model.Id = 0;

                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();
                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));
                Assert.AreEqual("Created", results[0].Action, $"Expected Created, got {results[0].Action}: {results[0].Message} | Warnings: {string.Join("; ", results[0].Warnings)}");

                var createdView = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewDrafting))
                    .Cast<ViewDrafting>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == "Duplicated_Test_DraftingView");

                Assert.IsNotNull(createdView,
                    $"Views in doc: {string.Join(", ", new FilteredElementCollector(doc).OfClass(typeof(ViewDrafting)).Cast<ViewDrafting>().Select(v => v.Name))} | Warnings: {string.Join("; ", results[0].Warnings)}");
                Assert.AreEqual(draftingType.Id.GetIdValue(), createdView!.GetTypeId().GetIdValue());
            });
        }

        [Test]
        public void ViewPlan_MissingLevel_ReturnsFailedResult()
        {
            WithRolledBackDocument(doc =>
            {
                var floorPlanType = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.FloorPlan);

                Assert.IsNotNull(floorPlanType);

                var model = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    Name = "Invalid_FloorPlan_NoLevel",
                    IsViewTemplate = false,
                    ViewFamilyTypeId = new ElementIdModel
                    {
                        Class = "Autodesk.Revit.DB.ViewFamilyType",
                        Name = floorPlanType!.Name,
                        Id = floorPlanType.Id.GetIdValue()
                    },
                    LevelId = null
                };

                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();

                Assert.AreEqual(1, results.Count);
                Assert.AreEqual("Failed", results[0].Action);
                Assert.IsFalse(results[0].Success);
            });
        }

        [Test]
        public void ViewPlan_MissingViewFamilyType_GracefulDegradationWithWarning()
        {
            WithRolledBackDocument(doc =>
            {
                Level level;
                using (var t = new Transaction(doc, "Create Level"))
                {
                    t.Start();
                    level = Level.Create(doc, 5.0);
                    t.Commit();
                }

                var model = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    Name = "Degraded_FloorPlan",
                    IsViewTemplate = false,
                    LevelId = new ElementIdModel
                    {
                        Class = "Autodesk.Revit.DB.Level",
                        Name = level.Name,
                        Id = level.Id.GetIdValue()
                    },
                    ViewFamilyTypeId = null
                };

                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();

                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success, results[0].Message);
                Assert.IsTrue(results[0].Warnings.Any(w => w.Contains("missing or unresolved") && w.Contains("Degraded_FloorPlan")),
                    "Warning should be recorded about missing ViewFamilyType resolution.");

                var created = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewPlan))
                    .Cast<ViewPlan>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == "Degraded_FloorPlan");
                Assert.IsNotNull(created);
                Assert.AreEqual(level.Id.GetIdValue(), created!.GenLevel.Id.GetIdValue());
            });
        }

        [Test]
        public void ViewSection_ExtractAndInject_RoundtripsViaStandardSerializationEngine()
        {
            WithRolledBackDocument(doc =>
            {
                ViewFamilyType? sectionType;
                ViewSection initialView;

                using (var t = new Transaction(doc, "Setup ViewSection"))
                {
                    t.Start();
                    sectionType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.Section);
                    Assert.IsNotNull(sectionType, "Section ViewFamilyType not found in document.");

                    var sectionBox = new BoundingBoxXYZ
                    {
                        Min = new XYZ(-10, -10, -10),
                        Max = new XYZ(10, 10, 10)
                    };

                    initialView = ViewSection.CreateSection(doc, sectionType!.Id, sectionBox);
                    initialView.Name = "Initial_Test_Section";
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var model = engine.ByRevit(new Element[] { initialView }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .FirstOrDefault();

                Assert.IsNotNull(model);
                Assert.AreEqual("Autodesk.Revit.DB.ViewSection", model!.Class);
                Assert.AreEqual("Initial_Test_Section", model.Name);
                Assert.IsNotNull(model.CropBox);
                Assert.IsNotNull(model.ViewFamilyTypeId);
                Assert.AreEqual(sectionType!.Id.GetIdValue(), model.ViewFamilyTypeId!.Id);

                model.Name = "Duplicated_Test_Section";
                model.UniqueId = null;
                model.Id = 0;

                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();
                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));

                var created = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSection))
                    .Cast<ViewSection>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == "Duplicated_Test_Section");
                Assert.IsNotNull(created);
                Assert.AreEqual(sectionType.Id.GetIdValue(), created!.GetTypeId().GetIdValue());
            });
        }

        [Test]
        public void ViewElevation_ExtractAndInject_RoundtripsViaStandardSerializationEngine()
        {
            WithRolledBackDocument(doc =>
            {
                ViewFamilyType? elevationType;
                ViewSection initialView;

                using (var t = new Transaction(doc, "Setup Elevation"))
                {
                    t.Start();
                    Level level = Level.Create(doc, 0.0);
                    var floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    ViewPlan planView = ViewPlan.Create(doc, floorPlanType!.Id, level.Id);

                    elevationType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.Elevation);
                    Assert.IsNotNull(elevationType, "Elevation ViewFamilyType not found in document.");

                    ElevationMarker marker = ElevationMarker.CreateElevationMarker(doc, elevationType!.Id, XYZ.Zero, 100);
                    initialView = marker.CreateElevation(doc, planView.Id, 0);
                    initialView.Name = "Initial_Test_Elevation";
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var model = engine.ByRevit(new Element[] { initialView }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .FirstOrDefault();

                Assert.IsNotNull(model);
                Assert.AreEqual("Autodesk.Revit.DB.ViewSection", model!.Class);
                Assert.AreEqual("Initial_Test_Elevation", model.Name);
                Assert.IsNotNull(model.CropBox);
                Assert.IsNotNull(model.ViewFamilyTypeId);
                Assert.AreEqual(elevationType!.Id.GetIdValue(), model.ViewFamilyTypeId!.Id);

                model.Name = "Duplicated_Test_Elevation";
                model.UniqueId = null;
                model.Id = 0;

                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();
                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));

                var created = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSection))
                    .Cast<ViewSection>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == "Duplicated_Test_Elevation");
                Assert.IsNotNull(created);
                Assert.AreEqual(elevationType.Id.GetIdValue(), created!.GetTypeId().GetIdValue());
            });
        }

        [Test]
        public void ViewSection_ScopeBoxFallback_WarningLogged()
        {
            WithRolledBackDocument(doc =>
            {
                var sectionType = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.Section);

                Assert.IsNotNull(sectionType);

                var model = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.ViewSection",
                    Name = "ScopeBox_Fallback_Section",
                    IsViewTemplate = false,
                    ViewFamilyTypeId = new ElementIdModel
                    {
                        Class = "Autodesk.Revit.DB.ViewFamilyType",
                        Name = sectionType!.Name,
                        Id = sectionType.Id.GetIdValue()
                    },
                    ScopeBoxId = new ElementIdModel
                    {
                        Id = 999999,
                        Name = "FictionalScopeBox",
                        Class = "Autodesk.Revit.DB.ScopeBox"
                    }
                };

                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();

                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success, results[0].Message);
                Assert.IsTrue(results[0].Warnings.Any(w => w.Contains("Scope Box") && w.Contains("missing or unresolved")),
                    "Warning should be logged about Scope Box resolution failure.");
            });
        }

        [Test]
        public void ViewTemplate_Duplication_Strategy_CreatesTemplateViaStandardSerializationEngine()
        {
            WithRolledBackDocument(doc =>
            {
                var floorPlanType = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.FloorPlan);

                Assert.IsNotNull(floorPlanType);

                var model = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    Name = "My_FloorPlan_ViewTemplate",
                    IsViewTemplate = true,
                    IsTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "FloorPlan"),
                    ViewFamilyTypeId = new ElementIdModel
                    {
                        Class = "Autodesk.Revit.DB.ViewFamilyType",
                        Name = floorPlanType!.Name,
                        IsTemplate = true
                    }
                };

                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();

                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success, results[0].Message);

                var createdTemplate = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .FirstOrDefault(v => v.IsTemplate && v.Name == "My_FloorPlan_ViewTemplate");

                Assert.IsNotNull(createdTemplate);
                Assert.IsTrue(createdTemplate!.IsTemplate, "The created view must natively be a template.");
            });
        }

        [Test]
        public void NonGraphicalView_SheetAndSchedule_RoundTripViaStandardSerializationEngineAndPocoJson()
        {
            WithRolledBackDocument(doc =>
            {
                ViewSheet sheet;
                ViewSchedule schedule;

                using (var t = new Transaction(doc, "Create Sheets and Schedules"))
                {
                    t.Start();
                    sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
                    sheet.Name = "Unified_Test_Sheet";
                    sheet.SheetNumber = "U-101";

                    var roomCategoryId = new ElementId((long)BuiltInCategory.OST_Rooms);
                    schedule = ViewSchedule.CreateSchedule(doc, roomCategoryId);
                    schedule.Name = "Unified_Test_Schedule";
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(new Element[] { sheet, schedule }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .ToList();

                var sheetModel = extracted.FirstOrDefault(m => m.Name == "Unified_Test_Sheet");
                var scheduleModel = extracted.FirstOrDefault(m => m.Name == "Unified_Test_Schedule");

                Assert.IsNotNull(sheetModel);
                Assert.IsNotNull(scheduleModel);
                Assert.IsNull(sheetModel!.DetailLevel);
                Assert.IsNull(sheetModel.Scale);
                Assert.IsNull(scheduleModel!.DetailLevel);
                Assert.IsNull(scheduleModel.Scale);

                string json = PocoJsonSerializer.ToJson(new ObjectModel[] { sheetModel, scheduleModel });
                Assert.IsFalse(json.Contains("\"Scale\""));
                Assert.IsFalse(json.Contains("\"DisplayStyle\""));

                var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().ToList();
                var hydratedSheet = hydrated.First(v => v.Name == "Unified_Test_Sheet");
                var hydratedSchedule = hydrated.First(v => v.Name == "Unified_Test_Schedule");

                hydratedSheet.Name = "Injected_Unified_Sheet";
                hydratedSheet.UniqueId = null;
                hydratedSheet.Id = 0;
                var sheetNumParam = hydratedSheet.Parameters.FirstOrDefault(p => p.Id == (long)BuiltInParameter.SHEET_NUMBER);
                if (sheetNumParam != null)
                {
                    sheetNumParam.Value = "U-102";
                }

                hydratedSchedule.Name = "Injected_Unified_Schedule";
                hydratedSchedule.UniqueId = null;
                hydratedSchedule.Id = 0;

                var results = engine.ToRevit(new ObjectModel[] { hydratedSheet, hydratedSchedule }, doc).ToList();
                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));
                Assert.AreEqual("Created", results[0].Action, $"Expected Created, got {results[0].Action}: {results[0].Message} | Warnings: {string.Join("; ", results[0].Warnings)}");

                Assert.IsNotNull(new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().FirstOrDefault(s => s.Name == "Injected_Unified_Sheet"));
                Assert.IsNotNull(new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().FirstOrDefault(s => s.Name == "Injected_Unified_Schedule"));
            });
        }

        [Test]
        public void ViewSchedule_NonRoomSingleCategory_WithFieldsSortFilterAndAppearance_RoundTripsAcrossDocuments()
        {
            WithRolledBackDocument(docA =>
            {
                ViewSchedule sourceSchedule;
                using (var t = new Transaction(docA, "Create Door Schedule"))
                {
                    t.Start();
#if REVIT2023
                    var doorCatId = new ElementId((int)BuiltInCategory.OST_Doors);
#else
                    var doorCatId = new ElementId((long)BuiltInCategory.OST_Doors);
#endif
                    sourceSchedule = ViewSchedule.CreateSchedule(docA, doorCatId);
                    sourceSchedule.Name = "Portable_Door_Schedule";

                    ScheduleDefinition def = sourceSchedule.Definition;
                    var schedulable = def.GetSchedulableFields();
                    var markSf = schedulable.First(f => f.ParameterId.GetIdValue() == (long)BuiltInParameter.ALL_MODEL_MARK);
                    var commentsSf = schedulable.First(f => f.ParameterId.GetIdValue() == (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);

                    ScheduleField markField = def.AddField(markSf);
                    markField.ColumnHeading = "Door Tag";
                    ScheduleField commentsField = def.AddField(commentsSf);
                    commentsField.IsHidden = true;

                    def.AddSortGroupField(new ScheduleSortGroupField(markField.FieldId, ScheduleSortOrder.Ascending)
                    {
                        ShowHeader = true
                    });
                    def.AddFilter(new ScheduleFilter(markField.FieldId, ScheduleFilterType.HasValue));
                    def.AddFilter(new ScheduleFilter(commentsField.FieldId, ScheduleFilterType.Contains, "Fire"));

                    def.IsItemized = false;
                    def.ShowTitle = true;
                    def.ShowHeaders = true;
                    def.ShowGrandTotal = true;
                    def.ShowGrandTotalTitle = true;
                    def.GrandTotalTitle = "Door Total";
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                SerializationResultModel.ClearWarnings();
                var extracted = engine.ByRevit(new Element[] { sourceSchedule }, docA, isTemplate: true)
                    .OfType<ViewModel>()
                    .ToList();
                Assert.AreEqual(1, extracted.Count, "Warnings: " + string.Join(" | ", SerializationResultModel.CurrentThreadWarnings));
                Assert.IsNotNull(extracted[0].ScheduleSettings);

                string json = PocoJsonSerializer.ToJson(extracted);
                var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().ToList();

                Document docB = docA.Application.NewProjectDocument(UnitSystem.Imperial);
                try
                {
                    var results = engine.ToRevit(hydrated, docB).ToList();
                    Assert.AreEqual(1, results.Count);
                    Assert.IsTrue(results[0].Success, results[0].Message);
                    Assert.AreEqual("Created", results[0].Action);

                    ViewSchedule? targetSchedule = new FilteredElementCollector(docB)
                        .OfClass(typeof(ViewSchedule))
                        .Cast<ViewSchedule>()
                        .FirstOrDefault(s => !s.IsTemplate && s.Name == "Portable_Door_Schedule");
                    Assert.IsNotNull(targetSchedule);
                    Assert.AreEqual((long)BuiltInCategory.OST_Doors, targetSchedule!.Definition.CategoryId.GetIdValue());
                    Assert.AreEqual(2, targetSchedule.Definition.GetFieldCount());
                    Assert.AreEqual("Door Tag", targetSchedule.Definition.GetField(0).ColumnHeading);
                    Assert.IsTrue(targetSchedule.Definition.GetField(1).IsHidden);
                    Assert.AreEqual(1, targetSchedule.Definition.GetSortGroupFieldCount());
                    Assert.IsTrue(targetSchedule.Definition.GetSortGroupField(0).ShowHeader);
                    Assert.AreEqual(2, targetSchedule.Definition.GetFilterCount());
                    Assert.AreEqual(ScheduleFilterType.HasValue, targetSchedule.Definition.GetFilter(0).FilterType);
                    Assert.AreEqual(ScheduleFilterType.Contains, targetSchedule.Definition.GetFilter(1).FilterType);
                    Assert.AreEqual("Fire", targetSchedule.Definition.GetFilter(1).GetStringValue());
                    Assert.IsFalse(targetSchedule.Definition.IsItemized);
                    Assert.IsTrue(targetSchedule.Definition.ShowGrandTotal);
                    Assert.AreEqual("Door Total", targetSchedule.Definition.GrandTotalTitle);
                }
                finally
                {
                    docB.Close(false);
                }
            });
        }

        [Test]
        public void ViewSchedule_AllRemainingKinds_RoundTripAcrossDocuments()
        {
            WithRolledBackDocument(docA =>
            {
#if REVIT2023
                var wallCatId = new ElementId((int)BuiltInCategory.OST_Walls);
                var roomCatId = new ElementId((int)BuiltInCategory.OST_Rooms);
#else
                var wallCatId = new ElementId((long)BuiltInCategory.OST_Walls);
                var roomCatId = new ElementId((long)BuiltInCategory.OST_Rooms);
#endif
                ViewSchedule multiCat;
                ViewSchedule keySched;
                ViewSchedule matTakeoff;
                ViewSchedule sheetList;
                ViewSchedule viewList;

                using (var t = new Transaction(docA, "Create 5 Schedule Kinds"))
                {
                    t.Start();
                    multiCat = ViewSchedule.CreateSchedule(docA, ElementId.InvalidElementId);
                    multiCat.Name = "Portable_MultiCat";

                    keySched = ViewSchedule.CreateKeySchedule(docA, roomCatId);
                    keySched.Name = "Portable_KeySched";
                    keySched.KeyScheduleParameterName = "Room Style Key";

                    matTakeoff = ViewSchedule.CreateMaterialTakeoff(docA, wallCatId);
                    matTakeoff.Name = "Portable_MatTakeoff";

                    sheetList = ViewSchedule.CreateSheetList(docA);
                    sheetList.Name = "Portable_SheetList";

                    viewList = ViewSchedule.CreateViewList(docA);
                    viewList.Name = "Portable_ViewList";
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(
                        new Element[] { multiCat, keySched, matTakeoff, sheetList, viewList },
                        docA,
                        isTemplate: true)
                    .OfType<ViewModel>()
                    .ToList();
                Assert.AreEqual(5, extracted.Count);

                string json = PocoJsonSerializer.ToJson(extracted);
                var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().ToList();

                Document docB = docA.Application.NewProjectDocument(UnitSystem.Imperial);
                try
                {
                    var results = engine.ToRevit(hydrated, docB).ToList();
                    Assert.AreEqual(5, results.Count);
                    Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));

                    var schedulesB = new FilteredElementCollector(docB)
                        .OfClass(typeof(ViewSchedule))
                        .Cast<ViewSchedule>()
                        .Where(s => !s.IsTemplate)
                        .ToList();

                    var bMulti = schedulesB.FirstOrDefault(s => s.Name == "Portable_MultiCat");
                    Assert.IsNotNull(bMulti);
                    Assert.AreEqual(ElementId.InvalidElementId, bMulti!.Definition.CategoryId);

                    var bKey = schedulesB.FirstOrDefault(s => s.Name == "Portable_KeySched");
                    Assert.IsNotNull(bKey);
                    Assert.IsTrue(bKey!.Definition.IsKeySchedule);
                    Assert.AreEqual((long)BuiltInCategory.OST_Rooms, bKey.Definition.CategoryId.GetIdValue());

                    var bMat = schedulesB.FirstOrDefault(s => s.Name == "Portable_MatTakeoff");
                    Assert.IsNotNull(bMat);
                    Assert.IsTrue(bMat!.Definition.IsMaterialTakeoff);
                    Assert.AreEqual((long)BuiltInCategory.OST_Walls, bMat.Definition.CategoryId.GetIdValue());

                    var bSheet = schedulesB.FirstOrDefault(s => s.Name == "Portable_SheetList");
                    Assert.IsNotNull(bSheet);
                    Assert.AreEqual((long)BuiltInCategory.OST_Sheets, bSheet!.Definition.CategoryId.GetIdValue());

                    var bView = schedulesB.FirstOrDefault(s => s.Name == "Portable_ViewList");
                    Assert.IsNotNull(bView);
                    Assert.AreEqual((long)BuiltInCategory.OST_Views, bView!.Definition.CategoryId.GetIdValue());
                }
                finally
                {
                    docB.Close(false);
                }
            });
        }

        [Test]
        public void ViewSchedule_Template_MatchesSeedByCategoryAndKind_WithoutHijackingToLiveRoomSchedule()
        {
            WithRolledBackDocument(docA =>
            {
#if REVIT2023
                var doorCatId = new ElementId((int)BuiltInCategory.OST_Doors);
                var wallCatId = new ElementId((int)BuiltInCategory.OST_Walls);
#else
                var doorCatId = new ElementId((long)BuiltInCategory.OST_Doors);
                var wallCatId = new ElementId((long)BuiltInCategory.OST_Walls);
#endif
                ViewSchedule doorTemplate;
                using (var t = new Transaction(docA, "Create Door Schedule Template"))
                {
                    t.Start();
                    ViewSchedule temp = ViewSchedule.CreateSchedule(docA, doorCatId);
                    var markSf = temp.Definition.GetSchedulableFields()
                        .First(f => f.ParameterId.GetIdValue() == (long)BuiltInParameter.ALL_MODEL_MARK);
                    temp.Definition.AddField(markSf);
                    doorTemplate = (ViewSchedule)temp.CreateViewTemplate();
                    doorTemplate.Name = "Portable_Door_Schedule_Template";
                    docA.Delete(temp.Id);
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(new Element[] { doorTemplate }, docA, isTemplate: true)
                    .OfType<ViewModel>()
                    .ToList();
                Assert.AreEqual(1, extracted.Count);
                Assert.IsTrue(extracted[0].IsViewTemplate);
                Assert.IsNotNull(extracted[0].ScheduleSettings);

                string json = PocoJsonSerializer.ToJson(extracted);
                var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().ToList();

                Document docB = docA.Application.NewProjectDocument(UnitSystem.Imperial);
                try
                {
                    // Pre-seed docB with an unrelated Wall Schedule Template to verify seed matching skips it
                    using (var t = new Transaction(docB, "Seed Unrelated Wall Schedule Template"))
                    {
                        t.Start();
                        ViewSchedule tempWall = ViewSchedule.CreateSchedule(docB, wallCatId);
                        var wallTemplate = (ViewSchedule)tempWall.CreateViewTemplate();
                        wallTemplate.Name = "Unrelated_Wall_Schedule_Template";
                        docB.Delete(tempWall.Id);
                        t.Commit();
                    }

                    var results = engine.ToRevit(hydrated, docB).ToList();
                    Assert.AreEqual(1, results.Count);
                    Assert.IsTrue(results[0].Success, results[0].Message);
                    Assert.AreEqual("Created", results[0].Action);

                    ViewSchedule? targetTemplate = new FilteredElementCollector(docB)
                        .OfClass(typeof(ViewSchedule))
                        .Cast<ViewSchedule>()
                        .FirstOrDefault(s => s.Name == "Portable_Door_Schedule_Template");

                    Assert.IsNotNull(targetTemplate);
                    Assert.IsTrue(targetTemplate!.IsTemplate, "Schedule Template must remain IsTemplate == true (not hijacked into live schedule).");
                    Assert.AreEqual(ViewType.Schedule, targetTemplate.ViewType);
                    Assert.AreEqual((long)BuiltInCategory.OST_Doors, targetTemplate.Definition.CategoryId.GetIdValue());
                    Assert.AreEqual(1, targetTemplate.Definition.GetFieldCount());
                }
                finally
                {
                    docB.Close(false);
                }
            });
        }

        [Test]
        public void ViewSchedule_ImmutableCategoryOrKindMismatch_SkipsWithStructuredWarning()
        {
            WithRolledBackDocument(doc =>
            {
#if REVIT2023
                var wallCatId = new ElementId((int)BuiltInCategory.OST_Walls);
#else
                var wallCatId = new ElementId((long)BuiltInCategory.OST_Walls);
#endif
                using (var t = new Transaction(doc, "Create Existing Wall Schedule"))
                {
                    t.Start();
                    ViewSchedule existing = ViewSchedule.CreateSchedule(doc, wallCatId);
                    existing.Name = "Mismatch_Target_Schedule";
                    var commentsSf = existing.Definition.GetSchedulableFields()
                        .First(f => f.ParameterId.GetIdValue() == (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                    existing.Definition.AddField(commentsSf);
                    t.Commit();
                }

                var incomingDoorSchedule = new ViewModel
                {
                    Name = "Mismatch_Target_Schedule",
                    Class = "Autodesk.Revit.DB.ViewSchedule",
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "Schedule"),
                    ScheduleSettings = new ScheduleSettingsModel
                    {
                        Kind = ScheduleKind.SingleCategory,
                        CategoryId = new ElementIdModel { Name = "OST_Doors", Id = (long)BuiltInCategory.OST_Doors, IsTemplate = true },
                        Fields = new List<ScheduleFieldModel>
                        {
                            new ScheduleFieldModel
                            {
                                FieldType = new EnumModel("Autodesk.Revit.DB.ScheduleFieldType", "Instance"),
                                ParameterId = new ElementIdModel { Name = "ALL_MODEL_MARK", Id = (long)BuiltInParameter.ALL_MODEL_MARK, IsTemplate = true },
                                FieldName = "Mark"
                            }
                        }
                    }
                };

                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { incomingDoorSchedule }, doc).ToList();
                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success, results[0].Message);
                Assert.IsTrue(results[0].Warnings.Any(w => w.Contains("immutable kind/category mismatch")),
                    "Expected structured mismatch warning, got: " + string.Join(" | ", results[0].Warnings));

                ViewSchedule? target = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule))
                    .Cast<ViewSchedule>()
                    .FirstOrDefault(s => !s.IsTemplate && s.Name == "Mismatch_Target_Schedule");
                Assert.IsNotNull(target);
                Assert.AreEqual((long)BuiltInCategory.OST_Walls, target!.Definition.CategoryId.GetIdValue());
                Assert.AreEqual(1, target.Definition.GetFieldCount());
                Assert.AreEqual((long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, target.Definition.GetField(0).ParameterId.GetIdValue());
            });
        }

        [Test]
        public void ViewSchedule_CalculatedAndCombinedFields_SkipWithDependentSortsAndFiltersAndLogWarnings()
        {
            WithRolledBackDocument(doc =>
            {
                var incomingSchedule = new ViewModel
                {
                    Name = "Calculated_Field_Test_Schedule",
                    Class = "Autodesk.Revit.DB.ViewSchedule",
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "Schedule"),
                    ScheduleSettings = new ScheduleSettingsModel
                    {
                        Kind = ScheduleKind.SingleCategory,
                        CategoryId = new ElementIdModel { Name = "OST_Doors", Id = (long)BuiltInCategory.OST_Doors, IsTemplate = true },
                        Fields = new List<ScheduleFieldModel>
                        {
                            new ScheduleFieldModel
                            {
                                FieldType = new EnumModel("Autodesk.Revit.DB.ScheduleFieldType", "Instance"),
                                ParameterId = new ElementIdModel { Name = "ALL_MODEL_MARK", Id = (long)BuiltInParameter.ALL_MODEL_MARK, IsTemplate = true },
                                FieldName = "Mark"
                            },
                            new ScheduleFieldModel
                            {
                                FieldType = new EnumModel("Autodesk.Revit.DB.ScheduleFieldType", "Formula"),
                                FieldName = "Calculated Area",
                                IsCalculatedField = true
                            },
                            new ScheduleFieldModel
                            {
                                FieldType = new EnumModel("Autodesk.Revit.DB.ScheduleFieldType", "CombinedParameter"),
                                FieldName = "Combined Tag"
                            }
                        },
                        SortGroupFields = new List<ScheduleSortGroupFieldModel>
                        {
                            new ScheduleSortGroupFieldModel
                            {
                                FieldIndex = 1,
                                FieldName = "Calculated Area",
                                SortOrder = new EnumModel("Autodesk.Revit.DB.ScheduleSortOrder", "Ascending")
                            }
                        },
                        Filters = new List<ScheduleFilterModel>
                        {
                            new ScheduleFilterModel
                            {
                                FieldIndex = 2,
                                FieldName = "Combined Tag",
                                FilterType = new EnumModel("Autodesk.Revit.DB.ScheduleFilterType", "HasValue"),
                                ValueType = "None"
                            }
                        }
                    }
                };

                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { incomingSchedule }, doc).ToList();
                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success, results[0].Message);

                Assert.IsTrue(results[0].Warnings.Any(w => w.Contains("Calculated Area") && w.Contains("calculated/combined")),
                    "Expected calculated field warning: " + string.Join(" | ", results[0].Warnings));
                Assert.IsTrue(results[0].Warnings.Any(w => w.Contains("Combined Tag") && w.Contains("calculated/combined")),
                    "Expected combined field warning: " + string.Join(" | ", results[0].Warnings));
                Assert.IsTrue(results[0].Warnings.Any(w => w.Contains("sort/group") && w.Contains("Calculated Area")),
                    "Expected dependent sort warning: " + string.Join(" | ", results[0].Warnings));
                Assert.IsTrue(results[0].Warnings.Any(w => w.Contains("filter") && w.Contains("Combined Tag")),
                    "Expected dependent filter warning: " + string.Join(" | ", results[0].Warnings));

                ViewSchedule? created = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule))
                    .Cast<ViewSchedule>()
                    .FirstOrDefault(s => !s.IsTemplate && s.Name == "Calculated_Field_Test_Schedule");
                Assert.IsNotNull(created);
                Assert.AreEqual(1, created!.Definition.GetFieldCount());
                Assert.AreEqual(0, created.Definition.GetSortGroupFieldCount());
                Assert.AreEqual(0, created.Definition.GetFilterCount());
            });
        }

        [Test]
        public void View_PurgesViewOwnedBuiltInParametersOnExtract_AndDoesNotMutateCallerParametersOnInject()
        {
            WithRolledBackDocument(doc =>
            {
                ViewPlan view;
                using (var t = new Transaction(doc, "Create ViewPlan for Parameter Purge"))
                {
                    t.Start();
                    Level level = Level.Create(doc, 0.0);
                    var floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    view = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    view.Name = "Param_Purge_Plan";
                    view.Scale = 50;
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(new Element[] { view }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .First();

                long[] viewOwnedIds =
                {
                    (long)BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP,
                    (long)BuiltInParameter.VIEW_PHASE,
                    (long)BuiltInParameter.VIEW_PHASE_FILTER,
                    (long)BuiltInParameter.VIEW_TEMPLATE,
                    (long)BuiltInParameter.VIEW_SCALE,
                    (long)BuiltInParameter.VIEW_DETAIL_LEVEL,
                    (long)BuiltInParameter.VIEW_DISCIPLINE,
                    (long)BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE,
                    (long)BuiltInParameter.VIEWER_BOUND_ACTIVE_FAR,
                    (long)BuiltInParameter.VIEWER_BOUND_OFFSET_FAR
                };

                foreach (long ownedId in viewOwnedIds)
                {
                    Assert.IsFalse(extracted.Parameters.Any(p => p.Id == ownedId),
                        $"View-owned BuiltInParameter {ownedId} must be purged on extraction.");
                }

                // Caller-supplied Parameters list must not be mutated during ToRevit injection
                var callerParams = new List<ParameterModel>
                {
                    new ParameterModel
                    {
                        Id = (long)BuiltInParameter.VIEW_SCALE,
                        Name = "View Scale",
                        StorageType = "Integer",
                        Value = "200"
                    }
                };
                extracted.Parameters = callerParams;
                extracted.Scale = 100;

                var results = engine.ToRevit(new ObjectModel[] { extracted }, doc).ToList();
                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));
                Assert.AreEqual("Updated", results[0].Action, $"Expected Updated, got {results[0].Action}: {results[0].Message} | Warnings: {string.Join("; ", results[0].Warnings)}");
                Assert.AreEqual(1, callerParams.Count, "Caller model.Parameters must not be mutated on injection.");
                Assert.AreEqual(100, view.Scale, "Typed ViewModel.Scale must govern over skipped View-owned BuiltInParameter.");
            });
        }

        [Test]
        public void View_ViewTemplateId_DetachesBeforeInject_AndRebindsAfterward()
        {
            WithRolledBackDocument(doc =>
            {
                ViewPlan liveView;
                ViewPlan templateView;

                using (var t = new Transaction(doc, "Setup View and Template"))
                {
                    t.Start();
                    Level level = Level.Create(doc, 0.0);
                    var floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);

                    liveView = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    liveView.Name = "Templated_Live_Plan";

                    templateView = (ViewPlan)liveView.CreateViewTemplate();
                    templateView.Name = "Rebind_Target_Template";
                    templateView.Scale = 100;
                    // Leave Scale controlled by template, and assign template to liveView
                    liveView.ViewTemplateId = templateView.Id;
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var model = engine.ByRevit(new Element[] { liveView }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .First();

                Assert.IsNotNull(model.ViewTemplateId);
                Assert.AreEqual(templateView.Id.GetIdValue(), model.ViewTemplateId!.Id);

                // Detach in incoming model? No, keep ViewTemplateId = templateView, but change a property
                // that is controlled by the template (e.g., ViewName or DetailLevel, or verify template stays bound
                // and properties can be written while detached, then template rebounds afterward).
                // Let's also verify rebinding to templateView works after detaching during injection.
                model.Scale = 50; // When detached, Scale is writable; after rebind, template's Scale (100) governs, or non-controlled properties stick.
                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();

                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));
                Assert.AreEqual(templateView.Id.GetIdValue(), liveView.ViewTemplateId.GetIdValue(),
                    "ViewTemplateId must be rebound after property/parameter injection.");
            });
        }
    }
}
