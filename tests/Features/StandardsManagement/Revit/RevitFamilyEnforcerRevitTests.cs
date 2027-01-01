using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class RevitFamilyEnforcerRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void Enforce_EditsSavesTempRfaReloadsAndClosesFamilyDoc_LeavingDocumentCountInvariant()
        {
            Document projDoc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            var families = new FilteredElementCollector(projDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.IsEditable)
                .ToList();
            Assert.IsNotEmpty(families, "Test template must contain at least one editable family.");

            var fakeEngine = new StubFamilySerializationEngine();
            var enforcer = new RevitFamilyEnforcer(fakeEngine);
            var report = new FailureProcessingReport();
            var dbResults = new List<SerializationResultModel>();

            var options = new StandardsExecutionOptions
            {
                ProcessFamilies = true,
                PurgeUnusedStyleTypes = false,
                CategoryFilter = "Title Blocks Only"
            };

            string beforeTempSnapshot = string.Join("|", Directory.GetDirectories(Path.GetTempPath(), "SyntheticFamilyEnforce_*"));

            enforcer.Enforce(projDoc, Array.Empty<ElementModel>(), options, (_, _, _) => { }, dbResults, CancellationToken.None, report);

            Assert.AreEqual(docsBefore, App.Documents.Size, "RevitFamilyEnforcer must close all opened family documents.");
            Assert.IsTrue(fakeEngine.CallCount >= 1, "ToRevit should be invoked for editable families.");
            Assert.IsNotNull(fakeEngine.LastFailuresPreprocessor, "DeleteAllWarningsRecorded preprocessor must be passed.");
            Assert.IsInstanceOf<CompositeFailuresPreprocessor>(fakeEngine.LastFailuresPreprocessor);
            Assert.IsTrue(((CompositeFailuresPreprocessor)fakeEngine.LastFailuresPreprocessor!).AllowBlanketSuppression);

            string afterTempSnapshot = string.Join("|", Directory.GetDirectories(Path.GetTempPath(), "SyntheticFamilyEnforce_*"));
            Assert.AreEqual(beforeTempSnapshot, afterTempSnapshot, "All temporary .rfa directories must be cleaned up.");
        }

        [Test]
        public void Enforce_EarlyCloseAndDispose_UnlocksSavedTempRfaSoDiskReloadPersistsMutation()
        {
            Document projDoc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            const string markerParamName = "SyntheticUnlockMarker";
            var fakeEngine = new StubFamilySerializationEngine();
            fakeEngine.ToRevitHandler = (_, famDoc, preprocessor) =>
            {
                famDoc.ExecuteTransaction("Add Unlock Marker Parameter", preprocessor!, () =>
                {
                    FamilyManager fm = famDoc.FamilyManager;
                    bool exists = fm.Parameters
                        .Cast<FamilyParameter>()
                        .Any(p => string.Equals(p.Definition.Name, markerParamName, StringComparison.Ordinal));
                    if (!exists)
                    {
#if REVIT2023
                        ForgeTypeId groupTypeId = ParameterUtils.GetParameterGroupTypeId(BuiltInParameterGroup.PG_IDENTITY_DATA);
#else
                        ForgeTypeId groupTypeId = GroupTypeId.IdentityData;
#endif
                        fm.AddParameter(markerParamName, groupTypeId, SpecTypeId.String.Text, isInstance: false);
                    }
                });

                return Array.Empty<SerializationResultModel>();
            };

            var enforcer = new RevitFamilyEnforcer(fakeEngine);
            var dbResults = new List<SerializationResultModel>();
            var options = new StandardsExecutionOptions
            {
                ProcessFamilies = true,
                PurgeUnusedStyleTypes = false,
                CategoryFilter = "Title Blocks Only"
            };

            string beforeTempSnapshot = string.Join("|", Directory.GetDirectories(Path.GetTempPath(), "SyntheticFamilyEnforce_*"));

            enforcer.Enforce(projDoc, Array.Empty<ElementModel>(), options, (_, _, _) => { }, dbResults, CancellationToken.None, new FailureProcessingReport());

            Assert.AreEqual(docsBefore, App.Documents.Size, "FamilyEditScope must close and dispose all family documents.");
            Assert.IsEmpty(dbResults.Where(r => !r.Success), "Disk reload after early CloseAndDispose must succeed without errors.");
            Assert.GreaterOrEqual(fakeEngine.CallCount, 1, "Expected at least one Title Block family to be updated.");

            List<Family> reloadedTitleBlocks = new FilteredElementCollector(projDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.IsEditable && f.FamilyCategory != null && f.FamilyCategory.IsBuiltInCategory(BuiltInCategory.OST_TitleBlocks))
                .ToList();
            Assert.IsNotEmpty(reloadedTitleBlocks);

            foreach (Family titleBlock in reloadedTitleBlocks)
            {
                ElementId? symbolId = titleBlock.GetFamilySymbolIds().FirstOrDefault();
                Assert.IsNotNull(symbolId, $"Title block '{titleBlock.Name}' must have at least one symbol.");
                FamilySymbol symbol = (FamilySymbol)projDoc.GetElement(symbolId!);
                Assert.IsNotNull(
                    symbol.LookupParameter(markerParamName),
                    $"Expected parameter '{markerParamName}' to be present after unlocking and reloading '{titleBlock.Name}' from disk.");
            }

            string afterTempSnapshot = string.Join("|", Directory.GetDirectories(Path.GetTempPath(), "SyntheticFamilyEnforce_*"));
            Assert.AreEqual(beforeTempSnapshot, afterTempSnapshot, "All temporary .rfa directories must be unlocked and deleted.");
        }

        [Test]
        public void Enforce_WithCategoryFilter_ProcessesOnlyMatchingFamilies()
        {
            Document projDoc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            var fakeEngine = new StubFamilySerializationEngine();
            var enforcer = new RevitFamilyEnforcer(fakeEngine);
            var dbResults = new List<SerializationResultModel>();
            var processedDetails = new List<string>();

            var options = new StandardsExecutionOptions
            {
                ProcessFamilies = true,
                CategoryFilter = "Title Blocks Only"
            };

            enforcer.Enforce(
                projDoc,
                Array.Empty<ElementModel>(),
                options,
                (_, detail, _) =>
                {
                    if (detail.Contains("Updating family"))
                    {
                        processedDetails.Add(detail);
                    }
                },
                dbResults,
                CancellationToken.None,
                new FailureProcessingReport());

            Assert.AreEqual(docsBefore, App.Documents.Size, "Document count must remain invariant.");

            int expectedTitleBlocks = new FilteredElementCollector(projDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.IsEditable && f.FamilyCategory != null)
                .Select(f => f.Name)
                .Distinct()
                .Count(name =>
                {
                    Family fam = new FilteredElementCollector(projDoc).OfClass(typeof(Family)).Cast<Family>().First(f => f.Name == name);
                    return fam.FamilyCategory.IsBuiltInCategory(BuiltInCategory.OST_TitleBlocks);
                });

            Assert.AreEqual(expectedTitleBlocks, processedDetails.Count, "Only Title Block families should be processed.");
        }

        [Test]
        public void Enforce_WhenOneFamilyFails_IsolatesFailureAndContinuesRemainingFamilies()
        {
            Document projDoc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            List<string> editableFamilyNames = new FilteredElementCollector(projDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.IsEditable)
                .Select(f => f.Name)
                .Distinct()
                .ToList();

            Assert.GreaterOrEqual(editableFamilyNames.Count, 2, "Test template must have at least 2 editable families to verify fault isolation.");

            var fakeEngine = new StubFamilySerializationEngine();
            int callIndex = 0;
            fakeEngine.ToRevitHandler = (models, famDoc, preprocessor) =>
            {
                callIndex++;
                if (callIndex == 1)
                {
                    throw new InvalidOperationException("Simulated first family failure.");
                }
                return Array.Empty<SerializationResultModel>();
            };

            var enforcer = new RevitFamilyEnforcer(fakeEngine);
            var dbResults = new List<SerializationResultModel>();
            var options = new StandardsExecutionOptions
            {
                ProcessFamilies = true,
                CategoryFilter = "Title Blocks Only"
            };

            enforcer.Enforce(projDoc, Array.Empty<ElementModel>(), options, (_, _, _) => { }, dbResults, CancellationToken.None, new FailureProcessingReport());

            Assert.AreEqual(docsBefore, App.Documents.Size, "Failed family must still close its family document without leaking.");
            Assert.GreaterOrEqual(fakeEngine.CallCount, 2, "Enforcer must continue processing remaining families after first failure.");
            Assert.IsTrue(dbResults.Any(r => !r.Success && r.Message != null && r.Message.Contains("Simulated first family failure.")),
                "Failure must be recorded in dbResults.");
        }

        [Test]
        public void Enforce_WhenCancelled_PropagatesOperationCanceledException_WithoutSwallowing()
        {
            Document projDoc = OpenIsolatedTestTemplateCopy();
            int docsBefore = App.Documents.Size;

            var fakeEngine = new StubFamilySerializationEngine();
            using var cts = new CancellationTokenSource();
            fakeEngine.ToRevitHandler = (_, _, _) =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            };

            var enforcer = new RevitFamilyEnforcer(fakeEngine);
            var dbResults = new List<SerializationResultModel>();
            var options = new StandardsExecutionOptions
            {
                ProcessFamilies = true,
                CategoryFilter = "Title Blocks Only"
            };

            Assert.Throws<OperationCanceledException>(() =>
                enforcer.Enforce(projDoc, Array.Empty<ElementModel>(), options, (_, _, _) => { }, dbResults, cts.Token, new FailureProcessingReport()));

            Assert.AreEqual(docsBefore, App.Documents.Size, "Cancelled family run must still close opened family documents.");
        }

        [Test]
        public void Enforce_WorksharedLocalCopy_ChecksOutFamilyWorksetsViaStrictHelperAndLeavesDocumentCountInvariant()
        {
            string centralDir = Path.Combine(CurrentTestTempDirectory, "EnforcerCentral");
            string localDir = Path.Combine(CurrentTestTempDirectory, "EnforcerLocal");
            Directory.CreateDirectory(centralDir);
            Directory.CreateDirectory(localDir);

            string centralPath = Path.Combine(centralDir, "EnforcerCentral.rvt");
            Document seedDoc = TrackDocument(OpenIsolatedTestTemplateCopy(targetFileName: "EnforcerSeed.rvt"));
            Assert.IsTrue(seedDoc.CanEnableWorksharing(), "Test template must support enabling worksharing.");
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

            string localPath = Path.Combine(localDir, "EnforcerLocal.rvt");
            WorksharingUtils.CreateNewLocal(
                ModelPathUtils.ConvertUserVisiblePathToModelPath(centralPath),
                ModelPathUtils.ConvertUserVisiblePathToModelPath(localPath));

            Document localDoc = TrackDocument(App.OpenDocumentFile(localPath));
            int docsBefore = App.Documents.Size;

            List<Family> titleBlocks = new FilteredElementCollector(localDoc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.IsEditable && f.FamilyCategory.IsBuiltInCategory(BuiltInCategory.OST_TitleBlocks))
                .ToList();
            Assert.IsNotEmpty(titleBlocks, "Precondition: test template must contain at least one editable Title Block family.");

            WorksetTable worksetTable = localDoc.GetWorksetTable();
            WorksetId targetWorksetId = titleBlocks[0].WorksetId;
            Workset? initialWorkset = worksetTable.GetWorkset(targetWorksetId);
            Assert.IsNotNull(initialWorkset);
            Assert.IsFalse(initialWorkset!.IsEditable, "Precondition: Title Block workset must start unowned in fresh local copy.");

            var fakeEngine = new StubFamilySerializationEngine();
            var enforcer = new RevitFamilyEnforcer(fakeEngine);
            var dbResults = new List<SerializationResultModel>();
            var options = new StandardsExecutionOptions
            {
                ProcessFamilies = true,
                PurgeUnusedStyleTypes = false,
                CategoryFilter = "Title Blocks Only"
            };

            enforcer.Enforce(localDoc, Array.Empty<ElementModel>(), options, (_, _, _) => { }, dbResults, CancellationToken.None, new FailureProcessingReport());

            Workset? afterWorkset = worksetTable.GetWorkset(targetWorksetId);
            Assert.IsNotNull(afterWorkset);
            Assert.IsTrue(afterWorkset!.IsEditable, "Strict CheckoutFamilyWorksets must acquire ownership of the Title Block workset.");
            Assert.IsTrue(fakeEngine.CallCount >= 1, "ToRevit should be invoked for Title Block families.");
            Assert.AreEqual(docsBefore, App.Documents.Size, "RevitFamilyEnforcer must close all opened family documents.");
        }

        private sealed class StubFamilySerializationEngine : IStandardSerializationEngine
        {
            public int CallCount { get; private set; }
            public IFailuresPreprocessor? LastFailuresPreprocessor { get; private set; }
            public Func<IEnumerable<ObjectModel>, Document, IFailuresPreprocessor?, IEnumerable<SerializationResultModel>>? ToRevitHandler { get; set; }

            public IEnumerable<ObjectModel> ByRevit(IEnumerable<Element> elements, Document doc, bool isTemplate, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
                => Array.Empty<ObjectModel>();

            public IEnumerable<DuplicateClusterModel> Analyze(IEnumerable<ObjectModel> models, Document doc, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
                => Array.Empty<DuplicateClusterModel>();

            public IEnumerable<SerializationResultModel> ToRevit(IEnumerable<ObjectModel> models, Document doc, IProgress<string>? progress = null, CancellationToken cancellationToken = default, IFailuresPreprocessor? failuresPreprocessor = null, RedirectionDetailLevel detailLevel = RedirectionDetailLevel.SummaryOnly)
            {
                CallCount++;
                LastFailuresPreprocessor = failuresPreprocessor;
                if (ToRevitHandler != null)
                {
                    return ToRevitHandler(models, doc, failuresPreprocessor);
                }
                return Array.Empty<SerializationResultModel>();
            }

            public ObjectModel? ExtractCategory(Category category, Document doc, bool isTemplate) => null;

            public IEnumerable<Element> GatherRootElements(Document doc, IReadOnlyCollection<string>? selectedGroupings = null, CancellationToken cancellationToken = default)
                => Array.Empty<Element>();
        }
    }
}
