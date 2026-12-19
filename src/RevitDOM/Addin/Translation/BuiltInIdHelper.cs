using System;
using System.Globalization;
using Autodesk.Revit.DB;

namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Centralized multi-version helper for validated <see cref="BuiltInParameter"/> and <see cref="BuiltInCategory"/>
    /// conversions (<c>Int32</c> on Revit 2023, <c>Int64</c> on Revit 2024–2027).
    /// Rejects <c>idVal &gt;= -1</c> (<c>INVALID</c> and non-negative IDs), <c>"INVALID"</c>, and numeric element names.
    /// </summary>
    internal static class BuiltInIdHelper
    {
        private const string BuiltInParameterPrefix = "BuiltInParameter.";
        private const string BuiltInCategoryPrefix = "BuiltInCategory.";
        private const string InvalidEnumName = "INVALID";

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

        internal static ElementId ToElementId(BuiltInParameter parameter)
        {
#if REVIT2023
            return new ElementId(parameter);
#else
            return new ElementId(parameter);
#endif
        }

        internal static ElementId ToElementId(BuiltInCategory category)
        {
#if REVIT2023
            return new ElementId(category);
#else
            return new ElementId(category);
#endif
        }

        internal static bool TryGetBuiltInParameterName(ElementId? id, out string? name)
        {
            if (id == null || id == ElementId.InvalidElementId)
            {
                name = null;
                return false;
            }

            return TryGetBuiltInParameterName(GetIdValue(id), out name);
        }

        internal static bool TryGetBuiltInParameterName(long idVal, out string? name)
        {
            name = null;
            if (idVal >= -1)
            {
                return false;
            }

#if REVIT2023
            if (idVal >= int.MinValue && idVal <= int.MaxValue && Enum.IsDefined(typeof(BuiltInParameter), (int)idVal))
            {
                string candidate = ((BuiltInParameter)(int)idVal).ToString();
                if (!string.Equals(candidate, InvalidEnumName, StringComparison.OrdinalIgnoreCase))
                {
                    name = candidate;
                    return true;
                }
            }
#else
            if (Enum.IsDefined(typeof(BuiltInParameter), idVal))
            {
                string candidate = ((BuiltInParameter)idVal).ToString();
                if (!string.Equals(candidate, InvalidEnumName, StringComparison.OrdinalIgnoreCase))
                {
                    name = candidate;
                    return true;
                }
            }
#endif
            return false;
        }

        internal static bool TryGetBuiltInCategoryName(ElementId? id, out string? name)
        {
            if (id == null || id == ElementId.InvalidElementId)
            {
                name = null;
                return false;
            }

            return TryGetBuiltInCategoryName(GetIdValue(id), out name);
        }

        internal static bool TryGetBuiltInCategoryName(long idVal, out string? name)
        {
            name = null;
            if (idVal >= -1)
            {
                return false;
            }

#if REVIT2023
            if (idVal >= int.MinValue && idVal <= int.MaxValue && Enum.IsDefined(typeof(BuiltInCategory), (int)idVal))
            {
                string candidate = ((BuiltInCategory)(int)idVal).ToString();
                if (!string.Equals(candidate, InvalidEnumName, StringComparison.OrdinalIgnoreCase))
                {
                    name = candidate;
                    return true;
                }
            }
#else
            if (Enum.IsDefined(typeof(BuiltInCategory), idVal))
            {
                string candidate = ((BuiltInCategory)idVal).ToString();
                if (!string.Equals(candidate, InvalidEnumName, StringComparison.OrdinalIgnoreCase))
                {
                    name = candidate;
                    return true;
                }
            }
#endif
            return false;
        }

        internal static bool TryParseBuiltInParameter(string? raw, out BuiltInParameter result)
        {
            result = BuiltInParameter.INVALID;
            string? clean = NormalizeEnumToken(raw, BuiltInParameterPrefix);
            if (clean == null)
            {
                return false;
            }

            if (Enum.TryParse(clean, ignoreCase: true, out BuiltInParameter parsed)
                && Enum.IsDefined(typeof(BuiltInParameter), parsed)
                && (long)parsed < -1)
            {
                result = parsed;
                return true;
            }

            return false;
        }

        internal static bool TryParseBuiltInCategory(string? raw, out BuiltInCategory result)
        {
            result = BuiltInCategory.INVALID;
            string? clean = NormalizeEnumToken(raw, BuiltInCategoryPrefix);
            if (clean == null)
            {
                return false;
            }

            if (Enum.TryParse(clean, ignoreCase: true, out BuiltInCategory parsed)
                && Enum.IsDefined(typeof(BuiltInCategory), parsed)
                && (long)parsed < -1)
            {
                result = parsed;
                return true;
            }

            return false;
        }

        private static string? NormalizeEnumToken(string? raw, string optionalPrefix)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string clean = raw!.Trim();
            if (clean.StartsWith(optionalPrefix, StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring(optionalPrefix.Length).Trim();
            }

            if (clean.Length == 0
                || string.Equals(clean, InvalidEnumName, StringComparison.OrdinalIgnoreCase)
                || long.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                return null;
            }

            return clean;
        }
    }
}
