using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class ViewGraphicOverrideRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void SubcategoryOverride_ResolvesViaParentCategory_AndIgnoresPositiveIdInTemplateMode()
        {
            WithRolledBackDocument(doc =>
            {
                Category wallsCat = Category.GetCategory(doc, BuiltInCategory.OST_Walls);
                Category doorsCat = Category.GetCategory(doc, BuiltInCategory.OST_Doors);
                Assert.IsNotNull(wallsCat);
                Assert.IsNotNull(doorsCat);

                Category? wallSubcat = null;
                Category? doorSubcat = null;
                Autodesk.Revit.DB.View? templateView = null;

                using (var t = new Transaction(doc, "Setup Subcategories and View Template"))
                {
                    t.Start();
                    wallSubcat = doc.Settings.Categories.NewSubcategory(wallsCat, "Synthetic_Colliding_Subcat");
                    doorSubcat = doc.Settings.Categories.NewSubcategory(doorsCat, "Synthetic_Colliding_Subcat");

                    ViewFamilyType floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    Level level = Level.Create(doc, 0.0);
                    ViewPlan seedPlan = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    templateView = seedPlan.CreateViewTemplate();
                    templateView.Name = "Synthetic_Subcat_Template";
                    doc.Delete(seedPlan.Id);
                    t.Commit();
                }

                // Construct a template-mode override targeting wallSubcat by ParentCategory,
                // intentionally carrying doorSubcat's positive Id to prove positive Id is ignored in template mode.
                var incomingModel = new CategoryGraphicOverridesModel
                {
                    Category = new CategoryIdModel
                    {
                        Name = "Synthetic_Colliding_Subcat",
                        Id = doorSubcat!.Id.ToLong(),
                        IsTemplate = true,
                        ParentCategory = new CategoryIdModel
                        {
                            Name = wallsCat.Name,
                            Id = wallsCat.Id.ToLong(),
                            IsTemplate = true
                        }
                    },
                    IsHidden = false,
                    GraphicOverride = new OverrideGraphicSettingsModel
                    {
                        IsModified = true,
                        ProjectionLineColor = new ColorModel(255, 0, 0),
                        IsSurfaceBackgroundPatternVisible = true,
                        IsSurfaceForegroundPatternVisible = true,
                        IsCutBackgroundPatternVisible = true,
                        IsCutForegroundPatternVisible = true,
                        ProjectionLineWeight = -1,
                        CutLineWeight = -1
                    }
                };

                SerializationResultModel.CurrentThreadWarnings.Clear();
                using (var t = new Transaction(doc, "Apply Subcategory Override"))
                {
                    t.Start();
                    GraphicOverrideUtility.ModifyOverrideGraphicSettings(incomingModel, templateView!, new RevitIdentityService());
                    t.Commit();
                }

                Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings,
                    string.Join("; ", SerializationResultModel.CurrentThreadWarnings));
                var wallSubcatOgs = templateView!.GetCategoryOverrides(wallSubcat!.Id);
                Assert.IsTrue(wallSubcatOgs.ProjectionLineColor.IsValid && wallSubcatOgs.ProjectionLineColor.Red == 255,
                    "Subcategory override must resolve to Walls subcategory via ParentCategory.");
                Assert.IsFalse(templateView.GetCategoryOverrides(doorSubcat.Id).ProjectionLineColor.IsValid,
                    "Subcategory override must NOT resolve to Doors subcategory via stale positive Id in template mode.");
            });
        }

        [Test]
        public void LinePattern_UnsetVsSolid_AndFillPattern_RoundTripWithTemplateIdZero()
        {
            WithRolledBackDocument(doc =>
            {
                FillPatternElement? customFill = null;
                Autodesk.Revit.DB.View? sourceTemplate = null;
                Autodesk.Revit.DB.View? targetTemplate = null;

                using (var t = new Transaction(doc, "Setup FillPattern and View Templates"))
                {
                    t.Start();
                    customFill = FillPatternElement.Create(doc, new FillPattern("Synthetic_Test_Fill", FillPatternTarget.Drafting, FillPatternHostOrientation.ToView, 0.0, 0.25));

                    ViewFamilyType floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    Level level = Level.Create(doc, 0.0);
                    ViewPlan seedPlan = ViewPlan.Create(doc, floorPlanType.Id, level.Id);

                    sourceTemplate = seedPlan.CreateViewTemplate();
                    sourceTemplate.Name = "Synthetic_Source_Pattern_Template";

                    var ogs = new OverrideGraphicSettings();
                    ogs.SetProjectionLineColor(new Color(200, 10, 10));
                    // Leave ProjectionLinePatternId unset (InvalidElementId)
                    ogs.SetCutLinePatternId(LinePatternElement.GetSolidPatternId());
                    ogs.SetSurfaceForegroundPatternId(customFill.Id);
                    sourceTemplate.SetCategoryOverrides(BuiltInCategory.OST_Walls.ToElementId(), ogs);

                    targetTemplate = seedPlan.CreateViewTemplate();
                    targetTemplate.Name = "Synthetic_Target_Pattern_Template";

                    doc.Delete(seedPlan.Id);
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(new Element[] { sourceTemplate! }, doc, isTemplate: true)
                    .OfType<ViewModel>()
                    .First();

                var wallsOverride = extracted.CategoryGraphicOverrides!
                    .First(o => o.Category.Name == "Walls");
                Assert.IsTrue(wallsOverride.Category.IsTemplate, "Nested CategoryIdModel must inherit IsTemplate == true.");
                Assert.AreEqual(-1L, wallsOverride.GraphicOverride!.ProjectionLinePatternId!.Id,
                    "Unset line pattern must extract as -1 (InvalidElementId), not Solid.");
                Assert.AreNotEqual("Solid", wallsOverride.GraphicOverride.ProjectionLinePatternId.Name);
                Assert.AreEqual(-3000010L, wallsOverride.GraphicOverride.CutLinePatternId!.Id,
                    "Explicit Solid line pattern must extract as -3000010.");
                Assert.AreEqual("Solid", wallsOverride.GraphicOverride.CutLinePatternId.Name);

                string json = PocoJsonSerializer.ToJson(new ObjectModel[] { extracted });
                var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().First();
                var hydratedWalls = hydrated.CategoryGraphicOverrides!.First(o => o.Category.Name == "Walls");
                Assert.AreEqual(0L, hydratedWalls.GraphicOverride!.SurfaceForegroundPatternId!.Id,
                    "Template-mode FillPatternElement positive Id must be stripped to 0 in JSON.");

                using (var t = new Transaction(doc, "Apply Hydrated Override to Target Template"))
                {
                    t.Start();
                    GraphicOverrideUtility.ModifyOverrideGraphicSettings(hydratedWalls, targetTemplate!, new RevitIdentityService());
                    t.Commit();
                }

                var appliedOgs = targetTemplate!.GetCategoryOverrides(BuiltInCategory.OST_Walls.ToElementId());
                Assert.AreEqual(ElementId.InvalidElementId, appliedOgs.ProjectionLinePatternId,
                    "Unset line pattern must remain InvalidElementId after round-trip, not become Solid.");
                Assert.AreEqual(LinePatternElement.GetSolidPatternId(), appliedOgs.CutLinePatternId,
                    "Explicit Solid line pattern must round-trip to GetSolidPatternId().");
                Assert.AreEqual(customFill!.Id, appliedOgs.SurfaceForegroundPatternId,
                    "FillPatternElement with Id=0 in template JSON must resolve by Name instead of short-circuiting.");
            });
        }

        [Test]
        public void UnresolvedFillAndLinePatterns_LogWarningsAndReturnInvalidElementId()
        {
            WithRolledBackDocument(doc =>
            {
                var identityService = new RevitIdentityService();
                var missingFill = new ElementIdModel
                {
                    Name = "Missing_Fill_Pattern_XYZ",
                    Class = "Autodesk.Revit.DB.FillPatternElement",
                    Id = 999999,
                    IsTemplate = true
                };
                var missingLine = new ElementIdModel
                {
                    Name = "Missing_Line_Pattern_XYZ",
                    Class = "Autodesk.Revit.DB.LinePatternElement",
                    Id = 888888,
                    IsTemplate = true
                };

                SerializationResultModel.CurrentThreadWarnings.Clear();
                ElementId resolvedFill = GraphicOverrideUtility.ResolveFillPatternId(missingFill, doc, identityService);
                ElementId resolvedLine = GraphicOverrideUtility.ResolveLinePatternId(missingLine, doc, identityService);

                Assert.AreEqual(ElementId.InvalidElementId, resolvedFill,
                    "Unresolved FillPatternElement must return InvalidElementId instead of stale Id.");
                Assert.AreEqual(ElementId.InvalidElementId, resolvedLine,
                    "Unresolved LinePatternElement must return InvalidElementId instead of stale Id.");
                Assert.AreEqual(2, SerializationResultModel.CurrentThreadWarnings.Count,
                    "Each unresolved pattern must emit a structured warning.");
            });
        }

        [Test]
        public void GetCategoryGraphicOverrides_OmitsUnmodifiedCategories_RetainsHiddenCategories_AndSortsCanonically()
        {
            WithRolledBackDocument(doc =>
            {
                Autodesk.Revit.DB.View? templateView = null;
                Category wallsCat = Category.GetCategory(doc, BuiltInCategory.OST_Walls);
                Category? wallSubcat = null;

                using (var t = new Transaction(doc, "Setup Categories and Template"))
                {
                    t.Start();
                    wallSubcat = doc.Settings.Categories.NewSubcategory(wallsCat, "Synthetic_Sort_Subcat");

                    ViewFamilyType floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    Level level = Level.Create(doc, 0.0);
                    ViewPlan seedPlan = ViewPlan.Create(doc, floorPlanType.Id, level.Id);

                    templateView = seedPlan.CreateViewTemplate();
                    templateView.Name = "Synthetic_Omit_And_Sort_Template";

                    var wallsOgs = new OverrideGraphicSettings();
                    wallsOgs.SetProjectionLineColor(new Color(10, 20, 30));
                    templateView.SetCategoryOverrides(BuiltInCategory.OST_Walls.ToElementId(), wallsOgs);

                    var subOgs = new OverrideGraphicSettings();
                    subOgs.SetProjectionLineColor(new Color(40, 50, 60));
                    templateView.SetCategoryOverrides(wallSubcat.Id, subOgs);

                    templateView.SetCategoryHidden(BuiltInCategory.OST_Doors.ToElementId(), true);

                    doc.Delete(seedPlan.Id);
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(new Element[] { templateView! }, doc, isTemplate: true)
                    .OfType<ViewModel>()
                    .First();

                var overrides = extracted.CategoryGraphicOverrides!;
                Assert.IsTrue(overrides.All(o => o.IsModified()),
                    "Every exported category/subcategory entry must be modified or hidden.");
                Assert.IsFalse(overrides.Any(o => o.Category.Name == "Windows"),
                    "Unmodified visible category 'Windows' must be omitted.");

                // Canonical order: top-level categories (ParentCategory == null) sorted by Name ("Doors", "Walls"),
                // then subcategories sorted by Category.ParentCategory.Name ("Walls") -> Category.Name ("Synthetic_Sort_Subcat").
                int doorsIdx = overrides.FindIndex(o => o.Category?.ParentCategory == null && o.Category?.Name == "Doors");
                int wallsIdx = overrides.FindIndex(o => o.Category?.ParentCategory == null && o.Category?.Name == "Walls");
                int subcatIdx = overrides.FindIndex(o => o.Category?.ParentCategory?.Name == "Walls" && o.Category?.Name == "Synthetic_Sort_Subcat");

                Assert.GreaterOrEqual(doorsIdx, 0, "Hidden category 'Doors' must be retained.");
                Assert.GreaterOrEqual(wallsIdx, 0, "Modified category 'Walls' must be retained.");
                Assert.GreaterOrEqual(subcatIdx, 0, "Modified subcategory 'Synthetic_Sort_Subcat' must be retained.");
                Assert.Less(doorsIdx, wallsIdx, "Top-level 'Doors' must sort before 'Walls'.");
                Assert.Less(wallsIdx, subcatIdx, "Top-level categories must sort before subcategories.");

                Assert.IsTrue(overrides[doorsIdx].IsHidden, "Hidden category with no graphic override must be retained.");
                Assert.IsNull(overrides[doorsIdx].GraphicOverride);
                Assert.IsFalse(overrides[wallsIdx].IsHidden);
                Assert.IsNotNull(overrides[wallsIdx].GraphicOverride);
            });
        }

        [Test]
        public void CreatedSeedDuplicatedViewTemplate_ResetsInheritedOverridesHiddenFlagsAndAbsentFilters_AndPreservesFilterEnabledState()
        {
            WithRolledBackDocument(doc =>
            {
                ParameterFilterElement? activeFilter = null;
                ParameterFilterElement? seedOnlyFilter = null;
                Autodesk.Revit.DB.View? sourceTemplate = null;

                using (var t = new Transaction(doc, "Setup Filters, Dirty Seeds, and Source Template"))
                {
                    t.Start();
                    var wallCatIds = new List<ElementId> { BuiltInCategory.OST_Walls.ToElementId() };
                    activeFilter = ParameterFilterElement.Create(doc, "Synthetic_Active_Filter", wallCatIds);
                    seedOnlyFilter = ParameterFilterElement.Create(doc, "Synthetic_SeedOnly_Filter", wallCatIds);

                    ViewFamilyType floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    Level level = Level.Create(doc, 0.0);
                    ViewPlan seedPlan = ViewPlan.Create(doc, floorPlanType.Id, level.Id);

                    // Create a clean source template to extract, with Walls override + ActiveFilter (IsEnabled = false)
                    sourceTemplate = seedPlan.CreateViewTemplate();
                    sourceTemplate.Name = "Synthetic_Source_Clean_Template";
                    var wallOgs = new OverrideGraphicSettings();
                    wallOgs.SetProjectionLineColor(new Color(20, 40, 220));
                    sourceTemplate.SetCategoryOverrides(BuiltInCategory.OST_Walls.ToElementId(), wallOgs);
                    sourceTemplate.SetCategoryHidden(BuiltInCategory.OST_Windows.ToElementId(), false);
                    sourceTemplate.AddFilter(activeFilter.Id);
                    sourceTemplate.SetFilterVisibility(activeFilter.Id, true);
                    sourceTemplate.SetIsFilterEnabled(activeFilter.Id, false);

                    // Ensure every existing FloorPlan template and live FloorPlan view in the doc has dirty overrides/hidden/filters
                    // so whichever seed is duplicated or converted via CreateViewTemplate will carry inherited dirt unless reset.
                    var existingPlanSeeds = new FilteredElementCollector(doc)
                        .OfClass(typeof(Autodesk.Revit.DB.View))
                        .Cast<Autodesk.Revit.DB.View>()
                        .Where(v => v.ViewType == ViewType.FloorPlan && v.Id != sourceTemplate.Id && v.AreGraphicsOverridesAllowed())
                        .ToList();

                    foreach (var seed in existingPlanSeeds)
                    {
                        if (!seed.IsTemplate && seed.ViewTemplateId != ElementId.InvalidElementId)
                        {
                            seed.ViewTemplateId = ElementId.InvalidElementId;
                        }
                        var dirtyOgs = new OverrideGraphicSettings();
                        dirtyOgs.SetProjectionLineColor(new Color(10, 200, 10));
                        seed.SetCategoryOverrides(BuiltInCategory.OST_Furniture.ToElementId(), dirtyOgs);
                        if (seed.CanCategoryBeHidden(BuiltInCategory.OST_Windows.ToElementId()))
                        {
                            seed.SetCategoryHidden(BuiltInCategory.OST_Windows.ToElementId(), true);
                        }
                        if (!seed.GetFilters().Contains(seedOnlyFilter.Id))
                        {
                            seed.AddFilter(seedOnlyFilter.Id);
                        }
                    }

                    doc.Delete(seedPlan.Id);
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(new Element[] { sourceTemplate! }, doc, isTemplate: true)
                    .OfType<ViewModel>()
                    .First();

                // Delete sourceTemplate so ToRevit must create a brand-new template by duplicating a dirty seed
                using (var t = new Transaction(doc, "Delete Source Template"))
                {
                    t.Start();
                    doc.Delete(sourceTemplate!.Id);
                    t.Commit();
                }

                string json = PocoJsonSerializer.ToJson(new ObjectModel[] { extracted });
                var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().First();
                hydrated.Name = "Synthetic_Created_Clean_Template";
                hydrated.Id = 0;
                hydrated.UniqueId = null;

                var results = engine.ToRevit(new ObjectModel[] { hydrated }, doc).ToList();
                Assert.IsTrue(results.All(r => r.Success), string.Join("; ", results.Select(r => r.Message)));

                var createdTemplate = new FilteredElementCollector(doc)
                    .OfClass(typeof(Autodesk.Revit.DB.View))
                    .Cast<Autodesk.Revit.DB.View>()
                    .FirstOrDefault(v => v.IsTemplate && v.Name == "Synthetic_Created_Clean_Template");

                Assert.IsNotNull(createdTemplate);
                Assert.IsFalse(createdTemplate!.GetCategoryOverrides(BuiltInCategory.OST_Furniture.ToElementId()).ProjectionLineColor.IsValid,
                    "Inherited category override on Furniture from seed template must be reset on creation.");
                Assert.IsFalse(createdTemplate.GetCategoryHidden(BuiltInCategory.OST_Windows.ToElementId()),
                    "Inherited IsHidden on Windows from seed template must be reset on creation.");
                Assert.IsFalse(createdTemplate.GetFilters().Contains(seedOnlyFilter!.Id),
                    "Inherited filter absent from incoming model must be removed on creation.");
                Assert.IsTrue(createdTemplate.GetFilters().Contains(activeFilter!.Id),
                    "Incoming filter must be attached.");
                Assert.IsFalse(createdTemplate.GetIsFilterEnabled(activeFilter.Id),
                    "Filter IsEnabled=false must round-trip via GetIsFilterEnabled/SetIsFilterEnabled.");
            });
        }

        [Test]
        public void UpdatedViewTemplate_ResetsRemovedOverridesHiddenFlagsAndAbsentFilters_AndUpdatesFilterEnabledState()
        {
            WithRolledBackDocument(doc =>
            {
                ParameterFilterElement? activeFilter = null;
                ParameterFilterElement? staleFilter = null;
                Autodesk.Revit.DB.View? targetTemplate = null;

                using (var t = new Transaction(doc, "Setup Target Template With Stale Overrides and Filters"))
                {
                    t.Start();
                    var wallCatIds = new List<ElementId> { BuiltInCategory.OST_Walls.ToElementId() };
                    activeFilter = ParameterFilterElement.Create(doc, "Synthetic_Update_Active_Filter", wallCatIds);
                    staleFilter = ParameterFilterElement.Create(doc, "Synthetic_Update_Stale_Filter", wallCatIds);

                    ViewFamilyType floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    Level level = Level.Create(doc, 0.0);
                    ViewPlan seedPlan = ViewPlan.Create(doc, floorPlanType.Id, level.Id);

                    targetTemplate = seedPlan.CreateViewTemplate();
                    targetTemplate.Name = "Synthetic_Update_Target_Template";

                    var dirtyOgs = new OverrideGraphicSettings();
                    dirtyOgs.SetProjectionLineColor(new Color(10, 200, 10));
                    targetTemplate.SetCategoryOverrides(BuiltInCategory.OST_Furniture.ToElementId(), dirtyOgs);
                    targetTemplate.SetCategoryHidden(BuiltInCategory.OST_Windows.ToElementId(), true);
                    targetTemplate.AddFilter(staleFilter.Id);
                    targetTemplate.AddFilter(activeFilter.Id);
                    targetTemplate.SetIsFilterEnabled(activeFilter.Id, true);

                    doc.Delete(seedPlan.Id);
                    t.Commit();
                }

                var engine = new StandardSerializationEngine();
                var incomingModel = engine.ByRevit(new Element[] { targetTemplate! }, doc, isTemplate: true)
                    .OfType<ViewModel>()
                    .First();

                // Remove Furniture override, unhide Windows (by removing from list), remove staleFilter, and disable activeFilter
                incomingModel.CategoryGraphicOverrides!.RemoveAll(o =>
                    o.Category.Name == "Furniture" || o.Category.Name == "Windows");
                incomingModel.ViewFilterOverrides!.RemoveAll(f =>
                    f.FilterId?.Name == "Synthetic_Update_Stale_Filter");
                var activeEntry = incomingModel.ViewFilterOverrides.First(f => f.FilterId?.Name == "Synthetic_Update_Active_Filter");
                activeEntry.IsEnabled = false;

                var updateResults = engine.ToRevit(new ObjectModel[] { incomingModel }, doc).ToList();
                Assert.IsTrue(updateResults.All(r => r.Success), string.Join("; ", updateResults.Select(r => r.Message)));

                Assert.IsFalse(targetTemplate!.GetCategoryOverrides(BuiltInCategory.OST_Furniture.ToElementId()).ProjectionLineColor.IsValid,
                    "Removed category override on Furniture must be reset on update.");
                Assert.IsFalse(targetTemplate.GetCategoryHidden(BuiltInCategory.OST_Windows.ToElementId()),
                    "Removed IsHidden on Windows must be reset on update.");
                Assert.IsFalse(targetTemplate.GetFilters().Contains(staleFilter!.Id),
                    "Absent filter must be removed on update.");
                Assert.IsTrue(targetTemplate.GetFilters().Contains(activeFilter!.Id));
                Assert.IsFalse(targetTemplate.GetIsFilterEnabled(activeFilter.Id),
                    "Updated filter IsEnabled=false must be applied.");

                var secondPass = engine.ToRevit(new ObjectModel[] { incomingModel }, doc).ToList();
                Assert.AreEqual("Unchanged", secondPass[0].Action,
                    "Re-applying the identical ViewModel after update must report Unchanged.");
            });
        }
    }
}
