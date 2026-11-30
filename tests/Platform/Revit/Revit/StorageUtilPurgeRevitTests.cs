using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Revit
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class StorageUtilPurgeRevitTests : RevitIsolatedDocumentFixture
    {
        private static readonly Guid TestSchemaAGuid = new Guid("8E2C6E7B-9A41-4A6D-9B2B-1F4A8C7D3E10");
        private static readonly Guid TestSchemaBGuid = new Guid("4F9A1D3C-7E22-4B8F-A5C1-9D3E6B2A4F01");

        [Test]
        public void PurgeSchema_SingleDocument_EraseFalse_DeletesEntitiesAndEmptyDataStorage_PreservesSecondOpenDocument()
        {
            Document docA = NewTrackedProjectDocument();
            Document docB = NewTrackedProjectDocument();

            Schema schemaA = GetOrCreateTestSchema(TestSchemaAGuid, "SyntheticTestPurgeSchemaA");
            ElementId storageAId = ElementId.InvalidElementId;
            ElementId storageBId = ElementId.InvalidElementId;

            docA.ExecuteTransaction("Add SchemaA DataStorage in DocA", FailurePipelines.ObserveOnly(), () =>
            {
                DataStorage storage = DataStorage.Create(docA);
                var entity = new Entity(schemaA);
                entity.Set("Payload", "DocA-Value");
                storage.SetEntity(entity);
                storageAId = storage.Id;
            });

            docB.ExecuteTransaction("Add SchemaA DataStorage in DocB", FailurePipelines.ObserveOnly(), () =>
            {
                DataStorage storage = DataStorage.Create(docB);
                var entity = new Entity(schemaA);
                entity.Set("Payload", "DocB-Value");
                storage.SetEntity(entity);
                storageBId = storage.Id;
            });

            StoragePurgeOutcome outcome = StorageUtil.PurgeSchema(new List<Schema> { schemaA }, docA);

            Assert.IsEmpty(outcome.Errors);
            Assert.AreEqual(1, outcome.DeletedEntityCount);
            Assert.AreEqual(1, outcome.DeletedDataStorageCount);
            Assert.IsEmpty(outcome.ErasedDocumentSchemas);
            CollectionAssert.AreEqual(new[] { schemaA.SchemaName }, outcome.PurgedSchemas);

            Assert.IsNull(docA.GetElement(storageAId), "Expected empty DataStorage in target docA to be deleted.");
            Assert.IsFalse(HasElementsWithSchema(docA, schemaA), "Expected no elements with SchemaA in target docA.");

            Element? docBStorage = docB.GetElement(storageBId);
            Assert.IsNotNull(docBStorage, "Expected DataStorage in second open docB to be preserved.");
            Entity docBEntity = docBStorage!.GetEntity(schemaA);
            Assert.IsTrue(docBEntity.IsValid(), "Expected SchemaA entity in second open docB to be preserved.");
            Assert.AreEqual("DocB-Value", docBEntity.Get<string>("Payload"));
        }

        [Test]
        public void PurgeSchema_DualSchemaDataStorage_EraseFalse_PreservesContainerWhenOtherSchemaRemains()
        {
            Document doc = NewTrackedProjectDocument();
            Schema schemaA = GetOrCreateTestSchema(TestSchemaAGuid, "SyntheticTestPurgeSchemaA");
            Schema schemaB = GetOrCreateTestSchema(TestSchemaBGuid, "SyntheticTestPurgeSchemaB");
            ElementId storageId = ElementId.InvalidElementId;

            doc.ExecuteTransaction("Add Dual-Schema DataStorage", FailurePipelines.ObserveOnly(), () =>
            {
                DataStorage storage = DataStorage.Create(doc);
                var entityA = new Entity(schemaA);
                entityA.Set("Payload", "ValueA");
                storage.SetEntity(entityA);

                var entityB = new Entity(schemaB);
                entityB.Set("Payload", "ValueB");
                storage.SetEntity(entityB);

                storageId = storage.Id;
            });

            StoragePurgeOutcome outcome = StorageUtil.PurgeSchema(new List<Schema> { schemaA }, doc);

            Assert.IsEmpty(outcome.Errors);
            Assert.AreEqual(1, outcome.DeletedEntityCount);
            Assert.AreEqual(0, outcome.DeletedDataStorageCount);
            Assert.IsEmpty(outcome.ErasedDocumentSchemas);
            CollectionAssert.AreEqual(new[] { schemaA.SchemaName }, outcome.PurgedSchemas);

            Element? remaining = doc.GetElement(storageId);
            Assert.IsNotNull(remaining, "Expected DataStorage with remaining SchemaB entity not to be deleted.");
            Assert.IsFalse(remaining!.GetEntity(schemaA).IsValid());
            Assert.IsTrue(remaining.GetEntity(schemaB).IsValid());
        }

        [Test]
        public void PurgeSchema_MultipleOpenDocuments_EraseTrue_DeletesEmptyDataStorageAndErasesEntities()
        {
            Document docA = NewTrackedProjectDocument();
            Document docB = NewTrackedProjectDocument();

            Schema schemaA = GetOrCreateTestSchema(TestSchemaAGuid, "SyntheticTestPurgeSchemaA");
            ElementId storageAId = ElementId.InvalidElementId;
            ElementId storageBId = ElementId.InvalidElementId;

            docA.ExecuteTransaction("Add SchemaA DataStorage in DocA", FailurePipelines.ObserveOnly(), () =>
            {
                DataStorage storage = DataStorage.Create(docA);
                var entity = new Entity(schemaA);
                entity.Set("Payload", "DocA-Value");
                storage.SetEntity(entity);
                storageAId = storage.Id;
            });

            docB.ExecuteTransaction("Add SchemaA DataStorage in DocB", FailurePipelines.ObserveOnly(), () =>
            {
                DataStorage storage = DataStorage.Create(docB);
                var entity = new Entity(schemaA);
                entity.Set("Payload", "DocB-Value");
                storage.SetEntity(entity);
                storageBId = storage.Id;
            });

            var aggregated = new StoragePurgeOutcome();
            aggregated.Merge(StorageUtil.PurgeSchema(new List<Schema> { schemaA }, docA, eraseSchemaFromDocument: true));
            aggregated.Merge(StorageUtil.PurgeSchema(new List<Schema> { schemaA }, docB, eraseSchemaFromDocument: true));

            Assert.IsEmpty(aggregated.Errors);
            Assert.AreEqual(2, aggregated.DeletedEntityCount);
            Assert.AreEqual(2, aggregated.DeletedDataStorageCount);
            CollectionAssert.AreEqual(new[] { schemaA.SchemaName }, aggregated.PurgedSchemas);
            CollectionAssert.AreEqual(new[] { schemaA.SchemaName }, aggregated.ErasedDocumentSchemas);

            Assert.IsNull(docA.GetElement(storageAId));
            Assert.IsNull(docB.GetElement(storageBId));
            Assert.IsFalse(HasElementsWithSchema(docA, schemaA));
            Assert.IsFalse(HasElementsWithSchema(docB, schemaA));
        }

        private static Schema GetOrCreateTestSchema(Guid schemaGuid, string schemaName)
        {
            Schema? existing = Schema.Lookup(schemaGuid);
            if (existing != null)
            {
                return existing;
            }

            SchemaBuilder builder = new SchemaBuilder(schemaGuid);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.SetSchemaName(schemaName);
            builder.AddSimpleField("Payload", typeof(string));
            return builder.Finish();
        }

        private static bool HasElementsWithSchema(Document doc, Schema schema)
        {
            return new FilteredElementCollector(doc)
                .WherePasses(new ExtensibleStorageFilter(schema.GUID))
                .Any();
        }
    }
}
