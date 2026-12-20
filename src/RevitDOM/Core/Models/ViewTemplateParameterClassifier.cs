using System;
using System.Collections.Generic;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Pure, Revit-API-free classifier for built-in view template assignment parameters
    /// and canonical <c>ViewFamily</c>-to-<c>ViewType</c> mapping.
    /// </summary>
    public static class ViewTemplateParameterClassifier
    {
        /// <summary>BuiltInParameter.VIEW_TEMPLATE numeric ID.</summary>
        public const long ViewTemplateId = -1005176;

        /// <summary>BuiltInParameter.DEFAULT_VIEW_TEMPLATE numeric ID.</summary>
        public const long DefaultViewTemplateId = -1008210;

        /// <summary>BuiltInParameter.VIEW_TEMPLATE_FOR_SCHEDULE numeric ID.</summary>
        public const long ViewTemplateForScheduleId = -1005199;

        /// <summary>BuiltInParameter.VIEW_TEMPLATE enum name.</summary>
        public const string ViewTemplateBuiltInName = "VIEW_TEMPLATE";

        /// <summary>BuiltInParameter.DEFAULT_VIEW_TEMPLATE enum name.</summary>
        public const string DefaultViewTemplateBuiltInName = "DEFAULT_VIEW_TEMPLATE";

        /// <summary>BuiltInParameter.VIEW_TEMPLATE_FOR_SCHEDULE enum name.</summary>
        public const string ViewTemplateForScheduleBuiltInName = "VIEW_TEMPLATE_FOR_SCHEDULE";

        /// <summary>Legacy English display name fallback for <c>VIEW_TEMPLATE</c>.</summary>
        public const string LegacyViewTemplateDisplayName = "View Template";

        /// <summary>Legacy English display name fallback for <c>DEFAULT_VIEW_TEMPLATE</c>.</summary>
        public const string LegacyDefaultViewTemplateDisplayName = "Default Template applied to new views";

        private static readonly Dictionary<string, string> ViewFamilyToViewTypeMap =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "FloorPlan", "FloorPlan" },
                { "CeilingPlan", "CeilingPlan" },
                { "StructuralPlan", "EngineeringPlan" },
                { "AreaPlan", "AreaPlan" },
                { "ThreeDimensional", "ThreeD" },
                { "Section", "Section" },
                { "Elevation", "Elevation" },
                { "Detail", "Detail" },
                { "Drafting", "DraftingView" },
                { "Schedule", "Schedule" },
                { "Legend", "Legend" }
            };

        /// <summary>
        /// Classifies whether <paramref name="parameterId"/> represents any built-in view template assignment parameter
        /// (<c>VIEW_TEMPLATE</c>, <c>DEFAULT_VIEW_TEMPLATE</c>, or <c>VIEW_TEMPLATE_FOR_SCHEDULE</c>)
        /// using strict identity precedence:
        /// 1. Non-empty trimmed case-insensitive <see cref="ParameterIdModel.BuiltInParameterName"/> (no fallback).
        /// 2. Numeric <see cref="ParameterIdModel.Id"/>: built-in <c>&lt; -1</c> (no fallback); positive <c>&gt; 0</c> returns <c>false</c>.
        /// 3. Non-whitespace <see cref="ParameterIdModel.SharedGuid"/> returns <c>false</c>.
        /// 4. Trimmed case-insensitive display name (<c>"View Template"</c> or <c>"Default Template applied to new views"</c>; no schedule fallback).
        /// </summary>
        public static bool IsViewTemplateParameter(ParameterIdModel? parameterId)
        {
            return Matches(
                parameterId,
                IsViewTemplateBuiltInName,
                IsViewTemplateParameterId,
                IsLegacyViewTemplateDisplayName);
        }

        /// <summary>
        /// Classifies whether <paramref name="parameterId"/> specifically represents <c>DEFAULT_VIEW_TEMPLATE</c>
        /// (<c>-1008210</c>) using the same strict identity precedence.
        /// </summary>
        public static bool IsDefaultViewTemplateParameter(ParameterIdModel? parameterId)
        {
            return Matches(
                parameterId,
                name => string.Equals(name, DefaultViewTemplateBuiltInName, StringComparison.OrdinalIgnoreCase),
                IsDefaultViewTemplateParameterId,
                name => string.Equals(name, LegacyDefaultViewTemplateDisplayName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns <c>true</c> if <paramref name="parameterId"/> equals one of the three canonical built-in view template parameter IDs.
        /// </summary>
        public static bool IsViewTemplateParameterId(long parameterId)
        {
            return parameterId == ViewTemplateId ||
                   parameterId == DefaultViewTemplateId ||
                   parameterId == ViewTemplateForScheduleId;
        }

        /// <summary>
        /// Returns <c>true</c> if <paramref name="parameterId"/> equals <see cref="DefaultViewTemplateId"/> (<c>-1008210</c>).
        /// </summary>
        public static bool IsDefaultViewTemplateParameterId(long parameterId)
        {
            return parameterId == DefaultViewTemplateId;
        }

        /// <summary>
        /// Maps a <c>ViewFamily</c> enum name (trimmed, case-insensitive) to its corresponding <c>ViewType</c> enum name,
        /// or <c>null</c> when unmapped.
        /// </summary>
        public static string? MapViewFamilyToViewType(string? viewFamily)
        {
            string normalized = ElementIdModel.NormalizeToken(viewFamily);
            if (normalized.Length == 0)
            {
                return null;
            }

            return ViewFamilyToViewTypeMap.TryGetValue(normalized, out string? viewType) ? viewType : null;
        }

        private static bool Matches(
            ParameterIdModel? parameterId,
            Func<string, bool> builtInNameMatcher,
            Func<long, bool> builtInIdMatcher,
            Func<string, bool> legacyDisplayNameMatcher)
        {
            if (parameterId == null)
            {
                return false;
            }

            string builtInName = ElementIdModel.NormalizeToken(parameterId.BuiltInParameterName);
            if (builtInName.Length > 0)
            {
                return builtInNameMatcher(builtInName);
            }

            if (parameterId.Id < -1)
            {
                return builtInIdMatcher(parameterId.Id);
            }

            if (parameterId.Id > 0)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(parameterId.SharedGuid))
            {
                return false;
            }

            string displayName = ElementIdModel.NormalizeToken(parameterId.Name);
            return displayName.Length > 0 && legacyDisplayNameMatcher(displayName);
        }

        private static bool IsViewTemplateBuiltInName(string normalizedBuiltInName)
        {
            return string.Equals(normalizedBuiltInName, ViewTemplateBuiltInName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalizedBuiltInName, DefaultViewTemplateBuiltInName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalizedBuiltInName, ViewTemplateForScheduleBuiltInName, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsLegacyViewTemplateDisplayName(string normalizedDisplayName)
        {
            return string.Equals(normalizedDisplayName, LegacyViewTemplateDisplayName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalizedDisplayName, LegacyDefaultViewTemplateDisplayName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
