using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;

namespace SyntheticTests.Modules.RevitDOM
{
    /// <summary>
    /// A lightweight, in-memory mock implementation of IIdentityService for headless unit tests.
    /// </summary>
    public class FakeIdentityService : IIdentityService
    {
        private readonly Dictionary<long, ElementIdModel> _idToModel = new Dictionary<long, ElementIdModel>();
        private readonly Dictionary<string, ElementIdModel> _uniqueIdToModel = new Dictionary<string, ElementIdModel>();
        private readonly Dictionary<string, Element> _nameToElement = new Dictionary<string, Element>();
        private readonly Dictionary<string, Element> _uniqueIdToElement = new Dictionary<string, Element>();

        /// <summary>
        /// Stub a mapping for ToModel extraction.
        /// </summary>
        public void SetupMapping(ElementId id, ElementIdModel model)
        {
            long idVal;
#if REVIT2023
            idVal = id.IntegerValue;
#else
            idVal = id.Value;
#endif
            _idToModel[idVal] = model;
            if (!string.IsNullOrEmpty(model.UniqueId))
            {
                _uniqueIdToModel[model.UniqueId] = model;
            }
        }

        /// <summary>
        /// Stub an element resolution mapping.
        /// </summary>
        public void SetupElement(string nameOrUniqueId, Element element)
        {
            _nameToElement[nameOrUniqueId] = element;
            if (element != null && !string.IsNullOrEmpty(element.UniqueId))
            {
                _uniqueIdToElement[element.UniqueId] = element;
            }
        }

        public ElementIdModel ToModel(ElementId id, Document doc, bool isTemplate = false)
        {
            if (id == null) return null!;

            long idVal;
#if REVIT2023
            idVal = id.IntegerValue;
#else
            idVal = id.Value;
#endif

            if (_idToModel.TryGetValue(idVal, out var model))
            {
                return model;
            }

            return null!;
        }

        public ParameterIdModel ToParameterIdModel(ElementId paramId, Document doc, bool isTemplate = false, string? storageType = null)
        {
            if (paramId == null || paramId == ElementId.InvalidElementId) return null!;

            long idVal = BuiltInIdHelper.GetIdValue(paramId);
            if (idVal == -1) return null!;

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

            return null!;
        }

        public ParameterIdModel ToParameterIdModel(Parameter parameter, Document doc, bool isTemplate = false)
        {
            if (parameter == null) return null!;
            ParameterIdModel? model = ToParameterIdModel(parameter.Id, doc, isTemplate, parameter.StorageType.ToString());
            if (model != null && string.IsNullOrEmpty(model.Name))
            {
                model.Name = parameter.Definition?.Name;
            }
            return model!;
        }

        public CategoryIdModel ToCategoryIdModel(Category category, Document doc, bool isTemplate = false)
        {
            if (category == null) return null!;

            long idVal = BuiltInIdHelper.GetIdValue(category.Id);
            BuiltInIdHelper.TryGetBuiltInCategoryName(idVal, out string? bicName);

            var model = new CategoryIdModel
            {
                Name = category.Name ?? string.Empty,
                BuiltInCategoryName = bicName,
                Id = idVal,
                IsTemplate = isTemplate
            };

            if (category.Parent != null)
            {
                model.ParentCategory = ToCategoryIdModel(category.Parent, doc, isTemplate);
            }

            return model;
        }

        public Category? ResolveCategory(CategoryIdModel? model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (model == null || doc == null) return null;

            if (BuiltInIdHelper.TryParseBuiltInCategory(model.BuiltInCategoryName, out BuiltInCategory bic))
            {
                return Category.GetCategory(doc, bic);
            }

            if (model.Id < -1)
            {
                return Category.GetCategory(doc, BuiltInIdHelper.CreateElementId(model.Id));
            }

            if (mode == IdentityMatchMode.SameDocument && !model.IsTemplate && model.Id > 0)
            {
                return Category.GetCategory(doc, BuiltInIdHelper.CreateElementId(model.Id));
            }

            return null;
        }

        public ElementId ResolveParameterId(ParameterIdModel? model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (model == null) return ElementId.InvalidElementId;

            if (BuiltInIdHelper.TryParseBuiltInParameter(model.BuiltInParameterName, out BuiltInParameter bip))
            {
                return BuiltInIdHelper.ToElementId(bip);
            }

            if (model.Id < -1)
            {
                return BuiltInIdHelper.CreateElementId(model.Id);
            }

            return ElementId.InvalidElementId;
        }

        public ElementId ResolveElementId(ElementIdModel model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (model == null) return ElementId.InvalidElementId;

            if (!string.IsNullOrEmpty(model.UniqueId) && _uniqueIdToModel.TryGetValue(model.UniqueId, out var mappedModel))
            {
#if REVIT2023
                return new ElementId((int)mappedModel.Id);
#else
                return new ElementId(mappedModel.Id);
#endif
            }

            return ElementId.InvalidElementId;
        }

        public ElementId ResolveViewTemplate(ElementIdModel? model, Document doc, ViewType? expectedViewType = null, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            return ResolveViewId(model, doc, isTemplate: true, expectedViewType: expectedViewType, mode: mode);
        }

        public ElementId ResolveViewId(ElementIdModel? model, Document doc, bool isTemplate, ViewType? expectedViewType = null, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            return model == null ? ElementId.InvalidElementId : ResolveElementId(model, doc, mode);
        }

        public Element ResolveElement(ElementIdModel model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            if (model == null) return null!;

            if (!string.IsNullOrEmpty(model.UniqueId) && _uniqueIdToElement.TryGetValue(model.UniqueId, out var elemByUid))
            {
                return elemByUid;
            }

            if (!string.IsNullOrEmpty(model.Name) && _nameToElement.TryGetValue(model.Name, out var elemByName))
            {
                return elemByName;
            }

            return null!;
        }

        public IEnumerable<Element> GetElementsByElementIdModels(Document doc, IEnumerable<ElementIdModel> identifiers, IdentityMatchMode mode = IdentityMatchMode.CrossDocument)
        {
            var resolvedElements = new List<Element>();
            if (identifiers == null) return resolvedElements;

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
    }
}
