using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Operations.Diffing;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class StandardsDisambiguationRevitTests : RevitTemplateRollbackFixture
    {
        protected override RevitBaselineDocumentKind BaselineKind => RevitBaselineDocumentKind.TestTemplateCopy;

        [Test]
        public void MatchesDisambiguators_DimensionType_ValidatesDimensionStyle()
        {
            WithRolledBackDocument(doc =>
            {
                var dims = new FilteredElementCollector(doc)
                    .OfClass(typeof(DimensionType))
                    .Cast<DimensionType>()
                    .ToList();

                var liveLinear = dims.FirstOrDefault(d => d.StyleType == DimensionStyleType.Linear);
                var liveAngular = dims.FirstOrDefault(d => d.StyleType == DimensionStyleType.Angular);
                Assert.IsNotNull(liveLinear, "Baseline document must contain a Linear DimensionType.");
                Assert.IsNotNull(liveAngular, "Baseline document must contain an Angular DimensionType.");

                var modelLinear = new DimensionTypeModel { Name = liveLinear!.Name, DimensionStyle = "Linear" };
                var modelAngular = new DimensionTypeModel { Name = liveLinear.Name, DimensionStyle = "Angular" };
                var modelWildcard = new DimensionTypeModel { Name = liveLinear.Name, DimensionStyle = "" };

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelLinear, liveLinear));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelLinear, liveAngular!));

                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelAngular, liveLinear));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelAngular, liveAngular));

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelWildcard, liveLinear));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelWildcard, liveAngular));
            });
        }

        [Test]
        public void MatchesDisambiguators_FillPatternElement_ValidatesTarget()
        {
            WithRolledBackDocument(doc =>
            {
                FillPatternElement liveDrafting;
                FillPatternElement liveModel;
                using (var trans = new Transaction(doc, "Create Colliding FillPatterns"))
                {
                    trans.Start();
                    liveDrafting = FillPatternElement.Create(doc, new FillPattern("SyntheticHatchTest", FillPatternTarget.Drafting, FillPatternHostOrientation.ToHost, 0.0, 0.1));
                    liveModel = FillPatternElement.Create(doc, new FillPattern("SyntheticHatchTest", FillPatternTarget.Model, FillPatternHostOrientation.ToHost, 0.0, 0.1));
                    trans.Commit();
                }

                var modelDrafting = new FillPatternElementModel
                {
                    Name = "SyntheticHatchTest",
                    Pattern = new FillPatternModel { Name = "SyntheticHatchTest", Target = "Drafting" }
                };
                var modelPatternModel = new FillPatternElementModel
                {
                    Name = "SyntheticHatchTest",
                    Pattern = new FillPatternModel { Name = "SyntheticHatchTest", Target = "Model" }
                };
                var modelWildcard = new FillPatternElementModel
                {
                    Name = "SyntheticHatchTest",
                    Pattern = null
                };

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelDrafting, liveDrafting));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelDrafting, liveModel));

                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelPatternModel, liveDrafting));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelPatternModel, liveModel));

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelWildcard, liveDrafting));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelWildcard, liveModel));
            });
        }

        [Test]
        public void MatchesDisambiguators_ElementType_ValidatesFamilyNameAndCategory()
        {
            WithRolledBackDocument(doc =>
            {
                var wallTypes = new FilteredElementCollector(doc)
                    .OfClass(typeof(WallType))
                    .Cast<WallType>()
                    .ToList();

                var liveBasicWall = wallTypes.FirstOrDefault(w => string.Equals(w.FamilyName, "Basic Wall", StringComparison.OrdinalIgnoreCase));
                var liveCurtainWall = wallTypes.FirstOrDefault(w => string.Equals(w.FamilyName, "Curtain Wall", StringComparison.OrdinalIgnoreCase));
                Assert.IsNotNull(liveBasicWall, "Baseline document must contain a Basic Wall type.");
                Assert.IsNotNull(liveCurtainWall, "Baseline document must contain a Curtain Wall type.");

                var modelBasic = new HostObjTypeModel { Name = liveBasicWall!.Name, FamilyName = "Basic Wall", Category = "Walls" };
                var modelCurtain = new HostObjTypeModel { Name = liveBasicWall.Name, FamilyName = "Curtain Wall", Category = "Walls" };
                var modelMismatchCat = new HostObjTypeModel { Name = liveBasicWall.Name, FamilyName = "Basic Wall", Category = "Floors" };
                var modelWildcardFamily = new HostObjTypeModel { Name = liveBasicWall.Name, FamilyName = "", Category = "Walls" };

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelBasic, liveBasicWall));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelBasic, liveCurtainWall!));

                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelCurtain, liveBasicWall));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelCurtain, liveCurtainWall));

                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelMismatchCat, liveBasicWall));

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelWildcardFamily, liveBasicWall));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelWildcardFamily, liveCurtainWall));
            });
        }

        [Test]
        public void ResolveTargetElement_DisambiguatesCollidingSameNameElements()
        {
            WithRolledBackDocument(doc =>
            {
                var dims = new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>().ToList();
                var linearSeed = dims.First(d => d.StyleType == DimensionStyleType.Linear && d.Name != DimensionTypeModel.InternalDimStyleName);
                var angularSeed = dims.First(d => d.StyleType == DimensionStyleType.Angular && d.Name != DimensionTypeModel.InternalDimStyleName);

                var wallTypes = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().ToList();
                var basicSeed = wallTypes.First(w => string.Equals(w.FamilyName, "Basic Wall", StringComparison.OrdinalIgnoreCase));
                var curtainSeed = wallTypes.First(w => string.Equals(w.FamilyName, "Curtain Wall", StringComparison.OrdinalIgnoreCase));

                DimensionType dimLinear;
                DimensionType dimAngular;
                FillPatternElement fpDrafting;
                FillPatternElement fpModel;
                WallType wallBasic;
                WallType wallCurtain;

                using (var trans = new Transaction(doc, "Create Colliding Elements"))
                {
                    trans.Start();
                    dimLinear = (DimensionType)linearSeed.Duplicate("CollidingStandardDim");
                    dimAngular = (DimensionType)angularSeed.Duplicate("CollidingStandardDim");
                    fpDrafting = FillPatternElement.Create(doc, new FillPattern("CollidingCrosshatch", FillPatternTarget.Drafting, FillPatternHostOrientation.ToHost, 0.0, 0.1));
                    fpModel = FillPatternElement.Create(doc, new FillPattern("CollidingCrosshatch", FillPatternTarget.Model, FillPatternHostOrientation.ToHost, 0.0, 0.1));
                    wallBasic = (WallType)basicSeed.Duplicate("CollidingWall_8in");
                    wallCurtain = (WallType)curtainSeed.Duplicate("CollidingWall_8in");
                    trans.Commit();
                }

                var modelDimLinear = new DimensionTypeModel { Name = "CollidingStandardDim", Class = "Autodesk.Revit.DB.DimensionType", DimensionStyle = "Linear" };
                Assert.AreEqual(dimLinear.Id, StandardTypeRegistry.ResolveTargetElement(modelDimLinear, doc)?.Id);

                var modelDimAngular = new DimensionTypeModel { Name = "CollidingStandardDim", Class = "Autodesk.Revit.DB.DimensionType", DimensionStyle = "Angular" };
                Assert.AreEqual(dimAngular.Id, StandardTypeRegistry.ResolveTargetElement(modelDimAngular, doc)?.Id);

                var modelFpDrafting = new FillPatternElementModel
                {
                    Name = "CollidingCrosshatch",
                    Class = "Autodesk.Revit.DB.FillPatternElement",
                    Pattern = new FillPatternModel { Name = "CollidingCrosshatch", Target = "Drafting" }
                };
                Assert.AreEqual(fpDrafting.Id, StandardTypeRegistry.ResolveTargetElement(modelFpDrafting, doc)?.Id);

                var modelFpModel = new FillPatternElementModel
                {
                    Name = "CollidingCrosshatch",
                    Class = "Autodesk.Revit.DB.FillPatternElement",
                    Pattern = new FillPatternModel { Name = "CollidingCrosshatch", Target = "Model" }
                };
                Assert.AreEqual(fpModel.Id, StandardTypeRegistry.ResolveTargetElement(modelFpModel, doc)?.Id);

                var modelWallBasic = new HostObjTypeModel { Name = "CollidingWall_8in", Class = "Autodesk.Revit.DB.WallType", FamilyName = "Basic Wall" };
                Assert.AreEqual(wallBasic.Id, StandardTypeRegistry.ResolveTargetElement(modelWallBasic, doc)?.Id);

                var modelWallCurtain = new HostObjTypeModel { Name = "CollidingWall_8in", Class = "Autodesk.Revit.DB.WallType", FamilyName = "Curtain Wall" };
                Assert.AreEqual(wallCurtain.Id, StandardTypeRegistry.ResolveTargetElement(modelWallCurtain, doc)?.Id);

                var modelWallLegacy = new HostObjTypeModel { Name = "CollidingWall_8in", Class = "Autodesk.Revit.DB.WallType", FamilyName = "" };
                var resolvedWallLegacy = StandardTypeRegistry.ResolveTargetElement(modelWallLegacy, doc);
                Assert.IsNotNull(resolvedWallLegacy);
                Assert.AreEqual("CollidingWall_8in", resolvedWallLegacy!.Name);
            });
        }

        [Test]
        public void ResolveTargetElement_GuardedPositiveId_ConflictsDiscardCandidate()
        {
            WithRolledBackDocument(doc =>
            {
                var dims = new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>().ToList();
                var liveLinear = dims.First(d => d.StyleType == DimensionStyleType.Linear && d.Name != DimensionTypeModel.InternalDimStyleName);
                var liveAngular = dims.First(d => d.StyleType == DimensionStyleType.Angular && d.Name != DimensionTypeModel.InternalDimStyleName);

                var identityService = new RevitIdentityService();
                long linearId = identityService.ToModel(liveLinear.Id, doc).Id;

                var incomingModel = new DimensionTypeModel
                {
                    Id = linearId,
                    Name = liveAngular.Name,
                    Class = "Autodesk.Revit.DB.DimensionType",
                    DimensionStyle = "Angular"
                };

                var resolvedCrossDoc = StandardTypeRegistry.ResolveTargetElement(incomingModel, doc, identityService, allowPositiveId: false);
                Assert.AreEqual(liveAngular.Id, resolvedCrossDoc?.Id, "Cross-document resolution must ignore colliding positive Id.");

                var resolvedSameDoc = StandardTypeRegistry.ResolveTargetElement(incomingModel, doc, identityService, allowPositiveId: true);
                Assert.AreEqual(liveAngular.Id, resolvedSameDoc?.Id, "Disambiguator conflict must discard ID candidate and fall back cleanly.");
            });
        }

        [Test]
        public void DimensionTypeTranslator_InjectSpecifics_ContextAwareTemplateDuplication()
        {
            WithRolledBackDocument(doc =>
            {
                var translator = new DimensionTypeTranslator();

                using (var trans = new Transaction(doc, "Duplicate DimensionTypes"))
                {
                    trans.Start();

                    var angularModel = new DimensionTypeModel { Name = "NewAngular_291", DimensionStyle = "Angular" };
                    var duplicatedAngular = translator.InjectSpecifics(angularModel, null, doc);
                    Assert.IsNotNull(duplicatedAngular);
                    Assert.AreEqual("NewAngular_291", duplicatedAngular!.Name);
                    Assert.AreEqual(DimensionStyleType.Angular, duplicatedAngular.StyleType);

                    var legacyModel = new DimensionTypeModel { Name = "NewLegacy_291", DimensionStyle = "" };
                    var duplicatedLegacy = translator.InjectSpecifics(legacyModel, null, doc);
                    Assert.IsNotNull(duplicatedLegacy);
                    Assert.AreEqual("NewLegacy_291", duplicatedLegacy!.Name);
                    Assert.AreNotEqual(DimensionTypeModel.InternalDimStyleName, duplicatedLegacy.Name);

                    trans.RollBack();
                }
            });
        }

        [Test]
        public void HostObjTypeTranslator_InjectSpecifics_ContextAwareFamilyNameSeedPreference_AndExplicitMissingThrows()
        {
            WithRolledBackDocument(doc =>
            {
                var translator = new HostObjTypeTranslator(new RevitIdentityService());

                using (var trans = new Transaction(doc, "Duplicate WallTypes"))
                {
                    trans.Start();

                    var curtainModel = new HostObjTypeModel { Name = "NewCurtain_291", Class = "Autodesk.Revit.DB.WallType", FamilyName = "Curtain Wall" };
                    var duplicatedCurtain = translator.InjectSpecifics(curtainModel, null, doc);
                    Assert.IsNotNull(duplicatedCurtain);
                    Assert.AreEqual("NewCurtain_291", duplicatedCurtain!.Name);
                    Assert.AreEqual("Curtain Wall", duplicatedCurtain.FamilyName);

                    var basicModel = new HostObjTypeModel { Name = "NewBasic_291", Class = "Autodesk.Revit.DB.WallType", FamilyName = "Basic Wall" };
                    var duplicatedBasic = translator.InjectSpecifics(basicModel, null, doc);
                    Assert.IsNotNull(duplicatedBasic);
                    Assert.AreEqual("NewBasic_291", duplicatedBasic!.Name);
                    Assert.AreEqual("Basic Wall", duplicatedBasic.FamilyName);

                    var legacyModel = new HostObjTypeModel { Name = "NewLegacy_291", Class = "Autodesk.Revit.DB.WallType", FamilyName = "" };
                    var duplicatedLegacy = translator.InjectSpecifics(legacyModel, null, doc);
                    Assert.IsNotNull(duplicatedLegacy);
                    Assert.AreEqual("NewLegacy_291", duplicatedLegacy!.Name);

                    var missingFamilyModel = new HostObjTypeModel
                    {
                        Name = "NewMissing_291",
                        Class = "Autodesk.Revit.DB.WallType",
                        FamilyName = "NonExistentWallFamily_XYZ"
                    };
                    var ex = Assert.Throws<InvalidOperationException>(() => translator.InjectSpecifics(missingFamilyModel, null, doc));
                    Assert.IsTrue(ex!.Message.Contains("NonExistentWallFamily_XYZ"), "Exception must name the missing FamilyName.");

                    trans.RollBack();
                }
            });
        }

        [Test]
        public void PocoToRevitDiffEngine_DisambiguatesCollidingStandardsAccurately()
        {
            WithRolledBackDocument(doc =>
            {
                var dims = new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>().ToList();
                var linearSeed = dims.First(d => d.StyleType == DimensionStyleType.Linear && d.Name != DimensionTypeModel.InternalDimStyleName);
                var angularSeed = dims.First(d => d.StyleType == DimensionStyleType.Angular && d.Name != DimensionTypeModel.InternalDimStyleName);

                DimensionType dimLinear;
                DimensionType dimAngular;
                using (var trans = new Transaction(doc, "Create Colliding DimTypes for Diff"))
                {
                    trans.Start();
                    dimLinear = (DimensionType)linearSeed.Duplicate("DiffCollideDim_291");
                    dimAngular = (DimensionType)angularSeed.Duplicate("DiffCollideDim_291");
                    trans.Commit();
                }

                var identityService = new RevitIdentityService();
                long linearId = identityService.ToModel(dimLinear.Id, doc).Id;
                long angularId = identityService.ToModel(dimAngular.Id, doc).Id;

                var incomingLinear = new DimensionTypeModel
                {
                    Name = "DiffCollideDim_291",
                    Class = "Autodesk.Revit.DB.DimensionType",
                    Category = dimLinear.Category?.Name ?? "Dimensions",
                    DimensionStyle = "Linear",
                    Parameters = new List<ParameterModel>
                    {
                        new ParameterModel
                        {
                            ParameterId = new ParameterIdModel { Name = "SyntheticDiffTestParam", StorageType = "String" },
                            Value = "LinearUpdated"
                        }
                    }
                };
                var incomingAngular = new DimensionTypeModel
                {
                    Name = "DiffCollideDim_291",
                    Class = "Autodesk.Revit.DB.DimensionType",
                    Category = dimAngular.Category?.Name ?? "Dimensions",
                    DimensionStyle = "Angular",
                    Parameters = new List<ParameterModel>
                    {
                        new ParameterModel
                        {
                            ParameterId = new ParameterIdModel { Name = "SyntheticDiffTestParam", StorageType = "String" },
                            Value = "AngularUpdated"
                        }
                    }
                };

                var diffEngine = new PocoToRevitDiffEngine();
                var clusters = diffEngine.Compare(new[] { incomingLinear, incomingAngular }, doc).ToList();

                Assert.AreEqual(1, clusters.Count);
                var mappings = clusters[0].TypeMappings;
                Assert.AreEqual(2, mappings.Count);

                Assert.IsNotNull(mappings.FirstOrDefault(m => m.SourceType.RevitTypeId.Id == linearId), "Linear incoming model must map to liveLinear.");
                Assert.IsNotNull(mappings.FirstOrDefault(m => m.SourceType.RevitTypeId.Id == angularId), "Angular incoming model must map to liveAngular.");
            });
        }

        [Test]
        public void FamilySymbol_MatchesDisambiguators_AndResolveTargetElement_LegacyEmptyFamilyName()
        {
            WithRolledBackDocument(doc =>
            {
                var symbolsByCategory = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .Where(s => s.GetType() == typeof(FamilySymbol) && s.Family != null && !s.Family.IsInPlace && s.Category != null)
                    .GroupBy(s => s.Category.Name)
                    .FirstOrDefault(g => g.Select(s => s.Family.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2);

                if (symbolsByCategory == null)
                {
                    Assert.Inconclusive("Baseline document does not contain a category with 2+ distinct loadable families.");
                    return;
                }

                var distinctFamilies = symbolsByCategory
                    .GroupBy(s => s.Family.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .Take(2)
                    .ToList();

                FamilySymbol seedA = distinctFamilies[0];
                FamilySymbol seedB = distinctFamilies[1];
                string categoryName = seedA.Category.Name;

                string collidingName = "CollideSym_291_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                string uniqueName = "UniqueSym_291_" + Guid.NewGuid().ToString("N").Substring(0, 6);

                FamilySymbol symA;
                FamilySymbol symB;
                FamilySymbol symUnique;
                using (var trans = new Transaction(doc, "Create FamilySymbol Disambiguation Seeds"))
                {
                    trans.Start();
                    symA = (FamilySymbol)seedA.Duplicate(collidingName);
                    symB = (FamilySymbol)seedB.Duplicate(collidingName);
                    symUnique = (FamilySymbol)seedA.Duplicate(uniqueName);
                    trans.Commit();
                }

                var modelA = new ElementTypeModel
                {
                    Name = collidingName,
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = categoryName,
                    FamilyName = seedA.Family.Name
                };
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelA, symA));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelA, symB), "Different FamilyName must be rejected.");

                var ambiguousModel = new ElementTypeModel
                {
                    Name = collidingName,
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = categoryName,
                    FamilyName = ""
                };
                Assert.IsNull(StandardTypeRegistry.ResolveTargetElement(ambiguousModel, doc), "Ambiguous legacy FamilySymbol must return null.");

                var unambiguousModel = new ElementTypeModel
                {
                    Name = uniqueName,
                    Class = "Autodesk.Revit.DB.FamilySymbol",
                    Category = categoryName,
                    FamilyName = ""
                };
                Assert.AreEqual(symUnique.Id, StandardTypeRegistry.ResolveTargetElement(unambiguousModel, doc)?.Id);
            });
        }

        [Test]
        public void ViewFamilyType_MatchesDisambiguators_ValidatesViewFamilyAndFallbacks()
        {
            WithRolledBackDocument(doc =>
            {
                var vfts = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().ToList();
                var vftFloor = vfts.FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan);
                var vftCeiling = vfts.FirstOrDefault(v => v.ViewFamily == ViewFamily.CeilingPlan);
                Assert.IsNotNull(vftFloor, "Baseline document must contain a FloorPlan ViewFamilyType.");
                Assert.IsNotNull(vftCeiling, "Baseline document must contain a CeilingPlan ViewFamilyType.");

                var byViewFamily = new ElementTypeModel { Name = vftCeiling!.Name, Class = "Autodesk.Revit.DB.ViewFamilyType", ViewFamily = "CeilingPlan" };
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(byViewFamily, vftFloor!));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(byViewFamily, vftCeiling));

                var byFamilyName = new ElementTypeModel { Name = vftFloor.Name, Class = "Autodesk.Revit.DB.ViewFamilyType", ViewFamily = null, FamilyName = vftFloor.FamilyName };
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(byFamilyName, vftFloor));
                if (!string.Equals(vftFloor.FamilyName, vftCeiling.FamilyName, StringComparison.OrdinalIgnoreCase))
                {
                    Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(byFamilyName, vftCeiling));
                }

                var wildcard = new ElementTypeModel { Name = vftFloor.Name, Class = "Autodesk.Revit.DB.ViewFamilyType", ViewFamily = null, FamilyName = "" };
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(wildcard, vftFloor));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(wildcard, vftCeiling));
            });
        }

        [Test]
        public void ViewModel_MatchesDisambiguatorsAndResolveTargetElement_DisambiguatesIsViewTemplateAndViewType()
        {
            WithRolledBackDocument(doc =>
            {
                var level = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().FirstOrDefault();
                var vfts = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().ToList();
                var vftFloor = vfts.FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan);
                var vftCeiling = vfts.FirstOrDefault(v => v.ViewFamily == ViewFamily.CeilingPlan);
                Assert.IsNotNull(level, "Baseline document must contain a Level.");
                Assert.IsNotNull(vftFloor, "Baseline document must contain a FloorPlan ViewFamilyType.");
                Assert.IsNotNull(vftCeiling, "Baseline document must contain a CeilingPlan ViewFamilyType.");

                string collidingName = "CollideView_323_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                string ceilingTemplateName = "CeilingTpl_323_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                ViewPlan liveFloor = null!;
                ViewPlan liveCeiling = null!;
                Autodesk.Revit.DB.View templateFloor = null!;
                Autodesk.Revit.DB.View templateCeiling = null!;

                using (var trans = new Transaction(doc, "Create Colliding Views and Templates"))
                {
                    trans.Start();
                    liveFloor = ViewPlan.Create(doc, vftFloor!.Id, level!.Id);
                    liveFloor.Name = collidingName;

                    liveCeiling = ViewPlan.Create(doc, vftCeiling!.Id, level.Id);
                    liveCeiling.Name = collidingName;

                    var seedFloor = ViewPlan.Create(doc, vftFloor.Id, level.Id);
                    templateFloor = seedFloor.CreateViewTemplate();
                    templateFloor.Name = collidingName;
                    doc.Delete(seedFloor.Id);

                    var seedCeiling = ViewPlan.Create(doc, vftCeiling.Id, level.Id);
                    templateCeiling = seedCeiling.CreateViewTemplate();
                    templateCeiling.Name = ceilingTemplateName;
                    doc.Delete(seedCeiling.Id);

                    trans.Commit();
                }

                var modelLiveFloor = new ViewModel
                {
                    Name = collidingName,
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    IsViewTemplate = false,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "FloorPlan")
                };
                var modelLiveCeiling = new ViewModel
                {
                    Name = collidingName,
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    IsViewTemplate = false,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "CeilingPlan")
                };
                var modelTemplateFloor = new ViewModel
                {
                    Name = collidingName,
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    IsViewTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "FloorPlan")
                };
                var modelTemplateCeiling = new ViewModel
                {
                    Name = ceilingTemplateName,
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    IsViewTemplate = true,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "CeilingPlan")
                };
                var modelLegacyTemplateWildcard = new ViewModel
                {
                    Name = collidingName,
                    Class = "Autodesk.Revit.DB.ViewPlan",
                    IsViewTemplate = true,
                    ViewType = null
                };

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelLiveFloor, liveFloor));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelLiveFloor, liveCeiling));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelLiveFloor, templateFloor));

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelTemplateFloor, templateFloor));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelTemplateFloor, liveFloor));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelTemplateFloor, templateCeiling));

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelLegacyTemplateWildcard, templateFloor));
                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelLegacyTemplateWildcard, templateCeiling));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelLegacyTemplateWildcard, liveFloor));

                Assert.AreEqual(liveFloor.Id, StandardTypeRegistry.ResolveTargetElement(modelLiveFloor, doc)?.Id);
                Assert.AreEqual(liveCeiling.Id, StandardTypeRegistry.ResolveTargetElement(modelLiveCeiling, doc)?.Id);
                Assert.AreEqual(templateFloor.Id, StandardTypeRegistry.ResolveTargetElement(modelTemplateFloor, doc)?.Id);
                Assert.AreEqual(templateCeiling.Id, StandardTypeRegistry.ResolveTargetElement(modelTemplateCeiling, doc)?.Id);
            });
        }

        [Test]
        public void ViewSheet_ResolveTargetElement_MatchesBySheetNumberFirst_EvenWhenUnnamedOrRenamed()
        {
            WithRolledBackDocument(doc =>
            {
                string suffix = Guid.NewGuid().ToString("N").Substring(0, 6);
                string numA = "T329A_" + suffix;
                string numB = "T329B_" + suffix;

                ViewSheet sheetA = null!;
                ViewSheet sheetB = null!;
                using (var trans = new Transaction(doc, "Create ViewSheets for Disambiguation"))
                {
                    trans.Start();
                    sheetA = ViewSheet.Create(doc, ElementId.InvalidElementId);
                    sheetA.SheetNumber = numA;
                    sheetA.Name = "Original Sheet Name " + suffix;

                    sheetB = ViewSheet.Create(doc, ElementId.InvalidElementId);
                    sheetB.SheetNumber = numB;
                    trans.Commit();
                }

                var modelRenamed = new ViewModel
                {
                    Name = "Completely Different Name",
                    Class = "Autodesk.Revit.DB.ViewSheet",
                    IsViewTemplate = false,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DrawingSheet"),
                    SheetSettings = new SheetSettingsModel { SheetNumber = numA }
                };

                var modelUnnamed = new ViewModel
                {
                    Name = "",
                    Class = "Autodesk.Revit.DB.ViewSheet",
                    IsViewTemplate = false,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DrawingSheet"),
                    SheetSettings = new SheetSettingsModel { SheetNumber = numB }
                };

                var modelNonExistentNumberSameName = new ViewModel
                {
                    Name = sheetA.Name,
                    Class = "Autodesk.Revit.DB.ViewSheet",
                    IsViewTemplate = false,
                    ViewType = new EnumModel("Autodesk.Revit.DB.ViewType", "DrawingSheet"),
                    SheetSettings = new SheetSettingsModel { SheetNumber = "NONEXISTENT_" + suffix }
                };

                Assert.IsTrue(StandardTypeRegistry.MatchesDisambiguators(modelRenamed, sheetA));
                Assert.IsFalse(StandardTypeRegistry.MatchesDisambiguators(modelRenamed, sheetB));

                Assert.AreEqual(sheetA.Id, StandardTypeRegistry.ResolveTargetElement(modelRenamed, doc)?.Id, "Renamed sheet must resolve by SheetNumber first.");
                Assert.AreEqual(sheetB.Id, StandardTypeRegistry.ResolveTargetElement(modelUnnamed, doc)?.Id, "Unnamed sheet must resolve by SheetNumber even when Name is empty.");
                Assert.IsNull(StandardTypeRegistry.ResolveTargetElement(modelNonExistentNumberSameName, doc), "Non-existent SheetNumber must not fall back to matching a different sheet by Name.");
            });
        }
    }
}
