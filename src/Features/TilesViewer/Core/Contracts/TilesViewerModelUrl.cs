using System;
using System.Globalization;

namespace Synthetic.Features.TilesViewer.Contracts
{
    /// <summary>
    /// Canonical virtual-host URL builder and parser for in-memory Revit <c>.glb</c> model revisions
    /// streamed to the 3D Tiles Viewer over WebView2 <c>WebResourceRequested</c>.
    /// </summary>
    public static class TilesViewerModelUrl
    {
        public const string HostName = "synthetic-models.local";
        public const string Origin = "https://" + HostName + "/";
        public const string ResourceFilter = Origin + "models/*";

        private const string RevisionPrefix = Origin + "models/model-";
        private const string RevisionSuffix = ".glb";

        public static string Build(int revision)
        {
            if (revision < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(revision), revision, "Model revision must be at least 1.");
            }

            return $"https://{HostName}/models/model-{revision.ToString(CultureInfo.InvariantCulture)}.glb";
        }

        public static bool TryParseRevision(string? uri, out int revision)
        {
            revision = 0;
            if (string.IsNullOrEmpty(uri) ||
                !uri!.StartsWith(RevisionPrefix, StringComparison.OrdinalIgnoreCase) ||
                !uri.EndsWith(RevisionSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int spanLength = uri.Length - RevisionPrefix.Length - RevisionSuffix.Length;
            if (spanLength <= 0)
            {
                return false;
            }

            string span = uri.Substring(RevisionPrefix.Length, spanLength);
            return int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out revision) && revision >= 1;
        }
    }
}
