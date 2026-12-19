using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class BuiltInIdHelperAndParameterIdRevitTests : RevitTemplateRollbackFixture
    {
        [SetUp]
        public void SetUp()
        {
            SerializationResultModel.ClearWarnings();
        }

        [TearDown]
        public void TearDown()
        {
            SerializationResultModel.ClearWarnings();
        }

        [Test]
        public void BuiltInIdHelper_RejectsInvalidNumericAndNonNegativeValues_AcceptsValidBuiltInsAndPrefixes()
        {
            // Numeric ID extraction rejects >= -1
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(-1L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(0L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(36L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(ElementId.InvalidElementId, out _));

            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(-1L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(0L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(12345L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(ElementId.InvalidElementId, out _));

            // Valid BuiltInParameter and BuiltInCategory round-trip via Id
            long scaleIdVal = BuiltInIdHelper.GetIdValue(new ElementId(BuiltInParameter.VIEW_SCALE));
            Assert.IsTrue(BuiltInIdHelper.TryGetBuiltInParameterName(scaleIdVal, out string? bipName));
            Assert.AreEqual("VIEW_SCALE", bipName);

            long doorsCatVal = BuiltInIdHelper.GetIdValue(new ElementId(BuiltInCategory.OST_Doors));
            Assert.IsTrue(BuiltInIdHelper.TryGetBuiltInCategoryName(doorsCatVal, out string? bicName));
            Assert.AreEqual("OST_Doors", bicName);

            // String parsing rejects INVALID and numeric element names
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("INVALID", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("BuiltInParameter.INVALID", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("1", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("36", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("-1", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter(scaleIdVal.ToString(), out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("   ", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter(null, out _));

            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("INVALID", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("BuiltInCategory.INVALID", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("1", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("36", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("-1", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory(doorsCatVal.ToString(), out _));

            // String parsing accepts valid bare and prefixed enum names (case-insensitive, trimmed)
            Assert.IsTrue(BuiltInIdHelper.TryParseBuiltInParameter("VIEW_SCALE", out BuiltInParameter parsedScale));
            Assert.AreEqual(BuiltInParameter.VIEW_SCALE, parsedScale);
            Assert.IsTrue(BuiltInIdHelper.TryParseBuiltInParameter("  BuiltInParameter.view_scale  ", out BuiltInParameter parsedScalePrefixed));
            Assert.AreEqual(BuiltInParameter.VIEW_SCALE, parsedScalePrefixed);

            Assert.IsTrue(BuiltInIdHelper.TryParseBuiltInCategory("OST_Doors", out BuiltInCategory parsedDoors));
            Assert.AreEqual(BuiltInCategory.OST_Doors, parsedDoors);
            Assert.IsTrue(BuiltInIdHelper.TryParseBuiltInCategory("  BuiltInCategory.ost_doors ", out BuiltInCategory parsedDoorsPrefixed));
            Assert.AreEqual(BuiltInCategory.OST_Doors, parsedDoorsPrefixed);
        }

        [Test]
        public void ResolveElementId_NumericallyNamedElementAndInvalidString_DoNotHijackBuiltInResolution()
        {
            WithRolledBackDocument(doc =>
            {
                Level? level = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().FirstOrDefault();
                Assert.IsNotNull(level);

                doc.ExecuteTransaction("Rename Level To Numeric String", FailurePipelines.ObserveOnly(), () =>
                {
                    level!.Name = "36";
                });

                var service = new RevitIdentityService();

                var numericRef = new ElementIdModel
                {
                    Name = "36",
                    Class = "Autodesk.Revit.DB.Level",
                    IsTemplate = true
                };
                ElementId resolved = service.ResolveElementId(numericRef, doc);
                Assert.AreEqual(level!.Id, resolved,
                    "Numerically named element '36' must resolve to the live Level instead of being hijacked by BuiltInId enum parsing.");

                var invalidRef = new ElementIdModel
                {
                    Name = "INVALID",
                    Class = "Autodesk.Revit.DB.Level",
                    IsTemplate = true
                };
                Assert.AreEqual(ElementId.InvalidElementId, service.ResolveElementId(invalidRef, doc),
                    "'INVALID' must never resolve to BuiltInParameter.INVALID / BuiltInCategory.INVALID.");
            });
        }

        [Test]
        public void ToParameterIdModel_And_ResolveParameterId_HandleBuiltInSharedGuidMalformedGuidAndCrossDocPositiveIds()
        {
            WithRolledBackDocument(doc =>
            {
                string originalSharedParamsFile = App.SharedParametersFilename;
                string tempFilePath = Path.Combine(Path.GetTempPath(), "temp_414_sp_" + Guid.NewGuid().ToString("N") + ".txt");

                try
                {
                    File.WriteAllText(tempFilePath, @"# This is a Revit shared parameter file.
*META	VERSION	MINVERSION
META	2	1
*GROUP	ID	NAME
*PARAM	GUID	NAME	DATATYPE	DATAGROUP	VISIBLE	DESCRIPTION	USERMODIFIABLE	COLUMNHEADER
");
                    App.SharedParametersFilename = tempFilePath;
                    DefinitionFile defFile = App.OpenSharedParameterFile();
                    DefinitionGroup group = defFile.Groups.Create("Ticket414Group");
                    Guid sharedGuid = Guid.NewGuid();
                    Definition def = group.Definitions.Create(new ExternalDefinitionCreationOptions("Ticket414_SharedNote", SpecTypeId.String.Text)
                    {
                        GUID = sharedGuid
                    });

                    doc.ExecuteTransaction("Bind Shared Parameter", FailurePipelines.ObserveOnly(), () =>
                    {
                        CategorySet catSet = App.Create.NewCategorySet();
                        catSet.Insert(doc.Settings.Categories.get_Item(BuiltInCategory.OST_Views));
                        Binding binding = App.Create.NewInstanceBinding(catSet);
#if REVIT2023
                        doc.ParameterBindings.Insert(def, binding, BuiltInParameterGroup.PG_TEXT);
#else
                        doc.ParameterBindings.Insert(def, binding, GroupTypeId.Text);
#endif
                    });

                    SharedParameterElement? spe = SharedParameterElement.Lookup(doc, sharedGuid);
                    Assert.IsNotNull(spe);

                    var service = new RevitIdentityService();

                    // Invalid ElementId returns null
                    Assert.IsNull(service.ToParameterIdModel(ElementId.InvalidElementId, doc));

                    // Built-in parameter by ElementId
                    ElementId scaleId = new ElementId(BuiltInParameter.VIEW_SCALE);
                    ParameterIdModel scaleModel = service.ToParameterIdModel(scaleId, doc, isTemplate: true);
                    Assert.AreEqual("VIEW_SCALE", scaleModel.BuiltInParameterName);
                    Assert.AreEqual(BuiltInIdHelper.GetIdValue(scaleId), scaleModel.Id);
                    Assert.IsTrue(scaleModel.IsTemplate);
                    Assert.AreEqual(scaleId, service.ResolveParameterId(scaleModel, doc));

                    // Built-in parameter by Parameter overload populates Name + StorageType
                    View? someView = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .Cast<View>()
                        .FirstOrDefault(v => !v.IsTemplate && v.get_Parameter(BuiltInParameter.VIEW_SCALE) != null);
                    Assert.IsNotNull(someView);
                    Parameter viewScaleParam = someView!.get_Parameter(BuiltInParameter.VIEW_SCALE);
                    ParameterIdModel scaleFromParam = service.ToParameterIdModel(viewScaleParam, doc, isTemplate: true);
                    Assert.AreEqual("VIEW_SCALE", scaleFromParam.BuiltInParameterName);
                    Assert.AreEqual("Integer", scaleFromParam.StorageType);
                    Assert.IsFalse(string.IsNullOrEmpty(scaleFromParam.Name));

                    // Shared parameter emits GuidValue in SharedGuid (never doc-local UniqueId)
                    ParameterIdModel sharedModel = service.ToParameterIdModel(spe!.Id, doc, isTemplate: true);
                    Assert.IsNull(sharedModel.BuiltInParameterName);
                    Assert.AreEqual(sharedGuid.ToString(), sharedModel.SharedGuid);
                    Assert.AreNotEqual(spe.UniqueId, sharedModel.SharedGuid, "SharedGuid must be GuidValue, never doc-local UniqueId.");
                    Assert.AreEqual("Ticket414_SharedNote", sharedModel.Name);
                    Assert.AreEqual(spe.Id, service.ResolveParameterId(sharedModel, doc));

                    // Positive ID is IGNORED under default CrossDocument mode
                    var positiveOnlyCrossDoc = new ParameterIdModel
                    {
                        Id = BuiltInIdHelper.GetIdValue(spe.Id),
                        IsTemplate = false
                    };
                    Assert.AreEqual(ElementId.InvalidElementId,
                        service.ResolveParameterId(positiveOnlyCrossDoc, doc, IdentityMatchMode.CrossDocument),
                        "CrossDocument ResolveParameterId must never trust positive IDs.");

                    // Positive ID is honored under opt-in SameDocument mode when !IsTemplate
                    Assert.AreEqual(spe.Id,
                        service.ResolveParameterId(positiveOnlyCrossDoc, doc, IdentityMatchMode.SameDocument),
                        "SameDocument ResolveParameterId may match positive ParameterElement ID when !IsTemplate.");

                    // Name fallback resolves when SharedGuid is absent
                    var byNameOnly = new ParameterIdModel
                    {
                        Name = "  ticket414_sharednote  ",
                        IsTemplate = true
                    };
                    Assert.AreEqual(spe.Id, service.ResolveParameterId(byNameOnly, doc));

                    // Conflicting SharedGuid does NOT hijack the other SharedParameterElement by Name
                    var wrongGuidSameName = new ParameterIdModel
                    {
                        Name = "Ticket414_SharedNote",
                        SharedGuid = Guid.NewGuid().ToString(),
                        IsTemplate = true
                    };
                    Assert.AreEqual(ElementId.InvalidElementId, service.ResolveParameterId(wrongGuidSameName, doc));

                    // Malformed SharedGuid logs warning instead of throwing FormatException
                    // and MUST return InvalidElementId without falling through to Id or Name.
                    SerializationResultModel.ClearWarnings();
                    var malformedGuid = new ParameterIdModel
                    {
                        Name = "NoSuchParam",
                        SharedGuid = "not-a-valid-guid",
                        IsTemplate = true
                    };
                    Assert.AreEqual(ElementId.InvalidElementId, service.ResolveParameterId(malformedGuid, doc));
                    Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings.Any(w => w.Contains("not-a-valid-guid")),
                        $"Expected malformed GUID warning. Actual: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");

                    SerializationResultModel.ClearWarnings();
                    var malformedWithNegativeBuiltInAndName = new ParameterIdModel
                    {
                        Name = "Ticket414_SharedNote",
                        SharedGuid = "not-a-valid-guid-bip",
                        Id = BuiltInIdHelper.GetIdValue(scaleId),
                        IsTemplate = true
                    };
                    Assert.AreEqual(ElementId.InvalidElementId,
                        service.ResolveParameterId(malformedWithNegativeBuiltInAndName, doc),
                        "Malformed SharedGuid must not fall through to negative built-in Id or matching Name.");
                    Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings.Any(w => w.Contains("not-a-valid-guid-bip")),
                        $"Expected malformed GUID warning. Actual: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");

                    SerializationResultModel.ClearWarnings();
                    var malformedWithLivePosIdAndName = new ParameterIdModel
                    {
                        Name = "Ticket414_SharedNote",
                        SharedGuid = "not-a-valid-guid-pos",
                        Id = BuiltInIdHelper.GetIdValue(spe.Id),
                        IsTemplate = false
                    };
                    Assert.AreEqual(ElementId.InvalidElementId,
                        service.ResolveParameterId(malformedWithLivePosIdAndName, doc, IdentityMatchMode.SameDocument),
                        "Malformed SharedGuid must not fall through to live positive ParameterElement Id or Name under SameDocument.");
                    Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings.Any(w => w.Contains("not-a-valid-guid-pos")),
                        $"Expected malformed GUID warning. Actual: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");

                    ParameterElement? nonSharedParam = new FilteredElementCollector(doc)
                        .OfClass(typeof(ParameterElement))
                        .Cast<ParameterElement>()
                        .FirstOrDefault(pe => !(pe is SharedParameterElement) && !string.IsNullOrWhiteSpace(pe.Name));
                    if (nonSharedParam != null)
                    {
                        SerializationResultModel.ClearWarnings();
                        var malformedWithNonSharedName = new ParameterIdModel
                        {
                            Name = nonSharedParam.Name,
                            SharedGuid = "not-a-valid-guid-nonshared",
                            IsTemplate = true
                        };
                        Assert.AreEqual(ElementId.InvalidElementId,
                            service.ResolveParameterId(malformedWithNonSharedName, doc),
                            "Malformed SharedGuid must not fall through to a non-shared ParameterElement by Name.");
                        Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings.Any(w => w.Contains("not-a-valid-guid-nonshared")),
                            $"Expected malformed GUID warning. Actual: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");
                    }
                }
                finally
                {
                    App.SharedParametersFilename = originalSharedParamsFile;
                    if (File.Exists(tempFilePath))
                    {
                        File.Delete(tempFilePath);
                    }
                }
            });
        }
    }
}
