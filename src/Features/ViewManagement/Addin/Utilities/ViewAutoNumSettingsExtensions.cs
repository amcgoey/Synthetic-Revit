using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Synthetic.Features.ViewManagement.Utilities;

namespace Synthetic.Features.ViewManagement.Settings
{
    /// <summary>
    /// Revit-coupled <see cref="FamilySymbol"/> validation and lookup helpers for <see cref="ViewAutoNumSettings"/>.
    /// </summary>
    public static class ViewAutoNumSettingsExtensions
    {
        /// <summary>
        /// Checks if all setting values are populated, the configured Generic Annotation symbol is loaded in <paramref name="doc"/>,
        /// and both configured X and Y grid spacing parameters exist as strictly positive <see cref="StorageType.Double"/> values.
        /// </summary>
        public static bool IsValid(this ViewAutoNumSettings settings, Document doc)
        {
            if (settings == null || !settings.IsValid() || doc == null || !doc.IsValidObject)
            {
                return false;
            }

            FamilySymbol? symbol = ViewAutoNumberUtility.ResolveFamilySymbol(
                doc,
                settings.ViewAutoNumFamily,
                settings.ViewAutoNumFamilyType);

            if (symbol == null)
            {
                return false;
            }

            return ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, settings.ViewAutoNumXGridName, out _) &&
                   ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, settings.ViewAutoNumYGridName, out _);
        }

        /// <summary>
        /// Returns sorted, distinct Generic Annotation family names loaded in <paramref name="doc"/>.
        /// </summary>
        public static IReadOnlyList<string> GetAnnotationFamilyNames(Document doc)
        {
            if (doc == null || !doc.IsValidObject)
            {
                return Array.Empty<string>();
            }

            return new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                .Cast<FamilySymbol>()
                .Select(fs => fs.Family?.Name)
                .Where(name => !string.IsNullOrEmpty(name))
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Returns sorted, distinct Generic Annotation family type names for <paramref name="familyName"/> in <paramref name="doc"/>.
        /// </summary>
        public static IReadOnlyList<string> GetAnnotationTypeNames(Document doc, string familyName)
        {
            if (doc == null || !doc.IsValidObject || string.IsNullOrWhiteSpace(familyName))
            {
                return Array.Empty<string>();
            }

            return new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                .Cast<FamilySymbol>()
                .Where(fs => fs.Family != null && fs.Family.Name.Equals(familyName, StringComparison.OrdinalIgnoreCase))
                .Select(fs => fs.Name)
                .Where(name => !string.IsNullOrEmpty(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Returns distinct, sorted <see cref="StorageType.Double"/> parameter names for the Generic Annotation symbol
        /// matching <paramref name="familyName"/> and <paramref name="typeName"/> in <paramref name="doc"/>.
        /// </summary>
        public static IReadOnlyList<string> GetGridSpacingParameterNames(Document doc, string familyName, string typeName)
        {
            if (doc == null || !doc.IsValidObject || string.IsNullOrWhiteSpace(familyName) || string.IsNullOrWhiteSpace(typeName))
            {
                return Array.Empty<string>();
            }

            FamilySymbol? symbol = ViewAutoNumberUtility.ResolveFamilySymbol(doc, familyName, typeName);
            return ViewAutoNumberUtility.GetGridSpacingParameterNames(symbol);
        }
    }
}
