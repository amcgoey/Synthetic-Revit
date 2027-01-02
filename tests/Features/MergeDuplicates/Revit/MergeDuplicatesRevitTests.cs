using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.MergeDuplicates.Adapters;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Features.MergeDuplicates.Services;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.MergeDuplicates
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class MergeDuplicatesRevitTests : RevitIsolatedDocumentFixture
    {
        private RevitMergeDuplicatesAdapter CreateAdapter(
            Document doc,
            UIDocument? uidoc,
            out string step6LogPath,
            out string deletionErrorLogPath)
        {
            step6LogPath = GetTempFilePath($"step6_{Guid.NewGuid():N}.json");
            deletionErrorLogPath = GetTempFilePath($"deletion_error_{Guid.NewGuid():N}.txt");
            return new RevitMergeDuplicatesAdapter(
                doc,
                uidoc,
                step6LogPathOverride: step6LogPath,
                deletionErrorLogPathOverride: deletionErrorLogPath);
        }

        private Family DuplicateFamily(Document doc, Family sourceFamily, string suffix, out string tempPath)
        {
            Document famDoc = doc.EditFamily(sourceFamily);
            if (famDoc == null)
            {
                throw new InvalidOperationException("EditFamily returned null.");
            }

            TrackDocument(famDoc);
            try
            {
                string newName = sourceFamily.Name + suffix;
                tempPath = GetTempFilePath(newName + ".rfa");
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }

                famDoc.SaveAs(tempPath);
            }
            finally
            {
                famDoc.Close(false);
            }

            string savedPath = tempPath;
            Family duplicatedFamily = null!;
            doc.ExecuteTransaction(
                "Load Duplicate Family",
                FailurePipelines.ObserveOnly(),
                () =>
                {
                    bool loaded = doc.LoadFamily(savedPath, FamilyLoadOptions.OverwriteParameters, out duplicatedFamily);
                    if (!loaded || duplicatedFamily == null)
                    {
                        throw new InvalidOperationException("Failed to load duplicated family.");
                    }
                });

            return duplicatedFamily;
        }

        private static FamilyInstance PlaceInstance(Document doc, FamilySymbol symbol)
        {
            symbol.EnsureActivated();

            Category cat = symbol.Category;
            if (cat.IsBuiltInCategory(BuiltInCategory.OST_TitleBlocks))
            {
                ViewSheet sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
                return doc.Create.NewFamilyInstance(XYZ.Zero, symbol, sheet);
            }

            if (symbol.Family.FamilyCategory.CategoryType == CategoryType.Annotation ||
                symbol.Family.FamilyCategory.IsBuiltInCategory(BuiltInCategory.OST_DetailComponents))
            {
                ViewFamilyType? draftingViewType = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .FirstOrDefault(vt => vt.ViewFamily == ViewFamily.Drafting);

                ViewDrafting draftingView = draftingViewType != null
                    ? ViewDrafting.Create(doc, draftingViewType.Id)
                    : ViewDrafting.Create(doc, ElementId.InvalidElementId);

                return doc.Create.NewFamilyInstance(XYZ.Zero, symbol, draftingView);
            }

            Level level = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .FirstOrDefault() ?? Level.Create(doc, 0.0);

            return doc.Create.NewFamilyInstance(
                XYZ.Zero,
                symbol,
                level,
                Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
        }

        private static ModelCurve CreateModelLineOnDefaultLevel(Document doc)
        {
            Level level = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .FirstOrDefault() ?? Level.Create(doc, 0.0);

            Plane plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, level.Elevation));
            SketchPlane sketchPlane = SketchPlane.Create(doc, plane);
            Line line = Line.CreateBound(XYZ.Zero, new XYZ(5, 0, 0));
            return doc.Create.NewModelCurve(line, sketchPlane);
        }

        private static void CreateTestModelGroupPair(
            Document doc,
            string groupName,
            out GroupType sourceGroupType,
            out GroupType duplicateGroupType,
            out Group groupInstance1,
            out Group groupInstance2)
        {
            ModelCurve modelLine = CreateModelLineOnDefaultLevel(doc);

            Group sourceGroupInstance = doc.Create.NewGroup(new List<ElementId> { modelLine.Id });
            sourceGroupType = sourceGroupInstance.GroupType;
            sourceGroupType.Name = groupName;

            duplicateGroupType = (GroupType)sourceGroupType.Duplicate(groupName + "1");

            groupInstance1 = doc.Create.PlaceGroup(new XYZ(0, 0, 0), sourceGroupType);
            groupInstance2 = doc.Create.PlaceGroup(new XYZ(5, 0, 0), duplicateGroupType);
        }

        private static void InjectParameterToFamily(FamilyManager famManager, string paramName)
        {
#if REVIT2023
            famManager.AddParameter(
                paramName,
                ParameterUtils.GetParameterGroupTypeId(BuiltInParameterGroup.PG_DATA),
                SpecTypeId.String.Text,
                false);
#else
            famManager.AddParameter(paramName, GroupTypeId.Data, SpecTypeId.String.Text, false);
#endif
        }

        private static void AssertNoLiveReferences(ElementModel model)
        {
            Assert.IsNull(model.Element, $"ElementModel '{model.Name}' must have Element == null.");
            Assert.IsNull(model.Document, $"ElementModel '{model.Name}' must have Document == null.");
            if (model.NestedTypes != null)
            {
                foreach (ElementModel nested in model.NestedTypes)
                {
                    AssertNoLiveReferences(nested);
                }
            }
        }

        #region Duplicate Candidate Harvesting & Classification Tests

        [Test]
        public void IsSystemElement_ClassifiesEditableFamilyAndSymbolAsNonSystem()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            Family? editableFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(editableFamily, "Expected an editable loadable family in TestTemplate.");

            Assert.IsFalse(RevitMergeDataCollector.IsSystemElement(editableFamily));

            ElementId? symbolId = editableFamily!.GetFamilySymbolIds().FirstOrDefault();
            Assert.IsNotNull(symbolId);
            FamilySymbol? symbol = doc.GetElement(symbolId!) as FamilySymbol;
            Assert.IsNotNull(symbol);
            Assert.IsFalse(RevitMergeDataCollector.IsSystemElement(symbol));
        }

        [Test]
        public void IsSystemElement_ReturnsTrueForBuiltInSystemTypes()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            Type[] systemTypes =
            {
                typeof(WallType),
                typeof(ViewFamilyType),
                typeof(ElevationMarker),
                typeof(TextNoteType),
                typeof(DimensionType)
            };

            foreach (Type elementType in systemTypes)
            {
                Element? elem = new FilteredElementCollector(doc)
                    .OfClass(elementType)
                    .FirstElement();
                Assert.IsNotNull(elem, $"Expected at least one {elementType.Name} in TestTemplate.");
                Assert.IsTrue(
                    RevitMergeDataCollector.IsSystemElement(elem),
                    $"{elementType.Name} should be classified as system element.");
            }
        }

        [Test]
        public void IsSystemElement_ReturnsTrueForGroupTypeAssemblyTypeAndNull()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            GroupType? groupType = null;
            AssemblyInstance? assembly = null;
            AssemblyType? assemblyType = null;

            doc.ExecuteTransaction(
                "Create GroupType and AssemblyType",
                FailurePipelines.ObserveOnly(),
                () =>
                {
                    ModelCurve line = CreateModelLineOnDefaultLevel(doc);
                    Group group = doc.Create.NewGroup(new List<ElementId> { line.Id });
                    groupType = group.GroupType;

                    WallType wallType = new FilteredElementCollector(doc)
                        .OfClass(typeof(WallType))
                        .Cast<WallType>()
                        .First(wt => wt.Kind == WallKind.Basic);
                    Level level = new FilteredElementCollector(doc)
                        .OfClass(typeof(Level))
                        .Cast<Level>()
                        .First();
                    Wall wall = Wall.Create(
                        doc,
                        Line.CreateBound(new XYZ(1100, 1100, 0), new XYZ(1110, 1100, 0)),
                        wallType.Id,
                        level.Id,
                        10,
                        0,
                        false,
                        false);
                    doc.Regenerate();
                    assembly = AssemblyInstance.Create(
                        doc,
                        new List<ElementId> { wall.Id },
                        BuiltInCategory.OST_Walls.ToElementId());
                });

            assemblyType = doc.GetElement(assembly!.GetTypeId()) as AssemblyType;

            Assert.IsNotNull(groupType);
            Assert.IsNotNull(assemblyType);
            Assert.IsTrue(RevitMergeDataCollector.IsSystemElement(groupType));
            Assert.IsTrue(RevitMergeDataCollector.IsSystemElement(assemblyType));
            Assert.IsTrue(RevitMergeDataCollector.IsSystemElement(null));
        }

        [Test]
        public void FindExistingElementType_FindsMatchingTypeAndHandlesNullOrEmpty()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            WallType? wallType = new FilteredElementCollector(doc)
                .OfClass(typeof(WallType))
                .Cast<WallType>()
                .FirstOrDefault();
            Assert.IsNotNull(wallType);

            ElementType? sameMatch = RevitMergeDataCollector.FindExistingElementType(doc, wallType!, wallType!.Name);
            Assert.IsNotNull(sameMatch);
            Assert.AreEqual(wallType.Id, sameMatch!.Id);

            WallType? secondWallType = new FilteredElementCollector(doc)
                .OfClass(typeof(WallType))
                .Cast<WallType>()
                .FirstOrDefault(wt => wt.Id != wallType.Id);
            if (secondWallType != null)
            {
                ElementType? crossMatch = RevitMergeDataCollector.FindExistingElementType(doc, wallType, secondWallType.Name);
                Assert.IsNotNull(crossMatch);
                Assert.AreEqual(secondWallType.Id, crossMatch!.Id);
            }

            Assert.IsNull(RevitMergeDataCollector.FindExistingElementType(null!, wallType, wallType.Name));
            Assert.IsNull(RevitMergeDataCollector.FindExistingElementType(doc, null!, wallType.Name));
            Assert.IsNull(RevitMergeDataCollector.FindExistingElementType(doc, wallType, string.Empty));
        }

        [Test]
        public void HarvestAllCandidates_ReturnsPurePocosWithLiveReferencesStripped()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out _, out _);

            IReadOnlyList<ElementModel> candidates = adapter.HarvestAllCandidates(CancellationToken.None);

            Assert.IsNotEmpty(candidates);
            foreach (ElementModel model in candidates)
            {
                AssertNoLiveReferences(model);
                Assert.IsFalse(string.IsNullOrWhiteSpace(model.UniqueId));
            }
        }

        [Test]
        public void HarvestSelectedCandidates_DistinguishesEmptySelectionFromNonEmptySelection()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            RevitMergeDuplicatesAdapter adapterNoUi = CreateAdapter(doc, null, out _, out _);

            SelectedCandidatesHarvestResult emptyResult = adapterNoUi.HarvestSelectedCandidates(CancellationToken.None);
            Assert.AreEqual(0, emptyResult.SelectedElementCount);
            Assert.IsEmpty(emptyResult.CandidateElements);

            Family? sourceFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(sourceFamily);

            List<ElementModel> selectedModels = RevitMergeDataCollector.HarvestSelectedCandidateModels(
                doc,
                new List<ElementId> { sourceFamily!.Id },
                CancellationToken.None);
            Assert.IsNotEmpty(selectedModels);
        }

        [Test]
        public void GetStragglerOptions_And_HarvestCandidatesByIds_KeyedByUniqueId()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            Family? sourceFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(sourceFamily);

            Family duplicatedFamily = DuplicateFamily(doc, sourceFamily!, "_Straggler", out _);
            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out _, out _);
            string categoryName = RevitMergeDataCollector.GetElementCategoryName(doc, sourceFamily!);

            IReadOnlyList<StragglerOption> options = adapter.GetStragglerOptions(
                categoryName,
                new[] { sourceFamily!.UniqueId },
                CancellationToken.None);

            Assert.IsTrue(options.Any(o => o.Key == duplicatedFamily.UniqueId));
            Assert.IsFalse(options.Any(o => o.Key == sourceFamily.UniqueId));

            IReadOnlyList<ElementModel> harvested = adapter.HarvestCandidatesByIds(
                new[] { duplicatedFamily.UniqueId },
                CancellationToken.None);

            Assert.AreEqual(1, harvested.Count);
            Assert.AreEqual(duplicatedFamily.UniqueId, harvested[0].UniqueId);
            AssertNoLiveReferences(harvested[0]);
        }

        #endregion

        #region ExecuteMergePlan & Execution Bug Fix Tests

        [Test]
        public void ExecuteMergePlan_WallTypeSystemMigration_RedirectsInstancesAndDeletesDuplicate()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            WallType baseWallType = new FilteredElementCollector(doc)
                .OfClass(typeof(WallType))
                .Cast<WallType>()
                .First(wt => wt.Kind == WallKind.Basic);

            WallType duplicateWallType = null!;
            Wall placedWall = null!;

            doc.ExecuteTransaction(
                "Create Duplicate WallType and Wall",
                FailurePipelines.DeleteAllWarningsRecorded(),
                () =>
                {
                    duplicateWallType = (WallType)baseWallType.Duplicate(baseWallType.Name + "_Dup");
                    Level level = new FilteredElementCollector(doc)
                        .OfClass(typeof(Level))
                        .Cast<Level>()
                        .First();
                    Line wallLine = Line.CreateBound(new XYZ(1000, 1000, 0), new XYZ(1010, 1000, 0));
                    placedWall = Wall.Create(doc, wallLine, duplicateWallType.Id, level.Id, 10, 0, false, false);
                });

            ElementId duplicateWallTypeId = duplicateWallType.Id;

            var cluster = new DuplicateClusterModel
            {
                ClusterName = $"Walls: {baseWallType.Name} Duplicates"
            };

            var identityService = new RevitIdentityService();
            var primaryItem = new DuplicateItemModel
            {
                ItemName = baseWallType.Name,
                RevitElementId = identityService.ToModel(baseWallType.Id, doc),
                IsIncludedForMerge = true
            };
            var duplicateItem = new DuplicateItemModel
            {
                ItemName = duplicateWallType.Name,
                RevitElementId = identityService.ToModel(duplicateWallType.Id, doc),
                IsIncludedForMerge = true
            };
            cluster.Items.Add(primaryItem);
            cluster.Items.Add(duplicateItem);
            cluster.UpdatePrimaryItem(primaryItem);

            cluster.TypeMappings.Add(new TypeMappingModel
            {
                SourceType = new DuplicateTypeModel
                {
                    RevitTypeId = identityService.ToModel(duplicateWallType.Id, doc),
                    Name = duplicateWallType.Name
                },
                TargetType = new DuplicateTypeModel
                {
                    RevitTypeId = identityService.ToModel(baseWallType.Id, doc),
                    Name = baseWallType.Name
                },
                RecommendedAction = RecommendedAction.Migrate,
                MigrateRenameText = baseWallType.Name + "_MigratedCustom"
            });

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out string step6Path, out _);
            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { cluster }),
                CancellationToken.None);

            Assert.IsTrue(outcome.Succeeded, $"Expected merge to succeed. Error: {outcome.ErrorMessage}");
            Assert.IsFalse(outcome.WasCancelled);
            Assert.Contains(MergePlanRequest.GetClusterKey(cluster), outcome.SucceededClusterKeys.ToList());
            Assert.IsNull(doc.GetElement(duplicateWallTypeId), "Duplicate WallType should be deleted.");
            Assert.AreNotEqual(duplicateWallTypeId, placedWall.GetTypeId(), "Wall instance should be redirected.");
            Assert.IsTrue(File.Exists(step6Path));
        }

        [Test]
        public void ExecuteMergePlan_FamilyMerge_RedirectsInstancesDeletesDuplicateAndWritesStep6Json()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            Family? sourceFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(sourceFamily);

            Family duplicatedFamily = DuplicateFamily(doc, sourceFamily!, "1", out _);
            ElementId duplicateFamilyId = duplicatedFamily.Id;

            FamilySymbol sourceSymbol = (FamilySymbol)doc.GetElement(sourceFamily!.GetFamilySymbolIds().First());
            FamilySymbol duplicateSymbol = (FamilySymbol)doc.GetElement(duplicatedFamily.GetFamilySymbolIds().First());

            FamilyInstance instance = null!;
            doc.ExecuteTransaction(
                "Place Duplicate Family Instance",
                FailurePipelines.ObserveOnly(),
                () => instance = PlaceInstance(doc, duplicateSymbol));

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out string step6Path, out _);
            IReadOnlyList<ElementModel> candidates = adapter.HarvestAllCandidates(CancellationToken.None);
            var clusters = MergeAnalysisEngine.BuildClustersFromModels(candidates, CancellationToken.None);
            DuplicateClusterModel? targetCluster = clusters.FirstOrDefault(c => c.ClusterName.Contains(sourceFamily.Name));
            Assert.IsNotNull(targetCluster);

            MergeAnalysisEngine.RunDeepScan(targetCluster!, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(targetCluster!);

            DuplicateItemModel primaryItem = targetCluster!.Items.First(i => i.RevitElementId!.ToElementId() == sourceFamily.Id);
            targetCluster.UpdatePrimaryItem(primaryItem);
            DuplicateItemModel duplicateItem = targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == duplicatedFamily.Id);
            duplicateItem.IsIncludedForMerge = true;

            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { targetCluster }),
                CancellationToken.None);

            Assert.IsTrue(outcome.Succeeded, $"Merge failed: {outcome.ErrorMessage}");
            Assert.Contains(MergePlanRequest.GetClusterKey(targetCluster), outcome.SucceededClusterKeys.ToList());
            Assert.IsNull(doc.GetElement(duplicateFamilyId), "Duplicate family should be deleted.");
            Assert.AreEqual(sourceSymbol.Id, instance.GetTypeId(), "Family instance should be redirected.");

            Assert.IsTrue(File.Exists(step6Path));
            JArray reportArray = JArray.Parse(File.ReadAllText(step6Path));
            Assert.AreEqual(1, reportArray.Count);
            Assert.IsTrue(reportArray[0]["ExecutionSuccessStatus"]!.Value<bool>());
            Assert.IsNotNull(reportArray[0]["Duration"]);
            Assert.IsNotNull(reportArray[0]["RedirectionResult"]);
            JObject redirJson = (JObject)reportArray[0]["RedirectionResult"]!;
            Assert.IsNull(redirJson["Items"], "Items must remain excluded from Step 6 JSON via [JsonIgnore].");
            Assert.AreEqual("InstanceAndTypeRemapping", redirJson["PhaseMetrics"]![0]!["Phase"]!.Value<string>());
            Assert.AreEqual(1, outcome.ClusterReports.Count);
            Assert.IsTrue(outcome.ClusterReports[0].Duration > TimeSpan.Zero);
            Assert.IsNotNull(outcome.ClusterReports[0].RedirectionResult);
            Assert.AreEqual(6, outcome.ClusterReports[0].RedirectionResult!.PhaseMetrics.Count);
        }

        [Test]
        public void ExecuteMergePlan_InjectsMissingFamilyParameterViaEditFamilyAndClosesFamilyDoc()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            Family? sourceFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(sourceFamily);

            Family duplicatedFamily = DuplicateFamily(doc, sourceFamily!, "2", out string tempPath);

            Document famDoc = doc.EditFamily(duplicatedFamily);
            Assert.IsNotNull(famDoc);
            TrackDocument(famDoc);
            try
            {
                famDoc.ExecuteTransaction(
                    "Add Parameter to Duplicate Family",
                    FailurePipelines.ObserveOnly(),
                    () => InjectParameterToFamily(famDoc.FamilyManager, "Schema_Mismatch_Test_Param"));

                famDoc.SaveAs(tempPath, new SaveAsOptions { OverwriteExistingFile = true });
            }
            finally
            {
                famDoc.Close(false);
            }

            doc.ExecuteTransaction(
                "Reload Modified Family",
                FailurePipelines.ObserveOnly(),
                () => doc.LoadFamily(tempPath, FamilyLoadOptions.OverwriteParameters, out duplicatedFamily));

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out _, out _);
            IReadOnlyList<ElementModel> candidates = adapter.HarvestAllCandidates(CancellationToken.None);
            var clusters = MergeAnalysisEngine.BuildClustersFromModels(candidates, CancellationToken.None);
            DuplicateClusterModel? targetCluster = clusters.FirstOrDefault(c => c.ClusterName.Contains(sourceFamily!.Name));
            Assert.IsNotNull(targetCluster);

            MergeAnalysisEngine.RunDeepScan(targetCluster!, CancellationToken.None);
            Assert.IsTrue(targetCluster!.HasSchemaMismatch);
            MergeAnalysisEngine.GenerateRecommendations(targetCluster);

            DuplicateItemModel primaryItem = targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == sourceFamily!.Id);
            targetCluster.UpdatePrimaryItem(primaryItem);
            DuplicateItemModel duplicateItem = targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == duplicatedFamily.Id);
            duplicateItem.IsIncludedForMerge = true;

            foreach (TypeMappingModel mapping in targetCluster.TypeMappings)
            {
                foreach (ParameterDiffRowModel row in mapping.ParameterResolutions)
                {
                    if (row.ParameterName.Equals("Schema_Mismatch_Test_Param", StringComparison.OrdinalIgnoreCase))
                    {
                        row.InjectParameter = true;
                    }
                }
            }

            string sourceFamilyName = sourceFamily!.Name;
            int docCountBefore = UiApp.Application.Documents.Size;
            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { targetCluster }),
                CancellationToken.None);

            Assert.AreEqual(docCountBefore, UiApp.Application.Documents.Size, "EditFamily document must be closed.");
            string? clusterError = outcome.ClusterReports.FirstOrDefault()?.ErrorMessage;
            Assert.IsTrue(outcome.Succeeded, $"Merge with parameter injection failed: {outcome.ErrorMessage} | Cluster: {clusterError}");

            Family reloadedPrimary = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .First(f => f.Name.Equals(sourceFamilyName, StringComparison.OrdinalIgnoreCase));
            FamilySymbol primarySymbol = (FamilySymbol)doc.GetElement(reloadedPrimary.GetFamilySymbolIds().First());
            Assert.IsNotNull(primarySymbol.LookupParameter("Schema_Mismatch_Test_Param"));
        }

        [Test]
        public void ExecuteMergePlan_ResolvesParameterConflicts_ForFamilies()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            Family? sourceFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(sourceFamily);

            Family duplicatedFamily = DuplicateFamily(doc, sourceFamily!, "3", out _);
            ElementId duplicateFamilyId = duplicatedFamily.Id;
            FamilySymbol sourceSymbol = (FamilySymbol)doc.GetElement(sourceFamily!.GetFamilySymbolIds().First());
            FamilySymbol duplicateSymbol = (FamilySymbol)doc.GetElement(duplicatedFamily.GetFamilySymbolIds().First());

            doc.ExecuteTransaction(
                "Place Instance and Set Conflicting Descriptions",
                FailurePipelines.ObserveOnly(),
                () =>
                {
                    PlaceInstance(doc, duplicateSymbol);
                    sourceSymbol.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION).Set("Primary Value");
                    duplicateSymbol.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION).Set("Duplicate Value");
                });

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out _, out _);
            var clusters = MergeAnalysisEngine.BuildClustersFromModels(
                adapter.HarvestAllCandidates(CancellationToken.None),
                CancellationToken.None);
            DuplicateClusterModel targetCluster = clusters.First(c => c.ClusterName.Contains(sourceFamily.Name));

            MergeAnalysisEngine.RunDeepScan(targetCluster, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(targetCluster);

            DuplicateItemModel primaryItem = targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == sourceFamily.Id);
            targetCluster.UpdatePrimaryItem(primaryItem);
            targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == duplicatedFamily.Id).IsIncludedForMerge = true;

            ParameterDiffRowModel descRow = targetCluster.TypeMappings.First().ParameterResolutions
                .First(r => r.ParameterName.Equals("Description", StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(descRow.HasConflict);
            descRow.WinningValueElementId = new RevitIdentityService().ToModel(duplicateSymbol.Id, doc);

            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { targetCluster }),
                CancellationToken.None);

            Assert.IsTrue(outcome.Succeeded, $"Merge failed: {outcome.ErrorMessage}");
            Assert.IsNull(doc.GetElement(duplicateFamilyId));
            Assert.AreEqual("Duplicate Value", sourceSymbol.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION).AsString());
        }

        [Test]
        public void ExecuteMergePlan_GroupMerge_RedirectsInstancesAndResolvesConflicts()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            GroupType sourceGroupType = null!;
            GroupType duplicateGroupType = null!;
            Group groupInstance2 = null!;

            doc.ExecuteTransaction(
                "Create Test Groups",
                FailurePipelines.ObserveOnly(),
                () => CreateTestModelGroupPair(
                    doc,
                    "TestGroup",
                    out sourceGroupType,
                    out duplicateGroupType,
                    out _,
                    out groupInstance2));

            ElementId duplicateGroupTypeId = duplicateGroupType.Id;

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out _, out _);
            var clusters = MergeAnalysisEngine.BuildClustersFromModels(
                adapter.HarvestAllCandidates(CancellationToken.None),
                CancellationToken.None);
            DuplicateClusterModel targetCluster = clusters.First(c => c.ClusterName.Contains("TestGroup"));

            MergeAnalysisEngine.RunDeepScan(targetCluster, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(targetCluster);

            DuplicateItemModel primaryItem = targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == sourceGroupType.Id);
            targetCluster.UpdatePrimaryItem(primaryItem);
            targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == duplicateGroupType.Id).IsIncludedForMerge = true;

            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { targetCluster }),
                CancellationToken.None);

            Assert.IsTrue(outcome.Succeeded, $"Group merge failed: {outcome.ErrorMessage}");
            Assert.IsNull(doc.GetElement(duplicateGroupTypeId));
            Assert.AreEqual(sourceGroupType.Id, groupInstance2.GroupType.Id);
        }

        [Test]
        public void ExecuteMergePlan_PerClusterFailureIsolation_CommitsValidClusterAndIsolatesFailure()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            GroupType sourceGroupType = null!;
            GroupType duplicateGroupType = null!;
            doc.ExecuteTransaction(
                "Create Valid Group Pair",
                FailurePipelines.ObserveOnly(),
                () => CreateTestModelGroupPair(doc, "IsolationGroup", out sourceGroupType, out duplicateGroupType, out _, out _));
            ElementId duplicateGroupTypeId = duplicateGroupType.Id;

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out _, out _);
            var clusters = MergeAnalysisEngine.BuildClustersFromModels(
                adapter.HarvestAllCandidates(CancellationToken.None),
                CancellationToken.None);
            DuplicateClusterModel validCluster = clusters.First(c => c.ClusterName.Contains("IsolationGroup"));
            MergeAnalysisEngine.RunDeepScan(validCluster, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(validCluster);
            validCluster.UpdatePrimaryItem(validCluster.Items.First(i => i.RevitElementId!.ToElementId() == sourceGroupType.Id));
            validCluster.Items.First(i => i.RevitElementId!.ToElementId() == duplicateGroupType.Id).IsIncludedForMerge = true;

            var failingCluster = new DuplicateClusterModel
            {
                ClusterName = "Missing Primary Cluster"
            };
            var missingPrimary = new DuplicateItemModel
            {
                ItemName = "MissingPrimary",
                RevitElementId = new ElementIdModel { Id = 99999999, UniqueId = "missing-uid" }
            };
            failingCluster.Items.Add(missingPrimary);
            failingCluster.UpdatePrimaryItem(missingPrimary);

            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { failingCluster, validCluster }),
                CancellationToken.None);

            Assert.IsFalse(outcome.Succeeded);
            Assert.IsFalse(outcome.WasCancelled);
            Assert.AreEqual(1, outcome.SucceededClusterKeys.Count);
            Assert.AreEqual(MergePlanRequest.GetClusterKey(validCluster), outcome.SucceededClusterKeys[0]);
            Assert.AreEqual(2, outcome.ClusterReports.Count);
            Assert.IsFalse(outcome.ClusterReports[0].ExecutionSuccessStatus);
            Assert.IsFalse(string.IsNullOrWhiteSpace(outcome.ClusterReports[0].ErrorMessage));
            Assert.IsTrue(outcome.ClusterReports[1].ExecutionSuccessStatus);
            Assert.IsNull(doc.GetElement(duplicateGroupTypeId), "Valid cluster should commit despite sibling failure.");
        }

        [Test]
        public void ExecuteMergePlan_Cancellation_RollsBackEntireTransactionGroup()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            GroupType sourceGroupType = null!;
            GroupType duplicateGroupType = null!;
            doc.ExecuteTransaction(
                "Create Group Pair for Cancellation",
                FailurePipelines.ObserveOnly(),
                () => CreateTestModelGroupPair(doc, "CancelGroup", out sourceGroupType, out duplicateGroupType, out _, out _));

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out _, out _);
            var clusters = MergeAnalysisEngine.BuildClustersFromModels(
                adapter.HarvestAllCandidates(CancellationToken.None),
                CancellationToken.None);
            DuplicateClusterModel targetCluster = clusters.First(c => c.ClusterName.Contains("CancelGroup"));
            MergeAnalysisEngine.RunDeepScan(targetCluster, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(targetCluster);
            targetCluster.UpdatePrimaryItem(targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == sourceGroupType.Id));
            targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == duplicateGroupType.Id).IsIncludedForMerge = true;

            using var cts = new CancellationTokenSource();
            var progress = new SynchronousTestProgress(_ => cts.Cancel());

            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { targetCluster }),
                cts.Token,
                progress);

            Assert.IsFalse(outcome.Succeeded);
            Assert.IsTrue(outcome.WasCancelled);
            Assert.IsEmpty(outcome.SucceededClusterKeys);
            Assert.IsNotNull(doc.GetElement(duplicateGroupType.Id), "Cancelled batch must roll back cleanly.");
        }

        [Test]
        public void ExecuteMergePlan_MidBatchRollback_MarksPriorReportsFailedBeforeWritingStep6Json()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            GroupType sourceGroup1 = null!;
            GroupType dupGroup1 = null!;
            GroupType sourceGroup2 = null!;
            GroupType dupGroup2 = null!;
            doc.ExecuteTransaction(
                "Create Two Group Pairs for Mid-Batch Rollback",
                FailurePipelines.ObserveOnly(),
                () =>
                {
                    CreateTestModelGroupPair(doc, "RollbackGroupA", out sourceGroup1, out dupGroup1, out _, out _);
                    CreateTestModelGroupPair(doc, "RollbackGroupB", out sourceGroup2, out dupGroup2, out _, out _);
                });

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out string step6Path, out _);
            var clusters = MergeAnalysisEngine.BuildClustersFromModels(
                adapter.HarvestAllCandidates(CancellationToken.None),
                CancellationToken.None);

            DuplicateClusterModel cluster1 = clusters.First(c => c.ClusterName.Contains("RollbackGroupA"));
            DuplicateClusterModel cluster2 = clusters.First(c => c.ClusterName.Contains("RollbackGroupB"));

            MergeAnalysisEngine.RunDeepScan(cluster1, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(cluster1);
            cluster1.UpdatePrimaryItem(cluster1.Items.First(i => i.RevitElementId!.ToElementId() == sourceGroup1.Id));
            cluster1.Items.First(i => i.RevitElementId!.ToElementId() == dupGroup1.Id).IsIncludedForMerge = true;

            MergeAnalysisEngine.RunDeepScan(cluster2, CancellationToken.None);
            MergeAnalysisEngine.GenerateRecommendations(cluster2);
            cluster2.UpdatePrimaryItem(cluster2.Items.First(i => i.RevitElementId!.ToElementId() == sourceGroup2.Id));
            cluster2.Items.First(i => i.RevitElementId!.ToElementId() == dupGroup2.Id).IsIncludedForMerge = true;

            using var cts = new CancellationTokenSource();
            var progress = new SynchronousTestProgress(state =>
            {
                if (state.ProgressIndex == 1)
                {
                    cts.Cancel();
                }
            });

            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { cluster1, cluster2 }),
                cts.Token,
                progress);

            Assert.IsFalse(outcome.Succeeded);
            Assert.IsTrue(outcome.WasCancelled);
            Assert.IsEmpty(outcome.SucceededClusterKeys);
            Assert.AreEqual(1, outcome.ClusterReports.Count, "First cluster executed before cancellation.");
            Assert.IsFalse(outcome.ClusterReports[0].ExecutionSuccessStatus, "Prior report must be marked failed on mid-batch rollback.");
            StringAssert.Contains("Rolled back", outcome.ClusterReports[0].ErrorMessage);
            Assert.IsNotNull(doc.GetElement(dupGroup1.Id), "First cluster changes must be rolled back.");
            Assert.IsNotNull(doc.GetElement(dupGroup2.Id), "Second cluster must never commit.");

            Assert.IsTrue(File.Exists(step6Path));
            JArray reportArray = JArray.Parse(File.ReadAllText(step6Path));
            Assert.AreEqual(1, reportArray.Count);
            Assert.IsFalse(reportArray[0]["ExecutionSuccessStatus"]!.Value<bool>(), "Step 6 JSON must reflect rolled-back failure status.");
            StringAssert.Contains("Rolled back", reportArray[0]["ErrorMessage"]!.Value<string>());
        }

        [Test]
        public void ExecuteMergePlan_InvalidDuplicateElement_RecordsExplicitDiagnosticError()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            Family? sourceFamily = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(sourceFamily);

            var cluster = new DuplicateClusterModel
            {
                ClusterName = "Invalid Duplicate Diagnostics Cluster"
            };
            var primary = new DuplicateItemModel
            {
                ItemName = sourceFamily!.Name,
                RevitElementId = new RevitIdentityService().ToModel(sourceFamily.Id, doc),
                IsIncludedForMerge = true
            };
            var missingDup = new DuplicateItemModel
            {
                ItemName = "NonExistentDuplicate",
                RevitElementId = new ElementIdModel { Id = 88888888, UniqueId = "non-existent-dup" },
                IsIncludedForMerge = true
            };
            cluster.Items.Add(primary);
            cluster.Items.Add(missingDup);
            cluster.UpdatePrimaryItem(primary);

            RevitMergeDuplicatesAdapter adapter = CreateAdapter(doc, null, out _, out _);
            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { cluster }),
                CancellationToken.None);

            Assert.IsFalse(outcome.Succeeded);
            Assert.IsEmpty(outcome.SucceededClusterKeys);
            Assert.AreEqual(1, outcome.ClusterReports.Count);
            Assert.IsFalse(outcome.ClusterReports[0].ExecutionSuccessStatus);
            StringAssert.Contains("missing or invalid", outcome.ClusterReports[0].ErrorMessage);
        }

        private (Document LocalDoc, string CentralPath, Family SourceFamily, Family DuplicatedFamily, DuplicateClusterModel TargetCluster, WorksetId TargetWorksetId)
            CreateWorksharedSchemaMismatchScenario(string scenarioName, string duplicateSuffix, out RevitMergeDuplicatesAdapter adapter, out string step6Path, out string deletionErrorLogPath)
        {
            const string injectedParamName = "Schema_Mismatch_Test_Param";

            string centralDir = Path.Combine(CurrentTestTempDirectory, scenarioName + "_Central");
            string localDir = Path.Combine(CurrentTestTempDirectory, scenarioName + "_Local");
            Directory.CreateDirectory(centralDir);
            Directory.CreateDirectory(localDir);

            string centralPath = Path.Combine(centralDir, scenarioName + "Central.rvt");
            Document seedDoc = TrackDocument(OpenIsolatedTestTemplateCopy(targetFileName: scenarioName + "Seed.rvt"));

            Family? sourceFamily = new FilteredElementCollector(seedDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
            Assert.IsNotNull(sourceFamily, "Precondition: test template must contain an editable non-in-place family.");
            string sourceFamilyName = sourceFamily!.Name;

            Family duplicatedFamily = DuplicateFamily(seedDoc, sourceFamily, duplicateSuffix, out string tempPath);
            string duplicatedFamilyName = duplicatedFamily.Name;

            Document famDoc = seedDoc.EditFamily(duplicatedFamily);
            Assert.IsNotNull(famDoc);
            TrackDocument(famDoc);
            try
            {
                famDoc.ExecuteTransaction(
                    "Add Parameter to Duplicate Family",
                    FailurePipelines.ObserveOnly(),
                    () => InjectParameterToFamily(famDoc.FamilyManager, injectedParamName));

                famDoc.SaveAs(tempPath, new SaveAsOptions { OverwriteExistingFile = true });
            }
            finally
            {
                famDoc.CloseAndDispose();
            }

            seedDoc.ExecuteTransaction(
                "Reload Modified Family",
                FailurePipelines.ObserveOnly(),
                () => seedDoc.LoadFamily(tempPath, FamilyLoadOptions.OverwriteParameters, out duplicatedFamily));

            Assert.IsTrue(seedDoc.CanEnableWorksharing(), "Precondition: test template must support enabling worksharing.");
            seedDoc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            var saveCentralOpts = new SaveAsOptions { OverwriteExistingFile = true };
            saveCentralOpts.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true });
            seedDoc.SaveAs(centralPath, saveCentralOpts);
            using (var relinquishOpts = new RelinquishOptions(true))
            using (var transactOpts = new TransactWithCentralOptions())
            {
                WorksharingUtils.RelinquishOwnership(seedDoc, relinquishOpts, transactOpts);
            }
            seedDoc.CloseAndDispose();

            string localPath = Path.Combine(localDir, scenarioName + "Local.rvt");
            WorksharingUtils.CreateNewLocal(
                ModelPathUtils.ConvertUserVisiblePathToModelPath(centralPath),
                ModelPathUtils.ConvertUserVisiblePathToModelPath(localPath));

            Document localDoc = TrackDocument(App.OpenDocumentFile(localPath));
            Assert.IsTrue(localDoc.IsWorkshared, "Precondition: opened local copy must be workshared.");
            Assert.IsFalse(localDoc.IsDetached, "Precondition: opened local copy must not be detached.");

            Family localPrimary = new FilteredElementCollector(localDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .First(f => f.Name.Equals(sourceFamilyName, StringComparison.OrdinalIgnoreCase));
            Family localDuplicate = new FilteredElementCollector(localDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .First(f => f.Name.Equals(duplicatedFamilyName, StringComparison.OrdinalIgnoreCase));

            Assert.IsTrue(localPrimary.IsEditable && !localPrimary.IsInPlace, "Precondition: primary family must be editable and non-in-place.");

            WorksetTable worksetTable = localDoc.GetWorksetTable();
            WorksetId targetWorksetId = localPrimary.WorksetId;
            Workset? initialWorkset = worksetTable.GetWorkset(targetWorksetId);
            Assert.IsNotNull(initialWorkset);
            Assert.IsFalse(initialWorkset!.IsEditable, "Precondition: primary family workset must start unowned in fresh local copy.");

            adapter = CreateAdapter(localDoc, null, out step6Path, out deletionErrorLogPath);
            IReadOnlyList<ElementModel> candidates = adapter.HarvestAllCandidates(CancellationToken.None);
            var clusters = MergeAnalysisEngine.BuildClustersFromModels(candidates, CancellationToken.None);
            DuplicateClusterModel? targetCluster = clusters.FirstOrDefault(c => c.ClusterName.Contains(sourceFamilyName));
            Assert.IsNotNull(targetCluster);

            MergeAnalysisEngine.RunDeepScan(targetCluster!, CancellationToken.None);
            Assert.IsTrue(targetCluster!.HasSchemaMismatch, "Precondition: cluster must detect injected parameter schema mismatch.");
            MergeAnalysisEngine.GenerateRecommendations(targetCluster);

            DuplicateItemModel primaryItem = targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == localPrimary.Id);
            targetCluster.UpdatePrimaryItem(primaryItem);
            DuplicateItemModel duplicateItem = targetCluster.Items.First(i => i.RevitElementId!.ToElementId() == localDuplicate.Id);
            duplicateItem.IsIncludedForMerge = true;

            bool markedInject = false;
            foreach (TypeMappingModel mapping in targetCluster.TypeMappings)
            {
                if (mapping.RecommendedAction == RecommendedAction.Exclude)
                {
                    continue;
                }

                foreach (ParameterDiffRowModel row in mapping.ParameterResolutions)
                {
                    if (row.ParameterName.Equals(injectedParamName, StringComparison.OrdinalIgnoreCase))
                    {
                        row.InjectParameter = true;
                        markedInject = true;
                    }
                }
            }

            Assert.IsTrue(markedInject, "Precondition: expected at least one non-excluded ParameterDiffRowModel with InjectParameter == true.");

            return (localDoc, centralPath, localPrimary, localDuplicate, targetCluster, targetWorksetId);
        }

        [Test]
        public void ExecuteMergePlan_WorksharedParameterInjection_ChecksOutFamilyWorksetBeforeGroupAndClosesFamilyDoc()
        {
            var (localDoc, _, sourceFamily, duplicatedFamily, targetCluster, targetWorksetId) =
                CreateWorksharedSchemaMismatchScenario(
                    "WorksharedInjectSuccess",
                    "11",
                    out RevitMergeDuplicatesAdapter adapter,
                    out _,
                    out _);

            string sourceFamilyName = sourceFamily.Name;
            ElementId duplicateFamilyId = duplicatedFamily.Id;
            int docCountBefore = UiApp.Application.Documents.Size;

            MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                new MergePlanRequest(new[] { targetCluster }),
                CancellationToken.None);

            Assert.AreEqual(docCountBefore, UiApp.Application.Documents.Size, "EditFamily document must be closed without leaking.");
            Assert.IsFalse(localDoc.HasOpenTransactionGroup(), "No TransactionGroup should remain open after execution.");
            string? clusterError = outcome.ClusterReports.FirstOrDefault()?.ErrorMessage;
            Assert.IsTrue(outcome.Succeeded, $"Workshared merge with parameter injection failed: {outcome.ErrorMessage} | Cluster: {clusterError}");

            Workset? afterWorkset = localDoc.GetWorksetTable().GetWorkset(targetWorksetId);
            Assert.IsNotNull(afterWorkset);
            Assert.IsTrue(afterWorkset!.IsEditable, "Pre-group checkout must acquire ownership of the primary family workset.");

            Assert.IsNull(localDoc.GetElement(duplicateFamilyId), "Duplicate family should be deleted after merge.");
            Family reloadedPrimary = new FilteredElementCollector(localDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .First(f => f.Name.Equals(sourceFamilyName, StringComparison.OrdinalIgnoreCase));
            FamilySymbol primarySymbol = (FamilySymbol)localDoc.GetElement(reloadedPrimary.GetFamilySymbolIds().First());
            Assert.IsNotNull(primarySymbol.LookupParameter("Schema_Mismatch_Test_Param"));
        }

        [Test]
        public void ExecuteMergePlan_WorksharedParameterInjectionCheckoutFailure_ReturnsFailedOutcomeWithoutMutatingDocument()
        {
            var (localDoc, centralPath, sourceFamily, duplicatedFamily, targetCluster, targetWorksetId) =
                CreateWorksharedSchemaMismatchScenario(
                    "WorksharedInjectFail",
                    "12",
                    out RevitMergeDuplicatesAdapter adapter,
                    out string step6Path,
                    out string deletionErrorLogPath);

            ElementId duplicateFamilyId = duplicatedFamily.Id;
            FamilySymbol initialPrimarySymbol = (FamilySymbol)localDoc.GetElement(sourceFamily.GetFamilySymbolIds().First());
            Assert.IsNull(initialPrimarySymbol.LookupParameter("Schema_Mismatch_Test_Param"), "Precondition: primary family must not yet have the injected parameter.");
            Assert.IsFalse(localDoc.IsModified, "Precondition: local document must start unmodified.");

            string movedCentralPath = centralPath + ".unavailable";
            File.Move(centralPath, movedCentralPath);

            int docCountBefore = UiApp.Application.Documents.Size;
            try
            {
                MergeBatchOutcome outcome = adapter.ExecuteMergePlan(
                    new MergePlanRequest(new[] { targetCluster }),
                    CancellationToken.None);

                Assert.AreEqual(docCountBefore, UiApp.Application.Documents.Size, "Checkout failure must not leak documents.");
                Assert.IsFalse(localDoc.HasOpenTransactionGroup(), "Checkout failure must not open or leak a TransactionGroup.");

                Assert.IsFalse(outcome.Succeeded);
                Assert.IsFalse(outcome.WasCancelled);
                Assert.IsEmpty(outcome.SucceededClusterKeys);
                Assert.IsEmpty(outcome.ClusterReports);
                Assert.IsEmpty(outcome.FailureRecords);
                Assert.IsNull(outcome.Step6LogPath);
                Assert.IsNull(outcome.DeletionErrorLogPath);
                Assert.IsFalse(string.IsNullOrWhiteSpace(outcome.ErrorMessage), "Checkout failure must report errorMessage.");

                Assert.IsFalse(File.Exists(step6Path), "Step 6 log must not be written on pre-group checkout failure.");
                Assert.IsFalse(File.Exists(deletionErrorLogPath), "Deletion error log must not be written on pre-group checkout failure.");

                Workset? afterWorkset = localDoc.GetWorksetTable().GetWorkset(targetWorksetId);
                Assert.IsNotNull(afterWorkset);
                Assert.IsFalse(afterWorkset!.IsEditable, "Workset must remain unowned after failed checkout.");

                Assert.IsNotNull(localDoc.GetElement(duplicateFamilyId), "Duplicate family must not be deleted on checkout failure.");
                FamilySymbol afterPrimarySymbol = (FamilySymbol)localDoc.GetElement(sourceFamily.GetFamilySymbolIds().First());
                Assert.IsNull(afterPrimarySymbol.LookupParameter("Schema_Mismatch_Test_Param"), "Parameter must not be injected on checkout failure.");
                Assert.IsFalse(localDoc.IsModified, "Document must remain unmodified after pre-group checkout failure.");
            }
            finally
            {
                if (File.Exists(movedCentralPath) && !File.Exists(centralPath))
                {
                    File.Move(movedCentralPath, centralPath);
                }
            }
        }

        private sealed class SynchronousTestProgress : IProgress<ProgressState>
        {
            private readonly Action<ProgressState> _onReport;

            public SynchronousTestProgress(Action<ProgressState> onReport)
            {
                _onReport = onReport;
            }

            public void Report(ProgressState value) => _onReport(value);
        }

        #endregion
    }
}
