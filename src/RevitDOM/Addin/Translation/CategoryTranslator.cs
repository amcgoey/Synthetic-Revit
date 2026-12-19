using System;
using System.Linq;
using Autodesk.Revit.DB;
using RevitCategory = Autodesk.Revit.DB.Category;

using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.RevitDOM.Translation
{
    internal class CategoryTranslator : IModelTranslator<RevitCategory, CategoryModel>
    {
        private readonly IIdentityService _identityService;

        public CategoryTranslator(IIdentityService identityService)
        {
            _identityService = identityService ?? throw new ArgumentNullException(nameof(identityService));
        }

        public void ExtractSpecifics(RevitCategory revitElement, CategoryModel model, Document doc)
        {
            if (revitElement == null) throw new ArgumentNullException(nameof(revitElement));
            if (model == null) throw new ArgumentNullException(nameof(model));

            model.Name = revitElement.Name;
            model.CategoryId = _identityService.ToCategoryIdModel(revitElement, doc, model.IsTemplate);

            model.ElementId = new ElementIdModel
            {
                Name = revitElement.Name,
                Class = "Autodesk.Revit.DB.Category",
                Category = revitElement.Name,
                Id = model.CategoryId.Id,
                IsTemplate = model.IsTemplate
            };

            model.IsCuttable = revitElement.IsCuttable;

            if (revitElement.IsCuttable)
            {
                try
                {
                    model.LineWeightCut = revitElement.GetLineWeight(GraphicsStyleType.Cut);
                    ElementId linePatternCutId = revitElement.GetLinePatternId(GraphicsStyleType.Cut);
                    if (linePatternCutId == ElementId.InvalidElementId)
                    {
                        linePatternCutId = LinePatternElement.GetSolidPatternId();
                    }
                    model.LinePatternCut = _identityService.ToModel(linePatternCutId, doc, model.IsTemplate);
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    model.LineWeightCut = null;
                    model.LinePatternCut = null;
                }
            }
            else
            {
                model.LineWeightCut = null;
                model.LinePatternCut = null;
            }

            model.LineWeightProjection = revitElement.GetLineWeight(GraphicsStyleType.Projection);
            ElementId linePatternProjId = revitElement.GetLinePatternId(GraphicsStyleType.Projection);
            if (linePatternProjId == ElementId.InvalidElementId)
            {
                linePatternProjId = LinePatternElement.GetSolidPatternId();
            }
            model.LinePatternProjection = _identityService.ToModel(linePatternProjId, doc, model.IsTemplate);

            if (revitElement.LineColor != null && revitElement.LineColor.IsValid)
            {
                model.LineColor = revitElement.LineColor.ToModel();
            }

            if (revitElement.Material != null)
            {
                model.Material = _identityService.ToModel(revitElement.Material.Id, doc, model.IsTemplate);
            }

            string parentName = revitElement.Parent != null ? revitElement.Parent.Name : "";
            model.CategoryGroupLevel2 = !string.IsNullOrEmpty(parentName) ? parentName : revitElement.Name;

            bool isLineStyle = string.Equals(revitElement.Name, "Lines", StringComparison.OrdinalIgnoreCase) || 
                               string.Equals(parentName, "Lines", StringComparison.OrdinalIgnoreCase);

            bool isImported = revitElement.Name.StartsWith("Imports in ", StringComparison.OrdinalIgnoreCase) || 
                              parentName.StartsWith("Imports in ", StringComparison.OrdinalIgnoreCase) ||
                              revitElement.Name.IndexOf(".dwg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              parentName.IndexOf(".dwg", StringComparison.OrdinalIgnoreCase) >= 0;

            string lvl1 = "Model Categories";
            if (isLineStyle)
            {
                lvl1 = "Line Styles";
            }
            else if (isImported)
            {
                lvl1 = "Imported Categories";
            }
            else if (revitElement.CategoryType == CategoryType.Annotation)
            {
                lvl1 = "Annotation Categories";
            }
            else if (revitElement.CategoryType == CategoryType.AnalyticalModel)
            {
                lvl1 = "Analytical Categories";
            }
            else if (revitElement.CategoryType == CategoryType.Model)
            {
                lvl1 = "Model Categories";
            }

            model.CategoryGroupLevel1 = lvl1;
        }

        public RevitCategory? InjectSpecifics(CategoryModel model, RevitCategory? revitElement, Document doc)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            if (revitElement == null)
            {
                CategoryIdModel? parentRef = model.CategoryId?.ParentCategory;
                if (parentRef != null)
                {
                    RevitCategory? parentCategory = _identityService.ResolveCategory(parentRef, doc);

                    if (parentCategory != null)
                    {
                        revitElement = parentCategory.SubCategories
                            .Cast<RevitCategory>()
                            .FirstOrDefault(c => c.Name.Equals(model.Name, StringComparison.OrdinalIgnoreCase));

                        if (revitElement == null)
                        {
                            try
                            {
                                revitElement = doc.Settings.Categories.NewSubcategory(parentCategory, model.Name);
                            }
                            catch (Exception ex)
                            {
                                SerializationResultModel.LogWarning($"Failed to create subcategory '{model.Name}': {ex.Message}");
                            }
                        }
                    }
                    else
                    {
                        SerializationResultModel.LogWarning($"Parent category '{parentRef.Name}' not found; skipping creation of subcategory '{model.Name}'.");
                    }
                }
                else
                {
                    SerializationResultModel.LogWarning($"Cannot create top-level category '{model.Name}'; top-level category creation is not supported.");
                }
            }

            if (revitElement != null)
            {
                if (revitElement.IsCuttable)
                {
                    try
                    {
                        if (model.LineWeightCut.HasValue && model.LineWeightCut.Value >= 1 && model.LineWeightCut.Value <= 16)
                        {
                            revitElement.SetLineWeight(model.LineWeightCut.Value, GraphicsStyleType.Cut);
                        }

                        if (model.LinePatternCut != null)
                        {
                            ElementId lpId = _identityService.ResolveElementId(model.LinePatternCut, doc);
                            revitElement.SetLinePatternId(lpId, GraphicsStyleType.Cut);
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                    {
                        // Ignore uncuttable graphics style exceptions
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Quirk encountered setting cut style for category '{model.Name}': {ex.Message}");
                    }
                }

                if (model.LineWeightProjection.HasValue && model.LineWeightProjection.Value >= 1 && model.LineWeightProjection.Value <= 16)
                {
                    revitElement.SetLineWeight(model.LineWeightProjection.Value, GraphicsStyleType.Projection);
                }

                if (model.LineColor != null)
                {
                    revitElement.LineColor = model.LineColor.ToColor();
                }

                if (model.Material != null)
                {
                    var matElem = _identityService.ResolveElement(model.Material, doc);
                    if (matElem is Material mat)
                    {
                        revitElement.Material = mat;
                    }
                    else if (model.Material.Name == "<By Category>" || string.IsNullOrEmpty(model.Material.Name))
                    {
                        revitElement.Material = null;
                    }
                }

                if (model.LinePatternProjection != null)
                {
                    ElementId lpId = _identityService.ResolveElementId(model.LinePatternProjection, doc);
                    revitElement.SetLinePatternId(lpId, GraphicsStyleType.Projection);
                }
            }

            return revitElement;
        }

        #region Explicit IModelTranslator implementations

        void IModelTranslator.ExtractSpecifics(object revitElement, ObjectModel model, Document doc)
        {
            ExtractSpecifics((RevitCategory)revitElement, (CategoryModel)model, doc);
        }

        object? IModelTranslator.InjectSpecifics(ObjectModel model, object? revitElement, Document doc)
        {
            return InjectSpecifics((CategoryModel)model, (RevitCategory?)revitElement, doc);
        }

        #endregion
    }

    public static class CategoryExtensions
    {
        public static CategoryIdModel ToCategoryIdModel(this RevitCategory category, Document document, bool isTemplate = false)
        {
            if (category == null) return null!;
            return new RevitIdentityService().ToCategoryIdModel(category, document, isTemplate);
        }

        public static RevitCategory? GetCategory(this CategoryIdModel model, Document document)
        {
            if (model == null || document == null) return null;
            return new RevitIdentityService().ResolveCategory(model, document);
        }
    }

    public static class CategoryModelExtensions
    {
        public static CategoryModel ToCategoryModel(this RevitCategory category, Document doc, bool isTemplate = false)
        {
            if (category == null) return null!;
            var model = new CategoryModel { IsTemplate = isTemplate };
            new CategoryTranslator(new RevitIdentityService()).ExtractSpecifics(category, model, doc);
            return model;
        }

        public static RevitCategory? GetCategory(this CategoryModel model, Document doc)
        {
            if (model?.CategoryId == null || doc == null) return null;
            return new RevitIdentityService().ResolveCategory(model.CategoryId, doc);
        }
    }
}
