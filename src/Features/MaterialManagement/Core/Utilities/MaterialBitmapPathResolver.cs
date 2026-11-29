using System;
using System.Collections.Generic;
using System.IO;
using Synthetic.Platform.IO;

namespace Synthetic.Features.MaterialManagement.Utilities
{
    /// <summary>
    /// Classifies the outcome of resolving a raw material bitmap path against configured <see cref="SearchPaths"/>.
    /// </summary>
    public enum BitmapPathResolutionStatus
    {
        /// <summary>
        /// The raw bitmap path was null, empty, or whitespace-only and requires no action.
        /// </summary>
        SkippedEmpty,

        /// <summary>
        /// A matching file was found in <see cref="SearchPaths"/> at a different path than the raw bitmap path.
        /// </summary>
        CandidateFound,

        /// <summary>
        /// A matching file was found in <see cref="SearchPaths"/> and already matches the raw bitmap path (case-insensitively).
        /// </summary>
        AlreadyMatches,

        /// <summary>
        /// The raw bitmap path is not eligible for replacement under the current settings or contains invalid path/filename syntax.
        /// </summary>
        NotEligible,

        /// <summary>
        /// The raw bitmap path is eligible, but no matching filename exists in <see cref="SearchPaths"/>.
        /// </summary>
        NotFoundInSearchPaths
    }

    /// <summary>
    /// Immutable result produced by <see cref="MaterialBitmapPathResolver.Resolve"/>.
    /// </summary>
    public sealed class BitmapPathResolution
    {
        /// <summary>
        /// Gets the resolution status.
        /// </summary>
        public BitmapPathResolutionStatus Status { get; }

        /// <summary>
        /// Gets the original unsplit raw bitmap path value (empty string if input was null).
        /// </summary>
        public string OriginalPath { get; }

        /// <summary>
        /// Gets the candidate resolved path from <see cref="SearchPaths"/> when found; otherwise <c>null</c>.
        /// </summary>
        public string? ResolvedPath { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="BitmapPathResolution"/> class.
        /// </summary>
        /// <param name="status">The resolution status.</param>
        /// <param name="originalPath">The original unsplit raw bitmap path.</param>
        /// <param name="resolvedPath">The resolved candidate path when found.</param>
        public BitmapPathResolution(
            BitmapPathResolutionStatus status,
            string originalPath,
            string? resolvedPath = null)
        {
            Status = status;
            OriginalPath = originalPath ?? string.Empty;
            ResolvedPath = resolvedPath;
        }
    }

    /// <summary>
    /// Pure, deterministic resolver for material appearance bitmap paths across Revit library and file-system formats.
    /// </summary>
    public static class MaterialBitmapPathResolver
    {
        private static readonly char[] InvalidPathCharsCrossTfm = BuildInvalidPathChars();

        /// <summary>
        /// Evaluates a raw appearance bitmap path and resolves any candidate replacement from <paramref name="searchPaths"/>.
        /// </summary>
        /// <param name="rawBitmapPath">The raw bitmap property string stored on an appearance asset.</param>
        /// <param name="searchPaths">The prioritized texture search paths.</param>
        /// <param name="replaceRelativePaths">
        /// When <c>true</c>, relative paths and pipe-delimited Autodesk library paths are eligible for replacement;
        /// when <c>false</c>, only fully qualified drive or UNC paths are eligible.
        /// </param>
        /// <returns>A <see cref="BitmapPathResolution"/> describing the resolution outcome.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="searchPaths"/> is <c>null</c>.</exception>
        public static BitmapPathResolution Resolve(
            string? rawBitmapPath,
            SearchPaths searchPaths,
            bool replaceRelativePaths)
        {
            if (searchPaths == null)
            {
                throw new ArgumentNullException(nameof(searchPaths));
            }

            if (string.IsNullOrWhiteSpace(rawBitmapPath))
            {
                return new BitmapPathResolution(
                    BitmapPathResolutionStatus.SkippedEmpty,
                    rawBitmapPath ?? string.Empty);
            }

            string rawPath = rawBitmapPath!;
            string? segment = ExtractEligibleSegment(rawPath, replaceRelativePaths);
            if (segment == null)
            {
                return new BitmapPathResolution(BitmapPathResolutionStatus.NotEligible, rawPath);
            }

            if (!TryExtractValidFileName(segment, out string fileName))
            {
                return new BitmapPathResolution(BitmapPathResolutionStatus.NotEligible, rawPath);
            }

            string? candidate = searchPaths.GetFilePath(fileName);
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return new BitmapPathResolution(BitmapPathResolutionStatus.NotFoundInSearchPaths, rawPath);
            }

            if (string.Equals(rawPath, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return new BitmapPathResolution(BitmapPathResolutionStatus.AlreadyMatches, rawPath, candidate);
            }

            return new BitmapPathResolution(BitmapPathResolutionStatus.CandidateFound, rawPath, candidate);
        }

        /// <summary>
        /// Determines whether <paramref name="path"/> is a fully qualified Windows drive (<c>C:\</c> / <c>C:/</c>)
        /// or UNC (<c>\\server\...</c>) path, rejecting 2-character drive-relative forms such as <c>C:</c>.
        /// </summary>
        /// <param name="path">The path string to inspect.</param>
        /// <returns><c>true</c> if fully qualified; otherwise <c>false</c>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="path"/> is <c>null</c>.</exception>
        internal static bool IsPathFullyQualified(string path)
        {
            if (path == null)
            {
                throw new ArgumentNullException(nameof(path));
            }

            if (path.Length < 3)
            {
                return false;
            }

            if (IsValidDriveChar(path[0]) &&
                path[1] == Path.VolumeSeparatorChar &&
                IsDirectorySeparator(path[2]))
            {
                return true;
            }

            if (IsDirectorySeparator(path[0]) &&
                IsDirectorySeparator(path[1]) &&
                !IsDirectorySeparator(path[2]))
            {
                return true;
            }

            return false;
        }

        private static string? ExtractEligibleSegment(string rawPath, bool replaceRelativePaths)
        {
            if (rawPath.IndexOf('|') >= 0)
            {
                if (!replaceRelativePaths)
                {
                    return null;
                }

                string[] segments = rawPath.Split('|');
                for (int i = segments.Length - 1; i >= 0; i--)
                {
                    if (!string.IsNullOrWhiteSpace(segments[i]))
                    {
                        return segments[i];
                    }
                }

                return null;
            }

            return replaceRelativePaths || IsPathFullyQualified(rawPath)
                ? rawPath
                : null;
        }

        private static bool TryExtractValidFileName(string segment, out string fileName)
        {
            fileName = string.Empty;

            if (segment.IndexOfAny(InvalidPathCharsCrossTfm) >= 0 || HasUnsupportedVolumeColon(segment))
            {
                return false;
            }

            string? extracted;
            try
            {
                extracted = Path.GetFileName(segment);
            }
            catch (ArgumentException)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(extracted) ||
                extracted == "." ||
                extracted == ".." ||
                extracted!.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return false;
            }

            fileName = extracted!;
            return true;
        }

        private static bool HasUnsupportedVolumeColon(string segment)
        {
            int firstColon = segment.IndexOf(Path.VolumeSeparatorChar);
            if (firstColon < 0)
            {
                return false;
            }

            bool isValidDrivePrefix =
                firstColon == 1 &&
                segment.Length >= 3 &&
                IsValidDriveChar(segment[0]) &&
                IsDirectorySeparator(segment[2]);

            if (!isValidDrivePrefix)
            {
                return true;
            }

            return segment.IndexOf(Path.VolumeSeparatorChar, firstColon + 1) >= 0;
        }

        private static char[] BuildInvalidPathChars()
        {
            var chars = new HashSet<char>(Path.GetInvalidPathChars())
            {
                '"',
                '<',
                '>',
                '|'
            };

            var result = new char[chars.Count];
            chars.CopyTo(result);
            return result;
        }

        private static bool IsDirectorySeparator(char c) =>
            c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

        private static bool IsValidDriveChar(char c) =>
            (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
    }
}
