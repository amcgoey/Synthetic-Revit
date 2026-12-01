using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.RevitDOM.Models;
using SyntheticTests.Fixtures;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class StandardsSourceTreeViewModelTests
    {
        [Test]
        public void LoadFileSource_LoadsLegacy26BucketJsonFixtureIntoHierarchy()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"legacy_26_bucket_{Guid.NewGuid():N}.json");
            try
            {
                string json = @"{
                    ""FillRegionTypes"": { ""Region_Cross"": { ""Name"": ""Region_Cross"" } },
                    ""GridTypes"": { ""Grid_1"": { ""Name"": ""Grid_1"" } },
                    ""LevelTypes"": { ""Level_1"": { ""Name"": ""Level_1"" } },
                    ""CurtainSystemTypes"": { ""Curtain_5x10"": { ""Name"": ""Curtain_5x10"" } },
                    ""MullionTypes"": { ""Mullion_Rect"": { ""Name"": ""Mullion_Rect"" } },
                    ""FasciaTypes"": { ""Fascia_Flat"": { ""Name"": ""Fascia_Flat"" } },
                    ""GutterTypes"": { ""Gutter_Bevel"": { ""Name"": ""Gutter_Bevel"" } },
                    ""ViewFamilyTypes"": { ""VFT_FloorPlan"": { ""Name"": ""VFT_FloorPlan"" } },
                    ""Materials"": { ""Concrete"": { ""Name"": ""Concrete"" } },
                    ""ElementTypes"": { ""LegacyLabel"": { ""Class"": ""Autodesk.Revit.DB.TextElementType"", ""Name"": ""LegacyLabel"" } }
                }";
                File.WriteAllText(tempFile, json);

                var treeVm = new StandardsSourceTreeViewModel(new FakeFileDialogService());
                treeVm.LoadFileSource(tempFile, "Legacy Source Fixture");

                Assert.AreEqual(1, treeVm.AvailableSources.Count);
                var source = treeVm.AvailableSources[0];
                Assert.AreEqual("Legacy Source Fixture", source.DisplayName);
                Assert.IsFalse(source.IsRevitSource);

                var groupNames = source.SourceHierarchy.Select(g => g.Name).ToList();
                Assert.IsTrue(groupNames.Contains("Annotations"));
                Assert.IsTrue(groupNames.Contains("System Types"));
                Assert.IsTrue(groupNames.Contains("Views"));
                Assert.IsTrue(groupNames.Contains("Materials & Assets"));

                var annotationsClasses = source.SourceHierarchy.First(g => g.Name == "Annotations").Children.Select(c => c.Name).ToList();
                Assert.IsTrue(annotationsClasses.Contains("Filled Region Types"));
                Assert.IsTrue(annotationsClasses.Contains("Grid Types"));
                Assert.IsTrue(annotationsClasses.Contains("Level Types"));
                Assert.IsTrue(annotationsClasses.Contains("Label Types"));
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        }

        [Test]
        public void SearchText_FiltersHierarchyAndExpandsMatchingParents_AndRestoresWhenCleared()
        {
            var treeVm = new StandardsSourceTreeViewModel(new FakeFileDialogService());
            var source = new ProjectStandardsSourceViewModel { DisplayName = "Model A" };
            var matGroup = new StandardGroupModel { Name = "Materials & Assets", IsExpanded = true };
            var matClass = new StandardClassModel { Name = "Materials", Parent = matGroup };
            var oak = new StandardElementModel(new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Oak Wood" }) { Parent = matClass };
            var steel = new StandardElementModel(new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Structural Steel" }) { Parent = matClass };
            matClass.Children.Add(oak);
            matClass.Children.Add(steel);
            matGroup.Children.Add(matClass);
            source.SourceHierarchy.Add(matGroup);
            treeVm.AvailableSources.Add(source);

            treeVm.SearchText = "Oak";

            Assert.IsTrue(matGroup.IsVisible);
            Assert.IsTrue(matClass.IsVisible);
            Assert.IsTrue(matClass.IsExpanded);
            Assert.IsTrue(oak.IsVisible);
            Assert.IsFalse(steel.IsVisible);

            treeVm.SearchText = string.Empty;

            Assert.IsTrue(steel.IsVisible);
            Assert.IsFalse(matClass.IsExpanded);
            Assert.IsTrue(matGroup.IsExpanded);
        }

        [Test]
        public void CloseSourceCommand_ProtectsDefaultFirmStandard_AndClosesUserSources()
        {
            var treeVm = new StandardsSourceTreeViewModel(new FakeFileDialogService());
            var firmSource = new ProjectStandardsSourceViewModel { DisplayName = "Default Firm Standard" };
            var userSource = new ProjectStandardsSourceViewModel { DisplayName = "Project A" };
            treeVm.AvailableSources.Add(firmSource);
            treeVm.AvailableSources.Add(userSource);
            treeVm.SelectedSource = userSource;

            Assert.IsFalse(treeVm.CloseSourceCommand.CanExecute(firmSource));
            Assert.IsTrue(treeVm.CloseSourceCommand.CanExecute(userSource));

            treeVm.CloseSourceCommand.Execute(userSource);

            Assert.AreEqual(1, treeVm.AvailableSources.Count);
            Assert.AreSame(firmSource, treeVm.SelectedSource);
        }

        [Test]
        public async Task ExecuteAddRevitModelAsync_ExtractsSelectedDocuments_AndDisplaysSkippedWarnings()
        {
            var adapter = new FakeStandardsManagementAdapter();
            adapter.OpenDocuments.Add(new RevitDocumentDescriptor { DocumentKey = "doc-1", Title = "Arch.rvt", PathName = @"C:\Arch.rvt", IsActive = true });
            adapter.ElementsByDocumentKey["doc-1"] = new[]
            {
                new MaterialModel { Class = "Autodesk.Revit.DB.Material", Name = "Concrete" }
            };
            adapter.ActiveDocument = new ActiveDocumentContext { DocumentKey = "doc-1", HasActiveDocument = true };

            var dialogService = new FakeStandardsDialogService
            {
                DocumentPickerResult = true,
                ConfigureDocumentPicker = picker =>
                {
                    picker.OpenDocuments[0].IsSelected = true;
                    picker.ScanFamilies = true;
                    picker.IncludeNestedFamilies = true;
                }
            };
            var promptService = new FakeUserPromptService();
            var dispatcher = new SynchronousRevitDispatcher<IStandardsManagementAdapter>(adapter);

            ActiveDocumentContext? updatedContext = null;
            var treeVm = new StandardsSourceTreeViewModel(
                new FakeFileDialogService(),
                dialogService,
                promptService,
                dispatcher,
                onActiveDocumentContextUpdated: ctx => updatedContext = ctx);

            adapter.ExtractStandardsHandler = (req, ct, _) => new StandardsExtractionOutcome
            {
                Sources = new[]
                {
                    new StandardsExtractedSource
                    {
                        DocumentKey = "doc-1",
                        DisplayName = "Arch.rvt",
                        SourcePath = @"C:\Arch.rvt",
                        Elements = adapter.ElementsByDocumentKey["doc-1"]
                    }
                },
                SkippedDocumentWarnings = new[] { "Document 'doc-closed' was closed." },
                ActiveDocument = adapter.ActiveDocument
            };

            await treeVm.ExecuteAddRevitModelAsync();

            Assert.AreEqual(1, adapter.GetOpenDocumentsCallCount);
            Assert.AreEqual(1, dialogService.ShownDocumentPickers.Count);
            Assert.AreEqual(1, treeVm.AvailableSources.Count);
            Assert.AreEqual("Arch.rvt", treeVm.AvailableSources[0].DisplayName);
            Assert.IsTrue(treeVm.AvailableSources[0].IsRevitSource);
            Assert.AreSame(treeVm.AvailableSources[0], treeVm.SelectedSource);
            Assert.IsNotNull(updatedContext);
            Assert.AreEqual("doc-1", updatedContext!.DocumentKey);
            Assert.AreEqual(1, promptService.ShownMessages.Count);
            Assert.IsTrue(promptService.ShownMessages[0].Contains("doc-closed"));
        }

        [Test]
        public async Task ExecuteAddRevitModelAsync_WhenDialogCancelled_DoesNotCallExtractStandards()
        {
            var adapter = new FakeStandardsManagementAdapter();
            adapter.OpenDocuments.Add(new RevitDocumentDescriptor { DocumentKey = "doc-1", Title = "Arch.rvt" });
            var dialogService = new FakeStandardsDialogService { DocumentPickerResult = false };
            var dispatcher = new SynchronousRevitDispatcher<IStandardsManagementAdapter>(adapter);

            var treeVm = new StandardsSourceTreeViewModel(
                new FakeFileDialogService(),
                dialogService,
                new FakeUserPromptService(),
                dispatcher);

            await treeVm.ExecuteAddRevitModelAsync();

            Assert.AreEqual(1, adapter.GetOpenDocumentsCallCount);
            Assert.AreEqual(0, adapter.ExecutedExtractionRequests.Count);
            Assert.AreEqual(0, treeVm.AvailableSources.Count);
        }
    }
}
