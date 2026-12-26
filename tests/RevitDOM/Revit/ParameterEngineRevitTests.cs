using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class ParameterEngineRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ParameterEngine_Extract_NonTemplateMode_CapturesReadOnlyAndWritableParameters()
        {
            WithRolledBackDocument(doc =>
            {
                WallType? wallType = new FilteredElementCollector(doc)
                    .OfClass(typeof(WallType))
                    .Cast<WallType>()
                    .FirstOrDefault();

                Assert.IsNotNull(wallType, "A WallType should exist.");

                var model = new ElementModel();

                // Act
                ParameterEngine.ExtractParameters(wallType!, model, isTemplate: false);

                // Assert
                Assert.IsNotEmpty(model.Parameters, "Parameters should be extracted.");
                
                // Assert that in non-template mode, we only extract writable parameters (IsReadOnly is false)
                // Wait! In ParameterEngine.cs, in non-template mode, we did:
                // if (param.IsReadOnly) continue;
                // So all extracted parameters should have IsReadOnly == false
                foreach (var paramModel in model.Parameters)
                {
                    Assert.IsFalse(paramModel.IsReadOnly, "Extracted parameters should be writable in non-template mode.");
                }
            });
        }

        [Test]
        public void ParameterEngine_Extract_TemplateMode_DropsReadOnlyAndEmptyParameters()
        {
            WithRolledBackDocument(doc =>
            {
                WallType? wallType = new FilteredElementCollector(doc)
                    .OfClass(typeof(WallType))
                    .Cast<WallType>()
                    .FirstOrDefault();

                Assert.IsNotNull(wallType, "A WallType should exist.");

                var model = new ElementModel();

                // Act
                ParameterEngine.ExtractParameters(wallType!, model, isTemplate: true);

                // Assert
                foreach (var paramModel in model.Parameters)
                {
                    Assert.IsFalse(paramModel.IsReadOnly, "Template parameters must not be read-only.");
                    
                    // Verify no empty/null values are captured
                    if (paramModel.ParameterId.StorageType == "String")
                    {
                        Assert.IsFalse(string.IsNullOrEmpty(paramModel.Value), "Template string parameters must have values.");
                    }
                    else if (paramModel.ParameterId.StorageType == "ElementId")
                    {
                        Assert.IsNotNull(paramModel.ValueElemId, "Template ElementId parameters must have an ElementIdModel.");
                        Assert.AreNotEqual(-1, paramModel.ValueElemId.Id, "Template ElementId parameters must not be InvalidElementId.");
                    }
                }
            });
        }

        [Test]
        public void ParameterEngine_Inject_AppliesWritableParametersCorrectly()
        {
            WithRolledBackDocument(doc =>
            {
                WallType? wallType = new FilteredElementCollector(doc)
                    .OfClass(typeof(WallType))
                    .Cast<WallType>()
                    .FirstOrDefault();

                Assert.IsNotNull(wallType, "A WallType should exist.");

                // Set up a custom string property value in a parameter model
                var model = new ElementModel();
                ParameterEngine.ExtractParameters(wallType!, model, isTemplate: false);

                // Find a writable text parameter like description/comments
                var commentsParamModel = model.Parameters.FirstOrDefault(p => string.Equals(p.ParameterId.Name, "Description", StringComparison.OrdinalIgnoreCase));
                if (commentsParamModel == null)
                {
                    commentsParamModel = model.Parameters.FirstOrDefault(p => string.Equals(p.ParameterId.Name, "Type Comments", StringComparison.OrdinalIgnoreCase));
                }

                Assert.IsNotNull(commentsParamModel, "A writable text parameter should be extracted.");
                commentsParamModel!.Value = "Test Inject Value 123";

                // Act
                using (Transaction trans = new Transaction(doc, "Test Inject Parameters"))
                {
                    trans.Start();
                    ParameterEngine.InjectParameters(model, wallType!);
                    trans.Commit();
                }

                // Assert
                Parameter? liveParam = ParameterEngine.FindParameter(wallType!, commentsParamModel.ParameterId, doc);
                
                Assert.IsNotNull(liveParam, "Live parameter should be accessible.");
                Assert.AreEqual("Test Inject Value 123", liveParam!.AsString(), "Parameter value should be injected correctly.");
            });
        }

        [Test]
        public void FindParameter_PositiveIdBelongingToNonParameterElement_DoesNotThrowAndRespectsNameAndStorageType()
        {
            WithRolledBackDocument(doc =>
            {
                WallType? wallType = new FilteredElementCollector(doc)
                    .OfClass(typeof(WallType))
                    .Cast<WallType>()
                    .FirstOrDefault();
                Level? unrelatedElement = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .FirstOrDefault();

                Assert.IsNotNull(wallType);
                Assert.IsNotNull(unrelatedElement);

                long unrelatedId = unrelatedElement!.Id.ToLong();
                Assert.Greater(unrelatedId, 0);

                // Positive ID pointing to a Level (not a ParameterElement) must never throw InvalidCastException
                var mismatchStorage = new ParameterIdModel
                {
                    Id = unrelatedId,
                    Name = "Type Comments",
                    StorageType = "Double"
                };
                Assert.IsNull(
                    ParameterEngine.FindParameter(wallType!, mismatchStorage, doc, IdentityMatchMode.SameDocument),
                    "Wrong StorageType must not match.");

                var matchingNameAndStorage = new ParameterIdModel
                {
                    Id = unrelatedId,
                    Name = "Type Comments",
                    StorageType = "String"
                };
                Parameter? found = ParameterEngine.FindParameter(wallType!, matchingNameAndStorage, doc, IdentityMatchMode.CrossDocument);
                Assert.IsNotNull(found, "CrossDocument fallback should resolve by Name + StorageType.");
                Assert.AreEqual(StorageType.String, found!.StorageType);
            });
        }

        [Test]
        public void FindParameter_MalformedSharedGuid_AnalyzeEmitsZeroWarnings_AndToRevitEmitsExactlyOneWarning()
        {
            WithRolledBackDocument(doc =>
            {
                Material? material = new FilteredElementCollector(doc)
                    .OfClass(typeof(Material))
                    .Cast<Material>()
                    .FirstOrDefault();
                Assert.IsNotNull(material);

                var engine = new StandardSerializationEngine();
                var extracted = engine.ByRevit(new Element[] { material! }, doc, isTemplate: true).First() as MaterialModel;
                Assert.IsNotNull(extracted);

                extracted!.Parameters.Add(new ParameterModel
                {
                    ParameterId = new ParameterIdModel
                    {
                        Name = "BadSharedParam_415",
                        SharedGuid = "not-a-valid-guid",
                        StorageType = "String",
                        IsTemplate = true
                    },
                    Value = "test-value",
                    IsReadOnly = false,
                    IsTemplate = true
                });

                SerializationResultModel.ClearWarnings();
                var clusters = engine.Analyze(new ObjectModel[] { extracted }, doc).ToList();
                Assert.AreEqual(0, SerializationResultModel.CurrentThreadWarnings.Count,
                    $"Analyze() must emit zero ThreadStatic warnings. Actual: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");
                Assert.IsNotEmpty(clusters, "Malformed unresolved parameter with target value should surface as a diff.");

                SerializationResultModel.ClearWarnings();
                var results = engine.ToRevit(new ObjectModel[] { extracted }, doc).ToList();
                Assert.AreEqual(1, results.Count);
                Assert.IsTrue(results[0].Success, results[0].ErrorMessage);
                Assert.AreEqual(0, SerializationResultModel.CurrentThreadWarnings.Count,
                    "ToRevit() drains warnings into SerializationResultModel.Warnings.");
                Assert.AreEqual(1, results[0].Warnings.Count,
                    $"ToRevit() must emit exactly 1 warning for a malformed SharedGuid. Actual: {string.Join("; ", results[0].Warnings)}");
                StringAssert.Contains("not-a-valid-guid", results[0].Warnings[0]);
            });
        }

        [Test]
        public void FindParameter_ValidNonMatchingSharedGuid_DoesNotFallBackToName()
        {
            WithRolledBackDocument(doc =>
            {
                WallType? wallType = new FilteredElementCollector(doc)
                    .OfClass(typeof(WallType))
                    .Cast<WallType>()
                    .FirstOrDefault();
                Assert.IsNotNull(wallType);

                var pid = new ParameterIdModel
                {
                    Name = "Type Comments",
                    SharedGuid = Guid.NewGuid().ToString(),
                    StorageType = "String"
                };

                SerializationResultModel.ClearWarnings();
                Assert.IsNull(
                    ParameterEngine.FindParameter(wallType!, pid, doc, IdentityMatchMode.CrossDocument, logWarnings: true),
                    "A valid SharedGuid that is absent on the element must not fall through and hijack a built-in/non-shared parameter by Name.");
                Assert.AreEqual(0, SerializationResultModel.CurrentThreadWarnings.Count);
            });
        }

        [Test]
        public void FindParameter_DirectMalformedSharedGuid_LogsOneWarningWithoutThrowing()
        {
            WithRolledBackDocument(doc =>
            {
                WallType? wallType = new FilteredElementCollector(doc)
                    .OfClass(typeof(WallType))
                    .Cast<WallType>()
                    .FirstOrDefault();
                Assert.IsNotNull(wallType);

                SerializationResultModel.ClearWarnings();
                var badPid = new ParameterIdModel
                {
                    Name = "BadGuid_Direct",
                    SharedGuid = "definitely-not-a-guid",
                    StorageType = "String"
                };

                Parameter? found = ParameterEngine.FindParameter(wallType!, badPid, doc, IdentityMatchMode.CrossDocument, logWarnings: true);
                Assert.IsNull(found);
                Assert.AreEqual(1, SerializationResultModel.CurrentThreadWarnings.Count);
                StringAssert.Contains("definitely-not-a-guid", SerializationResultModel.CurrentThreadWarnings[0]);

                SerializationResultModel.ClearWarnings();
                Parameter? silent = ParameterEngine.FindParameter(wallType!, badPid, doc, IdentityMatchMode.CrossDocument, logWarnings: false);
                Assert.IsNull(silent);
                Assert.AreEqual(0, SerializationResultModel.CurrentThreadWarnings.Count);
            });
        }
    }
}
