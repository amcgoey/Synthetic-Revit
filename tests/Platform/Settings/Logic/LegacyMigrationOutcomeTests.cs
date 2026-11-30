using NUnit.Framework;
using Synthetic.Platform.Settings;

namespace SyntheticTests.Platform.Settings
{
    [TestFixture]
    [UnitTest]
    public class LegacyMigrationOutcomeTests
    {
        [Test]
        public void Empty_HasEmptyErrorsAndWarnings()
        {
            LegacyMigrationOutcome empty = LegacyMigrationOutcome.Empty;

            Assert.IsNotNull(empty.Errors);
            Assert.IsNotNull(empty.Warnings);
            Assert.AreEqual(0, empty.Errors.Count);
            Assert.AreEqual(0, empty.Warnings.Count);
        }

        [Test]
        public void SixArgConstructor_DefaultsErrorsAndWarningsToEmptyReadOnlyLists()
        {
            var outcome = new LegacyMigrationOutcome(
                scannedDataStorageCount: 4,
                purgedElementCount: 2,
                legacyStorageIdMatches: 1,
                legacyConfigMatches: 1,
                legacyMaterialsNameMatches: 0,
                executedTransaction: true);

            Assert.IsNotNull(outcome.Errors);
            Assert.IsNotNull(outcome.Warnings);
            Assert.AreEqual(0, outcome.Errors.Count);
            Assert.AreEqual(0, outcome.Warnings.Count);
        }

        [Test]
        public void EightArgConstructor_PreservesErrorsAndWarnings()
        {
            var errors = new[] { "Error 1" };
            var warnings = new[] { "[SETTINGS_WARNING] Warning 1" };

            var outcome = new LegacyMigrationOutcome(
                scannedDataStorageCount: 3,
                purgedElementCount: 1,
                legacyStorageIdMatches: 1,
                legacyConfigMatches: 0,
                legacyMaterialsNameMatches: 0,
                executedTransaction: true,
                errors: errors,
                warnings: warnings);

            CollectionAssert.AreEqual(errors, outcome.Errors);
            CollectionAssert.AreEqual(warnings, outcome.Warnings);
        }
    }
}
