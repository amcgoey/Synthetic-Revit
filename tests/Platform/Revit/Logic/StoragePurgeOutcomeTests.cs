using NUnit.Framework;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Revit
{
    [TestFixture]
    [UnitTest]
    public class StoragePurgeOutcomeTests
    {
        [Test]
        public void NewOutcome_InitializesEmptyCollectionsAndZeroCounts()
        {
            var outcome = new StoragePurgeOutcome();

            Assert.IsNotNull(outcome.PurgedSchemas);
            Assert.IsEmpty(outcome.PurgedSchemas);
            Assert.IsNotNull(outcome.ErasedDocumentSchemas);
            Assert.IsEmpty(outcome.ErasedDocumentSchemas);
            Assert.IsNotNull(outcome.Errors);
            Assert.IsEmpty(outcome.Errors);
            Assert.AreEqual(0, outcome.DeletedEntityCount);
            Assert.AreEqual(0, outcome.DeletedDataStorageCount);
        }

        [Test]
        public void Merge_AggregatesCountsDeduplicatesSchemasAndAppendsErrors()
        {
            var target = new StoragePurgeOutcome();
            target.PurgedSchemas.Add("SchemaA");
            target.ErasedDocumentSchemas.Add("SchemaA");
            target.DeletedEntityCount = 2;
            target.DeletedDataStorageCount = 1;
            target.Errors.Add("Doc1 warning");

            var other = new StoragePurgeOutcome();
            other.PurgedSchemas.Add("SchemaA");
            other.PurgedSchemas.Add("SchemaB");
            other.ErasedDocumentSchemas.Add("SchemaA");
            other.ErasedDocumentSchemas.Add("SchemaB");
            other.DeletedEntityCount = 3;
            other.DeletedDataStorageCount = 2;
            other.Errors.Add("Doc2 warning");

            target.Merge(other);

            Assert.AreEqual(5, target.DeletedEntityCount);
            Assert.AreEqual(3, target.DeletedDataStorageCount);
            CollectionAssert.AreEqual(new[] { "SchemaA", "SchemaB" }, target.PurgedSchemas);
            CollectionAssert.AreEqual(new[] { "SchemaA", "SchemaB" }, target.ErasedDocumentSchemas);
            CollectionAssert.AreEqual(new[] { "Doc1 warning", "Doc2 warning" }, target.Errors);
        }
    }
}
