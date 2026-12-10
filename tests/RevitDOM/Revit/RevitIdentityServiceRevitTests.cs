using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class RevitIdentityServiceRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ResolveElement_ByUniqueId_ResolvesCorrectElement()
        {
            WithRolledBackDocument(doc =>
            {
                Element? defaultLevel = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .FirstOrDefault();

                Assert.IsNotNull(defaultLevel, "A default Level element should exist in the project.");

                var service = new RevitIdentityService();
                ElementIdModel model = service.ToModel(defaultLevel!.Id, doc);

                // Act
                Element resolvedElem = service.ResolveElement(model, doc);

                // Assert
                Assert.IsNotNull(resolvedElem, "ResolveElement should resolve the element.");
                Assert.AreEqual(defaultLevel.UniqueId, resolvedElem.UniqueId, "Resolved element UniqueId should match.");
            });
        }

        [Test]
        public void ResolveElement_ByStandardIdFallback_ResolvesCorrectElement()
        {
            WithRolledBackDocument(doc =>
            {
                Element? defaultLevel = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .FirstOrDefault();

                Assert.IsNotNull(defaultLevel, "A default Level element should exist.");

                long idVal = 0;
                var valueProp = defaultLevel!.Id.GetType().GetProperty("Value");
                if (valueProp != null)
                {
                    idVal = (long)valueProp.GetValue(defaultLevel.Id)!;
                }
                else
                {
                    var integerValueProp = defaultLevel.Id.GetType().GetProperty("IntegerValue");
                    if (integerValueProp != null)
                    {
                        idVal = Convert.ToInt64(integerValueProp.GetValue(defaultLevel.Id));
                    }
                }

                var model = new ElementIdModel
                {
                    Id = idVal,
                    Class = defaultLevel.GetType().FullName ?? string.Empty,
                    Name = defaultLevel.Name,
                    UniqueId = null // Force standard ID fallback
                };

                var service = new RevitIdentityService();

                // Act
                Element resolvedElem = service.ResolveElement(model, doc);

                // Assert
                Assert.IsNotNull(resolvedElem, "ResolveElement should resolve by standard ID fallback.");
                Assert.AreEqual(defaultLevel.Id, resolvedElem.Id, "Resolved element ID should match.");
            });
        }

        [Test]
        public void ResolveElementId_ByBuiltInParameterIntercept_ResolvesCorrectElementId()
        {
            var model = new ElementIdModel
            {
                Name = "BuiltInParameter.WALL_USER_HEIGHT_PARAM",
                Class = "Autodesk.Revit.DB.BuiltInParameter",
                Id = -1
            };

            var service = new RevitIdentityService();

            // Act
            ElementId resolvedId = service.ResolveElementId(model, null!);

            // Assert
#if REVIT2023
            Assert.AreEqual((int)BuiltInParameter.WALL_USER_HEIGHT_PARAM, resolvedId.IntegerValue);
#else
            Assert.AreEqual((long)BuiltInParameter.WALL_USER_HEIGHT_PARAM, resolvedId.Value);
#endif
        }

        [Test]
        public void ToModel_FromElementId_PopulatesCorrectModelFields()
        {
            WithRolledBackDocument(doc =>
            {
                Element? defaultLevel = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .FirstOrDefault();

                Assert.IsNotNull(defaultLevel, "A default Level element should exist.");

                var service = new RevitIdentityService();

                // Act
                ElementIdModel model = service.ToModel(defaultLevel!.Id, doc);

                // Assert
                Assert.IsNotNull(model);
                Assert.AreEqual(defaultLevel.Name, model.Name);
                Assert.AreEqual(defaultLevel.GetType().FullName, model.Class);
                Assert.AreEqual(defaultLevel.UniqueId, model.UniqueId);
            });
        }

        [Test]
        public void ResolveElement_WhenIsTemplateTrue_IgnoresPositiveId_AllowsNegativeBuiltInId()
        {
            WithRolledBackDocument(doc =>
            {
                Element? defaultLevel = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .FirstOrDefault();
                Assert.IsNotNull(defaultLevel, "A default Level element should exist.");

#if REVIT2023
                long levelIdVal = defaultLevel!.Id.IntegerValue;
#else
                long levelIdVal = defaultLevel!.Id.Value;
#endif
                Assert.Greater(levelIdVal, 0);

                var service = new RevitIdentityService();

                // Template with positive ID: must return null (guard prevents ID lookup)
                var modelPosTemplate = new ElementIdModel { Id = levelIdVal, IsTemplate = true };
                Assert.IsNull(service.ResolveElement(modelPosTemplate, doc), "Template positive ID lookup must be ignored.");

                // Non-template with positive ID: must resolve
                var modelPosNonTemplate = new ElementIdModel { Id = levelIdVal, IsTemplate = false };
                Assert.AreEqual(defaultLevel.Id, service.ResolveElement(modelPosNonTemplate, doc)?.Id, "Non-template positive ID lookup must succeed.");

                // Template with negative built-in ID: must resolve via ResolveElementId
                var modelNegTemplate = new ElementIdModel { Id = (long)BuiltInCategory.OST_Walls, IsTemplate = true };
                ElementId resolvedNegId = service.ResolveElementId(modelNegTemplate, doc);
#if REVIT2023
                Assert.AreEqual((int)BuiltInCategory.OST_Walls, resolvedNegId.IntegerValue, "Template negative built-in ID lookup must succeed.");
#else
                Assert.AreEqual((long)BuiltInCategory.OST_Walls, resolvedNegId.Value, "Template negative built-in ID lookup must succeed.");
#endif
            });
        }
    }
}
