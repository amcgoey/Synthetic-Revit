using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace Synthetic.Features.TilesViewer
{
    /// <summary>
    /// Pure glTF 2.0 binary (.glb) writer converting Revit world-space polymeshes into Y-up meter primitives.
    /// </summary>
    public sealed class GlbWriter
    {
        private const double FeetToMeters = 0.3048;
        private const uint GlbMagic = 0x46546C67u;
        private const uint GlbVersion = 2u;
        private const uint JsonChunkType = 0x4E4F534Au;
        private const uint BinChunkType = 0x004E4942u;
        private const int ArrayBufferTarget = 34962;
        private const int ElementArrayBufferTarget = 34963;
        private const int FloatComponentType = 5126;
        private const int UnsignedShortComponentType = 5123;
        private const int UnsignedIntComponentType = 5125;

        private sealed class MaterialBucket
        {
            public MaterialBucket(GlbMaterial material)
            {
                Material = material;
            }

            public GlbMaterial Material { get; }
            public List<float> Positions { get; } = new List<float>();
            public List<float> Normals { get; } = new List<float>();
            public List<uint> Indices { get; } = new List<uint>();
        }

        private readonly Dictionary<string, int> _bucketIndexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<MaterialBucket> _buckets = new List<MaterialBucket>();

        /// <summary>
        /// Appends a polymesh in Revit coordinates (feet) into the material-bucketed mesh buffer.
        /// </summary>
        public void AddPolymesh(
            IReadOnlyList<GlbVec3> points,
            IReadOnlyList<GlbTriangle> triangles,
            IReadOnlyList<GlbVec3>? normals,
            GlbNormalDistribution distributionOfNormals,
            GlbTransform worldTransform,
            GlbMaterial? material = null)
        {
            if (points == null || triangles == null || points.Count == 0 || triangles.Count == 0)
            {
                return;
            }

            MaterialBucket bucket = GetOrCreateBucket(material ?? GlbMaterial.DefaultFallback);
            bool flipWinding = worldTransform.Determinant < 0.0;

            if (distributionOfNormals == GlbNormalDistribution.AtEachPoint
                && normals != null
                && normals.Count == points.Count)
            {
                uint baseVertex = (uint)(bucket.Positions.Count / 3);
                for (int i = 0; i < points.Count; i++)
                {
                    GlbVec3 p = worldTransform.TransformPoint(points[i]);
                    GlbVec3 n = worldTransform.TransformNormal(normals[i]);
                    AddVertex(bucket, p, n);
                }

                for (int f = 0; f < triangles.Count; f++)
                {
                    GlbTriangle tri = triangles[f];
                    uint v1 = baseVertex + (uint)tri.V1;
                    uint v2 = baseVertex + (uint)tri.V2;
                    uint v3 = baseVertex + (uint)tri.V3;
                    AddTriangleIndices(bucket, v1, v2, v3, flipWinding);
                }

                return;
            }

            GlbVec3 fallbackNormal = normals != null && normals.Count > 0
                ? worldTransform.TransformNormal(normals[0])
                : new GlbVec3(0, 0, 1);

            for (int f = 0; f < triangles.Count; f++)
            {
                GlbTriangle tri = triangles[f];
                GlbVec3 p1 = worldTransform.TransformPoint(points[tri.V1]);
                GlbVec3 p2 = worldTransform.TransformPoint(points[tri.V2]);
                GlbVec3 p3 = worldTransform.TransformPoint(points[tri.V3]);

                GlbVec3 n;
                if (distributionOfNormals == GlbNormalDistribution.OnEachFacet
                    && normals != null
                    && f < normals.Count)
                {
                    n = worldTransform.TransformNormal(normals[f]);
                }
                else if (distributionOfNormals == GlbNormalDistribution.OnePerFace
                    && normals != null
                    && normals.Count > 0)
                {
                    n = fallbackNormal;
                }
                else
                {
                    GlbVec3 edge1 = p2 - p1;
                    GlbVec3 edge2 = p3 - p1;
                    GlbVec3 cross = flipWinding ? GlbVec3.Cross(edge2, edge1) : GlbVec3.Cross(edge1, edge2);
                    n = cross.NormalizeOrDefault(new GlbVec3(0, 0, 1));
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

        /// <summary>
        /// Builds the glTF 2.0 binary payload from all added polymeshes.
        /// </summary>
        public GlbExportResult Build()
        {
            var nonEmptyBuckets = new List<MaterialBucket>();
            for (int i = 0; i < _buckets.Count; i++)
            {
                MaterialBucket b = _buckets[i];
                if (b.Indices.Count > 0 && b.Positions.Count > 0)
                {
                    nonEmptyBuckets.Add(b);
                }
            }

            if (nonEmptyBuckets.Count == 0)
            {
                return GlbExportResult.EmptyGeometry();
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

                    ComputeMinMax(bucket.Positions, out float[] minPos, out float[] maxPos);

                    // 1. POSITION
                    Pad4(binWriter, binStream);
                    int posOffset = (int)binStream.Position;
                    for (int p = 0; p < bucket.Positions.Count; p++)
                    {
                        binWriter.Write(bucket.Positions[p]);
                    }
                    int posLength = (int)binStream.Position - posOffset;
                    int posViewIdx = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = posOffset, byteLength = posLength, target = ArrayBufferTarget });
                    int posAccIdx = accessors.Count;
                    accessors.Add(new
                    {
                        bufferView = posViewIdx,
                        componentType = FloatComponentType,
                        count = vertCount,
                        type = "VEC3",
                        min = minPos,
                        max = maxPos
                    });

                    // 2. NORMAL
                    Pad4(binWriter, binStream);
                    int normOffset = (int)binStream.Position;
                    for (int n = 0; n < bucket.Normals.Count; n++)
                    {
                        binWriter.Write(bucket.Normals[n]);
                    }
                    int normLength = (int)binStream.Position - normOffset;
                    int normViewIdx = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = normOffset, byteLength = normLength, target = ArrayBufferTarget });
                    int normAccIdx = accessors.Count;
                    accessors.Add(new
                    {
                        bufferView = normViewIdx,
                        componentType = FloatComponentType,
                        count = vertCount,
                        type = "VEC3"
                    });

                    // 3. INDICES (UNSIGNED_SHORT <= 65535, UNSIGNED_INT > 65535)
                    Pad4(binWriter, binStream);
                    int idxOffset = (int)binStream.Position;
                    bool useUnsignedInt = vertCount > ushort.MaxValue;
                    if (useUnsignedInt)
                    {
                        for (int k = 0; k < bucket.Indices.Count; k++)
                        {
                            binWriter.Write(bucket.Indices[k]);
                        }
                    }
                    else
                    {
                        for (int k = 0; k < bucket.Indices.Count; k++)
                        {
                            binWriter.Write((ushort)bucket.Indices[k]);
                        }
                    }
                    int idxLength = (int)binStream.Position - idxOffset;
                    int idxViewIdx = bufferViews.Count;
                    bufferViews.Add(new { buffer = 0, byteOffset = idxOffset, byteLength = idxLength, target = ElementArrayBufferTarget });
                    int idxAccIdx = accessors.Count;
                    accessors.Add(new
                    {
                        bufferView = idxViewIdx,
                        componentType = useUnsignedInt ? UnsignedIntComponentType : UnsignedShortComponentType,
                        count = bucket.Indices.Count,
                        type = "SCALAR"
                    });

                    GlbMaterial mat = bucket.Material;
                    int matIdx = materials.Count;
                    materials.Add(new
                    {
                        pbrMetallicRoughness = new
                        {
                            baseColorFactor = new[] { mat.BaseColorR, mat.BaseColorG, mat.BaseColorB, mat.BaseColorA },
                            metallicFactor = mat.MetallicFactor,
                            roughnessFactor = mat.RoughnessFactor
                        },
                        alphaMode = mat.AlphaMode,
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
                    asset = new { version = "2.0", generator = "Synthetic-TilesViewer" },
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

                using (var outStream = new MemoryStream((int)totalLength))
                using (var w = new BinaryWriter(outStream))
                {
                    w.Write(GlbMagic);
                    w.Write(GlbVersion);
                    w.Write(totalLength);

                    w.Write((uint)jsonChunkLength);
                    w.Write(JsonChunkType);
                    w.Write(jsonRaw);
                    for (int p = 0; p < jsonPad; p++)
                    {
                        w.Write((byte)0x20);
                    }

                    w.Write((uint)binBytes.Length);
                    w.Write(BinChunkType);
                    w.Write(binBytes);

                    return GlbExportResult.Succeeded(outStream.ToArray(), totalTriangles, totalVertices, materials.Count);
                }
            }
        }

        private MaterialBucket GetOrCreateBucket(GlbMaterial material)
        {
            if (!_bucketIndexByKey.TryGetValue(material.Key, out int idx))
            {
                idx = _buckets.Count;
                _buckets.Add(new MaterialBucket(material));
                _bucketIndexByKey[material.Key] = idx;
            }
            return _buckets[idx];
        }

        private static void AddVertex(MaterialBucket bucket, GlbVec3 revitPointFeet, GlbVec3 revitNormal)
        {
            // Convert Revit (+X east, +Y north, +Z up) feet -> glTF (+X east, +Y up, -Z north) meters via 0.3048 * Rx(-pi/2)
            bucket.Positions.Add((float)(revitPointFeet.X * FeetToMeters));
            bucket.Positions.Add((float)(revitPointFeet.Z * FeetToMeters));
            bucket.Positions.Add((float)(-revitPointFeet.Y * FeetToMeters));

            bucket.Normals.Add((float)revitNormal.X);
            bucket.Normals.Add((float)revitNormal.Z);
            bucket.Normals.Add((float)(-revitNormal.Y));
        }

        private static void AddTriangleIndices(MaterialBucket bucket, uint v1, uint v2, uint v3, bool flipWinding)
        {
            bucket.Indices.Add(v1);
            if (flipWinding)
            {
                bucket.Indices.Add(v3);
                bucket.Indices.Add(v2);
            }
            else
            {
                bucket.Indices.Add(v2);
                bucket.Indices.Add(v3);
            }
        }

        private static void ComputeMinMax(List<float> positions, out float[] minPos, out float[] maxPos)
        {
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int p = 0; p < positions.Count; p += 3)
            {
                float x = positions[p];
                float y = positions[p + 1];
                float z = positions[p + 2];
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                if (z < minZ) minZ = z;
                if (z > maxZ) maxZ = z;
            }
            minPos = new[] { minX, minY, minZ };
            maxPos = new[] { maxX, maxY, maxZ };
        }

        private static void Pad4(BinaryWriter writer, MemoryStream stream)
        {
            int pad = (4 - ((int)stream.Position % 4)) % 4;
            for (int i = 0; i < pad; i++)
            {
                writer.Write((byte)0x00);
            }
        }
    }
}
