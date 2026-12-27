using System;
using System.Globalization;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Centralized multi-version utility for validated <see cref="BuiltInParameter"/> and <see cref="BuiltInCategory"/>
    /// name lookups and string token parsing across Revit 2023–2027.
    /// Rejects <c>idVal &gt;= -1</c> (<c>INVALID</c> and non-negative IDs), <c>"INVALID"</c>, and numeric element names.
    /// </summary>
    public static class BuiltInIdHelper
    {
        private const string BuiltInParameterPrefix = "BuiltInParameter.";
        private const string BuiltInCategoryPrefix = "BuiltInCategory.";
        private const string InvalidEnumName = "INVALID";

        /// <summary>
        /// Attempts to resolve the canonical enum name for a built-in parameter <see cref="ElementId"/>.
        /// Rejects <c>null</c>, <see cref="ElementId.InvalidElementId"/>, non-built-in IDs (<c>&gt;= -1</c>), and <c>"INVALID"</c>.
        /// </summary>
        /// <param name="id">The parameter element ID to inspect.</param>
        /// <param name="name">The resolved <see cref="BuiltInParameter"/> name, or <c>null</c>.</param>
        /// <returns><c>true</c> if <paramref name="id"/> represents a defined built-in parameter other than <c>INVALID</c>; otherwise <c>false</c>.</returns>
        public static bool TryGetBuiltInParameterName(ElementId? id, out string? name)
        {
            if (id == null || id == ElementId.InvalidElementId)
            {
                name = null;
                return false;
            }

            return TryGetBuiltInParameterName(id.ToLong(), out name);
        }

        /// <summary>
        /// Attempts to resolve the canonical enum name for a numeric built-in parameter ID.
        /// Rejects IDs <c>&gt;= -1</c>, <c>"INVALID"</c>, and on Revit 2023 values outside the 32-bit signed integer range.
        /// </summary>
        /// <param name="idVal">The numeric parameter ID to inspect.</param>
        /// <param name="name">The resolved <see cref="BuiltInParameter"/> name, or <c>null</c>.</param>
        /// <returns><c>true</c> if <paramref name="idVal"/> represents a defined built-in parameter other than <c>INVALID</c>; otherwise <c>false</c>.</returns>
        public static bool TryGetBuiltInParameterName(long idVal, out string? name)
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

        /// <summary>
        /// Attempts to resolve the canonical enum name for a built-in category <see cref="ElementId"/>.
        /// Rejects <c>null</c>, <see cref="ElementId.InvalidElementId"/>, non-built-in IDs (<c>&gt;= -1</c>), and <c>"INVALID"</c>.
        /// </summary>
        /// <param name="id">The category element ID to inspect.</param>
        /// <param name="name">The resolved <see cref="BuiltInCategory"/> name, or <c>null</c>.</param>
        /// <returns><c>true</c> if <paramref name="id"/> represents a defined built-in category other than <c>INVALID</c>; otherwise <c>false</c>.</returns>
        public static bool TryGetBuiltInCategoryName(ElementId? id, out string? name)
        {
            if (id == null || id == ElementId.InvalidElementId)
            {
                name = null;
                return false;
            }

            return TryGetBuiltInCategoryName(id.ToLong(), out name);
        }

        /// <summary>
        /// Attempts to resolve the canonical enum name for a numeric built-in category ID.
        /// Rejects IDs <c>&gt;= -1</c>, <c>"INVALID"</c>, and on Revit 2023 values outside the 32-bit signed integer range.
        /// </summary>
        /// <param name="idVal">The numeric category ID to inspect.</param>
        /// <param name="name">The resolved <see cref="BuiltInCategory"/> name, or <c>null</c>.</param>
        /// <returns><c>true</c> if <paramref name="idVal"/> represents a defined built-in category other than <c>INVALID</c>; otherwise <c>false</c>.</returns>
        public static bool TryGetBuiltInCategoryName(long idVal, out string? name)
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

        /// <summary>
        /// Attempts to parse a raw string token (optionally prefixed with <c>"BuiltInParameter."</c>)
        /// into a valid <see cref="BuiltInParameter"/> value other than <see cref="BuiltInParameter.INVALID"/>.
        /// Rejects blank strings, <c>"INVALID"</c>, numeric strings, and non-built-in enum values (<c>&gt;= -1</c>).
        /// </summary>
        /// <param name="rawName">The raw enum token to parse.</param>
        /// <param name="parameter">The parsed <see cref="BuiltInParameter"/> value, or <see cref="BuiltInParameter.INVALID"/> on failure.</param>
        /// <returns><c>true</c> if parsing succeeded; otherwise <c>false</c>.</returns>
        public static bool TryParseBuiltInParameter(string? rawName, out BuiltInParameter parameter)
        {
            parameter = BuiltInParameter.INVALID;
            string? clean = NormalizeEnumToken(rawName, BuiltInParameterPrefix);
            if (clean == null)
            {
                return false;
            }

            if (Enum.TryParse(clean, ignoreCase: true, out BuiltInParameter parsed)
                && Enum.IsDefined(typeof(BuiltInParameter), parsed)
                && (long)parsed < -1)
            {
                parameter = parsed;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Attempts to parse a raw string token (optionally prefixed with <c>"BuiltInCategory."</c>)
        /// into a valid <see cref="BuiltInCategory"/> value other than <see cref="BuiltInCategory.INVALID"/>.
        /// Rejects blank strings, <c>"INVALID"</c>, numeric strings, and non-built-in enum values (<c>&gt;= -1</c>).
        /// </summary>
        /// <param name="rawName">The raw enum token to parse.</param>
        /// <param name="category">The parsed <see cref="BuiltInCategory"/> value, or <see cref="BuiltInCategory.INVALID"/> on failure.</param>
        /// <returns><c>true</c> if parsing succeeded; otherwise <c>false</c>.</returns>
        public static bool TryParseBuiltInCategory(string? rawName, out BuiltInCategory category)
        {
            category = BuiltInCategory.INVALID;
            string? clean = NormalizeEnumToken(rawName, BuiltInCategoryPrefix);
            if (clean == null)
            {
                return false;
            }

            if (Enum.TryParse(clean, ignoreCase: true, out BuiltInCategory parsed)
                && Enum.IsDefined(typeof(BuiltInCategory), parsed)
                && (long)parsed < -1)
            {
                category = parsed;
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
