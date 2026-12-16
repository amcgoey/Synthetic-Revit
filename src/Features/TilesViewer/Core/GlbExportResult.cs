using System;

namespace Synthetic.Features.TilesViewer
{
    /// <summary>
    /// Outcome status for glTF 2.0 (.glb) geometry export operations.
    /// </summary>
    public enum GlbExportStatus
    {
        Success,
        EmptyGeometry,
        ViewNotFound,
        Canceled
    }

    /// <summary>
    /// Result payload produced by <see cref="GlbWriter"/> and <c>RevitGlbExportContext</c>.
    /// </summary>
    public sealed class GlbExportResult
    {
        public GlbExportResult(
            GlbExportStatus status,
            byte[] glbBytes,
            int triangleCount,
            int vertexCount,
            int materialCount)
        {
            Status = status;
            GlbBytes = glbBytes ?? Array.Empty<byte>();
            TriangleCount = triangleCount;
            VertexCount = vertexCount;
            MaterialCount = materialCount;
        }

        public GlbExportStatus Status { get; }
        public byte[] GlbBytes { get; }
        public int TriangleCount { get; }
        public int VertexCount { get; }
        public int MaterialCount { get; }

        public static GlbExportResult Succeeded(byte[] glbBytes, int triangleCount, int vertexCount, int materialCount) =>
            new GlbExportResult(GlbExportStatus.Success, glbBytes, triangleCount, vertexCount, materialCount);

        public static GlbExportResult EmptyGeometry() =>
            new GlbExportResult(GlbExportStatus.EmptyGeometry, Array.Empty<byte>(), 0, 0, 0);

        public static GlbExportResult ViewNotFound() =>
            new GlbExportResult(GlbExportStatus.ViewNotFound, Array.Empty<byte>(), 0, 0, 0);

        public static GlbExportResult Canceled() =>
            new GlbExportResult(GlbExportStatus.Canceled, Array.Empty<byte>(), 0, 0, 0);
    }
}
