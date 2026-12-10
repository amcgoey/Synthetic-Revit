using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.Worksets.Models;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [UnitTest]
    public class ElementsOnWorksetTests
    {
        [Test]
        public void ByJSON_WithLegacySnapshotPayload_PreservesExactPropertyNamesAndValues()
        {
            Guid worksetGuid = new Guid("11111111-2222-3333-4444-555555555555");
            string legacyJson = @"{
  ""WorksetName"": ""Architecture"",
  ""WorksetUniqueId"": ""11111111-2222-3333-4444-555555555555"",
  ""ElementUniqueIds"": [
    ""elem-uid-001"",
    ""elem-uid-002""
  ]
}";

            ElementsOnWorkset snapshot = ElementsOnWorkset.ByJSON(legacyJson);

            Assert.IsNotNull(snapshot);
            Assert.AreEqual("Architecture", snapshot.WorksetName);
            Assert.AreEqual(worksetGuid, snapshot.WorksetUniqueId);
            CollectionAssert.AreEqual(new[] { "elem-uid-001", "elem-uid-002" }, snapshot.ElementUniqueIds);

            string roundTripped = snapshot.ToJSON();
            JObject parsed = JObject.Parse(roundTripped);
            CollectionAssert.AreEquivalent(
                new[] { "WorksetName", "WorksetUniqueId", "ElementUniqueIds" },
                parsed.Properties().Select(p => p.Name));
            Assert.AreEqual("Architecture", (string?)parsed["WorksetName"]);
            Assert.AreEqual(worksetGuid.ToString(), (string?)parsed["WorksetUniqueId"]);
            CollectionAssert.AreEqual(
                new[] { "elem-uid-001", "elem-uid-002" },
                parsed["ElementUniqueIds"]!.ToObject<List<string>>());
        }

        [Test]
        public void ByJSON_WithNullCollectionsInLegacyPayload_InitializesEmptyElementList()
        {
            string json = @"{
  ""WorksetName"": null,
  ""WorksetUniqueId"": ""00000000-0000-0000-0000-000000000000"",
  ""ElementUniqueIds"": null
}";

            ElementsOnWorkset snapshot = ElementsOnWorkset.ByJSON(json);

            Assert.IsNotNull(snapshot);
            Assert.AreEqual(string.Empty, snapshot.WorksetName);
            Assert.AreEqual(Guid.Empty, snapshot.WorksetUniqueId);
            Assert.IsNotNull(snapshot.ElementUniqueIds);
            Assert.IsEmpty(snapshot.ElementUniqueIds);
        }

        [Test]
        public void Add_AppendsUniqueIdAndReturnsSameInstanceForChaining()
        {
            var snapshot = new ElementsOnWorkset();

            ElementsOnWorkset chained = snapshot.Add("uid-1").Add("uid-2");

            Assert.AreSame(snapshot, chained);
            CollectionAssert.AreEqual(new[] { "uid-1", "uid-2" }, snapshot.ElementUniqueIds);
        }

        [Test]
        public void TryByJSON_WithMalformedJson_ReturnsFalseAndErrorMessage()
        {
            bool ok = ElementsOnWorkset.TryByJSON("{ not valid json", out ElementsOnWorkset? snapshot, out string? error);

            Assert.IsFalse(ok);
            Assert.IsNull(snapshot);
            Assert.IsFalse(string.IsNullOrWhiteSpace(error));
        }

        [Test]
        public void ReloadOutcome_ToLogJson_IncludesElementsMovedAndErrorsKeysWhenNonEmpty()
        {
            var outcome = new ElementsOnWorksetReloadOutcome
            {
                Succeeded = true,
                WorksetName = "Architecture",
                MovedUniqueIds = new List<string> { "uid-1", "uid-2" },
                AlreadyOnWorksetUniqueIds = new List<string> { "uid-3" },
                Errors = new List<string> { "Element missing from project: uid-4" }
            };

            Assert.IsTrue(outcome.HasLogEntries);
            JObject log = JObject.Parse(outcome.ToLogJson());
            CollectionAssert.AreEquivalent(new[] { "Elements Moved", "Errors" }, log.Properties().Select(p => p.Name));
            CollectionAssert.AreEqual(new[] { "uid-1", "uid-2" }, log["Elements Moved"]!.ToObject<List<string>>());
            CollectionAssert.AreEqual(new[] { "Element missing from project: uid-4" }, log["Errors"]!.ToObject<List<string>>());
        }

        [Test]
        public void ReloadOutcome_HasLogEntries_IsFalseWhenNoMovesAndNoErrors()
        {
            var outcome = new ElementsOnWorksetReloadOutcome
            {
                Succeeded = true,
                IsNoOp = true,
                AlreadyOnWorksetUniqueIds = new List<string> { "uid-3" }
            };

            Assert.IsFalse(outcome.HasLogEntries);
        }
    }
}
