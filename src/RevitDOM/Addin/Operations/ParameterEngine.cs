using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;

namespace Synthetic.RevitDOM.Operations
{
    /// <summary>
    /// Generic parameter engine responsible for extracting and injecting standard Revit parameters on elements.
    /// Implements the "Filter on Extract" strategy to ensure lightweight, transportable templates.
    /// </summary>
    internal static class ParameterEngine
    {
        /// <summary>
        /// Extracts all standard Revit parameters from the element and populates the model's parameters collection using an injected IIdentityService.
        /// If isTemplate is true, aggressively drops read-only and empty/null parameters.
        /// </summary>
        public static void ExtractParameters(Element element, ElementModel model, bool isTemplate, IIdentityService identityService)
        {
            model.Parameters = new List<ParameterModel>();
            foreach (Parameter param in element.Parameters)
            {
                if (isTemplate)
                {
                    // "Filter on Extract": drop read-only parameters and parameters without values
                    if (param.IsReadOnly) continue;
                    if (!param.HasValue) continue;

                    // Additionally skip empty strings or invalid element IDs
                    if (param.StorageType == StorageType.String && string.IsNullOrEmpty(param.AsString())) continue;
                    if (param.StorageType == StorageType.ElementId && param.AsElementId() == ElementId.InvalidElementId) continue;
                }
                else
                {
                    // For live elements, we only extract non-read-only parameters
                    if (param.IsReadOnly) continue;
                }

                model.Parameters.Add(ToModel(param, element.Document, isTemplate, identityService));
            }
        }

        /// <summary>
        /// Legacy overload using default RevitIdentityService.
        /// </summary>
        public static void ExtractParameters(Element element, ElementModel model, bool isTemplate)
        {
            ExtractParameters(element, model, isTemplate, new RevitIdentityService());
        }

        /// <summary>
        /// Injects the parameters defined in the model back into the Revit element using the injected IIdentityService.
        /// </summary>
        public static void InjectParameters(ElementModel model, Element element, IIdentityService identityService)
        {
            if (model.Parameters == null) return;
            bool isViewModel = model is ViewModel;
            foreach (var paramModel in model.Parameters)
            {
                if (isViewModel && IsViewOwnedBuiltInParameter(paramModel.ParameterId))
                {
                    continue;
                }
                InjectParameter(paramModel, element, identityService);
            }
        }

        /// <summary>
        /// Legacy parameter injection using default RevitIdentityService.
        /// </summary>
        public static void InjectParameters(ElementModel model, Element element)
        {
            InjectParameters(model, element, new RevitIdentityService());
        }

        /// <summary>
        /// Injects a single parameter model's value into the target Revit element using the injected IIdentityService.
        /// </summary>
        public static void InjectParameter(ParameterModel paramModel, Element element, IIdentityService identityService)
        {
            if (paramModel == null || paramModel.IsReadOnly) return;

            Parameter? param = FindParameter(element, paramModel.ParameterId, element.Document, IdentityMatchMode.CrossDocument, logWarnings: true);
            if (param != null && !param.IsReadOnly)
            {
                string storageType = paramModel.ParameterId?.StorageType ?? string.Empty;
                try
                {
                    switch (storageType)
                    {
                        case "Double":
                            if (paramModel.Value != null)
                            {
                                double val = Convert.ToDouble(paramModel.Value, System.Globalization.CultureInfo.InvariantCulture);
                                param.Set(val);
                            }
                            break;
                        case "ElementId":
                            ModifyElementIdParameter(param, paramModel.ValueElemId, element.Document, identityService);
                            break;
                        case "Integer":
                            if (paramModel.Value != null)
                            {
                                int val = Convert.ToInt32(paramModel.Value);
                                param.Set(val);
                            }
                            break;
                        case "String":
                        default:
                            param.Set(paramModel.Value ?? string.Empty);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning(
                        $"Error modifying parameter '{paramModel.ParameterId?.Name}' (ID: {paramModel.ParameterId?.Id}) on element '{element.Name}': {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Legacy parameter injection.
        /// </summary>
        public static void InjectParameter(ParameterModel paramModel, Element element)
        {
            InjectParameter(paramModel, element, new RevitIdentityService());
        }

        /// <summary>
        /// Shared live parameter resolver used by both Deep Diff Comparison and parameter injection.
        /// Order: validated BuiltInParameterName -&gt; SharedGuid (Guid.TryParse) -&gt; negative built-in ID (&lt; -1)
        /// -&gt; positive ID (opt-in SameDocument only, type-checked as ParameterElement)
        /// -&gt; Name + StorageType match across Element.GetParameters(Name).
        /// </summary>
        public static Parameter? FindParameter(
            Element element,
            ParameterIdModel? parameterId,
            Document? doc,
            IdentityMatchMode mode = IdentityMatchMode.CrossDocument,
            bool logWarnings = true)
        {
            if (element == null || parameterId == null)
            {
                return null;
            }

            Document effectiveDoc = doc ?? element.Document;
            bool isBuiltIn = false;

            // 1a. Validated BuiltInParameter enum name
            if (BuiltInIdHelper.TryParseBuiltInParameter(parameterId.BuiltInParameterName, out BuiltInParameter bipFromName))
            {
                isBuiltIn = true;
                Parameter? byBipName = element.get_Parameter(bipFromName);
                if (byBipName != null)
                {
                    return byBipName;
                }
            }

            // 1b. Shared parameter GUID (never fall through to Name when GUID is provided)
            string normGuid = ElementIdModel.NormalizeToken(parameterId.SharedGuid);
            if (normGuid.Length > 0)
            {
                if (Guid.TryParse(normGuid, out Guid sharedGuid))
                {
                    return element.get_Parameter(sharedGuid);
                }

                if (logWarnings)
                {
                    SerializationResultModel.LogWarning(
                        $"Malformed SharedGuid '{normGuid}' for parameter '{parameterId.Name ?? parameterId.BuiltInParameterName ?? "(unnamed)"}' on element '{element.Name}'.");
                }

                return null;
            }

            // 1c. Validated negative BuiltInParameter ID (< -1, never -1)
            if (parameterId.Id < -1)
            {
                isBuiltIn = true;
                if (BuiltInIdHelper.TryGetBuiltInParameterName(parameterId.Id, out string? bipName) &&
                    BuiltInIdHelper.TryParseBuiltInParameter(bipName, out BuiltInParameter bipFromId))
                {
                    return element.get_Parameter(bipFromId);
                }

                return null;
            }

            if (isBuiltIn)
            {
                return null;
            }

            string normStorage = ElementIdModel.NormalizeToken(parameterId.StorageType);

            // 2. Opt-in SameDocument positive ID lookup (never blind-cast non-ParameterElement IDs)
            if (mode == IdentityMatchMode.SameDocument && !parameterId.IsTemplate && parameterId.Id > 0 && effectiveDoc != null)
            {
                if (effectiveDoc.GetElement(BuiltInIdHelper.CreateElementId(parameterId.Id)) is ParameterElement paramElem)
                {
                    Definition? def = paramElem.GetDefinition();
                    if (def != null)
                    {
                        Parameter? byDef = element.get_Parameter(def);
                        if (byDef != null &&
                            (normStorage.Length == 0 || string.Equals(byDef.StorageType.ToString(), normStorage, StringComparison.OrdinalIgnoreCase)))
                        {
                            return byDef;
                        }
                    }
                }
            }

            // 3. Non-shared custom project parameter lookup by Name + StorageType
            string normName = ElementIdModel.NormalizeToken(parameterId.Name);
            if (normName.Length > 0)
            {
                IList<Parameter> matches = element.GetParameters(normName);
                if (matches == null || matches.Count == 0)
                {
                    var caseInsensitive = new List<Parameter>();
                    foreach (Parameter candidate in element.Parameters)
                    {
                        if (candidate?.Definition != null &&
                            string.Equals(ElementIdModel.NormalizeToken(candidate.Definition.Name), normName, StringComparison.OrdinalIgnoreCase))
                        {
                            caseInsensitive.Add(candidate);
                        }
                    }
                    matches = caseInsensitive;
                }

                if (matches.Count > 0)
                {
                    Parameter? nonSharedMatch = MatchByStorageType(matches, normStorage, requireNonShared: true);
                    if (nonSharedMatch != null)
                    {
                        return nonSharedMatch;
                    }

                    return MatchByStorageType(matches, normStorage, requireNonShared: false);
                }
            }

            return null;
        }

        private static Parameter? MatchByStorageType(IList<Parameter> candidates, string normStorage, bool requireNonShared)
        {
            foreach (Parameter candidate in candidates)
            {
                if (candidate == null) continue;
                if (requireNonShared && candidate.IsShared) continue;
                if (normStorage.Length > 0 &&
                    !string.Equals(candidate.StorageType.ToString(), normStorage, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return candidate;
            }

            return null;
        }

        private static bool IsViewOwnedBuiltInParameter(ParameterIdModel? parameterId)
        {
            if (parameterId == null) return false;
            if (parameterId.Id < -1 && ViewTranslator.IsViewOwnedBuiltInParameter(parameterId.Id))
            {
                return true;
            }

            if (BuiltInIdHelper.TryParseBuiltInParameter(parameterId.BuiltInParameterName, out BuiltInParameter bip))
            {
                return ViewTranslator.IsViewOwnedBuiltInParameter((long)bip);
            }

            return false;
        }

        private static ParameterModel ToModel(Parameter parameter, Document doc, bool isTemplate, IIdentityService identityService)
        {
            if (parameter == null) return null!;

            var model = new ParameterModel
            {
                ParameterId = identityService.ToParameterIdModel(parameter, doc, isTemplate),
                IsReadOnly = parameter.IsReadOnly,
                IsTemplate = isTemplate
            };

            if (parameter.HasValue)
            {
                if (parameter.StorageType == StorageType.ElementId)
                {
                    model.ValueElemId = identityService.ToModel(parameter.AsElementId(), doc, isTemplate);
                }
                else if (parameter.StorageType == StorageType.Integer)
                {
                    model.Value = parameter.AsInteger().ToString();
                }
                else if (parameter.StorageType == StorageType.Double)
                {
                    model.Value = parameter.AsDouble().ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (parameter.StorageType == StorageType.String)
                {
                    model.Value = parameter.AsString();
                }
            }

            return model;
        }

        /// <summary>
        /// Resolves the ElementIdModel reference and applies the resolved element's Id to the parameter.
        /// </summary>
        private static bool ModifyElementIdParameter(Parameter param, ElementIdModel? valModel, Document doc, IIdentityService identityService)
        {
            if (valModel == null ||
                valModel.Name == "<None>" ||
                valModel.Name == "<By Category>")
            {
                return param.Set(ElementId.InvalidElementId);
            }

            ElementId targetId = IsViewTemplateParameter(param)
                ? identityService.ResolveViewTemplate(valModel, doc, (param.Element as Autodesk.Revit.DB.View)?.ViewType)
                : identityService.ResolveElementId(valModel, doc);
            if (targetId != ElementId.InvalidElementId)
            {
                try
                {
                    if (param.Set(targetId))
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException ||
                                           ex is ArgumentException ||
                                           ex is InvalidOperationException)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[ParameterEngine] Parameter '{param.Definition?.Name}' rejected ElementId {targetId}: {ex.Message}");
                }

                if (RevitIdentityService.IsSolidLinePatternReference(valModel) ||
                    (string.IsNullOrEmpty(valModel.Name) && valModel.Id < -1))
                {
                    return param.Set(ElementId.InvalidElementId);
                }

                return false;
            }

            if (string.IsNullOrEmpty(valModel.Name))
            {
                return param.Set(ElementId.InvalidElementId);
            }

            return false;
        }

        private static bool IsViewTemplateParameter(Parameter param)
        {
#if REVIT2023
            long paramId = param.Id.IntegerValue;
#else
            long paramId = param.Id.Value;
#endif
            return paramId == (long)BuiltInParameter.VIEW_TEMPLATE ||
                   paramId == (long)BuiltInParameter.DEFAULT_VIEW_TEMPLATE ||
                   paramId == (long)BuiltInParameter.VIEW_TEMPLATE_FOR_SCHEDULE;
        }

        private static bool ModifyElementIdParameter(Parameter param, ElementIdModel? valModel, Document doc)
        {
            return ModifyElementIdParameter(param, valModel, doc, new RevitIdentityService());
        }
    }
}
