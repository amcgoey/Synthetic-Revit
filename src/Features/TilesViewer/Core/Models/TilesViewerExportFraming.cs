using System;

namespace Synthetic.Features.TilesViewer.Models
{
    /// <summary>
    /// Per-view export framing configuration persisted inside <c>ViewCameraSidecar.Extensions["tilesViewer"]</c>.
    /// Excludes machine-local fields (<see cref="TilesViewerUserPrefs.LastOutputFolder"/> and
    /// <see cref="TilesViewerUserPrefs.ShowSafeFrame"/>).
    /// </summary>
    public sealed class TilesViewerExportFraming
    {
        public TilesViewerExportFraming()
        {
        }

        public TilesViewerExportFraming(
            ExportResolutionPreset preset,
            int widthPx,
            int heightPx,
            bool lockAspectRatio)
        {
            Preset = preset;
            WidthPx = widthPx;
            HeightPx = heightPx;
            LockAspectRatio = lockAspectRatio;
        }

        public ExportResolutionPreset Preset { get; set; } = ExportResolutionPreset.FullHd;
        public int WidthPx { get; set; } = 1920;
        public int HeightPx { get; set; } = 1080;
        public bool LockAspectRatio { get; set; } = true;

        /// <summary>
        /// Returns a normalized copy with canonical preset dimensions and clamped custom bounds.
        /// </summary>
        public TilesViewerExportFraming Normalize()
        {
            ExportResolutionPreset normalizedPreset = Enum.IsDefined(typeof(ExportResolutionPreset), Preset)
                ? Preset
                : ExportResolutionPreset.FullHd;

            int w;
            int h;
            switch (normalizedPreset)
            {
                case ExportResolutionPreset.FullHd:
                    w = 1920;
                    h = 1080;
                    break;
                case ExportResolutionPreset.UltraHd:
                    w = 3840;
                    h = 2160;
                    break;
                default:
                    w = TilesViewerUserPrefs.ClampWidth(WidthPx);
                    h = TilesViewerUserPrefs.ClampHeight(HeightPx);
                    break;
            }

            return new TilesViewerExportFraming(normalizedPreset, w, h, LockAspectRatio);
        }

        /// <summary>
        /// Builds a normalized <see cref="TilesViewerExportFraming"/> from machine-local <see cref="TilesViewerUserPrefs"/>.
        /// </summary>
        public static TilesViewerExportFraming FromUserPrefs(TilesViewerUserPrefs? prefs)
        {
            TilesViewerUserPrefs effective = prefs ?? new TilesViewerUserPrefs();
            return new TilesViewerExportFraming(
                effective.DefaultPreset,
                effective.CustomWidthPx,
                effective.CustomHeightPx,
                effective.LockAspectRatio).Normalize();
        }

        public static bool AreEquivalent(TilesViewerExportFraming? left, TilesViewerExportFraming? right)
        {
            if (ReferenceEquals(left, right))
            {
                return true;
            }

            if (left == null || right == null)
            {
                return false;
            }

            TilesViewerExportFraming a = left.Normalize();
            TilesViewerExportFraming b = right.Normalize();
            return a.Preset == b.Preset &&
                   a.WidthPx == b.WidthPx &&
                   a.HeightPx == b.HeightPx &&
                   a.LockAspectRatio == b.LockAspectRatio;
        }
    }
}
