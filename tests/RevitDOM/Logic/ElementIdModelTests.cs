using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Platform.IO;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [UnitTest]
    public class ElementIdModelTests
    {
        [Test]
        public void StandardSymmetry_PositiveIdNonTemplate_SerializesAndDeserializesId()
        {
            // Arrange
            var model = new ElementIdModel
            {
                Id = 12345,
                IsTemplate = false,
                Name = "TestElement",
                Class = "Autodesk.Revit.DB.Wall",
                Category = "Walls",
                UniqueId = "abc-123-xyz"
            };

            // Act
            var json = Json.Encode(model);
            var decoded = Json.Decode(json);
            var roundTrip = ElementIdModel.ByJSON(json);

            // Assert
            Assert.IsNotNull(decoded, "Decoded object should not be null.");
            Assert.IsInstanceOf<JObject>(decoded, "Decoded object should be a JObject.");
            
            var jObj = (JObject)decoded!;
            Assert.IsTrue(jObj.ContainsKey("Id"), "JSON should contain the 'Id' property.");
            Assert.AreEqual(12345, (long)jObj["Id"]!, "Serialized ID should match original positive ID.");
            Assert.IsTrue(jObj.ContainsKey("UniqueId"), "JSON should contain the 'UniqueId' property.");
            Assert.AreEqual("abc-123-xyz", (string)jObj["UniqueId"]!, "Serialized UniqueId should match original.");

            Assert.IsNotNull(roundTrip, "Round-trip deserialized object should not be null.");
            Assert.AreEqual(12345, roundTrip!.Id, "Deserialized ID should match original positive ID.");
            Assert.AreEqual("abc-123-xyz", roundTrip.UniqueId, "Deserialized UniqueId should match original.");
        }

        [Test]
        public void TemplateIDOmission_PositiveIdTemplate_OmitsId()
        {
            // Arrange
            var model = new ElementIdModel
            {
                Id = 12345,
                IsTemplate = true,
                Name = "TestElement",
                Class = "Autodesk.Revit.DB.Wall",
                Category = "Walls",
                UniqueId = "abc-123-xyz"
            };

            // Act
            var shouldSerializeId = model.ShouldSerializeId();
            var shouldSerializeUniqueId = model.ShouldSerializeUniqueId();
            var json = Json.Encode(model);
            var decoded = Json.Decode(json);
            var roundTrip = ElementIdModel.ByJSON(json);

            // Assert
            Assert.IsFalse(shouldSerializeId, "ShouldSerializeId should return false for a positive ID in a template.");
            Assert.IsFalse(shouldSerializeUniqueId, "ShouldSerializeUniqueId should return false for a template.");
            
            Assert.IsNotNull(decoded, "Decoded object should not be null.");
            Assert.IsInstanceOf<JObject>(decoded, "Decoded object should be a JObject.");
            
            var jObj = (JObject)decoded!;
            Assert.IsFalse(jObj.ContainsKey("Id"), "JSON should not contain the 'Id' property when IsTemplate is true and ID is positive.");
            Assert.IsFalse(jObj.ContainsKey("UniqueId"), "JSON should not contain the 'UniqueId' property when IsTemplate is true.");

            Assert.IsNotNull(roundTrip, "Round-trip deserialized object should not be null.");
            Assert.AreEqual(0, roundTrip!.Id, "Deserialized ID should evaluate to default (0) because it was omitted during serialization.");
            Assert.IsNull(roundTrip.UniqueId, "Deserialized UniqueId should evaluate to null because it was omitted during serialization.");
        }

        [Test]
        public void BuiltInPreservation_NegativeIdTemplate_PreservesId()
        {
            // Arrange
            var model = new ElementIdModel
            {
                Id = -2000100, // Built-in category element ID
                IsTemplate = true,
                Name = "Walls",
                Class = "Autodesk.Revit.DB.Category",
                Category = ""
            };

            // Act
            var shouldSerializeId = model.ShouldSerializeId();
            var json = Json.Encode(model);
            var decoded = Json.Decode(json);
            var roundTrip = ElementIdModel.ByJSON(json);

            // Assert
            Assert.IsTrue(shouldSerializeId, "ShouldSerializeId should return true for a negative ID in a template.");
            
            Assert.IsNotNull(decoded, "Decoded object should not be null.");
            Assert.IsInstanceOf<JObject>(decoded, "Decoded object should be a JObject.");
            
            var jObj = (JObject)decoded!;
            Assert.IsTrue(jObj.ContainsKey("Id"), "JSON should contain the 'Id' property even if IsTemplate is true for negative IDs.");
            Assert.AreEqual(-2000100, (long)jObj["Id"]!, "Serialized ID should match original negative ID.");

            Assert.IsNotNull(roundTrip, "Round-trip deserialized object should not be null.");
            Assert.AreEqual(-2000100, roundTrip!.Id, "Deserialized ID should match original negative ID.");
        }

        #region Canonical Cross-Document Equality, Hashing & SameDocumentComparer Tests

        [Test]
        public void FamilyName_OmittedFromJsonWhenNull_IncludedWhenPopulated()
        {
            var withoutFamily = new ElementIdModel
            {
                Id = 100,
                Name = "Level 1",
                Class = "Autodesk.Revit.DB.Level"
            };
            var jsonWithout = (JObject)Json.Decode(Json.Encode(withoutFamily))!;
            Assert.IsFalse(jsonWithout.ContainsKey("FamilyName"), "Null FamilyName must be omitted from JSON.");

            var withFamily = new ElementIdModel
            {
                Id = 200,
                Name = "Standard",
                Class = "Autodesk.Revit.DB.FamilySymbol",
                Category = "Doors",
                FamilyName = "Single-Flush"
            };
            var jsonWith = Json.Encode(withFamily);
            var objWith = (JObject)Json.Decode(jsonWith)!;
            Assert.AreEqual("Single-Flush", (string?)objWith["FamilyName"]);
            Assert.AreEqual("Single-Flush", ElementIdModel.ByJSON(jsonWith)?.FamilyName);
        }

        [Test]
        public void ShouldSerializeUniqueId_AllowsShortAndQualifiedSharedParameterElement()
        {
            var shortName = new ElementIdModel { Class = "SharedParameterElement", UniqueId = "11111111-1111-1111-1111-111111111111", IsTemplate = true };
            var qualified = new ElementIdModel { Class = "Autodesk.Revit.DB.SharedParameterElement", UniqueId = "11111111-1111-1111-1111-111111111111", IsTemplate = true };
            var regular = new ElementIdModel { Class = "Autodesk.Revit.DB.Wall", UniqueId = "doc-local-uid", IsTemplate = true };

            Assert.IsTrue(shortName.ShouldSerializeUniqueId());
            Assert.IsTrue(qualified.ShouldSerializeUniqueId());
            Assert.IsFalse(regular.ShouldSerializeUniqueId());
        }

        [Test]
        public void Equals_CanonicalNameKey_IgnoresDistinctUniqueIdsPositiveIdsAndAliases_AndNormalizesClassAndWhitespace()
        {
            var docA = new ElementIdModel
            {
                UniqueId = "UID-DOC-A",
                Id = 100,
                Name = "  Generic Wall  ",
                Class = "  Wall  ",
                Category = "  Walls ",
                Aliases = new List<string> { "Old Wall" }
            };
            var docB = new ElementIdModel
            {
                UniqueId = "UID-DOC-B",
                Id = 999,
                Name = "generic wall",
                Class = "Autodesk.Revit.DB.Wall",
                Category = "WALLS",
                Aliases = new List<string> { "Different Alias" }
            };

            Assert.IsTrue(docA.Equals(docB));
            Assert.IsTrue(docA == docB);
            Assert.IsFalse(docA != docB);
            Assert.AreEqual(docA.GetHashCode(), docB.GetHashCode());

            // Aliases must NOT participate in canonical value equality
            var aliasOnly = new ElementIdModel
            {
                Name = "Old Wall",
                Class = "Autodesk.Revit.DB.Wall",
                Category = "Walls"
            };
            Assert.IsFalse(docA.Equals(aliasOnly));
            Assert.IsFalse(aliasOnly.Equals(docA));

            // Category mismatch prevents equality
            var wrongCategory = new ElementIdModel
            {
                Name = "Generic Wall",
                Class = "Autodesk.Revit.DB.Wall",
                Category = "Doors"
            };
            Assert.IsFalse(docA.Equals(wrongCategory));
        }

        [Test]
        public void Equals_FamilyName_DisambiguatesCollidingFamilySymbolNames()
        {
            var famA = new ElementIdModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.FamilySymbol",
                Category = "Doors",
                FamilyName = "Single-Flush"
            };
            var famASpaced = new ElementIdModel
            {
                Name = "  standard ",
                Class = "FamilySymbol",
                Category = " doors ",
                FamilyName = "  single-flush  "
            };
            var famB = new ElementIdModel
            {
                Name = "Standard",
                Class = "Autodesk.Revit.DB.FamilySymbol",
                Category = "Doors",
                FamilyName = "Double-Flush"
            };

            Assert.IsTrue(famA.Equals(famASpaced));
            Assert.AreEqual(famA.GetHashCode(), famASpaced.GetHashCode());
            Assert.IsFalse(famA.Equals(famB));
        }

        [Test]
        public void Equals_ExcludesInvalidMinusOne_PreservesBuiltInIdsLessThanMinusOne()
        {
            // -1 is normalized to 0; -2 and below are preserved built-in IDs
            var namedInvalid = new ElementIdModel { Id = -1, Name = "Door Standard", Class = "FamilyInstance" };
            var namedZero = new ElementIdModel { Id = 0, Name = "door standard", Class = "Autodesk.Revit.DB.FamilyInstance" };
            var namedMinusTwo = new ElementIdModel { Id = -2, Name = "Door Standard", Class = "FamilyInstance" };

            Assert.IsTrue(namedInvalid.Equals(namedZero));
            Assert.AreEqual(namedInvalid.GetHashCode(), namedZero.GetHashCode());
            Assert.IsFalse(namedInvalid.Equals(namedMinusTwo));

            // Empty Name falls back to UniqueId, else Id < -1 + normalized Class
            var builtIn1 = new ElementIdModel { Id = -2000100, Class = "Category" };
            var builtIn2 = new ElementIdModel { Id = -2000100, Class = "Autodesk.Revit.DB.Category" };
            var builtInOther = new ElementIdModel { Id = -2000101, Class = "Autodesk.Revit.DB.Category" };
            Assert.IsTrue(builtIn1.Equals(builtIn2));
            Assert.AreEqual(builtIn1.GetHashCode(), builtIn2.GetHashCode());
            Assert.IsFalse(builtIn1.Equals(builtInOther));

            var uid1 = new ElementIdModel { UniqueId = "  GUID-ABC ", Id = 10, Class = "Wall" };
            var uid2 = new ElementIdModel { UniqueId = "guid-abc", Id = 20, Class = "Autodesk.Revit.DB.Wall" };
            var uidDiff = new ElementIdModel { UniqueId = "guid-xyz", Id = 10, Class = "Autodesk.Revit.DB.Wall" };
            Assert.IsTrue(uid1.Equals(uid2));
            Assert.AreEqual(uid1.GetHashCode(), uid2.GetHashCode());
            Assert.IsFalse(uid1.Equals(uidDiff));

            var emptyInvalid = new ElementIdModel { Id = -1 };
            var emptyDefault = new ElementIdModel();
            Assert.IsTrue(emptyInvalid.Equals(emptyDefault));
            Assert.AreEqual(emptyInvalid.GetHashCode(), emptyDefault.GetHashCode());
        }

        [Test]
        public void Equals_IsTransitive_AcrossNameUniqueIdAndAliases()
        {
            var a = new ElementIdModel { UniqueId = "UID-1", Name = "Wall_A", Class = "Wall", Category = "Walls", Aliases = new List<string> { "Wall_B" } };
            var b = new ElementIdModel { UniqueId = "UID-2", Name = "Wall_A", Class = "Autodesk.Revit.DB.Wall", Category = "Walls" };
            var c = new ElementIdModel { UniqueId = "UID-3", Name = "wall_a", Class = "Wall", Category = "walls" };

            Assert.IsTrue(a.Equals(b));
            Assert.IsTrue(b.Equals(c));
            Assert.IsTrue(a.Equals(c));
            Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
            Assert.AreEqual(b.GetHashCode(), c.GetHashCode());

            // Non-overlapping Name-only and UniqueId-only must not form an intransitive chain
            var nameOnly = new ElementIdModel { Name = "Wall_A", Class = "Wall" };
            var uidOnly = new ElementIdModel { UniqueId = "UID-1", Class = "Wall" };
            Assert.IsFalse(a.Equals(uidOnly));
            Assert.IsFalse(uidOnly.Equals(nameOnly));
        }

        [Test]
        public void DictionaryLookup_ElementIdModel_SucceedsAcrossDocsAndWhitespace()
        {
            var key1 = new ElementIdModel { UniqueId = "uid-a", Id = 101, Name = "  Wall_A ", Class = "Wall", Category = "Walls" };
            var key2 = new ElementIdModel { UniqueId = "uid-b", Id = 999, Name = "wall_a", Class = "Autodesk.Revit.DB.Wall", Category = "walls" };

            var dict = new Dictionary<ElementIdModel, string>
            {
                { key1, "WinningValue" }
            };

            Assert.IsTrue(dict.ContainsKey(key2));
            Assert.AreEqual("WinningValue", dict[key2]);
        }

        [Test]
        public void SameDocumentComparer_KeepsCollidingNamedElementsDistinct_AndEquatesSameUidOrPositiveId()
        {
            var elem1001 = new ElementIdModel { Id = 1001, Name = "Running Section", Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Detail Items" };
            var elem1002 = new ElementIdModel { Id = 1002, Name = "Running Section", Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Detail Items" };
            var elem1001Copy = new ElementIdModel { Id = 1001, Name = "Running Section", Class = "Autodesk.Revit.DB.FamilySymbol", Category = "Detail Items" };

            Assert.IsFalse(ElementIdModel.SameDocumentComparer.Equals(elem1001, elem1002));
            Assert.IsTrue(ElementIdModel.SameDocumentComparer.Equals(elem1001, elem1001Copy));
            Assert.AreEqual(
                ElementIdModel.SameDocumentComparer.GetHashCode(elem1001),
                ElementIdModel.SameDocumentComparer.GetHashCode(elem1001Copy));

            var uidA = new ElementIdModel { Id = 1001, UniqueId = "uid-a", Name = "Running Section", Class = "Autodesk.Revit.DB.FamilySymbol" };
            var uidB = new ElementIdModel { Id = 1001, UniqueId = "uid-b", Name = "Running Section", Class = "Autodesk.Revit.DB.FamilySymbol" };
            var uidACopy = new ElementIdModel { Id = 9999, UniqueId = "  UID-A ", Name = "Renamed", Class = "Autodesk.Revit.DB.FamilySymbol" };

            Assert.IsFalse(ElementIdModel.SameDocumentComparer.Equals(uidA, uidB));
            Assert.IsFalse(ElementIdModel.SameDocumentComparer.Equals(uidA, elem1001));
            Assert.IsTrue(ElementIdModel.SameDocumentComparer.Equals(uidA, uidACopy));
            Assert.AreEqual(
                ElementIdModel.SameDocumentComparer.GetHashCode(uidA),
                ElementIdModel.SameDocumentComparer.GetHashCode(uidACopy));
        }

        #endregion
    }
}
