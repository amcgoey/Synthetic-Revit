using NUnit.Framework;
using Synthetic.Features.Worksets.Models;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [UnitTest]
    public class ScopeBoxesMoveOutcomeTests
    {
        [Test]
        public void FormatSummary_IncludesAllCountsAndSkippedViews()
        {
            var outcome = new ScopeBoxesMoveOutcome(
                worksetName: "Shared Levels and Grids",
                movedCount: 3,
                alreadyOnWorksetCount: 1,
                skippedReadOnlyCount: 2,
                updatedViewCount: 4,
                skippedIncompatibleViews: new[] { "01 Scope Boxes - Templated", "02 Scope Boxes - Locked" });

            Assert.AreEqual("Shared Levels and Grids", outcome.WorksetName);
            Assert.AreEqual(3, outcome.MovedCount);
            Assert.AreEqual(1, outcome.AlreadyOnWorksetCount);
            Assert.AreEqual(2, outcome.SkippedReadOnlyCount);
            Assert.AreEqual(4, outcome.UpdatedViewCount);
            CollectionAssert.AreEqual(
                new[] { "01 Scope Boxes - Templated", "02 Scope Boxes - Locked" },
                outcome.SkippedIncompatibleViews);

            string summary = outcome.FormatSummary();
            StringAssert.Contains("Moved 3 scope box(es) to workset 'Shared Levels and Grids'.", summary);
            StringAssert.Contains("Already on workset: 1", summary);
            StringAssert.Contains("Skipped (read-only): 2", summary);
            StringAssert.Contains("View Visibility Updated (4/6):", summary);
            StringAssert.Contains("- 01 Scope Boxes - Templated", summary);
            StringAssert.Contains("- 02 Scope Boxes - Locked", summary);
        }

        [Test]
        public void FormatSummary_OmitsZeroOptionalSectionsAndNullSkippedListDefaultsEmpty()
        {
            var outcome = new ScopeBoxesMoveOutcome(
                worksetName: "Workset1",
                movedCount: 2,
                alreadyOnWorksetCount: 0,
                skippedReadOnlyCount: 0,
                updatedViewCount: 0,
                skippedIncompatibleViews: null);

            Assert.IsNotNull(outcome.SkippedIncompatibleViews);
            Assert.IsEmpty(outcome.SkippedIncompatibleViews);

            string summary = outcome.FormatSummary();
            StringAssert.Contains("Moved 2 scope box(es) to workset 'Workset1'.", summary);
            StringAssert.DoesNotContain("Already on workset", summary);
            StringAssert.DoesNotContain("Skipped (read-only)", summary);
            StringAssert.DoesNotContain("View Visibility Updated", summary);
        }
    }
}
