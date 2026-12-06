using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Synthetic.RevitDOM.Models;

namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Internal helper encapsulating extraction, creation, template-seed matching,
    /// and injection for Revit <see cref="ViewSchedule"/> elements and templates.
    /// </summary>
    internal static class ScheduleTranslationHelper
    {
        internal static long GetIdValue(ElementId id)
        {
#if REVIT2023
            return id.IntegerValue;
#else
            return id.Value;
#endif
        }

        internal static ElementId CreateElementId(long value)
        {
#if REVIT2023
            return new ElementId((int)value);
#else
            return new ElementId(value);
#endif
        }

        internal static ScheduleSettingsModel ExtractScheduleSettings(
            ViewSchedule viewSchedule,
            Document doc,
            IIdentityService identityService,
            bool isStandardsTemplate)
        {
            ScheduleDefinition def = viewSchedule.Definition;
            ElementId catId = def.CategoryId;
            long catIdVal = GetIdValue(catId);
            bool isMaterialTakeoff = def.IsMaterialTakeoff;
            bool isKeySchedule = def.IsKeySchedule;

            ScheduleKind kind = ClassifyScheduleKind(catId, catIdVal, isMaterialTakeoff, isKeySchedule);

            var settings = new ScheduleSettingsModel
            {
                Kind = kind,
                IsMaterialTakeoff = isMaterialTakeoff,
                IsKeySchedule = isKeySchedule,
                KeyScheduleParameterName = isKeySchedule ? TryGet(() => viewSchedule.KeyScheduleParameterName) : null,
                IsItemized = TryGet(() => def.IsItemized),
                IncludeLinkedFiles = TryGet(() => def.IncludeLinkedFiles)
            };

            if (catId != ElementId.InvalidElementId)
            {
                settings.CategoryId = CreateCategoryIdModel(catId, catIdVal, doc, isStandardsTemplate);
            }

            IList<ScheduleFieldId> fieldOrder = def.GetFieldOrder();
            var fieldIdToIndex = new Dictionary<ScheduleFieldId, int>();

            for (int i = 0; i < fieldOrder.Count; i++)
            {
                ScheduleFieldId fieldId = fieldOrder[i];
                ScheduleField field = def.GetField(fieldId);
                fieldIdToIndex[fieldId] = i;

                var fieldModel = new ScheduleFieldModel
                {
                    FieldType = new EnumModel(typeof(ScheduleFieldType), field.FieldType),
                    FieldName = field.GetName(),
                    ColumnHeading = TryGet(() => field.ColumnHeading),
                    IsHidden = TryGet(() => field.IsHidden),
                    HorizontalAlignment = TryGet(() => new EnumModel(typeof(ScheduleHorizontalAlignment), field.HorizontalAlignment)),
                    DisplayType = TryGet(() => new EnumModel(typeof(ScheduleFieldDisplayType), field.DisplayType)),
                    SheetColumnWidth = TryGetNullable(() => field.SheetColumnWidth),
                    GridColumnWidth = TryGetNullable(() => field.GridColumnWidth),
                    IsCalculatedField = TryGet(() => field.IsCalculatedField)
                };

                if (field.ParameterId != ElementId.InvalidElementId)
                {
                    ElementIdModel? paramModel = identityService.ToModel(field.ParameterId, doc, isStandardsTemplate);
                    if (paramModel != null && paramModel.Id < 0 && string.IsNullOrEmpty(paramModel.Name))
                    {
#if REVIT2023
                        int bipVal = (int)paramModel.Id;
#else
                        long bipVal = paramModel.Id;
#endif
                        if (Enum.IsDefined(typeof(BuiltInParameter), bipVal))
                        {
                            paramModel.Name = ((BuiltInParameter)bipVal).ToString();
                        }
                    }
                    fieldModel.ParameterId = paramModel;
                }

                settings.Fields.Add(fieldModel);
            }

            foreach (ScheduleSortGroupField sg in def.GetSortGroupFields())
            {
                if (!fieldIdToIndex.TryGetValue(sg.FieldId, out int idx)) continue;

                settings.SortGroupFields.Add(new ScheduleSortGroupFieldModel
                {
                    FieldIndex = idx,
                    FieldName = settings.Fields[idx].FieldName,
                    SortOrder = new EnumModel(typeof(ScheduleSortOrder), sg.SortOrder),
                    ShowHeader = sg.ShowHeader,
                    ShowFooter = sg.ShowFooter,
                    ShowBlankLine = sg.ShowBlankLine,
                    ShowFooterTitle = sg.ShowFooterTitle,
                    ShowFooterCount = sg.ShowFooterCount
                });
            }

            foreach (ScheduleFilter filter in def.GetFilters())
            {
                if (!fieldIdToIndex.TryGetValue(filter.FieldId, out int idx)) continue;

                var filterModel = new ScheduleFilterModel
                {
                    FieldIndex = idx,
                    FieldName = settings.Fields[idx].FieldName,
                    FilterType = new EnumModel(typeof(ScheduleFilterType), filter.FilterType)
                };

                if (filter.IsNullValue ||
                    filter.FilterType == ScheduleFilterType.HasValue ||
                    filter.FilterType == ScheduleFilterType.HasNoValue)
                {
                    filterModel.ValueType = "None";
                }
                else if (filter.IsStringValue)
                {
                    filterModel.ValueType = "String";
                    filterModel.StringValue = filter.GetStringValue();
                }
                else if (filter.IsDoubleValue)
                {
                    filterModel.ValueType = "Double";
                    filterModel.DoubleValue = filter.GetDoubleValue();
                }
                else if (filter.IsIntegerValue)
                {
                    filterModel.ValueType = "Integer";
                    filterModel.IntegerValue = filter.GetIntegerValue();
                }
                else if (filter.IsElementIdValue)
                {
                    filterModel.ValueType = "ElementId";
                    filterModel.ElementIdValue = identityService.ToModel(filter.GetElementIdValue(), doc, isStandardsTemplate);
                }

                settings.Filters.Add(filterModel);
            }

            settings.Appearance = new ScheduleAppearanceModel
            {
                ShowTitle = TryGet(() => def.ShowTitle),
                ShowHeaders = TryGet(() => def.ShowHeaders),
                ShowGridLines = TryGetNullable(() => def.ShowGridLines),
                ShowGrandTotal = TryGet(() => def.ShowGrandTotal),
                ShowGrandTotalTitle = TryGet(() => def.ShowGrandTotalTitle),
                ShowGrandTotalCount = TryGet(() => def.ShowGrandTotalCount),
                GrandTotalTitle = TryGet(() => def.GrandTotalTitle),
                TitleTextTypeId = TryGetTextTypeModel(viewSchedule, () => viewSchedule.TitleTextTypeId, doc, identityService, isStandardsTemplate),
                HeaderTextTypeId = TryGetTextTypeModel(viewSchedule, () => viewSchedule.HeaderTextTypeId, doc, identityService, isStandardsTemplate),
                BodyTextTypeId = TryGetTextTypeModel(viewSchedule, () => viewSchedule.BodyTextTypeId, doc, identityService, isStandardsTemplate)
            };

            return settings;
        }

        private static T? TryGet<T>(Func<T> getter)
        {
            try
            {
                return getter();
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract schedule property ({typeof(T).Name}): {ex.Message}");
                return default;
            }
        }

        private static T? TryGetNullable<T>(Func<T> getter) where T : struct
        {
            try
            {
                return getter();
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract nullable schedule property ({typeof(T).Name}): {ex.Message}");
                return null;
            }
        }

        private static ElementIdModel? TryGetTextTypeModel(
            ViewSchedule viewSchedule,
            Func<ElementId> idGetter,
            Document doc,
            IIdentityService identityService,
            bool isStandardsTemplate)
        {
            try
            {
                ElementId id = idGetter();
                return id != ElementId.InvalidElementId
                    ? identityService.ToModel(id, doc, isStandardsTemplate)
                    : null;
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to extract text type for schedule '{viewSchedule.Name}': {ex.Message}");
                return null;
            }
        }

        internal static bool MatchesScheduleSeed(
            ViewSchedule candidate,
            ScheduleSettingsModel? settings,
            Document doc,
            IIdentityService identityService)
        {
            if (settings == null) return true;

            ScheduleDefinition def = candidate.Definition;
            if (def.IsMaterialTakeoff != settings.IsMaterialTakeoff) return false;
            if (def.IsKeySchedule != settings.IsKeySchedule) return false;

            ElementId expectedCatId = ResolveScheduleCategoryId(settings, doc, identityService);
            return def.CategoryId == expectedCatId;
        }

        internal static ViewSchedule CreateScheduleByKind(
            Document doc,
            ScheduleSettingsModel? settings,
            IIdentityService identityService)
        {
            if (settings == null)
            {
                return ViewSchedule.CreateSchedule(doc, CreateElementId((long)BuiltInCategory.OST_Rooms));
            }

            ElementId catId = ResolveScheduleCategoryId(settings, doc, identityService);

            switch (settings.Kind)
            {
                case ScheduleKind.MultiCategory:
                    return ViewSchedule.CreateSchedule(doc, ElementId.InvalidElementId);

                case ScheduleKind.SheetList:
                    return ViewSchedule.CreateSheetList(doc);

                case ScheduleKind.ViewList:
                    return ViewSchedule.CreateViewList(doc);

                case ScheduleKind.MaterialTakeoff:
                    return ViewSchedule.CreateMaterialTakeoff(doc, catId);

                case ScheduleKind.KeySchedule:
                {
                    if (catId == ElementId.InvalidElementId)
                    {
                        throw new InvalidOperationException("Cannot create KeySchedule without a valid CategoryId.");
                    }

                    ViewSchedule keySchedule = ViewSchedule.CreateKeySchedule(doc, catId);
                    if (!string.IsNullOrWhiteSpace(settings.KeyScheduleParameterName))
                    {
                        try
                        {
                            keySchedule.KeyScheduleParameterName = settings.KeyScheduleParameterName;
                        }
                        catch (Exception ex)
                        {
                            SerializationResultModel.LogWarning($"Failed to set KeyScheduleParameterName '{settings.KeyScheduleParameterName}': {ex.Message}");
                        }
                    }
                    return keySchedule;
                }

                case ScheduleKind.SingleCategory:
                default:
                    if (catId == ElementId.InvalidElementId)
                    {
                        throw new InvalidOperationException("Cannot create single-category ViewSchedule without a valid CategoryId.");
                    }
                    return ViewSchedule.CreateSchedule(doc, catId);
            }
        }

        internal static void InjectScheduleSettings(
            ViewSchedule targetSchedule,
            ScheduleSettingsModel settings,
            Document doc,
            IIdentityService identityService,
            string viewName)
        {
            if (!MatchesScheduleSeed(targetSchedule, settings, doc, identityService))
            {
                ScheduleDefinition targetDef = targetSchedule.Definition;
                SerializationResultModel.LogWarning(
                    $"Schedule '{viewName}' has immutable kind/category mismatch " +
                    $"(target CategoryId={GetIdValue(targetDef.CategoryId)}, IsMaterialTakeoff={targetDef.IsMaterialTakeoff}, IsKeySchedule={targetDef.IsKeySchedule}; " +
                    $"incoming Kind={settings.Kind}, CategoryId={settings.CategoryId?.Name ?? settings.CategoryId?.Id.ToString() ?? "None"}). " +
                    "Skipping ScheduleSettings update.");
                return;
            }

            ScheduleDefinition def = targetSchedule.Definition;

            // Enforce update ordering: ClearFilters -> ClearSortGroupFields -> reconcile fields -> re-add sorts -> re-add filters
            if (!def.IsKeySchedule)
            {
                def.ClearFilters();
            }
            def.ClearSortGroupFields();

            var indexToFieldId = new Dictionary<int, ScheduleFieldId>();
            var skippedFieldIndices = new HashSet<int>();
            var claimedExistingIds = new HashSet<ScheduleFieldId>();

            IList<ScheduleFieldId> existingFieldIds = def.GetFieldOrder();
            IList<SchedulableField> schedulableFields = def.GetSchedulableFields();

            for (int i = 0; i < settings.Fields.Count; i++)
            {
                ScheduleFieldModel fieldModel = settings.Fields[i];
                if (IsUnsupportedCalculatedOrCombined(fieldModel))
                {
                    skippedFieldIndices.Add(i);
                    SerializationResultModel.LogWarning($"Skipped calculated/combined schedule field '{fieldModel.FieldName}' on schedule '{viewName}'.");
                    continue;
                }

                ElementId resolvedParamId = fieldModel.ParameterId != null
                    ? identityService.ResolveElementId(fieldModel.ParameterId, doc)
                    : ElementId.InvalidElementId;

                ScheduleField? targetField = FindMatchingExistingField(def, existingFieldIds, claimedExistingIds, fieldModel, resolvedParamId);
                if (targetField == null)
                {
                    SchedulableField? schedField = FindMatchingSchedulableField(schedulableFields, doc, fieldModel, resolvedParamId);
                    if (schedField != null)
                    {
                        try
                        {
                            targetField = def.AddField(schedField);
                        }
                        catch (Exception ex)
                        {
                            skippedFieldIndices.Add(i);
                            SerializationResultModel.LogWarning($"Failed to add schedule field '{fieldModel.FieldName}' on schedule '{viewName}': {ex.Message}");
                            continue;
                        }
                    }
                }

                if (targetField == null)
                {
                    skippedFieldIndices.Add(i);
                    SerializationResultModel.LogWarning($"Skipped unresolvable schedule field '{fieldModel.FieldName}' on schedule '{viewName}'.");
                    continue;
                }

                claimedExistingIds.Add(targetField.FieldId);
                indexToFieldId[i] = targetField.FieldId;
                ApplyFieldProperties(targetField, fieldModel, viewName);
            }

            // Remove obsolete existing fields not in incoming list
            foreach (ScheduleFieldId existingId in existingFieldIds)
            {
                if (claimedExistingIds.Contains(existingId)) continue;
                try
                {
                    def.RemoveField(existingId);
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Could not remove existing field from schedule '{viewName}': {ex.Message}");
                }
            }

            // Reorder fields to match incoming order
            if (indexToFieldId.Count > 0)
            {
                var orderedIds = new List<ScheduleFieldId>();
                for (int i = 0; i < settings.Fields.Count; i++)
                {
                    if (indexToFieldId.TryGetValue(i, out ScheduleFieldId? fid))
                    {
                        orderedIds.Add(fid);
                    }
                }

                foreach (ScheduleFieldId remainingId in def.GetFieldOrder())
                {
                    if (!orderedIds.Contains(remainingId))
                    {
                        orderedIds.Add(remainingId);
                    }
                }

                try
                {
                    def.SetFieldOrder(orderedIds);
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to set field order on schedule '{viewName}': {ex.Message}");
                }
            }

            // Re-add sorting/grouping
            foreach (ScheduleSortGroupFieldModel sgModel in settings.SortGroupFields)
            {
                if (skippedFieldIndices.Contains(sgModel.FieldIndex) ||
                    !indexToFieldId.TryGetValue(sgModel.FieldIndex, out ScheduleFieldId? sortFieldId))
                {
                    SerializationResultModel.LogWarning($"Skipped schedule sort/group on '{sgModel.FieldName}' in schedule '{viewName}' because its field was skipped or unresolved.");
                    continue;
                }

                ScheduleSortOrder sortOrder = ScheduleSortOrder.Ascending;
                if (sgModel.SortOrder != null && Enum.TryParse(sgModel.SortOrder.Value, out ScheduleSortOrder parsedOrder))
                {
                    sortOrder = parsedOrder;
                }

                try
                {
                    var sg = new ScheduleSortGroupField(sortFieldId, sortOrder)
                    {
                        ShowHeader = sgModel.ShowHeader,
                        ShowFooter = sgModel.ShowFooter,
                        ShowBlankLine = sgModel.ShowBlankLine
                    };
                    if (sgModel.ShowFooter)
                    {
                        sg.ShowFooterTitle = sgModel.ShowFooterTitle;
                        sg.ShowFooterCount = sgModel.ShowFooterCount;
                    }
                    def.AddSortGroupField(sg);
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning($"Failed to add sort/group on '{sgModel.FieldName}' in schedule '{viewName}': {ex.Message}");
                }
            }

            // Re-add filters
            if (def.IsKeySchedule)
            {
                if (settings.Filters.Count > 0)
                {
                    SerializationResultModel.LogWarning($"Skipped {settings.Filters.Count} schedule filter(s) on KeySchedule '{viewName}' because Key Schedules do not support filters.");
                }
            }
            else
            {
                foreach (ScheduleFilterModel fModel in settings.Filters)
                {
                    if (skippedFieldIndices.Contains(fModel.FieldIndex) ||
                        !indexToFieldId.TryGetValue(fModel.FieldIndex, out ScheduleFieldId? filterFieldId))
                    {
                        SerializationResultModel.LogWarning($"Skipped schedule filter on '{fModel.FieldName}' in schedule '{viewName}' because its field was skipped or unresolved.");
                        continue;
                    }

                    if (fModel.FilterType == null || !Enum.TryParse(fModel.FilterType.Value, out ScheduleFilterType filterType))
                    {
                        SerializationResultModel.LogWarning($"Skipped schedule filter on '{fModel.FieldName}' in schedule '{viewName}' due to invalid FilterType.");
                        continue;
                    }

                    try
                    {
                        ScheduleFilter? filter = BuildScheduleFilter(filterFieldId, filterType, fModel, doc, identityService, viewName);
                        if (filter != null)
                        {
                            def.AddFilter(filter);
                        }
                    }
                    catch (Exception ex)
                    {
                        SerializationResultModel.LogWarning($"Failed to add schedule filter on '{fModel.FieldName}' in schedule '{viewName}': {ex.Message}");
                    }
                }
            }

            // Apply definition display and appearance
            ApplyScheduleAppearance(targetSchedule, def, settings, doc, identityService, viewName);
        }

        private static ScheduleKind ClassifyScheduleKind(
            ElementId catId,
            long catIdVal,
            bool isMaterialTakeoff,
            bool isKeySchedule)
        {
            if (isMaterialTakeoff) return ScheduleKind.MaterialTakeoff;
            if (isKeySchedule) return ScheduleKind.KeySchedule;
            if (catId == ElementId.InvalidElementId) return ScheduleKind.MultiCategory;
            if (catIdVal == (long)BuiltInCategory.OST_Sheets) return ScheduleKind.SheetList;
            if (catIdVal == (long)BuiltInCategory.OST_Views) return ScheduleKind.ViewList;
            return ScheduleKind.SingleCategory;
        }

        private static ElementIdModel CreateCategoryIdModel(ElementId catId, long catIdVal, Document doc, bool isStandardsTemplate)
        {
            string name = string.Empty;
#if REVIT2023
            int bicVal = (int)catIdVal;
#else
            long bicVal = catIdVal;
#endif
            if (Enum.IsDefined(typeof(BuiltInCategory), bicVal))
            {
                name = ((BuiltInCategory)bicVal).ToString();
            }
            else
            {
                name = Category.GetCategory(doc, catId)?.Name ?? string.Empty;
            }

            return new ElementIdModel
            {
                Id = catIdVal,
                Name = name,
                IsTemplate = isStandardsTemplate
            };
        }

        private static ElementId ResolveScheduleCategoryId(
            ScheduleSettingsModel settings,
            Document doc,
            IIdentityService identityService)
        {
            if (settings.Kind == ScheduleKind.MultiCategory) return ElementId.InvalidElementId;
            if (settings.Kind == ScheduleKind.SheetList) return CreateElementId((long)BuiltInCategory.OST_Sheets);
            if (settings.Kind == ScheduleKind.ViewList) return CreateElementId((long)BuiltInCategory.OST_Views);
            if (settings.CategoryId == null) return ElementId.InvalidElementId;

            return identityService.ResolveElementId(settings.CategoryId, doc);
        }

        private static bool IsUnsupportedCalculatedOrCombined(ScheduleFieldModel fieldModel)
        {
            if (fieldModel.IsCalculatedField) return true;
            string? ft = fieldModel.FieldType?.Value;
            return string.Equals(ft, nameof(ScheduleFieldType.Formula), StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ft, nameof(ScheduleFieldType.CombinedParameter), StringComparison.OrdinalIgnoreCase);
        }

        private static ScheduleField? FindMatchingExistingField(
            ScheduleDefinition def,
            IList<ScheduleFieldId> existingIds,
            HashSet<ScheduleFieldId> claimedIds,
            ScheduleFieldModel fieldModel,
            ElementId resolvedParamId)
        {
            foreach (ScheduleFieldId id in existingIds)
            {
                if (claimedIds.Contains(id)) continue;
                ScheduleField existing = def.GetField(id);
                if (MatchesFieldIdentity(existing.FieldType, existing.ParameterId, existing.GetName(), fieldModel, resolvedParamId))
                {
                    return existing;
                }
            }
            return null;
        }

        private static SchedulableField? FindMatchingSchedulableField(
            IList<SchedulableField> schedulableFields,
            Document doc,
            ScheduleFieldModel fieldModel,
            ElementId resolvedParamId)
        {
            foreach (SchedulableField sf in schedulableFields)
            {
                if (MatchesFieldIdentity(sf.FieldType, sf.ParameterId, sf.GetName(doc), fieldModel, resolvedParamId))
                {
                    return sf;
                }
            }
            return null;
        }

        private static bool MatchesFieldIdentity(
            ScheduleFieldType candidateType,
            ElementId candidateParamId,
            string candidateName,
            ScheduleFieldModel incoming,
            ElementId resolvedParamId)
        {
            if (incoming.FieldType != null &&
                Enum.TryParse(incoming.FieldType.Value, out ScheduleFieldType incomingType) &&
                candidateType != incomingType)
            {
                return false;
            }

            if (resolvedParamId != ElementId.InvalidElementId)
            {
                return candidateParamId == resolvedParamId;
            }

            return candidateParamId == ElementId.InvalidElementId &&
                   string.Equals(candidateName, incoming.FieldName, StringComparison.OrdinalIgnoreCase);
        }

        private static void ApplyFieldProperties(ScheduleField field, ScheduleFieldModel model, string viewName)
        {
            try
            {
                if (model.ColumnHeading != null && field.ColumnHeading != model.ColumnHeading)
                {
                    field.ColumnHeading = model.ColumnHeading;
                }

                field.IsHidden = model.IsHidden;

                if (model.HorizontalAlignment != null &&
                    Enum.TryParse(model.HorizontalAlignment.Value, out ScheduleHorizontalAlignment align))
                {
                    field.HorizontalAlignment = align;
                }

                if (model.DisplayType != null &&
                    Enum.TryParse(model.DisplayType.Value, out ScheduleFieldDisplayType displayType))
                {
                    field.DisplayType = displayType;
                }

                if (model.SheetColumnWidth.HasValue && model.SheetColumnWidth.Value > 0)
                {
                    field.SheetColumnWidth = model.SheetColumnWidth.Value;
                }

                if (model.GridColumnWidth.HasValue && model.GridColumnWidth.Value > 0)
                {
                    field.GridColumnWidth = model.GridColumnWidth.Value;
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to apply properties on schedule field '{model.FieldName}' in '{viewName}': {ex.Message}");
            }
        }

        private static ScheduleFilter? BuildScheduleFilter(
            ScheduleFieldId fieldId,
            ScheduleFilterType filterType,
            ScheduleFilterModel fModel,
            Document doc,
            IIdentityService identityService,
            string viewName)
        {
            if (filterType == ScheduleFilterType.HasValue ||
                filterType == ScheduleFilterType.HasNoValue ||
                string.Equals(fModel.ValueType, "None", StringComparison.OrdinalIgnoreCase))
            {
                return new ScheduleFilter(fieldId, filterType);
            }

            if (string.Equals(fModel.ValueType, "ElementId", StringComparison.OrdinalIgnoreCase) &&
                fModel.ElementIdValue != null)
            {
                ElementId resolved = identityService.ResolveElementId(fModel.ElementIdValue, doc);
                if (resolved == ElementId.InvalidElementId)
                {
                    SerializationResultModel.LogWarning($"Skipped schedule filter on '{fModel.FieldName}' in schedule '{viewName}' because ElementId value '{fModel.ElementIdValue.Name}' could not be resolved.");
                    return null;
                }
                return new ScheduleFilter(fieldId, filterType, resolved);
            }

            if (string.Equals(fModel.ValueType, "Double", StringComparison.OrdinalIgnoreCase) &&
                fModel.DoubleValue.HasValue)
            {
                return new ScheduleFilter(fieldId, filterType, fModel.DoubleValue.Value);
            }

            if (string.Equals(fModel.ValueType, "Integer", StringComparison.OrdinalIgnoreCase) &&
                fModel.IntegerValue.HasValue)
            {
                return new ScheduleFilter(fieldId, filterType, fModel.IntegerValue.Value);
            }

            return new ScheduleFilter(fieldId, filterType, fModel.StringValue ?? string.Empty);
        }

        private static void ApplyScheduleAppearance(
            ViewSchedule targetSchedule,
            ScheduleDefinition def,
            ScheduleSettingsModel settings,
            Document doc,
            IIdentityService identityService,
            string viewName)
        {
            try
            {
                if (!def.IsKeySchedule)
                {
                    def.IsItemized = settings.IsItemized;
                    def.IncludeLinkedFiles = settings.IncludeLinkedFiles;
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to apply itemization/linked-files settings on schedule '{viewName}': {ex.Message}");
            }

            if (settings.Appearance == null) return;

            ScheduleAppearanceModel app = settings.Appearance;
            try
            {
                def.ShowTitle = app.ShowTitle;
                def.ShowHeaders = app.ShowHeaders;
                if (app.ShowGridLines.HasValue)
                {
                    def.ShowGridLines = app.ShowGridLines.Value;
                }
                def.ShowGrandTotal = app.ShowGrandTotal;
                if (app.ShowGrandTotal)
                {
                    def.ShowGrandTotalTitle = app.ShowGrandTotalTitle;
                    def.ShowGrandTotalCount = app.ShowGrandTotalCount;
                    if (app.GrandTotalTitle != null)
                    {
                        def.GrandTotalTitle = app.GrandTotalTitle;
                    }
                }
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to apply appearance flags on schedule '{viewName}': {ex.Message}");
            }

            TryApplyTextTypeId(app.TitleTextTypeId, id => targetSchedule.TitleTextTypeId = id, doc, identityService, "TitleTextTypeId", viewName);
            TryApplyTextTypeId(app.HeaderTextTypeId, id => targetSchedule.HeaderTextTypeId = id, doc, identityService, "HeaderTextTypeId", viewName);
            TryApplyTextTypeId(app.BodyTextTypeId, id => targetSchedule.BodyTextTypeId = id, doc, identityService, "BodyTextTypeId", viewName);
        }

        private static void TryApplyTextTypeId(
            ElementIdModel? idModel,
            Action<ElementId> setter,
            Document doc,
            IIdentityService identityService,
            string propName,
            string viewName)
        {
            if (idModel == null) return;
            ElementId resolved = identityService.ResolveElementId(idModel, doc);
            if (resolved == ElementId.InvalidElementId) return;

            try
            {
                setter(resolved);
            }
            catch (Exception ex)
            {
                SerializationResultModel.LogWarning($"Failed to apply {propName} on schedule '{viewName}': {ex.Message}");
            }
        }
    }
}
