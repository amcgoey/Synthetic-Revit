using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class StandardSerializationEngineIsolatedDocRevitTests : RevitIsolatedDocumentFixture
    {
        private (Document ProjectDoc, Document FamilyDoc) OpenProjectAndEditableFamilyDocs()
        {
            Document projDoc = NewTrackedProjectDocument(UnitSystem.Metric);
            Family? editableFamily = new FilteredElementCollector(projDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable);

            if (editableFamily != null)
            {
                Document famDoc = projDoc.EditFamily(editableFamily);
                if (famDoc != null)
                {
                    TrackDocument(famDoc);
                    return (projDoc, famDoc);
                }
            }

            projDoc.Close(false);

            projDoc = OpenIsolatedTestTemplateCopy();
            editableFamily = new FilteredElementCollector(projDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable);

            if (editableFamily != null)
            {
                Document famDoc = projDoc.EditFamily(editableFamily);
                if (famDoc != null)
                {
                    TrackDocument(famDoc);
                    return (projDoc, famDoc);
                }
            }

            throw new InvalidOperationException("Could not find an editable family in test document to open family document.");
        }

        [Test]
        public void ToRevit_DocumentScope_EnforcesUniversalFamilyAndProjectScopes()
        {
            var (projDoc, famDoc) = OpenProjectAndEditableFamilyDocs();

            var engine = new StandardSerializationEngine();

            // 1. In Family Document: ProjectOnly types + unknown classes are skipped with Success = true, Action = "Skipped"
            var wallType = new HostObjTypeModel { Name = "Generic Wall", Class = "Autodesk.Revit.DB.WallType" };
            var gridType = new ElementTypeModel { Name = "1/4 Circle", Class = "Autodesk.Revit.DB.GridType" };
            var paramElement = new ParameterElementModel { Name = "CostCode", Class = "Autodesk.Revit.DB.ParameterElement" };
            var familySymbol = new ElementTypeModel { Name = "Door 36x84", Class = "Autodesk.Revit.DB.FamilySymbol" };
            var viewFamilyType = new ElementTypeModel { Name = "Floor Plan", Class = "Autodesk.Revit.DB.ViewFamilyType" };
            var unknownClass = new ElementModel { Name = "CustomWidget", Class = "Custom.Unknown.WidgetType" };

            var outOfScopeFamilyBatch = new List<ObjectModel> { wallType, gridType, paramElement, familySymbol, viewFamilyType, unknownClass };
            var familyResults = engine.ToRevit(outOfScopeFamilyBatch, famDoc).ToList();

            Assert.AreEqual(6, familyResults.Count);
            foreach (var r in familyResults)
            {
                Assert.IsTrue(r.Success, $"Model {r.Model} must succeed with Skipped action.");
                Assert.AreEqual("Skipped", r.Action, $"Model {r.Model} must have Action = Skipped.");
                Assert.IsTrue(r.Message!.Contains("out of scope for family document"), $"Message should state out of scope for family document: {r.Message}");
            }

            // Verify Universal + FamilyOnly scope checks in family document
            var universalModels = new ObjectModel[]
            {
                new LinePatternElementModel { Class = "Autodesk.Revit.DB.LinePatternElement" },
                new FillPatternElementModel { Class = "Autodesk.Revit.DB.FillPatternElement" },
                new PropertySetElementModel { Class = "Autodesk.Revit.DB.PropertySetElement" },
                new MaterialModel { Class = "Autodesk.Revit.DB.Material" },
                new CategoryModel { Class = "Autodesk.Revit.DB.Category" },
                new DimensionTypeModel { Class = "Autodesk.Revit.DB.DimensionType" },
                new FilledRegionTypeModel { Class = "Autodesk.Revit.DB.FilledRegionType" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.TextNoteType" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.ModelTextType" },
                new ElementTypeModel { Class = "Autodesk.Revit.DB.TextElementType" } // FamilyOnly
            };

            foreach (var m in universalModels)
            {
                Assert.IsTrue(StandardTypeRegistry.IsInDocumentScope(m, famDoc.IsFamilyDocument),
                    $"Model {m.GetType().Name} with class {(m as ElementModel)?.Class} must be in scope for family document.");
            }

            // 2. In Project Document: FamilyOnly type (TextElementType) is skipped with Success = true, Action = "Skipped"
            //    and unknown class in project scope fails translator lookup cleanly.
            var textElementType = new ElementTypeModel { Name = "Family Label 1/8", Class = "Autodesk.Revit.DB.TextElementType" };
            var unknownProjClass = new ElementModel { Name = "UnregisteredProjModel", Class = "Custom.Unknown.ProjectModel" };
            var projResults = engine.ToRevit(new ObjectModel[] { textElementType, unknownProjClass }, projDoc).ToList();

            Assert.AreEqual(2, projResults.Count);

            var textElementResult = projResults.First(r => r.Model == textElementType);
            Assert.IsTrue(textElementResult.Success);
            Assert.AreEqual("Skipped", textElementResult.Action);
            Assert.IsTrue(textElementResult.Message!.Contains("out of scope for project document"));

            var unknownProjResult = projResults.First(r => r.Model == unknownProjClass);
            Assert.IsFalse(unknownProjResult.Success);
            Assert.AreEqual("Failed", unknownProjResult.Action);
            Assert.IsTrue(unknownProjResult.Message!.Contains("No translator registered"));
        }

        [Test]
        public void Analyze_DocumentScope_OmitsOutOfScopeClustersInProjectAndFamilyDocs()
        {
            var (projDoc, famDoc) = OpenProjectAndEditableFamilyDocs();

            var engine = new StandardSerializationEngine();

            var linePattern = new LinePatternElementModel { Name = "Dash 1/8", Class = "Autodesk.Revit.DB.LinePatternElement", Category = "Line Patterns" };
            var textElementType = new ElementTypeModel { Name = "FamLabel", Class = "Autodesk.Revit.DB.TextElementType", Category = "Text Element Types" };
            var wallType = new HostObjTypeModel { Name = "Generic 8\"", Class = "Autodesk.Revit.DB.WallType", Category = "Walls" };
            var unknownType = new ElementModel { Name = "UnknownThing", Class = "Custom.Unknown.Class", Category = "Custom" };

            var allModels = new List<ObjectModel> { linePattern, textElementType, wallType, unknownType };

            // 1. Analyze against family doc: WallType and unknown types must be omitted from diff clusters
            var familyClusters = engine.Analyze(allModels, famDoc).ToList();
            var familyCategories = familyClusters.SelectMany(c => c.Items).Select(i => i.CategoryName).Distinct().ToList();

            Assert.IsFalse(familyCategories.Contains("Walls"), "WallType must be omitted from family diff clusters.");
            Assert.IsFalse(familyCategories.Contains("Custom"), "Unknown classes must be omitted from family diff clusters.");

            // 2. Analyze against project doc: TextElementType must be omitted from diff clusters
            var projectClusters = engine.Analyze(allModels, projDoc).ToList();
            var projectCategories = projectClusters.SelectMany(c => c.Items).Select(i => i.CategoryName).Distinct().ToList();

            Assert.IsFalse(projectCategories.Contains("Text Element Types"), "TextElementType must be omitted from project diff clusters.");
        }

        [Test]
        public void ToRevit_FamilySymbol_TwoDoc_LoadedSiblingDuplication_RoundTrip()
        {
            Document docA = OpenIsolatedTestTemplateCopy();
            Document docB = OpenIsolatedTestTemplateCopy();

            FamilySymbol? seedA = new FilteredElementCollector(docA)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(s => s.GetType() == typeof(FamilySymbol) && s.Family != null && !s.Family.IsInPlace && s.Category != null && !string.IsNullOrEmpty(s.Family.Name));
            Assert.IsNotNull(seedA, "TestTemplate must contain a loadable FamilySymbol.");

            string targetFamilyName = seedA!.Family.Name;
            string newSymbolName = "SiblingSymbol_143_" + Guid.NewGuid().ToString("N").Substring(0, 6);

            FamilySymbol duplicatedA;
            using (var tA = new Transaction(docA, "Create Sibling FamilySymbol"))
            {
                tA.Start();
                duplicatedA = (FamilySymbol)seedA.Duplicate(newSymbolName);
                tA.Commit();
            }

            var engine = new StandardSerializationEngine();
            var extracted = engine.ByRevit(new Element[] { duplicatedA }, docA, isTemplate: true).ToList();
            Assert.AreEqual(1, extracted.Count);

            string json = StandardSerializationEngine.ToJson(extracted);
            var rehydrated = StandardSerializationEngine.FromJson(json).ToList();
            Assert.AreEqual(1, rehydrated.Count);

            var fsModel = rehydrated[0] as ElementTypeModel;
            Assert.IsNotNull(fsModel);
            Assert.AreEqual(targetFamilyName, fsModel!.FamilyName);

            var clusters = engine.Analyze(rehydrated, docB).ToList();
            Assert.IsFalse(clusters.SelectMany(c => c.Items).Any(i => i.ItemName == newSymbolName),
                "New sibling symbol should not yet exist in docB.");

            var results = engine.ToRevit(rehydrated, docB).ToList();
            Assert.AreEqual(1, results.Count);
            Assert.IsTrue(results[0].Success, $"ToRevit failed: {results[0].Message}");
            Assert.AreEqual("Created", results[0].Action);

            var createdInDocB = new FilteredElementCollector(docB)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(s => s.Name == newSymbolName && string.Equals(s.Family?.Name, targetFamilyName, StringComparison.OrdinalIgnoreCase));
            Assert.IsNotNull(createdInDocB, $"Symbol '{newSymbolName}' must be duplicated strictly inside loaded family '{targetFamilyName}'.");
        }

        [Test]
        public void ToRevit_FamilySymbol_TwoDoc_ConflictingFamilyDoesNotOverwriteUnrelatedFamily()
        {
            Document docA = OpenIsolatedTestTemplateCopy();
            Document docB = OpenIsolatedTestTemplateCopy();

            var symbolsA = new FilteredElementCollector(docA)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .Where(s => s.GetType() == typeof(FamilySymbol) && s.Family != null && !s.Family.IsInPlace && s.Category != null && !string.IsNullOrEmpty(s.Family.Name))
                .GroupBy(s => s.Family.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            Assert.GreaterOrEqual(symbolsA.Count, 2, "TestTemplate must contain at least 2 distinct loadable families.");
            FamilySymbol fam1SeedA = symbolsA[0];
            string fam1Name = fam1SeedA.Family.Name;
            string fam2Name = symbolsA[1].Family.Name;

            string collidingName = "CollideSymbol_143_" + Guid.NewGuid().ToString("N").Substring(0, 6);

            FamilySymbol createdInA;
            using (var tA = new Transaction(docA, "Create Fam1 Symbol in DocA"))
            {
                tA.Start();
                createdInA = (FamilySymbol)fam1SeedA.Duplicate(collidingName);
                tA.Commit();
            }

            // In docB, create a same-named symbol under fam2 (NOT fam1)
            FamilySymbol? fam2SeedB = new FilteredElementCollector(docB)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(s => string.Equals(s.Family?.Name, fam2Name, StringComparison.OrdinalIgnoreCase));
            Assert.IsNotNull(fam2SeedB);

            ElementId fam2SymbolIdB;
            using (var tB = new Transaction(docB, "Create Conflicting Fam2 Symbol in DocB"))
            {
                tB.Start();
                var fam2SymB = (FamilySymbol)fam2SeedB!.Duplicate(collidingName);
                fam2SymbolIdB = fam2SymB.Id;
                tB.Commit();
            }

            var engine = new StandardSerializationEngine();
            var rehydrated = StandardSerializationEngine.FromJson(
                StandardSerializationEngine.ToJson(engine.ByRevit(new Element[] { createdInA }, docA, isTemplate: true))).ToList();

            var results = engine.ToRevit(rehydrated, docB).ToList();
            Assert.AreEqual(1, results.Count);
            Assert.IsTrue(results[0].Success, $"ToRevit failed: {results[0].Message}");
            Assert.AreEqual("Created", results[0].Action, "Conflicting family in docB must not match; must duplicate inside fam1 instead.");

            var docBColliders = new FilteredElementCollector(docB)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .Where(s => s.Name == collidingName)
                .ToList();

            Assert.IsTrue(docBColliders.Any(s => string.Equals(s.Family?.Name, fam1Name, StringComparison.OrdinalIgnoreCase)),
                "fam1 must receive the newly duplicated symbol.");
            var untouchedFam2 = docB.GetElement(fam2SymbolIdB) as FamilySymbol;
            Assert.IsNotNull(untouchedFam2, "Unrelated fam2 symbol in docB must remain intact.");
            Assert.AreEqual(collidingName, untouchedFam2!.Name);
            Assert.AreEqual(fam2Name, untouchedFam2.Family?.Name);
        }

        [Test]
        public void ToRevit_FamilySymbol_TwoDoc_UnloadedFamilyRollsBackInnerTransactionOnly()
        {
            Document docA = OpenIsolatedTestTemplateCopy();
            Document docB = NewTrackedProjectDocument(UnitSystem.Metric);

            var docBFamilyNames = new HashSet<string>(
                new FilteredElementCollector(docB).OfClass(typeof(Family)).Cast<Family>().Select(f => f.Name),
                StringComparer.OrdinalIgnoreCase);

            FamilySymbol? missingInDocB = new FilteredElementCollector(docA)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(s => s.GetType() == typeof(FamilySymbol) && s.Family != null && !s.Family.IsInPlace && !string.IsNullOrEmpty(s.Family.Name) && !docBFamilyNames.Contains(s.Family.Name));
            Assert.IsNotNull(missingInDocB, "Need a FamilySymbol in TestTemplate whose Family is not in blank metric project.");

            string missingFamilyName = missingInDocB!.Family.Name;

            var engine = new StandardSerializationEngine();
            var rehydratedFs = StandardSerializationEngine.FromJson(
                StandardSerializationEngine.ToJson(engine.ByRevit(new Element[] { missingInDocB }, docA, isTemplate: true))).ToList();
            Assert.AreEqual(1, rehydratedFs.Count);

            var healthyMat = new MaterialModel
            {
                Name = "HealthyBatchMat_143_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                Class = "Autodesk.Revit.DB.Material"
            };

            var results = engine.ToRevit(new ObjectModel[] { rehydratedFs[0], healthyMat }, docB).ToList();
            Assert.AreEqual(2, results.Count);

            var fsRes = results.First(r => r.Model == rehydratedFs[0]);
            Assert.IsFalse(fsRes.Success, "Missing parent family must fail.");
            Assert.AreEqual("Failed", fsRes.Action);
            Assert.IsTrue(fsRes.Message.Contains(missingFamilyName), $"Failure message must name missing FamilyName '{missingFamilyName}', got: {fsRes.Message}");

            var matRes = results.First(r => r.Model == healthyMat);
            Assert.IsTrue(matRes.Success, "Healthy sibling model in same TransactionGroup must commit.");
            Assert.AreEqual("Created", matRes.Action);

            Assert.IsTrue(new FilteredElementCollector(docB).OfClass(typeof(Material)).Any(m => m.Name == healthyMat.Name));
        }

        [Test]
        public void ViewDrafting_CrossDocumentRoundTrip_PreservesPropertiesWithoutWarnings()
        {
            Document docA = NewTrackedProjectDocument(UnitSystem.Metric);
            Document docB = NewTrackedProjectDocument(UnitSystem.Metric);

            ViewDrafting sourceDrafting;
            using (var t = new Transaction(docA, "Create Source ViewDrafting"))
            {
                t.Start();
                var draftingType = new FilteredElementCollector(docA)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .First(vt => vt.ViewFamily == ViewFamily.Drafting);
                sourceDrafting = ViewDrafting.Create(docA, draftingType.Id);
                sourceDrafting.Name = "CrossDoc_Drafting_01";
                sourceDrafting.Scale = 50;
                sourceDrafting.DetailLevel = ViewDetailLevel.Fine;
                t.Commit();
            }

            var engine = new StandardSerializationEngine();
            var extracted = engine.ByRevit(new Element[] { sourceDrafting }, docA, isTemplate: true).ToList();
            Assert.AreEqual(1, extracted.Count);
            string json = PocoJsonSerializer.ToJson(extracted);
            var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().ToList();
            Assert.AreEqual(1, hydrated.Count);

            var results = engine.ToRevit(hydrated, docB).ToList();
            Assert.AreEqual(1, results.Count);
            Assert.IsTrue(results[0].Success, results[0].Message);
            Assert.AreEqual("Created", results[0].Action);
            Assert.IsEmpty(results[0].Warnings, $"ViewDrafting round-trip should produce zero warnings, got: {string.Join("; ", results[0].Warnings)}");

            var created = new FilteredElementCollector(docB)
                .OfClass(typeof(ViewDrafting))
                .Cast<ViewDrafting>()
                .FirstOrDefault(v => !v.IsTemplate && v.Name == "CrossDoc_Drafting_01");
            Assert.IsNotNull(created);
            Assert.AreEqual(50, created!.Scale);
            Assert.AreEqual(ViewDetailLevel.Fine, created.DetailLevel);
        }

        [Test]
        public void Legend_CrossDocumentRoundTrip_DuplicatesWhenSeedExists_AndSkipsGracefullyWhenZeroTargetLegends()
        {
            Document emptyDoc = NewTrackedProjectDocument(UnitSystem.Metric);
            Document templateDoc = OpenIsolatedTestTemplateCopy();

            // 1. Zero target Legends in emptyDoc -> Action = "Skipped", Success = true + warning, while committing sibling ViewDrafting
            var legendModelForEmpty = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard_Legend_MissingSeed",
                IsViewTemplate = false,
                IsTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "Legend"),
                Scale = 50
            };
            var siblingDrafting = new ViewModel
            {
                Class = "Autodesk.Revit.DB.ViewDrafting",
                Name = "Sibling_Drafting_WithSkippedLegend",
                IsViewTemplate = false,
                IsTemplate = true,
                ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DraftingView")
            };

            var engine = new StandardSerializationEngine();
            var emptyResults = engine.ToRevit(new ObjectModel[] { legendModelForEmpty, siblingDrafting }, emptyDoc).ToList();
            Assert.AreEqual(2, emptyResults.Count);

            var skippedLegendRes = emptyResults.First(r => ReferenceEquals(r.Model, legendModelForEmpty));
            Assert.IsTrue(skippedLegendRes.Success, "Missing-seed Legend must skip with Success == true.");
            Assert.AreEqual("Skipped", skippedLegendRes.Action, "Missing-seed Legend must return Action == Skipped.");
            Assert.IsTrue(skippedLegendRes.Warnings.Any(w => w.Contains("Legend")), "Skipped Legend must emit a warning.");

            var siblingRes = emptyResults.First(r => ReferenceEquals(r.Model, siblingDrafting));
            Assert.IsTrue(siblingRes.Success, siblingRes.Message);
            Assert.AreEqual("Created", siblingRes.Action);

            // 2. When target document has an existing Legend seed, Legend duplicates and transfers Scale/Name
            View? seedLegend = new FilteredElementCollector(templateDoc)
                .OfClass(typeof(View))
                .Cast<View>()
                .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.Legend);

            if (seedLegend != null)
            {
                var extracted = engine.ByRevit(new Element[] { seedLegend }, templateDoc, isTemplate: true).OfType<ViewModel>().First();
                extracted.Name = "Duplicated_CrossDoc_Legend";
                extracted.UniqueId = null;
                extracted.Id = 0;

                string json = PocoJsonSerializer.ToJson(new ObjectModel[] { extracted });
                var hydrated = PocoJsonSerializer.FromJson(json).OfType<ViewModel>().ToList();

                var dupResults = engine.ToRevit(hydrated, templateDoc).ToList();
                Assert.AreEqual(1, dupResults.Count);
                Assert.IsTrue(dupResults[0].Success, dupResults[0].Message);
                Assert.AreEqual("Created", dupResults[0].Action);
                Assert.IsEmpty(dupResults[0].Warnings, $"Legend round-trip should produce zero warnings, got: {string.Join("; ", dupResults[0].Warnings)}");

                var createdLegend = new FilteredElementCollector(templateDoc)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.Legend && v.Name == "Duplicated_CrossDoc_Legend");
                Assert.IsNotNull(createdLegend);
                Assert.AreEqual(seedLegend.Scale, createdLegend!.Scale);
            }
        }

        [Test]
        public void ToRevit_ViewSheet_TwoDoc_PreservesSheetNumberNameAndTitleBlock_CreateAndChangeTypeIdUpdate()
        {
            Document docA = OpenIsolatedTestTemplateCopy();
            Document docB = OpenIsolatedTestTemplateCopy();

            var tbSeedA = new FilteredElementCollector(docA)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsElementType()
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault();
            Assert.IsNotNull(tbSeedA, "TestTemplate must contain at least one TitleBlock FamilySymbol.");

            var tbSeedB = new FilteredElementCollector(docB)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsElementType()
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(s => s.Name == tbSeedA!.Name);
            Assert.IsNotNull(tbSeedB, "docB must contain matching TitleBlock FamilySymbol.");

            string suffix = Guid.NewGuid().ToString("N").Substring(0, 6);
            string tbType2Name = "TB_Type2_329_" + suffix;
            string num1 = "A101_" + suffix;
            string num2 = "A102_" + suffix;

            ViewSheet sheetA1;
            ViewSheet sheetA2;
            FamilySymbol tbType2A;
            using (var tA = new Transaction(docA, "Create ViewSheets and Second TitleBlock in DocA"))
            {
                tA.Start();
                tbType2A = (FamilySymbol)tbSeedA!.Duplicate(tbType2Name);
                sheetA1 = ViewSheet.Create(docA, tbSeedA.Id);
                sheetA1.SheetNumber = num1;
                sheetA1.Name = "Cover Sheet " + suffix;

                sheetA2 = ViewSheet.Create(docA, ElementId.InvalidElementId);
                sheetA2.SheetNumber = num2;
                tA.Commit();
            }

            using (var tB = new Transaction(docB, "Create Second TitleBlock in DocB"))
            {
                tB.Start();
                tbSeedB!.Duplicate(tbType2Name);
                tB.Commit();
            }

            var engine = new StandardSerializationEngine();
            var extracted = engine.ByRevit(new Element[] { sheetA1, sheetA2 }, docA, isTemplate: true).ToList();
            Assert.AreEqual(2, extracted.Count);

            var modelA1 = extracted.OfType<ViewModel>().FirstOrDefault(v => v.SheetSettings?.SheetNumber == num1);
            Assert.IsNotNull(modelA1);
            Assert.AreEqual(tbSeedA.Name, modelA1!.SheetSettings!.TitleBlockTypeId?.Name);

            var rehydrated = StandardSerializationEngine.FromJson(StandardSerializationEngine.ToJson(extracted)).ToList();
            var createResults = engine.ToRevit(rehydrated, docB).ToList();
            Assert.AreEqual(2, createResults.Count);
            Assert.IsTrue(createResults.All(r => r.Success && r.Action == "Created"),
                $"Expected both sheets Created, got: {string.Join("; ", createResults.Select(r => $"{r.Action}:{r.Message}"))}");

            var createdB1 = new FilteredElementCollector(docB).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().FirstOrDefault(s => s.SheetNumber == num1);
            var createdB2 = new FilteredElementCollector(docB).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().FirstOrDefault(s => s.SheetNumber == num2);
            Assert.IsNotNull(createdB1);
            Assert.IsNotNull(createdB2);
            Assert.AreEqual("Cover Sheet " + suffix, createdB1!.Name);

            var placedTbB1 = new FilteredElementCollector(docB, createdB1.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().FirstOrDefault();
            Assert.IsNotNull(placedTbB1, "Created sheet B1 must have placed TitleBlock.");
            Assert.AreEqual(tbSeedA.Name, docB.GetElement(placedTbB1!.GetTypeId())?.Name);

            var placedTbB2 = new FilteredElementCollector(docB, createdB2!.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().FirstOrDefault();
            Assert.IsNull(placedTbB2, "Created sheet B2 with InvalidElementId must have no TitleBlock.");

            // Now update sheetA1's titleblock via ChangeTypeId and rename sheetA1 in docA
            using (var tA2 = new Transaction(docA, "Update Sheet1 TitleBlock and Name in DocA"))
            {
                tA2.Start();
                var placedTbA1 = new FilteredElementCollector(docA, sheetA1.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().First();
                placedTbA1.ChangeTypeId(tbType2A.Id);
                sheetA1.Name = "Renamed Cover " + suffix;
                tA2.Commit();
            }

            var rehydratedUpdate = StandardSerializationEngine.FromJson(
                StandardSerializationEngine.ToJson(engine.ByRevit(new Element[] { sheetA1 }, docA, isTemplate: true))).ToList();
            var updateResults = engine.ToRevit(rehydratedUpdate, docB).ToList();
            Assert.AreEqual(1, updateResults.Count);
            Assert.IsTrue(updateResults[0].Success, $"Update failed: {updateResults[0].Message}");
            Assert.AreEqual("Updated", updateResults[0].Action, "Renamed sheet must match by SheetNumber and Update.");

            var updatedB1 = new FilteredElementCollector(docB).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().First(s => s.SheetNumber == num1);
            Assert.AreEqual("Renamed Cover " + suffix, updatedB1.Name);
            var updatedTbB1 = new FilteredElementCollector(docB, updatedB1.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().FirstOrDefault();
            Assert.IsNotNull(updatedTbB1);
            Assert.AreEqual(tbType2Name, docB.GetElement(updatedTbB1!.GetTypeId())?.Name, "TitleBlock type must be updated via ChangeTypeId.");
        }

        [Test]
        public void ToRevit_ViewSheet_TwoDoc_MissingTitleBlockFallsBackToInvalidElementIdWithWarning()
        {
            Document docA = OpenIsolatedTestTemplateCopy();
            Document docB = OpenIsolatedTestTemplateCopy();

            var tbSeedA = new FilteredElementCollector(docA)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsElementType()
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault();
            Assert.IsNotNull(tbSeedA, "TestTemplate must contain at least one TitleBlock FamilySymbol.");

            string suffix = Guid.NewGuid().ToString("N").Substring(0, 6);
            string missingTbName = "MissingTB_329_" + suffix;
            string sheetNum = "A901_" + suffix;

            ViewSheet sheetA;
            using (var tA = new Transaction(docA, "Create Sheet with Missing TitleBlock in DocA"))
            {
                tA.Start();
                var missingTbA = (FamilySymbol)tbSeedA!.Duplicate(missingTbName);
                sheetA = ViewSheet.Create(docA, missingTbA.Id);
                sheetA.SheetNumber = sheetNum;
                sheetA.Name = "Missing TB Sheet " + suffix;
                tA.Commit();
            }

            var engine = new StandardSerializationEngine();
            var rehydrated = StandardSerializationEngine.FromJson(
                StandardSerializationEngine.ToJson(engine.ByRevit(new Element[] { sheetA }, docA, isTemplate: true))).ToList();

            var results = engine.ToRevit(rehydrated, docB).ToList();
            Assert.AreEqual(1, results.Count);
            Assert.IsTrue(results[0].Success, $"Sheet creation should succeed with fallback: {results[0].Message}");
            Assert.AreEqual("Created", results[0].Action);
            Assert.IsTrue(results[0].Warnings.Any(w => w.Contains(missingTbName)),
                $"Expected structured warning naming '{missingTbName}', got: {string.Join(" | ", results[0].Warnings)}");

            var createdB = new FilteredElementCollector(docB).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().FirstOrDefault(s => s.SheetNumber == sheetNum);
            Assert.IsNotNull(createdB);
            var placedTbB = new FilteredElementCollector(docB, createdB!.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().FirstOrDefault();
            Assert.IsNull(placedTbB, "Sheet created with missing titleblock must fall back to InvalidElementId (no titleblock).");
        }

        [Test]
        public void ToRevit_ViewFamilyType_SingleRunTwoDoc_BindsDefaultViewTemplateAndAttributesWarnings()
        {
            Document docA = OpenIsolatedTestTemplateCopy();
            Document docB = NewTrackedProjectDocument(UnitSystem.Metric);

            string templateName = "Synthetic_DefaultTpl_330_" + Guid.NewGuid().ToString("N").Substring(0, 6);

            ViewFamilyType? vftA = new FilteredElementCollector(docA)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan);
            Assert.IsNotNull(vftA, "Need a FloorPlan ViewFamilyType in docA.");

            ViewFamilyType? vftBSeed = new FilteredElementCollector(docB)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan);
            Assert.IsNotNull(vftBSeed, "Need a FloorPlan ViewFamilyType seed in docB.");

            // Ensure docB has an existing ViewFamilyType with the same name as vftA and no DefaultTemplateId
            ViewFamilyType? vftB = new FilteredElementCollector(docB)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan && string.Equals(v.Name, vftA!.Name, StringComparison.OrdinalIgnoreCase));
            if (vftB == null)
            {
                using (var tB = new Transaction(docB, "Create Matching ViewFamilyType in docB"))
                {
                    tB.Start();
                    vftB = vftBSeed!.Duplicate(vftA!.Name) as ViewFamilyType;
                    vftB!.DefaultTemplateId = ElementId.InvalidElementId;
                    tB.Commit();
                }
            }
            Assert.IsNotNull(vftB, $"Need matching FloorPlan ViewFamilyType '{vftA!.Name}' in docB.");

            // Create a new FloorPlan ViewTemplate in docA and assign it as vftA's DefaultTemplateId
            View? seedPlanA = new FilteredElementCollector(docA)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);
            Assert.IsNotNull(seedPlanA, "Need a FloorPlan view in docA to create a ViewTemplate.");

            View? createdTemplateA = null;
            using (var tA = new Transaction(docA, "Create Default ViewTemplate in docA"))
            {
                tA.Start();
                createdTemplateA = seedPlanA!.CreateViewTemplate();
                createdTemplateA.Name = templateName;
                vftA!.DefaultTemplateId = createdTemplateA.Id;
                tA.Commit();
            }

            var engine = new StandardSerializationEngine();
            var extracted = engine.ByRevit(new Element[] { vftA!, createdTemplateA! }, docA, isTemplate: true).ToList();
            var rehydrated = StandardSerializationEngine.FromJson(StandardSerializationEngine.ToJson(extracted)).ToList();

            // Single-run ToRevit into docB: Tier 5 ViewFamilyType runs before Tier 6 ViewTemplate,
            // so the post-Tier-6 pass must bind vftB.DefaultTemplateId to the newly created template.
            var results = engine.ToRevit(rehydrated, docB).ToList();

            var tplResult = results.FirstOrDefault(r => r.Model is ViewModel vm && vm.IsViewTemplate && vm.Name == templateName);
            Assert.IsNotNull(tplResult, "ViewTemplate result must be present.");
            Assert.IsTrue(tplResult!.Success, $"ViewTemplate ToRevit failed: {tplResult.Message}");
            Assert.AreEqual("Created", tplResult.Action);

            var vftResult = results.FirstOrDefault(r => r.Model is ElementTypeModel em && em.Class == "Autodesk.Revit.DB.ViewFamilyType" && em.Name == vftA!.Name);
            Assert.IsNotNull(vftResult, "ViewFamilyType result must be present.");
            Assert.IsTrue(vftResult!.Success, $"ViewFamilyType ToRevit failed: {vftResult.Message}");
            Assert.AreEqual("Updated", vftResult.Action, "ViewFamilyType must be Updated when DefaultTemplateId is bound.");

            View? createdTemplateB = new FilteredElementCollector(docB)
                .OfClass(typeof(View))
                .Cast<View>()
                .FirstOrDefault(v => v.IsTemplate && v.Name == templateName);
            Assert.IsNotNull(createdTemplateB, "Newly created ViewTemplate must exist in docB.");

            ViewFamilyType? updatedVftB = docB.GetElement(vftB!.Id) as ViewFamilyType;
            Assert.IsNotNull(updatedVftB);
            Assert.AreEqual(createdTemplateB!.Id, updatedVftB!.DefaultTemplateId,
                "Single-run ToRevit must bind ViewFamilyType.DefaultTemplateId to the newly created ViewTemplate.");

            // Verify post-pass warning attribution when target template is missing
            var missingTplVftModel = new ElementTypeModel
            {
                Name = vftA!.Name,
                Class = "Autodesk.Revit.DB.ViewFamilyType",
                ViewFamily = vftA.ViewFamily.ToString(),
                IsTemplate = true,
                Parameters = new List<ParameterModel>
                {
                    new ParameterModel
                    {
                        Id = (long)BuiltInParameter.DEFAULT_VIEW_TEMPLATE,
                        Name = "Default View Template",
                        StorageType = "ElementId",
                        IsReadOnly = false,
                        IsTemplate = true,
                        ValueElemId = new ElementIdModel
                        {
                            Name = "Missing_Default_Template_330_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                            Class = "Autodesk.Revit.DB.View",
                            IsTemplate = true
                        }
                    }
                }
            };

            var warningResults = engine.ToRevit(new ObjectModel[] { missingTplVftModel }, docB).ToList();
            Assert.AreEqual(1, warningResults.Count);
            Assert.IsTrue(warningResults[0].Warnings.Any(w => w.Contains("Missing_Default_Template_330_")),
                $"Post-pass warning for missing default template must be attributed to ViewFamilyType result. Actual warnings: {string.Join("; ", warningResults[0].Warnings)}");
        }

        [Test]
        public void ToRevit_IsElementSameAsModel_IsolatesLiveExtractionWarnings()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            var engine = new StandardSerializationEngine();

            // Use a registered ElementType (WallType) so ResolveTargetElement + IsElementSameAsModel run.
            WallType? wallType = new FilteredElementCollector(doc)
                .OfClass(typeof(WallType))
                .Cast<WallType>()
                .FirstOrDefault();
            Assert.IsNotNull(wallType, "Need a WallType in TestTemplate.");

            var extracted = engine.ByRevit(new Element[] { wallType! }, doc, isTemplate: true).ToList();
            Assert.AreEqual(1, extracted.Count);
            SerializationResultModel.ClearWarnings();

            var healthyMat = new MaterialModel
            {
                Name = "IsolatedWarningMat_330_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                Class = "Autodesk.Revit.DB.Material"
            };

            var results = engine.ToRevit(new ObjectModel[] { extracted[0], healthyMat }, doc).ToList();
            Assert.AreEqual(2, results.Count);

            var wtRes = results.First(r => r.Model == extracted[0]);
            Assert.AreEqual("Unchanged", wtRes.Action,
                "Precondition: IsElementSameAsModel must run and match the existing WallType.");
            Assert.IsEmpty(wtRes.Warnings,
                $"IsElementSameAsModel must not leak warnings into Unchanged result. Actual: {string.Join("; ", wtRes.Warnings)}");

            var matRes = results.First(r => r.Model == healthyMat);
            Assert.IsEmpty(matRes.Warnings,
                $"Subsequent result must not receive leaked warnings. Actual: {string.Join("; ", matRes.Warnings)}");
            Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings,
                "CurrentThreadWarnings must be empty after ToRevit.");
        }
    }
}
