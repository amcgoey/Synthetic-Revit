using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Operations.Diffing;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class CategoryIdentityAndLifecycleRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ResolveElementIdAndResolveElement_CategoryClass_DoNotThrowArgumentException()
        {
            WithRolledBackDocument(doc =>
            {
                var identity = new RevitIdentityService();
                var model = new ElementIdModel
                {
                    Name = "Walls",
                    Class = "Autodesk.Revit.DB.Category",
                    IsTemplate = true
                };

                Element? elem = null;
                ElementId? resolvedId = null;

                Assert.DoesNotThrow(() => elem = identity.ResolveElement(model, doc));
                Assert.DoesNotThrow(() => resolvedId = identity.ResolveElementId(model, doc));

                Assert.IsNull(elem, "Category is not a Revit Element; ResolveElement must return null without calling OfClass(typeof(Category)).");
                Assert.AreEqual(BuiltInIdHelper.ToElementId(BuiltInCategory.OST_Walls), resolvedId,
                    "ResolveElementId must route typeof(Category) to ResolveCategory.");
            });
        }

        [Test]
        public void ToCategoryIdModelAndResolveCategory_ScopesSubcategoriesAndIgnoresPositiveIdsInCrossDocumentMode()
        {
            WithRolledBackDocumentPair((docA, docB) =>
            {
                var identity = new RevitIdentityService();

                Category? docAWallSub = null;
                Category? docADoorSub = null;
                docA.ExecuteTransaction("Create DocA Subcategories", FailurePipelines.ObserveOnly(), () =>
                {
                    Category wallsA = Category.GetCategory(docA, BuiltInCategory.OST_Walls);
                    Category doorsA = Category.GetCategory(docA, BuiltInCategory.OST_Doors);
                    docAWallSub = docA.Settings.Categories.NewSubcategory(wallsA, "Synthetic_Scoped_Subcat");
                    docADoorSub = docA.Settings.Categories.NewSubcategory(doorsA, "Synthetic_Scoped_Subcat");
                });

                Category? docBWallSub = null;
                Category? docBDoorSub = null;
                docB.ExecuteTransaction("Create DocB Subcategories", FailurePipelines.ObserveOnly(), () =>
                {
                    Category wallsB = Category.GetCategory(docB, BuiltInCategory.OST_Walls);
                    Category doorsB = Category.GetCategory(docB, BuiltInCategory.OST_Doors);
                    // Create in reverse order so positive IDs differ/collide across docs.
                    docBDoorSub = docB.Settings.Categories.NewSubcategory(doorsB, "Synthetic_Scoped_Subcat");
                    docBWallSub = docB.Settings.Categories.NewSubcategory(wallsB, "Synthetic_Scoped_Subcat");
                });

                CategoryIdModel extractedA = identity.ToCategoryIdModel(docAWallSub!, docA, isTemplate: false);
                Assert.AreEqual("Synthetic_Scoped_Subcat", extractedA.Name);
                Assert.IsNotNull(extractedA.ParentCategory);
                Assert.AreEqual("Walls", extractedA.ParentCategory!.Name);
                Assert.AreEqual("OST_Walls", extractedA.ParentCategory.BuiltInCategoryName);

                // Even with IsTemplate == false and a misleading positive Id from docB's Doors subcategory,
                // CrossDocument mode MUST ignore positive Id and scope strictly to Walls.SubCategories.
                extractedA.Id = BuiltInIdHelper.GetIdValue(docBDoorSub!.Id);
                Category? resolvedInB = identity.ResolveCategory(extractedA, docB, IdentityMatchMode.CrossDocument);
                Assert.IsNotNull(resolvedInB);
                Assert.AreEqual(docBWallSub!.Id, resolvedInB!.Id,
                    "CrossDocument ResolveCategory must resolve to Doc B's Walls subcategory without trusting positive IDs or reusing Doc A Category objects.");
                Assert.AreNotSame(docAWallSub, resolvedInB);

                // Non-existent subcategory under Walls must NOT leak across to Doors.
                var missingUnderWalls = new CategoryIdModel
                {
                    Name = "Synthetic_Only_On_Doors",
                    ParentCategory = new CategoryIdModel { Name = "Walls", BuiltInCategoryName = "OST_Walls", Id = (long)BuiltInCategory.OST_Walls }
                };
                docB.ExecuteTransaction("Create Doors-Only Subcategory", FailurePipelines.ObserveOnly(), () =>
                {
                    Category doorsB = Category.GetCategory(docB, BuiltInCategory.OST_Doors);
                    docB.Settings.Categories.NewSubcategory(doorsB, "Synthetic_Only_On_Doors");
                });
                Assert.IsNull(identity.ResolveCategory(missingUnderWalls, docB),
                    "Parent-scoped subcategory lookup must never fall back to another parent category.");
            });
        }

        [Test]
        public void TopLevelCategoryModel_ResolvesDiffsImportsBindsAndSkipsAliasSwapAndDelete()
        {
            WithRolledBackDocument(doc =>
            {
                var identity = new RevitIdentityService();
                Category wallsCat = Category.GetCategory(doc, BuiltInCategory.OST_Walls);
                int originalWeight = wallsCat.GetLineWeight(GraphicsStyleType.Projection) ?? 1;
                int targetWeight = originalWeight == 5 ? 6 : 5;

                CategoryModel incoming = wallsCat.ToCategoryModel(doc, isTemplate: true);
                incoming.LineWeightProjection = targetWeight;
                incoming.Aliases = new List<string> { "Doors" }; // Must NOT trigger AliasSwapEngine or doc.Delete on Doors category

                // 1. ResolveTargetCategory
                Category? target = StandardTypeRegistry.ResolveTargetCategory(incoming, doc, identity);
                Assert.IsNotNull(target);
                Assert.AreEqual(wallsCat.Id, target!.Id);

                // 2. Diff engine
                var diffEngine = new PocoToRevitDiffEngine(identity);
                var clusters = diffEngine.Compare(new ObjectModel[] { incoming }, doc).ToList();
                Assert.AreEqual(1, clusters.Count, "Expected top-level CategoryModel diff cluster.");
                Assert.IsTrue(clusters[0].TypeMappings.SelectMany(m => m.ParameterResolutions)
                    .Any(r => r.ParameterName == "LineWeightProjection"),
                    "Diff must report LineWeightProjection change.");

                // 3. ToRevit import + bind + alias/delete exclusion
                SerializationResultModel.ClearWarnings();
                var engine = new StandardSerializationEngine();
                var results = engine.ToRevit(new ObjectModel[] { incoming }, doc).ToList();
                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success, results[0].Message);
                Assert.AreEqual("Updated", results[0].Action);

                Assert.AreEqual(targetWeight, wallsCat.GetLineWeight(GraphicsStyleType.Projection));
                Assert.AreEqual("Walls", incoming.Name, "BindResultingElementToModel must preserve CategoryModel.Name.");
                Assert.AreEqual("OST_Walls", incoming.CategoryId.BuiltInCategoryName);
                Assert.IsNotNull(Category.GetCategory(doc, BuiltInCategory.OST_Doors),
                    "Category aliases must be excluded from AliasSwapEngine and doc.Delete.");

                // 4. Re-running ToRevit with matching state (without incoming aliases) detects Unchanged
                incoming.Aliases = null;
                var rerun = engine.ToRevit(new ObjectModel[] { incoming }, doc).ToList();
                Assert.AreEqual("Unchanged", rerun[0].Action);
            });
        }

        [Test]
        public void ScheduleSettingsCategoryId_UsesCategoryIdModel_AndProducesZeroFalseDependencyWarnings()
        {
            WithRolledBackDocument(doc =>
            {
                var identity = new RevitIdentityService();
                ViewSchedule? doorSchedule = null;
                doc.ExecuteTransaction("Create Door Schedule", FailurePipelines.ObserveOnly(), () =>
                {
                    doorSchedule = ViewSchedule.CreateSchedule(doc, BuiltInIdHelper.ToElementId(BuiltInCategory.OST_Doors));
                    doorSchedule.Name = "Synthetic_CatId_Door_Schedule";
                });

                var engine = new StandardSerializationEngine();
                ViewModel extracted = engine.ByRevit(new Element[] { doorSchedule! }, doc, isTemplate: true)
                    .OfType<ViewModel>()
                    .Single();

                Assert.IsNotNull(extracted.ScheduleSettings);
                Assert.IsNotNull(extracted.ScheduleSettings!.CategoryId);
                Assert.AreEqual("OST_Doors", extracted.ScheduleSettings.CategoryId!.BuiltInCategoryName);
                Assert.AreEqual((long)BuiltInCategory.OST_Doors, extracted.ScheduleSettings.CategoryId.Id);

                SerializationResultModel.ClearWarnings();
                var deps = RevitDomDependencyScanner.Scan(extracted).ToList();
                Assert.IsFalse(deps.Any(d => d.Id == (long)BuiltInCategory.OST_Doors || d.Name == "OST_Doors"),
                    "OST_Doors must not be emitted by RevitDomDependencyScanner.");

                identity.GetElementsByElementIdModels(doc, deps);
                Assert.IsFalse(SerializationResultModel.CurrentThreadWarnings.Any(w => w.Contains("OST_Doors")),
                    "Zero false-positive 'Dependency not found' warnings should be logged for OST_Doors.");
            });
        }

        [Test]
        public void PocoToRevitDiffEngine_Compare_IsolatesCurrentThreadWarningsForCategoryAndView()
        {
            WithRolledBackDocument(doc =>
            {
                const string sentinel = "SENTINEL_PREEXISTING_WARNING";
                var innerIdentity = new RevitIdentityService();
                var warningIdentity = new WarningEmittingCategoryIdentityService(innerIdentity);

                // 1. CategoryModel extraction warning must not leak out of CompareCategory
                Category wallsCat = Category.GetCategory(doc, BuiltInCategory.OST_Walls);
                CategoryModel incomingCategory = wallsCat.ToCategoryModel(doc, isTemplate: true);
                incomingCategory.LineWeightProjection = (wallsCat.GetLineWeight(GraphicsStyleType.Projection) ?? 1) == 5 ? 6 : 5;

                SerializationResultModel.ClearWarnings();
                SerializationResultModel.LogWarning(sentinel);
                try
                {
                    var diffEngine = new PocoToRevitDiffEngine(warningIdentity);
                    _ = diffEngine.Compare(new ObjectModel[] { incomingCategory }, doc).ToList();

                    Assert.IsTrue(warningIdentity.WarningEmitted,
                        "Expected CategoryTranslator.ExtractSpecifics to hit the warning-emitting identity path.");
                    CollectionAssert.AreEqual(new[] { sentinel }, SerializationResultModel.CurrentThreadWarnings,
                        "CompareCategory must preserve pre-existing warnings and leak zero new warnings.");
                }
                finally
                {
                    SerializationResultModel.ClearWarnings();
                }

                // 2. ViewModel CompareIdRef ambiguous bare View lookup warning must not leak out of CompareViewSpecificProperties
                var vftFloor = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                var level = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .FirstOrDefault();
                Assert.IsNotNull(vftFloor, "Expected a FloorPlan ViewFamilyType.");
                Assert.IsNotNull(level, "Expected a Level.");

                string sharedViewName = "DiffWarningIsolation_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                View? liveFloor = null;
                View? templateFloor = null;
                doc.ExecuteTransaction("Create Ambiguous View Pair", FailurePipelines.ObserveOnly(), () =>
                {
                    liveFloor = ViewPlan.Create(doc, vftFloor!.Id, level!.Id);
                    liveFloor.Name = sharedViewName;

                    var seedFloor = ViewPlan.Create(doc, vftFloor.Id, level.Id);
                    templateFloor = seedFloor.CreateViewTemplate();
                    templateFloor.Name = sharedViewName;
                    doc.Delete(seedFloor.Id);
                });

                // Sanity check that the bare View lookup actually emits the ambiguous warning on this fixture
                SerializationResultModel.ClearWarnings();
                var ambiguousRef = new ElementIdModel
                {
                    Name = sharedViewName,
                    Class = "Autodesk.Revit.DB.View",
                    IsTemplate = true
                };
                _ = innerIdentity.ResolveElementId(ambiguousRef, doc);
                Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings.Any(w => w.Contains("Ambiguous bare View lookup")),
                    $"Expected ambiguous bare View lookup warning. Actual: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");

                var incomingView = new ViewModel
                {
                    Name = sharedViewName,
                    Class = templateFloor!.GetType().FullName ?? "Autodesk.Revit.DB.ViewPlan",
                    Category = "Views",
                    IsTemplate = true,
                    IsViewTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", templateFloor.ViewType.ToString()),
                    Phase = ambiguousRef
                };

                SerializationResultModel.ClearWarnings();
                SerializationResultModel.LogWarning(sentinel);
                try
                {
                    var diffEngine = new PocoToRevitDiffEngine(innerIdentity);
                    _ = diffEngine.Compare(new ObjectModel[] { incomingView }, doc).ToList();

                    CollectionAssert.AreEqual(new[] { sentinel }, SerializationResultModel.CurrentThreadWarnings,
                        "CompareViewSpecificProperties must preserve pre-existing warnings and leak zero new warnings from CompareIdRef.");
                }
                finally
                {
                    SerializationResultModel.ClearWarnings();
                }
            });
        }

        private sealed class WarningEmittingCategoryIdentityService : IIdentityService
        {
            private readonly IIdentityService _inner;

            public WarningEmittingCategoryIdentityService(IIdentityService inner)
            {
                _inner = inner;
            }

            public bool WarningEmitted { get; private set; }

            public ElementIdModel ToModel(ElementId id, Document doc, bool isTemplate = false)
                => _inner.ToModel(id, doc, isTemplate);

            public ParameterIdModel ToParameterIdModel(ElementId paramId, Document doc, bool isTemplate = false, string? storageType = null)
                => _inner.ToParameterIdModel(paramId, doc, isTemplate, storageType);

            public ParameterIdModel ToParameterIdModel(Parameter parameter, Document doc, bool isTemplate = false)
                => _inner.ToParameterIdModel(parameter, doc, isTemplate);

            public CategoryIdModel ToCategoryIdModel(Category category, Document doc, bool isTemplate = false)
            {
                WarningEmitted = true;
                SerializationResultModel.LogWarning("CATEGORY_EXTRACT_WARNING");
                return _inner.ToCategoryIdModel(category, doc, isTemplate);
            }

            public ElementId ResolveElementId(ElementIdModel model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
                => _inner.ResolveElementId(model, doc, mode);

            public ElementId ResolveViewTemplate(ElementIdModel? model, Document doc, ViewType? expectedViewType = null, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
                => _inner.ResolveViewTemplate(model, doc, expectedViewType, mode);

            public ElementId ResolveViewId(ElementIdModel? model, Document doc, bool isTemplate, ViewType? expectedViewType = null, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
                => _inner.ResolveViewId(model, doc, isTemplate, expectedViewType, mode);

            public Element ResolveElement(ElementIdModel model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
                => _inner.ResolveElement(model, doc, mode);

            public ElementId ResolveParameterId(ParameterIdModel? model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
                => _inner.ResolveParameterId(model, doc, mode);

            public Category? ResolveCategory(CategoryIdModel? model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
                => _inner.ResolveCategory(model, doc, mode);

            public IEnumerable<Element> GetElementsByElementIdModels(Document doc, IEnumerable<ElementIdModel> identifiers, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
                => _inner.GetElementsByElementIdModels(doc, identifiers, mode);
        }
    }
}
