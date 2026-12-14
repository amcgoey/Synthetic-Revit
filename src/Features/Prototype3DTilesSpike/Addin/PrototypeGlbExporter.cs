// THROWAWAY PROTOTYPE CODE FOR WAYFINDER #343 — DO NOT MERGE TO MAIN/DEVELOP
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.Revit.DB;
using Newtonsoft.Json;

namespace Synthetic.Features.Prototype3DTilesSpike.Addin
{
    public sealed class PrototypeGlbExportStats
    {
        public string OutputPath { get; set; } = string.Empty;
        public int TriangleCount { get; set; }
        public int VertexCount { get; set; }
        public int MaterialCount { get; set; }
        public long FileBytes { get; set; }
    }

    /// <summary>
    /// Minimal throwaway IModelExportContext that streams Revit View3D polymeshes into a glTF 2.0 binary (.glb).
    /// </summary>
    public sealed class PrototypeGlbExporter : IModelExportContext
    {
        private const double FeetToMeters = 0.3048;

        private sealed class MaterialBucket
        {
            public readonly List<float> Positions = new List<float>();
            public readonly List<float> Normals = new List<float>();
            public readonly List<uint> Indices = new List<uint>();
            public float[] BaseColorFactor = new float[] { 0.8f, 0.8f, 0.8f, 1.0f };
            public float RoughnessFactor = 0.7f;
            public bool IsTransparent;
        }

        private readonly Document _doc;
        private readonly int _levelOfDetail;
        private readonly Stack<Transform> _transformStack = new Stack<Transform>();
        private readonly Dictionary<string, int> _materialIndexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<MaterialBucket> _buckets = new List<MaterialBucket>();
        private int _currentMaterialIndex;

        public PrototypeGlbExporter(Document doc, int levelOfDetail = 4)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
            _levelOfDetail = Math.Max(1, Math.Min(15, levelOfDetail));
            _transformStack.Push(Transform.Identity);
            _currentMaterialIndex = GetOrCreateBucket("default", new float[] { 0.82f, 0.82f, 0.82f, 1.0f }, 0.7f, false);
        }

        public static PrototypeGlbExportStats ExportView(Document doc, View3D view, string outputGlbPath, int levelOfDetail = 4)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (view == null) throw new ArgumentNullException(nameof(view));

            var exporterContext = new PrototypeGlbExporter(doc, levelOfDetail);
            using (var exporter = new CustomExporter(doc, exporterContext))
            {
                exporter.IncludeGeometricObjects = false;
                exporter.ShouldStopOnError = false;
                exporter.Export(view);
            }

            return exporterContext.WriteGlb(outputGlbPath);
        }

        public bool Start() => true;
        public void Finish() { }
        public bool IsCanceled() => false;

        public RenderNodeAction OnViewBegin(ViewNode node)
        {
            node.LevelOfDetail = _levelOfDetail;
            return RenderNodeAction.Proceed;
        }

        public void OnViewEnd(ElementId elementId) { }

        public RenderNodeAction OnElementBegin(ElementId elementId) => RenderNodeAction.Proceed;
        public void OnElementEnd(ElementId elementId) { }

        public RenderNodeAction OnInstanceBegin(InstanceNode node)
        {
            _transformStack.Push(_transformStack.Peek().Multiply(node.GetTransform()));
            return RenderNodeAction.Proceed;
        }

        public void OnInstanceEnd(InstanceNode node)
        {
            if (_transformStack.Count > 1) _transformStack.Pop();
        }

        public RenderNodeAction OnLinkBegin(LinkNode node)
        {
            _transformStack.Push(_transformStack.Peek().Multiply(node.GetTransform()));
            return RenderNodeAction.Proceed;
        }

        public void OnLinkEnd(LinkNode node)
        {
            if (_transformStack.Count > 1) _transformStack.Pop();
        }

        public RenderNodeAction OnFaceBegin(FaceNode node) => RenderNodeAction.Proceed;
        public void OnFaceEnd(FaceNode node) { }
        public void OnLight(LightNode node) { }
        public void OnRPC(RPCNode node) { }
        public RenderNodeAction OnCurve(CurveNode node) => RenderNodeAction.Skip;
        public RenderNodeAction OnPolyline(PolylineNode node) => RenderNodeAction.Skip;
        public void OnText(TextNode node) { }
        public void OnLineSegment(LineSegment segment) { }
        public void OnPolylineSegments(PolylineSegments segments) { }
        public RenderNodeAction OnPoint(PointNode node) => RenderNodeAction.Skip;

        public void OnMaterial(MaterialNode node)
        {
            // NOTE: Never call MaterialNode.GetColorWithTransparency() — non-public in Revit 2023-2024.
            Autodesk.Revit.DB.Color color = node.Color;
            float r = 0.82f, g = 0.82f, b = 0.82f;
            if (color != null && color.IsValid)
            {
                r = SrgbToLinear(color.Red / 255.0f);
                g = SrgbToLinear(color.Green / 255.0f);
                b = SrgbToLinear(color.Blue / 255.0f);
            }

            float transparency = (float)Math.Max(0.0, Math.Min(1.0, node.Transparency));
            float alpha = 1.0f - transparency;
            bool isTransparent = alpha < 0.99f;
            float roughness = 1.0f - (float)Math.Max(0.0, Math.Min(1.0, node.Smoothness / 100.0));

            string key = string.Format("{0:F3}_{1:F3}_{2:F3}_{3:F3}_{4:F2}", r, g, b, alpha, roughness);
            _currentMaterialIndex = GetOrCreateBucket(key, new float[] { r, g, b, alpha }, roughness, isTransparent);
        }

        public void OnPolymesh(PolymeshTopology node)
        {
            IList<XYZ> points = node.GetPoints();
            IList<PolymeshFacet> facets = node.GetFacets();
            if (points == null || facets == null || points.Count == 0 || facets.Count == 0)
            {
                return;
            }

            IList<XYZ> normals = node.GetNormals();
            DistributionOfNormals dist = node.DistributionOfNormals;
            Transform t = _transformStack.Peek();
            bool flipWinding = t.Determinant < 0.0;

            MaterialBucket bucket = _buckets[_currentMaterialIndex];
            uint baseVertex = (uint)(bucket.Positions.Count / 3);

            if (dist == DistributionOfNormals.AtEachPoint && normals != null && normals.Count == points.Count)
            {
                for (int i = 0; i < points.Count; i++)
                {
                    XYZ p = t.OfPoint(points[i]);
                    XYZ n = SafeNormalize(t.OfVector(normals[i]));
                    AddVertex(bucket, p, n);
                }

                for (int f = 0; f < facets.Count; f++)
                {
                    PolymeshFacet facet = facets[f];
                    uint v1 = baseVertex + (uint)facet.V1;
                    uint v2 = baseVertex + (uint)facet.V2;
                    uint v3 = baseVertex + (uint)facet.V3;
                    if (flipWinding)
                    {
                        bucket.Indices.Add(v1);
                        bucket.Indices.Add(v3);
                        bucket.Indices.Add(v2);
                    }
                    else
                    {
                        bucket.Indices.Add(v1);
                        bucket.Indices.Add(v2);
                        bucket.Indices.Add(v3);
                    }
                }
            }
            else
            {
                // Expand per-facet vertices so flat/per-facet normals stay exact
                XYZ fallbackNormal = (normals != null && normals.Count > 0)
                    ? SafeNormalize(t.OfVector(normals[0]))
                    : new XYZ(0, 0, 1);

                for (int f = 0; f < facets.Count; f++)
                {
                    PolymeshFacet facet = facets[f];
                    XYZ p1 = t.OfPoint(points[facet.V1]);
                    XYZ p2 = t.OfPoint(points[facet.V2]);
                    XYZ p3 = t.OfPoint(points[facet.V3]);

                    XYZ n;
                    if (dist == DistributionOfNormals.OnEachFacet && normals != null && f < normals.Count)
                    {
                        n = SafeNormalize(t.OfVector(normals[f]));
                    }
                    else if (dist == DistributionOfNormals.OnePerFace)
                    {
                        n = fallbackNormal;
                    }
                    else
                    {
                        XYZ edge1 = p2 - p1;
                        XYZ edge2 = p3 - p1;
                        XYZ cross = flipWinding ? edge2.CrossProduct(edge1) : edge1.CrossProduct(edge2);
                        n = SafeNormalize(cross);
                    }

                    uint idx = (uint)(bucket.Positions.Count / 3);
                    if (flipWinding)
                    {
                        AddVertex(bucket, p1, n);
                        AddVertex(bucket, p3, n);
                        AddVertex(bucket, p2, n);
                    }
                    else
                    {
                        AddVertex(bucket, p1, n);
                        AddVertex(bucket, p2, n);
                        AddVertex(bucket, p3, n);
                    }
                    bucket.Indices.Add(idx);
                    bucket.Indices.Add(idx + 1);
                    bucket.Indices.Add(idx + 2);
                }
            }
        }

        private static void AddVertex(MaterialBucket bucket, XYZ revitPointFeet, XYZ revitNormal)
        {
            // Revit (+X east, +Y north, +Z up) feet -> glTF (+X east, +Y up, -Z north) meters
            bucket.Positions.Add((float)(revitPointFeet.X * FeetToMeters));
            bucket.Positions.Add((float)(revitPointFeet.Z * FeetToMeters));
            bucket.Positions.Add((float)(-revitPointFeet.Y * FeetToMeters));

            bucket.Normals.Add((float)revitNormal.X);
            bucket.Normals.Add((float)revitNormal.Z);
            bucket.Normals.Add((float)(-revitNormal.Y));
        }

        private static XYZ SafeNormalize(XYZ v)
        {
            double len = v.GetLength();
            return len > 1e-9 ? v / len : new XYZ(0, 0, 1);
        }

        private static float SrgbToLinear(float c)
        {
            return c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private int GetOrCreateBucket(string key, float[] baseColor, float roughness, bool isTransparent)
        {
            if (_materialIndexByKey.TryGetValue(key, out int existing))
            {
                return existing;
            }
            int idx = _buckets.Count;
            _buckets.Add(new MaterialBucket
            {
                BaseColorFactor = baseColor,
                RoughnessFactor = roughness,
                IsTransparent = isTransparent
            });
            _materialIndexByKey[key] = idx;
            return idx;
        }

        private PrototypeGlbExportStats WriteGlb(string outputGlbPath)
        {
            string? dir = Path.GetDirectoryName(outputGlbPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var nonEmptyBuckets = new List<MaterialBucket>();
            foreach (MaterialBucket b in _buckets)
            {
                if (b.Indices.Count > 0 && b.Positions.Count > 0)
                {
                    nonEmptyBuckets.Add(b);
                }
            }

            if (nonEmptyBuckets.Count == 0)
            {
                throw new InvalidOperationException("Selected View3D produced zero triangles during CustomExporter pass.");
            }

            var bufferViews = new List<object>();
            var accessors = new List<object>();
            var materials = new List<object>();
            var primitives = new List<object>();

            int totalTriangles = 0;
            int totalVertices = 0;

            using (var binStream = new MemoryStream())
            using (var binWriter = new BinaryWriter(binStream))
            {
                for (int i = 0; i < nonEmptyBuckets.Count; i++)
                {
                    MaterialBucket bucket = nonEmptyBuckets[i];
                    int vertCount = bucket.Positions.Count / 3;
                    totalVertices += vertCount;
                    totalTriangles += bucket.Indices.Count / 3;

                    // Compute POSITION min/max
                    float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                    float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
                    for (int p = 0; p < bucket.Positions.Count; p += 3)
                    {
                        float x = bucket.Positions[p];
                        float y = bucket.Positions[p + 1];
                        float z = bucket.Positions[p + 2];
                        if (x < minX) minX = x; if (x > maxX) maxX = x;
                        if (y < minY) minY = y; if (y > maxY) maxY = y;
                        if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
                    }

                    // 1. Positions
                    Pad4(binWriter, binStream);
                    int posOffset = (int)binStream.Position;
                    foreach (float f in bucket.Positions) binWriter.Write(f);
                    int posLength = (int)binStream.Position - posOffset;
                    int posViewIdx = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = posOffset, byteLength = posLength, target = 34962 });
                    int posAccIdx = accessors.Count;
                    accessors.Add(new
                    {
                        bufferView = posViewIdx,
                        componentType = 5126,
                        count = vertCount,
                        type = "VEC3",
                        min = new[] { minX, minY, minZ },
                        max = new[] { maxX, maxY, maxZ }
                    });

                    // 2. Normals
                    Pad4(binWriter, binStream);
                    int normOffset = (int)binStream.Position;
                    foreach (float f in bucket.Normals) binWriter.Write(f);
                    int normLength = (int)binStream.Position - normOffset;
                    int normViewIdx = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = normOffset, byteLength = normLength, target = 34962 });
                    int normAccIdx = accessors.Count;
                    accessors.Add(new
                    {
                        bufferView = normViewIdx,
                        componentType = 5126,
                        count = vertCount,
                        type = "VEC3"
                    });

                    // 3. Indices (UNSIGNED_INT 5125)
                    Pad4(binWriter, binStream);
                    int idxOffset = (int)binStream.Position;
                    foreach (uint idx in bucket.Indices) binWriter.Write(idx);
                    int idxLength = (int)binStream.Position - idxOffset;
                    int idxViewIdx = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = idxOffset, byteLength = idxLength, target = 34963 });
                    int idxAccIdx = accessors.Count;
                    accessors.Add(new
                    {
                        bufferView = idxViewIdx,
                        componentType = 5125,
                        count = bucket.Indices.Count,
                        type = "SCALAR"
                    });

                    int matIdx = materials.Count;
                    materials.Add(new
                    {
                        pbrMetallicRoughness = new
                        {
                            baseColorFactor = bucket.BaseColorFactor,
                            metallicFactor = 0.0f,
                            roughnessFactor = bucket.RoughnessFactor
                        },
                        alphaMode = bucket.IsTransparent ? "BLEND" : "OPAQUE",
                        doubleSided = true
                    });

                    primitives.Add(new
                    {
                        attributes = new { POSITION = posAccIdx, NORMAL = normAccIdx },
                        indices = idxAccIdx,
                        material = matIdx
                    });
                }

                Pad4(binWriter, binStream);
                byte[] binBytes = binStream.ToArray();

                var gltf = new
                {
                    asset = new { version = "2.0", generator = "Synthetic-Prototype-343" },
                    scene = 0,
                    scenes = new[] { new { nodes = new[] { 0 } } },
                    nodes = new[] { new { mesh = 0 } },
                    meshes = new[] { new { primitives } },
                    materials,
                    buffers = new[] { new { byteLength = binBytes.Length } },
                    bufferViews,
                    accessors
                };

                string jsonText = JsonConvert.SerializeObject(gltf, Formatting.None);
                byte[] jsonRaw = Encoding.UTF8.GetBytes(jsonText);
                int jsonPad = (4 - (jsonRaw.Length % 4)) % 4;
                int jsonChunkLength = jsonRaw.Length + jsonPad;

                uint totalLength = (uint)(12 + 8 + jsonChunkLength + 8 + binBytes.Length);

                using (var fs = new FileStream(outputGlbPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                using (var w = new BinaryWriter(fs))
                {
                    // GLB Header
                    w.Write(0x46546C67u); // "glTF"
                    w.Write(2u);
                    w.Write(totalLength);

                    // JSON Chunk
                    w.Write((uint)jsonChunkLength);
                    w.Write(0x4E4F534Au); // "JSON"
                    w.Write(jsonRaw);
                    for (int p = 0; p < jsonPad; p++) w.Write((byte)0x20);

                    // BIN Chunk
                    w.Write((uint)binBytes.Length);
                    w.Write(0x004E4942u); // "BIN\0"
                    w.Write(binBytes);
                }

                return new PrototypeGlbExportStats
                {
                    OutputPath = outputGlbPath,
                    TriangleCount = totalTriangles,
                    VertexCount = totalVertices,
                    MaterialCount = materials.Count,
                    FileBytes = totalLength
                };
            }
        }

        private static void Pad4(BinaryWriter writer, MemoryStream stream)
        {
            int pad = (4 - ((int)stream.Position % 4)) % 4;
            for (int i = 0; i < pad; i++) writer.Write((byte)0x00);
        }
    }
}
