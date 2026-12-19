using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [UnitTest]
    public class ParameterIdModelTests
    {
        [Test]
        public void ShouldSerializeId_TemplateMode_SuppressesNonNegativeAndMinusOne_PreservesBuiltInIdsBelowMinusOne()
        {
            var builtIn = new ParameterIdModel { BuiltInParameterName = "VIEW_SCALE", Id = -1005150, IsTemplate = true };
            var invalidSentinel = new ParameterIdModel { Name = "Invalid", Id = -1, IsTemplate = true };
            var zeroId = new ParameterIdModel { Name = "Zero", Id = 0, IsTemplate = true };
            var positiveId = new ParameterIdModel { Name = "CustomParam", Id = 54321, IsTemplate = true };
            var livePositiveId = new ParameterIdModel { Name = "CustomParam", Id = 54321, IsTemplate = false };

            JObject builtInJson = JObject.Parse(JsonConvert.SerializeObject(builtIn));
            JObject invalidJson = JObject.Parse(JsonConvert.SerializeObject(invalidSentinel));
            JObject zeroJson = JObject.Parse(JsonConvert.SerializeObject(zeroId));
            JObject positiveJson = JObject.Parse(JsonConvert.SerializeObject(positiveId));
            JObject liveJson = JObject.Parse(JsonConvert.SerializeObject(livePositiveId));

            Assert.IsTrue(builtInJson.ContainsKey("Id"));
            Assert.AreEqual(-1005150L, (long)builtInJson["Id"]!);
            Assert.IsFalse(invalidJson.ContainsKey("Id"), "Id == -1 must be suppressed in template mode.");
            Assert.IsFalse(zeroJson.ContainsKey("Id"), "Id == 0 must be suppressed in template mode.");
            Assert.IsFalse(positiveJson.ContainsKey("Id"), "Positive Id must be suppressed in template mode.");
            Assert.IsTrue(liveJson.ContainsKey("Id"), "Positive Id must be preserved when IsTemplate == false.");
            Assert.AreEqual(54321L, (long)liveJson["Id"]!);
            Assert.IsFalse(builtInJson.ContainsKey("IsTemplate"), "IsTemplate must be JsonIgnore.");
            Assert.IsFalse(builtInJson.ContainsKey("SharedGuid"), "Null SharedGuid must be omitted.");
            Assert.IsFalse(builtInJson.ContainsKey("Name"), "Null Name must be omitted.");
            Assert.IsFalse(builtInJson.ContainsKey("StorageType"), "Null StorageType must be omitted.");
        }

        [Test]
        public void EqualsAndGetHashCode_CanonicalKeyIgnoresPositiveIdsAndMinusOne_NormalizesWhitespaceAndCase()
        {
            var a = new ParameterIdModel
            {
                BuiltInParameterName = "  VIEW_SCALE ",
                SharedGuid = null,
                Name = " View Scale ",
                StorageType = "Integer",
                Id = 1001
            };
            var b = new ParameterIdModel
            {
                BuiltInParameterName = "view_scale",
                SharedGuid = "   ",
                Name = "view scale",
                StorageType = "integer",
                Id = -1
            };
            var c = new ParameterIdModel
            {
                BuiltInParameterName = "VIEW_SCALE",
                SharedGuid = "",
                Name = "VIEW SCALE",
                StorageType = "INTEGER",
                Id = 0
            };

            Assert.IsTrue(a.Equals(b));
            Assert.IsTrue(b.Equals(c));
            Assert.IsTrue(a.Equals(c), "Equality must be transitive.");
            Assert.IsTrue(a == b);
            Assert.IsFalse(a != b);
            Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
            Assert.AreEqual(b.GetHashCode(), c.GetHashCode());

            var dict = new Dictionary<ParameterIdModel, string> { [a] = "matched" };
            Assert.AreEqual("matched", dict[b]);
            Assert.AreEqual("matched", dict[c]);
        }

        [Test]
        public void Equals_DistinguishesBuiltInIdBelowMinusOne_SharedGuid_Name_AndStorageType()
        {
            var baseModel = new ParameterIdModel
            {
                BuiltInParameterName = "VIEW_SCALE",
                SharedGuid = "a1b2c3d4-e5f6-4789-9012-abcdef123456",
                Name = "Custom",
                StorageType = "String",
                Id = -1005150
            };

            var diffBuiltInName = new ParameterIdModel
            {
                BuiltInParameterName = "VIEW_DETAIL_LEVEL",
                SharedGuid = baseModel.SharedGuid,
                Name = baseModel.Name,
                StorageType = baseModel.StorageType,
                Id = baseModel.Id
            };
            var diffGuid = new ParameterIdModel
            {
                BuiltInParameterName = baseModel.BuiltInParameterName,
                SharedGuid = "00000000-0000-0000-0000-000000000001",
                Name = baseModel.Name,
                StorageType = baseModel.StorageType,
                Id = baseModel.Id
            };
            var diffName = new ParameterIdModel
            {
                BuiltInParameterName = baseModel.BuiltInParameterName,
                SharedGuid = baseModel.SharedGuid,
                Name = "Other",
                StorageType = baseModel.StorageType,
                Id = baseModel.Id
            };
            var diffStorageType = new ParameterIdModel
            {
                BuiltInParameterName = baseModel.BuiltInParameterName,
                SharedGuid = baseModel.SharedGuid,
                Name = baseModel.Name,
                StorageType = "Double",
                Id = baseModel.Id
            };
            var diffBuiltInId = new ParameterIdModel
            {
                BuiltInParameterName = baseModel.BuiltInParameterName,
                SharedGuid = baseModel.SharedGuid,
                Name = baseModel.Name,
                StorageType = baseModel.StorageType,
                Id = -1011002
            };

            Assert.AreNotEqual(baseModel, diffBuiltInName);
            Assert.AreNotEqual(baseModel, diffGuid);
            Assert.AreNotEqual(baseModel, diffName);
            Assert.AreNotEqual(baseModel, diffStorageType);
            Assert.AreNotEqual(baseModel, diffBuiltInId);
            Assert.IsFalse(baseModel.Equals(null));
            Assert.IsFalse(baseModel == null);
            Assert.IsTrue(baseModel != null);
        }

        [Test]
        public void ParameterModel_SerializesSingleParameterIdIdentity_AndPropagatesIsTemplate()
        {
            var model = new ParameterModel
            {
                ParameterId = new ParameterIdModel
                {
                    Name = "CustomNote",
                    StorageType = "String",
                    Id = 4567
                },
                Value = "hello",
                IsReadOnly = false,
                IsTemplate = true
            };

            Assert.IsTrue(model.ParameterId.IsTemplate);
            JObject json = JObject.Parse(ParameterModel.ToJSON(model));

            Assert.IsTrue(json.ContainsKey("ParameterId"));
            Assert.IsFalse(json.ContainsKey("Name"));
            Assert.IsFalse(json.ContainsKey("StorageType"));
            Assert.IsFalse(json.ContainsKey("Id"));
            Assert.IsFalse(json.ContainsKey("GUID"));
            Assert.IsFalse(json.ContainsKey("IsShared"));
            Assert.IsFalse(((JObject)json["ParameterId"]!).ContainsKey("Id"),
                "Positive ParameterId.Id must be suppressed when ParameterModel.IsTemplate is true.");
        }
    }
}
