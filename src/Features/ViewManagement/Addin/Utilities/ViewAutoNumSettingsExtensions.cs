using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Synthetic.Features.ViewManagement.Settings
{
    /// <summary>
    /// Revit-coupled <see cref="FamilySymbol"/> validation and lookup helpers for <see cref="ViewAutoNumSettings"/>.
    /// </summary>
    public static class ViewAutoNumSettingsExtensions
    {
        /// <summary>
        /// Checks if all setting values are populated and the configured family and type are loaded in <paramref name="doc"/>.
        /// </summary>
        public static bool IsValid(this ViewAutoNumSettings settings, Document doc)
        {
            if (settings == null || !settings.IsValid() || doc == null)
            {
                return false;
            }

            try
            {
                var symbol = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => fs.Family != null &&
                                          fs.Name.Equals(settings.ViewAutoNumFamilyType, StringComparison.OrdinalIgnoreCase) &&
                                          fs.Family.Name.Equals(settings.ViewAutoNumFamily, StringComparison.OrdinalIgnoreCase));
                return symbol != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Returns sorted, distinct Generic Annotation family names loaded in <paramref name="doc"/>.
        /// </summary>
        public static IReadOnlyList<string> GetAnnotationFamilyNames(Document doc)
        {
            if (doc == null)
            {
                return Array.Empty<string>();
            }

            try
            {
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
            catch (Exception)
            {
                return Array.Empty<string>();
            }
        }

        /// <summary>
        /// Returns sorted, distinct Generic Annotation family type names for <paramref name="familyName"/> in <paramref name="doc"/>.
        /// </summary>
        public static IReadOnlyList<string> GetAnnotationTypeNames(Document doc, string familyName)
        {
            if (doc == null || string.IsNullOrEmpty(familyName))
            {
                return Array.Empty<string>();
            }

            try
            {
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
            catch (Exception)
            {
                return Array.Empty<string>();
            }
        }
    }
}
