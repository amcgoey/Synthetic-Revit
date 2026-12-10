using System;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.Worksets.Commands;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Utilities;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class WorksetsImportRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ExecuteCore_WhenDocumentIsNotWorkshared_ThrowsInvalidOperationException()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Metric);

            Assert.Throws<InvalidOperationException>(() =>
                WorksetsImport.ExecuteCore(doc, new[] { new WorksetModel("A-Walls", true) }));
        }

        [Test]
        public void WorksetUtil_ApplyImport_WhenCalledOutsideTransaction_ThrowsInvalidOperationException()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            Assert.Throws<InvalidOperationException>(() =>
                WorksetUtil.ApplyImport(doc, new[] { new WorksetModel("A-Walls", true) }));
        }

        [Test]
        public void ExecuteCore_CreatesRenamesAndUpdatesDefaultVisibilityAcrossWorksets()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            var requested = new[]
            {
                new WorksetModel("Shared Levels and Grids", false),
                new WorksetModel("A-Core", false, alias: "Workset1"),
                new WorksetModel("A-Shell", true)
            };

            WorksetImportOutcome outcome = WorksetsImport.ExecuteCore(doc, requested);

            CollectionAssert.AreEqual(new[] { "A-Shell" }, outcome.CreatedWorksets);
            CollectionAssert.AreEqual(new[] { "Workset1 -> A-Core" }, outcome.RenamedWorksets);
            CollectionAssert.AreEqual(new[] { "Shared Levels and Grids" }, outcome.UpdatedWorksets);
            Assert.IsEmpty(outcome.SkippedWorksets);

            Workset? sharedWorkset = WorksetUtil.GetByName("Shared Levels and Grids", doc);
            Workset? coreWorkset = WorksetUtil.GetByName("A-Core", doc);
            Workset? shellWorkset = WorksetUtil.GetByName("A-Shell", doc);
            Workset? oldWorkset1 = WorksetUtil.GetByName("Workset1", doc);

            Assert.IsNotNull(sharedWorkset);
            Assert.IsNotNull(coreWorkset);
            Assert.IsNotNull(shellWorkset);
            Assert.IsNull(oldWorkset1);

            using (WorksetDefaultVisibilitySettings vis = WorksetDefaultVisibilitySettings.GetWorksetDefaultVisibilitySettings(doc))
            {
                Assert.IsFalse(vis.IsWorksetVisible(sharedWorkset!.Id));
                Assert.IsFalse(vis.IsWorksetVisible(coreWorkset!.Id));
                Assert.IsTrue(vis.IsWorksetVisible(shellWorkset!.Id));
            }
        }

        [Test]
        public void ExecuteCore_HandlesCaseInsensitiveLookupAndFirstWinsAliasCollision()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            var requested = new[]
            {
                new WorksetModel("shared levels and grids", true),
                new WorksetModel("A-Core", true, alias: "workset1"),
                new WorksetModel("A-Shell", false, alias: "WORKSET1")
            };

            WorksetImportOutcome outcome = WorksetsImport.ExecuteCore(doc, requested);

            CollectionAssert.AreEqual(new[] { "A-Shell" }, outcome.CreatedWorksets);
            CollectionAssert.AreEqual(new[] { "Workset1 -> A-Core" }, outcome.RenamedWorksets);
            CollectionAssert.AreEqual(new[] { "Shared Levels and Grids" }, outcome.UpdatedWorksets);
            Assert.IsNotEmpty(outcome.Warnings);

            Assert.IsNotNull(WorksetUtil.GetByName("a-core", doc));
            Assert.IsNotNull(WorksetUtil.GetByName("a-shell", doc));
        }
    }
}
