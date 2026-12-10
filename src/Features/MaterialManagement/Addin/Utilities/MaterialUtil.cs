using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Visual;
using Synthetic.Platform.IO;
using revitDB = Autodesk.Revit.DB;
using revitDoc = Autodesk.Revit.DB.Document;
using revitMaterial = Autodesk.Revit.DB.Material;

namespace Synthetic.Features.MaterialManagement.Utilities
{
    /// <summary>
    /// Extensions of Dynamo Revit
    /// </summary>
    public class MaterialUtil
    {
        /// <summary>
        /// The default path to the Autodesk Shared Materials Textures directory.
        /// </summary>
        public const string AutodeskMaterialLibrary = "C:\\Program Files (x86)\\Common Files\\Autodesk Shared\\Materials\\Textures";

        internal MaterialUtil() { }

        /// <summary>
        /// Gets a material given its name and document
        /// </summary>
        /// <param name="Name">Name of a material</param>
        /// <param name="Document">Document to get the material from</param>
        /// <returns name="Material">A Autodeks.Revit.DB.Material</returns>
        public static revitMaterial? GetByNameDocument(string Name, revitDoc Document)
        {
            revitDB.FilteredElementCollector collector
                = new revitDB.FilteredElementCollector(Document);

            collector
                .OfClass(typeof(revitDB.Material))
                .OfType<revitDB.Material>();

            return collector
                .OfType<revitDB.Material>()
                .FirstOrDefault(
                m => m.Name.Equals(Name));
        }

        /// <summary>
        /// Retrieves all material elements in the specified document.
        /// </summary>
        /// <param name="Document">The Revit document.</param>
        /// <returns>A FilteredElementCollector containing the materials.</returns>
        public static FilteredElementCollector GetAllMaterials(revitDoc Document)
        {
            revitDB.FilteredElementCollector collector
                = new revitDB.FilteredElementCollector(Document);

            collector
                .OfClass(typeof(revitDB.Material))
                .OfType<revitDB.Material>();

            return collector;
        }

        /// <summary>
        /// Gets all the connected files with paths associated with a material.
        /// </summary>
        /// <param name="Material">A revit material</param>
        /// <returns name="Paths">Full file names with paths</returns>
        public static List<string>? GetMaterialBitmapPaths(revitMaterial Material)
        {
            List<string>? paths = null;

            revitDB.ElementId appearanceAssetID = Material.AppearanceAssetId;

#if REVIT2023
            if (appearanceAssetID.IntegerValue != -1)
#else
            if (appearanceAssetID.Value != -1)
#endif
                {
                    paths = new List<string>();
                revitDB.AppearanceAssetElement? assetElem = Material.Document.GetElement(appearanceAssetID) as revitDB.AppearanceAssetElement;

                if (assetElem != null)
                {
                    Asset renderingAsset = assetElem.GetRenderingAsset();

                    for (int idx = 0; idx < renderingAsset.Size; idx++)
                    {
                        AssetProperty property = renderingAsset.Get(idx);
                        List<string> tempPath = _ReadAssetPropertyPaths(property);
                        if (tempPath != null && tempPath.Count > 0)
                        {
                            paths.AddRange(tempPath);
                        }
                    }
                }
            }
            return paths;
        }

        /// <summary>
        /// Given a material list and a <see cref="SearchPaths"/> object, replaces the path of any bitmaps in the materials based on the search paths.
        /// </summary>
        /// <param name="Materials">A list of <see cref="revitMaterial"/> elements.</param>
        /// <param name="searchPaths">A <see cref="SearchPaths"/> object that includes a prioritized list of search paths.</param>
        /// <param name="ReplaceRelativePaths">If <c>true</c>, replaces files that are relative or pipe-delimited library paths; otherwise only fully qualified paths.</param>
        /// <param name="RunTest">If <c>false</c>, replaces the paths inside <see cref="AppearanceAssetEditScope"/>. If <c>true</c>, evaluates replacements without editing any material.</param>
        /// <returns>
        /// A dictionary containing <c>"Paths Replaced"</c> and <c>"Paths NOT Replaced"</c> string lists accumulated across all materials.
        /// </returns>
        public static Dictionary<string, object> ReplaceBitmapPaths(
            List<revitMaterial> Materials,
            SearchPaths searchPaths,
            bool ReplaceRelativePaths = false,
            bool RunTest = false)
        {
            return ReplaceBitmapPaths(Materials, searchPaths, ReplaceRelativePaths, RunTest, resolver: null);
        }

        internal static Dictionary<string, object> ReplaceBitmapPaths(
            List<revitMaterial> Materials,
            SearchPaths searchPaths,
            bool ReplaceRelativePaths,
            bool RunTest,
            Func<string?, SearchPaths, bool, BitmapPathResolution>? resolver)
        {
            var pathsReplaced = new List<string>();
            var pathsNotReplaced = new List<string>();

            if (searchPaths != null && Materials != null && Materials.Count > 0)
            {
                Func<string?, SearchPaths, bool, BitmapPathResolution> resolveBitmapPath =
                    resolver ?? MaterialBitmapPathResolver.Resolve;
                var visitedAssets = new HashSet<(revitDoc Document, revitDB.ElementId AssetId)>();

                foreach (revitMaterial Material in Materials)
                {
                    if (Material == null || !Material.IsValidObject)
                    {
                        continue;
                    }

                    revitDB.ElementId appearanceAssetId = Material.AppearanceAssetId;
                    if (appearanceAssetId == null || appearanceAssetId == revitDB.ElementId.InvalidElementId)
                    {
                        continue;
                    }

                    revitDoc document = Material.Document;
                    if (!visitedAssets.Add((document, appearanceAssetId)))
                    {
                        continue;
                    }

                    revitDB.AppearanceAssetElement? assetElem =
                        document.GetElement(appearanceAssetId) as revitDB.AppearanceAssetElement;

                    if (assetElem != null)
                    {
                        _ReplaceBitmapPaths(
                            assetElem,
                            searchPaths,
                            ReplaceRelativePaths,
                            RunTest,
                            resolveBitmapPath,
                            pathsReplaced,
                            pathsNotReplaced);
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "Paths Replaced", pathsReplaced },
                { "Paths NOT Replaced", pathsNotReplaced }
            };
        }

        private static void _ReplaceBitmapPaths(
            revitDB.AppearanceAssetElement assetElem,
            SearchPaths searchPaths,
            bool ReplaceRelativePaths,
            bool RunTest,
            Func<string?, SearchPaths, bool, BitmapPathResolution> resolver,
            List<string> pathsReplaced,
            List<string> pathsNotReplaced)
        {
            if (RunTest)
            {
                Asset? readOnlyAsset = assetElem.GetRenderingAsset();
                ProcessRenderAssetBitmaps(
                    readOnlyAsset,
                    searchPaths,
                    ReplaceRelativePaths,
                    applyChanges: false,
                    resolver,
                    pathsReplaced,
                    pathsNotReplaced);
                return;
            }

            if (assetElem.Document.IsReadOnly || !assetElem.Document.IsModifiable)
            {
                throw new InvalidOperationException(
                    "ReplaceBitmapPaths requires an open writable transaction when RunTest is false.");
            }

            using (AppearanceAssetEditScope editScope = new AppearanceAssetEditScope(assetElem.Document))
            {
                try
                {
                    // Returns an editable copy of the appearance asset.
                    Asset? renderAsset = editScope.Start(assetElem.Id);
                    ProcessRenderAssetBitmaps(
                        renderAsset,
                        searchPaths,
                        ReplaceRelativePaths,
                        applyChanges: true,
                        resolver,
                        pathsReplaced,
                        pathsNotReplaced);

                    if (editScope.IsActive)
                    {
                        editScope.Commit(true);
                    }
                }
                catch
                {
                    if (editScope.IsActive && assetElem.Document.IsModifiable)
                    {
                        try
                        {
                            editScope.Cancel();
                        }
                        catch (Exception cancelEx)
                        {
                            Debug.WriteLine($"[MaterialUtil] Failed to cancel AppearanceAssetEditScope: {cancelEx.Message}");
                        }
                    }

                    throw;
                }
            }
        }

        private static void ProcessRenderAssetBitmaps(
            Asset? renderAsset,
            SearchPaths searchPaths,
            bool replaceRelativePaths,
            bool applyChanges,
            Func<string?, SearchPaths, bool, BitmapPathResolution> resolver,
            List<string> pathsReplaced,
            List<string> pathsNotReplaced)
        {
            if (renderAsset == null)
            {
                return;
            }

            for (int idx = 0; idx < renderAsset.Size; idx++)
            {
                AssetProperty? property = renderAsset.Get(idx);
                if (property == null || property.NumberOfConnectedProperties != 1)
                {
                    continue;
                }

                Asset? connectedAsset = property.GetSingleConnectedAsset();
                if (connectedAsset == null)
                {
                    continue;
                }

                AssetPropertyString? bitmapProperty =
                    connectedAsset.FindByName(UnifiedBitmap.UnifiedbitmapBitmap) as AssetPropertyString
                    ?? connectedAsset.FindByName(BumpMap.BumpmapBitmap) as AssetPropertyString;

                if (bitmapProperty == null)
                {
                    continue;
                }

                BitmapPathResolution resolution = resolver(bitmapProperty.Value, searchPaths, replaceRelativePaths);
                switch (resolution.Status)
                {
                    case BitmapPathResolutionStatus.SkippedEmpty:
                        continue;

                    case BitmapPathResolutionStatus.CandidateFound:
                        if (string.IsNullOrEmpty(resolution.ResolvedPath))
                        {
                            pathsNotReplaced.Add(resolution.OriginalPath);
                            break;
                        }

                        if (applyChanges)
                        {
                            if (!bitmapProperty.IsReadOnly && bitmapProperty.IsValidValue(resolution.ResolvedPath!))
                            {
                                bitmapProperty.Value = resolution.ResolvedPath!;
                                pathsReplaced.Add(resolution.ResolvedPath!);
                            }
                            else
                            {
                                pathsNotReplaced.Add(resolution.OriginalPath);
                            }
                        }
                        else
                        {
                            pathsReplaced.Add(resolution.ResolvedPath!);
                        }
                        break;

                    case BitmapPathResolutionStatus.AlreadyMatches:
                    case BitmapPathResolutionStatus.NotEligible:
                    case BitmapPathResolutionStatus.NotFoundInSearchPaths:
                    default:
                        pathsNotReplaced.Add(resolution.OriginalPath);
                        break;
                }
            }
        }

        /// <summary>
        /// Checks if a AssetProperty has connected properties and if those connected properties have a bitmap path, it returns the path.
        /// </summary>
        /// <param name="assetProperty">A Revit AssetProperty element</param>
        /// <returns name="paths">Bitmap paths</returns>
        private static List<string> _ReadAssetPropertyPaths(AssetProperty assetProperty)
        {
            List<string> paths = new List<string>();

            if (assetProperty.NumberOfConnectedProperties == 1)
            {
                Asset connectedAsset = assetProperty.GetSingleConnectedAsset();
                if (connectedAsset != null)
                {
                    AssetPropertyString? bitmapProperty = connectedAsset.FindByName(UnifiedBitmap.UnifiedbitmapBitmap) as AssetPropertyString;

                    if (bitmapProperty == null)
                    {
                        bitmapProperty = connectedAsset.FindByName(BumpMap.BumpmapBitmap) as AssetPropertyString;
                    }
                    if (bitmapProperty != null && bitmapProperty.Value != "")
                    {
                        string? path = bitmapProperty.Value;
                        if (path != null && (path.StartsWith("1\\", true, CultureInfo.CurrentCulture) ||
                            path.StartsWith("2\\", true, CultureInfo.CurrentCulture) ||
                            path.StartsWith("3\\", true, CultureInfo.CurrentCulture)))
                        {
                            path = AutodeskMaterialLibrary + "\\" + path;
                        }
                        if (path != null)
                        {
                            paths.Add(path);
                        }
                        path = null;
                    }
                }
            }
            else
            {
                int num = assetProperty.NumberOfConnectedProperties;
            }

            return paths;
        }
    }
}
