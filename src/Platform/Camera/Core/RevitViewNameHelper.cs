using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Pure helper for validating Revit <c>View3D</c> names and generating collision-free copy names.
    /// </summary>
    public static class RevitViewNameHelper
    {
        public const string ProhibitedCharactersDisplay = @"\ : { } [ ] | ; < > ? ` ~";

        private static readonly char[] ProhibitedCharacters =
        {
            '\\', ':', '{', '}', '[', ']', '|', ';', '<', '>', '?', '`', '~'
        };

        /// <summary>
        /// Returns <c>true</c> if <paramref name="name"/> contains any Revit prohibited view-name characters
        /// or ASCII control characters.
        /// </summary>
        public static bool ContainsProhibitedCharacters(string? name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            foreach (char ch in name!)
            {
                if (char.IsControl(ch) || Array.IndexOf(ProhibitedCharacters, ch) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Strips prohibited Revit view-name characters from <paramref name="baseName"/> and falls back to
        /// <c>"3D View"</c> when nothing remains.
        /// </summary>
        public static string SanitizeBaseName(string? baseName)
        {
            if (string.IsNullOrWhiteSpace(baseName))
            {
                return "3D View";
            }

            var sb = new StringBuilder(baseName!.Length);
            foreach (char ch in baseName)
            {
                if (!char.IsControl(ch) && Array.IndexOf(ProhibitedCharacters, ch) < 0)
                {
                    sb.Append(ch);
                }
            }

            string sanitized = sb.ToString().Trim();
            return string.IsNullOrWhiteSpace(sanitized) ? "3D View" : sanitized;
        }

        /// <summary>
        /// Computes a collision-free copy name starting with <c>"&lt;ActiveViewName&gt; - Copy"</c>
        /// and auto-incrementing (<c>" - Copy 2"</c>, <c>" - Copy 3"</c>, ...) case-insensitively
        /// against <paramref name="existingViewNames"/>.
        /// </summary>
        public static string SuggestCopyName(string? activeViewName, IEnumerable<string>? existingViewNames)
        {
            string baseName = SanitizeBaseName(activeViewName);
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingViewNames != null)
            {
                foreach (string name in existingViewNames)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        existing.Add(name.Trim());
                    }
                }
            }

            string candidate = $"{baseName} - Copy";
            if (!existing.Contains(candidate))
            {
                return candidate;
            }

            int suffix = 2;
            while (true)
            {
                string numbered = $"{baseName} - Copy {suffix.ToString(CultureInfo.InvariantCulture)}";
                if (!existing.Contains(numbered))
                {
                    return numbered;
                }

                suffix++;
            }
        }

        /// <summary>
        /// Validates a candidate new Revit <c>View3D</c> name against blank/whitespace rules,
        /// prohibited Revit characters, and case-insensitive collisions with <paramref name="existingViewNames"/>.
        /// Returns an error message if invalid, or <c>null</c> when valid.
        /// </summary>
        public static string? ValidateNewViewName(string? candidateName, IEnumerable<string>? existingViewNames)
        {
            string trimmed = (candidateName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return "View name cannot be blank.";
            }

            if (ContainsProhibitedCharacters(trimmed))
            {
                return $"View name cannot contain any of the following characters: {ProhibitedCharactersDisplay}";
            }

            if (existingViewNames != null)
            {
                foreach (string existing in existingViewNames)
                {
                    if (!string.IsNullOrWhiteSpace(existing) &&
                        string.Equals(existing.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        return $"A 3D view named '{trimmed}' already exists. Enter a different name.";
                    }
                }
            }

            return null;
        }
    }
}
