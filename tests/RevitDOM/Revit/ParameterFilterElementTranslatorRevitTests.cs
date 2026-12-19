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
    public class ParameterFilterElementTranslatorRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ParameterFilterElementTranslator_ExtractSpecifics_PopulatesRootRule()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Test Group"))
                {
                    tg.Start();

                    var category = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                    var categoryIds = new List<ElementId> { category.Id };

                    ParameterFilterElement? filterElem = null;
                    using (var t = new Transaction(doc, "Create Filter"))
                    {
                        t.Start();
                        filterElem = ParameterFilterElement.Create(doc, "Extraction Test Filter", categoryIds);

                        // Build native filter rule using preprocessor guards
                        ElementId parameterId = new ElementId((int)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
#if REVIT2023
                        FilterRule rule1 = ParameterFilterRuleFactory.CreateContainsRule(parameterId, "abc", true);
                        FilterRule rule2 = ParameterFilterRuleFactory.CreateContainsRule(parameterId, "def", true);
                        var rulesList = new List<FilterRule> { rule1, rule2 };
                        var andFilter = new ElementParameterFilter(rulesList);
#else
                        var provider = new ParameterValueProvider(parameterId);
                        var eval1 = new FilterStringContains();
                        var eval2 = new FilterStringContains();
                        var rule1 = new FilterStringRule(provider, eval1, "abc");
                        var rule2 = new FilterStringRule(provider, eval2, "def");
                        var filter1 = new ElementParameterFilter(rule1);
                        var filter2 = new ElementParameterFilter(rule2);
                        var andFilter = new LogicalAndFilter(new List<ElementFilter> { filter1, filter2 });
#endif
                        filterElem.SetElementFilter(andFilter);
                        t.Commit();
                    }

                    Assert.IsNotNull(filterElem);

                    var translator = new ParameterFilterElementTranslator(new RevitIdentityService());
                    var model = new ParameterFilterElementModel { IsTemplate = false };
                    model.Populate(filterElem!, false);

                    // Act
                    translator.ExtractSpecifics(filterElem!, model, doc);

                    // Assert
                    Assert.AreEqual("Extraction Test Filter", model.Name);
                    Assert.AreEqual(1, model.Categories.Count);
                    Assert.AreEqual(category.Name, model.Categories[0].Name);

                    Assert.IsNotNull(model.RootRule);
                    Assert.AreEqual("LogicalAnd", model.RootRule!.RuleType);
                    Assert.AreEqual(2, model.RootRule.InnerRules.Count);

                    var child1 = model.RootRule.InnerRules[0];
                    Assert.AreEqual("ParameterFilter", child1.RuleType);
                    Assert.AreEqual("ALL_MODEL_INSTANCE_COMMENTS", child1.ParameterId?.BuiltInParameterName);
                    Assert.AreEqual((long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, child1.ParameterId?.Id);
                    Assert.AreEqual("abc", child1.RuleValue);

                    var child2 = model.RootRule.InnerRules[1];
                    Assert.AreEqual("ParameterFilter", child2.RuleType);
                    Assert.AreEqual("ALL_MODEL_INSTANCE_COMMENTS", child2.ParameterId?.BuiltInParameterName);
                    Assert.AreEqual((long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, child2.ParameterId?.Id);
                    Assert.AreEqual("def", child2.RuleValue);

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void ParameterFilterElementTranslator_InjectSpecifics_CreatesViewFilterAndRules()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Test Group"))
                {
                    tg.Start();

                    var category = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                    long catIdVal = BuiltInIdHelper.GetIdValue(category.Id);

                    // Build a nested logical rules model
                    var rule1 = new FilterRuleModel
                    {
                        RuleType = "ParameterFilter",
                        ParameterId = new ParameterIdModel { BuiltInParameterName = "ALL_MODEL_INSTANCE_COMMENTS", Id = (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS },
                        Evaluator = "FilterStringRule:FilterStringContains",
                        RuleValue = "xyz"
                    };
                    var rule2 = new FilterRuleModel
                    {
                        RuleType = "ParameterFilter",
                        ParameterId = new ParameterIdModel { BuiltInParameterName = "ALL_MODEL_INSTANCE_COMMENTS", Id = (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS },
                        Evaluator = "FilterStringRule:FilterStringContains",
                        RuleValue = "123"
                    };
                    var andRule = new FilterRuleModel
                    {
                        RuleType = "LogicalAnd",
                        InnerRules = new List<FilterRuleModel> { rule1, rule2 }
                    };

                    var filterModel = new ParameterFilterElementModel
                    {
                        Name = "Injection Test Filter",
                        Class = "Autodesk.Revit.DB.ParameterFilterElement",
                        Categories = new List<CategoryIdModel>
                        {
                            new CategoryIdModel { Id = catIdVal, Name = category.Name }
                        },
                        RootRule = andRule
                    };

                    var translator = new ParameterFilterElementTranslator(new RevitIdentityService());
                    ParameterFilterElement? filterElem = null;

                    // Act
                    using (var t = new Transaction(doc, "Inject Filter"))
                    {
                        t.Start();
                        filterElem = translator.InjectSpecifics(filterModel, null, doc);
                        t.Commit();
                    }

                    // Assert
                    Assert.IsNotNull(filterElem);
                    Assert.AreEqual("Injection Test Filter", filterElem!.Name);
                    
                    var nativeFilter = filterElem.GetElementFilter();
                    Assert.IsNotNull(nativeFilter);
                    Assert.IsInstanceOf<LogicalAndFilter>(nativeFilter);

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void ExtractAndInject_NormalizesInverseRuleAndElementParameterFilterInvertedXorParity_AndHasValueRules()
        {
            WithRolledBackDocument(doc =>
            {
                SerializationResultModel.ClearWarnings();
                var category = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                var commentsParamId = BuiltInIdHelper.ToElementId(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                var translator = new ParameterFilterElementTranslator(new RevitIdentityService());

                ParameterFilterElement? sourceFilter = null;
                using (var t = new Transaction(doc, "Create XOR & HasValue Filter"))
                {
                    t.Start();
                    sourceFilter = ParameterFilterElement.Create(doc, "XOR_HasValue_Filter", new[] { category.Id });

#if REVIT2023
                    FilterRule baseContains = ParameterFilterRuleFactory.CreateContainsRule(commentsParamId, "foo", true);
                    FilterRule baseEquals = ParameterFilterRuleFactory.CreateEqualsRule(commentsParamId, "bar", true);
#else
                    var provider = new ParameterValueProvider(commentsParamId);
                    FilterRule baseContains = new FilterStringRule(provider, new FilterStringContains(), "foo");
                    FilterRule baseEquals = new FilterStringRule(provider, new FilterStringEquals(), "bar");
#endif
                    // Single negation via FilterInverseRule (Inverted=false XOR InverseRule=true => IsInverted=true)
                    var singleInverted = new ElementParameterFilter(new FilterInverseRule(baseContains), inverted: false);
                    // Double negation cancels out (Inverted=true XOR InverseRule=true => IsInverted=false)
                    var doubleInverted = new ElementParameterFilter(new FilterInverseRule(baseEquals), inverted: true);
                    // HasValue inverted => HasNoValue (no double-wrap)
                    var hasNoValue = new ElementParameterFilter(ParameterFilterRuleFactory.CreateHasNoValueParameterRule(commentsParamId), inverted: false);
                    // HasNoValue inverted => HasValue
                    var hasValueViaDoubleNeg = new ElementParameterFilter(ParameterFilterRuleFactory.CreateHasNoValueParameterRule(commentsParamId), inverted: true);

                    var combined = new LogicalAndFilter(new List<ElementFilter> { singleInverted, doubleInverted, hasNoValue, hasValueViaDoubleNeg });
                    sourceFilter.SetElementFilter(combined);
                    t.Commit();
                }

                var model = new ParameterFilterElementModel { IsTemplate = true };
                model.Populate(sourceFilter!, isTemplate: true);
                translator.ExtractSpecifics(sourceFilter!, model, doc);

                Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings,
                    $"Unexpected extraction warnings: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");
                Assert.IsNotNull(model.RootRule);
                Assert.AreEqual("LogicalAnd", model.RootRule!.RuleType);
                Assert.AreEqual(4, model.RootRule.InnerRules.Count);

                var r0 = model.RootRule.InnerRules[0];
                Assert.AreEqual("ParameterFilter", r0.RuleType);
                Assert.AreEqual("foo", r0.RuleValue);
                Assert.IsTrue(r0.IsInverted, "FilterInverseRule with Inverted=false must extract IsInverted=true.");

                var r1 = model.RootRule.InnerRules[1];
                Assert.AreEqual("ParameterFilter", r1.RuleType);
                Assert.AreEqual("bar", r1.RuleValue);
                Assert.IsFalse(r1.IsInverted, "FilterInverseRule with Inverted=true must XOR-cancel to IsInverted=false.");

                var r2 = model.RootRule.InnerRules[2];
                Assert.AreEqual("HasNoValue", r2.RuleType);
                Assert.IsFalse(r2.IsInverted, "HasNoValue must not double-wrap IsInverted.");
                Assert.IsNull(r2.Evaluator);
                Assert.IsNull(r2.RuleValue);

                var r3 = model.RootRule.InnerRules[3];
                Assert.AreEqual("HasValue", r3.RuleType);
                Assert.IsFalse(r3.IsInverted, "Inverted HasNoValue must normalize to HasValue with IsInverted=false.");

                // Re-inject into a fresh filter and re-extract to verify full round-trip parity
                ParameterFilterElement? roundTripped = null;
                using (var t = new Transaction(doc, "Inject XOR & HasValue Filter"))
                {
                    t.Start();
                    model.Name = "XOR_HasValue_Filter_RT";
                    roundTripped = translator.InjectSpecifics(model, null, doc);
                    t.Commit();
                }

                Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings,
                    $"Unexpected injection warnings: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");
                Assert.IsNotNull(roundTripped);

                var rtModel = new ParameterFilterElementModel { IsTemplate = true };
                rtModel.Populate(roundTripped!, isTemplate: true);
                translator.ExtractSpecifics(roundTripped!, rtModel, doc);

                Assert.AreEqual(4, rtModel.RootRule!.InnerRules.Count);
                Assert.IsTrue(rtModel.RootRule.InnerRules[0].IsInverted);
                Assert.IsFalse(rtModel.RootRule.InnerRules[1].IsInverted);
                Assert.AreEqual("HasNoValue", rtModel.RootRule.InnerRules[2].RuleType);
                Assert.IsFalse(rtModel.RootRule.InnerRules[2].IsInverted);
                Assert.AreEqual("HasValue", rtModel.RootRule.InnerRules[3].RuleType);
                Assert.IsFalse(rtModel.RootRule.InnerRules[3].IsInverted);
            });
        }

        [Test]
        public void InjectSpecifics_SkipsUnresolvedOrUnacceptableLeafWithWarning_PreservesSibling_AndClearsRulesWhenZeroValid()
        {
            WithRolledBackDocument(doc =>
            {
                SerializationResultModel.ClearWarnings();
                var wallsCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                var translator = new ParameterFilterElementTranslator(new RevitIdentityService());

                var validSibling = new FilterRuleModel
                {
                    RuleType = "ParameterFilter",
                    ParameterId = new ParameterIdModel
                    {
                        BuiltInParameterName = "ALL_MODEL_INSTANCE_COMMENTS",
                        Id = (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS
                    },
                    Evaluator = "FilterStringRule:FilterStringContains",
                    RuleValue = "KeepMe"
                };
                var unresolvedTargetRule = new FilterRuleModel
                {
                    RuleType = "ParameterFilter",
                    ParameterId = new ParameterIdModel
                    {
                        BuiltInParameterName = "PHASE_CREATED",
                        Id = (long)BuiltInParameter.PHASE_CREATED
                    },
                    Evaluator = "FilterElementIdRule:FilterNumericEquals",
                    RuleElementId = new ElementIdModel
                    {
                        Name = "NonExistent_Phase_XYZ",
                        Class = "Autodesk.Revit.DB.Phase",
                        IsTemplate = true
                    }
                };
                var filterModel = new ParameterFilterElementModel
                {
                    Name = "Partial_Valid_Filter",
                    Class = "Autodesk.Revit.DB.ParameterFilterElement",
                    Categories = new List<CategoryIdModel>
                    {
                        new CategoryIdModel { Id = BuiltInIdHelper.GetIdValue(wallsCat.Id), Name = wallsCat.Name }
                    },
                    RootRule = new FilterRuleModel
                    {
                        RuleType = "LogicalAnd",
                        InnerRules = new List<FilterRuleModel> { validSibling, unresolvedTargetRule }
                    }
                };

                ParameterFilterElement? filterElem = null;
                using (var t = new Transaction(doc, "Inject Partial Valid Filter"))
                {
                    t.Start();
                    filterElem = translator.InjectSpecifics(filterModel, null, doc);
                    t.Commit();
                }

                Assert.IsNotNull(filterElem);
                Assert.AreEqual(1, SerializationResultModel.CurrentThreadWarnings.Count,
                    $"Expected exactly 1 warning for unresolved target. Actual: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");
                Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings[0].Contains("NonExistent_Phase_XYZ"));

                // Sibling valid rule must survive!
                ElementFilter? applied = filterElem!.GetElementFilter();
                Assert.IsNotNull(applied, "Valid sibling rule must be preserved when another leaf fails.");

                // Now update existing filter with zero valid rules => ClearRules() must run!
                SerializationResultModel.ClearWarnings();
                filterModel.RootRule = new FilterRuleModel
                {
                    RuleType = "LogicalAnd",
                    InnerRules = new List<FilterRuleModel> { unresolvedTargetRule }
                };

                using (var t = new Transaction(doc, "Update Filter With Zero Valid Rules"))
                {
                    t.Start();
                    translator.InjectSpecifics(filterModel, filterElem, doc);
                    t.Commit();
                }

                Assert.AreEqual(1, SerializationResultModel.CurrentThreadWarnings.Count);
                Assert.IsNull(filterElem.GetElementFilter(), "Updating a filter with zero valid rules must call ClearRules().");
            });
        }

        [Test]
        public void InjectSpecifics_PreservesIntentionalNoneTargetOnFilterElementIdRule()
        {
            WithRolledBackDocument(doc =>
            {
                SerializationResultModel.ClearWarnings();
                var wallsCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                var translator = new ParameterFilterElementTranslator(new RevitIdentityService());

                var noneModel = new ParameterFilterElementModel
                {
                    Name = "None_Target_Filter",
                    Class = "Autodesk.Revit.DB.ParameterFilterElement",
                    Categories = new List<CategoryIdModel>
                    {
                        new CategoryIdModel { Id = BuiltInIdHelper.GetIdValue(wallsCat.Id), Name = wallsCat.Name }
                    },
                    RootRule = new FilterRuleModel
                    {
                        RuleType = "ParameterFilter",
                        ParameterId = new ParameterIdModel
                        {
                            BuiltInParameterName = "WALL_BASE_CONSTRAINT",
                            Id = (long)BuiltInParameter.WALL_BASE_CONSTRAINT
                        },
                        Evaluator = "FilterElementIdRule:FilterNumericEquals",
                        RuleElementId = new ElementIdModel
                        {
                            Id = -1,
                            Name = string.Empty,
                            IsTemplate = true
                        }
                    }
                };

                ParameterFilterElement? filterElem = null;
                using (var t = new Transaction(doc, "Inject None Target Filter"))
                {
                    t.Start();
                    filterElem = translator.InjectSpecifics(noneModel, null, doc);
                    t.Commit();
                }

                Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings,
                    $"Intentional <None> (-1) must not emit unresolved warning. Actual: {string.Join("; ", SerializationResultModel.CurrentThreadWarnings)}");
                Assert.IsNotNull(filterElem!.GetElementFilter());

                var extracted = new ParameterFilterElementModel { IsTemplate = true };
                extracted.Populate(filterElem, isTemplate: true);
                translator.ExtractSpecifics(filterElem, extracted, doc);

                Assert.IsNotNull(extracted.RootRule?.RuleElementId);
                Assert.AreEqual(-1L, extracted.RootRule!.RuleElementId!.Id);
                Assert.AreEqual(string.Empty, extracted.RootRule.RuleElementId.Name);
            });
        }

        [Test]
        public void InjectSpecifics_SkipsUnacceptableLeafFilterForCategoryWithWarning()
        {
            WithRolledBackDocument(doc =>
            {
                SerializationResultModel.ClearWarnings();
                var wallsCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                var translator = new ParameterFilterElementTranslator(new RevitIdentityService());

                // DOOR_FIRE_RATING or a string rule against a Double/ElementId parameter, OR a parameter not applicable to Walls
                var invalidForWalls = new FilterRuleModel
                {
                    RuleType = "ParameterFilter",
                    ParameterId = new ParameterIdModel
                    {
                        BuiltInParameterName = "VIEW_SCALE",
                        Id = (long)BuiltInParameter.VIEW_SCALE
                    },
                    Evaluator = "FilterIntegerRule:FilterNumericEquals",
                    RuleValue = "100"
                };
                var validForWalls = new FilterRuleModel
                {
                    RuleType = "ParameterFilter",
                    ParameterId = new ParameterIdModel
                    {
                        BuiltInParameterName = "ALL_MODEL_INSTANCE_COMMENTS",
                        Id = (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS
                    },
                    Evaluator = "FilterStringRule:FilterStringContains",
                    RuleValue = "ValidWall"
                };

                var filterModel = new ParameterFilterElementModel
                {
                    Name = "Unacceptable_Leaf_Filter",
                    Class = "Autodesk.Revit.DB.ParameterFilterElement",
                    Categories = new List<CategoryIdModel>
                    {
                        new CategoryIdModel { Id = BuiltInIdHelper.GetIdValue(wallsCat.Id), Name = wallsCat.Name }
                    },
                    RootRule = new FilterRuleModel
                    {
                        RuleType = "LogicalAnd",
                        InnerRules = new List<FilterRuleModel> { invalidForWalls, validForWalls }
                    }
                };

                ParameterFilterElement? filterElem = null;
                using (var t = new Transaction(doc, "Inject Unacceptable Leaf Filter"))
                {
                    t.Start();
                    filterElem = translator.InjectSpecifics(filterModel, null, doc);
                    t.Commit();
                }

                Assert.IsNotNull(filterElem);
                Assert.IsNotEmpty(SerializationResultModel.CurrentThreadWarnings,
                    "Expected warning for unacceptable leaf filter on Walls category.");
                Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings.Any(w => w.Contains("VIEW_SCALE")));
                Assert.IsNotNull(filterElem!.GetElementFilter(), "Valid sibling rule must survive unacceptable leaf.");
            });
        }
    }
}
