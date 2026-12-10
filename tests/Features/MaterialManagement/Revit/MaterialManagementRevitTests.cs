using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Visual;
using NUnit.Framework;
using Synthetic.Features.MaterialManagement.Commands;
using Synthetic.Features.MaterialManagement.Utilities;
using Synthetic.Platform.IO;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.MaterialManagement
{
    [TestFixture]
    [RevitAdapterTest]
    public class MaterialManagementRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ReplaceBitmapPaths_MultipleMaterials_AccumulatesAcrossAllMaterials()
        {
            WithTempTextureDirectories((sourceFiles, searchDir, searchFiles) =>
            {
                string srcBrick = sourceFiles["brick wall.png"];
                string srcWood = sourceFiles["wood grain.png"];
                string srcMissing = sourceFiles["missing.png"];
                string dstBrick = searchFiles["brick wall.png"];
                string dstWood = searchFiles["wood grain.png"];
                var searchPaths = new SearchPaths(new List<string> { searchDir });

                WithRolledBackDocument(doc =>
                {
                    Material mat1 = null!;
                    Material mat2 = null!;

                    doc.ExecuteTransaction("Setup Two Materials", FailurePipelines.ObserveOnly(), () =>
                    {
                        mat1 = CreateMaterialWithBitmaps(doc, "Repath_Mat1", "Repath_Asset1", srcBrick);
                        mat2 = CreateMaterialWithBitmaps(doc, "Repath_Mat2", "Repath_Asset2", srcWood, srcMissing);
                    });

                    Dictionary<string, object>? results = null;
                    doc.ExecuteTransaction("Repath Multiple Materials", FailurePipelines.ObserveOnly(), () =>
                    {
                        results = MaterialUtil.ReplaceBitmapPaths(
                            new List<Material> { mat1, mat2 },
                            searchPaths,
                            ReplaceRelativePaths: false,
                            RunTest: false);
                    });

                    Assert.IsNotNull(results);
                    var replaced = (List<string>)results!["Paths Replaced"];
                    var notReplaced = (List<string>)results["Paths NOT Replaced"];

                    CollectionAssert.AreEquivalent(new[] { dstBrick, dstWood }, replaced);
                    CollectionAssert.AreEqual(new[] { srcMissing }, notReplaced);

                    Dictionary<string, string> mat1Paths = ReadDirectBitmapPathsByProperty(mat1);
                    Dictionary<string, string> mat2Paths = ReadDirectBitmapPathsByProperty(mat2);
                    Assert.AreEqual(dstBrick, mat1Paths[Generic.GenericDiffuse]);
                    Assert.AreEqual(dstWood, mat2Paths[Generic.GenericDiffuse]);
                    Assert.AreEqual(srcMissing, mat2Paths[Generic.GenericBumpMap]);
                });
            });
        }

        [Test]
        public void ReplaceBitmapPaths_RunTestTrue_PredictsResultsWithoutMutatingAssets()
        {
            WithTempTextureDirectories((sourceFiles, searchDir, searchFiles) =>
            {
                string srcBrick = sourceFiles["brick wall.png"];
                string srcMissing = sourceFiles["missing.png"];
                string dstBrick = searchFiles["brick wall.png"];
                var searchPaths = new SearchPaths(new List<string> { searchDir });

                WithRolledBackDocument(doc =>
                {
                    Material mat = null!;

                    doc.ExecuteTransaction("Setup DryRun Material", FailurePipelines.ObserveOnly(), () =>
                    {
                        mat = CreateMaterialWithBitmaps(doc, "DryRun_Mat", "DryRun_Asset", srcBrick, srcMissing);
                    });

                    // Run outside any active Transaction to verify RunTest: true does not open AppearanceAssetEditScope.
                    Dictionary<string, object> results = MaterialUtil.ReplaceBitmapPaths(
                        new List<Material> { mat },
                        searchPaths,
                        ReplaceRelativePaths: true,
                        RunTest: true);

                    var replaced = (List<string>)results["Paths Replaced"];
                    var notReplaced = (List<string>)results["Paths NOT Replaced"];

                    CollectionAssert.AreEqual(new[] { dstBrick }, replaced);
                    CollectionAssert.AreEqual(new[] { srcMissing }, notReplaced);

                    // Underlying asset remains unmutated.
                    Dictionary<string, string> matPaths = ReadDirectBitmapPathsByProperty(mat);
                    Assert.AreEqual(srcBrick, matPaths[Generic.GenericDiffuse]);
                    Assert.AreEqual(srcMissing, matPaths[Generic.GenericBumpMap]);
                });
            });
        }

        [Test]
        public void ReplaceBitmapPaths_MultipleProperties_ResetsStateAndPreventsPathBleed()
        {
            WithTempTextureDirectories((sourceFiles, searchDir, searchFiles) =>
            {
                string srcBrick = sourceFiles["brick wall.png"];
                string srcUnmatched = sourceFiles["unmatched.png"];
                string dstBrick = searchFiles["brick wall.png"];
                var searchPaths = new SearchPaths(new List<string> { searchDir });

                WithRolledBackDocument(doc =>
                {
                    Material mat = null!;

                    doc.ExecuteTransaction("Setup Bleed Test Material", FailurePipelines.ObserveOnly(), () =>
                    {
                        mat = CreateMaterialWithBitmaps(
                            doc,
                            "Bleed_Mat",
                            "Bleed_Asset",
                            srcBrick,
                            srcUnmatched);
                    });

                    Dictionary<string, object>? results = null;
                    doc.ExecuteTransaction("Repath Two Properties", FailurePipelines.ObserveOnly(), () =>
                    {
                        results = MaterialUtil.ReplaceBitmapPaths(
                            new List<Material> { mat },
                            searchPaths,
                            ReplaceRelativePaths: false,
                            RunTest: false);
                    });

                    Assert.IsNotNull(results);
                    var replaced = (List<string>)results!["Paths Replaced"];
                    var notReplaced = (List<string>)results["Paths NOT Replaced"];

                    CollectionAssert.AreEqual(new[] { dstBrick }, replaced);
                    CollectionAssert.AreEqual(new[] { srcUnmatched }, notReplaced);

                    // Second property must remain unchanged and NOT inherit dstBrick from property 1.
                    Dictionary<string, string> matPaths = ReadDirectBitmapPathsByProperty(mat);
                    Assert.AreEqual(dstBrick, matPaths[Generic.GenericDiffuse]);
                    Assert.AreEqual(srcUnmatched, matPaths[Generic.GenericBumpMap]);
                });
            });
        }

        [Test]
        public void ReplaceBitmapPaths_SharedAppearanceAsset_DeduplicatesProcessing()
        {
            WithTempTextureDirectories((sourceFiles, searchDir, searchFiles) =>
            {
                string srcBrick = sourceFiles["brick wall.png"];
                string dstBrick = searchFiles["brick wall.png"];
                var searchPaths = new SearchPaths(new List<string> { searchDir });

                WithRolledBackDocument(doc =>
                {
                    Material mat1 = null!;
                    Material mat2 = null!;

                    doc.ExecuteTransaction("Setup Shared Asset Materials", FailurePipelines.ObserveOnly(), () =>
                    {
                        mat1 = CreateMaterialWithBitmaps(doc, "Shared_Mat1", "Shared_Asset", srcBrick);
                        ElementId mat2Id = Material.Create(doc, "Shared_Mat2");
                        mat2 = (Material)doc.GetElement(mat2Id);
                        mat2.AppearanceAssetId = mat1.AppearanceAssetId;
                    });

                    Dictionary<string, object>? results = null;
                    doc.ExecuteTransaction("Repath Shared Asset", FailurePipelines.ObserveOnly(), () =>
                    {
                        results = MaterialUtil.ReplaceBitmapPaths(
                            new List<Material> { mat1, mat2 },
                            searchPaths,
                            ReplaceRelativePaths: false,
                            RunTest: false);
                    });

                    Assert.IsNotNull(results);
                    var replaced = (List<string>)results!["Paths Replaced"];
                    var notReplaced = (List<string>)results["Paths NOT Replaced"];

                    CollectionAssert.AreEqual(new[] { dstBrick }, replaced, "Shared appearance asset must be processed once.");
                    CollectionAssert.IsEmpty(notReplaced, "Already-updated shared asset must not produce spurious Paths NOT Replaced entries.");
                });
            });
        }

        [Test]
        public void ReplaceBitmapPaths_InvalidValueInLiveMode_RoutesToPathsNotReplaced()
        {
            WithTempTextureDirectories((sourceFiles, searchDir, _) =>
            {
                string srcBrick = sourceFiles["brick wall.png"];
                var searchPaths = new SearchPaths(new List<string> { searchDir });

                WithRolledBackDocument(doc =>
                {
                    Material mat = null!;
                    string invalidCandidate = new string('x', 5000);

                    doc.ExecuteTransaction("Setup Material for IsValidValue Rejection", FailurePipelines.ObserveOnly(), () =>
                    {
                        mat = CreateMaterialWithBitmaps(doc, "InvalidCandidate_Mat", "InvalidCandidate_Asset", srcBrick);
                    });

                    Dictionary<string, object>? results = null;
                    doc.ExecuteTransaction("Attempt Invalid Candidate Replacement", FailurePipelines.ObserveOnly(), () =>
                    {
                        results = MaterialUtil.ReplaceBitmapPaths(
                            new List<Material> { mat },
                            searchPaths,
                            ReplaceRelativePaths: false,
                            RunTest: false,
                            resolver: (raw, _, __) => new BitmapPathResolution(
                                BitmapPathResolutionStatus.CandidateFound,
                                raw ?? string.Empty,
                                invalidCandidate));
                    });

                    Assert.IsNotNull(results);
                    var replaced = (List<string>)results!["Paths Replaced"];
                    var notReplaced = (List<string>)results["Paths NOT Replaced"];

                    CollectionAssert.IsEmpty(replaced);
                    CollectionAssert.AreEqual(new[] { srcBrick }, notReplaced);
                    CollectionAssert.AreEqual(new[] { srcBrick }, ReadDirectBitmapPaths(mat));
                });
            });
        }

        [Test]
        public void ReplaceBitmapPaths_NullEmptyAndSkippedEmptyInputs_ReturnsEmptyOrSkipsCleanly()
        {
            WithTempTextureDirectories((_, searchDir, __) =>
            {
                var searchPaths = new SearchPaths(new List<string> { searchDir });

                Dictionary<string, object> nullListResult = MaterialUtil.ReplaceBitmapPaths(null!, searchPaths, true, true);
                CollectionAssert.IsEmpty((List<string>)nullListResult["Paths Replaced"]);
                CollectionAssert.IsEmpty((List<string>)nullListResult["Paths NOT Replaced"]);

                Dictionary<string, object> emptyListResult = MaterialUtil.ReplaceBitmapPaths(new List<Material>(), searchPaths, true, true);
                CollectionAssert.IsEmpty((List<string>)emptyListResult["Paths Replaced"]);
                CollectionAssert.IsEmpty((List<string>)emptyListResult["Paths NOT Replaced"]);

                WithRolledBackDocument(doc =>
                {
                    Material matNoAsset = null!;
                    Material matEmptyBitmap = null!;

                    doc.ExecuteTransaction("Setup Empty Material Cases", FailurePipelines.ObserveOnly(), () =>
                    {
                        ElementId matNoAssetId = Material.Create(doc, "NoAsset_Mat");
                        matNoAsset = (Material)doc.GetElement(matNoAssetId);
                        matEmptyBitmap = CreateMaterialWithBitmaps(doc, "EmptyBitmap_Mat", "EmptyBitmap_Asset", string.Empty);
                    });

                    Dictionary<string, object> nullSearchResult = MaterialUtil.ReplaceBitmapPaths(
                        new List<Material> { matEmptyBitmap },
                        null!,
                        true,
                        true);
                    CollectionAssert.IsEmpty((List<string>)nullSearchResult["Paths Replaced"]);
                    CollectionAssert.IsEmpty((List<string>)nullSearchResult["Paths NOT Replaced"]);

                    Dictionary<string, object> dryResult = MaterialUtil.ReplaceBitmapPaths(
                        new List<Material> { matNoAsset, matEmptyBitmap },
                        searchPaths,
                        ReplaceRelativePaths: true,
                        RunTest: true);

                    CollectionAssert.IsEmpty((List<string>)dryResult["Paths Replaced"]);
                    CollectionAssert.IsEmpty((List<string>)dryResult["Paths NOT Replaced"]);
                });
            });
        }

        [Test]
        public void ReplaceBitmapPaths_ExceptionMidEditScope_CancelsScopeAndLeavesAssetUnmodified()
        {
            WithTempTextureDirectories((sourceFiles, searchDir, searchFiles) =>
            {
                string srcBrick = sourceFiles["brick wall.png"];
                string srcWood = sourceFiles["wood grain.png"];
                string dstBrick = searchFiles["brick wall.png"];
                string dstWood = searchFiles["wood grain.png"];
                var searchPaths = new SearchPaths(new List<string> { searchDir });

                WithRolledBackDocument(doc =>
                {
                    Material mat = null!;

                    doc.ExecuteTransaction("Setup Exception Rollback Material", FailurePipelines.ObserveOnly(), () =>
                    {
                        mat = CreateMaterialWithBitmaps(doc, "Rollback_Mat", "Rollback_Asset", srcBrick, srcWood);
                    });

                    int callCount = 0;
                    Assert.Throws<InvalidOperationException>(() =>
                    {
                        doc.ExecuteTransaction("Attempt Repath Failing Mid-Scope", FailurePipelines.ObserveOnly(), () =>
                        {
                            MaterialUtil.ReplaceBitmapPaths(
                                new List<Material> { mat },
                                searchPaths,
                                ReplaceRelativePaths: false,
                                RunTest: false,
                                resolver: (raw, _, __) =>
                                {
                                    callCount++;
                                    if (callCount == 1)
                                    {
                                        return new BitmapPathResolution(
                                            BitmapPathResolutionStatus.CandidateFound,
                                            raw ?? string.Empty,
                                            dstBrick);
                                    }

                                    throw new InvalidOperationException("Simulated failure mid-edit scope.");
                                });
                        });
                    });

                    Assert.IsFalse(doc.IsModifiable, "Transaction must be rolled back after mid-scope exception.");
                    Dictionary<string, string> revertedPaths = ReadDirectBitmapPathsByProperty(mat);
                    Assert.AreEqual(srcBrick, revertedPaths[Generic.GenericDiffuse], "Cancelled AppearanceAssetEditScope must leave diffuse unmodified.");
                    Assert.AreEqual(srcWood, revertedPaths[Generic.GenericBumpMap], "Cancelled AppearanceAssetEditScope must leave bump unmodified.");

                    // Subsequent live edit scope on the same asset must succeed cleanly.
                    Dictionary<string, object>? followUpResults = null;
                    doc.ExecuteTransaction("Subsequent Repath After Cancelled Scope", FailurePipelines.ObserveOnly(), () =>
                    {
                        followUpResults = MaterialUtil.ReplaceBitmapPaths(
                            new List<Material> { mat },
                            searchPaths,
                            ReplaceRelativePaths: false,
                            RunTest: false);
                    });

                    Assert.IsNotNull(followUpResults);
                    var replaced = (List<string>)followUpResults!["Paths Replaced"];
                    CollectionAssert.AreEquivalent(new[] { dstBrick, dstWood }, replaced);
                });
            });
        }

        [Test]
        public void PaintElements_ExecutePaintBatch_MixedValidAndInvalidElements_CommitsValidAndReportsFailures()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);
                ElementId materialId = ElementId.InvalidElementId;
                Wall wall1 = null!;
                Wall wall2 = null!;

                doc.ExecuteTransaction("Setup Mixed Paint Batch", FailurePipelines.ObserveOnly(), () =>
                {
                    materialId = Material.Create(doc, "MixedBatch_Mat");
                    wall1 = Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                    wall2 = Wall.Create(doc, Line.CreateBound(new XYZ(0, 10, 0), new XYZ(10, 10, 0)), level.Id, false);
                });

                PaintElementsBatchOutcome outcome = PaintElements.ExecutePaintBatch(
                    doc,
                    new[] { wall1.Id, level.Id, wall2.Id, wall1.Id },
                    materialId,
                    "MixedBatch_Mat",
                    paintElement: (elem, matId) =>
                    {
                        if (elem.Id == wall2.Id)
                        {
                            List<Face> wall2Faces = GetDirectFaces(wall2);
                            Assert.Greater(wall2Faces.Count, 0);
                            doc.Paint(wall2.Id, wall2Faces[0], matId);
                            throw new ArgumentException("Simulated non-paintable face.");
                        }

                        return ElementUtil.PaintElementFaces(elem, matId);
                    });

                Assert.IsTrue(outcome.BatchCommitted);
                Assert.AreEqual(3, outcome.TotalRequestedCount, "Duplicate IDs must be deduplicated.");
                Assert.AreEqual(1, outcome.PaintedCount);
                Assert.AreEqual(2, outcome.FailedCount);
                CollectionAssert.AreEqual(new[] { wall1.Id }, outcome.PaintedElementIds);

                foreach (Face face in GetDirectFaces(wall1))
                {
                    Assert.IsTrue(doc.IsPainted(wall1.Id, face));
                    Assert.AreEqual(materialId, doc.GetPaintedMaterial(wall1.Id, face));
                }

                foreach (Face face in GetDirectFaces(wall2))
                {
                    Assert.IsFalse(doc.IsPainted(wall2.Id, face), "Failed element's partial face paint must roll back.");
                }

                CollectionAssert.AreEquivalent(
                    new[] { level.Id, wall2.Id },
                    outcome.Failures.Select(f => f.ElementId).ToArray());
                PaintElementFailure levelFailure = outcome.Failures.First(f => f.ElementId == level.Id);
                Assert.AreEqual("No directly paintable faces found.", levelFailure.ErrorMessage);
                PaintElementFailure wall2Failure = outcome.Failures.First(f => f.ElementId == wall2.Id);
                Assert.AreEqual("Simulated non-paintable face.", wall2Failure.ErrorMessage);
                Assert.IsFalse(doc.IsModifiable);
            });
        }

        [Test]
        public void PaintElements_ExecutePaintBatch_AllInvalidElements_RollsBackBatchGroupAndReportsFailures()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);
                ElementId materialId = ElementId.InvalidElementId;
                Wall wall2 = null!;

                doc.ExecuteTransaction("Setup All-Invalid Paint Batch", FailurePipelines.ObserveOnly(), () =>
                {
                    materialId = Material.Create(doc, "AllInvalidBatch_Mat");
                    wall2 = Wall.Create(doc, Line.CreateBound(new XYZ(0, 10, 0), new XYZ(10, 10, 0)), level.Id, false);
                });

                PaintElementsBatchOutcome outcome = PaintElements.ExecutePaintBatch(
                    doc,
                    new[] { level.Id, wall2.Id },
                    materialId,
                    "AllInvalidBatch_Mat",
                    paintElement: (elem, matId) =>
                    {
                        if (elem.Id == wall2.Id)
                        {
                            List<Face> wall2Faces = GetDirectFaces(wall2);
                            Assert.Greater(wall2Faces.Count, 0);
                            doc.Paint(wall2.Id, wall2Faces[0], matId);
                            throw new ArgumentException("Simulated non-paintable face.");
                        }

                        return ElementUtil.PaintElementFaces(elem, matId);
                    });

                Assert.IsFalse(outcome.BatchCommitted);
                Assert.AreEqual(2, outcome.TotalRequestedCount);
                Assert.AreEqual(0, outcome.PaintedCount);
                Assert.AreEqual(2, outcome.FailedCount);
                Assert.IsFalse(doc.IsModifiable);

                foreach (Face face in GetDirectFaces(wall2))
                {
                    Assert.IsFalse(doc.IsPainted(wall2.Id, face), "Failed element's partial face paint must roll back.");
                }

                string totalFailureMessage = outcome.BuildTotalFailureMessage();
                StringAssert.Contains(level.Name, totalFailureMessage);
                StringAssert.Contains(wall2.Id.ToString(), totalFailureMessage);
                StringAssert.Contains("Simulated non-paintable face.", totalFailureMessage);
            });
        }

        [Test]
        public void PaintElementsBatchOutcome_Formatting_TruncatesAt15And20Failures()
        {
            var failures16 = CreateSyntheticFailures(16);
            var outcome16 = new PaintElementsBatchOutcome(
                paintedElementIds: new[] { CreateElementId(999) },
                failures: failures16,
                totalRequestedCount: 17,
                batchCommitted: true);

            string mainContent = outcome16.BuildPartialFailureMainContent(15);
            string fullDetails = outcome16.BuildFullFailureDetails();

            StringAssert.Contains("Element 15 (Id: 15): Failure 15", mainContent);
            StringAssert.DoesNotContain("Element 16 (Id: 16): Failure 16", mainContent);
            StringAssert.Contains("... and 1 more failure(s).", mainContent);
            StringAssert.Contains("Element 16 (Id: 16): Failure 16", fullDetails);

            var failures21 = CreateSyntheticFailures(21);
            var outcome21 = new PaintElementsBatchOutcome(
                paintedElementIds: null,
                failures: failures21,
                totalRequestedCount: 21,
                batchCommitted: false);

            string totalMessage = outcome21.BuildTotalFailureMessage(20);
            StringAssert.Contains("Element 20 (Id: 20): Failure 20", totalMessage);
            StringAssert.DoesNotContain("Element 21 (Id: 21): Failure 21", totalMessage);
            StringAssert.Contains("... and 1 more failure(s).", totalMessage);
        }

        private Material CreateMaterialWithBitmaps(
            Document doc,
            string materialName,
            string assetName,
            params string[] initialBitmapPaths)
        {
            Asset? genericLibAsset = doc.Application.GetAssets(AssetType.Appearance)
                .FirstOrDefault(a =>
                    a.FindByName(Generic.GenericDiffuse) != null &&
                    a.FindByName(Generic.GenericBumpMap) != null)
                ?? doc.Application.GetAssets(AssetType.Appearance)
                    .FirstOrDefault(a => a.FindByName(Generic.GenericDiffuse) != null);
            Assert.IsNotNull(genericLibAsset, "Expected a Generic library appearance asset with connectable bitmap properties.");

            AppearanceAssetElement assetElem = AppearanceAssetElement.Create(doc, assetName, genericLibAsset);

            ElementId materialId = Material.Create(doc, materialName);
            Material material = (Material)doc.GetElement(materialId);
            material.AppearanceAssetId = assetElem.Id;

            if (initialBitmapPaths.Length > 0)
            {
                int assigned = 0;
                string diagnostics = string.Empty;
                using (var editScope = new AppearanceAssetEditScope(doc))
                {
                    try
                    {
                        Asset editableAsset = editScope.Start(assetElem.Id);
                        assigned = AssignConnectedBitmaps(editableAsset, initialBitmapPaths, out diagnostics);
                        if (editScope.IsActive)
                        {
                            editScope.Commit(true);
                        }
                    }
                    catch
                    {
                        if (editScope.IsActive && doc.IsModifiable)
                        {
                            editScope.Cancel();
                        }

                        throw;
                    }
                }

                Assert.AreEqual(
                    initialBitmapPaths.Length,
                    assigned,
                    $"Expected {initialBitmapPaths.Length} connectable appearance properties on asset '{assetName}'. Diagnostics: {diagnostics}");
            }

            return material;
        }

        private static int AssignConnectedBitmaps(Asset editableAsset, string[] bitmapPaths, out string diagnostics)
        {
            var diagLines = new List<string> { $"Asset={editableAsset.Name}(Size={editableAsset.Size})" };
            var candidates = new List<AssetProperty>();
            string[] preferredNames =
            {
                Generic.GenericDiffuse,
                Generic.GenericBumpMap,
                "generic_transparency",
                "generic_reflectivity_at_0deg",
                "generic_glossiness",
                "generic_cutout_opacity"
            };

            foreach (string preferredName in preferredNames)
            {
                AssetProperty? preferred = editableAsset.FindByName(preferredName);
                if (preferred != null)
                {
                    candidates.Add(preferred);
                }
            }

            for (int idx = 0; idx < editableAsset.Size; idx++)
            {
                AssetProperty? prop = editableAsset.Get(idx);
                if (prop != null && !candidates.Any(c => string.Equals(c.Name, prop.Name, StringComparison.Ordinal)))
                {
                    candidates.Add(prop);
                }
            }

            int assigned = 0;
            foreach (AssetProperty prop in candidates)
            {
                if (assigned >= bitmapPaths.Length)
                {
                    break;
                }

                if (prop.IsReadOnly)
                {
                    diagLines.Add($"{prop.Name}:ReadOnly");
                    continue;
                }

                try
                {
                    if (prop.NumberOfConnectedProperties > 0)
                    {
                        prop.RemoveConnectedAsset();
                    }

                    prop.AddConnectedAsset("UnifiedBitmap");
                    Asset? connected = prop.GetSingleConnectedAsset();
                    AssetPropertyString? bitmapProp = connected?.FindByName(UnifiedBitmap.UnifiedbitmapBitmap) as AssetPropertyString;
                    if (bitmapProp != null && !bitmapProp.IsReadOnly)
                    {
                        if (!string.IsNullOrEmpty(bitmapPaths[assigned]))
                        {
                            bitmapProp.Value = bitmapPaths[assigned];
                        }

                        assigned++;
                    }
                    else
                    {
                        diagLines.Add($"{prop.Name}:NoBitmapProp(connected={connected != null})");
                    }
                }
                catch (Exception ex)
                {
                    diagLines.Add($"{prop.Name}:{ex.GetType().Name}({ex.Message})");
                }
            }

            diagnostics = string.Join("; ", diagLines.Take(12));
            return assigned;
        }

        private static List<string> ReadDirectBitmapPaths(Material material)
        {
            return ReadDirectBitmapPathsByProperty(material).Values.ToList();
        }

        private static Dictionary<string, string> ReadDirectBitmapPathsByProperty(Material material)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var assetElem = material.Document.GetElement(material.AppearanceAssetId) as AppearanceAssetElement;
            if (assetElem == null)
            {
                return result;
            }

            Asset? asset = assetElem.GetRenderingAsset();
            if (asset == null)
            {
                return result;
            }

            for (int idx = 0; idx < asset.Size; idx++)
            {
                AssetProperty? prop = asset.Get(idx);
                if (prop == null || prop.NumberOfConnectedProperties != 1)
                {
                    continue;
                }

                Asset? connected = prop.GetSingleConnectedAsset();
                AssetPropertyString? bitmapProp =
                    connected?.FindByName(UnifiedBitmap.UnifiedbitmapBitmap) as AssetPropertyString
                    ?? connected?.FindByName(BumpMap.BumpmapBitmap) as AssetPropertyString;

                if (bitmapProp != null)
                {
                    result[prop.Name] = bitmapProp.Value ?? string.Empty;
                }
            }

            return result;
        }

        private static void WithTempTextureDirectories(
            Action<Dictionary<string, string>, string, Dictionary<string, string>> action)
        {
            string tempRoot = Path.Combine(
                Path.GetTempPath(),
                "Synthetic_MaterialManagementRevitTests_" + Guid.NewGuid().ToString("N"));
            string sourceDir = Path.Combine(tempRoot, "Old Folder");
            string searchDir = Path.Combine(tempRoot, "Search Maps");
            Directory.CreateDirectory(sourceDir);
            Directory.CreateDirectory(searchDir);

            try
            {
                var sourceFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string fileName in new[] { "brick wall.png", "wood grain.png", "missing.png", "unmatched.png" })
                {
                    string filePath = Path.Combine(sourceDir, fileName);
                    File.WriteAllBytes(filePath, new byte[] { 1, 2, 3, 4 });
                    sourceFiles[fileName] = filePath;
                }

                var searchFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string fileName in new[] { "brick wall.png", "wood grain.png" })
                {
                    string filePath = Path.Combine(searchDir, fileName);
                    File.WriteAllBytes(filePath, new byte[] { 5, 6, 7, 8 });
                    searchFiles[fileName] = filePath;
                }

                action(sourceFiles, searchDir, searchFiles);
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        }

        private static Level FindFirstLevel(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .First();
        }

        private static List<Face> GetDirectFaces(Element element)
        {
            var faces = new List<Face>();
            using (Options op = new Options())
            {
                GeometryElement? geoElem = element.get_Geometry(op);
                if (geoElem == null)
                {
                    return faces;
                }

                foreach (GeometryObject geo in geoElem)
                {
                    if (geo is Solid solid)
                    {
                        foreach (Face face in solid.Faces)
                        {
                            faces.Add(face);
                        }
                    }
                    else if (geo is Face face)
                    {
                        faces.Add(face);
                    }
                }
            }

            return faces;
        }

        private static List<PaintElementFailure> CreateSyntheticFailures(int count)
        {
            var failures = new List<PaintElementFailure>(count);
            for (int i = 1; i <= count; i++)
            {
                failures.Add(new PaintElementFailure(
                    CreateElementId(i),
                    i,
                    $"Element {i}",
                    $"Failure {i}"));
            }

            return failures;
        }

        private static ElementId CreateElementId(int idValue)
        {
#if REVIT2023
            return new ElementId(idValue);
#else
            return new ElementId((long)idValue);
#endif
        }
    }
}
