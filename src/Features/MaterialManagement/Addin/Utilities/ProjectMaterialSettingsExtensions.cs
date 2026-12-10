using System;
using System.IO;
using Autodesk.Revit.DB;

namespace Synthetic.Features.MaterialManagement.Settings
{
    /// <summary>
    /// Revit-coupled path resolution and validation helpers for <see cref="ProjectMaterialSettings"/>.
    /// </summary>
    public static class ProjectMaterialSettingsExtensions
    {
        /// <summary>
        /// Resolves the absolute directory path of the project materials, accounting for cloud and workshared models.
        /// </summary>
        /// <param name="settings">The project material settings.</param>
        /// <param name="doc">The active Revit document.</param>
        /// <returns>The resolved absolute folder path, or <c>null</c> if unavailable.</returns>
        public static string? GetResolvedPath(this ProjectMaterialSettings settings, Document doc)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            // The Override Check (Highest Priority)
            if (!string.IsNullOrEmpty(settings.OverrideFolderPath))
            {
                return settings.OverrideFolderPath;
            }

            // The Null Check
            if (doc == null || !doc.IsValidObject)
            {
                return null;
            }

            // The Cloud Intercept (Crucial)
            if (doc.IsModelInCloud)
            {
                return null;
            }

            // The Unsaved File Check
            if (string.IsNullOrEmpty(doc.PathName))
            {
                return null;
            }

            string? basePath = null;

            // The Workshared Check
            if (doc.IsWorkshared)
            {
                try
                {
                    ModelPath centralModelPath = doc.GetWorksharingCentralModelPath();
                    if (centralModelPath != null)
                    {
                        basePath = ModelPathUtils.ConvertModelPathToUserVisiblePath(centralModelPath);
                    }
                }
                catch
                {
                    // Fallback
                }
            }

            // The Local Fallback
            if (string.IsNullOrEmpty(basePath))
            {
                basePath = doc.PathName;
            }

            if (string.IsNullOrEmpty(basePath))
            {
                return null;
            }

            // The Path Construction
            try
            {
                string? dir = Path.GetDirectoryName(basePath);
                if (string.IsNullOrEmpty(dir)) return null;

                string relative = settings.DefaultRelativePath ?? ".\\Materials\\";
                return Path.GetFullPath(Path.Combine(dir, relative));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Validates that the resolved project material folder path exists on disk for the given document.
        /// </summary>
        public static bool IsValid(this ProjectMaterialSettings settings, Document doc)
        {
            string? path = settings.GetResolvedPath(doc);
            return !string.IsNullOrEmpty(path) && Directory.Exists(path);
        }
    }
}
