using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Synthetic.RevitDOM.Models;

namespace Synthetic.RevitDOM.Operations
{
    /// <summary>
    /// Pure headless JSON serialization and polymorphic hydration for <see cref="ObjectModel"/> / <see cref="ElementModel"/> graphs.
    /// </summary>
    public static class PocoJsonSerializer
    {
        /// <summary>
        /// Pure headless serialization: emits indented JSON top-level bucket dictionaries in canonical order driven by <see cref="StandardTypeMetadataRegistry"/>.
        /// Uses 'FilledRegionTypes', omits empty buckets, preserves 'Elements' list if non-empty,
        /// sorts bucket keys deterministically (OrdinalIgnoreCase then Ordinal), and resolves duplicate keys via last-in-wins with a logged warning.
        /// </summary>
        public static string ToJson(IEnumerable<ObjectModel> models)
        {
            if (models == null) throw new ArgumentNullException(nameof(models));
            SerializationResultModel.ClearWarnings();

            var descriptors = StandardTypeMetadataRegistry.GetAllDescriptors();
            var bucketMap = new Dictionary<string, Dictionary<string, ElementModel>>(StringComparer.Ordinal);
            foreach (var desc in descriptors)
            {
                bucketMap[desc.BucketName] = new Dictionary<string, ElementModel>(StringComparer.Ordinal);
            }

            var fallbackElements = new List<ElementModel>();

            foreach (var model in models)
            {
                if (model == null) continue;

                var desc = StandardTypeMetadataRegistry.GetDescriptorByModel(model);
                if (desc != null)
                {
                    // Exclude internal dimension style name on ToJson per spec
                    if (desc.BucketName == "DimensionTypes" &&
                        string.Equals((model as ElementModel)?.Name, DimensionTypeModel.InternalDimStyleName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (model is ElementModel em)
                    {
                        string key = desc.GetKey(model);
                        var bucketDict = bucketMap[desc.BucketName];
                        if (bucketDict.ContainsKey(key))
                        {
                            SerializationResultModel.LogWarning($"Duplicate key '{key}' encountered in bucket '{desc.BucketName}'. Overwriting previous entry with last-in-wins.");
                        }
                        bucketDict[key] = em;
                    }
                }
                else if (model is ElementModel em)
                {
                    fallbackElements.Add(em);
                }
            }

            // Construct output in canonical registry order using JObject
            var root = new JObject();

            foreach (var desc in descriptors)
            {
                var bucketDict = bucketMap[desc.BucketName];
                if (bucketDict.Count > 0)
                {
                    var sortedKeys = bucketDict.Keys
                        .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(k => k, StringComparer.Ordinal);

                    var bucketObj = new JObject();
                    foreach (var key in sortedKeys)
                    {
                        var entry = bucketDict[key];
                        bucketObj[key] = JToken.FromObject(entry);
                    }
                    root[desc.BucketName] = bucketObj;
                }
            }

            // Preserve Elements list if non-empty
            if (fallbackElements.Count > 0)
            {
                var sortedFallback = fallbackElements
                    .OrderBy(x => x.Class ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(x => x.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase);

                var array = new JArray();
                foreach (var em in sortedFallback)
                {
                    array.Add(JToken.FromObject(em));
                }
                root["Elements"] = array;
            }

            return root.ToString(Formatting.Indented);
        }

        /// <summary>
        /// Pure headless deserialization: reads values across current and legacy bucket names (including 'FilledRegionTypes' and 'FillRegionTypes'),
        /// ignores key formatting, infers default .Class from bucket when omitted, promotes legacy TextElementType inside ElementTypes,
        /// sets IsTemplate = true for ViewTemplates, and hydrates exact registered ModelType subclasses polymorphically via .Class.
        /// </summary>
        public static IEnumerable<ElementModel> FromJson(string json)
        {
            SerializationResultModel.ClearWarnings();

            if (string.IsNullOrWhiteSpace(json))
            {
                return Enumerable.Empty<ElementModel>();
            }

            var results = new List<ElementModel>();
            JObject root;
            try
            {
                root = JObject.Parse(json);
            }
            catch
            {
                return Enumerable.Empty<ElementModel>();
            }

            var serializer = new JsonSerializer();

            foreach (var prop in root.Properties())
            {
                string bucketName = prop.Name;
                if (prop.Value == null) continue;

                // Handle generic Elements fallback array
                if (string.Equals(bucketName, "Elements", StringComparison.OrdinalIgnoreCase))
                {
                    if (prop.Value is JArray array)
                    {
                        foreach (var token in array)
                        {
                            if (token is JObject itemObj)
                            {
                                var model = HydrateModel(itemObj, null, bucketName, serializer);
                                if (model != null)
                                {
                                    results.Add(model);
                                }
                            }
                        }
                    }
                    continue;
                }

                // Handle standard/legacy bucket dictionaries
                if (prop.Value is JObject dictObj)
                {
                    var desc = StandardTypeMetadataRegistry.GetDescriptorByBucket(bucketName);

                    foreach (var entryProp in dictObj.Properties())
                    {
                        if (entryProp.Value is JObject itemObj)
                        {
                            var model = HydrateModel(itemObj, desc, bucketName, serializer);
                            if (model != null)
                            {
                                results.Add(model);
                            }
                        }
                    }
                }
            }

            return results;
        }

        private static ElementModel? HydrateModel(
            JObject itemObj,
            StandardTypeDescriptor? desc,
            string bucketName,
            JsonSerializer serializer)
        {
            try
            {
                string? explicitClass = itemObj["Class"]?.ToString();
                string? className = explicitClass;

                if (string.IsNullOrEmpty(className) && desc != null)
                {
                    className = desc.DefaultClass;
                }

                Type targetType = ResolveHydrationTargetType(className, desc, bucketName);

                if (targetType == typeof(ViewModel))
                {
                    MigrateLegacyViewJObject(itemObj, className);
                }

                var model = (ElementModel?)itemObj.ToObject(targetType, serializer);
                if (model == null) return null;

                if (string.IsNullOrEmpty(model.Class) && !string.IsNullOrEmpty(className))
                {
                    model.Class = NormalizeViewClassName(className)!;
                }

                // Force ElementModel.IsTemplate = true and ViewModel.IsViewTemplate = true for ViewTemplates
                if (string.Equals(bucketName, "ViewTemplates", StringComparison.OrdinalIgnoreCase) ||
                    (desc != null && desc.BucketName == "ViewTemplates"))
                {
                    model.IsTemplate = true;
                    if (model is ViewModel vm)
                    {
                        vm.IsViewTemplate = true;
                    }
                }

                return model;
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Skipped invalid or corrupt element in bucket '{bucketName}': {ex.Message}");
                return null;
            }
        }

        internal static bool IsViewClass(string? className)
        {
            if (string.IsNullOrWhiteSpace(className)) return false;
            string normalized = NormalizeViewClassName(className)!;
            return string.Equals(normalized, "Autodesk.Revit.DB.View", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "Autodesk.Revit.DB.ViewPlan", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "Autodesk.Revit.DB.ViewSheet", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "Autodesk.Revit.DB.ViewSchedule", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "Autodesk.Revit.DB.ViewDrafting", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "Autodesk.Revit.DB.ViewSection", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "Autodesk.Revit.DB.View3D", StringComparison.OrdinalIgnoreCase);
        }

        internal static string? NormalizeViewClassName(string? className)
        {
            if (string.IsNullOrWhiteSpace(className)) return className;
            string trimmed = className!.Trim();
            if (trimmed.IndexOf('.') < 0 &&
                (string.Equals(trimmed, "View", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(trimmed, "ViewPlan", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(trimmed, "ViewSheet", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(trimmed, "ViewSchedule", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(trimmed, "ViewDrafting", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(trimmed, "ViewSection", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(trimmed, "View3D", StringComparison.OrdinalIgnoreCase)))
            {
                // Canonicalize exact casing for known short aliases
                if (string.Equals(trimmed, "View3D", StringComparison.OrdinalIgnoreCase)) return "Autodesk.Revit.DB.View3D";
                if (string.Equals(trimmed, "ViewPlan", StringComparison.OrdinalIgnoreCase)) return "Autodesk.Revit.DB.ViewPlan";
                if (string.Equals(trimmed, "ViewSheet", StringComparison.OrdinalIgnoreCase)) return "Autodesk.Revit.DB.ViewSheet";
                if (string.Equals(trimmed, "ViewSchedule", StringComparison.OrdinalIgnoreCase)) return "Autodesk.Revit.DB.ViewSchedule";
                if (string.Equals(trimmed, "ViewDrafting", StringComparison.OrdinalIgnoreCase)) return "Autodesk.Revit.DB.ViewDrafting";
                if (string.Equals(trimmed, "ViewSection", StringComparison.OrdinalIgnoreCase)) return "Autodesk.Revit.DB.ViewSection";
                return "Autodesk.Revit.DB.View";
            }
            return trimmed;
        }

        internal static void MigrateLegacyViewJObject(JObject itemObj, string? fallbackClassName = null)
        {
            if (itemObj == null) return;

            // 1. Normalize short View class aliases
            string? rawClass = itemObj["Class"]?.ToString() ?? fallbackClassName;
            if (!string.IsNullOrWhiteSpace(rawClass))
            {
                string? normalized = NormalizeViewClassName(rawClass);
                if (!string.IsNullOrEmpty(normalized))
                {
                    itemObj["Class"] = normalized;
                }
            }

            // 2. Migrate legacy IsTemplate -> IsViewTemplate
            if (itemObj["IsViewTemplate"] == null && itemObj["IsTemplate"] != null)
            {
                itemObj["IsViewTemplate"] = itemObj["IsTemplate"];
            }
            itemObj.Remove("IsTemplate");

            // 3. Normalize nested PlanSettings fields (UnderlayId -> UnderlayBaseLevelId, integer UnderlayOrientation)
            if (itemObj["PlanSettings"] is JObject existingPlanSettings)
            {
                if (existingPlanSettings["UnderlayBaseLevelId"] == null &&
                    existingPlanSettings["UnderlayId"] != null &&
                    existingPlanSettings["UnderlayId"]!.Type != JTokenType.Null)
                {
                    existingPlanSettings["UnderlayBaseLevelId"] = existingPlanSettings["UnderlayId"];
                }
                existingPlanSettings.Remove("UnderlayId");

                if (existingPlanSettings["UnderlayOrientation"] != null &&
                    existingPlanSettings["UnderlayOrientation"]!.Type == JTokenType.Integer)
                {
                    existingPlanSettings["UnderlayOrientation"] = ConvertUnderlayOrientationToken(existingPlanSettings["UnderlayOrientation"]!);
                }
            }

            // 4. Migrate flat plan fields (ViewRange, UnderlayId, UnderlayOrientation) -> PlanSettings
            bool hasFlatPlanFields = itemObj["ViewRange"] != null ||
                                     itemObj["UnderlayId"] != null ||
                                     itemObj["UnderlayOrientation"] != null;
            if (hasFlatPlanFields)
            {
                var planSettings = itemObj["PlanSettings"] as JObject ?? new JObject();
                if (planSettings["ViewRange"] == null && itemObj["ViewRange"] != null && itemObj["ViewRange"]!.Type != JTokenType.Null)
                {
                    planSettings["ViewRange"] = itemObj["ViewRange"];
                }
                if (planSettings["UnderlayBaseLevelId"] == null && itemObj["UnderlayId"] != null && itemObj["UnderlayId"]!.Type != JTokenType.Null)
                {
                    planSettings["UnderlayBaseLevelId"] = itemObj["UnderlayId"];
                }
                if (planSettings["UnderlayOrientation"] == null && itemObj["UnderlayOrientation"] != null && itemObj["UnderlayOrientation"]!.Type != JTokenType.Null)
                {
                    planSettings["UnderlayOrientation"] = ConvertUnderlayOrientationToken(itemObj["UnderlayOrientation"]!);
                }

                itemObj.Remove("ViewRange");
                itemObj.Remove("UnderlayId");
                itemObj.Remove("UnderlayOrientation");

                if (planSettings.HasValues)
                {
                    itemObj["PlanSettings"] = planSettings;
                }
            }

            // 4. Migrate List<int>/List<long> NonControlledParameterIds -> List<ElementIdModel>
            if (itemObj["NonControlledParameterIds"] is JArray nonControlledArray)
            {
                for (int i = 0; i < nonControlledArray.Count; i++)
                {
                    var token = nonControlledArray[i];
                    if (token.Type == JTokenType.Integer)
                    {
                        long idVal = token.Value<long>();
                        nonControlledArray[i] = new JObject
                        {
                            ["Class"] = string.Empty,
                            ["Category"] = string.Empty,
                            ["Name"] = string.Empty,
                            ["Id"] = idVal
                        };
                    }
                }
            }
        }

        private static JToken ConvertUnderlayOrientationToken(JToken token)
        {
            if (token.Type == JTokenType.Integer)
            {
                int val = token.Value<int>();
                string enumValue = val == 1 ? "LookUp" : "LookDown";
                return new JObject
                {
                    ["Type"] = "Autodesk.Revit.DB.UnderlayOrientation",
                    ["Value"] = enumValue
                };
            }
            return token;
        }

        private static Type ResolveHydrationTargetType(
            string? className,
            StandardTypeDescriptor? desc,
            string bucketName)
        {
            if (IsViewClass(className) ||
                string.Equals(bucketName, "Views", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(bucketName, "ViewTemplates", StringComparison.OrdinalIgnoreCase) ||
                (desc != null && (desc.BucketName == "Views" || desc.BucketName == "ViewTemplates")))
            {
                return typeof(ViewModel);
            }

            // Try exact class resolution from registry
            if (!string.IsNullOrEmpty(className))
            {
                var classDesc = StandardTypeMetadataRegistry.GetDescriptorByClass(className);
                if (classDesc != null)
                {
                    return classDesc.ModelType;
                }
            }

            // Fallback to bucket descriptor model type
            if (desc != null)
            {
                return desc.ModelType;
            }

            return typeof(ElementModel);
        }
    }
}
