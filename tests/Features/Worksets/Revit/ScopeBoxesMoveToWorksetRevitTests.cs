using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.Worksets.Commands;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.Worksets
{
    /// <summary>
    /// Isolated workshared Revit integration tests for <see cref="ScopeBoxUtil"/>,
    /// <see cref="ViewWorksetUtil"/>, and <see cref="ScopeBoxesMoveToWorkset"/>.
    /// </summary>
    [TestFixture]
    [RevitIsolatedDocTest]
    public class ScopeBoxesMoveToWorksetRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void MoveToWorkset_OutsideTransaction_ThrowsInvalidOperationException()
        {
            Document doc = OpenWorksharedIsolatedDoc();
            Workset targetWorkset = CreateUserWorkset(doc, "Target Scope Boxes");

            Assert.Throws<InvalidOperationException>(() =>
                ScopeBoxUtil.MoveToWorkset(doc, new List<Element>(), targetWorkset));
        }

        [Test]
        public void GetScopeBoxViews_And_ViewWorksetUtil_FilterGraphicalNonTemplateViewsAndGuardTemplates()
        {
            Document doc = OpenWorksharedIsolatedDoc();
            Workset targetWorkset = CreateUserWorkset(doc, "Target Scope Boxes");

            ViewPlan eligibleView = CreateFloorPlan(doc, "01 Scope Boxes - Eligible");
            ViewPlan templatedView = CreateFloorPlan(doc, "02 Scope Boxes - Templated");
            View templateView = CreateViewTemplate(doc, eligibleView, "03 Scope Boxes - Template");
            ViewSchedule scheduleView = CreateScheduleView(doc, "04 Scope Boxes - Schedule");
            ViewPlan unrelatedView = CreateFloorPlan(doc, "00 Unrelated Floor Plan");

            doc.ExecuteTransaction("Apply View Template", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                templatedView.ViewTemplateId = templateView.Id;
            });

            IList<View> scopeBoxViews = ScopeBoxUtil.GetScopeBoxViews(doc);
            List<string> viewNames = scopeBoxViews.Select(v => v.Name).ToList();

            Assert.Contains(eligibleView.Name, viewNames);
            Assert.Contains(templatedView.Name, viewNames);
            Assert.IsFalse(viewNames.Contains(templateView.Name), "View templates must be excluded by GetScopeBoxViews.");
            Assert.IsFalse(viewNames.Contains(scheduleView.Name), "Non-graphical schedule views must be excluded by GetScopeBoxViews.");
            Assert.IsFalse(viewNames.Contains(unrelatedView.Name), "Views without 'Scope Boxes' in the name must be excluded.");

            doc.ExecuteTransaction("Verify ViewWorksetUtil Guards", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                Assert.IsFalse(ViewWorksetUtil.SetWorksetVisibilityInView(templateView, targetWorkset));
                Assert.IsFalse(ViewWorksetUtil.SetWorksetVisibilityInView(scheduleView, targetWorkset));
                Assert.IsFalse(ViewWorksetUtil.SetWorksetVisibilityInView(templatedView, targetWorkset));
                Assert.IsTrue(ViewWorksetUtil.SetWorksetVisibilityInView(eligibleView, targetWorkset));
            });

            Assert.AreEqual(WorksetVisibility.Visible, eligibleView.GetWorksetVisibility(targetWorkset.Id));
        }

        [Test]
        public void ExecuteMove_MovesScopeBoxesUpdatesEligibleViewsAndReportsCounts()
        {
            Document doc = OpenWorksharedIsolatedDoc();
            Workset targetWorkset = CreateUserWorkset(doc, "Target Scope Boxes");
            IList<Element> scopeBoxes = EnsureTwoScopeBoxes(doc);

            // Put the second scope box on targetWorkset beforehand to verify AlreadyOnWorksetCount.
            doc.ExecuteTransaction("Pre-assign Second Scope Box", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                Parameter param = scopeBoxes[1].get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                param.Set(targetWorkset.Id.IntegerValue);
            });

            int baselineEligibleViews = ScopeBoxUtil.GetScopeBoxViews(doc)
                .Count(v => v.ViewTemplateId == ElementId.InvalidElementId);

            ViewPlan eligibleView = CreateFloorPlan(doc, "Scope Boxes - Working Plan");
            ViewPlan templatedView = CreateFloorPlan(doc, "Scope Boxes - Templated Plan");
            View templateView = CreateViewTemplate(doc, eligibleView, "Scope Boxes - Plan Template");

            doc.ExecuteTransaction("Apply Template", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                templatedView.ViewTemplateId = templateView.Id;
            });

            ScopeBoxesMoveOutcome outcome = ScopeBoxesMoveToWorkset.ExecuteMove(doc, scopeBoxes, targetWorkset);

            Assert.AreEqual("Target Scope Boxes", outcome.WorksetName);
            Assert.AreEqual(1, outcome.MovedCount);
            Assert.AreEqual(1, outcome.AlreadyOnWorksetCount);
            Assert.AreEqual(0, outcome.SkippedReadOnlyCount);
            Assert.AreEqual(baselineEligibleViews + 1, outcome.UpdatedViewCount);
            CollectionAssert.Contains(outcome.SkippedIncompatibleViews, templatedView.Name);
            Assert.IsFalse(outcome.SkippedIncompatibleViews.Contains(templateView.Name));

            foreach (Element scopeBox in scopeBoxes)
            {
                Parameter param = scopeBox.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                Assert.AreEqual(targetWorkset.Id.IntegerValue, param.AsInteger());
            }

            Assert.AreEqual(WorksetVisibility.Visible, eligibleView.GetWorksetVisibility(targetWorkset.Id));
        }

        [Test]
        public void ExecuteMove_RollsBackAtomically_WhenOuterTransactionGroupRollsBack()
        {
            Document doc = OpenWorksharedIsolatedDoc();
            Workset targetWorkset = CreateUserWorkset(doc, "Target Scope Boxes");
            IList<Element> scopeBoxes = EnsureTwoScopeBoxes(doc);
            int baselineEligibleViews = ScopeBoxUtil.GetScopeBoxViews(doc)
                .Count(v => v.ViewTemplateId == ElementId.InvalidElementId);
            ViewPlan eligibleView = CreateFloorPlan(doc, "Scope Boxes - Rollback Plan");

            int originalWorksetId = scopeBoxes[0].get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM).AsInteger();
            WorksetVisibility originalVisibility = eligibleView.GetWorksetVisibility(targetWorkset.Id);
            Assert.AreNotEqual(targetWorkset.Id.IntegerValue, originalWorksetId);

            using (var outerGroup = new TransactionGroup(doc, "Outer Atomic Rollback Check"))
            {
                outerGroup.Start();
                ScopeBoxesMoveOutcome outcome = ScopeBoxesMoveToWorkset.ExecuteMove(doc, scopeBoxes, targetWorkset);
                Assert.AreEqual(2, outcome.MovedCount);
                Assert.AreEqual(baselineEligibleViews + 1, outcome.UpdatedViewCount);
                outerGroup.RollBack();
            }

            Assert.AreEqual(originalWorksetId, scopeBoxes[0].get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM).AsInteger());
            Assert.AreEqual(originalVisibility, eligibleView.GetWorksetVisibility(targetWorkset.Id));
        }

        private Document OpenWorksharedIsolatedDoc()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            Assert.IsTrue(doc.CanEnableWorksharing(), "Isolated test template must support enabling worksharing.");
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");
            return doc;
        }

        private static Workset CreateUserWorkset(Document doc, string name)
        {
            Workset? created = null;
            doc.ExecuteTransaction($"Create Workset {name}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                created = Workset.Create(doc, name);
            });
            return created ?? throw new InvalidOperationException($"Failed to create workset '{name}'.");
        }

        private static IList<Element> EnsureTwoScopeBoxes(Document doc)
        {
            IList<Element> existing = ScopeBoxUtil.GetAllScopeBoxes(doc);
            if (existing.Count >= 2)
            {
                return existing.Take(2).ToList();
            }

            Level level = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .First();

            var created = new List<Element>();
            doc.ExecuteTransaction("Create Test Elements for Workset Move", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                created.Add(Wall.Create(doc, Line.CreateBound(new XYZ(500, 500, 0), new XYZ(510, 500, 0)), level.Id, false));
                created.Add(Wall.Create(doc, Line.CreateBound(new XYZ(500, 550, 0), new XYZ(510, 550, 0)), level.Id, false));
            });

            return created;
        }

        private static ViewPlan CreateFloorPlan(Document doc, string name)
        {
            Level level = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .First();

            ViewFamilyType planType = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .First(vft => vft.ViewFamily == ViewFamily.FloorPlan);

            ViewPlan? view = null;
            doc.ExecuteTransaction($"Create FloorPlan {name}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                view = ViewPlan.Create(doc, planType.Id, level.Id);
                view.ViewTemplateId = ElementId.InvalidElementId;
                view.Name = name;
            });

            return view ?? throw new InvalidOperationException($"Failed to create floor plan '{name}'.");
        }

        private static View CreateViewTemplate(Document doc, View sourceView, string name)
        {
            View? template = null;
            doc.ExecuteTransaction($"Create ViewTemplate {name}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                template = sourceView.CreateViewTemplate();
                template.Name = name;
            });

            return template ?? throw new InvalidOperationException($"Failed to create view template '{name}'.");
        }

        private static ViewSchedule CreateScheduleView(Document doc, string name)
        {
            ViewSchedule? schedule = null;
            doc.ExecuteTransaction($"Create Schedule {name}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                schedule = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_Walls));
                schedule.Name = name;
            });

            return schedule ?? throw new InvalidOperationException($"Failed to create schedule '{name}'.");
        }
    }
}
