using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Newtonsoft.Json;
using RevitView = Autodesk.Revit.DB.View;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;

namespace Synthetic.RevitDOM.Operations.Diffing
{
    /// <summary>
    /// Implementation of IDiffEngine that compares a collection of pure POCO ObjectModels against a live Revit Document.
    /// </summary>
    public class PocoToRevitDiffEngine : IDiffEngine<IEnumerable<ObjectModel>, Document>
    {
        private readonly IIdentityService _identityService;

        /// <summary>
        /// Initializes a new instance of the <see cref="PocoToRevitDiffEngine"/> class.
        /// </summary>
        public PocoToRevitDiffEngine() : this(null)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="PocoToRevitDiffEngine"/> class with a custom identity service.
        /// </summary>
        /// <param name="identityService">The identity service to use for resolving elements.</param>
        public PocoToRevitDiffEngine(IIdentityService? identityService)
        {
            _identityService = identityService ?? new RevitIdentityService();
        }

        /// <summary>
        /// Compares the source models against the live Revit document database and returns diff/duplicate report clusters.
        /// </summary>
        public IEnumerable<DuplicateClusterModel> Compare(
            IEnumerable<ObjectModel> source,
            Document target,
            IProgress<string>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (target == null) throw new ArgumentNullException(nameof(target));

            var clusters = new List<DuplicateClusterModel>();
            bool isFamily = target.IsFamilyDocument;
            long fakeIdCounter = -1000;

            progress?.Report("Grouping incoming models by Category...");

            var elementModels = source.OfType<ElementModel>();
            var modelsByCategory = elementModels
                .Where(m => !string.IsNullOrEmpty(m.Class) && StandardTypeRegistry.IsInDocumentScope(m, isFamily))
                .GroupBy(m => m.Category ?? "Unknown Category", StringComparer.OrdinalIgnoreCase);

            foreach (var categoryGroup in modelsByCategory)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                string categoryName = categoryGroup.Key;
                progress?.Report($"Comparing category: {categoryName}...");

                var cluster = new DuplicateClusterModel
                {
                    ClusterName = $"{categoryName}: Standards Comparison"
                };

                foreach (var incomingModel in categoryGroup)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (string.IsNullOrEmpty(incomingModel.Class)) continue;

                    if (incomingModel is CategoryModel incomingCategory)
                    {
                        Category? liveCategory = StandardTypeRegistry.ResolveTargetCategory(incomingCategory, target, _identityService);
                        if (liveCategory == null) continue;

                        CompareCategory(incomingCategory, liveCategory, target, categoryName, ref fakeIdCounter, cluster);
                        continue;
                    }

                    Element? liveElement = StandardTypeRegistry.ResolveTargetElement(incomingModel, target);
                    if (liveElement == null) continue; // No match found, skip

                    // Generate unique fake target ID for this standard element
#if REVIT2023
                    ElementId fakeTargetId = new ElementId((int)(fakeIdCounter--));
#else
                    ElementId fakeTargetId = new ElementId(fakeIdCounter--);
#endif

                    string canonicalKey = StandardTypeMetadataRegistry.GetCanonicalKey(incomingModel);

                    // Standard/POCO wrapper
                    var targetType = new DuplicateTypeModel
                    {
                        RevitTypeId = _identityService.ToModel(fakeTargetId, target, false),
                        Name = incomingModel.Name,
                        CanonicalKey = canonicalKey,
                        Parameters = new Dictionary<string, string>()
                    };

                    // Live/Existing wrapper
                    var sourceType = new DuplicateTypeModel
                    {
                        RevitTypeId = _identityService.ToModel(liveElement.Id, target, false),
                        Name = liveElement.Name,
                        CanonicalKey = canonicalKey,
                        Parameters = new Dictionary<string, string>()
                    };

                    var mapping = new TypeMappingModel
                    {
                        SourceType = sourceType,
                        TargetType = targetType,
                        RecommendedAction = RecommendedAction.Merge
                    };

                    bool isViewComparison = incomingModel is ViewModel && liveElement is RevitView;

                    // Compare parameters under ThreadStatic warning isolation
                    if (incomingModel.Parameters != null)
                    {
                        var savedWarnings = new List<string>(SerializationResultModel.CurrentThreadWarnings);
                        try
                        {
                            SerializationResultModel.ClearWarnings();
                            foreach (var paramModel in incomingModel.Parameters)
                            {
                                ParameterIdModel? pid = paramModel.ParameterId;
                                string paramKey = pid?.Name ?? pid?.BuiltInParameterName ?? pid?.SharedGuid ?? string.Empty;
                                if (string.IsNullOrEmpty(paramKey)) continue;
                                if (isViewComparison && IsViewOwnedParameter(paramModel)) continue;

                                Parameter? p = ParameterEngine.FindParameter(liveElement, pid, target, IdentityMatchMode.CrossDocument, logWarnings: false);
                                string srcStorage = p != null ? p.StorageType.ToString() : (pid?.StorageType ?? "String");
                                string srcVal = p != null ? GetParameterValueWithoutPrefix(p) : string.Empty;

                                string tgtStorage = pid?.StorageType ?? "String";
                                string tgtVal = GetJsonParameterValue(target, paramModel, _identityService);

                                bool isSchemaMismatch = (srcStorage != tgtStorage);
                                bool hasConflict = (srcVal != tgtVal);

                                sourceType.Parameters[paramKey] = $"{srcStorage}:{srcVal}";
                                targetType.Parameters[paramKey] = $"{tgtStorage}:{tgtVal}";

                                if (hasConflict || isSchemaMismatch)
                                {
                                    var row = new ParameterDiffRowModel
                                    {
                                        ParameterName = paramKey,
                                        IsSchemaMismatch = isSchemaMismatch,
                                        HasConflict = hasConflict,
                                        WinningValueElementId = _identityService.ToModel(fakeTargetId, target, false),
                                        IsInjectEnabled = (p == null)
                                    };

                                    row.Values[_identityService.ToModel(liveElement.Id, target, false)] = srcVal;
                                    row.Values[_identityService.ToModel(fakeTargetId, target, false)] = tgtVal;

                                    row.ValueList = new List<string> { srcVal, tgtVal };

                                    row.Options = new List<ParameterValueOption>
                                    {
                                        new ParameterValueOption { ElementId = _identityService.ToModel(liveElement.Id, target, false), DisplayText = srcVal },
                                        new ParameterValueOption { ElementId = _identityService.ToModel(fakeTargetId, target, false), DisplayText = tgtVal }
                                    };

                                    mapping.ParameterResolutions.Add(row);
                                }
                            }
                        }
                        finally
                        {
                            SerializationResultModel.ClearWarnings();
                            if (savedWarnings.Count > 0)
                            {
                                SerializationResultModel.CurrentThreadWarnings.AddRange(savedWarnings);
                            }
                        }
                    }

                    if (incomingModel is ViewModel incomingView && liveElement is RevitView liveView)
                    {
                        CompareViewSpecificProperties(
                            incomingView,
                            liveView,
                            target,
                            _identityService.ToModel(liveElement.Id, target, false),
                            _identityService.ToModel(fakeTargetId, target, false),
                            sourceType,
                            targetType,
                            mapping);
                    }

                    if (mapping.ParameterResolutions.Count > 0)
                    {
                        var targetItem = cluster.Items.FirstOrDefault(item => item.IsPrimary);
                        if (targetItem == null)
                        {
                            targetItem = new DuplicateItemModel
                            {
                                RevitElementId = _identityService.ToModel(ElementId.InvalidElementId, target, false),
                                ItemName = $"{incomingModel.Name} (Standard)",
                                CategoryName = categoryName,
                                IsPrimary = true,
                                IsIncludedForMerge = true,
                                IsLoadableFamily = (liveElement is Family)
                            };
                            targetItem.Types.Add(targetType);
                            cluster.Items.Add(targetItem);
                        }
                        else
                        {
                            targetItem.Types.Add(targetType);
                        }

                        var sourceItem = new DuplicateItemModel
                        {
                            RevitElementId = _identityService.ToModel(liveElement.Id, target, false),
                            ItemName = liveElement.Name,
                            CategoryName = categoryName,
                            IsPrimary = false,
                            IsIncludedForMerge = true,
                            IsLoadableFamily = (liveElement is Family)
                        };
                        sourceItem.Types.Add(sourceType);
                        cluster.Items.Add(sourceItem);

                        mapping.SourceFamily = sourceItem;
                        mapping.TargetFamily = targetItem;

                        cluster.TypeMappings.Add(mapping);
                    }
                }

                if (cluster.TypeMappings.Count > 0)
                {
                    clusters.Add(cluster);
                }
            }

            int conflictCount = clusters.Sum(c => c.TypeMappings.Sum(m => m.ParameterResolutions.Count));
            // [AG2_TEST_START: StandardsDiffEngineTotalConflictsQA]
            // REVERT_METHOD: To remove, safely delete this entire block.
            Console.WriteLine($"Jrn.Directive \"SyntheticQA\", \"StandardsDiffEngine_TotalConflictsDetected: [{conflictCount}]\"");
            // [AG2_TEST_END: StandardsDiffEngineTotalConflictsQA]

            return clusters;
        }

        internal static Parameter? GetLiveParameter(Element elem, ParameterModel paramModel)
        {
            if (elem == null || paramModel == null) return null;
            return ParameterEngine.FindParameter(elem, paramModel.ParameterId, elem.Document, IdentityMatchMode.CrossDocument, logWarnings: false);
        }

        private void CompareCategory(
            CategoryModel incomingCategory,
            Category liveCategory,
            Document target,
            string categoryName,
            ref long fakeIdCounter,
            DuplicateClusterModel cluster)
        {
            ElementId fakeTargetId = BuiltInIdHelper.CreateElementId(fakeIdCounter--);
            long liveIdVal = BuiltInIdHelper.GetIdValue(liveCategory.Id);
            string canonicalKey = StandardTypeMetadataRegistry.GetCanonicalKey(incomingCategory);

            var liveModel = new CategoryModel { IsTemplate = incomingCategory.IsTemplate };
            var savedWarnings = new List<string>(SerializationResultModel.CurrentThreadWarnings);
            try
            {
                SerializationResultModel.ClearWarnings();
                new CategoryTranslator(_identityService).ExtractSpecifics(liveCategory, liveModel, target);
            }
            finally
            {
                SerializationResultModel.ClearWarnings();
                if (savedWarnings.Count > 0)
                {
                    SerializationResultModel.CurrentThreadWarnings.AddRange(savedWarnings);
                }
            }

            ElementIdModel targetElemId = _identityService.ToModel(fakeTargetId, target, false);
            var sourceElemId = new ElementIdModel
            {
                Name = liveCategory.Name,
                Class = "Autodesk.Revit.DB.Category",
                Category = liveCategory.Name,
                Id = liveIdVal,
                IsTemplate = false
            };

            var targetType = new DuplicateTypeModel
            {
                RevitTypeId = targetElemId,
                Name = incomingCategory.Name,
                CanonicalKey = canonicalKey,
                Parameters = new Dictionary<string, string>()
            };

            var sourceType = new DuplicateTypeModel
            {
                RevitTypeId = sourceElemId,
                Name = liveCategory.Name,
                CanonicalKey = canonicalKey,
                Parameters = new Dictionary<string, string>()
            };

            var mapping = new TypeMappingModel
            {
                SourceType = sourceType,
                TargetType = targetType,
                RecommendedAction = RecommendedAction.Merge
            };

            void AddDiff(string propName, string storageType, string liveVal, string incomingVal)
            {
                sourceType.Parameters[propName] = $"{storageType}:{liveVal}";
                targetType.Parameters[propName] = $"{storageType}:{incomingVal}";
                if (string.Equals(liveVal, incomingVal, StringComparison.Ordinal)) return;

                var row = new ParameterDiffRowModel
                {
                    ParameterName = propName,
                    HasConflict = true,
                    WinningValueElementId = targetElemId,
                    IsInjectEnabled = true
                };
                row.Values[sourceElemId] = liveVal;
                row.Values[targetElemId] = incomingVal;
                row.ValueList = new List<string> { liveVal, incomingVal };
                row.Options = new List<ParameterValueOption>
                {
                    new ParameterValueOption { ElementId = sourceElemId, DisplayText = liveVal },
                    new ParameterValueOption { ElementId = targetElemId, DisplayText = incomingVal }
                };
                mapping.ParameterResolutions.Add(row);
            }

            static string FormatColor(ColorModel? c) => c == null ? string.Empty : $"{c.Red}, {c.Green}, {c.Blue}";

            AddDiff("LineWeightProjection", "Integer",
                liveModel.LineWeightProjection?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                incomingCategory.LineWeightProjection?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);

            if (liveCategory.IsCuttable || incomingCategory.LineWeightCut.HasValue || incomingCategory.LinePatternCut != null)
            {
                AddDiff("LineWeightCut", "Integer",
                    liveModel.LineWeightCut?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                    incomingCategory.LineWeightCut?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
                AddDiff("LinePatternCut", "ElementId",
                    liveModel.LinePatternCut?.Name ?? string.Empty,
                    incomingCategory.LinePatternCut?.Name ?? string.Empty);
            }

            AddDiff("LineColor", "String", FormatColor(liveModel.LineColor), FormatColor(incomingCategory.LineColor));
            AddDiff("Material", "ElementId", liveModel.Material?.Name ?? string.Empty, incomingCategory.Material?.Name ?? string.Empty);
            AddDiff("LinePatternProjection", "ElementId",
                liveModel.LinePatternProjection?.Name ?? string.Empty,
                incomingCategory.LinePatternProjection?.Name ?? string.Empty);

            if (mapping.ParameterResolutions.Count == 0) return;

            var targetItem = cluster.Items.FirstOrDefault(item => item.IsPrimary);
            if (targetItem == null)
            {
                targetItem = new DuplicateItemModel
                {
                    RevitElementId = _identityService.ToModel(ElementId.InvalidElementId, target, false),
                    ItemName = $"{incomingCategory.Name} (Standard)",
                    CategoryName = categoryName,
                    IsPrimary = true,
                    IsIncludedForMerge = true,
                    IsLoadableFamily = false
                };
                cluster.Items.Add(targetItem);
            }
            targetItem.Types.Add(targetType);

            var sourceItem = new DuplicateItemModel
            {
                RevitElementId = sourceElemId,
                ItemName = liveCategory.Name,
                CategoryName = categoryName,
                IsPrimary = false,
                IsIncludedForMerge = true,
                IsLoadableFamily = false
            };
            sourceItem.Types.Add(sourceType);
            cluster.Items.Add(sourceItem);

            mapping.SourceFamily = sourceItem;
            mapping.TargetFamily = targetItem;
            cluster.TypeMappings.Add(mapping);
        }

        internal static string GetParameterValueWithoutPrefix(Parameter p)
        {
            if (p == null) return string.Empty;
            switch (p.StorageType)
            {
                case StorageType.Double:
                    return p.AsDouble().ToString(CultureInfo.InvariantCulture);
                case StorageType.Integer:
                    return p.AsInteger().ToString();
                case StorageType.String:
                    return p.AsString() ?? string.Empty;
                case StorageType.ElementId:
                    ElementId id = p.AsElementId();
                    if (id != null)
                    {
#if REVIT2023
                        return id.IntegerValue.ToString();
#else
                        return id.Value.ToString();
#endif
                    }
                    break;
            }
            return string.Empty;
        }

        internal static string GetJsonParameterValue(Document doc, ParameterModel paramModel, IIdentityService identityService)
        {
            if (paramModel.ParameterId?.StorageType == "ElementId")
            {
                ElementId targetId = paramModel.ValueElemId != null
                    ? identityService.ResolveElementId(paramModel.ValueElemId, doc)
                    : ElementId.InvalidElementId;
                if (targetId != ElementId.InvalidElementId)
                {
#if REVIT2023
                    return targetId.IntegerValue.ToString();
#else
                    return targetId.Value.ToString();
#endif
                }
                return string.Empty;
            }
            return paramModel.Value ?? string.Empty;
        }

        private static readonly JsonSerializerSettings CanonicalJsonSettings = new JsonSerializerSettings
        {
            ContractResolver = new StandardSerializationEngine.IgnoreIdContractResolver(),
            Formatting = Formatting.None,
            NullValueHandling = NullValueHandling.Ignore,
            Culture = CultureInfo.InvariantCulture
        };

        private static bool IsViewOwnedParameter(ParameterModel paramModel)
        {
            ParameterIdModel? pid = paramModel.ParameterId;
            if (pid == null) return false;
            if (pid.Id < -1 && ViewTranslator.IsViewOwnedBuiltInParameter(pid.Id))
            {
                return true;
            }
            if (BuiltInIdHelper.TryParseBuiltInParameter(pid.BuiltInParameterName, out BuiltInParameter bip) &&
                ViewTranslator.IsViewOwnedBuiltInParameter((long)bip))
            {
                return true;
            }
            return pid.Id == 0 && ViewTranslator.IsViewOwnedParameterName(pid.Name);
        }

        private void CompareViewSpecificProperties(
            ViewModel incomingView,
            RevitView liveView,
            Document doc,
            ElementIdModel liveIdModel,
            ElementIdModel fakeTargetIdModel,
            DuplicateTypeModel sourceType,
            DuplicateTypeModel targetType,
            TypeMappingModel mapping)
        {
            var savedWarnings = new List<string>(SerializationResultModel.CurrentThreadWarnings);
            try
            {
                SerializationResultModel.ClearWarnings();
                ViewModel liveViewModel = ViewTranslator.ExtractLiveViewModel(liveView, doc, _identityService, incomingView.IsTemplate);

                void AddViewDiff(
                    DiffPropertyKind kind,
                    string label,
                    string liveText,
                    string incomingText,
                    object? liveTyped,
                    object? incomingTyped)
                {
                    sourceType.Parameters[label] = liveText;
                    targetType.Parameters[label] = incomingText;

                    var row = new ParameterDiffRowModel
                    {
                        ParameterName = label,
                        PropertyKind = kind,
                        HasConflict = true,
                        IsSchemaMismatch = false,
                        WinningValueElementId = fakeTargetIdModel,
                        IsInjectEnabled = false
                    };

                    row.Values[liveIdModel] = liveText;
                    row.Values[fakeTargetIdModel] = incomingText;
                    row.ValueList = new List<string> { liveText, incomingText };
                    row.Options = new List<ParameterValueOption>
                    {
                        new ParameterValueOption { ElementId = liveIdModel, DisplayText = liveText, TypedValue = liveTyped },
                        new ParameterValueOption { ElementId = fakeTargetIdModel, DisplayText = incomingText, TypedValue = incomingTyped }
                    };

                    mapping.ParameterResolutions.Add(row);
                }

                void CompareInt(DiffPropertyKind kind, string label, int? liveVal, int? incomingVal)
                {
                    if (liveVal == incomingVal) return;
                    AddViewDiff(
                        kind,
                        label,
                        liveVal?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        incomingVal?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        liveVal,
                        incomingVal);
                }

                void CompareDouble(DiffPropertyKind kind, string label, double? liveVal, double? incomingVal)
                {
                    bool equal = (!liveVal.HasValue && !incomingVal.HasValue) ||
                                 (liveVal.HasValue && incomingVal.HasValue && Math.Abs(liveVal.Value - incomingVal.Value) <= 1e-9);
                    if (equal) return;
                    AddViewDiff(
                        kind,
                        label,
                        liveVal?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty,
                        incomingVal?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty,
                        liveVal,
                        incomingVal);
                }

                void CompareBool(DiffPropertyKind kind, string label, bool? liveVal, bool? incomingVal)
                {
                    if (liveVal == incomingVal) return;
                    AddViewDiff(
                        kind,
                        label,
                        liveVal?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        incomingVal?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                        liveVal,
                        incomingVal);
                }

                void CompareEnum(DiffPropertyKind kind, string label, EnumModel? liveEnum, EnumModel? incomingEnum)
                {
                    string liveStr = liveEnum?.Value ?? string.Empty;
                    string incomingStr = incomingEnum?.Value ?? string.Empty;
                    if (string.Equals(liveStr, incomingStr, StringComparison.Ordinal)) return;
                    AddViewDiff(kind, label, liveStr, incomingStr, liveEnum, incomingEnum);
                }

                void CompareIdRef(DiffPropertyKind kind, string label, ElementIdModel? liveRef, ElementIdModel? incomingRef, bool isViewTemplateRef)
                {
                    ElementId liveResolved = liveRef != null
                        ? (isViewTemplateRef ? _identityService.ResolveViewTemplate(liveRef, doc, liveView.ViewType) : _identityService.ResolveElementId(liveRef, doc))
                        : ElementId.InvalidElementId;
                    ElementId incomingResolved = incomingRef != null
                        ? (isViewTemplateRef ? _identityService.ResolveViewTemplate(incomingRef, doc, liveView.ViewType) : _identityService.ResolveElementId(incomingRef, doc))
                        : ElementId.InvalidElementId;

                    bool bothNull = liveRef == null && incomingRef == null;
                    bool bothResolvedSame = liveResolved != ElementId.InvalidElementId && liveResolved == incomingResolved;
                    if (bothNull || bothResolvedSame) return;

                    string liveStr = liveRef?.Name ?? string.Empty;
                    string incomingStr = incomingRef?.Name ?? string.Empty;
                    if (liveResolved == ElementId.InvalidElementId && incomingResolved == ElementId.InvalidElementId &&
                        string.Equals(liveStr, incomingStr, StringComparison.Ordinal))
                    {
                        return;
                    }

                    AddViewDiff(kind, label, liveStr, incomingStr, liveRef, incomingRef);
                }

                void CompareCanonicalJson<T>(DiffPropertyKind kind, string label, T? liveVal, T? incomingVal, string liveDisplay, string incomingDisplay) where T : class
                {
                    string liveJson = liveVal != null ? JsonConvert.SerializeObject(liveVal, CanonicalJsonSettings) : string.Empty;
                    string incomingJson = incomingVal != null ? JsonConvert.SerializeObject(incomingVal, CanonicalJsonSettings) : string.Empty;
                    if (string.Equals(liveJson, incomingJson, StringComparison.Ordinal)) return;
                    AddViewDiff(kind, label, liveDisplay, incomingDisplay, liveVal, incomingVal);
                }

                CompareInt(DiffPropertyKind.ViewScale, "View Scale", liveViewModel.Scale, incomingView.Scale);
                CompareEnum(DiffPropertyKind.ViewDetailLevel, "Detail Level", liveViewModel.DetailLevel, incomingView.DetailLevel);
                CompareEnum(DiffPropertyKind.ViewDisplayStyle, "Display Style", liveViewModel.DisplayStyle, incomingView.DisplayStyle);
                CompareEnum(DiffPropertyKind.ViewDiscipline, "Discipline", liveViewModel.Discipline, incomingView.Discipline);
                CompareEnum(DiffPropertyKind.ViewPartsVisibility, "Parts Visibility", liveViewModel.PartsVisibility, incomingView.PartsVisibility);
                CompareIdRef(DiffPropertyKind.ViewTemplateId, "View Template", liveViewModel.ViewTemplateId, incomingView.ViewTemplateId, isViewTemplateRef: true);
                CompareIdRef(DiffPropertyKind.ViewPhase, "Phase", liveViewModel.Phase, incomingView.Phase, isViewTemplateRef: false);
                CompareIdRef(DiffPropertyKind.ViewPhaseFilter, "Phase Filter", liveViewModel.PhaseFilter, incomingView.PhaseFilter, isViewTemplateRef: false);
                CompareInt(DiffPropertyKind.ViewFarClipSettings, "Far Clipping", liveViewModel.FarClipSettings, incomingView.FarClipSettings);
                CompareDouble(DiffPropertyKind.ViewFarClipOffset, "Far Clip Offset", liveViewModel.FarClipOffset, incomingView.FarClipOffset);
                CompareInt(DiffPropertyKind.ViewShadowIntensity, "Shadow Intensity", liveViewModel.ShadowIntensity, incomingView.ShadowIntensity);
                CompareInt(DiffPropertyKind.ViewSunlightIntensity, "Sunlight Intensity", liveViewModel.SunlightIntensity, incomingView.SunlightIntensity);
                CompareBool(DiffPropertyKind.ViewCropBoxActive, "Crop View", liveViewModel.CropBoxActive, incomingView.CropBoxActive);
                CompareBool(DiffPropertyKind.ViewCropBoxVisible, "Crop Region Visible", liveViewModel.CropBoxVisible, incomingView.CropBoxVisible);
                CompareBool(DiffPropertyKind.ViewAnnotationCropActive, "Annotation Crop", liveViewModel.AnnotationCropActive, incomingView.AnnotationCropActive);

                var liveCatOverrides = (liveViewModel.CategoryGraphicOverrides ?? new List<CategoryGraphicOverridesModel>())
                    .OrderBy(o => o.Category?.ParentCategory?.Name ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(o => o.Category?.Name ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(o => o.Category?.Id ?? 0)
                    .ToList();
                var incomingCatOverrides = (incomingView.CategoryGraphicOverrides ?? new List<CategoryGraphicOverridesModel>())
                    .OrderBy(o => o.Category?.ParentCategory?.Name ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(o => o.Category?.Name ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(o => o.Category?.Id ?? 0)
                    .ToList();
                CompareCanonicalJson(
                    DiffPropertyKind.ViewCategoryGraphicOverrides,
                    "Category Graphic Overrides",
                    liveCatOverrides.Count > 0 ? liveCatOverrides : null,
                    incomingCatOverrides.Count > 0 ? incomingCatOverrides : null,
                    string.Format(CultureInfo.InvariantCulture, "{0} override(s)", liveCatOverrides.Count),
                    string.Format(CultureInfo.InvariantCulture, "{0} override(s)", incomingCatOverrides.Count));

                var liveFilterOverrides = (liveViewModel.ViewFilterOverrides ?? new List<ViewFilterOverrideModel>())
                    .OrderBy(o => o.FilterId?.Name ?? string.Empty, StringComparer.Ordinal)
                    .ToList();
                var incomingFilterOverrides = (incomingView.ViewFilterOverrides ?? new List<ViewFilterOverrideModel>())
                    .OrderBy(o => o.FilterId?.Name ?? string.Empty, StringComparer.Ordinal)
                    .ToList();
                CompareCanonicalJson(
                    DiffPropertyKind.ViewFilterOverrides,
                    "View Filter Overrides",
                    liveFilterOverrides.Count > 0 ? liveFilterOverrides : null,
                    incomingFilterOverrides.Count > 0 ? incomingFilterOverrides : null,
                    string.Format(CultureInfo.InvariantCulture, "{0} filter(s)", liveFilterOverrides.Count),
                    string.Format(CultureInfo.InvariantCulture, "{0} filter(s)", incomingFilterOverrides.Count));

                if (incomingView.IsViewTemplate || liveViewModel.IsViewTemplate)
                {
                    var liveNonControlled = (liveViewModel.NonControlledParameterIds ?? new List<ParameterIdModel>())
                        .OrderBy(id => id.BuiltInParameterName ?? string.Empty, StringComparer.Ordinal)
                        .ThenBy(id => id.SharedGuid ?? string.Empty, StringComparer.Ordinal)
                        .ThenBy(id => id.Name ?? string.Empty, StringComparer.Ordinal)
                        .ThenBy(id => id.Id < -1 ? id.Id : 0)
                        .ToList();
                    var incomingNonControlled = (incomingView.NonControlledParameterIds ?? new List<ParameterIdModel>())
                        .OrderBy(id => id.BuiltInParameterName ?? string.Empty, StringComparer.Ordinal)
                        .ThenBy(id => id.SharedGuid ?? string.Empty, StringComparer.Ordinal)
                        .ThenBy(id => id.Name ?? string.Empty, StringComparer.Ordinal)
                        .ThenBy(id => id.Id < -1 ? id.Id : 0)
                        .ToList();
                    CompareCanonicalJson(
                        DiffPropertyKind.ViewNonControlledParameterIds,
                        "Non-Controlled Template Parameters",
                        liveNonControlled.Count > 0 ? liveNonControlled : null,
                        incomingNonControlled.Count > 0 ? incomingNonControlled : null,
                        string.Format(CultureInfo.InvariantCulture, "{0} parameter(s)", liveNonControlled.Count),
                        string.Format(CultureInfo.InvariantCulture, "{0} parameter(s)", incomingNonControlled.Count));
                }

                CompareCanonicalJson(
                    DiffPropertyKind.ViewPlanSettings,
                    "Plan Settings",
                    liveViewModel.PlanSettings,
                    incomingView.PlanSettings,
                    liveViewModel.PlanSettings != null ? "Configured" : "(None)",
                    incomingView.PlanSettings != null ? "Configured" : "(None)");

                CompareCanonicalJson(
                    DiffPropertyKind.ViewThreeDSettings,
                    "3D Settings",
                    liveViewModel.ThreeDSettings,
                    incomingView.ThreeDSettings,
                    liveViewModel.ThreeDSettings != null ? "Configured" : "(None)",
                    incomingView.ThreeDSettings != null ? "Configured" : "(None)");

                CompareCanonicalJson(
                    DiffPropertyKind.ViewScheduleSettings,
                    "Schedule Settings",
                    liveViewModel.ScheduleSettings,
                    incomingView.ScheduleSettings,
                    liveViewModel.ScheduleSettings != null ? "Configured" : "(None)",
                    incomingView.ScheduleSettings != null ? "Configured" : "(None)");

                CompareCanonicalJson(
                    DiffPropertyKind.ViewSheetSettings,
                    "Sheet Settings",
                    liveViewModel.SheetSettings,
                    incomingView.SheetSettings,
                    liveViewModel.SheetSettings != null ? (liveViewModel.SheetSettings.SheetNumber ?? "Configured") : "(None)",
                    incomingView.SheetSettings != null ? (incomingView.SheetSettings.SheetNumber ?? "Configured") : "(None)");
            }
            finally
            {
                SerializationResultModel.ClearWarnings();
                if (savedWarnings.Count > 0)
                {
                    SerializationResultModel.CurrentThreadWarnings.AddRange(savedWarnings);
                }
            }
        }
    }
}

