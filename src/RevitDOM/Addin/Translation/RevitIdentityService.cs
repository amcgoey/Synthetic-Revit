using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;
using View = Autodesk.Revit.DB.View;

using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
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
                    model.UniqueId = elem is SharedParameterElement spe
                        ? spe.GuidValue.ToString()
                        : elem.UniqueId;

                    if (elem is FamilySymbol familySymbol && !string.IsNullOrEmpty(familySymbol.FamilyName))
                    {
                        model.FamilyName = familySymbol.FamilyName;
                    }

                    Category cat = elem.Category;
                    if (cat != null)
                    {
                        model.Category = cat.Name;
                    }
                }
            }

            return model;
        }

        public ParameterIdModel ToParameterIdModel(ElementId paramId, Document doc, bool isTemplate = false, string? storageType = null)
        {
            if (paramId == null || paramId == ElementId.InvalidElementId)
            {
                return null!;
            }

            long idVal = BuiltInIdHelper.GetIdValue(paramId);
            if (idVal == -1)
            {
                return null!;
            }

            if (BuiltInIdHelper.TryGetBuiltInParameterName(idVal, out string? bipName))
            {
                return new ParameterIdModel
                {
                    BuiltInParameterName = bipName,
                    Id = idVal,
                    StorageType = storageType,
                    IsTemplate = isTemplate
                };
            }

            if (idVal < -1)
            {
                return new ParameterIdModel
                {
                    Id = idVal,
                    StorageType = storageType,
                    IsTemplate = isTemplate
                };
            }

            if (doc != null)
            {
                Element? paramElem = doc.GetElement(paramId);
                if (paramElem is SharedParameterElement spe)
                {
                    return new ParameterIdModel
                    {
                        Name = spe.Name,
                        SharedGuid = spe.GuidValue.ToString(),
                        Id = idVal,
                        StorageType = storageType,
                        IsTemplate = isTemplate
                    };
                }

                if (paramElem is ParameterElement pe)
                {
                    return new ParameterIdModel
                    {
                        Name = pe.Name,
                        Id = idVal,
                        StorageType = storageType,
                        IsTemplate = isTemplate
                    };
                }
            }

            return new ParameterIdModel
            {
                Id = idVal,
                StorageType = storageType,
                IsTemplate = isTemplate
            };
        }

        public ParameterIdModel ToParameterIdModel(Parameter parameter, Document doc, bool isTemplate = false)
        {
            if (parameter == null)
            {
                return null!;
            }

            string storageType = parameter.StorageType.ToString();
            ParameterIdModel? model = ToParameterIdModel(parameter.Id, doc, isTemplate, storageType);
            if (model == null)
            {
                return new ParameterIdModel
                {
                    Name = parameter.Definition?.Name,
                    StorageType = storageType,
                    IsTemplate = isTemplate
                };
            }

            if (string.IsNullOrEmpty(model.Name) && parameter.Definition != null)
            {
                model.Name = parameter.Definition.Name;
            }

            if (parameter.IsShared && string.IsNullOrEmpty(model.SharedGuid))
            {
                Guid paramGuid = parameter.GUID;
                if (paramGuid != Guid.Empty)
                {
                    model.SharedGuid = paramGuid.ToString();
                }
            }

            return model;
        }

        public CategoryIdModel ToCategoryIdModel(Category category, Document doc, bool isTemplate = false)
        {
            return ToCategoryIdModelInternal(category, isTemplate, 0);
        }

        private static CategoryIdModel ToCategoryIdModelInternal(Category category, bool isTemplate, int depth)
        {
            if (category == null)
            {
                return null!;
            }

            long idVal = BuiltInIdHelper.GetIdValue(category.Id);
            BuiltInIdHelper.TryGetBuiltInCategoryName(idVal, out string? bicName);

            var model = new CategoryIdModel
            {
                Name = category.Name ?? string.Empty,
                BuiltInCategoryName = bicName,
                Id = idVal,
                IsTemplate = isTemplate
            };

            if (category.Parent != null && depth < 16)
            {
                model.ParentCategory = ToCategoryIdModelInternal(category.Parent, isTemplate, depth + 1);
            }

            return model;
        }

        public Category? ResolveCategory(CategoryIdModel? model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (model == null || doc == null)
            {
                return null;
            }

            // Step 1a: Validated BuiltInCategory enum name
            if (BuiltInIdHelper.TryParseBuiltInCategory(model.BuiltInCategoryName, out BuiltInCategory bicFromName))
            {
                Category? byBic = Category.GetCategory(doc, bicFromName);
                if (byBic != null)
                {
                    return byBic;
                }
            }

            // Step 1b: Valid negative built-in category ID (< -1, never -1)
            if (model.Id < -1)
            {
                Category? byNegId = Category.GetCategory(doc, BuiltInIdHelper.CreateElementId(model.Id));
                if (byNegId != null)
                {
                    return byNegId;
                }
            }

            // Step 2: Positive ID (opt-in SameDocument only, never when IsTemplate == true)
            if (mode == IdentityMatchMode.SameDocument && !model.IsTemplate && model.Id > 0)
            {
                Category? byPosId = Category.GetCategory(doc, BuiltInIdHelper.CreateElementId(model.Id));
                if (byPosId != null)
                {
                    return byPosId;
                }
            }

            string normName = ElementIdModel.NormalizeToken(model.Name);

            // Step 3: Parent-scoped subcategory lookup (never fall back across unrelated parents)
            if (model.ParentCategory != null)
            {
                if (normName.Length == 0)
                {
                    return null;
                }

                Category? parent = ResolveCategory(model.ParentCategory, doc, mode);
                if (parent == null)
                {
                    return null;
                }

                return parent.SubCategories
                    .Cast<Category>()
                    .FirstOrDefault(c => string.Equals(ElementIdModel.NormalizeToken(c.Name), normName, StringComparison.OrdinalIgnoreCase));
            }

            // Step 4: Top-level category lookup (including OST_* token fallback)
            if (normName.Length == 0)
            {
                return null;
            }

            if (BuiltInIdHelper.TryParseBuiltInCategory(normName, out BuiltInCategory bicFromDisplayName))
            {
                Category? byBicName = Category.GetCategory(doc, bicFromDisplayName);
                if (byBicName != null)
                {
                    return byBicName;
                }
            }

            Category? topLevel = doc.Settings.Categories
                .Cast<Category>()
                .FirstOrDefault(c => string.Equals(ElementIdModel.NormalizeToken(c.Name), normName, StringComparison.OrdinalIgnoreCase));
            if (topLevel != null)
            {
                return topLevel;
            }

            foreach (Category parent in doc.Settings.Categories)
            {
                Category? sub = parent.SubCategories
                    .Cast<Category>()
                    .FirstOrDefault(c => string.Equals(ElementIdModel.NormalizeToken(c.Name), normName, StringComparison.OrdinalIgnoreCase));
                if (sub != null)
                {
                    return sub;
                }
            }

            return null;
        }

        public ElementId ResolveParameterId(ParameterIdModel? model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (model == null || doc == null)
            {
                return ElementId.InvalidElementId;
            }

            // Step 1a: Validated BuiltInParameter enum name
            if (BuiltInIdHelper.TryParseBuiltInParameter(model.BuiltInParameterName, out BuiltInParameter bipFromName))
            {
                return BuiltInIdHelper.ToElementId(bipFromName);
            }

            // Step 1b: SharedParameterElement portable GuidValue
            string normGuid = ElementIdModel.NormalizeToken(model.SharedGuid);
            bool hasValidGuid = false;
            if (normGuid.Length > 0)
            {
                if (Guid.TryParse(normGuid, out Guid sharedGuid))
                {
                    hasValidGuid = true;
                    SharedParameterElement? spe = SharedParameterElement.Lookup(doc, sharedGuid);
                    if (spe != null)
                    {
                        return spe.Id;
                    }
                }
                else
                {
                    SerializationResultModel.LogWarning(
                        $"Malformed SharedGuid '{normGuid}' on ParameterIdModel '{model.Name ?? model.BuiltInParameterName ?? "(unnamed)"}'.");
                    return ElementId.InvalidElementId;
                }
            }

            // Step 1c: Valid negative built-in ID (< -1, never -1)
            if (model.Id < -1)
            {
                return BuiltInIdHelper.CreateElementId(model.Id);
            }

            // Step 2/3: Positive ID (opt-in SameDocument only, never when IsTemplate == true)
            if (mode == IdentityMatchMode.SameDocument && !model.IsTemplate && model.Id > 0)
            {
                Element? byPosId = doc.GetElement(BuiltInIdHelper.CreateElementId(model.Id));
                if (byPosId is ParameterElement)
                {
                    return byPosId.Id;
                }
            }

            // Step 4: Case-insensitive ParameterElement name match (never hijacking a conflicting SharedParameterElement GUID)
            string normName = ElementIdModel.NormalizeToken(model.Name);
            if (normName.Length > 0)
            {
                var candidates = new FilteredElementCollector(doc)
                    .OfClass(typeof(ParameterElement))
                    .Cast<ParameterElement>();

                foreach (ParameterElement pe in candidates)
                {
                    if (!string.Equals(ElementIdModel.NormalizeToken(pe.Name), normName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (hasValidGuid && pe is SharedParameterElement)
                    {
                        continue;
                    }

                    if (normGuid.Length > 0 && pe is SharedParameterElement candidateSpe &&
                        !string.Equals(candidateSpe.GuidValue.ToString(), normGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return pe.Id;
                }
            }

            return ElementId.InvalidElementId;
        }

        internal static bool IsSolidLinePatternReference(ElementIdModel model)
        {
            return model.Id == -3000010 ||
                   (string.Equals(model.Name, "Solid", StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(model.Class, "Autodesk.Revit.DB.LinePatternElement", StringComparison.Ordinal) ||
                     string.IsNullOrEmpty(model.Class)));
        }

        public ElementId ResolveElementId(ElementIdModel model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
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

            if (IsCategoryClass(model.Class))
            {
                var catIdModel = new CategoryIdModel
                {
                    Name = model.Name,
                    Id = model.Id,
                    IsTemplate = model.IsTemplate
                };
                Category? category = ResolveCategory(catIdModel, doc, mode);
                return category?.Id ?? ElementId.InvalidElementId;
            }

            var elem = ResolveElement(model, doc, mode);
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

        public ElementId ResolveViewTemplate(ElementIdModel? model, Document doc, ViewType? expectedViewType = null, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            return ResolveViewId(model, doc, isTemplate: true, expectedViewType: expectedViewType, mode: mode);
        }

        public ElementId ResolveViewId(ElementIdModel? model, Document doc, bool isTemplate, ViewType? expectedViewType = null, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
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

                if (!string.IsNullOrWhiteSpace(model.Class) && !VerifyType(view, model.Class))
                {
                    return false;
                }

                return true;
            }

            string normUid = ElementIdModel.NormalizeToken(model.UniqueId);
            if (!model.IsTemplate && normUid.Length > 0)
            {
                Element byUniqueId = doc.GetElement(normUid);
                if (MatchesViewCriteria(byUniqueId))
                {
                    return byUniqueId.Id;
                }

                if (mode == IdentityMatchMode.SameDocument)
                {
                    return ElementId.InvalidElementId;
                }
            }

            if (model.Id < -1 || (mode == IdentityMatchMode.SameDocument && !model.IsTemplate && model.Id > 0))
            {
                Element byId = doc.GetElement(CreateElementId(model.Id));
                if (MatchesViewCriteria(byId))
                {
                    return byId.Id;
                }
            }

            Type expectedType = !string.IsNullOrWhiteSpace(model.Class) ? GetRevitType(model.Class) : null;
            if (expectedType == null || !typeof(View).IsAssignableFrom(expectedType))
            {
                expectedType = typeof(View);
            }

            List<View> candidates = new FilteredElementCollector(doc)
                .OfClass(expectedType)
                .Cast<View>()
                .Where(v => v.IsTemplate == isTemplate && (expectedViewType == null || v.ViewType == expectedViewType.Value))
                .ToList();

            string normName = ElementIdModel.NormalizeToken(model.Name);
            if (normName.Length > 0)
            {
                View? byName = candidates.FirstOrDefault(v => string.Equals(ElementIdModel.NormalizeToken(v.Name), normName, StringComparison.OrdinalIgnoreCase));
                if (byName != null)
                {
                    return byName.Id;
                }
            }

            if (model.Aliases != null)
            {
                foreach (string alias in model.Aliases)
                {
                    string normAlias = ElementIdModel.NormalizeToken(alias);
                    if (normAlias.Length == 0) continue;
                    View? byAlias = candidates.FirstOrDefault(v => string.Equals(ElementIdModel.NormalizeToken(v.Name), normAlias, StringComparison.OrdinalIgnoreCase));
                    if (byAlias != null)
                    {
                        return byAlias.Id;
                    }
                }
            }

            return ElementId.InvalidElementId;
        }

        public Element ResolveElement(ElementIdModel model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (model == null || doc == null) return null;
            if (IsCategoryClass(model.Class)) return null;

            bool isSharedParam = IsSharedParameterClass(model.Class);
            string normUid = (!model.IsTemplate || isSharedParam)
                ? ElementIdModel.NormalizeToken(model.UniqueId)
                : string.Empty;

            // Step 1: SharedParameterElement GUID or Built-In negative ID (< -1, never -1)
            if (normUid.Length > 0 && Guid.TryParse(normUid, out Guid guidValue))
            {
                Element? byGuid = SharedParameterElement.Lookup(doc, guidValue);
                if (byGuid != null && MatchesElementGuards(byGuid, model))
                {
                    return byGuid;
                }
            }

            if (model.Id < -1)
            {
                Element? byBuiltInId = doc.GetElement(CreateElementId(model.Id));
                if (byBuiltInId != null && MatchesElementGuards(byBuiltInId, model))
                {
                    return byBuiltInId;
                }
            }

            // Step 2: UniqueId search (with Type / Category / FamilyName guard)
            if (normUid.Length > 0)
            {
                Element? byUniqueId = doc.GetElement(normUid);
                if (byUniqueId != null && MatchesElementGuards(byUniqueId, model))
                {
                    return byUniqueId;
                }

                if (mode == IdentityMatchMode.SameDocument)
                {
                    return null;
                }
            }

            // Step 3: Positive Id search (opt-in SameDocument only, never when IsTemplate == true)
            if (mode == IdentityMatchMode.SameDocument && !model.IsTemplate && model.Id > 0)
            {
                Element? byPosId = doc.GetElement(CreateElementId(model.Id));
                if (byPosId != null && MatchesElementGuards(byPosId, model))
                {
                    return byPosId;
                }
            }

            // Step 4: Name match (case-insensitive, trimmed, within expected Revit Type + Category + FamilyName)
            string normName = ElementIdModel.NormalizeToken(model.Name);
            string normClass = ElementIdModel.NormalizeToken(model.Class);
            if (normName.Length > 0 && normClass.Length > 0)
            {
                Type expectedType = GetRevitType(normClass);
                if (expectedType != null)
                {
                    Element? byName = ResolveByNameWithGuards(normName, expectedType, model, doc);
                    if (byName != null) return byName;
                }
            }

            // Step 5: Alias match (same Type + Category + FamilyName guards)
            if (model.Aliases != null && model.Aliases.Count > 0 && normClass.Length > 0)
            {
                Type expectedType = GetRevitType(normClass);
                if (expectedType != null)
                {
                    foreach (string alias in model.Aliases)
                    {
                        string normAlias = ElementIdModel.NormalizeToken(alias);
                        if (normAlias.Length == 0) continue;
                        Element? byAlias = ResolveByNameWithGuards(normAlias, expectedType, model, doc);
                        if (byAlias != null)
                        {
                            return byAlias;
                        }
                    }
                }
            }

            return null;
        }

        private static bool IsSharedParameterClass(string? className)
        {
            return string.Equals(
                StandardTypeMetadataRegistry.NormalizeClassName(className),
                "Autodesk.Revit.DB.SharedParameterElement",
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsCategoryClass(string? className)
        {
            return string.Equals(
                StandardTypeMetadataRegistry.NormalizeClassName(className),
                "Autodesk.Revit.DB.Category",
                StringComparison.OrdinalIgnoreCase);
        }

        private bool MatchesElementGuards(Element elem, ElementIdModel model)
        {
            if (!string.IsNullOrWhiteSpace(model.Class) && !VerifyType(elem, model.Class))
            {
                return false;
            }

            string refCat = ElementIdModel.NormalizeToken(model.Category);
            if (refCat.Length > 0)
            {
                string elemCat = elem.Category != null ? ElementIdModel.NormalizeToken(elem.Category.Name) : string.Empty;
                if (elemCat.Length == 0 || !string.Equals(refCat, elemCat, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            string refFam = ElementIdModel.NormalizeToken(model.FamilyName);
            if (refFam.Length > 0)
            {
                if (!(elem is FamilySymbol fs) ||
                    !string.Equals(refFam, ElementIdModel.NormalizeToken(fs.FamilyName), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private Element? ResolveByNameWithGuards(string candidateName, Type expectedType, ElementIdModel model, Document doc)
        {
            if (!typeof(Element).IsAssignableFrom(expectedType))
            {
                return null;
            }

            if (typeof(View).IsAssignableFrom(expectedType))
            {
                var matchingViews = new FilteredElementCollector(doc)
                    .OfClass(expectedType)
                    .Cast<View>()
                    .Where(v => string.Equals(ElementIdModel.NormalizeToken(v.Name), candidateName, StringComparison.OrdinalIgnoreCase)
                                && MatchesElementGuards(v, model))
                    .ToList();

                if (matchingViews.Count > 1 &&
                    matchingViews.Any(v => v.IsTemplate) &&
                    matchingViews.Any(v => !v.IsTemplate))
                {
                    SerializationResultModel.LogWarning(
                        $"Ambiguous bare View lookup for '{candidateName}' ({model.Class}) matched multiple views with differing IsTemplate values; use ResolveViewTemplate or ResolveViewId.");
                }

                return matchingViews.FirstOrDefault();
            }

            IEnumerable<Element> collector = new FilteredElementCollector(doc).OfClass(expectedType);
            return collector.FirstOrDefault(e =>
                string.Equals(ElementIdModel.NormalizeToken(e.Name), candidateName, StringComparison.OrdinalIgnoreCase)
                && MatchesElementGuards(e, model));
        }

        public IEnumerable<Element> GetElementsByElementIdModels(Document doc, IEnumerable<ElementIdModel> identifiers, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            var resolvedElements = new List<Element>();
            if (identifiers == null || doc == null) return resolvedElements;

            foreach (var model in identifiers)
            {
                if (model == null) continue;
                var elem = ResolveElement(model, doc, mode);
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
            if (BuiltInIdHelper.TryParseBuiltInCategory(model.Name, out BuiltInCategory bicName))
            {
                return BuiltInIdHelper.ToElementId(bicName);
            }

            if (BuiltInIdHelper.TryParseBuiltInParameter(model.Name, out BuiltInParameter bipName))
            {
                return BuiltInIdHelper.ToElementId(bipName);
            }

            if (BuiltInIdHelper.TryParseBuiltInCategory(model.Class, out BuiltInCategory bicClass))
            {
                return BuiltInIdHelper.ToElementId(bicClass);
            }

            if (BuiltInIdHelper.TryParseBuiltInParameter(model.Class, out BuiltInParameter bipClass))
            {
                return BuiltInIdHelper.ToElementId(bipClass);
            }

            return null;
        }

        private ElementId CreateElementId(long value)
        {
            return BuiltInIdHelper.CreateElementId(value);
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
