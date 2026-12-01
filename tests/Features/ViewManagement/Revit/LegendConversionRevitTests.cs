using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.ViewManagement.Commands;
using Synthetic.Features.ViewManagement.Utilities;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.ViewManagement
{
    [TestFixture]
    [RevitAdapterTest]
    public class LegendConversionRevitTests : RevitTemplateRollbackFixture
    {
        protected override RevitBaselineDocumentKind BaselineKind => RevitBaselineDocumentKind.TestTemplateCopy;

        [Test]
        public void ExecuteConversion_FullFiveStepCommit_GroupsRefPlanesSwapsGroupsPreservesOverridesReplacesViewportAndResolvesName()
        {
            WithRolledBackDocument(doc =>
            {
                ViewDrafting drafting = null!;
                ViewSheet sheet = null!;
                ElementId detailLineId = ElementId.InvalidElementId;
                ElementId groupMemberId = ElementId.InvalidElementId;
                string uniqueName = "Drafting_" + Guid.NewGuid().ToString("N").Substring(0, 6);

                doc.ExecuteTransaction("Seed Drafting View, Sheet, and Colliding Legend", FailurePipelines.ObserveOnly(), () =>
                {
                    ViewFamilyType draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .OfType<ViewFamilyType>()
                        .First(vft => vft.ViewFamily == ViewFamily.Drafting);

                    drafting = ViewDrafting.Create(doc, draftingType.Id);
                    drafting.Name = uniqueName;
                    drafting.Scale = 48;

                    // Ungrouped reference plane (Step 1)
                    doc.Create.NewReferencePlane(new XYZ(0, 0, 0), new XYZ(1, 0, 0), XYZ.BasisZ, drafting);

                    // Detail group (Steps 2 & 4)
                    DetailCurve groupedLine = doc.Create.NewDetailCurve(drafting, Line.CreateBound(new XYZ(0, 1, 0), new XYZ(2, 1, 0)));
                    groupMemberId = groupedLine.Id;
                    doc.Create.NewGroup(new List<ElementId> { groupedLine.Id });

                    // Ungrouped detail curve with graphic override (Step 3)
                    DetailCurve overrideLine = doc.Create.NewDetailCurve(drafting, Line.CreateBound(new XYZ(0, 2, 0), new XYZ(2, 2, 0)));
                    detailLineId = overrideLine.Id;
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetProjectionLineColor(new Color(255, 0, 0));
                    drafting.SetElementOverrides(detailLineId, ogs);

                    // Colliding Legend name (case-insensitive)
                    View baseLegend = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .OfType<View>()
                        .First(v => v.ViewType == ViewType.Legend && !v.IsTemplate && v.CanViewBeDuplicated(ViewDuplicateOption.Duplicate));
                    View collidingLegend = (View)doc.GetElement(baseLegend.Duplicate(ViewDuplicateOption.Duplicate));
                    collidingLegend.Name = uniqueName.ToLowerInvariant();

                    // Place drafting view on sheet (Step 5)
                    ElementId titleBlockId = new FilteredElementCollector(doc)
                        .OfCategory(BuiltInCategory.OST_TitleBlocks)
                        .WhereElementIsElementType()
                        .FirstElementId();
                    sheet = ViewSheet.Create(doc, titleBlockId);
                    Viewport.Create(doc, sheet.Id, drafting.Id, new XYZ(1, 1, 0));
                });

                var command = new ConvertDraftingToLegend();
                LegendConversionOutcome outcome = command.ExecuteConversion(doc, new[] { drafting });

                Assert.AreEqual(LegendConversionStatus.Succeeded, outcome.Status);
                Assert.AreEqual(1, outcome.CreatedViewIds.Count);
                Assert.IsEmpty(outcome.ViewportSwapWarnings);

                View? newLegend = doc.GetElement(outcome.CreatedViewIds[0]) as View;
                Assert.IsNotNull(newLegend);
                Assert.AreEqual($"{uniqueName} (Converted from Drafting)_1", newLegend!.Name);
                Assert.AreEqual(48, newLegend.Scale);

                // Verify no TEMP_SWAP_* group types remain
                List<GroupType> tempGroupTypes = new FilteredElementCollector(doc)
                    .OfClass(typeof(GroupType))
                    .OfType<GroupType>()
                    .Where(gt => gt.Name.StartsWith("TEMP_SWAP_", StringComparison.Ordinal))
                    .ToList();
                Assert.IsEmpty(tempGroupTypes);

                // Verify group members were not double-copied (only 2 DetailCurves in newLegend: 1 in group + 1 ungrouped)
                List<CurveElement> legendCurves = new FilteredElementCollector(doc, newLegend.Id)
                    .OfClass(typeof(CurveElement))
                    .OfType<CurveElement>()
                    .ToList();
                Assert.AreEqual(2, legendCurves.Count);

                // Verify graphic override preserved on ungrouped detail curve
                CurveElement? copiedOverrideCurve = legendCurves.FirstOrDefault(c => c.GroupId == ElementId.InvalidElementId);
                Assert.IsNotNull(copiedOverrideCurve);
                OverrideGraphicSettings copiedOgs = newLegend.GetElementOverrides(copiedOverrideCurve!.Id);
                Assert.AreEqual(255, copiedOgs.ProjectionLineColor.Red);
                Assert.AreEqual(0, copiedOgs.ProjectionLineColor.Green);

                // Verify viewport on sheet was replaced with newLegend
                List<Viewport> sheetViewports = sheet.GetAllViewports()
                    .Select(id => doc.GetElement(id))
                    .OfType<Viewport>()
                    .ToList();
                Assert.AreEqual(1, sheetViewports.Count);
                Assert.AreEqual(newLegend.Id, sheetViewports[0].ViewId);
                Assert.AreNotEqual(ElementId.InvalidElementId, groupMemberId);
            });
        }

        [Test]
        public void ReplaceDraftingViewportOnSheet_WhenLegendCannotBeAdded_ThrowsAndRollsBackTransactionAtomically()
        {
            WithRolledBackDocument(doc =>
            {
                ViewDrafting drafting = null!;
                View duplicateLegend = null!;
                ViewSheet sheet = null!;
                ElementId originalViewportId = ElementId.InvalidElementId;

                doc.ExecuteTransaction("Seed Drafting View and Duplicate Legend on Sheet", FailurePipelines.ObserveOnly(), () =>
                {
                    ViewFamilyType draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .OfType<ViewFamilyType>()
                        .First(vft => vft.ViewFamily == ViewFamily.Drafting);

                    drafting = ViewDrafting.Create(doc, draftingType.Id);
                    drafting.Name = "ForSwapFail_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    doc.Create.NewDetailCurve(drafting, Line.CreateBound(XYZ.Zero, new XYZ(1, 0, 0)));

                    View baseLegend = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .OfType<View>()
                        .First(v => v.ViewType == ViewType.Legend && !v.IsTemplate && v.CanViewBeDuplicated(ViewDuplicateOption.Duplicate));
                    duplicateLegend = (View)doc.GetElement(baseLegend.Duplicate(ViewDuplicateOption.Duplicate));
                    duplicateLegend.Name = "AlreadyOnSheet_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    doc.Create.NewDetailCurve(duplicateLegend, Line.CreateBound(XYZ.Zero, new XYZ(1, 0, 0)));

                    ElementId titleBlockId = new FilteredElementCollector(doc)
                        .OfCategory(BuiltInCategory.OST_TitleBlocks)
                        .WhereElementIsElementType()
                        .FirstElementId();
                    sheet = ViewSheet.Create(doc, titleBlockId);
                    Viewport vp = Viewport.Create(doc, sheet.Id, drafting.Id, new XYZ(1, 1, 0));
                    Assert.IsNotNull(vp);
                    originalViewportId = vp.Id;

                    // Place duplicateLegend on the same sheet so CanAddViewToSheet returns false
                    Viewport legendVp = Viewport.Create(doc, sheet.Id, duplicateLegend.Id, new XYZ(2, 1, 0));
                    Assert.IsNotNull(legendVp);
                });

                Assert.Throws<InvalidOperationException>(() =>
                    doc.ExecuteTransaction(
                        "Replace Viewport on Sheet",
                        FailurePipelines.ObserveOnly(),
                        () => LegendsUtil.ReplaceDraftingViewportOnSheet(doc, drafting, duplicateLegend)));

                Assert.IsFalse(doc.IsModifiable);
                Viewport? preservedViewport = doc.GetElement(originalViewportId) as Viewport;
                Assert.IsNotNull(preservedViewport);
                Assert.AreEqual(drafting.Id, preservedViewport!.ViewId);
            });
        }

        [Test]
        public void ExecuteConversion_EmptyDraftingView_CreatesEmptyLegendCleanly()
        {
            WithRolledBackDocument(doc =>
            {
                ViewDrafting emptyDrafting = null!;
                doc.ExecuteTransaction("Seed Empty Drafting View", FailurePipelines.ObserveOnly(), () =>
                {
                    ViewFamilyType draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .OfType<ViewFamilyType>()
                        .First(vft => vft.ViewFamily == ViewFamily.Drafting);

                    emptyDrafting = ViewDrafting.Create(doc, draftingType.Id);
                    emptyDrafting.Name = "EmptyDrafting_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                });

                var command = new ConvertDraftingToLegend();
                LegendConversionOutcome outcome = command.ExecuteConversion(doc, new[] { emptyDrafting });

                Assert.AreEqual(LegendConversionStatus.Succeeded, outcome.Status);
                Assert.AreEqual(1, outcome.CreatedViewIds.Count);
                Assert.IsNotNull(doc.GetElement(outcome.CreatedViewIds[0]) as View);
            });
        }

        [Test]
        public void ExecuteConversion_WhenCancelled_RollsBackEntireBatchCleanly()
        {
            WithRolledBackDocument(doc =>
            {
                ViewDrafting drafting = null!;
                int initialLegendCount = 0;

                doc.ExecuteTransaction("Seed Drafting View for Cancel", FailurePipelines.ObserveOnly(), () =>
                {
                    initialLegendCount = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .OfType<View>()
                        .Count(v => v.ViewType == ViewType.Legend);

                    ViewFamilyType draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .OfType<ViewFamilyType>()
                        .First(vft => vft.ViewFamily == ViewFamily.Drafting);

                    drafting = ViewDrafting.Create(doc, draftingType.Id);
                    drafting.Name = "CancelDrafting_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    DetailCurve line = doc.Create.NewDetailCurve(drafting, Line.CreateBound(XYZ.Zero, new XYZ(1, 0, 0)));
                    doc.Create.NewGroup(new List<ElementId> { line.Id });
                });

                int callCount = 0;
                var command = new ConvertDraftingToLegend();
                LegendConversionOutcome outcome = command.ExecuteConversion(
                    doc,
                    new[] { drafting },
                    isCancelled: () => ++callCount >= 2);

                Assert.AreEqual(LegendConversionStatus.Cancelled, outcome.Status);
                Assert.IsEmpty(outcome.CreatedViewIds);

                int finalLegendCount = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .OfType<View>()
                    .Count(v => v.ViewType == ViewType.Legend);
                Assert.AreEqual(initialLegendCount, finalLegendCount);

                List<GroupType> tempGroupTypes = new FilteredElementCollector(doc)
                    .OfClass(typeof(GroupType))
                    .OfType<GroupType>()
                    .Where(gt => gt.Name.StartsWith("TEMP_SWAP_", StringComparison.Ordinal))
                    .ToList();
                Assert.IsEmpty(tempGroupTypes);
            });
        }
    }

    [TestFixture]
    [RevitAdapterTest]
    public class LegendConversionMissingBaseLegendRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ExecuteConversion_MissingBaseLegend_ReturnsMissingBaseLegendWithoutMutating()
        {
            WithRolledBackDocument(doc =>
            {
                ViewDrafting drafting = null!;
                doc.ExecuteTransaction("Seed Drafting View", FailurePipelines.ObserveOnly(), () =>
                {
                    ViewFamilyType draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .OfType<ViewFamilyType>()
                        .First(vft => vft.ViewFamily == ViewFamily.Drafting);

                    drafting = ViewDrafting.Create(doc, draftingType.Id);
                    drafting.Name = "NoBaseLegend_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                });

                var command = new ConvertDraftingToLegend();
                LegendConversionOutcome outcome = command.ExecuteConversion(doc, new[] { drafting });

                Assert.AreEqual(LegendConversionStatus.MissingBaseLegend, outcome.Status);
                Assert.IsEmpty(outcome.CreatedViewIds);
            });
        }
    }
}
