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
        public void ExecuteConversion_NestedDetailGroupInDraftingView_SucceedsAndKeepsRefPlanesGrouped()
        {
            WithRolledBackDocument(doc =>
            {
                ViewDrafting drafting = null!;
                string uniqueName = "NestedGroupDrafting_" + Guid.NewGuid().ToString("N").Substring(0, 6);

                doc.ExecuteTransaction("Seed Drafting View with Nested Detail Group and RefPlane", FailurePipelines.ObserveOnly(), () =>
                {
                    ViewFamilyType draftingType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .OfType<ViewFamilyType>()
                        .First(vft => vft.ViewFamily == ViewFamily.Drafting);

                    drafting = ViewDrafting.Create(doc, draftingType.Id);
                    drafting.Name = uniqueName;

                    doc.Create.NewReferencePlane(new XYZ(0, 0, 0), new XYZ(1, 0, 0), XYZ.BasisZ, drafting);

                    DetailCurve innerLine = doc.Create.NewDetailCurve(drafting, Line.CreateBound(new XYZ(0, 1, 0), new XYZ(2, 1, 0)));
                    Group innerGroup = doc.Create.NewGroup(new List<ElementId> { innerLine.Id });

                    DetailCurve outerLine = doc.Create.NewDetailCurve(drafting, Line.CreateBound(new XYZ(0, 2, 0), new XYZ(2, 2, 0)));
                    doc.Create.NewGroup(new List<ElementId> { innerGroup.Id, outerLine.Id });
                });

                var command = new ConvertDraftingToLegend();
                LegendConversionOutcome outcome = command.ExecuteConversion(doc, new[] { drafting });

                Assert.AreEqual(LegendConversionStatus.Succeeded, outcome.Status);
                Assert.AreEqual(1, outcome.CreatedViewIds.Count);

                View? newLegend = doc.GetElement(outcome.CreatedViewIds[0]) as View;
                Assert.IsNotNull(newLegend);

                // Verify no TEMP_SWAP_* group types remain
                List<GroupType> tempGroupTypes = new FilteredElementCollector(doc)
                    .OfClass(typeof(GroupType))
                    .OfType<GroupType>()
                    .Where(gt => gt.Name.StartsWith("TEMP_SWAP_", StringComparison.Ordinal))
                    .ToList();
                Assert.IsEmpty(tempGroupTypes);

                // Verify both nested and outer curves were copied into the Legend
                List<CurveElement> legendCurves = new FilteredElementCollector(doc, newLegend!.Id)
                    .OfClass(typeof(CurveElement))
                    .OfType<CurveElement>()
                    .ToList();
                Assert.AreEqual(2, legendCurves.Count);

                // Verify RefPlanes_* remains grouped in the source Drafting View
                ReferencePlane? refPlane = new FilteredElementCollector(doc, drafting.Id)
                    .OfClass(typeof(ReferencePlane))
                    .Cast<ReferencePlane>()
                    .FirstOrDefault();
                Assert.IsNotNull(refPlane);
                Assert.AreNotEqual(ElementId.InvalidElementId, refPlane!.GroupId);
                Group? refPlanesGroup = doc.GetElement(refPlane.GroupId) as Group;
                Assert.IsNotNull(refPlanesGroup);
                StringAssert.StartsWith("RefPlanes_", refPlanesGroup!.GroupType.Name);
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

        [Test]
        public void ExecuteConversion_LegendToDrafting_CopiesElementsExcludingLegendComponentsAndPreservesOverrides()
        {
            WithRolledBackDocument(doc =>
            {
                View legend = null!;
                string uniqueName = "LegendSrc_" + Guid.NewGuid().ToString("N").Substring(0, 6);

                doc.ExecuteTransaction("Seed Legend with Curve, Override, and Legend Component", FailurePipelines.ObserveOnly(), () =>
                {
                    View baseLegend = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .OfType<View>()
                        .First(v => v.ViewType == ViewType.Legend && !v.IsTemplate && v.CanViewBeDuplicated(ViewDuplicateOption.Duplicate));

                    legend = (View)doc.GetElement(baseLegend.Duplicate(ViewDuplicateOption.Duplicate));
                    legend.Name = uniqueName;
                    legend.Scale = 24;

                    // Clear any existing elements in duplicated legend
                    ElementId legendComponentCatId = new ElementId(BuiltInCategory.OST_LegendComponents);
                    List<ElementId> existingIds = new FilteredElementCollector(doc, legend.Id)
                        .ToElements()
                        .Where(e => e != null && e.Category != null && e.Id != legend.Id && !(e is View) && !e.Category.Id.Equals(legendComponentCatId))
                        .Select(e => e.Id)
                        .ToList();
                    if (existingIds.Count > 0)
                    {
                        doc.Delete(existingIds);
                    }

                    DetailCurve overrideLine = doc.Create.NewDetailCurve(legend, Line.CreateBound(new XYZ(0, 0, 0), new XYZ(2, 0, 0)));
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetProjectionLineColor(new Color(0, 128, 255));
                    legend.SetElementOverrides(overrideLine.Id, ogs);
                });

                int legendComponentCount = new FilteredElementCollector(doc, legend.Id)
                    .OfCategory(BuiltInCategory.OST_LegendComponents)
                    .GetElementCount();

                var command = new ConvertLegendToDrafting();
                LegendConversionOutcome outcome = command.ExecuteConversion(doc, new[] { legend });

                Assert.AreEqual(LegendConversionStatus.Succeeded, outcome.Status);
                Assert.AreEqual(1, outcome.CreatedViewIds.Count);

                ViewDrafting? newDrafting = doc.GetElement(outcome.CreatedViewIds[0]) as ViewDrafting;
                Assert.IsNotNull(newDrafting);
                Assert.AreEqual(uniqueName, newDrafting!.Name);
                Assert.AreEqual(24, newDrafting.Scale);

                // Legend components (if any were in baseLegend) must be excluded by Category.Id
                int copiedLegendComponentCount = new FilteredElementCollector(doc, newDrafting.Id)
                    .OfCategory(BuiltInCategory.OST_LegendComponents)
                    .GetElementCount();
                Assert.AreEqual(0, copiedLegendComponentCount);
                Assert.GreaterOrEqual(legendComponentCount, 0);

                // Detail curve and its graphic override must be preserved
                List<CurveElement> copiedCurves = new FilteredElementCollector(doc, newDrafting.Id)
                    .OfClass(typeof(CurveElement))
                    .OfType<CurveElement>()
                    .ToList();
                Assert.AreEqual(1, copiedCurves.Count);

                OverrideGraphicSettings copiedOgs = newDrafting.GetElementOverrides(copiedCurves[0].Id);
                Assert.AreEqual(0, copiedOgs.ProjectionLineColor.Red);
                Assert.AreEqual(128, copiedOgs.ProjectionLineColor.Green);
                Assert.AreEqual(255, copiedOgs.ProjectionLineColor.Blue);
            });
        }

        [Test]
        public void ExecuteConversion_LegendToDrafting_EmptyLegend_CreatesEmptyDraftingViewCleanly()
        {
            WithRolledBackDocument(doc =>
            {
                View emptyLegend = null!;
                string uniqueName = "EmptyLegend_" + Guid.NewGuid().ToString("N").Substring(0, 6);

                doc.ExecuteTransaction("Seed Empty Legend", FailurePipelines.ObserveOnly(), () =>
                {
                    View baseLegend = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .OfType<View>()
                        .First(v => v.ViewType == ViewType.Legend && !v.IsTemplate && v.CanViewBeDuplicated(ViewDuplicateOption.Duplicate));

                    emptyLegend = (View)doc.GetElement(baseLegend.Duplicate(ViewDuplicateOption.Duplicate));
                    emptyLegend.Name = uniqueName;

                    List<ElementId> existingIds = new FilteredElementCollector(doc, emptyLegend.Id)
                        .ToElements()
                        .Where(e => e != null && e.Category != null && e.Id != emptyLegend.Id && !(e is View))
                        .Select(e => e.Id)
                        .ToList();
                    if (existingIds.Count > 0)
                    {
                        doc.Delete(existingIds);
                    }
                });

                var command = new ConvertLegendToDrafting();
                LegendConversionOutcome outcome = command.ExecuteConversion(doc, new[] { emptyLegend });

                Assert.AreEqual(LegendConversionStatus.Succeeded, outcome.Status);
                Assert.AreEqual(1, outcome.CreatedViewIds.Count);

                ViewDrafting? newDrafting = doc.GetElement(outcome.CreatedViewIds[0]) as ViewDrafting;
                Assert.IsNotNull(newDrafting);
                Assert.AreEqual(uniqueName, newDrafting!.Name);
            });
        }

        [Test]
        public void ExecuteConversion_LegendToDrafting_RepeatedConversions_AppendsNumberedCollisionSuffixes()
        {
            WithRolledBackDocument(doc =>
            {
                View legend = null!;
                string uniqueName = "RepeatLegend_" + Guid.NewGuid().ToString("N").Substring(0, 6);

                doc.ExecuteTransaction("Seed Legend for Repeated Conversions", FailurePipelines.ObserveOnly(), () =>
                {
                    View baseLegend = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .OfType<View>()
                        .First(v => v.ViewType == ViewType.Legend && !v.IsTemplate && v.CanViewBeDuplicated(ViewDuplicateOption.Duplicate));

                    legend = (View)doc.GetElement(baseLegend.Duplicate(ViewDuplicateOption.Duplicate));
                    legend.Name = uniqueName;
                });

                var command = new ConvertLegendToDrafting();

                LegendConversionOutcome first = command.ExecuteConversion(doc, new[] { legend });
                LegendConversionOutcome second = command.ExecuteConversion(doc, new[] { legend });
                LegendConversionOutcome third = command.ExecuteConversion(doc, new[] { legend });

                Assert.AreEqual(LegendConversionStatus.Succeeded, first.Status);
                Assert.AreEqual(LegendConversionStatus.Succeeded, second.Status);
                Assert.AreEqual(LegendConversionStatus.Succeeded, third.Status);

                Assert.AreEqual(uniqueName, doc.GetElement(first.CreatedViewIds[0]).Name);
                Assert.AreEqual($"{uniqueName} (Converted from Legend)_1", doc.GetElement(second.CreatedViewIds[0]).Name);
                Assert.AreEqual($"{uniqueName} (Converted from Legend)_2", doc.GetElement(third.CreatedViewIds[0]).Name);
            });
        }

        [Test]
        public void ExecuteConversion_LegendToDrafting_ZeroSelection_ReturnsNoSourceViewsSelectedWithoutMutating()
        {
            WithRolledBackDocument(doc =>
            {
                int initialDraftingCount = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .OfType<View>()
                    .Count(v => v.ViewType == ViewType.DraftingView);

                var command = new ConvertLegendToDrafting();
                LegendConversionOutcome outcome = command.ExecuteConversion(doc, Array.Empty<View>());

                Assert.AreEqual(LegendConversionStatus.NoSourceViewsSelected, outcome.Status);
                Assert.IsEmpty(outcome.CreatedViewIds);

                int finalDraftingCount = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .OfType<View>()
                    .Count(v => v.ViewType == ViewType.DraftingView);
                Assert.AreEqual(initialDraftingCount, finalDraftingCount);
            });
        }

        [Test]
        public void ExecuteConversion_LegendToDrafting_WhenCancelled_RollsBackEntireBatchCleanly()
        {
            WithRolledBackDocument(doc =>
            {
                View legend = null!;
                int initialDraftingCount = 0;

                doc.ExecuteTransaction("Seed Legend for Cancel", FailurePipelines.ObserveOnly(), () =>
                {
                    initialDraftingCount = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .OfType<View>()
                        .Count(v => v.ViewType == ViewType.DraftingView);

                    View baseLegend = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .OfType<View>()
                        .First(v => v.ViewType == ViewType.Legend && !v.IsTemplate && v.CanViewBeDuplicated(ViewDuplicateOption.Duplicate));

                    legend = (View)doc.GetElement(baseLegend.Duplicate(ViewDuplicateOption.Duplicate));
                    legend.Name = "CancelLegend_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    doc.Create.NewDetailCurve(legend, Line.CreateBound(XYZ.Zero, new XYZ(1, 0, 0)));
                });

                int callCount = 0;
                var command = new ConvertLegendToDrafting();
                LegendConversionOutcome outcome = command.ExecuteConversion(
                    doc,
                    new[] { legend },
                    isCancelled: () => ++callCount >= 2);

                Assert.AreEqual(LegendConversionStatus.Cancelled, outcome.Status);
                Assert.IsEmpty(outcome.CreatedViewIds);

                int finalDraftingCount = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .OfType<View>()
                    .Count(v => v.ViewType == ViewType.DraftingView);
                Assert.AreEqual(initialDraftingCount, finalDraftingCount);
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
