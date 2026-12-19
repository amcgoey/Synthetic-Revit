using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [RevitAdapterTest]
    public class RevitStandardsManagementAdapterRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void GetOpenDocuments_ReturnsActiveDocumentDescriptorAndContext()
        {
            WithRolledBackDocument(doc =>
            {
                var adapter = new RevitStandardsManagementAdapter(null, doc);

                StandardsSessionSnapshot snapshot = adapter.GetOpenDocuments();

                Assert.IsNotNull(snapshot);
                Assert.AreEqual(1, snapshot.OpenDocuments.Count);
                RevitDocumentDescriptor descriptor = snapshot.OpenDocuments[0];
                Assert.IsFalse(string.IsNullOrWhiteSpace(descriptor.DocumentKey));
                Assert.AreEqual(doc.Title, descriptor.Title);
                Assert.IsTrue(descriptor.IsActive);
                Assert.IsTrue(snapshot.ActiveDocument.HasActiveDocument);
                Assert.AreEqual(descriptor.DocumentKey, snapshot.ActiveDocument.DocumentKey);
                Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.ActiveDocument.DefaultSaveFilePath));
            });
        }

        [Test]
        public void ExtractStandards_WhenGroupingsNull_ExtractsElementsAndClearsLiveReferences()
        {
            WithRolledBackDocument(doc =>
            {
                string materialName = "Synthetic_Adapter_Mat_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                doc.ExecuteTransaction("Create Test Material", FailurePipelines.ObserveOnly(), () =>
                {
                    Material.Create(doc, materialName);
                });

                var adapter = new RevitStandardsManagementAdapter(null, doc);
                StandardsSessionSnapshot session = adapter.GetOpenDocuments();
                string docKey = session.OpenDocuments[0].DocumentKey;

                StandardsExtractionOutcome outcome = adapter.ExtractStandards(new StandardsExtractionRequest
                {
                    DocumentKeys = new[] { docKey },
                    SelectedGroupings = null
                });

                Assert.AreEqual(1, outcome.Sources.Count);
                Assert.AreEqual(0, outcome.SkippedDocumentWarnings.Count);
                StandardsExtractedSource source = outcome.Sources[0];
                Assert.AreEqual(doc.Title, source.DisplayName);
                Assert.IsTrue(source.Elements.Any(e => e.Name == materialName));
                Assert.IsTrue(source.Elements.All(e => e.Element == null && e.Document == null));
            });
        }

        [Test]
        public void ExtractStandards_WhenSpecificGroupingSelected_ExtractsOnlySelectedClass()
        {
            WithRolledBackDocument(doc =>
            {
                string materialName = "Synthetic_Scoped_Mat_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                doc.ExecuteTransaction("Create Scoped Material", FailurePipelines.ObserveOnly(), () =>
                {
                    Material.Create(doc, materialName);
                });

                var adapter = new RevitStandardsManagementAdapter(null, doc);
                string docKey = adapter.GetOpenDocuments().OpenDocuments[0].DocumentKey;

                StandardsExtractionOutcome outcome = adapter.ExtractStandards(new StandardsExtractionRequest
                {
                    DocumentKeys = new[] { docKey },
                    SelectedGroupings = new[] { "Materials" }
                });

                Assert.AreEqual(1, outcome.Sources.Count);
                IReadOnlyList<ElementModel> elements = outcome.Sources[0].Elements;
                Assert.IsTrue(elements.Any(e => e.Name == materialName));
                Assert.IsFalse(elements.Any(e => e.Class == "Autodesk.Revit.DB.WallType"));
            });
        }

        [Test]
        public void ExtractStandards_WhenViewsOrViewTemplatesSelected_DistinguishesViewsFromTemplates()
        {
            WithRolledBackDocument(doc =>
            {
                var adapter = new RevitStandardsManagementAdapter(null, doc);
                string docKey = adapter.GetOpenDocuments().OpenDocuments[0].DocumentKey;

                StandardsExtractionOutcome viewsOutcome = adapter.ExtractStandards(new StandardsExtractionRequest
                {
                    DocumentKeys = new[] { docKey },
                    SelectedGroupings = new[] { "Views" }
                });

                Assert.AreEqual(1, viewsOutcome.Sources.Count);
                Assert.IsTrue(viewsOutcome.Sources[0].Elements.OfType<ViewModel>().All(v => !v.IsViewTemplate));

                StandardsExtractionOutcome templatesOutcome = adapter.ExtractStandards(new StandardsExtractionRequest
                {
                    DocumentKeys = new[] { docKey },
                    SelectedGroupings = new[] { "View Templates" }
                });

                Assert.AreEqual(1, templatesOutcome.Sources.Count);
                Assert.IsTrue(templatesOutcome.Sources[0].Elements.OfType<ViewModel>().All(v => v.IsViewTemplate));
            });
        }

        [Test]
        public void ExtractStandards_WithMissingDocumentKey_EmitsSkippedDocumentWarning()
        {
            WithRolledBackDocument(doc =>
            {
                var adapter = new RevitStandardsManagementAdapter(null, doc);
                string validDocKey = adapter.GetOpenDocuments().OpenDocuments[0].DocumentKey;

                StandardsExtractionOutcome outcome = adapter.ExtractStandards(new StandardsExtractionRequest
                {
                    DocumentKeys = new[] { validDocKey, "missing-closed-doc-key" },
                    SelectedGroupings = new[] { "Materials" }
                });

                Assert.AreEqual(1, outcome.Sources.Count);
                Assert.AreEqual(validDocKey, outcome.Sources[0].DocumentKey);
                Assert.AreEqual(1, outcome.SkippedDocumentWarnings.Count);
                Assert.IsTrue(outcome.SkippedDocumentWarnings[0].Contains("missing-closed-doc-key"));
            });
        }

        [Test]
        public void GetEditorCatalog_InProjectDocument_ReturnsMaterialsPatternsOverridesAndRequestedClasses()
        {
            WithRolledBackDocument(doc =>
            {
                string materialName = "Synthetic_Catalog_Mat_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                doc.ExecuteTransaction("Create Catalog Material", FailurePipelines.ObserveOnly(), () =>
                {
                    Material.Create(doc, materialName);
                });

                var adapter = new RevitStandardsManagementAdapter(null, doc);
                StandardsEditorCatalogSnapshot catalog = adapter.GetEditorCatalog(new[] { "Autodesk.Revit.DB.WallType" });

                Assert.IsTrue(catalog.ActiveDocument.HasActiveDocument);
                CollectionAssert.Contains(catalog.AvailableMaterials, materialName);
                Assert.IsTrue(catalog.AvailablePatterns.Count > 0, "Expected fill patterns in project catalog.");
                Assert.IsTrue(catalog.AvailableLinePatterns.Count > 0, "Expected line patterns in project catalog.");
                Assert.IsTrue(catalog.DefaultCategoryOverrides.Count > 0, "Expected UI-visible category overrides in project catalog.");
                Assert.IsTrue(catalog.ElementReferenceNamesByClass.ContainsKey("Autodesk.Revit.DB.WallType"));
                Assert.IsTrue(catalog.ElementReferenceNamesByClass["Autodesk.Revit.DB.WallType"].Count > 0);
            });
        }

        [Test]
        public void AnalyzeDiff_WhenMutatedModelPassed_ReturnsDiffClustersAndActiveDocumentContext()
        {
            WithRolledBackDocument(doc =>
            {
                TextNoteType? textNoteType = new FilteredElementCollector(doc)
                    .OfClass(typeof(TextNoteType))
                    .Cast<TextNoteType>()
                    .FirstOrDefault();
                Assert.IsNotNull(textNoteType, "Test template must contain at least one TextNoteType.");

                var model = (ElementTypeModel)textNoteType!.ToModel(true);
                ParameterModel? writableParam = model.Parameters?.FirstOrDefault(p => !p.IsReadOnly);
                Assert.IsNotNull(writableParam, "TextNoteType must expose a writable parameter.");

                writableParam!.Value = writableParam.ParameterId.StorageType == "Double" || writableParam.ParameterId.StorageType == "Integer"
                    ? "999"
                    : (writableParam.Value ?? string.Empty) + "_AdapterDiffMutated";

                var adapter = new RevitStandardsManagementAdapter(null, doc);
                StandardsDiffOutcome outcome = adapter.AnalyzeDiff(new ObjectModel[] { model });

                Assert.IsNotNull(outcome);
                Assert.IsTrue(outcome.ActiveDocument.HasActiveDocument);
                Assert.IsTrue(outcome.Clusters.Count > 0, "Expected diff clusters for mutated TextNoteType.");
            });
        }

        [Test]
        public void AnalyzeDiff_WhenNoActiveDocument_ReturnsEmptyOutcome()
        {
            var adapter = new RevitStandardsManagementAdapter(null, null);
            var model = new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Oak" };

            StandardsDiffOutcome outcome = adapter.AnalyzeDiff(new ObjectModel[] { model });

            Assert.IsNotNull(outcome);
            Assert.IsFalse(outcome.ActiveDocument.HasActiveDocument);
            Assert.AreEqual(0, outcome.Clusters.Count);
        }

        [Test]
        public void ExecuteStandardsPlan_EnforcesDatabasePhase1Only_AndPopulatesActiveDocumentContext()
        {
            WithRolledBackDocument(doc =>
            {
                string matName = "AdapterPlanMat_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                var materialModel = new MaterialModel
                {
                    Name = matName,
                    Class = "Autodesk.Revit.DB.Material"
                };

                var itemKey = Guid.NewGuid();
                var request = new StandardsExecutionRequest
                {
                    Items = new[]
                    {
                        new StandardsExecutionItem(materialModel)
                        {
                            ItemKey = itemKey,
                            WillEnforce = true,
                            WillSave = true
                        }
                    },
                    Options = new StandardsExecutionOptions
                    {
                        WriteRevitDatabase = true,
                        SaveLocalFiles = true,
                        StandardsFilePath = @"C:\ShouldNotBeWrittenByAdapter\standards.json",
                        UseTransactionGroup = true
                    }
                };

                var adapter = new RevitStandardsManagementAdapter(null, doc);
                StandardsExecutionResult result = adapter.ExecuteStandardsPlan(request);

                Assert.IsTrue(result.Success);
                Assert.IsTrue(result.ActiveDocument.HasActiveDocument);
                Assert.AreEqual(1, result.Items.Count);
                Assert.AreEqual(itemKey, result.Items[0].ItemKey);
                Assert.IsTrue(result.RawResults.All(r => r.OperationTarget != StandardsPipelineConstants.TargetFile),
                    "Adapter Phase 1 must never execute Phase 2 file I/O.");

                Material? created = new FilteredElementCollector(doc)
                    .OfClass(typeof(Material))
                    .Cast<Material>()
                    .FirstOrDefault(m => m.Name == matName);
                Assert.IsNotNull(created, "ExecuteStandardsPlan should create the material in Revit.");
            });
        }
    }

    [TestFixture]
    [RevitIsolatedDocTest]
    public class RevitStandardsManagementAdapterIsolatedDocRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void GetEditorCatalog_InFamilyDocument_ReturnsCatalogSnapshot()
        {
            Document projDoc = OpenIsolatedTestTemplateCopy();
            Family? family = new FilteredElementCollector(projDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable);
            Assert.IsNotNull(family, "Test template must contain at least one editable family.");

            Document familyDoc = TrackDocument(projDoc.EditFamily(family!));
            var adapter = new RevitStandardsManagementAdapter(null, familyDoc);

            StandardsEditorCatalogSnapshot catalog = adapter.GetEditorCatalog();

            Assert.IsTrue(catalog.ActiveDocument.HasActiveDocument);
            Assert.IsTrue(catalog.AvailableMaterials.Count > 0, "Expected materials in family catalog.");
            Assert.IsTrue(catalog.AvailablePatterns.Count > 0, "Expected fill patterns in family catalog.");
            Assert.IsTrue(catalog.DefaultCategoryOverrides.Count > 0, "Expected category overrides in family catalog.");
        }
    }
}
