using System;
using System.Linq;
using Autodesk.Revit.DB;

namespace Synthetic.Features.ViewManagement.Settings
{
    /// <summary>
    /// Revit-coupled <see cref="FamilySymbol"/> validation helpers for <see cref="ViewAutoNumSettings"/>.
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
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => fs.Name.Equals(settings.ViewAutoNumFamilyType, StringComparison.OrdinalIgnoreCase) &&
                                          fs.Family.Name.Equals(settings.ViewAutoNumFamily, StringComparison.OrdinalIgnoreCase));
                return symbol != null;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
