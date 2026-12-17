using System;

namespace Synthetic.Features.TilesViewer.Models
{
    /// <summary>
    /// Resolution preset for 3D Tiles Viewer PNG export and Safe Frame preview.
    /// </summary>
    public enum ExportResolutionPreset
    {
        Viewport = 0,
        FullHd = 1,
        UltraHd = 2,
        Custom = 3
    }

    /// <summary>
    /// Machine-local user preferences for 3D Tiles Viewer export defaults,
    /// persisted outside any Revit model.
    /// </summary>
    public sealed class TilesViewerUserPrefs
    {
        public const int MinWidthPx = 320;
        public const int MaxWidthPx = 4096;
        public const int MinHeightPx = 240;
        public const int MaxHeightPx = 4096;

        public string LastOutputFolder { get; set; } = string.Empty;
        public ExportResolutionPreset DefaultPreset { get; set; } = ExportResolutionPreset.FullHd;
        public int CustomWidthPx { get; set; } = 1920;
        public int CustomHeightPx { get; set; } = 1080;
        public bool LockAspectRatio { get; set; } = true;
        public bool ShowSafeFrame { get; set; }

        public static int ClampWidth(int widthPx) =>
            Math.Max(MinWidthPx, Math.Min(MaxWidthPx, widthPx));

        public static int ClampHeight(int heightPx) =>
            Math.Max(MinHeightPx, Math.Min(MaxHeightPx, heightPx));
    }
}
