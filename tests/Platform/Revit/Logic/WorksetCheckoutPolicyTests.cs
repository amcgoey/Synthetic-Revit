using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Platform.Revit;

namespace SyntheticTests.Platform.Revit
{
    [TestFixture]
    [UnitTest]
    public class WorksetCheckoutPolicyTests
    {
        [Test]
        public void FindUnacquiredWorksetIds_WhenAllRequestedAreAcquired_ReturnsEmpty()
        {
            IReadOnlyList<int> unacquired = WorksetCheckoutPolicy.FindUnacquiredWorksetIds(
                requestedWorksetIds: new[] { 10, 20, 30 },
                acquiredWorksetIds: new[] { 30, 10, 20, 99 });

            Assert.IsEmpty(unacquired);
        }

        [Test]
        public void FindUnacquiredWorksetIds_WhenEmptyRequestedSet_ReturnsEmpty()
        {
            IReadOnlyList<int> unacquired = WorksetCheckoutPolicy.FindUnacquiredWorksetIds(
                requestedWorksetIds: Array.Empty<int>(),
                acquiredWorksetIds: new[] { 10 });

            Assert.IsEmpty(unacquired);
        }

        [Test]
        public void FindUnacquiredWorksetIds_WhenPartiallyAcquired_ReturnsDistinctSortedUnacquiredIds()
        {
            IReadOnlyList<int> unacquired = WorksetCheckoutPolicy.FindUnacquiredWorksetIds(
                requestedWorksetIds: new[] { 42, 7, 15, 42, 7 },
                acquiredWorksetIds: new[] { 15 });

            CollectionAssert.AreEqual(new[] { 7, 42 }, unacquired);
        }

        [Test]
        public void FindUnacquiredWorksetIds_NullArguments_ThrowArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() =>
                WorksetCheckoutPolicy.FindUnacquiredWorksetIds(null!, Array.Empty<int>()));
            Assert.Throws<ArgumentNullException>(() =>
                WorksetCheckoutPolicy.FindUnacquiredWorksetIds(Array.Empty<int>(), null!));
        }

        [Test]
        public void FormatUnacquiredWorksetsMessage_WithKnownMissingAndNullNames_ReturnsDeterministicNullSafeMessage()
        {
            var names = new Dictionary<int, string?>
            {
                [42] = "Shared Levels and Grids",
                [15] = null,
                [20] = "   "
            };

            string message = WorksetCheckoutPolicy.FormatUnacquiredWorksetsMessage(
                unacquiredWorksetIds: new[] { 42, 7, 15, 20, 42 },
                worksetNames: names);

            Assert.AreEqual(
                "Failed to check out required family workset(s): 7 (<unknown>), 15 (<unknown>), 20 (<unknown>), 42 (Shared Levels and Grids).",
                message);
        }

        [Test]
        public void FormatUnacquiredWorksetsMessage_WithNullNamesDictionary_FormatsIdsSafely()
        {
            string message = WorksetCheckoutPolicy.FormatUnacquiredWorksetsMessage(
                unacquiredWorksetIds: new[] { 9, 3 },
                worksetNames: null);

            Assert.AreEqual(
                "Failed to check out required family workset(s): 3 (<unknown>), 9 (<unknown>).",
                message);
        }

        [Test]
        public void FormatUnacquiredWorksetsMessage_WhenEmpty_ReturnsEmptyString()
        {
            string message = WorksetCheckoutPolicy.FormatUnacquiredWorksetsMessage(
                Array.Empty<int>(),
                new Dictionary<int, string?>());

            Assert.AreEqual(string.Empty, message);
        }

        [Test]
        public void FormatUnacquiredWorksetsMessage_NullIds_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() =>
                WorksetCheckoutPolicy.FormatUnacquiredWorksetsMessage(null!, null));
        }

        [Test]
        public void ShouldWait_EvaluatesElapsedAgainstTimeoutDeterministically()
        {
            Assert.IsTrue(WorksetCheckoutPolicy.ShouldWait(TimeSpan.FromMilliseconds(4999), TimeSpan.FromSeconds(5)));
            Assert.IsFalse(WorksetCheckoutPolicy.ShouldWait(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)));
            Assert.IsFalse(WorksetCheckoutPolicy.ShouldWait(TimeSpan.FromMilliseconds(5001), TimeSpan.FromSeconds(5)));
            Assert.IsFalse(WorksetCheckoutPolicy.ShouldWait(TimeSpan.Zero, TimeSpan.Zero));
            Assert.IsFalse(WorksetCheckoutPolicy.ShouldWait(TimeSpan.FromMilliseconds(1), TimeSpan.Zero));
            Assert.IsFalse(WorksetCheckoutPolicy.ShouldWait(TimeSpan.Zero, TimeSpan.FromSeconds(-1)));
        }
    }
}
