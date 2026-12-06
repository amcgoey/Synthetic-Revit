using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;
using View = Autodesk.Revit.DB.View;

using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Production implementation of IIdentityService that interacts with a live Revit Document.
    /// </summary>
    internal class RevitIdentityService : IIdentityService
    {
        public ElementIdModel ToModel(ElementId id, Document doc, bool isTemplate = false)
        {
            if (id == null) return null;

            long idVal;
#if REVIT2023
            idVal = id.IntegerValue;
#else
            idVal = id.Value;
#endif

            if (id == LinePatternElement.GetSolidPatternId())
            {
                return new ElementIdModel
                {
                    Name = "Solid",
                    Class = "Autodesk.Revit.DB.LinePatternElement",
                    UniqueId = "",
                    Category = "",
                    Id = idVal,
                    IsTemplate = isTemplate
                };
            }

            var model = new ElementIdModel
            {
                Id = idVal,
                IsTemplate = isTemplate
            };

            if (doc != null)
            {
                Element elem = doc.GetElement(id);
                if (elem != null)
                {
                    model.Name = elem.Name;
                    model.Class = elem.GetType().FullName ?? string.Empty;
                    model.UniqueId = elem.UniqueId;

                    Category cat = elem.Category;
                    if (cat != null)
                    {
                        model.Category = cat.Name;
                    }
                }
            }

            return model;
        }

        internal static bool IsSolidLinePatternReference(ElementIdModel model)
        {
            return model.Id == -3000010 ||
                   (string.Equals(model.Name, "Solid", StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(model.Class, "Autodesk.Revit.DB.LinePatternElement", StringComparison.Ordinal) ||
                     string.IsNullOrEmpty(model.Class)));
        }

        public ElementId ResolveElementId(ElementIdModel model, Document doc)
        {
            if (model == null ||
                string.Equals(model.Name, "<None>", StringComparison.Ordinal) ||
                string.Equals(model.Name, "<By Category>", StringComparison.Ordinal))
            {
                return ElementId.InvalidElementId;
            }

            if (IsSolidLinePatternReference(model))
            {
                return LinePatternElement.GetSolidPatternId();
            }

            // Enum-First Identity Strategy: Intercept Built-In parameter and category enums (ADR 0015)
            var builtInId = InterceptBuiltIn(model);
            if (builtInId != null)
            {
                return builtInId;
            }

            var elem = ResolveElement(model, doc);
            if (elem != null)
            {
                return elem.Id;
            }

            if (string.IsNullOrEmpty(model.Name) && model.Id < -1)
            {
                return CreateElementId(model.Id);
            }

            return ElementId.InvalidElementId;
        }

        public ElementId ResolveViewTemplate(ElementIdModel? model, Document doc, ViewType? expectedViewType = null)
        {
            return ResolveViewId(model, doc, isTemplate: true, expectedViewType: expectedViewType);
        }

        public ElementId ResolveViewId(ElementIdModel? model, Document doc, bool isTemplate, ViewType? expectedViewType = null)
        {
            if (model == null || doc == null ||
                string.Equals(model.Name, "<None>", StringComparison.Ordinal) ||
                string.Equals(model.Name, "<By Category>", StringComparison.Ordinal))
            {
                return ElementId.InvalidElementId;
            }

            bool MatchesViewCriteria(Element? candidate)
            {
                if (!(candidate is View view) || view.IsTemplate != isTemplate)
                {
                    return false;
                }

                if (expectedViewType != null && view.ViewType != expectedViewType.Value)
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(model.Class) && !VerifyType(view, model.Class))
                {
                    return false;
                }

                return true;
            }

            if (!string.IsNullOrEmpty(model.UniqueId))
            {
                Element byUniqueId = doc.GetElement(model.UniqueId);
                if (MatchesViewCriteria(byUniqueId))
                {
                    return byUniqueId.Id;
                }
            }

            if (model.Id < 0 || (!model.IsTemplate && model.Id > 0))
            {
                Element byId = doc.GetElement(CreateElementId(model.Id));
                if (MatchesViewCriteria(byId))
                {
                    return byId.Id;
                }
            }

            Type expectedType = !string.IsNullOrEmpty(model.Class) ? GetRevitType(model.Class) : null;
            if (expectedType == null || !typeof(View).IsAssignableFrom(expectedType))
            {
                expectedType = typeof(View);
            }

            List<View> candidates = new FilteredElementCollector(doc)
                .OfClass(expectedType)
                .Cast<View>()
                .Where(v => v.IsTemplate == isTemplate && (expectedViewType == null || v.ViewType == expectedViewType.Value))
                .ToList();

            if (!string.IsNullOrEmpty(model.Name))
            {
                View? byName = candidates.FirstOrDefault(v => string.Equals(v.Name, model.Name, StringComparison.Ordinal));
                if (byName != null)
                {
                    return byName.Id;
                }
            }

            if (model.Aliases != null)
            {
                foreach (string alias in model.Aliases)
                {
                    if (string.IsNullOrEmpty(alias)) continue;
                    View? byAlias = candidates.FirstOrDefault(v => string.Equals(v.Name, alias, StringComparison.Ordinal));
                    if (byAlias != null)
                    {
                        return byAlias.Id;
                    }
                }
            }

            return ElementId.InvalidElementId;
        }

        public Element ResolveElement(ElementIdModel model, Document doc)
        {
            if (model == null || doc == null) return null;

            Element elem = null;

            // Step 1: UniqueId search
            if (!string.IsNullOrEmpty(model.UniqueId))
            {
                if (Guid.TryParse(model.UniqueId, out Guid guidValue))
                {
                    elem = SharedParameterElement.Lookup(doc, guidValue);
                }

                if (elem == null)
                {
                    elem = doc.GetElement(model.UniqueId);
                }
            }

            // Step 2: Id (integer) search
            if (elem == null && (model.Id < 0 || (!model.IsTemplate && model.Id > 0)))
            {
#if REVIT2023
                var id = new ElementId((int)model.Id);
#else
                var id = new ElementId(model.Id);
#endif
                elem = doc.GetElement(id);
            }

            // Step 3: Type Guard verification on any element resolved by UniqueId or Id
            if (elem != null && !string.IsNullOrEmpty(model.Class))
            {
                if (!VerifyType(elem, model.Class))
                {
                    // Type mismatch - discard to prevent false positives and fallback to name/aliases search
                    elem = null;
                }
            }

            // Step 4: Name match (within expected Revit Type)
            if (elem == null && !string.IsNullOrEmpty(model.Name) && !string.IsNullOrEmpty(model.Class))
            {
                Type expectedType = GetRevitType(model.Class);
                if (expectedType != null)
                {
                    elem = ResolveByNameWithViewAmbiguityCheck(model.Name, expectedType, model.Class, doc);
                }
            }

            // Step 5: Alias match (within expected Revit Type)
            if (elem == null && model.Aliases != null && model.Aliases.Count > 0 && !string.IsNullOrEmpty(model.Class))
            {
                Type expectedType = GetRevitType(model.Class);
                if (expectedType != null)
                {
                    foreach (string alias in model.Aliases)
                    {
                        if (!string.IsNullOrEmpty(alias))
                        {
                            elem = ResolveByNameWithViewAmbiguityCheck(alias, expectedType, model.Class, doc);
                            if (elem != null)
                            {
                                break;
                            }
                        }
                    }
                }
            }

            return elem;
        }

        private Element? ResolveByNameWithViewAmbiguityCheck(string candidateName, Type expectedType, string className, Document doc)
        {
            if (typeof(View).IsAssignableFrom(expectedType))
            {
                var matchingViews = new FilteredElementCollector(doc)
                    .OfClass(expectedType)
                    .Cast<View>()
                    .Where(v => string.Equals(v.Name, candidateName, StringComparison.Ordinal))
                    .ToList();

                if (matchingViews.Count > 1 &&
                    matchingViews.Any(v => v.IsTemplate) &&
                    matchingViews.Any(v => !v.IsTemplate))
                {
                    SerializationResultModel.LogWarning(
                        $"Ambiguous bare View lookup for '{candidateName}' ({className}) matched multiple views with differing IsTemplate values; use ResolveViewTemplate or ResolveViewId.");
                }

                return matchingViews.FirstOrDefault();
            }

            return Select.ElementByNameClass(candidateName, expectedType, doc);
        }

        public IEnumerable<Element> GetElementsByElementIdModels(Document doc, IEnumerable<ElementIdModel> identifiers)
        {
            var resolvedElements = new List<Element>();
            if (identifiers == null || doc == null) return resolvedElements;

            foreach (var model in identifiers)
            {
                if (model == null) continue;
                var elem = ResolveElement(model, doc);
                if (elem != null)
                {
                    resolvedElements.Add(elem);
                }
                else
                {
                    SerializationResultModel.LogWarning($"Dependency not found: {model.Name} ({model.Class})");
                }
            }

            return resolvedElements;
        }

        private ElementId? InterceptBuiltIn(ElementIdModel model)
        {
            if (TryParseBuiltIn(model.Name, out long nameVal))
            {
                return CreateElementId(nameVal);
            }

            if (TryParseBuiltIn(model.Class, out long classVal))
            {
                return CreateElementId(classVal);
            }

            return null;
        }

        private bool TryParseBuiltIn(string? str, out long value)
        {
            value = 0;
            if (string.IsNullOrEmpty(str)) return false;

            // Trim and normalize prefix if present
            string cleanStr = str.Trim();
            if (cleanStr.StartsWith("BuiltInCategory.", StringComparison.OrdinalIgnoreCase))
            {
                cleanStr = cleanStr.Substring("BuiltInCategory.".Length);
            }
            else if (cleanStr.StartsWith("BuiltInParameter.", StringComparison.OrdinalIgnoreCase))
            {
                cleanStr = cleanStr.Substring("BuiltInParameter.".Length);
            }

            // Try parsing as BuiltInCategory
            if (Enum.TryParse(cleanStr, true, out BuiltInCategory bic))
            {
                value = (long)bic;
                return true;
            }

            // Try parsing as BuiltInParameter
            if (Enum.TryParse(cleanStr, true, out BuiltInParameter bip))
            {
                value = (long)bip;
                return true;
            }

            return false;
        }

        private ElementId CreateElementId(long value)
        {
#if REVIT2023
            return new ElementId((int)value);
#else
            return new ElementId(value);
#endif
        }

        private bool VerifyType(Element elem, string className)
        {
            Type expectedType = GetRevitType(className);
            if (expectedType != null)
            {
                return expectedType.IsAssignableFrom(elem.GetType());
            }

            return elem.GetType().FullName == className;
        }

        private Type GetRevitType(string className)
        {
            try
            {
                return Synthetic.Platform.Revit.Select.RevitClassByString(className);
            }
            catch
            {
                return null;
            }
        }
    }
}
