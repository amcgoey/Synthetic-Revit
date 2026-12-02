using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Utilities;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [UnitTest]
    public class WorksetImportPlannerTests
    {
        [Test]
        public void PlanImport_SeparatesExistingUserWorksetsFromReservedNonUserWorksets()
        {
            var requested = new[]
            {
                new WorksetModel("A-Walls", true),
                new WorksetModel("View \"Level 1\"", true),
                new WorksetModel("A-Doors", false)
            };

            WorksetImportPlan plan = WorksetImportPlanner.PlanImport(
                requested,
                existingUserWorksetNames: new[] { "a-walls" },
                reservedNonUserWorksetNames: new[] { "view \"level 1\"" });

            Assert.AreEqual(3, plan.Steps.Count);

            Assert.AreEqual(WorksetImportActionKind.UpdateExisting, plan.Steps[0].Action);
            Assert.AreEqual("A-Walls", plan.Steps[0].TargetName);
            Assert.AreEqual("a-walls", plan.Steps[0].SourceWorksetName);
            Assert.IsTrue(plan.Steps[0].Visibility);

            Assert.AreEqual(WorksetImportActionKind.SkipInvalid, plan.Steps[1].Action);
            Assert.AreEqual("View \"Level 1\"", plan.Steps[1].TargetName);

            Assert.AreEqual(WorksetImportActionKind.Create, plan.Steps[2].Action);
            Assert.AreEqual("A-Doors", plan.Steps[2].TargetName);
            Assert.IsFalse(plan.Steps[2].Visibility);

            Assert.AreEqual(1, plan.Warnings.Count);
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("Bad\\Name")]
        [TestCase("Bad:Name")]
        [TestCase("Bad{Name}")]
        [TestCase("Bad[Name]")]
        [TestCase("Bad|Name")]
        [TestCase("Bad;Name")]
        [TestCase("Bad<Name>")]
        [TestCase("Bad?Name")]
        [TestCase("Bad`Name")]
        [TestCase("Bad~Name")]
        public void PlanImport_WhenNameIsEmptyOrContainsProhibitedCharacters_SkipsWithWarning(string invalidName)
        {
            var requested = new[]
            {
                new WorksetModel(invalidName, true)
            };

            WorksetImportPlan plan = WorksetImportPlanner.PlanImport(
                requested,
                existingUserWorksetNames: Array.Empty<string>());

            Assert.AreEqual(1, plan.Steps.Count);
            Assert.AreEqual(WorksetImportActionKind.SkipInvalid, plan.Steps[0].Action);
            Assert.IsNotEmpty(plan.Warnings);
        }

        [Test]
        public void PlanImport_SimulatesCaseInsensitiveBatchState_FirstWinsAliasClaim()
        {
            var requested = new[]
            {
                new WorksetModel("A-Core", false, alias: "Workset1"),
                new WorksetModel("A-Shell", true, alias: "workset1")
            };

            WorksetImportPlan plan = WorksetImportPlanner.PlanImport(
                requested,
                existingUserWorksetNames: new[] { "Workset1" });

            Assert.AreEqual(2, plan.Steps.Count);

            Assert.AreEqual(WorksetImportActionKind.RenameAlias, plan.Steps[0].Action);
            Assert.AreEqual("A-Core", plan.Steps[0].TargetName);
            Assert.AreEqual("Workset1", plan.Steps[0].SourceWorksetName);
            Assert.IsFalse(plan.Steps[0].Visibility);

            Assert.AreEqual(WorksetImportActionKind.Create, plan.Steps[1].Action);
            Assert.AreEqual("A-Shell", plan.Steps[1].TargetName);
            Assert.IsNull(plan.Steps[1].SourceWorksetName);
            Assert.IsTrue(plan.Steps[1].Visibility);

            Assert.AreEqual(1, plan.Warnings.Count);
            StringAssert.Contains("workset1", plan.Warnings[0]);
        }

        [Test]
        public void PlanImport_WhenDuplicateNamesExistInBatch_KeepsFirstAndSkipsSecondWithWarning()
        {
            var requested = new[]
            {
                new WorksetModel("A-Grid", true),
                new WorksetModel("a-grid", false)
            };

            WorksetImportPlan plan = WorksetImportPlanner.PlanImport(
                requested,
                existingUserWorksetNames: Array.Empty<string>());

            Assert.AreEqual(2, plan.Steps.Count);
            Assert.AreEqual(WorksetImportActionKind.Create, plan.Steps[0].Action);
            Assert.AreEqual(WorksetImportActionKind.SkipInvalid, plan.Steps[1].Action);
            Assert.AreEqual(1, plan.Warnings.Count);
        }

        [Test]
        public void PlanImport_WhenAliasMatchesReservedNonUserWorkset_CreatesTargetAndEmitsWarning()
        {
            var requested = new[]
            {
                new WorksetModel("A-Views", true, alias: "Standard")
            };

            WorksetImportPlan plan = WorksetImportPlanner.PlanImport(
                requested,
                existingUserWorksetNames: Array.Empty<string>(),
                reservedNonUserWorksetNames: new[] { "Standard" });

            Assert.AreEqual(1, plan.Steps.Count);
            Assert.AreEqual(WorksetImportActionKind.Create, plan.Steps[0].Action);
            Assert.AreEqual("A-Views", plan.Steps[0].TargetName);
            Assert.AreEqual(1, plan.Warnings.Count);
        }
    }
}
