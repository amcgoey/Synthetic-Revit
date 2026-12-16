using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.TilesViewer;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class GlbWriterTests
    {
        [Test]
        public void Build_WithNoTriangles_ReturnsEmptyGeometry()
        {
            var writer = new GlbWriter();

            GlbExportResult result = writer.Build();

            Assert.AreEqual(GlbExportStatus.EmptyGeometry, result.Status);
            Assert.IsNotNull(result.GlbBytes);
            Assert.AreEqual(0, result.GlbBytes.Length);
            Assert.AreEqual(0, result.TriangleCount);
            Assert.AreEqual(0, result.VertexCount);
            Assert.AreEqual(0, result.MaterialCount);
        }

        [Test]
        public void Build_SingleTriangle_EmitsConformantGlbInYupMeters()
        {
            var writer = new GlbWriter();
            var points = new[]
            {
                new GlbVec3(0.0, 0.0, 0.0),
                new GlbVec3(10.0, 0.0, 0.0),
                new GlbVec3(0.0, 10.0, 20.0)
            };
            var triangles = new[] { new GlbTriangle(0, 1, 2) };
            var normals = new[]
            {
                new GlbVec3(0.0, 0.0, 1.0),
                new GlbVec3(0.0, 0.0, 1.0),
                new GlbVec3(0.0, 0.0, 1.0)
            };

            writer.AddPolymesh(points, triangles, normals, GlbNormalDistribution.AtEachPoint, GlbTransform.Identity);
            GlbExportResult result = writer.Build();

            Assert.AreEqual(GlbExportStatus.Success, result.Status);
            Assert.AreEqual(1, result.TriangleCount);
            Assert.AreEqual(3, result.VertexCount);
            Assert.AreEqual(1, result.MaterialCount);

            ParsedGlb glb = ParseGlb(result.GlbBytes);
            Assert.AreEqual(0x46546C67u, glb.Magic);
            Assert.AreEqual(2u, glb.Version);
            Assert.AreEqual(result.GlbBytes.Length, (int)glb.TotalLength);
            Assert.AreEqual(0, glb.JsonChunkBytes.Length % 4);
            Assert.AreEqual(0, glb.BinChunkBytes.Length % 4);

            // Verify JSON padding bytes (if any) are 0x20
            string jsonTrimmed = glb.JsonText.TrimEnd(' ');
            int padCount = glb.JsonChunkBytes.Length - Encoding.UTF8.GetByteCount(jsonTrimmed);
            for (int i = glb.JsonChunkBytes.Length - padCount; i < glb.JsonChunkBytes.Length; i++)
            {
                Assert.AreEqual(0x20, glb.JsonChunkBytes[i]);
            }

            Assert.AreEqual("2.0", glb.Json["asset"]?["version"]?.Value<string>());
            JArray primitives = (JArray)glb.Json["meshes"]![0]!["primitives"]!;
            Assert.AreEqual(1, primitives.Count);

            int posAccIdx = primitives[0]["attributes"]!["POSITION"]!.Value<int>();
            int normAccIdx = primitives[0]["attributes"]!["NORMAL"]!.Value<int>();
            int idxAccIdx = primitives[0]["indices"]!.Value<int>();

            JObject posAcc = (JObject)glb.Json["accessors"]![posAccIdx]!;
            JObject normAcc = (JObject)glb.Json["accessors"]![normAccIdx]!;
            JObject idxAcc = (JObject)glb.Json["accessors"]![idxAccIdx]!;

            Assert.AreEqual(5126, posAcc["componentType"]!.Value<int>());
            Assert.AreEqual("VEC3", posAcc["type"]!.Value<string>());
            Assert.AreEqual(3, posAcc["count"]!.Value<int>());

            // Revit (10, 0, 0) ft -> (3.048, 0, 0) m; (0, 10, 20) ft -> (0, 6.096, -3.048) m
            JArray minArr = (JArray)posAcc["min"]!;
            JArray maxArr = (JArray)posAcc["max"]!;
            Assert.That(minArr[0].Value<float>(), Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(minArr[1].Value<float>(), Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(minArr[2].Value<float>(), Is.EqualTo(-3.048f).Within(1e-5f));
            Assert.That(maxArr[0].Value<float>(), Is.EqualTo(3.048f).Within(1e-5f));
            Assert.That(maxArr[1].Value<float>(), Is.EqualTo(6.096f).Within(1e-5f));
            Assert.That(maxArr[2].Value<float>(), Is.EqualTo(0.0f).Within(1e-5f));

            Assert.AreEqual(5126, normAcc["componentType"]!.Value<int>());
            Assert.AreEqual(5123, idxAcc["componentType"]!.Value<int>()); // UNSIGNED_SHORT for <= 65535 vertices
            Assert.AreEqual(3, idxAcc["count"]!.Value<int>());

            float[] positions = ReadVec3Floats(glb, posAccIdx);
            Assert.That(positions[6], Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(positions[7], Is.EqualTo(6.096f).Within(1e-5f));
            Assert.That(positions[8], Is.EqualTo(-3.048f).Within(1e-5f));

            float[] readNormals = ReadVec3Floats(glb, normAccIdx);
            // Revit +Z (0,0,1) -> glTF +Y (0,1,0)
            Assert.That(readNormals[0], Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(readNormals[1], Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(readNormals[2], Is.EqualTo(0.0f).Within(1e-5f));

            uint[] readIndices = ReadIndices(glb, idxAccIdx);
            CollectionAssert.AreEqual(new uint[] { 0, 1, 2 }, readIndices);
        }

        [Test]
        public void Build_NegativeDeterminantTransform_FlipsWindingAndAppliesInverseTransposeNormal()
        {
            var writer = new GlbWriter();
            var points = new[]
            {
                new GlbVec3(0.0, 0.0, 0.0),
                new GlbVec3(1.0, 0.0, 0.0),
                new GlbVec3(0.0, 1.0, 0.0)
            };
            var triangles = new[] { new GlbTriangle(0, 1, 2) };
            // Tilted normal in local space: (1, 0, 1) normalized
            double invSqrt2 = 1.0 / System.Math.Sqrt(2.0);
            var normals = new[]
            {
                new GlbVec3(invSqrt2, 0.0, invSqrt2),
                new GlbVec3(invSqrt2, 0.0, invSqrt2),
                new GlbVec3(invSqrt2, 0.0, invSqrt2)
            };

            // Link transform translates (+10, 0, 0); Instance transform mirrors X and scales X by -2 (det = -2 < 0)
            var linkTransform = new GlbTransform(
                1, 0, 0, 10,
                0, 1, 0, 0,
                0, 0, 1, 0);
            var instanceTransform = new GlbTransform(
                -2, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 1, 0);
            GlbTransform world = linkTransform.Multiply(instanceTransform);

            writer.AddPolymesh(points, triangles, normals, GlbNormalDistribution.AtEachPoint, world);
            GlbExportResult result = writer.Build();
            ParsedGlb glb = ParseGlb(result.GlbBytes);

            JObject prim = (JObject)glb.Json["meshes"]![0]!["primitives"]![0]!;
            int posAccIdx = prim["attributes"]!["POSITION"]!.Value<int>();
            int normAccIdx = prim["attributes"]!["NORMAL"]!.Value<int>();
            int idxAccIdx = prim["indices"]!.Value<int>();

            // Winding flipped: (0, 2, 1) instead of (0, 1, 2)
            CollectionAssert.AreEqual(new uint[] { 0, 2, 1 }, ReadIndices(glb, idxAccIdx));

            // Point (1, 0, 0) -> instance (-2, 0, 0) -> link (8, 0, 0) ft -> (8 * 0.3048, 0, 0) m
            float[] positions = ReadVec3Floats(glb, posAccIdx);
            Assert.That(positions[3], Is.EqualTo(8.0f * 0.3048f).Within(1e-5f));

            // Inverse-transpose of diag(-2, 1, 1) is diag(-0.5, 1, 1).
            // Applied to (1, 0, 1)/sqrt(2) -> (-0.5, 0, 1) normalized = (-1/sqrt(5), 0, 2/sqrt(5)) in Revit -> (-1/sqrt(5), 2/sqrt(5), 0) in glTF
            float[] readNormals = ReadVec3Floats(glb, normAccIdx);
            float expectedNx = (float)(-1.0 / System.Math.Sqrt(5.0));
            float expectedNy = (float)(2.0 / System.Math.Sqrt(5.0));
            Assert.That(readNormals[0], Is.EqualTo(expectedNx).Within(1e-5f));
            Assert.That(readNormals[1], Is.EqualTo(expectedNy).Within(1e-5f));
            Assert.That(readNormals[2], Is.EqualTo(0.0f).Within(1e-5f));
        }

        [Test]
        public void Build_OnEachFacetAndOnePerFace_ExpandsFacetNormalsCorrectly()
        {
            var writer = new GlbWriter();
            var points = new[]
            {
                new GlbVec3(0, 0, 0),
                new GlbVec3(1, 0, 0),
                new GlbVec3(1, 1, 0),
                new GlbVec3(0, 1, 0)
            };
            var triangles = new[]
            {
                new GlbTriangle(0, 1, 2),
                new GlbTriangle(0, 2, 3)
            };

            // OnEachFacet: 2 distinct facet normals
            var facetNormals = new[]
            {
                new GlbVec3(1, 0, 0),
                new GlbVec3(0, 0, 1)
            };
            writer.AddPolymesh(points, triangles, facetNormals, GlbNormalDistribution.OnEachFacet, GlbTransform.Identity);

            // OnePerFace: 1 shared normal
            var faceNormals = new[] { new GlbVec3(0, 1, 0) };
            writer.AddPolymesh(points, triangles, faceNormals, GlbNormalDistribution.OnePerFace, GlbTransform.Identity);

            GlbExportResult result = writer.Build();
            Assert.AreEqual(GlbExportStatus.Success, result.Status);
            Assert.AreEqual(4, result.TriangleCount);
            Assert.AreEqual(12, result.VertexCount); // 2 + 2 triangles * 3 expanded vertices each

            ParsedGlb glb = ParseGlb(result.GlbBytes);
            int normAccIdx = glb.Json["meshes"]![0]!["primitives"]![0]!["attributes"]!["NORMAL"]!.Value<int>();
            float[] normals = ReadVec3Floats(glb, normAccIdx);

            // Triangle 0 (OnEachFacet): Revit (1,0,0) -> glTF (1,0,0)
            Assert.That(normals[0], Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(normals[1], Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(normals[2], Is.EqualTo(0.0f).Within(1e-5f));

            // Triangle 1 (OnEachFacet): Revit (0,0,1) -> glTF (0,1,0)
            Assert.That(normals[9], Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(normals[10], Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(normals[11], Is.EqualTo(0.0f).Within(1e-5f));

            // Triangle 2 (OnePerFace): Revit (0,1,0) -> glTF (0,0,-1)
            Assert.That(normals[18], Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(normals[19], Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(normals[20], Is.EqualTo(-1.0f).Within(1e-5f));
        }

        [Test]
        public void Build_BucketsByMaterialAndWidensIndicesAbove65535()
        {
            var writer = new GlbWriter();
            var extractor = new ShadedRevitMaterialExtractor();

            GlbMaterial fallback = extractor.Extract(new RevitMaterialSample(0, false, 0, 0, 0, 0.0, 0));
            Assert.That(fallback.BaseColorR, Is.EqualTo(0.78f).Within(1e-5f));
            Assert.That(fallback.BaseColorG, Is.EqualTo(0.78f).Within(1e-5f));
            Assert.That(fallback.BaseColorB, Is.EqualTo(0.78f).Within(1e-5f));
            Assert.That(fallback.BaseColorA, Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(fallback.MetallicFactor, Is.EqualTo(0.0f).Within(1e-5f));
            Assert.That(fallback.RoughnessFactor, Is.EqualTo(0.85f).Within(1e-5f));
            Assert.AreEqual("OPAQUE", fallback.AlphaMode);

            GlbMaterial glass = extractor.Extract(new RevitMaterialSample(42, true, 128, 200, 255, 0.5, 90));
            Assert.AreEqual("BLEND", glass.AlphaMode);

            // Bucket 1 (fallback): 65538 vertices (> 65535) to trigger UNSIGNED_INT (5125)
            const int largeVertCount = 65538;
            var largePoints = new GlbVec3[largeVertCount];
            var largeNormals = new GlbVec3[largeVertCount];
            for (int i = 0; i < largeVertCount; i++)
            {
                largePoints[i] = new GlbVec3(i * 0.01, 0, 0);
                largeNormals[i] = new GlbVec3(0, 0, 1);
            }
            var largeTris = new[] { new GlbTriangle(0, 1, 65537) };
            writer.AddPolymesh(largePoints, largeTris, largeNormals, GlbNormalDistribution.AtEachPoint, GlbTransform.Identity, fallback);

            // Bucket 2 (glass): 3 vertices (<= 65535) -> UNSIGNED_SHORT (5123)
            var smallPoints = new[] { new GlbVec3(0, 0, 0), new GlbVec3(1, 0, 0), new GlbVec3(0, 1, 0) };
            var smallNormals = new[] { new GlbVec3(0, 0, 1), new GlbVec3(0, 0, 1), new GlbVec3(0, 0, 1) };
            var smallTris = new[] { new GlbTriangle(0, 1, 2) };
            writer.AddPolymesh(smallPoints, smallTris, smallNormals, GlbNormalDistribution.AtEachPoint, GlbTransform.Identity, glass);

            GlbExportResult result = writer.Build();
            Assert.AreEqual(GlbExportStatus.Success, result.Status);
            Assert.AreEqual(2, result.MaterialCount);

            ParsedGlb glb = ParseGlb(result.GlbBytes);
            JArray primitives = (JArray)glb.Json["meshes"]![0]!["primitives"]!;
            Assert.AreEqual(2, primitives.Count);

            int largeIdxAcc = primitives[0]["indices"]!.Value<int>();
            int smallIdxAcc = primitives[1]["indices"]!.Value<int>();
            Assert.AreEqual(5125, glb.Json["accessors"]![largeIdxAcc]!["componentType"]!.Value<int>());
            Assert.AreEqual(5123, glb.Json["accessors"]![smallIdxAcc]!["componentType"]!.Value<int>());

            uint[] largeIndices = ReadIndices(glb, largeIdxAcc);
            CollectionAssert.AreEqual(new uint[] { 0u, 1u, 65537u }, largeIndices);
        }

        private sealed class ParsedGlb
        {
            public uint Magic { get; set; }
            public uint Version { get; set; }
            public uint TotalLength { get; set; }
            public byte[] JsonChunkBytes { get; set; } = Array.Empty<byte>();
            public byte[] BinChunkBytes { get; set; } = Array.Empty<byte>();
            public string JsonText { get; set; } = string.Empty;
            public JObject Json { get; set; } = new JObject();
        }

        private static ParsedGlb ParseGlb(byte[] bytes)
        {
            using (var ms = new MemoryStream(bytes))
            using (var br = new BinaryReader(ms))
            {
                uint magic = br.ReadUInt32();
                uint version = br.ReadUInt32();
                uint totalLength = br.ReadUInt32();

                uint jsonLen = br.ReadUInt32();
                uint jsonType = br.ReadUInt32();
                Assert.AreEqual(0x4E4F534Au, jsonType);
                byte[] jsonBytes = br.ReadBytes((int)jsonLen);

                uint binLen = br.ReadUInt32();
                uint binType = br.ReadUInt32();
                Assert.AreEqual(0x004E4942u, binType);
                byte[] binBytes = br.ReadBytes((int)binLen);

                string jsonText = Encoding.UTF8.GetString(jsonBytes);
                return new ParsedGlb
                {
                    Magic = magic,
                    Version = version,
                    TotalLength = totalLength,
                    JsonChunkBytes = jsonBytes,
                    BinChunkBytes = binBytes,
                    JsonText = jsonText,
                    Json = JObject.Parse(jsonText)
                };
            }
        }

        private static float[] ReadVec3Floats(ParsedGlb glb, int accessorIndex)
        {
            JObject acc = (JObject)glb.Json["accessors"]![accessorIndex]!;
            int bvIdx = acc["bufferView"]!.Value<int>();
            int count = acc["count"]!.Value<int>();
            JObject bv = (JObject)glb.Json["bufferViews"]![bvIdx]!;
            int offset = bv["byteOffset"]?.Value<int>() ?? 0;
            var result = new float[count * 3];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = BitConverter.ToSingle(glb.BinChunkBytes, offset + i * 4);
            }
            return result;
        }

        private static uint[] ReadIndices(ParsedGlb glb, int accessorIndex)
        {
            JObject acc = (JObject)glb.Json["accessors"]![accessorIndex]!;
            int bvIdx = acc["bufferView"]!.Value<int>();
            int count = acc["count"]!.Value<int>();
            int componentType = acc["componentType"]!.Value<int>();
            JObject bv = (JObject)glb.Json["bufferViews"]![bvIdx]!;
            int offset = bv["byteOffset"]?.Value<int>() ?? 0;
            var result = new uint[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = componentType == 5123
                    ? BitConverter.ToUInt16(glb.BinChunkBytes, offset + i * 2)
                    : BitConverter.ToUInt32(glb.BinChunkBytes, offset + i * 4);
            }
            return result;
        }
    }
}
