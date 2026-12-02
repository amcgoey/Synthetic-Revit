using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.Worksets.Commands;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class ElementsOnWorksetRevitTests : RevitIsolatedDocumentFixture
    {
        private Document OpenWorksharedTemplateCopy(string? targetFileName = null)
        {
            Document doc = OpenIsolatedTestTemplateCopy(detachFromCentral: true, targetFileName: targetFileName);
            if (!doc.IsWorkshared)
            {
                doc.EnableWorksharing("Shared Levels and Grids", "Workset1");
            }

            return doc;
        }

        private static Workset CreateUserWorkset(Document doc, string name)
        {
            Workset? created = null;
            doc.ExecuteTransaction($"Create Workset {name}", FailurePipelines.DeleteAllWarningsRecorded(), () =>
            {
                created = Workset.Create(doc, name);
            });
            return created!;
        }

        private static Wall CreateWallOnWorkset(Document doc, Workset workset, double yOffset = 0)
        {
            Wall? wall = null;
            doc.ExecuteTransaction("Create Test Wall", FailurePipelines.DeleteAllWarningsRecorded(), () =>
            {
                Level level = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .First();
                Line line = Line.CreateBound(new XYZ(0, yOffset, 0), new XYZ(10, yOffset, 0));
                wall = Wall.Create(doc, line, level.Id, false);
                Parameter param = wall.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                param.Set(workset.Id.IntegerValue);
            });
            return wall!;
        }

        [Test]
        public void Record_NonWorksharedDocument_FailsWithoutWritingFile()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            Assert.IsFalse(doc.IsWorkshared);
            string outputPath = GetTempFilePath("non_workshared_record.json");

            bool ok = ElementsOnWorksetRecord.TryRecordToFile(doc, null!, outputPath, out ElementsOnWorkset? snapshot, out string? error);

            Assert.IsFalse(ok);
            Assert.IsNull(snapshot);
            Assert.IsFalse(string.IsNullOrWhiteSpace(error));
            Assert.IsFalse(File.Exists(outputPath));
        }

        [Test]
        public void Record_WorksharedDocument_WritesValidJsonSnapshot()
        {
            Document doc = OpenWorksharedTemplateCopy();
            Workset sourceWorkset = CreateUserWorkset(doc, "Arch-Walls");
            Wall wall = CreateWallOnWorkset(doc, sourceWorkset);
            string outputPath = GetTempFilePath("arch_walls.json");

            bool ok = ElementsOnWorksetRecord.TryRecordToFile(doc, sourceWorkset, outputPath, out ElementsOnWorkset? snapshot, out string? error);

            Assert.IsTrue(ok, error);
            Assert.IsNotNull(snapshot);
            Assert.IsTrue(File.Exists(outputPath));

            ElementsOnWorkset reloaded = ElementsOnWorkset.ByJSON(File.ReadAllText(outputPath));
            Assert.AreEqual("Arch-Walls", reloaded.WorksetName);
            Assert.AreEqual(sourceWorkset.UniqueId, reloaded.WorksetUniqueId);
            CollectionAssert.Contains(reloaded.ElementUniqueIds, wall.UniqueId);
        }

        [Test]
        public void Reload_NonWorksharedDocument_FailsBeforeFileIO()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            Assert.IsFalse(doc.IsWorkshared);

            ElementsOnWorksetReloadOutcome outcome = ElementsOnWorksetReload.ReloadFromJson(doc, "{ invalid }");

            Assert.IsFalse(outcome.Succeeded);
            StringAssert.Contains("workshared", outcome.ErrorMessage, "Non-workshared guard should fail before JSON parsing.");
        }

        [Test]
        public void Reload_MalformedJson_FailsFastWithTypedError()
        {
            Document doc = OpenWorksharedTemplateCopy();

            ElementsOnWorksetReloadOutcome outcome = ElementsOnWorksetReload.ReloadFromJson(doc, "{ not valid json");

            Assert.IsFalse(outcome.Succeeded);
            Assert.IsFalse(string.IsNullOrWhiteSpace(outcome.ErrorMessage));
        }

        [Test]
        public void Reload_EmptyElementUniqueIds_ReturnsCleanNoOpWithoutLog()
        {
            Document doc = OpenWorksharedTemplateCopy();
            var snapshot = new ElementsOnWorkset("Workset1", Guid.Empty, new List<string>());

            ElementsOnWorksetReloadOutcome outcome = ElementsOnWorksetReload.ReloadSnapshot(
                doc,
                snapshot,
                CurrentTestTempDirectory,
                "empty_noop");

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsTrue(outcome.IsNoOp);
            Assert.IsFalse(outcome.HasLogEntries);
            Assert.IsNull(outcome.LogFilePath);
        }

        [Test]
        public void Reload_UnresolvableSnapshot_FailsWithoutNotImplementedException()
        {
            Document doc = OpenWorksharedTemplateCopy();
            var snapshot = new ElementsOnWorkset(string.Empty, Guid.NewGuid(), new List<string> { "some-uid" });

            ElementsOnWorksetReloadOutcome outcome = ElementsOnWorksetReload.ReloadSnapshot(doc, snapshot);

            Assert.IsFalse(outcome.Succeeded);
            Assert.IsFalse(string.IsNullOrWhiteSpace(outcome.ErrorMessage));
        }

        [Test]
        public void Reload_OntoExistingWorkset_MovesElementsAndWritesLog()
        {
            Document doc = OpenWorksharedTemplateCopy();
            Workset targetWorkset = CreateUserWorkset(doc, "Target-WS");
            Workset otherWorkset = CreateUserWorkset(doc, "Other-WS");
            Wall wallToMove = CreateWallOnWorkset(doc, otherWorkset, yOffset: 0);
            Wall wallAlreadyThere = CreateWallOnWorkset(doc, targetWorkset, yOffset: 20);

            var snapshot = new ElementsOnWorkset(
                targetWorkset.Name,
                targetWorkset.UniqueId,
                new List<string> { wallToMove.UniqueId, wallAlreadyThere.UniqueId });

            ElementsOnWorksetReloadOutcome outcome = ElementsOnWorksetReload.ReloadSnapshot(
                doc,
                snapshot,
                CurrentTestTempDirectory,
                "reload_existing");

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsFalse(outcome.CreatedWorkset);
            CollectionAssert.AreEqual(new[] { wallToMove.UniqueId }, outcome.MovedUniqueIds);
            CollectionAssert.AreEqual(new[] { wallAlreadyThere.UniqueId }, outcome.AlreadyOnWorksetUniqueIds);
            Assert.AreEqual(targetWorkset.Id.IntegerValue, wallToMove.WorksetId.IntegerValue);

            Assert.IsNotNull(outcome.LogFilePath);
            Assert.IsTrue(File.Exists(outcome.LogFilePath!));
            JObject log = JObject.Parse(File.ReadAllText(outcome.LogFilePath!));
            CollectionAssert.AreEqual(new[] { wallToMove.UniqueId }, log["Elements Moved"]!.ToObject<List<string>>());
            Assert.IsEmpty(log["Errors"]!.ToObject<List<string>>()!);
        }

        [Test]
        public void Reload_MissingWorksetWithValidName_CreatesWorksetAndMovesElements()
        {
            Document doc = OpenWorksharedTemplateCopy();
            Workset otherWorkset = CreateUserWorkset(doc, "Source-WS");
            Wall wall = CreateWallOnWorkset(doc, otherWorkset);

            var snapshot = new ElementsOnWorkset(
                "NewlyCreated-WS",
                Guid.NewGuid(),
                new List<string> { wall.UniqueId });

            ElementsOnWorksetReloadOutcome outcome = ElementsOnWorksetReload.ReloadSnapshot(doc, snapshot);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsTrue(outcome.CreatedWorkset);
            Assert.AreEqual("NewlyCreated-WS", outcome.WorksetName);
            CollectionAssert.AreEqual(new[] { wall.UniqueId }, outcome.MovedUniqueIds);

            Workset? created = WorksetUtil.GetByName("NewlyCreated-WS", doc);
            Assert.IsNotNull(created);
            Assert.AreEqual(created!.Id.IntegerValue, wall.WorksetId.IntegerValue);
        }

        [Test]
        public void Reload_MissingAndGroupedElements_IsolatesFailuresWithoutAbortingBatch()
        {
            Document doc = OpenWorksharedTemplateCopy();
            Workset targetWorkset = CreateUserWorkset(doc, "Target-Isolation");
            Workset otherWorkset = CreateUserWorkset(doc, "Other-Isolation");
            Wall freeWall = CreateWallOnWorkset(doc, otherWorkset, yOffset: 0);
            Wall groupedWall = CreateWallOnWorkset(doc, otherWorkset, yOffset: 20);

            doc.ExecuteTransaction("Group Wall", FailurePipelines.DeleteAllWarningsRecorded(), () =>
            {
                doc.Create.NewGroup(new List<ElementId> { groupedWall.Id });
            });

            var snapshot = new ElementsOnWorkset(
                targetWorkset.Name,
                targetWorkset.UniqueId,
                new List<string> { freeWall.UniqueId, groupedWall.UniqueId, "missing-uid-999" });

            ElementsOnWorksetReloadOutcome outcome = ElementsOnWorksetReload.ReloadSnapshot(
                doc,
                snapshot,
                CurrentTestTempDirectory,
                "reload_isolated");

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            CollectionAssert.AreEqual(new[] { freeWall.UniqueId }, outcome.MovedUniqueIds);
            CollectionAssert.AreEqual(new[] { "missing-uid-999" }, outcome.MissingUniqueIds);
            CollectionAssert.AreEqual(new[] { groupedWall.UniqueId }, outcome.UnmodifiableUniqueIds);
            Assert.AreEqual(2, outcome.Errors.Count);
            Assert.AreEqual(targetWorkset.Id.IntegerValue, freeWall.WorksetId.IntegerValue);
            Assert.IsNotNull(outcome.LogFilePath);
            Assert.IsTrue(File.Exists(outcome.LogFilePath!));
        }

        [Test]
        public void WorksetElementUtility_SetWorkset_WithoutActiveTransaction_ThrowsInvalidOperationException()
        {
            Document doc = OpenWorksharedTemplateCopy();
            Workset targetWorkset = CreateUserWorkset(doc, "Guard-WS");
            Wall wall = CreateWallOnWorkset(doc, targetWorkset);

            Assert.IsFalse(doc.IsModifiable);
            Assert.Throws<InvalidOperationException>(() =>
                WorksetElementUtility.SetWorkset(new List<Element> { wall }, targetWorkset, doc));
        }
    }
}
