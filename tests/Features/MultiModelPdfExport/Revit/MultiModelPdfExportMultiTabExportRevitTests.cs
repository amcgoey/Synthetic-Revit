using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.MultiModelPdfExport.Adapters;
using Synthetic.Features.MultiModelPdfExport.Models;
using Synthetic.Features.MultiModelPdfExport.Services;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.MultiModelPdfExport
{
    /// <summary>
    /// Live Revit isolated-document tests for multi-tab PDF export, custom naming-rule remapping,
    /// missing-parameter fallback warnings, and fault isolation via <see cref="RevitMultiModelPdfExportAdapter"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class MultiModelPdfExportMultiTabExportRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ExportDocument_MultiTabCombinedAndSeparate_RemapsCustomNamingRule_WarnsOnMissingParam_AndNeverClosesOpenTabs()
        {
            string previousSharedParamFile = App.SharedParametersFilename;
            string sharedParamPath = Path.Combine(CurrentTestTempDirectory, "TestSharedParams.txt");
            File.WriteAllText(sharedParamPath, string.Empty, Encoding.UTF8);

            try
            {
                App.SharedParametersFilename = sharedParamPath;
                DefinitionFile defFile = App.OpenSharedParameterFile();
                DefinitionGroup defGroup = defFile.Groups.Create("MultiModelPdfTests");

                Guid guidPrimary = Guid.NewGuid();
                Guid guidAltSameName = Guid.NewGuid();
                Guid guidDummy = Guid.NewGuid();

                var extDefPrimary = (ExternalDefinition)defGroup.Definitions.Create(
                    new ExternalDefinitionCreationOptions("SynPdfTag", SpecTypeId.String.Text) { GUID = guidPrimary });
                // Create a second group for the alternate-GUID parameter with the same Name.
                DefinitionGroup altGroup = defFile.Groups.Create("MultiModelPdfTestsAlt");
                var extDefSameNameDiffGuid = (ExternalDefinition)altGroup.Definitions.Create(
                    new ExternalDefinitionCreationOptions("SynPdfTag", SpecTypeId.String.Text) { GUID = guidAltSameName });
                var extDefDummy = (ExternalDefinition)altGroup.Definitions.Create(
                    new ExternalDefinitionCreationOptions("SynOffsetDummy", SpecTypeId.String.Text) { GUID = guidDummy });

                // 1. Active Doc: has SynPdfTag (guidPrimary) + ExportPDFSettings "SynCustomNamingSetup"
                Document activeDoc = OpenIsolatedTestTemplateCopy();
                MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(activeDoc, "ACT-101", "ACTIVE SHEET", "Tab Set");
                SharedParameterElement activeParam = BindSheetSharedParamAndSetValue(activeDoc, extDefPrimary, "ACT-101", "ACTVAL");
                SeedCustomNamingPdfSetup(activeDoc, "SynCustomNamingSetup", activeParam.Id);
                string dirActive = Path.Combine(CurrentTestTempDirectory, "ProjActive");
                Directory.CreateDirectory(dirActive);
                activeDoc.SaveAs(Path.Combine(dirActive, "SameTitle.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

                // 2. Open Tab (GUID Match): binds dummy first so ElementId differs from activeDoc, then extDefPrimary (same GUID)
                Document guidTab = OpenIsolatedTestTemplateCopy();
                MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(guidTab, "GM-101", "GUID SHEET", "Tab Set");
                BindSheetSharedParamAndSetValue(guidTab, extDefDummy, "GM-101", "IGNORED");
                SharedParameterElement guidTabParam = BindSheetSharedParamAndSetValue(guidTab, extDefPrimary, "GM-101", "GUIDREMAPPED");
                Assert.AreNotEqual(activeParam.Id, guidTabParam.Id, "Test requires distinct ElementId across documents to verify real remapping.");
                string dirGuid = Path.Combine(CurrentTestTempDirectory, "ProjGuid");
                Directory.CreateDirectory(dirGuid);
                guidTab.SaveAs(Path.Combine(dirGuid, "SameTitle.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

                // 3. Open Tab (Name Match fallback): binds extDefSameNameDiffGuid (different GUID, same Definition.Name "SynPdfTag")
                Document nameTab = OpenIsolatedTestTemplateCopy();
                MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(nameTab, "NM-101", "NAME SHEET", "Tab Set");
                BindSheetSharedParamAndSetValue(nameTab, extDefSameNameDiffGuid, "NM-101", "NAMEREMAPPED");
                string dirName = Path.Combine(CurrentTestTempDirectory, "ProjName");
                Directory.CreateDirectory(dirName);
                nameTab.SaveAs(Path.Combine(dirName, "NameMatchDoc.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

                // 4. Open Tab (Missing Parameter): lacks SynPdfTag completely -> must fall back cleanly to default naming rule + warning
                Document missingTab = OpenIsolatedTestTemplateCopy();
                MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(missingTab, "MS-101", "MISSING FALLBACK SHEET", "Tab Set");
                string dirMissing = Path.Combine(CurrentTestTempDirectory, "ProjMissing");
                Directory.CreateDirectory(dirMissing);
                missingTab.SaveAs(Path.Combine(dirMissing, "MissingParamDoc.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

                int openDocsBeforeExport = App.Documents.Size;
                var adapter = new RevitMultiModelPdfExportAdapter(activeDoc, UiApp);
                MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();

                MultiModelPdfDocumentSnapshot activeSnap = snapshot.Documents.Single(d => d.Origin == MultiModelPdfDocumentOrigin.Active);
                MultiModelPdfDocumentSnapshot guidSnap = snapshot.Documents.Single(d => string.Equals(d.DisplayPath, guidTab.PathName, StringComparison.OrdinalIgnoreCase));
                MultiModelPdfDocumentSnapshot nameSnap = snapshot.Documents.Single(d => string.Equals(d.DisplayPath, nameTab.PathName, StringComparison.OrdinalIgnoreCase));
                MultiModelPdfDocumentSnapshot missingSnap = snapshot.Documents.Single(d => string.Equals(d.DisplayPath, missingTab.PathName, StringComparison.OrdinalIgnoreCase));

                IReadOnlyDictionary<string, MultiModelPdfResolvedToken> tokens = MultiModelPdfPathHelper.ResolveOutputTokens(
                    new[]
                    {
                        new MultiModelPdfTokenCandidate(activeSnap.DocumentKey, activeSnap.DocumentTitle, activeSnap.Origin),
                        new MultiModelPdfTokenCandidate(guidSnap.DocumentKey, guidSnap.DocumentTitle, guidSnap.Origin),
                        new MultiModelPdfTokenCandidate(nameSnap.DocumentKey, nameSnap.DocumentTitle, nameSnap.Origin),
                        new MultiModelPdfTokenCandidate(missingSnap.DocumentKey, missingSnap.DocumentTitle, missingSnap.Origin)
                    });

                Assert.AreEqual("SameTitle", tokens[activeSnap.DocumentKey].FinalToken);
                Assert.AreEqual("SameTitle_2", tokens[guidSnap.DocumentKey].FinalToken);

                // Separate mode batch across all 4 open tabs
                string separateOut = Path.Combine(CurrentTestTempDirectory, "MultiTabSeparateOut");
                var separateJobs = new[]
                {
                    MultiModelPdfExportRevitTestHelper.CreateJob(activeSnap, "Tab Set", "SynCustomNamingSetup", MultiModelPdfFileMode.SeparatePerViewSheet, separateOut, tokens[activeSnap.DocumentKey].FinalToken),
                    MultiModelPdfExportRevitTestHelper.CreateJob(guidSnap, "Tab Set", "SynCustomNamingSetup", MultiModelPdfFileMode.SeparatePerViewSheet, separateOut, tokens[guidSnap.DocumentKey].FinalToken),
                    MultiModelPdfExportRevitTestHelper.CreateJob(nameSnap, "Tab Set", "SynCustomNamingSetup", MultiModelPdfFileMode.SeparatePerViewSheet, separateOut, tokens[nameSnap.DocumentKey].FinalToken),
                    MultiModelPdfExportRevitTestHelper.CreateJob(missingSnap, "Tab Set", "SynCustomNamingSetup", MultiModelPdfFileMode.SeparatePerViewSheet, separateOut, tokens[missingSnap.DocumentKey].FinalToken)
                };

                var pipeline = new MultiModelPdfExportPipeline(adapter);
                MultiModelPdfRunSummary separateSummary = pipeline.Execute(
                    new MultiModelPdfRunRequest(separateJobs, separateOut, "SynCustomNamingSetup", MultiModelPdfFileMode.SeparatePerViewSheet));

                Assert.IsTrue(separateSummary.FailedDocumentCount == 0, string.Join(" | ", separateSummary.Errors));
                Assert.AreEqual(4, separateSummary.CompletedDocumentCount);
                Assert.AreEqual(4, separateSummary.GeneratedCount);

                MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(separateOut, "SameTitle", "ACT-101_ACTVAL.pdf"));
                MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(separateOut, "SameTitle_2", "GM-101_GUIDREMAPPED.pdf"));
                MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(separateOut, "NameMatchDoc", "NM-101_NAMEREMAPPED.pdf"));

                string missingPdf = separateSummary.DocumentOutcomes.Single(o => o.DocumentKey == missingSnap.DocumentKey).GeneratedFilePaths.Single();
                MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(missingPdf);
                Assert.AreEqual(
                    "Sheet-MISSING FALLBACK SHEET.pdf",
                    Path.GetFileName(missingPdf),
                    "Expected fallback default naming rule to match Revit's built-in Separate-mode naming rule.");

                Assert.AreEqual(1, separateSummary.Warnings.Count, "Expected exactly one missing-parameter fallback warning (only MissingParamDoc).");
                StringAssert.Contains("MissingParamDoc", separateSummary.Warnings[0]);
                StringAssert.Contains("SynPdfTag", separateSummary.Warnings[0]);
                StringAssert.Contains("default", separateSummary.Warnings[0].ToLowerInvariant());

                // Combined mode across colliding titles (Active + OpenStandalone)
                string combinedOut = Path.Combine(CurrentTestTempDirectory, "MultiTabCombinedOut");
                var combinedJobs = new[]
                {
                    MultiModelPdfExportRevitTestHelper.CreateJob(activeSnap, "Tab Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, combinedOut, tokens[activeSnap.DocumentKey].FinalToken),
                    MultiModelPdfExportRevitTestHelper.CreateJob(guidSnap, "Tab Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, combinedOut, tokens[guidSnap.DocumentKey].FinalToken)
                };
                MultiModelPdfRunSummary combinedSummary = pipeline.Execute(
                    new MultiModelPdfRunRequest(combinedJobs, combinedOut, MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument));

                Assert.AreEqual(2, combinedSummary.CompletedDocumentCount);
                Assert.AreEqual(0, combinedSummary.FailedDocumentCount);
                MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(combinedOut, "SameTitle.pdf"));
                MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(combinedOut, "SameTitle_2.pdf"));

                // Zero accidental closure of pre-existing open standalone tabs
                Assert.AreEqual(openDocsBeforeExport, App.Documents.Size, "Open standalone tabs must NEVER be closed by Multi-Model PDF Export.");
                Assert.IsTrue(activeDoc.IsValidObject && !activeDoc.IsModified);
                Assert.IsTrue(guidTab.IsValidObject && !guidTab.IsModified);
                Assert.IsTrue(nameTab.IsValidObject && !nameTab.IsModified);
                Assert.IsTrue(missingTab.IsValidObject && !missingTab.IsModified);
            }
            finally
            {
                App.SharedParametersFilename = previousSharedParamFile ?? string.Empty;
            }
        }

        [Test]
        public void ExportDocument_MultiTabFaultIsolation_ContinuesWhenLockedPdfOrMissingPrintSetOccurs()
        {
            Document activeDoc = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(activeDoc, "A-101", "ACTIVE", "Batch Set");
            activeDoc.SaveAs(GetTempFilePath("FaultActive.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

            Document missingSetTab = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(missingSetTab, "B-101", "OTHER", "Different Set");
            missingSetTab.SaveAs(GetTempFilePath("FaultMissingSet.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

            Document lockedTab = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(lockedTab, "C-101", "LOCKED", "Batch Set");
            lockedTab.SaveAs(GetTempFilePath("FaultLocked.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

            Document healthyTab = OpenIsolatedTestTemplateCopy();
            MultiModelPdfExportRevitTestHelper.SeedSimpleSheetAndSet(healthyTab, "D-101", "HEALTHY", "Batch Set");
            healthyTab.SaveAs(GetTempFilePath("FaultHealthy.rvt"), new SaveAsOptions { OverwriteExistingFile = true });

            int docsBefore = App.Documents.Size;
            var adapter = new RevitMultiModelPdfExportAdapter(activeDoc, UiApp);
            MultiModelPdfSessionSnapshot snapshot = adapter.CaptureSessionSnapshot();

            string outFolder = Path.Combine(CurrentTestTempDirectory, "FaultOut");
            Directory.CreateDirectory(outFolder);

            string lockedPdfPath = Path.Combine(outFolder, "FaultLocked.pdf");
            byte[] sentinelBytes = Encoding.ASCII.GetBytes("%PDF-1.4 SENTINEL-TAB-LOCKED\n");
            File.WriteAllBytes(lockedPdfPath, sentinelBytes);

            MultiModelPdfDocumentSnapshot activeSnap = snapshot.Documents.Single(d => d.DocumentTitle.StartsWith("FaultActive", StringComparison.OrdinalIgnoreCase));
            MultiModelPdfDocumentSnapshot missingSnap = snapshot.Documents.Single(d => d.DocumentTitle.StartsWith("FaultMissingSet", StringComparison.OrdinalIgnoreCase));
            MultiModelPdfDocumentSnapshot lockedSnap = snapshot.Documents.Single(d => d.DocumentTitle.StartsWith("FaultLocked", StringComparison.OrdinalIgnoreCase));
            MultiModelPdfDocumentSnapshot healthySnap = snapshot.Documents.Single(d => d.DocumentTitle.StartsWith("FaultHealthy", StringComparison.OrdinalIgnoreCase));

            var jobs = new[]
            {
                MultiModelPdfExportRevitTestHelper.CreateJob(activeSnap, "Batch Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outFolder, "FaultActive"),
                MultiModelPdfExportRevitTestHelper.CreateJob(missingSnap, "Batch Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outFolder, "FaultMissingSet"),
                MultiModelPdfExportRevitTestHelper.CreateJob(lockedSnap, "Batch Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outFolder, "FaultLocked"),
                MultiModelPdfExportRevitTestHelper.CreateJob(healthySnap, "Batch Set", MultiModelPdfSetupOption.DefaultSetupId, MultiModelPdfFileMode.CombinedPerDocument, outFolder, "FaultHealthy")
            };

            MultiModelPdfRunSummary summary;
            using (new FileStream(lockedPdfPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var pipeline = new MultiModelPdfExportPipeline(adapter);
                summary = pipeline.Execute(new MultiModelPdfRunRequest(
                    jobs,
                    outFolder,
                    MultiModelPdfSetupOption.DefaultSetupId,
                    MultiModelPdfFileMode.CombinedPerDocument));
            }

            Assert.AreEqual(2, summary.CompletedDocumentCount, "Healthy open tabs must finish even when sibling tabs fail.");
            Assert.AreEqual(2, summary.FailedDocumentCount);
            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(outFolder, "FaultActive.pdf"));
            MultiModelPdfExportRevitTestHelper.AssertPdfHeaderValid(Path.Combine(outFolder, "FaultHealthy.pdf"));
            CollectionAssert.AreEqual(sentinelBytes, File.ReadAllBytes(lockedPdfPath), "Locked target PDF must stay intact.");
            Assert.AreEqual(2, summary.Errors.Count);
            Assert.IsTrue(summary.Errors.Any(e => e.Contains("Batch Set")));
            Assert.AreEqual(docsBefore, App.Documents.Size, "Open tabs must remain open after fault-isolated export.");
        }

        private static SharedParameterElement BindSheetSharedParamAndSetValue(
            Document doc,
            ExternalDefinition definition,
            string sheetNumber,
            string value)
        {
            SharedParameterElement? sharedElem = null;
            doc.ExecuteTransaction("Bind Shared Parameter and Set Sheet Value", FailurePipelines.ObserveOnly(), () =>
            {
                CategorySet catSet = doc.Application.Create.NewCategorySet();
                Category sheetCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Sheets);
                catSet.Insert(sheetCat);
                InstanceBinding binding = doc.Application.Create.NewInstanceBinding(catSet);

#if REVIT2023 || REVIT2024
                bool bound = doc.ParameterBindings.Insert(definition, binding, BuiltInParameterGroup.PG_IDENTITY_DATA);
#else
                bool bound = doc.ParameterBindings.Insert(definition, binding, GroupTypeId.IdentityData);
#endif
                Assert.IsTrue(bound, $"Expected parameter binding for '{definition.Name}' to succeed.");

                ViewSheet sheet = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .First(s => string.Equals(s.SheetNumber, sheetNumber, StringComparison.Ordinal));
                Parameter? param = sheet.LookupParameter(definition.Name);
                Assert.IsNotNull(param, $"Expected sheet '{sheetNumber}' to expose bound parameter '{definition.Name}'.");
                Assert.IsTrue(param!.Set(value), $"Failed to set '{definition.Name}' on sheet '{sheetNumber}'.");

                sharedElem = SharedParameterElement.Lookup(doc, definition.GUID);
                Assert.IsNotNull(sharedElem, $"Expected SharedParameterElement for '{definition.Name}' ({definition.GUID}).");
            });

            return sharedElem!;
        }

        private static void SeedCustomNamingPdfSetup(Document doc, string setupName, ElementId customParamId)
        {
            doc.ExecuteTransaction("Seed Custom Naming PDF Setup", FailurePipelines.ObserveOnly(), () =>
            {
                TableCellCombinedParameterData sheetNumEntry = TableCellCombinedParameterData.Create();
                sheetNumEntry.ParamId = new ElementId(BuiltInParameter.SHEET_NUMBER);
                sheetNumEntry.CategoryId = new ElementId(BuiltInCategory.OST_Sheets);
                sheetNumEntry.Separator = "_";

                TableCellCombinedParameterData customEntry = TableCellCombinedParameterData.Create();
                customEntry.ParamId = customParamId;
                customEntry.CategoryId = new ElementId(BuiltInCategory.OST_Sheets);
                customEntry.Separator = string.Empty;

                var rule = new List<TableCellCombinedParameterData> { sheetNumEntry, customEntry };
                Assert.IsTrue(PDFExportOptions.IsValidNamingRule(rule), "Custom naming rule should be valid.");

                var opts = new PDFExportOptions
                {
                    PaperFormat = ExportPaperFormat.Default,
                    Combine = false
                };
                opts.SetNamingRule(rule);
                ExportPDFSettings.Create(doc, setupName, opts);
            });
        }
    }
}
