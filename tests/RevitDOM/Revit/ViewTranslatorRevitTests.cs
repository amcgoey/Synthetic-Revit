using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class ViewTranslatorRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ToRevit_PhysicalCanvasViewsAndSystemViews_SkipsPreTransactionWithWarning_WhileCommittingValidBatch()
        {
            WithRolledBackDocument(doc =>
            {
                var draftingType = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.Drafting);
                Assert.IsNotNull(draftingType, "Drafting ViewFamilyType not found in document.");

                var canvasPlan = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    Name = "Legacy_Canvas_FloorPlan",
                    IsViewTemplate = false,
                    IsTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "FloorPlan")
                };

                var canvasSection = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.ViewSection",
                    Name = "Legacy_Canvas_Section",
                    IsViewTemplate = false,
                    IsTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "Section")
                };

                var canvas3D = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.View3D",
                    Name = "Legacy_Canvas_3D",
                    IsViewTemplate = false,
                    IsTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "ThreeD")
                };

                var systemBrowser = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.View",
                    Name = "Project Browser",
                    IsViewTemplate = false,
                    IsTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "ProjectBrowser")
                };

                var validDrafting = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.ViewDrafting",
                    Name = "Batch_Committed_DraftingView",
                    IsViewTemplate = false,
                    IsTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DraftingView"),
                    ViewFamilyTypeId = new ElementIdModel
                    {
                        Class = "Autodesk.Revit.DB.ViewFamilyType",
                        Name = draftingType!.Name,
                        IsTemplate = true
                    }
                };

                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { canvasPlan, canvasSection, canvas3D, systemBrowser, validDrafting }, doc).ToList();

                Assert.AreEqual(5, results.Count);

                foreach (var skippedModel in new[] { canvasPlan, canvasSection, canvas3D, systemBrowser })
                {
                    var res = results.First(r => ReferenceEquals(r.Model, skippedModel));
                    Assert.IsTrue(res.Success, $"Skipped model '{skippedModel.Name}' must have Success == true.");
                    Assert.AreEqual("Skipped", res.Action, $"Model '{skippedModel.Name}' must be skipped pre-transaction.");
                    Assert.IsNotEmpty(res.Warnings, $"Skipped model '{skippedModel.Name}' must drain a warning.");
                }

                var draftingResult = results.First(r => ReferenceEquals(r.Model, validDrafting));
                Assert.IsTrue(draftingResult.Success, draftingResult.Message);
                Assert.AreEqual("Created", draftingResult.Action);

                var createdDrafting = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewDrafting))
                    .Cast<ViewDrafting>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == "Batch_Committed_DraftingView");
                Assert.IsNotNull(createdDrafting, "Valid ViewDrafting in the same batch must commit.");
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
                Assert.AreEqual(draftingType!.Id.ToLong(), model.ViewFamilyTypeId!.Id);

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
                Assert.AreEqual(draftingType.Id.ToLong(), createdView!.GetTypeId().ToLong());
            });
        }

        [Test]
        public void ViewDrafting_MissingViewFamilyType_GracefulDegradationWithWarning()
        {
            WithRolledBackDocument(doc =>
            {
                var model = new ViewModel
                {
                    Class = "Autodesk.Revit.DB.ViewDrafting",
                    Name = "Degraded_DraftingView",
                    IsViewTemplate = false,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DraftingView"),
                    ViewFamilyTypeId = null
                };

                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();

                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success, results[0].Message);
                Assert.AreEqual("Created", results[0].Action);
                Assert.IsTrue(results[0].Warnings.Any(w => w.Contains("missing or unresolved") && w.Contains("Degraded_DraftingView")),
                    "Warning should be recorded about missing ViewFamilyType resolution.");

                var created = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewDrafting))
                    .Cast<ViewDrafting>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == "Degraded_DraftingView");
                Assert.IsNotNull(created);
            });
        }

        [Test]
        public void ViewTemplate_ScopeBoxFallback_WarningLogged()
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
                    Name = "ScopeBox_Fallback_SectionTemplate",
                    IsViewTemplate = true,
                    IsTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "Section"),
                    ViewFamilyTypeId = new ElementIdModel
                    {
                        Class = "Autodesk.Revit.DB.ViewFamilyType",
                        Name = sectionType!.Name,
                        IsTemplate = true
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

                    var roomCategoryId = BuiltInCategory.OST_Rooms.ToElementId();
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
                var sheetNumParam = hydratedSheet.Parameters.FirstOrDefault(p => p.ParameterId.Id == (long)BuiltInParameter.SHEET_NUMBER);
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
                    var doorCatId = BuiltInCategory.OST_Doors.ToElementId();
                    sourceSchedule = ViewSchedule.CreateSchedule(docA, doorCatId);
                    sourceSchedule.Name = "Portable_Door_Schedule";

                    ScheduleDefinition def = sourceSchedule.Definition;
                    var schedulable = def.GetSchedulableFields();
                    var markSf = schedulable.First(f => f.ParameterId.ToLong() == (long)BuiltInParameter.ALL_MODEL_MARK);
                    var commentsSf = schedulable.First(f => f.ParameterId.ToLong() == (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);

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
                    Assert.AreEqual((long)BuiltInCategory.OST_Doors, targetSchedule!.Definition.CategoryId.ToLong());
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
                var wallCatId = BuiltInCategory.OST_Walls.ToElementId();
                var roomCatId = BuiltInCategory.OST_Rooms.ToElementId();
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
                    Assert.AreEqual((long)BuiltInCategory.OST_Rooms, bKey.Definition.CategoryId.ToLong());

                    var bMat = schedulesB.FirstOrDefault(s => s.Name == "Portable_MatTakeoff");
                    Assert.IsNotNull(bMat);
                    Assert.IsTrue(bMat!.Definition.IsMaterialTakeoff);
                    Assert.AreEqual((long)BuiltInCategory.OST_Walls, bMat.Definition.CategoryId.ToLong());

                    var bSheet = schedulesB.FirstOrDefault(s => s.Name == "Portable_SheetList");
                    Assert.IsNotNull(bSheet);
                    Assert.AreEqual((long)BuiltInCategory.OST_Sheets, bSheet!.Definition.CategoryId.ToLong());

                    var bView = schedulesB.FirstOrDefault(s => s.Name == "Portable_ViewList");
                    Assert.IsNotNull(bView);
                    Assert.AreEqual((long)BuiltInCategory.OST_Views, bView!.Definition.CategoryId.ToLong());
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
                var doorCatId = BuiltInCategory.OST_Doors.ToElementId();
                var wallCatId = BuiltInCategory.OST_Walls.ToElementId();
                ViewSchedule doorTemplate;
                using (var t = new Transaction(docA, "Create Door Schedule Template"))
                {
                    t.Start();
                    ViewSchedule temp = ViewSchedule.CreateSchedule(docA, doorCatId);
                    var markSf = temp.Definition.GetSchedulableFields()
                        .First(f => f.ParameterId.ToLong() == (long)BuiltInParameter.ALL_MODEL_MARK);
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
                    Assert.AreEqual((long)BuiltInCategory.OST_Doors, targetTemplate.Definition.CategoryId.ToLong());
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
                var wallCatId = BuiltInCategory.OST_Walls.ToElementId();
                using (var t = new Transaction(doc, "Create Existing Wall Schedule"))
                {
                    t.Start();
                    ViewSchedule existing = ViewSchedule.CreateSchedule(doc, wallCatId);
                    existing.Name = "Mismatch_Target_Schedule";
                    var commentsSf = existing.Definition.GetSchedulableFields()
                        .First(f => f.ParameterId.ToLong() == (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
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
                        CategoryId = new CategoryIdModel { Name = "OST_Doors", BuiltInCategoryName = "OST_Doors", Id = (long)BuiltInCategory.OST_Doors, IsTemplate = true },
                        Fields = new List<ScheduleFieldModel>
                        {
                            new ScheduleFieldModel
                            {
                                FieldType = new EnumModel("Autodesk.Revit.DB.ScheduleFieldType", "Instance"),
                                ParameterId = new ParameterIdModel { BuiltInParameterName = "ALL_MODEL_MARK", Id = (long)BuiltInParameter.ALL_MODEL_MARK, IsTemplate = true },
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
                Assert.AreEqual((long)BuiltInCategory.OST_Walls, target!.Definition.CategoryId.ToLong());
                Assert.AreEqual(1, target.Definition.GetFieldCount());
                Assert.AreEqual((long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, target.Definition.GetField(0).ParameterId.ToLong());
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
                        CategoryId = new CategoryIdModel { Name = "OST_Doors", BuiltInCategoryName = "OST_Doors", Id = (long)BuiltInCategory.OST_Doors, IsTemplate = true },
                        Fields = new List<ScheduleFieldModel>
                        {
                            new ScheduleFieldModel
                            {
                                FieldType = new EnumModel("Autodesk.Revit.DB.ScheduleFieldType", "Instance"),
                                ParameterId = new ParameterIdModel { BuiltInParameterName = "ALL_MODEL_MARK", Id = (long)BuiltInParameter.ALL_MODEL_MARK, IsTemplate = true },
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
                ViewDrafting view;
                using (var t = new Transaction(doc, "Create ViewDrafting for Parameter Purge"))
                {
                    t.Start();
                    var draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.Drafting);
                    view = ViewDrafting.Create(doc, draftingType.Id);
                    view.Name = "Param_Purge_Drafting";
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
                    Assert.IsFalse(extracted.Parameters.Any(p => p.ParameterId.Id == ownedId),
                        $"View-owned BuiltInParameter {ownedId} must be purged on extraction.");
                }

                // Caller-supplied Parameters list must not be mutated during ToRevit injection
                var callerParams = new List<ParameterModel>
                {
                    new ParameterModel
                    {
                        ParameterId = new ParameterIdModel
                        {
                            Id = (long)BuiltInParameter.VIEW_SCALE,
                            BuiltInParameterName = nameof(BuiltInParameter.VIEW_SCALE),
                            Name = "View Scale",
                            StorageType = "Integer"
                        },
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
                ViewDrafting liveView;
                View templateView;

                using (var t = new Transaction(doc, "Setup Drafting View and Template"))
                {
                    t.Start();
                    var draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.Drafting);

                    liveView = ViewDrafting.Create(doc, draftingType.Id);
                    liveView.Name = "Templated_Live_Drafting";

                    templateView = liveView.CreateViewTemplate();
                    templateView.Name = "Rebind_Target_DraftingTemplate";
                    templateView.Scale = 100;
                    liveView.ViewTemplateId = templateView.Id;
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var model = engine.ByRevit(new Element[] { liveView }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .First();

                Assert.IsNotNull(model.ViewTemplateId);
                Assert.AreEqual(templateView.Id.ToLong(), model.ViewTemplateId!.Id);

                // Detach in incoming model? No, keep ViewTemplateId = templateView, but change a property
                // that is controlled by the template (e.g., ViewName or DetailLevel, or verify template stays bound
                // and properties can be written while detached, then template rebounds afterward).
                // Let's also verify rebinding to templateView works after detaching during injection.
                model.Scale = 50; // When detached, Scale is writable; after rebind, template's Scale (100) governs, or non-controlled properties stick.
                var results = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();

                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));
                Assert.AreEqual(templateView.Id.ToLong(), liveView.ViewTemplateId.ToLong(),
                    "ViewTemplateId must be rebound after property/parameter injection.");
            });
        }

        [Test]
        public void ViewPlan_UnderlayTopLevelId_RoundTripsAndGuardsInvalidBaseLevel()
        {
            WithRolledBackDocument(doc =>
            {
                Level baseLevel;
                Level topLevel;
                ViewPlan planTemplate;

                using (var t = new Transaction(doc, "Setup FloorPlan Template with Underlay"))
                {
                    t.Start();
                    baseLevel = Level.Create(doc, 100.0);
                    baseLevel.Name = "Underlay_Test_Base";
                    topLevel = Level.Create(doc, 110.0);
                    topLevel.Name = "Underlay_Test_Top";

                    var floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);

                    var plan = ViewPlan.Create(doc, floorPlanType.Id, baseLevel.Id);
                    planTemplate = (ViewPlan)plan.CreateViewTemplate();
                    planTemplate.Name = "Underlay_Test_PlanTemplate";
                    planTemplate.SetUnderlayRange(baseLevel.Id, topLevel.Id);
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var model = engine.ByRevit(new Element[] { planTemplate }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .First();

                Assert.IsNotNull(model.PlanSettings);
                Assert.AreEqual(baseLevel.Name, model.PlanSettings!.UnderlayBaseLevelId?.Name);
                Assert.AreEqual(topLevel.Name, model.PlanSettings.UnderlayTopLevelId?.Name);

                // Guard: when UnderlayBaseLevelId resolves to InvalidElementId, UnderlayTopLevelId must not throw
                using (var t = new Transaction(doc, "Clear Underlay Base Level"))
                {
                    t.Start();
                    planTemplate.SetUnderlayBaseLevel(ElementId.InvalidElementId);
                    t.Commit();
                }

                var savedBaseId = model.PlanSettings.UnderlayBaseLevelId;
                model.PlanSettings.UnderlayBaseLevelId = new ElementIdModel { Id = -1 };
                var guardResults = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();
                Assert.IsTrue(guardResults.All(r => r.Success), string.Join("; ", guardResults.Select(r => r.Message)));
                Assert.IsTrue(guardResults[0].Warnings.Any(w => w.Contains("Underlay top level")),
                    "Expected warning when setting UnderlayTopLevelId while UnderlayBaseLevel is InvalidElementId.");

                // Round-trip: restore UnderlayBaseLevelId and inject both base and top levels
                model.PlanSettings.UnderlayBaseLevelId = savedBaseId;
                var roundTripResults = engine.ToRevit(new ObjectModel[] { model }, doc).ToList();
                Assert.IsTrue(roundTripResults.All(r => r.Success), string.Join("; ", roundTripResults.Select(r => r.Message)));
                Assert.AreEqual(baseLevel.Id, planTemplate.GetUnderlayBaseLevel());
                Assert.AreEqual(topLevel.Id, planTemplate.GetUnderlayTopLevel());
            });
        }

        [Test]
        public void ViewTemplate_NonControlledParameterIds_IsCanonicallySorted()
        {
            WithRolledBackDocument(doc =>
            {
                View template;
                using (var t = new Transaction(doc, "Setup Drafting Template with NonControlled Parameters"))
                {
                    t.Start();
                    var draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.Drafting);
                    var view = ViewDrafting.Create(doc, draftingType.Id);
                    template = view.CreateViewTemplate();
                    template.Name = "NonControlled_Sort_Template";
                    template.SetNonControlledTemplateParameterIds(new List<ElementId>
                    {
                        BuiltInParameter.VIEW_SCALE.ToElementId(),
                        BuiltInParameter.VIEW_DETAIL_LEVEL.ToElementId(),
                        BuiltInParameter.VIEW_DISCIPLINE.ToElementId()
                    });
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var model = engine.ByRevit(new Element[] { template }, doc, isTemplate: false)
                    .OfType<ViewModel>()
                    .First();

                Assert.AreEqual(3, model.NonControlledParameterIds.Count);
                var expected = model.NonControlledParameterIds
                    .OrderBy(id => id.BuiltInParameterName ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(id => id.SharedGuid ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(id => id.Name ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(id => id.Id < -1 ? id.Id : 0)
                    .Select(id => (id.BuiltInParameterName, id.SharedGuid, id.Name, id.Id < -1 ? id.Id : 0))
                    .ToList();
                var actual = model.NonControlledParameterIds
                    .Select(id => (id.BuiltInParameterName, id.SharedGuid, id.Name, id.Id < -1 ? id.Id : 0))
                    .ToList();
                CollectionAssert.AreEqual(expected, actual,
                    "NonControlledParameterIds must be canonically sorted by (BuiltInParameterName, SharedGuid, Name, Id < -1 ? Id : 0).");
            });
        }

        [Test]
        public void ViewSheet_InjectSheetSettings_MissingTitleBlock_ActivatesAndPlacesTitleBlock()
        {
            WithRolledBackDocument(doc =>
            {
                string tempDir = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(),
                    "SyntheticTBTest_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                System.IO.Directory.CreateDirectory(tempDir);

                FamilySymbol? targetTbSymbol = null;
                try
                {
                    // Export a fresh TitleBlock family from TestTemplate and load it into MetricProject.
                    // Note: Revit may mark newly loaded 2D OST_TitleBlocks symbols active immediately on load
                    // (unlike 3D model families); ViewTranslator still calls EnsureActivated(regenerate: true)
                    // before NewFamilyInstance regardless of initial IsActive state.
                    string templateCopyDir = System.IO.Path.Combine(tempDir, "template");
                    Document templateDoc = RevitIsolatedDocumentFixture.OpenIsolatedModelCopy(
                        App,
                        RevitIsolatedDocumentFixture.GetTestTemplatePath(App),
                        templateCopyDir);
                    string tempRfaPath = System.IO.Path.Combine(tempDir, $"TitleBlock_{Guid.NewGuid():N}.rfa");
                    try
                    {
                        FamilySymbol seedTb = new FilteredElementCollector(templateDoc)
                            .OfCategory(BuiltInCategory.OST_TitleBlocks)
                            .WhereElementIsElementType()
                            .OfClass(typeof(FamilySymbol))
                            .Cast<FamilySymbol>()
                            .First(s => s.Family != null && s.Family.IsEditable);

                        Document? famDoc = templateDoc.EditFamily(seedTb.Family);
                        Assert.IsNotNull(famDoc);
                        try
                        {
                            famDoc!.SaveAs(tempRfaPath);
                        }
                        finally
                        {
                            if (famDoc != null && famDoc.IsValidObject)
                            {
                                famDoc.Close(false);
                            }

                            famDoc?.Dispose();
                        }
                    }
                    finally
                    {
                        if (templateDoc.IsValidObject)
                        {
                            templateDoc.Close(false);
                        }

                        templateDoc.Dispose();
                    }

                    ViewSheet targetSheet = null!;
                    doc.ExecuteTransaction("Load TitleBlock and Create Blank Sheet", FailurePipelines.ObserveOnly(), () =>
                    {
                        Assert.IsTrue(doc.LoadFamily(tempRfaPath, out Family? loadedTbFamily));
                        Assert.IsNotNull(loadedTbFamily);

                        var loadedSymbols = loadedTbFamily!.GetFamilySymbolIds()
                            .Select(id => id.ToElement<FamilySymbol>(doc))
                            .ToList();
                        targetTbSymbol = loadedSymbols.FirstOrDefault(s => !s.IsActive) ?? loadedSymbols.First();

                        targetSheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
                        targetSheet.SheetNumber = "TB-ACT-01";
                        targetSheet.Name = "TitleBlock Placement Sheet";
                    });

                    var engine = new StandardSerializationEngine();
                    ViewModel sheetModel = engine.ByRevit(new Element[] { targetSheet }, doc, isTemplate: false)
                        .OfType<ViewModel>()
                        .First();

                    sheetModel.SheetSettings!.TitleBlockTypeId = new ElementIdModel
                    {
                        Id = targetTbSymbol!.Id.ToLong(),
                        UniqueId = targetTbSymbol.UniqueId,
                        Name = targetTbSymbol.Name,
                        FamilyName = targetTbSymbol.FamilyName,
                        Category = targetTbSymbol.Category?.Name ?? string.Empty,
                        Class = "Autodesk.Revit.DB.FamilySymbol"
                    };

                    var results = engine.ToRevit(new ObjectModel[] { sheetModel }, doc).ToList();
                    Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));
                    Assert.AreEqual("Updated", results[0].Action);
                    Assert.IsTrue(targetTbSymbol.IsActive, "ViewTranslator must ensure the TitleBlock FamilySymbol is active.");

                    Element? placedTitleBlock = new FilteredElementCollector(doc, targetSheet.Id)
                        .OfCategory(BuiltInCategory.OST_TitleBlocks)
                        .WhereElementIsNotElementType()
                        .FirstOrDefault();
                    Assert.IsNotNull(placedTitleBlock, "ViewTranslator must place the TitleBlock instance on the sheet.");
                    Assert.AreEqual(targetTbSymbol.Id, placedTitleBlock!.GetTypeId());
                }
                finally
                {
                    if (System.IO.Directory.Exists(tempDir))
                    {
                        try
                        {
                            System.IO.Directory.Delete(tempDir, recursive: true);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Trace.WriteLine($"[ViewTranslatorRevitTests] Failed to delete temp directory '{tempDir}': {ex.Message}");
                        }
                    }
                }
            });
        }
    }
}
