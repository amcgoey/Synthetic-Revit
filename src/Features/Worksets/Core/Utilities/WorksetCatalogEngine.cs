using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.Features.Worksets.Models;

namespace Synthetic.Features.Worksets.Utilities
{
    /// <summary>
    /// Result of parsing a workset cell matrix into normalized <see cref="WorksetModel"/> entries and diagnostics.
    /// </summary>
    public sealed class WorksetCatalogParseResult
    {
        /// <summary>
        /// Gets the deduplicated workset models in source order.
        /// </summary>
        public IReadOnlyList<WorksetModel> Worksets { get; }

        /// <summary>
        /// Gets any warnings emitted while parsing or deduplicating rows.
        /// </summary>
        public IReadOnlyList<string> Warnings { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetCatalogParseResult"/> class.
        /// </summary>
        public WorksetCatalogParseResult(IReadOnlyList<WorksetModel> worksets, IReadOnlyList<string> warnings)
        {
            Worksets = worksets ?? throw new ArgumentNullException(nameof(worksets));
            Warnings = warnings ?? throw new ArgumentNullException(nameof(warnings));
        }
    }

    /// <summary>
    /// Aligned multi-line strings formatted for Revit <c>ProjectInfo</c> workset parameters.
    /// </summary>
    public sealed class WorksetProjectInfoText
    {
        /// <summary>
        /// Gets the newline-joined workset names.
        /// </summary>
        public string Names { get; }

        /// <summary>
        /// Gets the newline-joined workset visibility values.
        /// </summary>
        public string Visibilities { get; }

        /// <summary>
        /// Gets the newline-joined workset descriptions.
        /// </summary>
        public string Descriptions { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetProjectInfoText"/> class.
        /// </summary>
        public WorksetProjectInfoText(string names, string visibilities, string descriptions)
        {
            Names = names ?? string.Empty;
            Visibilities = visibilities ?? string.Empty;
            Descriptions = descriptions ?? string.Empty;
        }
    }

    /// <summary>
    /// Pure engine for parsing workset spreadsheet matrices and formatting aligned <c>ProjectInfo</c> strings.
    /// </summary>
    public static class WorksetCatalogEngine
    {
        /// <summary>
        /// Parses a 2D cell matrix into deduplicated <see cref="WorksetModel"/> entries.
        /// </summary>
        /// <param name="cells">The 2D matrix of spreadsheet cells.</param>
        /// <returns>A <see cref="WorksetCatalogParseResult"/> containing parsed models and duplicate warnings.</returns>
        public static WorksetCatalogParseResult Parse(IReadOnlyList<IReadOnlyList<object>>? cells)
        {
            var worksets = new List<WorksetModel>();
            var warnings = new List<string>();

            if (cells == null || cells.Count == 0)
            {
                return new WorksetCatalogParseResult(worksets, warnings);
            }

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (IReadOnlyList<object>? row in cells)
            {
                if (row == null || row.Count == 0)
                {
                    continue;
                }

                string? name = ReadTrimmedCell(row, 0);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (!seenNames.Add(name!))
                {
                    warnings.Add($"Duplicate workset name '{name}' ignored (first definition kept).");
                    continue;
                }

                bool visibility = ParseVisibility(ReadTrimmedCell(row, 1));
                string? alias = NormalizeOptionalText(ReadTrimmedCell(row, 2));
                string description = ReadTrimmedCell(row, 3) ?? string.Empty;

                worksets.Add(new WorksetModel(name!, visibility, alias, description));
            }

            return new WorksetCatalogParseResult(worksets, warnings);
        }

        /// <summary>
        /// Parses a workset default visibility cell value supporting case-insensitive <c>True</c>/<c>False</c>/<c>1</c>/<c>0</c>.
        /// </summary>
        /// <param name="rawValue">The raw cell text.</param>
        /// <returns><c>false</c> for <c>False</c> or <c>0</c>; otherwise <c>true</c>.</returns>
        public static bool ParseVisibility(string? rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return true;
            }

            string trimmed = rawValue!.Trim();
            if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "0", StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Formats aligned multi-line strings for <c>ProjectInfo</c> workset parameters with zero leading newlines.
        /// </summary>
        /// <param name="worksets">The worksets to format.</param>
        /// <returns>Aligned <see cref="WorksetProjectInfoText"/> values.</returns>
        public static WorksetProjectInfoText FormatProjectInfo(IEnumerable<WorksetModel>? worksets)
        {
            List<WorksetModel> list = worksets?.ToList() ?? new List<WorksetModel>();
            if (list.Count == 0)
            {
                return new WorksetProjectInfoText(string.Empty, string.Empty, string.Empty);
            }

            return new WorksetProjectInfoText(
                FormatNames(list),
                FormatVisibilities(list),
                FormatDescriptions(list));
        }

        /// <summary>
        /// Formats workset names joined by <c>\n</c> with zero leading newlines.
        /// </summary>
        public static string FormatNames(IEnumerable<WorksetModel>? worksets)
        {
            return worksets == null
                ? string.Empty
                : string.Join("\n", worksets.Select(w => w.Name));
        }

        /// <summary>
        /// Formats workset visibility booleans joined by <c>\n</c> with zero leading newlines.
        /// </summary>
        public static string FormatVisibilities(IEnumerable<WorksetModel>? worksets)
        {
            return worksets == null
                ? string.Empty
                : string.Join("\n", worksets.Select(w => w.Visibility.ToString()));
        }

        /// <summary>
        /// Formats workset descriptions joined by <c>\n</c> with zero leading newlines.
        /// </summary>
        public static string FormatDescriptions(IEnumerable<WorksetModel>? worksets)
        {
            return worksets == null
                ? string.Empty
                : string.Join("\n", worksets.Select(w => w.Description ?? string.Empty));
        }

        private static string? ReadTrimmedCell(IReadOnlyList<object> row, int index)
        {
            if (index < 0 || index >= row.Count)
            {
                return null;
            }

            return row[index]?.ToString()?.Trim();
        }

        private static string? NormalizeOptionalText(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }
}
