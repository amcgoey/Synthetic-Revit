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
                Element resolvedElem = service.ResolveElement(model, doc, IdentityMatchMode.SameDocument);

                // Assert
                Assert.IsNotNull(resolvedElem, "ResolveElement should resolve by standard ID fallback in SameDocument mode.");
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

                // Non-template with positive ID under default CrossDocument mode: must be ignored
                var modelPosNonTemplate = new ElementIdModel { Id = levelIdVal, IsTemplate = false };
                Assert.IsNull(service.ResolveElement(modelPosNonTemplate, doc), "CrossDocument mode must ignore positive IDs even when IsTemplate is false.");

                // Non-template with positive ID under opt-in SameDocument mode: must resolve
                Assert.AreEqual(defaultLevel.Id, service.ResolveElement(modelPosNonTemplate, doc, IdentityMatchMode.SameDocument)?.Id, "SameDocument non-template positive ID lookup must succeed.");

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

        [Test]
        public void ToModel_AndPopulate_EmitSharedParameterGuid_AndFamilySymbolFamilyNameOnly()
        {
            WithRolledBackDocument(doc =>
            {
                string originalSharedParamsFile = App.SharedParametersFilename;
                string tempFilePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sp_413_" + Guid.NewGuid().ToString("N") + ".txt");

                try
                {
                    System.IO.File.WriteAllText(tempFilePath, "# This is a Revit shared parameter file.\r\n*META\tVERSION\tMINVERSION\r\nMETA\t2\t1\r\n*GROUP\tID\tNAME\r\n*PARAM\tGUID\tNAME\tDATATYPE\tDATAGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tCOLUMNHEADER\r\n");
                    App.SharedParametersFilename = tempFilePath;

                    DefinitionFile defFile = App.OpenSharedParameterFile();
                    DefinitionGroup group = defFile.Groups.Create("TestGroup413");
                    ExternalDefinition extDef = (ExternalDefinition)group.Definitions.Create(
                        new ExternalDefinitionCreationOptions("SharedGuidParam_413", SpecTypeId.String.Text));

                    CategorySet catSet = App.Create.NewCategorySet();
                    catSet.Insert(doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls));
                    Binding binding = App.Create.NewInstanceBinding(catSet);

                    using (var t = new Transaction(doc, "Bind SharedParam 413"))
                    {
                        t.Start();
                        Assert.IsTrue(doc.ParameterBindings.Insert(extDef, binding, GroupTypeId.Text));
                        t.Commit();
                    }

                    SharedParameterElement? spe = SharedParameterElement.Lookup(doc, extDef.GUID);
                    Assert.IsNotNull(spe);

                    var service = new RevitIdentityService();
                    ElementIdModel speIdModel = service.ToModel(spe!.Id, doc, isTemplate: true);
                    Assert.AreEqual(extDef.GUID.ToString(), speIdModel.UniqueId, "ToModel must emit SharedParameterElement.GuidValue.");
                    Assert.AreNotEqual(spe.UniqueId, speIdModel.UniqueId, "ToModel must not emit doc-local Element.UniqueId for SharedParameterElement.");
                    Assert.IsNull(speIdModel.FamilyName, "Non-FamilySymbol must leave FamilyName null.");

                    var paramModel = new ParameterElementModel();
                    paramModel.Populate(spe, isTemplate: true);
                    Assert.AreEqual(extDef.GUID.ToString(), paramModel.UniqueId, "ElementModelExtensions.Populate must preserve GuidValue without overwriting it.");

                    FamilySymbol? symbol = new FilteredElementCollector(doc)
                        .OfClass(typeof(FamilySymbol))
                        .Cast<FamilySymbol>()
                        .FirstOrDefault();
                    Assert.IsNotNull(symbol, "Template document should contain at least one FamilySymbol.");
                    ElementIdModel symModel = service.ToModel(symbol!.Id, doc, isTemplate: false);
                    Assert.AreEqual(symbol.FamilyName, symModel.FamilyName, "ToModel must populate FamilyName for FamilySymbol.");
                }
                finally
                {
                    App.SharedParametersFilename = originalSharedParamsFile;
                    if (System.IO.File.Exists(tempFilePath))
                    {
                        try { System.IO.File.Delete(tempFilePath); } catch { }
                    }
                }
            });
        }
    }
}
