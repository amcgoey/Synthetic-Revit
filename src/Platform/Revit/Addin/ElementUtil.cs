using System;
using System.Collections;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using RevitDB = Autodesk.Revit.DB;
using RevitDoc = Autodesk.Revit.DB.Document;
using RevitElem = Autodesk.Revit.DB.Element;
using RevitElemId = Autodesk.Revit.DB.ElementId;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Manipulation and modification helpers for Revit elements.
    /// </summary>
    public class ElementUtil
    {
        /// <summary>
        /// Dummy constructor for the class. Not used.
        /// </summary>
        internal ElementUtil() { }

        /// <summary>
        /// Gets an element's document.
        /// </summary>
        /// <param name="Element">A Revit element.</param>
        /// <returns>An Autodesk.Revit.DB.Document.</returns>
        public static RevitDoc Document(RevitElem Element)
        {
            return Element.Document;
        }

        /// <summary>
        /// Sets an element's parameters based on a Dictionary object with the Key being the parameter name and the Value being the parameter value.
        /// </summary>
        /// <param name="element">A Revit element.</param>
        /// <param name="dictionary">A dictionary of parameter names to parameter values.</param>
        /// <returns>The modified element.</returns>
        public static RevitElem SetParamterByDictionary(RevitElem element, Dictionary<string, RevitDB.Parameter> dictionary)
        {
            foreach (KeyValuePair<string, RevitDB.Parameter> keyValue in dictionary)
            {
                if (element.GetParameters(keyValue.Key)[0].IsReadOnly == false)
                {
                    RevitDB.Parameter param = element.LookupParameter(keyValue.Key);

                    switch (param.StorageType)
                    {
                        case RevitDB.StorageType.ElementId:
                            param.Set(keyValue.Value.AsElementId());
                            break;
                        case RevitDB.StorageType.String:
                            param.Set(keyValue.Value.AsString());
                            break;
                        case RevitDB.StorageType.Integer:
                            param.Set(keyValue.Value.AsInteger());
                            break;
                        case RevitDB.StorageType.Double:
                            param.Set(keyValue.Value.AsDouble());
                            break;
                        default:
                            throw new Exception("Parameter doesn't have a storage type");
                    }
                }
            }
            return element;
        }

        /// <summary>
        /// Gets the listed parameters of an element and returns a Dictionary with the Key being the parameter name and the Value being the parameter value.
        /// </summary>
        /// <param name="element">A Revit element.</param>
        /// <param name="parameterNames">A list of parameter names.</param>
        /// <returns>Dictionary of matching parameters.</returns>
        public static Dictionary<string, RevitDB.Parameter> GetParamterToDictionary(RevitElem element, List<string> parameterNames)
        {
            Dictionary<string, RevitDB.Parameter> dict = new Dictionary<string, RevitDB.Parameter>();

            foreach (string name in parameterNames)
            {
                RevitDB.Parameter value = element.LookupParameter(name);
                if (value != null)
                {
                    dict.Add(name, value);
                }
            }

            return dict;
        }

        /// <summary>
        /// Overwrites an element's parameters with the parameter values from a source element.
        /// </summary>
        /// <param name="Element">Destination element.</param>
        /// <param name="SourceElement">Source element for the parameter values.</param>
        /// <returns>The destination element.</returns>
        public static RevitElem TransferParameters(RevitElem Element, RevitElem SourceElement)
        {
            _transferParameters(SourceElement, Element);
            return Element;
        }

        /// <summary>
        /// Copy elements to the same location between documents.
        /// </summary>
        /// <param name="sourceDoc">The source document to copy items from.</param>
        /// <param name="elementIds">List of Element Ids of elements to be copied.</param>
        /// <param name="destinationDoc">The destination document.</param>
        /// <returns>Copied element IDs.</returns>
        public static List<RevitElemId> CopyElements(RevitDoc sourceDoc, List<int> elementIds, RevitDoc destinationDoc)
        {
            List<RevitElemId> revitElemIds = new List<RevitElemId>();

            foreach (int id in elementIds)
            {
#if REVIT2023
                revitElemIds.Add(new RevitElemId(id));
#else
                revitElemIds.Add(new RevitElemId((long)id));
#endif
            }

            CopyPasteOptions cpo = new CopyPasteOptions();
            return (List<RevitElemId>)ElementTransformUtils.CopyElements(sourceDoc, revitElemIds, destinationDoc, null, cpo);
        }

        /// <summary>
        /// Overwrites the parameters of an element with the parameters of an element from a different document.
        /// </summary>
        /// <param name="Element">Destination element.</param>
        /// <param name="SourceElement">Source element.</param>
        /// <returns>The destination element.</returns>
        public static RevitElem TransferElements(
            RevitElem Element,
            RevitElem SourceElement)
        {
            RevitDoc destinationDoc = Element.Document;
            RevitDoc sourceDoc = SourceElement.Document;

            List<RevitElemId> revitElemIds = new List<RevitElemId> { SourceElement.Id };
            CopyPasteOptions cpo = new CopyPasteOptions();
            List<RevitElemId> ids = (List<RevitElemId>)ElementTransformUtils.CopyElements(sourceDoc, revitElemIds, destinationDoc, null, cpo);

            RevitElem tempElem = destinationDoc.GetElement(ids[0]);
            _transferParameters(tempElem, Element);
            destinationDoc.Delete(tempElem.Id);

            return Element;
        }

        /// <summary>
        /// Changes an element's subcategory inside family documents.
        /// </summary>
        /// <param name="element">Element to change.</param>
        /// <param name="category">Subcategory to set the element to.</param>
        /// <returns>Dictionary with Succeeded and Failed element lists.</returns>
        public static IDictionary SetCategory(RevitElem element, RevitDB.Category category)
        {
            List<RevitElem> elementsMerged = new List<RevitElem>();
            List<RevitElem> elementsFailed = new List<RevitElem>();

#if REVIT2023
            long groupId = element.GroupId.IntegerValue;
#else
            long groupId = element.GroupId.Value;
#endif
            if (groupId == -1)
            {
                RevitDB.Parameter parameter = element.get_Parameter(BuiltInParameter.FAMILY_ELEM_SUBCATEGORY);
                parameter.Set(category.Id);
                elementsMerged.Add(element);
            }
            else
            {
                elementsFailed.Add(element);
            }

            return new Dictionary<string, object>
            {
                { "Succeeded", elementsMerged },
                { "Failed", elementsFailed }
            };
        }

        /// <summary>
        /// Tests whether the element has a parameter of a given value.
        /// </summary>
        public static bool FilterByParameterValue(RevitElem element, List<string> parameterNames, string value)
        {
            object valueParam = element;

            foreach (string param in parameterNames)
            {
                Type vType = valueParam.GetType();

                if (vType != typeof(string) && vType != typeof(int) && vType != typeof(double))
                {
                    RevitElem e = (RevitElem)valueParam;
                    valueParam = e.LookupParameter(param);
                }
            }

            return value.ToString() == valueParam.ToString();
        }

        /// <summary>
        /// Gets an element given the ElementId.
        /// </summary>
        public static RevitElem GetByElementId(RevitElemId elementId, RevitDoc document)
        {
            return document.GetElement(elementId);
        }

        /// <summary>
        /// Gets an element given its UniqueId.
        /// </summary>
        public static RevitElem GetByUniqueId(string UniqueId, RevitDoc document)
        {
            return document.GetElement(UniqueId);
        }

        /// <summary>
        /// Gets an element's ElementId.
        /// </summary>
        public static RevitElemId Id(object Element)
        {
            RevitElem elem = (RevitElem)Element;
            return elem.Id;
        }

        /// <summary>
        /// Gets an element's name.
        /// </summary>
        public static string Name(object Element)
        {
            RevitElem elem = (RevitElem)Element;
            return elem.Name;
        }

        /// <summary>
        /// Gets an element's UniqueId.
        /// </summary>
        public static string UniqueId(object Element)
        {
            RevitElem elem = (RevitElem)Element;
            return elem.UniqueId;
        }

        /// <summary>
        /// Casts an object to a Revit Element.
        /// </summary>
        public static RevitElem CastRevitElement(object Object)
        {
            return (RevitElem)Object;
        }

        /// <summary>
        /// Paints each direct top-level solid or face on <paramref name="element"/> once with <paramref name="materialId"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Only direct top-level <see cref="Solid"/> and <see cref="Face"/> objects are collected;
        /// <see cref="GeometryInstance"/> geometry (such as nested family instances or curtain walls) is intentionally skipped.
        /// </para>
        /// <para>
        /// This operation is non-atomic across faces unless executed inside a caller-managed element-scoped transaction.
        /// </para>
        /// </remarks>
        /// <param name="element">The Revit element whose direct faces will be painted.</param>
        /// <param name="materialId">The material ID to apply to each direct face.</param>
        /// <returns>An <see cref="ElementFacePaintOutcome"/> describing geometry availability and applied face counts.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="element"/> or <paramref name="materialId"/> is <c>null</c>.</exception>
        public static ElementFacePaintOutcome PaintElementFaces(RevitElem element, RevitElemId materialId)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (materialId == null) throw new ArgumentNullException(nameof(materialId));

            return ApplyToDirectFaces(element, (doc, id, face) => doc.Paint(id, face, materialId));
        }

        /// <summary>
        /// Removes paint from each direct top-level solid or face on <paramref name="element"/> once.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Only direct top-level <see cref="Solid"/> and <see cref="Face"/> objects are collected;
        /// <see cref="GeometryInstance"/> geometry is intentionally skipped.
        /// </para>
        /// <para>
        /// <see cref="ElementFacePaintOutcome.AppliedFaceCount"/> reports the invocation count
        /// (<see cref="ElementFacePaintOutcome.CollectedFaceCount"/>), because <see cref="Autodesk.Revit.DB.Document.RemovePaint"/>
        /// is a no-op on unpainted faces. This operation is non-atomic across faces unless wrapped in a caller-managed transaction.
        /// </para>
        /// </remarks>
        /// <param name="element">The Revit element whose direct painted faces will be cleared.</param>
        /// <returns>An <see cref="ElementFacePaintOutcome"/> describing geometry availability and invoked face counts.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="element"/> is <c>null</c>.</exception>
        public static ElementFacePaintOutcome RemovePaintElementFaces(RevitElem element)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));

            return ApplyToDirectFaces(element, (doc, id, face) => doc.RemovePaint(id, face));
        }

        /// <summary>
        /// Paints every direct face in an element with a material.
        /// Delegates to <see cref="PaintElementFaces"/>; non-throwing when element geometry is <c>null</c>.
        /// </summary>
        /// <param name="Element">The Revit element to paint.</param>
        /// <param name="MaterialId">The material ID to apply.</param>
        /// <returns>The passed <paramref name="Element"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="Element"/> or <paramref name="MaterialId"/> is <c>null</c>.</exception>
        public static RevitElem PaintElement(RevitElem Element, RevitElemId MaterialId)
        {
            PaintElementFaces(Element, MaterialId);
            return Element;
        }

        /// <summary>
        /// Removes all painted direct faces on an element.
        /// Delegates to <see cref="RemovePaintElementFaces"/>; non-throwing when element geometry is <c>null</c>.
        /// </summary>
        /// <param name="Element">The Revit element to clear paint from.</param>
        /// <returns>The passed <paramref name="Element"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="Element"/> is <c>null</c>.</exception>
        public static RevitElem RemovePaintElement(RevitElem Element)
        {
            RemovePaintElementFaces(Element);
            return Element;
        }

        #region Helper Functions

        private static IReadOnlyList<Face> CollectDirectFaces(RevitElem element, out bool hasGeometry)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));

            var faces = new List<Face>();
            using (Options op = new Options())
            {
                GeometryElement? geoElem = element.get_Geometry(op);
                if (geoElem == null)
                {
                    hasGeometry = false;
                    return faces;
                }

                hasGeometry = true;
                foreach (GeometryObject geo in geoElem)
                {
                    if (geo is Solid solid)
                    {
                        foreach (Face face in solid.Faces)
                        {
                            faces.Add(face);
                        }
                    }
                    else if (geo is Face face)
                    {
                        faces.Add(face);
                    }
                }
            }

            return faces;
        }

        private static ElementFacePaintOutcome ApplyToDirectFaces(
            RevitElem element,
            Action<RevitDoc, RevitElemId, Face> applyFace)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (applyFace == null) throw new ArgumentNullException(nameof(applyFace));

            IReadOnlyList<Face> faces = CollectDirectFaces(element, out bool hasGeometry);
            if (!hasGeometry || faces.Count == 0)
            {
                return new ElementFacePaintOutcome(hasGeometry, faces.Count, 0);
            }

            RevitDoc document = element.Document;
            RevitElemId elementId = element.Id;
            int appliedCount = 0;

            foreach (Face face in faces)
            {
                applyFace(document, elementId, face);
                appliedCount++;
            }

            return new ElementFacePaintOutcome(hasGeometry, faces.Count, appliedCount);
        }

        private static void _transferParameters(RevitElem SourceElement, RevitElem DestinationElement)
        {
            ParameterSet sourceParameters = SourceElement.Parameters;

            foreach (Parameter sourceParam in sourceParameters)
            {
                if (sourceParam.IsReadOnly == false)
                {
                    Definition def = sourceParam.Definition;
                    Parameter destinationParam = DestinationElement.get_Parameter(def);

                    StorageType st = sourceParam.StorageType;
                    switch (st)
                    {
                        case StorageType.Double:
                            destinationParam.Set(sourceParam.AsDouble());
                            break;
                        case StorageType.ElementId:
                            destinationParam.Set(sourceParam.AsElementId());
                            break;
                        case StorageType.Integer:
                            destinationParam.Set(sourceParam.AsInteger());
                            break;
                        case StorageType.String:
                            destinationParam.Set(sourceParam.AsString());
                            break;
                    }
                }
            }
        }
        #endregion
    }
}
