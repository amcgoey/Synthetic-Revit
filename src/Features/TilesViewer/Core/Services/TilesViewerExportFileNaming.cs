using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Deterministic, Windows-safe PNG export file naming with reserved-device-name
    /// neutralization, <c>net48</c> <c>MAX_PATH</c> budgeting, and collision suffixes.
    /// </summary>
    public static class TilesViewerExportFileNaming
    {
        public const int MaxTotalPathLength = 250;
        private const string Extension = ".png";
        private const string CollisionHeadroom = "_999";

        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static string ResolveUniqueFilePath(
            string outputFolder,
            string? projectTitle,
            string? viewName,
            int widthPx,
            int heightPx,
            Func<DateTime>? localNow = null,
            Func<string, bool>? fileExists = null)
        {
            if (string.IsNullOrWhiteSpace(outputFolder))
            {
                throw new ArgumentException("Output folder is required.", nameof(outputFolder));
            }

            string normalizedFolder = outputFolder.Trim();
            string folderWithSep = normalizedFolder.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ||
                                   normalizedFolder.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? normalizedFolder
                : normalizedFolder + Path.DirectorySeparatorChar;

            DateTime timestamp = (localNow ?? (() => DateTime.Now))();
            string fixedTail = $"_{widthPx}x{heightPx}_{timestamp:yyyyMMdd_HHmmss}";

            int maxStemLength = MaxTotalPathLength
                - folderWithSep.Length
                - fixedTail.Length
                - Extension.Length
                - CollisionHeadroom.Length;

            if (maxStemLength < 3)
            {
                throw new PathTooLongException(
                    $"Output folder path '{normalizedFolder}' is too long to fit a valid PNG filename within {MaxTotalPathLength} characters. Choose a shorter output folder.");
            }

            string safeProject = SanitizeSegment(projectTitle, "Project");
            string safeView = SanitizeSegment(viewName, "AdHoc");

            string stem = BuildBudgetedStem(safeProject, safeView, maxStemLength);
            Func<string, bool> exists = fileExists ?? File.Exists;

            string candidate = folderWithSep + stem + fixedTail + Extension;
            if (!exists(candidate))
            {
                return candidate;
            }

            int suffix = 2;
            while (true)
            {
                string next = $"{folderWithSep}{stem}{fixedTail}_{suffix}{Extension}";
                if (!exists(next))
                {
                    return next;
                }

                suffix++;
            }
        }

        public static string SanitizeSegment(string? raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return fallback;
            }

            char[] invalidChars = Path.GetInvalidFileNameChars();
            var invalidSet = new HashSet<char>(invalidChars);
            var sb = new StringBuilder(raw!.Length);

            foreach (char ch in raw)
            {
                if (invalidSet.Contains(ch) || char.IsControl(ch))
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(ch);
                }
            }

            string cleaned = sb.ToString().Trim().TrimEnd('.', ' ');
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return fallback;
            }

            string baseName = cleaned;
            int dotIndex = baseName.IndexOf('.');
            if (dotIndex >= 0)
            {
                baseName = baseName.Substring(0, dotIndex);
            }

            if (ReservedDeviceNames.Contains(baseName))
            {
                cleaned = "_" + cleaned;
            }

            return cleaned;
        }

        private static string BuildBudgetedStem(string project, string view, int maxStemLength)
        {
            string combined = $"{project}_{view}";
            if (combined.Length <= maxStemLength)
            {
                return combined;
            }

            int available = maxStemLength - 1; // 1 for '_'
            int projectBudget = Math.Max(1, Math.Min(project.Length, available / 2));
            int viewBudget = Math.Max(1, Math.Min(view.Length, available - projectBudget));

            if (projectBudget + viewBudget < available)
            {
                int extra = available - (projectBudget + viewBudget);
                if (project.Length > projectBudget)
                {
                    int add = Math.Min(extra, project.Length - projectBudget);
                    projectBudget += add;
                    extra -= add;
                }

                if (extra > 0 && view.Length > viewBudget)
                {
                    viewBudget += Math.Min(extra, view.Length - viewBudget);
                }
            }

            string truncatedProject = project.Substring(0, projectBudget).TrimEnd('.', ' ');
            string truncatedView = view.Substring(0, viewBudget).TrimEnd('.', ' ');
            if (string.IsNullOrEmpty(truncatedProject)) truncatedProject = "P";
            if (string.IsNullOrEmpty(truncatedView)) truncatedView = "V";
            return $"{truncatedProject}_{truncatedView}";
        }
    }
}
