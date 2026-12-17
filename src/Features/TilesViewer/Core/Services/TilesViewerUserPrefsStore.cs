using System;
using System.IO;
using Newtonsoft.Json;
using Synthetic.Features.TilesViewer.Models;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Reads and writes machine-local <see cref="TilesViewerUserPrefs"/> JSON without
    /// mutating any Revit document or Undo stack.
    /// </summary>
    public sealed class TilesViewerUserPrefsStore : ITilesViewerUserPrefsStore
    {
        /// <summary>
        /// Gets the default preferences file path under <c>%APPDATA%\Synthetic\TilesViewerUserPrefs.json</c>.
        /// </summary>
        public static string DefaultFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Synthetic",
            "TilesViewerUserPrefs.json");

        public TilesViewerUserPrefsStore(string? filePath = null)
        {
            FilePath = string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath : filePath!;
        }

        public string FilePath { get; }

        public TilesViewerUserPrefs Load()
        {
            if (!File.Exists(FilePath))
            {
                return new TilesViewerUserPrefs();
            }

            try
            {
                string json = File.ReadAllText(FilePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new TilesViewerUserPrefs();
                }

                TilesViewerUserPrefs? prefs = JsonConvert.DeserializeObject<TilesViewerUserPrefs>(json);
                if (prefs == null)
                {
                    return new TilesViewerUserPrefs();
                }

                prefs.LastOutputFolder = prefs.LastOutputFolder ?? string.Empty;
                if (!Enum.IsDefined(typeof(ExportResolutionPreset), prefs.DefaultPreset))
                {
                    prefs.DefaultPreset = ExportResolutionPreset.FullHd;
                }

                prefs.CustomWidthPx = TilesViewerUserPrefs.ClampWidth(prefs.CustomWidthPx);
                prefs.CustomHeightPx = TilesViewerUserPrefs.ClampHeight(prefs.CustomHeightPx);
                return prefs;
            }
            catch (Exception ex) when (
                ex is IOException ||
                ex is UnauthorizedAccessException ||
                ex is ArgumentException ||
                ex is NotSupportedException ||
                ex is System.Security.SecurityException ||
                ex is JsonException)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[TilesViewer] Failed to load user preferences from '{FilePath}': {ex.Message}");
                return new TilesViewerUserPrefs();
            }
        }

        public void Save(TilesViewerUserPrefs prefs)
        {
            if (prefs == null)
            {
                throw new ArgumentNullException(nameof(prefs));
            }

            string? directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonConvert.SerializeObject(prefs, Formatting.Indented);
            File.WriteAllText(FilePath, json);
        }

        public bool TrySave(TilesViewerUserPrefs prefs)
        {
            try
            {
                Save(prefs);
                return true;
            }
            catch (Exception ex) when (
                ex is IOException ||
                ex is UnauthorizedAccessException ||
                ex is ArgumentException ||
                ex is NotSupportedException ||
                ex is System.Security.SecurityException ||
                ex is JsonException)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[TilesViewer] Failed to save user preferences to '{FilePath}': {ex.Message}");
                return false;
            }
        }
    }
}
