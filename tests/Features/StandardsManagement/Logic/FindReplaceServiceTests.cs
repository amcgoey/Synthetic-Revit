using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;
using Synthetic.Features.StandardsManagement;

namespace SyntheticTests.Features.StandardsManagement
{
    [TestFixture]
    [UnitTest]
    public class FindReplaceServiceTests
    {
        private FindReplaceService _service = null!;

        [SetUp]
        public void Setup()
        {
            _service = new FindReplaceService();
        }

        [Test]
        public void Execute_NullOrEmptyFindText_DoesNotModifyAndReturnsEmpty()
        {
            // Arrange
            var elements = new List<ElementModel>
            {
                new ElementModel { Name = "OldName" }
            };

            // Act
            var result = _service.Execute(elements, "", "NewName", true, true);

            // Assert
            Assert.IsEmpty(result);
            Assert.AreEqual("OldName", elements[0].Name);
        }

        [Test]
        public void Execute_SearchElementNames_ReplacesMatchCaseInsensitively()
        {
            // Arrange
            var elements = new List<ElementModel>
            {
                new ElementModel { Name = "Wall-Type-A" },
                new ElementModel { Name = "Other-Type" }
            };

            // Act
            var result = _service.Execute(elements, "type-a", "Type-X", true, false);

            // Assert
            Assert.AreEqual(1, result.Count);
            Assert.IsTrue(result.Contains(elements[0]));
            Assert.AreEqual("Wall-Type-X", elements[0].Name);
            Assert.AreEqual("Other-Type", elements[1].Name);
        }

        [Test]
        public void Execute_SearchParameterValues_ReplacesMatchInEditableParameters()
        {
            // Arrange
            var param1 = new ParameterModel(new ParameterIdModel { Name = "Comments", StorageType = "String", Id = 1 }, "Legacy value", null, false);
            var param2 = new ParameterModel(new ParameterIdModel { Name = "Mark", StorageType = "String", Id = 2 }, "ReadOnly value", null, true); // ReadOnly
            var element = new ElementModel
            {
                Name = "Wall",
                Parameters = new List<ParameterModel> { param1, param2 }
            };

            // Act
            var result = _service.Execute(new[] { element }, "value", "val", false, true);

            // Assert
            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("Legacy val", param1.Value);
            Assert.AreEqual("ReadOnly value", param2.Value);
        }

        [Test]
        public void Execute_SearchBoth_ReplacesBothNamesAndParams()
        {
            // Arrange
            var param = new ParameterModel(new ParameterIdModel { Name = "Comments", StorageType = "String", Id = 1 }, "Text value", null, false);
            var element = new ElementModel
            {
                Name = "Wall-value",
                Parameters = new List<ParameterModel> { param }
            };

            // Act
            var result = _service.Execute(new[] { element }, "value", "val", true, true);

            // Assert
            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("Wall-val", element.Name);
            Assert.AreEqual("Text val", param.Value);
        }
    }
}
