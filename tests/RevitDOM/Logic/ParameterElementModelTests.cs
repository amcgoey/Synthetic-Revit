using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [UnitTest]
    public class ParameterElementModelTests
    {
        [Test]
        public void SharedParameterMetadata_DefaultsToNull()
        {
            var model = new ParameterElementModel();

            Assert.IsNull(model.SharedParameterGuid);
            Assert.IsNull(model.ParameterGroup);
            Assert.IsNull(model.ParameterType);
        }

        [Test]
        public void SharedParameterMetadata_RoundTripsThroughPocoJsonSerializerAndDeepClone()
        {
            var original = new ParameterElementModel
            {
                Name = "BIM_Maint_Schedule",
                Class = "Autodesk.Revit.DB.SharedParameterElement",
                SharedParameterGuid = "12345678-1234-1234-1234-1234567890ab",
                ParameterGroup = "autodesk.parameter.group:data-1.0.0",
                ParameterType = "autodesk.spec:spec.string-2.0.0",
                IsInstanceBinding = true
            };

            string json = PocoJsonSerializer.ToJson(new List<ObjectModel> { original });
            var deserialized = PocoJsonSerializer.FromJson(json)
                .OfType<ParameterElementModel>()
                .Single();
            ParameterElementModel cloned = original.DeepClone();

            Assert.AreEqual("12345678-1234-1234-1234-1234567890ab", deserialized.SharedParameterGuid);
            Assert.AreEqual("autodesk.parameter.group:data-1.0.0", deserialized.ParameterGroup);
            Assert.AreEqual("autodesk.spec:spec.string-2.0.0", deserialized.ParameterType);

            Assert.AreEqual("12345678-1234-1234-1234-1234567890ab", cloned.SharedParameterGuid);
            Assert.AreEqual("autodesk.parameter.group:data-1.0.0", cloned.ParameterGroup);
            Assert.AreEqual("autodesk.spec:spec.string-2.0.0", cloned.ParameterType);
        }
    }
}
