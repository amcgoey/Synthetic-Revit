using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;

using Synthetic.RevitDOM.Models;

namespace Synthetic.RevitDOM.Translation
{
    internal class ParameterFilterElementTranslator : IModelTranslator<ParameterFilterElement, ParameterFilterElementModel>
    {
        private readonly IIdentityService _identityService;

        public ParameterFilterElementTranslator(IIdentityService identityService)
        {
            _identityService = identityService ?? throw new ArgumentNullException(nameof(identityService));
        }

        public void ExtractSpecifics(ParameterFilterElement revitElement, ParameterFilterElementModel model, Document doc)
        {
            if (revitElement == null) throw new ArgumentNullException(nameof(revitElement));
            if (model == null) throw new ArgumentNullException(nameof(model));

            model.Categories = new List<CategoryIdModel>();
            foreach (ElementId catId in revitElement.GetCategories())
            {
                Category cat = Category.GetCategory(doc, catId);
                if (cat != null)
                {
                    model.Categories.Add(_identityService.ToCategoryIdModel(cat, doc, model.IsTemplate));
                }
            }

            ElementFilter elemFilter = revitElement.GetElementFilter();
            model.RootRule = elemFilter != null
                ? ExtractFilter(elemFilter, doc, model.IsTemplate, _identityService)
                : null;
        }

        public ParameterFilterElement? InjectSpecifics(ParameterFilterElementModel model, ParameterFilterElement? revitElement, Document doc)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            ISet<ElementId> categoryIds = new HashSet<ElementId>(
                model.Categories
                    .Select(c => _identityService.ResolveCategory(c, doc)?.Id)
                    .Where(id => id != null)
                    .Select(id => id!));

            bool isNewElement = revitElement == null;
            if (isNewElement)
            {
                revitElement = ParameterFilterElement.Create(doc, model.Name, categoryIds);
            }
            else
            {
                revitElement!.Name = model.Name;
                revitElement.SetCategories(categoryIds);
            }

            ElementFilter? nativeFilter = model.RootRule != null
                ? BuildNativeFilter(model.RootRule, doc, _identityService, categoryIds)
                : null;

            if (nativeFilter != null)
            {
                revitElement.SetElementFilter(nativeFilter);
            }
            else if (!isNewElement)
            {
                revitElement.ClearRules();
            }

            return revitElement;
        }

        #region Explicit IModelTranslator implementations

        void IModelTranslator.ExtractSpecifics(object revitElement, ObjectModel model, Document doc)
        {
            ExtractSpecifics((ParameterFilterElement)revitElement, (ParameterFilterElementModel)model, doc);
        }

        object? IModelTranslator.InjectSpecifics(ObjectModel model, object? revitElement, Document doc)
        {
            return InjectSpecifics((ParameterFilterElementModel)model, (ParameterFilterElement?)revitElement, doc);
        }

        #endregion

        #region Extraction Helpers

        private static FilterRuleModel? ExtractFilter(ElementFilter filter, Document doc, bool isTemplate, IIdentityService identityService)
        {
            if (filter is LogicalAndFilter andFilter)
            {
                var inner = andFilter.GetFilters()
                    .Select(f => ExtractFilter(f, doc, isTemplate, identityService))
                    .Where(r => r != null)
                    .Select(r => r!)
                    .ToList();

                return new FilterRuleModel
                {
                    RuleType = "LogicalAnd",
                    InnerRules = inner
                };
            }

            if (filter is LogicalOrFilter orFilter)
            {
                var inner = orFilter.GetFilters()
                    .Select(f => ExtractFilter(f, doc, isTemplate, identityService))
                    .Where(r => r != null)
                    .Select(r => r!)
                    .ToList();

                return new FilterRuleModel
                {
                    RuleType = "LogicalOr",
                    InnerRules = inner
                };
            }

            if (filter is ElementParameterFilter paramFilter)
            {
                bool filterInverted = paramFilter.Inverted;
                IList<FilterRule> rules = paramFilter.GetRules();
                if (rules == null || rules.Count == 0)
                {
                    return null;
                }

                if (rules.Count == 1)
                {
                    return ExtractRule(rules[0], doc, isTemplate, identityService, filterInverted);
                }

                var extractedRules = rules
                    .Select(r => ExtractRule(r, doc, isTemplate, identityService, isInverted: false))
                    .Where(r => r != null)
                    .Select(r => r!)
                    .ToList();

                if (extractedRules.Count == 0)
                {
                    return null;
                }

                return new FilterRuleModel
                {
                    RuleType = "LogicalAnd",
                    IsInverted = filterInverted,
                    InnerRules = extractedRules
                };
            }

            SerializationResultModel.LogWarning($"Skipped unsupported ElementFilter type '{filter.GetType().Name}'.");
            return null;
        }

        private static FilterRuleModel? ExtractRule(
            FilterRule rule,
            Document doc,
            bool isTemplate,
            IIdentityService identityService,
            bool isInverted)
        {
            while (rule is FilterInverseRule inverseRule)
            {
                isInverted = !isInverted;
                rule = inverseRule.GetInnerRule();
                if (rule == null)
                {
                    SerializationResultModel.LogWarning("Skipped FilterInverseRule with null inner rule.");
                    return null;
                }
            }

            ElementId rawParamId = rule.GetRuleParameter();
            ParameterIdModel paramIdModel = identityService.ToParameterIdModel(rawParamId, doc, isTemplate);

            if (rule is HasValueFilterRule)
            {
                return new FilterRuleModel
                {
                    RuleType = isInverted ? "HasNoValue" : "HasValue",
                    ParameterId = paramIdModel,
                    Evaluator = null,
                    RuleValue = null,
                    IsInverted = false
                };
            }

            if (rule is HasNoValueFilterRule)
            {
                return new FilterRuleModel
                {
                    RuleType = isInverted ? "HasValue" : "HasNoValue",
                    ParameterId = paramIdModel,
                    Evaluator = null,
                    RuleValue = null,
                    IsInverted = false
                };
            }

            var model = new FilterRuleModel
            {
                RuleType = "ParameterFilter",
                ParameterId = paramIdModel,
                IsInverted = isInverted
            };

            if (rule is FilterStringRule stringRule)
            {
                model.RuleValue = stringRule.RuleString;
                model.Evaluator = "FilterStringRule:" + stringRule.GetEvaluator().GetType().Name;
            }
            else if (rule is FilterIntegerRule intRule)
            {
                model.RuleValue = intRule.RuleValue.ToString(CultureInfo.InvariantCulture);
                model.Evaluator = "FilterIntegerRule:" + intRule.GetEvaluator().GetType().Name;
            }
            else if (rule is FilterDoubleRule doubleRule)
            {
                model.RuleValue = doubleRule.RuleValue.ToString(CultureInfo.InvariantCulture);
                model.Evaluator = "FilterDoubleRule:" + doubleRule.GetEvaluator().GetType().Name;
            }
            else if (rule is FilterElementIdRule idRule)
            {
                long idVal = idRule.RuleValue.ToLong();
                if (idVal == -1)
                {
                    // Preserve intentional <None> target without creating a doc-local lookup dependency.
                    model.RuleElementId = new ElementIdModel
                    {
                        Id = -1,
                        Name = string.Empty,
                        IsTemplate = isTemplate
                    };
                }
                else
                {
                    model.RuleElementId = identityService.ToModel(idRule.RuleValue, doc, isTemplate);
                }

                model.Evaluator = "FilterElementIdRule:" + idRule.GetEvaluator().GetType().Name;
            }
            else
            {
                SerializationResultModel.LogWarning(
                    $"Skipped unsupported FilterRule type '{rule.GetType().Name}' on parameter '{DescribeParameter(paramIdModel)}'.");
                return null;
            }

            return model;
        }

        #endregion

        #region Injection Helpers

        public static ElementFilter? BuildNativeFilter(FilterRuleModel model, Document doc, IIdentityService identityService)
        {
            return BuildNativeFilter(model, doc, identityService, categoryIds: null);
        }

        public static ElementFilter? BuildNativeFilter(
            FilterRuleModel model,
            Document doc,
            IIdentityService identityService,
            ICollection<ElementId>? categoryIds)
        {
            ISet<ElementId>? categorySet = null;
            ISet<ElementId>? allowedParameterIds = null;
            if (categoryIds != null && categoryIds.Count > 0)
            {
                categorySet = categoryIds as ISet<ElementId> ?? new HashSet<ElementId>(categoryIds);
                allowedParameterIds = new HashSet<ElementId>(ParameterFilterUtilities.GetFilterableParametersInCommon(doc, categorySet));
            }

            return BuildNativeFilterInternal(model, doc, identityService, categorySet, allowedParameterIds, inheritedInvert: false);
        }

        private static ElementFilter? BuildNativeFilterInternal(
            FilterRuleModel model,
            Document doc,
            IIdentityService identityService,
            ISet<ElementId>? categorySet,
            ISet<ElementId>? allowedParameterIds,
            bool inheritedInvert)
        {
            if (model == null)
            {
                return null;
            }

            bool effectiveInvert = inheritedInvert ^ model.IsInverted;

            if (model.RuleType == "LogicalAnd" || model.RuleType == "LogicalOr")
            {
                bool isAnd = model.RuleType == "LogicalAnd";
                // Apply De Morgan's Law when inverting a logical group: !(A && B) == (!A || !B), !(A || B) == (!A && !B).
                bool childInvert = false;
                if (effectiveInvert)
                {
                    isAnd = !isAnd;
                    childInvert = true;
                }

                var innerFilters = new List<ElementFilter>();
                foreach (var inner in model.InnerRules)
                {
                    var nativeInner = BuildNativeFilterInternal(inner, doc, identityService, categorySet, allowedParameterIds, childInvert);
                    if (nativeInner != null)
                    {
                        innerFilters.Add(nativeInner);
                    }
                }

                if (innerFilters.Count == 0)
                {
                    return null;
                }

                if (innerFilters.Count == 1)
                {
                    return innerFilters[0];
                }

                return isAnd
                    ? (ElementFilter)new LogicalAndFilter(innerFilters)
                    : new LogicalOrFilter(innerFilters);
            }

            if (model.RuleType == "HasValue" || model.RuleType == "HasNoValue")
            {
                return BuildPresenceFilter(model, doc, identityService, categorySet, allowedParameterIds, effectiveInvert);
            }

            if (model.RuleType == "ParameterFilter")
            {
                return BuildParameterFilter(model, doc, identityService, categorySet, allowedParameterIds, effectiveInvert);
            }

            SerializationResultModel.LogWarning($"Skipped unrecognized filter RuleType '{model.RuleType}'.");
            return null;
        }

        private static ElementFilter? BuildPresenceFilter(
            FilterRuleModel model,
            Document doc,
            IIdentityService identityService,
            ISet<ElementId>? categorySet,
            ISet<ElementId>? allowedParameterIds,
            bool effectiveInvert)
        {
            try
            {
                if (model.ParameterId == null)
                {
                    SerializationResultModel.LogWarning($"Skipped '{model.RuleType}' filter rule with null ParameterId.");
                    return null;
                }

                ElementId parameterId = identityService.ResolveParameterId(model.ParameterId, doc);
                if (parameterId == ElementId.InvalidElementId)
                {
                    SerializationResultModel.LogWarning(
                        $"Skipped '{model.RuleType}' filter rule: unresolved parameter '{DescribeParameter(model.ParameterId)}'.");
                    return null;
                }

                bool wantNoValue = (model.RuleType == "HasNoValue") ^ effectiveInvert;
                FilterRule rule = wantNoValue
                    ? ParameterFilterRuleFactory.CreateHasNoValueParameterRule(parameterId)
                    : ParameterFilterRuleFactory.CreateHasValueParameterRule(parameterId);

                return ValidateLeafFilter(new ElementParameterFilter(rule), parameterId, model, doc, categorySet, allowedParameterIds);
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning(
                    $"Filter rule reconstruction failed for '{model.RuleType}' on parameter '{DescribeParameter(model.ParameterId)}': {ex.Message}");
                return null;
            }
        }

        private static ElementFilter? BuildParameterFilter(
            FilterRuleModel model,
            Document doc,
            IIdentityService identityService,
            ISet<ElementId>? categorySet,
            ISet<ElementId>? allowedParameterIds,
            bool effectiveInvert)
        {
            try
            {
                if (model.ParameterId == null || string.IsNullOrEmpty(model.Evaluator))
                {
                    SerializationResultModel.LogWarning(
                        $"Skipped 'ParameterFilter' rule with missing ParameterId or Evaluator on parameter '{DescribeParameter(model.ParameterId)}'.");
                    return null;
                }

                string ruleClass;
                string evaluatorClass = model.Evaluator!;
                if (evaluatorClass.Contains(":"))
                {
                    var parts = evaluatorClass.Split(':');
                    ruleClass = parts[0];
                    evaluatorClass = parts[1];
                }
                else
                {
                    ruleClass = evaluatorClass.StartsWith("FilterString", StringComparison.Ordinal)
                        ? "FilterStringRule"
                        : "FilterDoubleRule";
                }

                ElementId parameterId = identityService.ResolveParameterId(model.ParameterId, doc);
                if (parameterId == ElementId.InvalidElementId)
                {
                    SerializationResultModel.LogWarning(
                        $"Skipped filter rule '{model.Evaluator}': unresolved parameter '{DescribeParameter(model.ParameterId)}'.");
                    return null;
                }

                FilterRule? rule = null;

                if (ruleClass == "FilterElementIdRule")
                {
                    if (!TryResolveElementRuleTarget(model, doc, identityService, out ElementId targetId))
                    {
                        return null;
                    }

                    rule = CreateElementIdRule(parameterId, evaluatorClass, targetId);
                }
                else
                {
                    if (model.RuleValue == null)
                    {
                        SerializationResultModel.LogWarning(
                            $"Skipped filter rule '{model.Evaluator}' on parameter '{DescribeParameter(model.ParameterId)}': RuleValue is null.");
                        return null;
                    }

                    if (ruleClass == "FilterStringRule")
                    {
                        rule = CreateStringRule(parameterId, evaluatorClass, model.RuleValue);
                    }
                    else if (ruleClass == "FilterIntegerRule")
                    {
                        int val = int.Parse(model.RuleValue, CultureInfo.InvariantCulture);
                        rule = CreateIntegerRule(parameterId, evaluatorClass, val);
                    }
                    else if (ruleClass == "FilterDoubleRule")
                    {
                        double val = double.Parse(model.RuleValue, CultureInfo.InvariantCulture);
                        rule = CreateDoubleRule(parameterId, evaluatorClass, val);
                    }
                }

                if (rule == null)
                {
                    SerializationResultModel.LogWarning(
                        $"Skipped unsupported filter rule evaluator '{model.Evaluator}' on parameter '{DescribeParameter(model.ParameterId)}'.");
                    return null;
                }

                if (effectiveInvert)
                {
                    rule = new FilterInverseRule(rule);
                }

                return ValidateLeafFilter(new ElementParameterFilter(rule), parameterId, model, doc, categorySet, allowedParameterIds);
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning(
                    $"Filter rule reconstruction failed for '{model.Evaluator}' on parameter '{DescribeParameter(model.ParameterId)}': {ex.Message}");
                return null;
            }
        }

        private static bool TryResolveElementRuleTarget(
            FilterRuleModel model,
            Document doc,
            IIdentityService identityService,
            out ElementId targetId)
        {
            targetId = ElementId.InvalidElementId;
            if (model.RuleElementId == null)
            {
                SerializationResultModel.LogWarning(
                    $"Skipped FilterElementIdRule on parameter '{DescribeParameter(model.ParameterId)}': RuleElementId is null.");
                return false;
            }

            // Preserve intentional <None> (-1) target.
            if ((model.RuleElementId.Id == -1 && string.IsNullOrEmpty(model.RuleElementId.Name))
                || string.Equals(model.RuleElementId.Name, "<None>", StringComparison.Ordinal))
            {
                targetId = ElementId.InvalidElementId;
                return true;
            }

            ElementId resolved = identityService.ResolveElementId(model.RuleElementId, doc);
            if (resolved == ElementId.InvalidElementId)
            {
                string targetLabel = !string.IsNullOrEmpty(model.RuleElementId.FamilyName)
                    ? $"{model.RuleElementId.FamilyName}:{model.RuleElementId.Name}"
                    : model.RuleElementId.Name;
                SerializationResultModel.LogWarning(
                    $"Skipped FilterElementIdRule on parameter '{DescribeParameter(model.ParameterId)}': unresolved target '{targetLabel}' ({model.RuleElementId.Class}).");
                return false;
            }

            targetId = resolved;
            return true;
        }

        private static ElementFilter? ValidateLeafFilter(
            ElementParameterFilter leafFilter,
            ElementId parameterId,
            FilterRuleModel model,
            Document doc,
            ISet<ElementId>? categorySet,
            ISet<ElementId>? allowedParameterIds)
        {
            if (categorySet != null && categorySet.Count > 0)
            {
                if (allowedParameterIds != null && !allowedParameterIds.Contains(parameterId))
                {
                    SerializationResultModel.LogWarning(
                        $"Skipped unacceptable filter rule '{model.Evaluator ?? model.RuleType}' for parameter '{DescribeParameter(model.ParameterId)}' (parameter does not apply to target categories).");
                    return null;
                }

                if (!ParameterFilterElement.ElementFilterIsAcceptableForParameterFilterElement(doc, categorySet, leafFilter))
                {
                    SerializationResultModel.LogWarning(
                        $"Skipped unacceptable filter rule '{model.Evaluator ?? model.RuleType}' for parameter '{DescribeParameter(model.ParameterId)}' (not valid for target categories).");
                    return null;
                }
            }

            return leafFilter;
        }

        private static string DescribeParameter(ParameterIdModel? paramId)
        {
            if (paramId == null) return "<null>";
            if (!string.IsNullOrEmpty(paramId.BuiltInParameterName)) return paramId.BuiltInParameterName!;
            if (!string.IsNullOrEmpty(paramId.Name)) return paramId.Name!;
            if (!string.IsNullOrEmpty(paramId.SharedGuid)) return paramId.SharedGuid!;
            return paramId.Id.ToString(CultureInfo.InvariantCulture);
        }

        private static FilterRule? CreateStringRule(ElementId parameterId, string evaluatorClass, string ruleValue)
        {
#if REVIT2023
            if (evaluatorClass == "FilterStringEquals") return ParameterFilterRuleFactory.CreateEqualsRule(parameterId, ruleValue, true);
            if (evaluatorClass == "FilterStringBeginsWith") return ParameterFilterRuleFactory.CreateBeginsWithRule(parameterId, ruleValue, true);
            if (evaluatorClass == "FilterStringEndsWith") return ParameterFilterRuleFactory.CreateEndsWithRule(parameterId, ruleValue, true);
            if (evaluatorClass == "FilterStringContains") return ParameterFilterRuleFactory.CreateContainsRule(parameterId, ruleValue, true);
            if (evaluatorClass == "FilterStringGreater") return ParameterFilterRuleFactory.CreateGreaterRule(parameterId, ruleValue, true);
            if (evaluatorClass == "FilterStringGreaterOrEqual") return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(parameterId, ruleValue, true);
            if (evaluatorClass == "FilterStringLess") return ParameterFilterRuleFactory.CreateLessRule(parameterId, ruleValue, true);
            if (evaluatorClass == "FilterStringLessOrEqual") return ParameterFilterRuleFactory.CreateLessOrEqualRule(parameterId, ruleValue, true);
            return null;
#else
            FilterStringRuleEvaluator? eval = null;
            if (evaluatorClass == "FilterStringEquals") eval = new FilterStringEquals();
            else if (evaluatorClass == "FilterStringBeginsWith") eval = new FilterStringBeginsWith();
            else if (evaluatorClass == "FilterStringEndsWith") eval = new FilterStringEndsWith();
            else if (evaluatorClass == "FilterStringContains") eval = new FilterStringContains();
            else if (evaluatorClass == "FilterStringGreater") eval = new FilterStringGreater();
            else if (evaluatorClass == "FilterStringGreaterOrEqual") eval = new FilterStringGreaterOrEqual();
            else if (evaluatorClass == "FilterStringLess") eval = new FilterStringLess();
            else if (evaluatorClass == "FilterStringLessOrEqual") eval = new FilterStringLessOrEqual();
            return eval != null ? new FilterStringRule(new ParameterValueProvider(parameterId), eval, ruleValue) : null;
#endif
        }

        private static FilterRule? CreateIntegerRule(ElementId parameterId, string evaluatorClass, int val)
        {
#if REVIT2023
            if (evaluatorClass == "FilterNumericEquals") return ParameterFilterRuleFactory.CreateEqualsRule(parameterId, val);
            if (evaluatorClass == "FilterNumericGreater") return ParameterFilterRuleFactory.CreateGreaterRule(parameterId, val);
            if (evaluatorClass == "FilterNumericGreaterOrEqual") return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(parameterId, val);
            if (evaluatorClass == "FilterNumericLess") return ParameterFilterRuleFactory.CreateLessRule(parameterId, val);
            if (evaluatorClass == "FilterNumericLessOrEqual") return ParameterFilterRuleFactory.CreateLessOrEqualRule(parameterId, val);
            return null;
#else
            FilterNumericRuleEvaluator? eval = CreateNumericEvaluator(evaluatorClass);
            return eval != null ? new FilterIntegerRule(new ParameterValueProvider(parameterId), eval, val) : null;
#endif
        }

        private static FilterRule? CreateDoubleRule(ElementId parameterId, string evaluatorClass, double val)
        {
            const double precision = 1e-6;
#if REVIT2023
            if (evaluatorClass == "FilterNumericEquals") return ParameterFilterRuleFactory.CreateEqualsRule(parameterId, val, precision);
            if (evaluatorClass == "FilterNumericGreater") return ParameterFilterRuleFactory.CreateGreaterRule(parameterId, val, precision);
            if (evaluatorClass == "FilterNumericGreaterOrEqual") return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(parameterId, val, precision);
            if (evaluatorClass == "FilterNumericLess") return ParameterFilterRuleFactory.CreateLessRule(parameterId, val, precision);
            if (evaluatorClass == "FilterNumericLessOrEqual") return ParameterFilterRuleFactory.CreateLessOrEqualRule(parameterId, val, precision);
            return null;
#else
            FilterNumericRuleEvaluator? eval = CreateNumericEvaluator(evaluatorClass);
            return eval != null ? new FilterDoubleRule(new ParameterValueProvider(parameterId), eval, val, precision) : null;
#endif
        }

        private static FilterRule? CreateElementIdRule(ElementId parameterId, string evaluatorClass, ElementId val)
        {
#if REVIT2023
            if (evaluatorClass == "FilterNumericEquals") return ParameterFilterRuleFactory.CreateEqualsRule(parameterId, val);
            if (evaluatorClass == "FilterNumericGreater") return ParameterFilterRuleFactory.CreateGreaterRule(parameterId, val);
            if (evaluatorClass == "FilterNumericGreaterOrEqual") return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(parameterId, val);
            if (evaluatorClass == "FilterNumericLess") return ParameterFilterRuleFactory.CreateLessRule(parameterId, val);
            if (evaluatorClass == "FilterNumericLessOrEqual") return ParameterFilterRuleFactory.CreateLessOrEqualRule(parameterId, val);
            return null;
#else
            FilterNumericRuleEvaluator? eval = CreateNumericEvaluator(evaluatorClass);
            return eval != null ? new FilterElementIdRule(new ParameterValueProvider(parameterId), eval, val) : null;
#endif
        }

#if !REVIT2023
        private static FilterNumericRuleEvaluator? CreateNumericEvaluator(string evaluatorClass)
        {
            if (evaluatorClass == "FilterNumericEquals") return new FilterNumericEquals();
            if (evaluatorClass == "FilterNumericGreater") return new FilterNumericGreater();
            if (evaluatorClass == "FilterNumericGreaterOrEqual") return new FilterNumericGreaterOrEqual();
            if (evaluatorClass == "FilterNumericLess") return new FilterNumericLess();
            if (evaluatorClass == "FilterNumericLessOrEqual") return new FilterNumericLessOrEqual();
            return null;
        }
#endif

        #endregion
    }
}
