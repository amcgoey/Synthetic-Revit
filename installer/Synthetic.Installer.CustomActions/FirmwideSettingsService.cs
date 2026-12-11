using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Xml;

namespace Synthetic.Installer.CustomActions
{
    /// <summary>
    /// Outcome of validating and reading an external Firmwide Settings file.
    /// </summary>
    public sealed class FirmwideSettingsValidationResult
    {
        public bool IsSuccess { get; }
        public byte[]? Content { get; }
        public string? ErrorMessage { get; }

        private FirmwideSettingsValidationResult(bool isSuccess, byte[]? content, string? errorMessage)
        {
            IsSuccess = isSuccess;
            Content = content;
            ErrorMessage = errorMessage;
        }

        public static FirmwideSettingsValidationResult Success(byte[] content) =>
            new FirmwideSettingsValidationResult(true, content, null);

        public static FirmwideSettingsValidationResult Failure(string errorMessage) =>
            new FirmwideSettingsValidationResult(false, null, errorMessage);
    }

    /// <summary>
    /// Pure, testable logic for validating, staging, atomically writing, rolling back,
    /// and uninstalling the machine-wide Firmwide Settings override file.
    /// </summary>
    public static class FirmwideSettingsService
    {
        public static FirmwideSettingsValidationResult ValidateOptionalPath(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return FirmwideSettingsValidationResult.Success(Array.Empty<byte>());
            }

            return ValidateAndRead(rawPath);
        }

        public static FirmwideSettingsValidationResult ValidateAndRead(string? rawPath)
        {
            var path = (rawPath ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(path))
            {
                return FirmwideSettingsValidationResult.Failure("FIRMWIDE_SETTINGS_FILE path is empty.");
            }

            if (!IsStrictlyRootedPath(path))
            {
                return FirmwideSettingsValidationResult.Failure(
                    $"FIRMWIDE_SETTINGS_FILE must be a rooted path (drive letter or UNC share): '{path}'.");
            }

            if (Directory.Exists(path))
            {
                return FirmwideSettingsValidationResult.Failure(
                    $"FIRMWIDE_SETTINGS_FILE points to a directory, not a file: '{path}'.");
            }

            if (!File.Exists(path))
            {
                return FirmwideSettingsValidationResult.Failure(
                    $"FIRMWIDE_SETTINGS_FILE was not found: '{path}'.");
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return FirmwideSettingsValidationResult.Failure(
                    $"FIRMWIDE_SETTINGS_FILE could not be read ('{path}'): {ex.Message}");
            }

            if (!IsValidJson(bytes, out var jsonError))
            {
                return FirmwideSettingsValidationResult.Failure(
                    $"FIRMWIDE_SETTINGS_FILE contains invalid JSON ('{path}'): {jsonError}");
            }

            return FirmwideSettingsValidationResult.Success(bytes);
        }

        public static void Apply(byte[] content, string targetPath, string backupPath, string createdMarkerPath)
        {
            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tempPath = targetPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(tempPath, content);

                if (File.Exists(targetPath))
                {
                    File.Copy(targetPath, backupPath, overwrite: true);
                    File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.WriteAllBytes(createdMarkerPath, Array.Empty<byte>());
                    File.Move(tempPath, targetPath);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }

        public static void Rollback(string targetPath, string backupPath, string createdMarkerPath)
        {
            if (File.Exists(backupPath))
            {
                if (File.Exists(targetPath))
                {
                    File.Replace(backupPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(backupPath, targetPath);
                }
                return;
            }

            if (File.Exists(createdMarkerPath))
            {
                if (File.Exists(targetPath))
                {
                    File.Delete(targetPath);
                }
                File.Delete(createdMarkerPath);
            }
        }

        public static void Commit(string backupPath, string createdMarkerPath)
        {
            if (File.Exists(backupPath))
            {
                File.Delete(backupPath);
            }
            if (File.Exists(createdMarkerPath))
            {
                File.Delete(createdMarkerPath);
            }
        }

        public static void Remove(string targetPath)
        {
            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }

            var dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir, recursive: false);
            }
        }

        private static bool IsStrictlyRootedPath(string path)
        {
            if (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' &&
                (path[2] == Path.DirectorySeparatorChar || path[2] == Path.AltDirectorySeparatorChar))
            {
                return true;
            }

            if (path.StartsWith(@"\\", StringComparison.Ordinal) && path.Length > 2)
            {
                return true;
            }

            return false;
        }

        private static bool IsValidJson(byte[] bytes, out string error)
        {
            var offset = (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) ? 3 : 0;
            if (bytes.Length - offset == 0)
            {
                error = "File is empty.";
                return false;
            }

            try
            {
                using var stream = new MemoryStream(bytes, offset, bytes.Length - offset, writable: false);
                using var reader = JsonReaderWriterFactory.CreateJsonReader(stream, XmlDictionaryReaderQuotas.Max);
                var hasContent = false;
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        hasContent = true;
                    }
                }

                if (!hasContent)
                {
                    error = "JSON document is empty.";
                    return false;
                }

                error = string.Empty;
                return true;
            }
            catch (XmlException ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
