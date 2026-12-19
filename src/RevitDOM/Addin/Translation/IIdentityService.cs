using System.Collections.Generic;
using Autodesk.Revit.DB;

using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Governs identity extraction (mapping Revit ElementId to ElementIdModel)
    /// and resolution (finding live Revit elements/IDs from an ElementIdModel).
    /// </summary>
    public interface IIdentityService
    {
        /// <summary>
        /// Extracts an ElementId into an ElementIdModel state container.
        /// </summary>
        ElementIdModel ToModel(ElementId id, Document doc, bool isTemplate = false);

        /// <summary>
        /// Extracts a parameter ElementId into a portable ParameterIdModel.
        /// </summary>
        ParameterIdModel ToParameterIdModel(ElementId paramId, Document doc, bool isTemplate = false, string? storageType = null);

        /// <summary>
        /// Extracts a Revit Parameter into a portable ParameterIdModel including StorageType and definition name.
        /// </summary>
        ParameterIdModel ToParameterIdModel(Parameter parameter, Document doc, bool isTemplate = false);

        /// <summary>
        /// Extracts a Revit Category into a self-contained, cache-free CategoryIdModel including recursive ParentCategory.
        /// </summary>
        CategoryIdModel ToCategoryIdModel(Category category, Document doc, bool isTemplate = false);

        /// <summary>
        /// Resolves an ElementIdModel to its native Revit ElementId.
        /// </summary>
        ElementId ResolveElementId(ElementIdModel model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Resolves a View Template ElementIdModel to a native Revit View ElementId with IsTemplate == true.
        /// </summary>
        ElementId ResolveViewTemplate(ElementIdModel? model, Document doc, ViewType? expectedViewType = null, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Resolves a View ElementIdModel to a native Revit View ElementId matching the required IsTemplate flag.
        /// </summary>
        ElementId ResolveViewId(ElementIdModel? model, Document doc, bool isTemplate, ViewType? expectedViewType = null, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Resolves an ElementIdModel to a native Revit Element.
        /// </summary>
        Element ResolveElement(ElementIdModel model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Resolves a portable ParameterIdModel to its native Revit parameter ElementId
        /// (built-in name, SharedGuid via Guid.TryParse, negative built-in ID &lt; -1, positive ID only in SameDocument, then name).
        /// </summary>
        ElementId ResolveParameterId(ParameterIdModel? model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Resolves a self-contained CategoryIdModel to its live Revit Category
        /// (built-in name, negative built-in ID &lt; -1, positive ID only in SameDocument and non-template,
        /// parent-scoped SubCategories lookup, then top-level lookup).
        /// </summary>
        Category? ResolveCategory(CategoryIdModel? model, Document doc, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Resolves a collection of ElementIdModels into their native Revit Elements.
        /// </summary>
        IEnumerable<Element> GetElementsByElementIdModels(Document doc, IEnumerable<ElementIdModel> identifiers, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);
    }
}
