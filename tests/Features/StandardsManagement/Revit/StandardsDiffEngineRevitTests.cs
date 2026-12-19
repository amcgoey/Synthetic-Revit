using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using Synthetic.Platform.Revit;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [RevitAdapterTest]
    public class StandardsDiffEngineRevitTests : RevitTemplateRollbackFixture
    {
        private struct MutatedTestContext
        {
            public TextNoteType TextNoteType { get; set; }
            public ElementTypeModel Model { get; set; }
            public ParameterModel TargetParam { get; set; }
        }

        private static MutatedTestContext CreateMutatedTextNoteTypeContext(Document doc)
        {
            TextNoteType? textNoteType = new FilteredElementCollector(doc)
                .OfClass(typeof(TextNoteType))
                .Cast<TextNoteType>()
                .FirstOrDefault();

            if (textNoteType == null)
            {
                Assert.Ignore("No TextNoteType found in the active document to test deep scan.");
            }

            var model = (ElementTypeModel)textNoteType!.ToModel(true);
            Assert.IsNotNull(model, "Extracted ElementTypeModel should not be null.");
            Assert.IsNotNull(model.Parameters, "Extracted model parameters should not be null.");

            var targetParam = model.Parameters.FirstOrDefault(p => !p.IsReadOnly);
            if (targetParam == null)
            {
                Assert.Ignore("No writable parameters found on TextNoteType to test mutation.");
            }

            string originalValue = targetParam!.Value ?? "";
            string mutatedValue = originalValue + "_MutatedForTest";
            if (targetParam.ParameterId.StorageType == "Double" || targetParam.ParameterId.StorageType == "Integer")
            {
                mutatedValue = "999";
            }
            targetParam.Value = mutatedValue;

            return new MutatedTestContext
            {
                TextNoteType = textNoteType,
                Model = model,
                TargetParam = targetParam
            };
        }

        [Test]
        public void RunDeepScan_ShouldFlagConflict_WhenParameterMutated()
        {
            WithRolledBackDocument(doc =>
            {
                var context = CreateMutatedTextNoteTypeContext(doc);

                // 5. Run the comparison directly on the engine
                var engine = new Synthetic.RevitDOM.Operations.Diffing.PocoToRevitDiffEngine();
                var clusters = engine.Compare(new List<ObjectModel> { context.Model }, doc).ToList();

                // 6. Assert that conflicts were successfully identified
                Assert.IsNotNull(clusters, "RunDeepScan should return a non-null collection.");
                Assert.IsTrue(clusters.Count > 0, "A conflict cluster should be returned.");

                // Find the cluster matching our element type
                var cluster = clusters.FirstOrDefault(c => c.TypeMappings.Any(m => m.SourceType != null && m.SourceType.RevitTypeId.ToElementId() == context.TextNoteType.Id));
                Assert.IsNotNull(cluster, "Should find a cluster matching the tested TextNoteType.");

                var mapping = cluster!.TypeMappings.FirstOrDefault(m => m.SourceType != null && m.SourceType.RevitTypeId.ToElementId() == context.TextNoteType.Id);
                Assert.IsNotNull(mapping, "Should find a type mapping for the tested TextNoteType.");

                var conflictRow = mapping!.ParameterResolutions.FirstOrDefault(r => r.ParameterName == context.TargetParam.ParameterId.Name);
                Assert.IsNotNull(conflictRow, $"A parameter resolution row should exist for the mutated parameter '{context.TargetParam.ParameterId.Name}'.");
                Assert.IsTrue(conflictRow!.HasConflict, "The parameter resolution row should indicate a conflict.");
            });
        }

        [Test]
        public void AnalyzeDiff_ShouldDelegateToAnalyze_Correctly()
        {
            WithRolledBackDocument(doc =>
            {
                var context = CreateMutatedTextNoteTypeContext(doc);

                var serializationEngine = new StandardSerializationEngine();
                var listModels = new List<ObjectModel> { context.Model };
                var adapter = new RevitStandardsManagementAdapter(null, doc, serializationEngine: serializationEngine);

                var analyzeClusters = serializationEngine.Analyze(listModels, doc).ToList();
                StandardsDiffOutcome outcome = adapter.AnalyzeDiff(listModels);

                Assert.IsNotNull(analyzeClusters);
                Assert.IsNotNull(outcome);
                Assert.IsNotNull(outcome.Clusters);
                Assert.AreEqual(analyzeClusters.Count, outcome.Clusters.Count, "Analyze and AnalyzeDiff should return the same number of clusters.");

                if (analyzeClusters.Count > 0)
                {
                    var clusterAnalyze = analyzeClusters[0];
                    var clusterAdapter = outcome.Clusters[0];
                    Assert.AreEqual(clusterAnalyze.TypeMappings.Count, clusterAdapter.TypeMappings.Count, "Mappings count should match.");
                }
            });
        }

        [Test]
        public void Analyze_ViewTemplate_SurfacesTypedPropertyAndCapabilityBagDrift_AndZeroDriftWhenUnmodified()
        {
            WithRolledBackDocument(doc =>
            {
                ViewPlan? templateView = null;
                doc.ExecuteTransaction("Create Test ViewTemplate", FailurePipelines.ObserveOnly(), () =>
                {
                    ViewFamilyType? vft = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan);
                    Level? level = new FilteredElementCollector(doc)
                        .OfClass(typeof(Level))
                        .Cast<Level>()
                        .FirstOrDefault();
                    Assert.IsNotNull(vft);
                    Assert.IsNotNull(level);

                    ViewPlan temp = ViewPlan.Create(doc, vft!.Id, level!.Id);
                    templateView = (ViewPlan)temp.CreateViewTemplate();
                    doc.Delete(temp.Id);

                    templateView.Name = "DiffTest_PlanTemplate_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    templateView.Scale = 48;
                    templateView.DetailLevel = ViewDetailLevel.Coarse;
                    templateView.DisplayStyle = DisplayStyle.HLR;
                });

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(new Element[] { templateView! }, doc, isTemplate: true).ToList();
                Assert.AreEqual(1, extracted.Count);
                var viewModel = (ViewModel)extracted[0];

                // 1. Unmodified ViewModel must report zero drift
                var cleanDiffs = engine.Analyze(new ObjectModel[] { viewModel }, doc).ToList();
                Assert.IsEmpty(cleanDiffs, "Unmodified ViewTemplate should report zero diff clusters.");

                // 2. Mutate View-specific properties, graphic overrides, and PlanSettings capability bag
                viewModel.Scale = 96;
                viewModel.DetailLevel = new EnumModel(typeof(ViewDetailLevel), ViewDetailLevel.Fine);
                viewModel.DisplayStyle = new EnumModel(typeof(DisplayStyle), DisplayStyle.ShadingWithEdges);
                viewModel.CategoryGraphicOverrides = new List<CategoryGraphicOverridesModel>
                {
                    new CategoryGraphicOverridesModel
                    {
                        Category = new CategoryIdModel { Id = (long)BuiltInCategory.OST_Walls, Name = "Walls" },
                        IsHidden = true
                    }
                };
                viewModel.PlanSettings ??= new PlanSettingsModel();
                viewModel.PlanSettings.ViewRange ??= new PlanViewRangeModel();
                viewModel.PlanSettings.ViewRange.CutPlaneOffset += 1.5;

                var driftDiffs = engine.Analyze(new ObjectModel[] { viewModel }, doc).ToList();
                Assert.AreEqual(1, driftDiffs.Count, "Mutated ViewTemplate should produce 1 diff cluster.");
                var resolutions = driftDiffs[0].TypeMappings[0].ParameterResolutions;

                Assert.IsTrue(resolutions.Any(r => r.PropertyKind == DiffPropertyKind.ViewScale), "Expected ViewScale diff.");
                Assert.IsTrue(resolutions.Any(r => r.PropertyKind == DiffPropertyKind.ViewDetailLevel), "Expected ViewDetailLevel diff.");
                Assert.IsTrue(resolutions.Any(r => r.PropertyKind == DiffPropertyKind.ViewDisplayStyle), "Expected ViewDisplayStyle diff.");
                Assert.IsTrue(resolutions.Any(r => r.PropertyKind == DiffPropertyKind.ViewCategoryGraphicOverrides), "Expected ViewCategoryGraphicOverrides diff.");
                Assert.IsTrue(resolutions.Any(r => r.PropertyKind == DiffPropertyKind.ViewPlanSettings), "Expected ViewPlanSettings diff.");
                Assert.AreEqual(1, resolutions.Count(r => r.ParameterName == "View Scale"), "View Scale must not be duplicated between Parameters and typed ViewScale.");
            });
        }
    }
}

