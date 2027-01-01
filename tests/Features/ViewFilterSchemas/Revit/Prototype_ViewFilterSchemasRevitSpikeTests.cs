using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.ViewFilterSchemas
{
    /// <summary>
    /// THROWAWAY empirical spike for Wayfinder #492 (parent map #488).
    /// Exercises live Revit 2023–2027 behavior for:
    /// 1. Non-destructive slotted filter-stack updates (Canvas View + View Template, 17-channel OGS preservation).
    /// 2. View Template VIS_GRAPHICS_FILTERS lock/unlock detection and locked-view exception behavior.
    /// 3. Multi-type value harvesting and ParameterFilterElement rule injection across categories.
    /// 4. FilterDoubleRule adjacent [min, max) boundary epsilon truth tables and FilterIntegerRule ranges.
    /// </summary>
    [TestFixture]
    [RevitAdapterTest]
    public class Prototype_ViewFilterSchemasRevitSpikeTests : RevitTemplateRollbackFixture
    {
        private static string _logPath = string.Empty;

        protected override RevitBaselineDocumentKind BaselineKind => RevitBaselineDocumentKind.ImperialProject;

        protected override void OnFixtureSetUp(UIApplication uiapp)
        {
            _logPath = Path.Combine(
                Path.GetTempPath(),
                $"PROTOTYPE_ViewFilterSchemasSpike_{uiapp.Application.VersionNumber}.log");
            File.WriteAllText(_logPath, string.Empty);
        }

        private static void LogSpike(string line)
        {
            if (!string.IsNullOrEmpty(_logPath))
            {
                File.AppendAllText(_logPath, line + Environment.NewLine);
            }
        }

        private sealed class FilterSlotSnapshot
        {
            public FilterSlotSnapshot(ElementId id, OverrideGraphicSettings overrides, bool isVisible, bool isEnabled)
            {
                Id = id;
                Overrides = overrides;
                IsVisible = isVisible;
                IsEnabled = isEnabled;
            }

            public ElementId Id { get; }
            public OverrideGraphicSettings Overrides { get; }
            public bool IsVisible { get; }
            public bool IsEnabled { get; }
        }

        private sealed class ExpectedOgsState
        {
            public bool SurfaceFgVisible { get; set; }
            public Color? SurfaceFgColor { get; set; }
            public long SurfaceFgPatternId { get; set; }
            public bool SurfaceBgVisible { get; set; }
            public Color? SurfaceBgColor { get; set; }
            public long SurfaceBgPatternId { get; set; }
            public Color? ProjLineColor { get; set; }
            public long ProjLinePatternId { get; set; }
            public int ProjLineWeight { get; set; }
            public bool CutFgVisible { get; set; }
            public Color? CutFgColor { get; set; }
            public long CutFgPatternId { get; set; }
            public bool CutBgVisible { get; set; }
            public Color? CutBgColor { get; set; }
            public long CutBgPatternId { get; set; }
            public Color? CutLineColor { get; set; }
            public long CutLinePatternId { get; set; }
            public int CutLineWeight { get; set; }
            public int Transparency { get; set; }
            public bool Halftone { get; set; }
            public ViewDetailLevel DetailLevel { get; set; }
            public bool IsVisible { get; set; }
            public bool IsEnabled { get; set; }
        }

        [Test]
        public void Probe1_SlottedFilterStack_CanvasViewAndViewTemplate()
        {
            WithRolledBackDocument(doc =>
            {
                LogSpike($"[SPIKE][P1] RevitVersion={doc.Application.VersionNumber}");

                ViewPlan? canvasView = null;
                View? templateView = null;
                ElementId solidFillId = ElementId.InvalidElementId;
                ElementId customDraftingFillId = ElementId.InvalidElementId;
                ElementId modelFillId = ElementId.InvalidElementId;
                ElementId linePatternId = ElementId.InvalidElementId;

                var filters = new Dictionary<string, ParameterFilterElement>();

                doc.ExecuteTransaction("Spike P1 Setup", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    FillPatternElement solidFill = new FilteredElementCollector(doc)
                        .OfClass(typeof(FillPatternElement))
                        .Cast<FillPatternElement>()
                        .First(fpe =>
                        {
                            FillPattern fp = fpe.GetFillPattern();
                            return fp.Target == FillPatternTarget.Drafting && fp.IsSolidFill;
                        });
                    solidFillId = solidFill.Id;

                    FillPatternElement diagFill = FillPatternElement.Create(
                        doc,
                        new FillPattern("Spike_DiagDrafting", FillPatternTarget.Drafting, FillPatternHostOrientation.ToView, Math.PI / 4.0, 0.25));
                    customDraftingFillId = diagFill.Id;

                    FillPatternElement modelFill = FillPatternElement.Create(
                        doc,
                        new FillPattern("Spike_ModelFill", FillPatternTarget.Model, FillPatternHostOrientation.ToHost, 0.0, 1.0));
                    modelFillId = modelFill.Id;

                    LinePatternElement? lp = new FilteredElementCollector(doc)
                        .OfClass(typeof(LinePatternElement))
                        .Cast<LinePatternElement>()
                        .FirstOrDefault();
                    linePatternId = lp?.Id ?? ElementId.InvalidElementId;

                    ViewFamilyType floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    Level level = new FilteredElementCollector(doc)
                        .OfClass(typeof(Level))
                        .Cast<Level>()
                        .FirstOrDefault() ?? Level.Create(doc, 0.0);

                    canvasView = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    canvasView.Name = "Spike_P1_CanvasView";
                    canvasView.ViewTemplateId = ElementId.InvalidElementId;
                    foreach (ElementId existingId in canvasView.GetOrderedFilters().ToList())
                    {
                        canvasView.RemoveFilter(existingId);
                    }

                    ViewPlan seedPlan = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    seedPlan.ViewTemplateId = ElementId.InvalidElementId;
                    foreach (ElementId existingId in seedPlan.GetOrderedFilters().ToList())
                    {
                        seedPlan.RemoveFilter(existingId);
                    }
                    templateView = seedPlan.CreateViewTemplate();
                    templateView.Name = "Spike_P1_ViewTemplate";
                    doc.Delete(seedPlan.Id);

                    var wallCats = new List<ElementId> { BuiltInCategory.OST_Walls.ToElementId() };
                    string[] names =
                    {
                        "Manual_Top",
                        "_SchemaA - 1",
                        "_SchemaA - 2",
                        "Manual_Mid",
                        "Manual_Bottom",
                        "_SchemaB - 1",
                        "_SchemaB - 2",
                        "_SchemaB - 3",
                        "_SchemaB - 4"
                    };

                    foreach (string name in names)
                    {
                        filters[name] = ParameterFilterElement.Create(doc, name, wallCats);
                    }
                });

                Assert.IsNotNull(canvasView);
                Assert.IsNotNull(templateView);

                // Run full 5-step lifecycle on both Canvas View and View Template
                RunSlottingLifecycle(doc, "CanvasView", canvasView!, filters, solidFillId, customDraftingFillId, linePatternId);
                RunSlottingLifecycle(doc, "ViewTemplate", templateView!, filters, solidFillId, customDraftingFillId, linePatternId);

                // Negative probe: assigning FillPatternTarget.Model pattern to OGS / SetFilterOverrides
                ProbeModelFillPatternRejection(doc, canvasView!, filters["Manual_Bottom"].Id, modelFillId);
            });
        }

        private static void RunSlottingLifecycle(
            Document doc,
            string targetLabel,
            View targetView,
            Dictionary<string, ParameterFilterElement> filters,
            ElementId solidFillId,
            ElementId customDraftingFillId,
            ElementId linePatternId)
        {
            var preservedSpecs = new (string Name, OverrideGraphicSettings Ogs, bool IsVisible, bool IsEnabled)[]
            {
                ("Manual_Top", BuildDistinctOgs(10, solidFillId, customDraftingFillId, linePatternId, 1, 2, 10, false, ViewDetailLevel.Fine), true, true),
                ("_SchemaA - 1", BuildDistinctOgs(40, customDraftingFillId, solidFillId, linePatternId, 3, 4, 25, true, ViewDetailLevel.Medium), true, false),
                ("_SchemaA - 2", BuildDistinctOgs(80, solidFillId, solidFillId, linePatternId, 5, 6, 40, false, ViewDetailLevel.Coarse), false, true),
                ("Manual_Mid", BuildDistinctOgs(120, customDraftingFillId, customDraftingFillId, linePatternId, 7, 8, 55, true, ViewDetailLevel.Fine), true, true),
                ("Manual_Bottom", BuildDistinctOgs(160, solidFillId, customDraftingFillId, linePatternId, 9, 10, 70, false, ViewDetailLevel.Medium), false, false),
            };

            var expectedPreserved = new Dictionary<ElementId, ExpectedOgsState>();

            doc.ExecuteTransaction($"Spike P1 Seed {targetLabel}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                Assert.IsTrue(targetView.AreGraphicsOverridesAllowed(), $"{targetLabel} must allow graphics overrides.");
                foreach (var spec in preservedSpecs)
                {
                    ElementId id = filters[spec.Name].Id;
                    targetView.AddFilter(id);
                    targetView.SetFilterOverrides(id, spec.Ogs);
                    targetView.SetFilterVisibility(id, spec.IsVisible);
                    targetView.SetIsFilterEnabled(id, spec.IsEnabled);
                    expectedPreserved[id] = CaptureExpectedState(targetView, id);
                }
            });

            var idByName = filters.ToDictionary(k => k.Key, v => v.Value.Id);
            var nameById = filters.ToDictionary(k => k.Value.Id, v => v.Key);
            string NameOf(ElementId id) => nameById.TryGetValue(id, out string? n) ? n : $"<other:{id.ToLong()}>";

            // 1. Insert SchemaB at slot index 1 (between Manual_Top and _SchemaA - 1)
            var schemaBInitial = new List<ElementId>
            {
                idByName["_SchemaB - 1"],
                idByName["_SchemaB - 2"],
                idByName["_SchemaB - 3"]
            };
            var schemaBSet = new HashSet<ElementId>(schemaBInitial) { idByName["_SchemaB - 4"] };

            var b1Ogs = BuildDistinctOgs(200, solidFillId, customDraftingFillId, linePatternId, 2, 3, 15, false, ViewDetailLevel.Fine);
            var b2Ogs = BuildDistinctOgs(210, customDraftingFillId, solidFillId, linePatternId, 4, 5, 30, true, ViewDetailLevel.Medium);
            var b3Ogs = BuildDistinctOgs(220, solidFillId, solidFillId, linePatternId, 6, 7, 45, false, ViewDetailLevel.Coarse);
            var b2UpdatedOgs = BuildDistinctOgs(230, customDraftingFillId, customDraftingFillId, linePatternId, 11, 12, 65, true, ViewDetailLevel.Fine);
            var b4Ogs = BuildDistinctOgs(240, solidFillId, customDraftingFillId, linePatternId, 13, 14, 80, false, ViewDetailLevel.Medium);

            int removed = 0;
            int totalBefore = 0;
            doc.ExecuteTransaction($"Spike P1 Insert {targetLabel}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                (removed, totalBefore) = ApplySlottedSchemaUpdate(
                    targetView,
                    schemaBSet,
                    schemaBInitial,
                    slotIndex: 1,
                    new Dictionary<ElementId, OverrideGraphicSettings>
                    {
                        [idByName["_SchemaB - 1"]] = b1Ogs,
                        [idByName["_SchemaB - 2"]] = b2Ogs,
                        [idByName["_SchemaB - 3"]] = b3Ogs,
                    });
            });
            AssertOrderAndPreserved(targetView, targetLabel, "1_Insert",
                new[] { "Manual_Top", "_SchemaB - 1", "_SchemaB - 2", "_SchemaB - 3", "_SchemaA - 1", "_SchemaA - 2", "Manual_Mid", "Manual_Bottom" },
                idByName, expectedPreserved, NameOf, removed, totalBefore);

            // 2. Update SchemaB in place: mutate B2, add B4, drop B3
            var schemaBUpdate = new List<ElementId>
            {
                idByName["_SchemaB - 1"],
                idByName["_SchemaB - 2"],
                idByName["_SchemaB - 4"]
            };
            doc.ExecuteTransaction($"Spike P1 Update {targetLabel}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                (removed, totalBefore) = ApplySlottedSchemaUpdate(
                    targetView,
                    schemaBSet,
                    schemaBUpdate,
                    slotIndex: 1,
                    new Dictionary<ElementId, OverrideGraphicSettings>
                    {
                        [idByName["_SchemaB - 2"]] = b2UpdatedOgs,
                        [idByName["_SchemaB - 4"]] = b4Ogs,
                    });
            });
            AssertOrderAndPreserved(targetView, targetLabel, "2_Update",
                new[] { "Manual_Top", "_SchemaB - 1", "_SchemaB - 2", "_SchemaB - 4", "_SchemaA - 1", "_SchemaA - 2", "Manual_Mid", "Manual_Bottom" },
                idByName, expectedPreserved, NameOf, removed, totalBefore);
            Assert.AreEqual(230, targetView.GetFilterOverrides(idByName["_SchemaB - 2"]).ProjectionLineColor.Red);
            Assert.AreEqual(65, targetView.GetFilterOverrides(idByName["_SchemaB - 2"]).Transparency);

            // 3. Reorder SchemaB internally (B4, B1, B2) and relocate slot to right after Manual_Mid
            var schemaBReordered = new List<ElementId>
            {
                idByName["_SchemaB - 4"],
                idByName["_SchemaB - 1"],
                idByName["_SchemaB - 2"]
            };
            doc.ExecuteTransaction($"Spike P1 Reorder {targetLabel}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                (removed, totalBefore) = ApplySlottedSchemaUpdate(
                    targetView,
                    schemaBSet,
                    schemaBReordered,
                    slotIndex: 4, // after Manual_Top, _SchemaA-1, _SchemaA-2, Manual_Mid (remaining list length 5 -> index 4)
                    new Dictionary<ElementId, OverrideGraphicSettings>());
            });
            AssertOrderAndPreserved(targetView, targetLabel, "3_ReorderRelocate",
                new[] { "Manual_Top", "_SchemaA - 1", "_SchemaA - 2", "Manual_Mid", "_SchemaB - 4", "_SchemaB - 1", "_SchemaB - 2", "Manual_Bottom" },
                idByName, expectedPreserved, NameOf, removed, totalBefore);
            // Check relocated B2 retained its updated overrides
            Assert.AreEqual(230, targetView.GetFilterOverrides(idByName["_SchemaB - 2"]).ProjectionLineColor.Red);
            Assert.AreEqual(12, targetView.GetFilterOverrides(idByName["_SchemaB - 2"]).CutLineWeight);

            // 4. Disable B1 and confirm overrides remain intact
            ExpectedOgsState b1BeforeDisable = CaptureExpectedState(targetView, idByName["_SchemaB - 1"]);
            doc.ExecuteTransaction($"Spike P1 Disable {targetLabel}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                targetView.SetIsFilterEnabled(idByName["_SchemaB - 1"], false);
            });
            Assert.IsFalse(targetView.GetIsFilterEnabled(idByName["_SchemaB - 1"]));
            b1BeforeDisable.IsEnabled = false;
            AssertExpectedStateEqual(targetView, idByName["_SchemaB - 1"], b1BeforeDisable, $"{targetLabel}/4_Disable/_SchemaB-1");
            AssertOrderAndPreserved(targetView, targetLabel, "4_Disable",
                new[] { "Manual_Top", "_SchemaA - 1", "_SchemaA - 2", "Manual_Mid", "_SchemaB - 4", "_SchemaB - 1", "_SchemaB - 2", "Manual_Bottom" },
                idByName, expectedPreserved, NameOf, 0, targetView.GetOrderedFilters().Count);

            // 5. Remove all SchemaB filters cleanly
            doc.ExecuteTransaction($"Spike P1 Remove {targetLabel}", FailurePipelines.ObserveOnly(), (Transaction _) =>
            {
                (removed, totalBefore) = ApplySlottedSchemaUpdate(
                    targetView,
                    schemaBSet,
                    new List<ElementId>(),
                    slotIndex: 0,
                    new Dictionary<ElementId, OverrideGraphicSettings>());
            });
            AssertOrderAndPreserved(targetView, targetLabel, "5_Remove",
                new[] { "Manual_Top", "_SchemaA - 1", "_SchemaA - 2", "Manual_Mid", "Manual_Bottom" },
                idByName, expectedPreserved, NameOf, removed, totalBefore);
        }

        private static (int RemovedCount, int TotalBefore) ApplySlottedSchemaUpdate(
            View view,
            ISet<ElementId> ownedSchemaFilterIds,
            IReadOnlyList<ElementId> desiredOrderedSchemaIds,
            int slotIndex,
            IReadOnlyDictionary<ElementId, OverrideGraphicSettings> overrideUpdates)
        {
            if (!view.AreGraphicsOverridesAllowed())
            {
                throw new InvalidOperationException("View does not allow graphic overrides.");
            }

            IList<ElementId> currentOrder = view.GetOrderedFilters();
            var snapshots = new Dictionary<ElementId, FilterSlotSnapshot>(currentOrder.Count);
            foreach (ElementId id in currentOrder)
            {
                snapshots[id] = new FilterSlotSnapshot(
                    id,
                    view.GetFilterOverrides(id),
                    view.GetFilterVisibility(id),
                    view.GetIsFilterEnabled(id));
            }

            var remaining = currentOrder.Where(id => !ownedSchemaFilterIds.Contains(id)).ToList();
            int clampedSlot = Math.Max(0, Math.Min(slotIndex, remaining.Count));

            var targetOrder = new List<ElementId>(remaining.Count + desiredOrderedSchemaIds.Count);
            for (int i = 0; i < clampedSlot; i++) targetOrder.Add(remaining[i]);
            targetOrder.AddRange(desiredOrderedSchemaIds);
            for (int i = clampedSlot; i < remaining.Count; i++) targetOrder.Add(remaining[i]);

            // Remove any owned filters no longer desired even before firstDiff check
            var targetSet = new HashSet<ElementId>(targetOrder);
            int firstDiff = 0;
            int minLen = Math.Min(currentOrder.Count, targetOrder.Count);
            while (firstDiff < minLen && currentOrder[firstDiff] == targetOrder[firstDiff])
            {
                firstDiff++;
            }

            int removedCount = 0;
            for (int i = firstDiff; i < currentOrder.Count; i++)
            {
                view.RemoveFilter(currentOrder[i]);
                removedCount++;
            }

            for (int i = firstDiff; i < targetOrder.Count; i++)
            {
                ElementId id = targetOrder[i];
                view.AddFilter(id);
                if (snapshots.TryGetValue(id, out FilterSlotSnapshot? snap))
                {
                    view.SetFilterOverrides(id, overrideUpdates.TryGetValue(id, out OverrideGraphicSettings? u) ? u : snap.Overrides);
                    view.SetFilterVisibility(id, snap.IsVisible);
                    view.SetIsFilterEnabled(id, snap.IsEnabled);
                }
                else
                {
                    if (overrideUpdates.TryGetValue(id, out OverrideGraphicSettings? u))
                    {
                        view.SetFilterOverrides(id, u);
                    }
                    view.SetFilterVisibility(id, true);
                    view.SetIsFilterEnabled(id, true);
                }
            }

            // Apply override updates for filters before firstDiff that were not removed/re-added
            for (int i = 0; i < firstDiff; i++)
            {
                ElementId id = targetOrder[i];
                if (overrideUpdates.TryGetValue(id, out OverrideGraphicSettings? u))
                {
                    view.SetFilterOverrides(id, u);
                }
            }

            return (removedCount, currentOrder.Count);
        }

        private static void AssertOrderAndPreserved(
            View view,
            string targetLabel,
            string step,
            string[] expectedNames,
            Dictionary<string, ElementId> idByName,
            Dictionary<ElementId, ExpectedOgsState> expectedPreserved,
            Func<ElementId, string> nameOf,
            int removedCount,
            int totalBefore)
        {
            IList<ElementId> actualOrder = view.GetOrderedFilters();
            string[] actualNames = actualOrder.Select(nameOf).ToArray();
            LogSpike($"[SPIKE][P1][{targetLabel}][{step}] removed={removedCount}/{totalBefore} order=[{string.Join(", ", actualNames)}]");
            CollectionAssert.AreEqual(expectedNames, actualNames, $"{targetLabel}/{step} filter order mismatch.");

            foreach (var kv in expectedPreserved)
            {
                AssertExpectedStateEqual(view, kv.Key, kv.Value, $"{targetLabel}/{step}/{nameOf(kv.Key)}");
            }
        }

        private static OverrideGraphicSettings BuildDistinctOgs(
            byte rSeed,
            ElementId surfaceFgPat,
            ElementId surfaceBgPat,
            ElementId linePat,
            int projWeight,
            int cutWeight,
            int transparency,
            bool halftone,
            ViewDetailLevel detailLevel)
        {
            var ogs = new OverrideGraphicSettings();
            ogs.SetSurfaceForegroundPatternVisible(true);
            ogs.SetSurfaceForegroundPatternColor(new Color(rSeed, (byte)((rSeed + 40) % 255), (byte)((rSeed + 80) % 255)));
            ogs.SetSurfaceForegroundPatternId(surfaceFgPat);

            ogs.SetSurfaceBackgroundPatternVisible(true);
            ogs.SetSurfaceBackgroundPatternColor(new Color((byte)((rSeed + 15) % 255), rSeed, (byte)((rSeed + 95) % 255)));
            ogs.SetSurfaceBackgroundPatternId(surfaceBgPat);

            ogs.SetProjectionLineColor(new Color(rSeed, (byte)((rSeed + 20) % 255), (byte)((rSeed + 120) % 255)));
            if (linePat != ElementId.InvalidElementId) ogs.SetProjectionLinePatternId(linePat);
            ogs.SetProjectionLineWeight(projWeight);

            ogs.SetCutForegroundPatternVisible(true);
            ogs.SetCutForegroundPatternColor(new Color((byte)((rSeed + 30) % 255), (byte)((rSeed + 60) % 255), rSeed));
            ogs.SetCutForegroundPatternId(surfaceFgPat);

            ogs.SetCutBackgroundPatternVisible(true);
            ogs.SetCutBackgroundPatternColor(new Color((byte)((rSeed + 50) % 255), (byte)((rSeed + 10) % 255), (byte)((rSeed + 70) % 255)));
            ogs.SetCutBackgroundPatternId(surfaceBgPat);

            ogs.SetCutLineColor(new Color((byte)((rSeed + 75) % 255), rSeed, (byte)((rSeed + 25) % 255)));
            if (linePat != ElementId.InvalidElementId) ogs.SetCutLinePatternId(linePat);
            ogs.SetCutLineWeight(cutWeight);

            ogs.SetSurfaceTransparency(transparency);
            ogs.SetHalftone(halftone);
            ogs.SetDetailLevel(detailLevel);
            return ogs;
        }

        private static ExpectedOgsState CaptureExpectedState(View view, ElementId filterId)
        {
            OverrideGraphicSettings ogs = view.GetFilterOverrides(filterId);
            return new ExpectedOgsState
            {
                SurfaceFgVisible = ogs.IsSurfaceForegroundPatternVisible,
                SurfaceFgColor = ogs.SurfaceForegroundPatternColor.IsValid ? ogs.SurfaceForegroundPatternColor : null,
                SurfaceFgPatternId = ogs.SurfaceForegroundPatternId.ToLong(),
                SurfaceBgVisible = ogs.IsSurfaceBackgroundPatternVisible,
                SurfaceBgColor = ogs.SurfaceBackgroundPatternColor.IsValid ? ogs.SurfaceBackgroundPatternColor : null,
                SurfaceBgPatternId = ogs.SurfaceBackgroundPatternId.ToLong(),
                ProjLineColor = ogs.ProjectionLineColor.IsValid ? ogs.ProjectionLineColor : null,
                ProjLinePatternId = ogs.ProjectionLinePatternId.ToLong(),
                ProjLineWeight = ogs.ProjectionLineWeight,
                CutFgVisible = ogs.IsCutForegroundPatternVisible,
                CutFgColor = ogs.CutForegroundPatternColor.IsValid ? ogs.CutForegroundPatternColor : null,
                CutFgPatternId = ogs.CutForegroundPatternId.ToLong(),
                CutBgVisible = ogs.IsCutBackgroundPatternVisible,
                CutBgColor = ogs.CutBackgroundPatternColor.IsValid ? ogs.CutBackgroundPatternColor : null,
                CutBgPatternId = ogs.CutBackgroundPatternId.ToLong(),
                CutLineColor = ogs.CutLineColor.IsValid ? ogs.CutLineColor : null,
                CutLinePatternId = ogs.CutLinePatternId.ToLong(),
                CutLineWeight = ogs.CutLineWeight,
                Transparency = ogs.Transparency,
                Halftone = ogs.Halftone,
                DetailLevel = ogs.DetailLevel,
                IsVisible = view.GetFilterVisibility(filterId),
                IsEnabled = view.GetIsFilterEnabled(filterId)
            };
        }

        private static void AssertExpectedStateEqual(View view, ElementId filterId, ExpectedOgsState expected, string ctx)
        {
            ExpectedOgsState actual = CaptureExpectedState(view, filterId);
            Assert.AreEqual(expected.SurfaceFgVisible, actual.SurfaceFgVisible, $"{ctx}: SurfaceFgVisible");
            AssertColorEqual(expected.SurfaceFgColor, actual.SurfaceFgColor, $"{ctx}: SurfaceFgColor");
            Assert.AreEqual(expected.SurfaceFgPatternId, actual.SurfaceFgPatternId, $"{ctx}: SurfaceFgPatternId");
            Assert.AreEqual(expected.SurfaceBgVisible, actual.SurfaceBgVisible, $"{ctx}: SurfaceBgVisible");
            AssertColorEqual(expected.SurfaceBgColor, actual.SurfaceBgColor, $"{ctx}: SurfaceBgColor");
            Assert.AreEqual(expected.SurfaceBgPatternId, actual.SurfaceBgPatternId, $"{ctx}: SurfaceBgPatternId");
            AssertColorEqual(expected.ProjLineColor, actual.ProjLineColor, $"{ctx}: ProjLineColor");
            Assert.AreEqual(expected.ProjLinePatternId, actual.ProjLinePatternId, $"{ctx}: ProjLinePatternId");
            Assert.AreEqual(expected.ProjLineWeight, actual.ProjLineWeight, $"{ctx}: ProjLineWeight");
            Assert.AreEqual(expected.CutFgVisible, actual.CutFgVisible, $"{ctx}: CutFgVisible");
            AssertColorEqual(expected.CutFgColor, actual.CutFgColor, $"{ctx}: CutFgColor");
            Assert.AreEqual(expected.CutFgPatternId, actual.CutFgPatternId, $"{ctx}: CutFgPatternId");
            Assert.AreEqual(expected.CutBgVisible, actual.CutBgVisible, $"{ctx}: CutBgVisible");
            AssertColorEqual(expected.CutBgColor, actual.CutBgColor, $"{ctx}: CutBgColor");
            Assert.AreEqual(expected.CutBgPatternId, actual.CutBgPatternId, $"{ctx}: CutBgPatternId");
            AssertColorEqual(expected.CutLineColor, actual.CutLineColor, $"{ctx}: CutLineColor");
            Assert.AreEqual(expected.CutLinePatternId, actual.CutLinePatternId, $"{ctx}: CutLinePatternId");
            Assert.AreEqual(expected.CutLineWeight, actual.CutLineWeight, $"{ctx}: CutLineWeight");
            Assert.AreEqual(expected.Transparency, actual.Transparency, $"{ctx}: Transparency");
            Assert.AreEqual(expected.Halftone, actual.Halftone, $"{ctx}: Halftone");
            Assert.AreEqual(expected.DetailLevel, actual.DetailLevel, $"{ctx}: DetailLevel");
            Assert.AreEqual(expected.IsVisible, actual.IsVisible, $"{ctx}: IsVisible");
            Assert.AreEqual(expected.IsEnabled, actual.IsEnabled, $"{ctx}: IsEnabled");
        }

        private static void AssertColorEqual(Color? expected, Color? actual, string ctx)
        {
            Assert.AreEqual(expected != null, actual != null, $"{ctx}: color validity");
            if (expected != null && actual != null)
            {
                Assert.AreEqual(expected.Red, actual.Red, $"{ctx}: R");
                Assert.AreEqual(expected.Green, actual.Green, $"{ctx}: G");
                Assert.AreEqual(expected.Blue, actual.Blue, $"{ctx}: B");
            }
        }

        private static void ProbeModelFillPatternRejection(Document doc, View view, ElementId filterId, ElementId modelFillId)
        {
            string ogsResult = "NO_THROW";
            string setOverridesResult = "NOT_REACHED";

            var ogs = new OverrideGraphicSettings();
            try
            {
                ogs.SetSurfaceForegroundPatternId(modelFillId);
            }
            catch (Exception ex)
            {
                ogsResult = $"{ex.GetType().Name}: {ex.Message}";
            }

            if (ogsResult == "NO_THROW")
            {
                doc.ExecuteTransaction("Spike P1 ModelPattern Probe", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    try
                    {
                        view.SetFilterOverrides(filterId, ogs);
                        setOverridesResult = "NO_THROW";
                    }
                    catch (Exception ex)
                    {
                        setOverridesResult = $"{ex.GetType().Name}: {ex.Message}";
                    }
                });
            }

            LogSpike($"[SPIKE][P1][ModelFillNegative] SetSurfaceForegroundPatternId={ogsResult} | SetFilterOverrides={setOverridesResult}");
        }

        [Test]
        public void Probe2_ViewTemplateFilterLockDetection()
        {
            WithRolledBackDocument(doc =>
            {
                LogSpike($"[SPIKE][P2] RevitVersion={doc.Application.VersionNumber}");

                ViewPlan? canvasView = null;
                View? templateView = null;
                ViewSchedule? scheduleView = null;
                ParameterFilterElement? filter1 = null;
                ParameterFilterElement? filter2 = null;

                doc.ExecuteTransaction("Spike P2 Setup", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    ViewFamilyType floorPlanType = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewFamilyType))
                        .Cast<ViewFamilyType>()
                        .First(vt => vt.ViewFamily == ViewFamily.FloorPlan);
                    Level level = new FilteredElementCollector(doc)
                        .OfClass(typeof(Level))
                        .Cast<Level>()
                        .FirstOrDefault() ?? Level.Create(doc, 0.0);

                    canvasView = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    canvasView.Name = "Spike_P2_CanvasView";
                    LogSpike($"[SPIKE][P2] DefaultTemplateId on new FloorPlan={canvasView.ViewTemplateId.ToLong()}");
                    canvasView.ViewTemplateId = ElementId.InvalidElementId;
                    foreach (ElementId existingId in canvasView.GetOrderedFilters().ToList())
                    {
                        canvasView.RemoveFilter(existingId);
                    }

                    ViewPlan seedPlan = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                    seedPlan.ViewTemplateId = ElementId.InvalidElementId;
                    templateView = seedPlan.CreateViewTemplate();
                    templateView.Name = "Spike_P2_Template";
                    doc.Delete(seedPlan.Id);

                    scheduleView = ViewSchedule.CreateSchedule(doc, BuiltInCategory.OST_Walls.ToElementId());
                    scheduleView.Name = "Spike_P2_Schedule";

                    var wallCats = new List<ElementId> { BuiltInCategory.OST_Walls.ToElementId() };
                    filter1 = ParameterFilterElement.Create(doc, "Spike_P2_Filter1", wallCats);
                    filter2 = ParameterFilterElement.Create(doc, "Spike_P2_Filter2", wallCats);
                });

                Assert.IsFalse(scheduleView!.AreGraphicsOverridesAllowed(), "Schedule must report AreGraphicsOverridesAllowed == false.");
                Assert.IsTrue(canvasView!.AreGraphicsOverridesAllowed(), "Canvas View must allow graphic overrides.");
                Assert.IsTrue(templateView!.AreGraphicsOverridesAllowed(), "View Template must allow graphic overrides.");

                ElementId filtersParamId = BuiltInParameter.VIS_GRAPHICS_FILTERS.ToElementId();
                LogSpike($"[SPIKE][P2] AreGraphicsOverridesAllowed: canvas={canvasView.AreGraphicsOverridesAllowed()}, template={templateView.AreGraphicsOverridesAllowed()}, schedule={scheduleView.AreGraphicsOverridesAllowed()}");

                // State 1: No template assigned
                bool state1Locked = IsFiltersControlledByTemplate(doc, canvasView, out ElementId state1TemplateId);
                LogSpike($"[SPIKE][P2][State1_NoTemplate] locked={state1Locked} templateId={state1TemplateId.ToLong()}");
                Assert.IsFalse(state1Locked);

                doc.ExecuteTransaction("Spike P2 State1", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    canvasView.AddFilter(filter1!.Id);
                    canvasView.SetFilterOverrides(filter1.Id, new OverrideGraphicSettings());
                    canvasView.RemoveFilter(filter1.Id);
                });
                LogSpike("[SPIKE][P2][State1_NoTemplate] Add/SetOverrides/Remove=OK");

                // State 2: Template assigned, VIS_GRAPHICS_FILTERS controlled (default)
                doc.ExecuteTransaction("Spike P2 AssignTemplate", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    canvasView.ViewTemplateId = templateView.Id;
                });

                bool inTemplateParams = templateView.GetTemplateParameterIds().Contains(filtersParamId);
                bool inNonControlled = templateView.GetNonControlledTemplateParameterIds().Contains(filtersParamId);
                bool state2Locked = IsFiltersControlledByTemplate(doc, canvasView, out _);
                LogSpike($"[SPIKE][P2][State2_Controlled] inTemplateParams={inTemplateParams} inNonControlled={inNonControlled} locked={state2Locked}");
                Assert.IsTrue(inTemplateParams);
                Assert.IsFalse(inNonControlled);
                Assert.IsTrue(state2Locked);

                string state2AddResult = "NO_THROW";
                bool state2OnCanvas = false;
                bool state2OnTemplate = false;
                string state2OverrideResult = "NOT_ATTEMPTED";
                string state2VisResult = "NOT_ATTEMPTED";
                string state2EnabledResult = "NOT_ATTEMPTED";
                string state2RemoveResult = "NOT_ATTEMPTED";
                doc.ExecuteTransaction("Spike P2 State2 LockedMutate", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    try
                    {
                        canvasView.AddFilter(filter1!.Id);
                    }
                    catch (Exception ex)
                    {
                        state2AddResult = $"{ex.GetType().Name}: {ex.Message}";
                    }
                    state2OnCanvas = canvasView.GetOrderedFilters().Contains(filter1!.Id);
                    state2OnTemplate = templateView.GetOrderedFilters().Contains(filter1!.Id);

                    if (state2OnCanvas)
                    {
                        try
                        {
                            var ogs = new OverrideGraphicSettings();
                            ogs.SetProjectionLineWeight(4);
                            canvasView.SetFilterOverrides(filter1.Id, ogs);
                            state2OverrideResult = "NO_THROW";
                        }
                        catch (Exception ex) { state2OverrideResult = $"{ex.GetType().Name}: {ex.Message}"; }

                        try
                        {
                            canvasView.SetFilterVisibility(filter1.Id, false);
                            state2VisResult = "NO_THROW";
                        }
                        catch (Exception ex) { state2VisResult = $"{ex.GetType().Name}: {ex.Message}"; }

                        try
                        {
                            canvasView.SetIsFilterEnabled(filter1.Id, false);
                            state2EnabledResult = "NO_THROW";
                        }
                        catch (Exception ex) { state2EnabledResult = $"{ex.GetType().Name}: {ex.Message}"; }

                        try
                        {
                            canvasView.RemoveFilter(filter1.Id);
                            state2RemoveResult = "NO_THROW";
                        }
                        catch (Exception ex) { state2RemoveResult = $"{ex.GetType().Name}: {ex.Message}"; }
                    }
                });
                LogSpike($"[SPIKE][P2][State2_Controlled] canvasView.AddFilter={state2AddResult} onCanvas={state2OnCanvas} onTemplate={state2OnTemplate} setOgs={state2OverrideResult} setVis={state2VisResult} setEnabled={state2EnabledResult} remove={state2RemoveResult}");

                // State 3: Template assigned, VIS_GRAPHICS_FILTERS unchecked (unlocked)
                doc.ExecuteTransaction("Spike P2 UnlockFilters", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    var nonControlled = new HashSet<ElementId>(templateView.GetNonControlledTemplateParameterIds())
                    {
                        filtersParamId
                    };
                    templateView.SetNonControlledTemplateParameterIds(nonControlled);
                });

                bool state3Locked = IsFiltersControlledByTemplate(doc, canvasView, out _);
                LogSpike($"[SPIKE][P2][State3_Unlocked] locked={state3Locked}");
                Assert.IsFalse(state3Locked);

                doc.ExecuteTransaction("Spike P2 State3 UnlockedMutate", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    if (!canvasView.IsFilterApplied(filter1!.Id))
                    {
                        canvasView.AddFilter(filter1.Id);
                    }
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetProjectionLineWeight(3);
                    canvasView.SetFilterOverrides(filter1.Id, ogs);
                    canvasView.SetFilterVisibility(filter1.Id, false);
                    canvasView.SetIsFilterEnabled(filter1.Id, false);
                    canvasView.RemoveFilter(filter1.Id);
                });
                LogSpike("[SPIKE][P2][State3_Unlocked] Add/SetOverrides/SetVisibility/SetEnabled/Remove=OK");

                // State 4: Re-locked; check canvas mutation vs template mutation reflecting on canvas
                doc.ExecuteTransaction("Spike P2 RelockAndMutateTemplate", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    var nonControlled = new HashSet<ElementId>(templateView.GetNonControlledTemplateParameterIds());
                    nonControlled.Remove(filtersParamId);
                    templateView.SetNonControlledTemplateParameterIds(nonControlled);
                });

                bool state4Locked = IsFiltersControlledByTemplate(doc, canvasView, out _);
                string state4CanvasAdd = "NO_THROW";
                bool state4OnCanvasBeforeTemplateAdd = false;
                string state4TemplateAdd = "NO_THROW";
                bool visibleOnCanvasAfterTemplateAdd = false;

                doc.ExecuteTransaction("Spike P2 State4 Test", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    try
                    {
                        canvasView.AddFilter(filter2!.Id);
                    }
                    catch (Exception ex)
                    {
                        state4CanvasAdd = $"{ex.GetType().Name}: {ex.Message}";
                    }
                    state4OnCanvasBeforeTemplateAdd = canvasView.GetOrderedFilters().Contains(filter2!.Id);

                    try
                    {
                        if (!templateView.IsFilterApplied(filter2.Id))
                        {
                            templateView.AddFilter(filter2.Id);
                        }
                        visibleOnCanvasAfterTemplateAdd = canvasView.GetOrderedFilters().Contains(filter2.Id);
                    }
                    catch (Exception ex)
                    {
                        state4TemplateAdd = $"{ex.GetType().Name}: {ex.Message}";
                    }
                });

                LogSpike($"[SPIKE][P2][State4_Relocked] locked={state4Locked} canvasAdd={state4CanvasAdd} onCanvasBeforeTemplate={state4OnCanvasBeforeTemplateAdd} templateAdd={state4TemplateAdd} reflectedOnCanvas={visibleOnCanvasAfterTemplateAdd}");
                Assert.IsTrue(state4Locked);
                Assert.IsTrue(visibleOnCanvasAfterTemplateAdd);
            });
        }

        private static bool IsFiltersControlledByTemplate(Document doc, View view, out ElementId templateId)
        {
            templateId = view.ViewTemplateId;
            if (templateId == ElementId.InvalidElementId) return false;
            if (doc.GetElement(templateId) is not View template) return false;

            ElementId filtersParamId = BuiltInParameter.VIS_GRAPHICS_FILTERS.ToElementId();
            if (!template.GetTemplateParameterIds().Contains(filtersParamId)) return false;
            return !template.GetNonControlledTemplateParameterIds().Contains(filtersParamId);
        }

        [Test]
        public void Probe3_MultiTypeValueHarvestingAndFilterInjection()
        {
            WithRolledBackDocument(doc =>
            {
                LogSpike($"[SPIKE][P3] RevitVersion={doc.Application.VersionNumber} IsWorkshared={doc.IsWorkshared}");

                var walls = new List<Wall>();
                var floors = new List<Floor>();
                Level? level1 = null;
                Level? level2 = null;
                Phase? phase1 = null;
                Phase? phase2 = null;
                WallType? wallType1 = null;
                WallType? wallType2 = null;
                Material? testMat = null;

                doc.ExecuteTransaction("Spike P3 Setup Elements", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    var existingLevels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();
                    level1 = existingLevels.FirstOrDefault() ?? Level.Create(doc, 0.0);
                    level2 = existingLevels.Skip(1).FirstOrDefault() ?? Level.Create(doc, 10.0);

                    var wallTypes = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().Where(wt => wt.Kind == WallKind.Basic).ToList();
                    wallType1 = wallTypes[0];
                    wallType2 = wallTypes.Count > 1 ? wallTypes[1] : (WallType)wallType1.Duplicate("Spike_WallType_2");

                    FloorType floorType = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().First();

                    var phases = doc.Phases.Cast<Phase>().ToList();
                    phase1 = phases[0];
                    phase2 = phases.Count > 1 ? phases[1] : null;

                    ElementId matId = Material.Create(doc, "Spike_P3_Material");
                    testMat = doc.GetElement(matId) as Material;

                    // 4 Walls: comments = "Alpha", "", "   ", <untouched>
                    for (int i = 0; i < 4; i++)
                    {
                        double y = i * 20.0;
                        Line line = Line.CreateBound(new XYZ(0, y, 0), new XYZ(10, y, 0));
                        Level lvl = (i % 2 == 0) ? level1 : level2;
                        WallType wt = (i < 2) ? wallType1 : wallType2;
                        bool structural = (i == 0 || i == 2);
                        Wall w = Wall.Create(doc, line, wt.Id, lvl.Id, 10.0, 0.0, false, structural);

                        if (i == 0) w.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set("Alpha");
                        else if (i == 1) w.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set("");
                        else if (i == 2) w.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set("   ");
                        // i == 3 left untouched

                        if (phase1 != null)
                        {
                            w.get_Parameter(BuiltInParameter.PHASE_CREATED)?.Set((i == 1 && phase2 != null) ? phase2.Id : phase1.Id);
                        }
                        if (i == 2 && phase2 != null)
                        {
                            w.get_Parameter(BuiltInParameter.PHASE_DEMOLISHED)?.Set(phase2.Id);
                        }

                        if (i == 0 || i == 3)
                        {
                            Parameter? usage = w.get_Parameter(BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM);
                            if (usage != null && !usage.IsReadOnly) usage.Set(i == 0 ? 1 : 0);
                        }

                        walls.Add(w);
                    }

                    // 2 Floors: comments = "Alpha", <untouched>
                    for (int i = 0; i < 2; i++)
                    {
                        double x = i * 20.0;
                        var loop = new CurveLoop();
                        loop.Append(Line.CreateBound(new XYZ(x, -30, 0), new XYZ(x + 10, -30, 0)));
                        loop.Append(Line.CreateBound(new XYZ(x + 10, -30, 0), new XYZ(x + 10, -20, 0)));
                        loop.Append(Line.CreateBound(new XYZ(x + 10, -20, 0), new XYZ(x, -20, 0)));
                        loop.Append(Line.CreateBound(new XYZ(x, -20, 0), new XYZ(x, -30, 0)));
                        Floor fl = Floor.Create(doc, new List<CurveLoop> { loop }, floorType.Id, level1.Id);
                        if (i == 0) fl.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set("Alpha");
                        if (phase1 != null) fl.get_Parameter(BuiltInParameter.PHASE_CREATED)?.Set(phase1.Id);
                        floors.Add(fl);
                    }
                });

                var wallIds = new HashSet<ElementId>(walls.Select(w => w.Id));
                var wallAndFloorIds = new HashSet<ElementId>(walls.Select(w => w.Id).Concat(floors.Select(f => f.Id)));

                var catWalls = new List<ElementId> { BuiltInCategory.OST_Walls.ToElementId() };
                var catWallsFloors = new List<ElementId> { BuiltInCategory.OST_Walls.ToElementId(), BuiltInCategory.OST_Floors.ToElementId() };
                var catWallsFloorsLines = new List<ElementId> { BuiltInCategory.OST_Walls.ToElementId(), BuiltInCategory.OST_Floors.ToElementId(), BuiltInCategory.OST_Lines.ToElementId() };
                var catFraming = new List<ElementId> { BuiltInCategory.OST_StructuralFraming.ToElementId() };
                var catGeneric = new List<ElementId> { BuiltInCategory.OST_GenericModel.ToElementId() };

                // Check GetFilterableParametersInCommon sets
                var commonWalls = ParameterFilterUtilities.GetFilterableParametersInCommon(doc, catWalls);
                var commonWallsFloors = ParameterFilterUtilities.GetFilterableParametersInCommon(doc, catWallsFloors);
                var commonWallsFloorsLines = ParameterFilterUtilities.GetFilterableParametersInCommon(doc, catWallsFloorsLines);
                var commonFraming = ParameterFilterUtilities.GetFilterableParametersInCommon(doc, catFraming);
                var commonGeneric = ParameterFilterUtilities.GetFilterableParametersInCommon(doc, catGeneric);

                BuiltInParameter[] probedBips =
                {
                    BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS,
                    BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT,
                    BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM,
                    BuiltInParameter.ELEM_PARTITION_PARAM,
                    BuiltInParameter.ELEM_TYPE_PARAM,
                    BuiltInParameter.ELEM_FAMILY_PARAM,
                    BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
                    BuiltInParameter.SYMBOL_ID_PARAM,
                    BuiltInParameter.SYMBOL_NAME_PARAM,
                    BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM,
                    BuiltInParameter.WALL_BASE_CONSTRAINT,
                    BuiltInParameter.PHASE_CREATED,
                    BuiltInParameter.PHASE_DEMOLISHED,
                    BuiltInParameter.MATERIAL_ID_PARAM,
                    BuiltInParameter.STRUCTURAL_MATERIAL_PARAM
                };

                foreach (BuiltInParameter bip in probedBips)
                {
                    ElementId pid = bip.ToElementId();
                    LogSpike(
                        $"[SPIKE][P3][Common] {bip}: W={commonWalls.Contains(pid)} WF={commonWallsFloors.Contains(pid)} WFL={commonWallsFloorsLines.Contains(pid)} Fr={commonFraming.Contains(pid)} GM={commonGeneric.Contains(pid)}");
                }

                // A. String (ALL_MODEL_INSTANCE_COMMENTS across OST_Walls + OST_Floors)
                ElementId commentsPid = BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS.ToElementId();
                ProbeRule(doc, "String_CaseInsensitive_alpha", catWallsFloors,
                    new ElementParameterFilter(new FilterStringRule(new ParameterValueProvider(commentsPid), new FilterStringEquals(), "alpha")),
                    wallAndFloorIds, e => e.Name);

                ProbeRule(doc, "String_Equals_EmptyStr", catWallsFloors,
                    new ElementParameterFilter(new FilterStringRule(new ParameterValueProvider(commentsPid), new FilterStringEquals(), "")),
                    wallAndFloorIds, e => DescribeWallOrFloor(e, walls, floors));

                ProbeRule(doc, "String_HasNoValue", catWallsFloors,
                    new ElementParameterFilter(ParameterFilterRuleFactory.CreateHasNoValueParameterRule(commentsPid)),
                    wallAndFloorIds, e => DescribeWallOrFloor(e, walls, floors));

                ProbeRule(doc, "String_HasValue", catWallsFloors,
                    new ElementParameterFilter(ParameterFilterRuleFactory.CreateHasValueParameterRule(commentsPid)),
                    wallAndFloorIds, e => DescribeWallOrFloor(e, walls, floors));

                // B. Yes/No (WALL_STRUCTURAL_SIGNIFICANT on OST_Walls)
                Parameter? yesNoParam = walls[0].get_Parameter(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT);
                ForgeTypeId? yesNoDataType = yesNoParam?.Definition.GetDataType();
                bool isYesNo = yesNoDataType == SpecTypeId.Boolean.YesNo;
                LogSpike($"[SPIKE][P3][YesNo] WALL_STRUCTURAL_SIGNIFICANT StorageType={yesNoParam?.StorageType} DataType={yesNoDataType?.TypeId} IsYesNo={isYesNo}");
                ProbeRule(doc, "YesNo_Equals_1", catWalls,
                    new ElementParameterFilter(new FilterIntegerRule(new ParameterValueProvider(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT.ToElementId()), new FilterNumericEquals(), 1)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "YesNo_Equals_0", catWalls,
                    new ElementParameterFilter(new FilterIntegerRule(new ParameterValueProvider(BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT.ToElementId()), new FilterNumericEquals(), 0)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));

                // C. Integer (WALL_STRUCTURAL_USAGE_PARAM on OST_Walls)
                var usageValues = walls.Select(w => w.get_Parameter(BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM)?.AsInteger() ?? -999).ToList();
                LogSpike($"[SPIKE][P3][Integer] WALL_STRUCTURAL_USAGE_PARAM harvested=[{string.Join(", ", usageValues)}]");
                ProbeRule(doc, "Integer_Usage_0", catWalls,
                    new ElementParameterFilter(new FilterIntegerRule(new ParameterValueProvider(BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM.ToElementId()), new FilterNumericEquals(), 0)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));

                // D. Workset (ELEM_PARTITION_PARAM) - test both Integer and ElementId rules
                ElementId worksetPid = BuiltInParameter.ELEM_PARTITION_PARAM.ToElementId();
                Parameter? wsParam = walls[0].get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                LogSpike($"[SPIKE][P3][Workset] StorageType={wsParam?.StorageType} Val={wsParam?.AsInteger()}");
                ProbeRule(doc, "Workset_IntegerRule", catWalls,
                    new ElementParameterFilter(new FilterIntegerRule(new ParameterValueProvider(worksetPid), new FilterNumericEquals(), wsParam?.AsInteger() ?? 0)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "Workset_ElementIdRule", catWalls,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(worksetPid), new FilterNumericEquals(), (wsParam?.AsInteger() ?? 0).ToElementId())),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));

                // E. ElementId - Type & Family candidates
                ProbeRule(doc, "Type_ELEM_TYPE_PARAM", catWalls,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.ELEM_TYPE_PARAM.ToElementId()), new FilterNumericEquals(), wallType1!.Id)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "Family_ELEM_FAMILY_PARAM", catWalls,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.ELEM_FAMILY_PARAM.ToElementId()), new FilterNumericEquals(), wallType1.Id)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "FamAndType_ELEM_FAMILY_AND_TYPE_PARAM", catWalls,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM.ToElementId()), new FilterNumericEquals(), wallType1.Id)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "Type_SYMBOL_ID_PARAM", catWalls,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.SYMBOL_ID_PARAM.ToElementId()), new FilterNumericEquals(), wallType1.Id)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "TypeName_SYMBOL_NAME_PARAM", catWalls,
                    new ElementParameterFilter(new FilterStringRule(new ParameterValueProvider(BuiltInParameter.SYMBOL_NAME_PARAM.ToElementId()), new FilterStringEquals(), wallType1.Name)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "FamilyName_SYMBOL_FAMILY_NAME_PARAM", catWalls,
                    new ElementParameterFilter(new FilterStringRule(new ParameterValueProvider(BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM.ToElementId()), new FilterStringEquals(), wallType1.FamilyName)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));

                // F. ElementId - Level (WALL_BASE_CONSTRAINT)
                ProbeRule(doc, "Level_WALL_BASE_CONSTRAINT_L1", catWalls,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.WALL_BASE_CONSTRAINT.ToElementId()), new FilterNumericEquals(), level1!.Id)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));

                // G. ElementId - Phase (PHASE_CREATED, PHASE_DEMOLISHED HasNoValue vs InvalidElementId)
                if (phase1 != null)
                {
                    ProbeRule(doc, "Phase_Created_P1", catWallsFloors,
                        new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.PHASE_CREATED.ToElementId()), new FilterNumericEquals(), phase1.Id)),
                        wallAndFloorIds, e => DescribeWallOrFloor(e, walls, floors));
                }
                ElementId phaseDemoPid = BuiltInParameter.PHASE_DEMOLISHED.ToElementId();
                ProbeRule(doc, "Phase_Demolished_HasNoValue", catWallsFloors,
                    new ElementParameterFilter(ParameterFilterRuleFactory.CreateHasNoValueParameterRule(phaseDemoPid)),
                    wallAndFloorIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "Phase_Demolished_InvalidElementId", catWallsFloors,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(phaseDemoPid), new FilterNumericEquals(), ElementId.InvalidElementId)),
                    wallAndFloorIds, e => DescribeWallOrFloor(e, walls, floors));

                // H. ElementId - Material
                ProbeRule(doc, "Mat_Walls_MATERIAL_ID_PARAM", catWalls,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.MATERIAL_ID_PARAM.ToElementId()), new FilterNumericEquals(), testMat!.Id)),
                    wallIds, e => DescribeWallOrFloor(e, walls, floors));
                ProbeRule(doc, "Mat_Framing_STRUCTURAL_MATERIAL_PARAM", catFraming,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM.ToElementId()), new FilterNumericEquals(), testMat.Id)),
                    new HashSet<ElementId>(), e => e.Name);
                ProbeRule(doc, "Mat_GenericModel_MATERIAL_ID_PARAM", catGeneric,
                    new ElementParameterFilter(new FilterElementIdRule(new ParameterValueProvider(BuiltInParameter.MATERIAL_ID_PARAM.ToElementId()), new FilterNumericEquals(), testMat.Id)),
                    new HashSet<ElementId>(), e => e.Name);
            });
        }

        private static void ProbeRule(
            Document doc,
            string label,
            IList<ElementId> categories,
            ElementParameterFilter filter,
            ISet<ElementId> expectedUniverse,
            Func<Element, string> describe)
        {
            bool acceptable = false;
            string acceptError = "NONE";
            try
            {
                acceptable = ParameterFilterElement.ElementFilterIsAcceptableForParameterFilterElement(doc, new HashSet<ElementId>(categories), filter);
            }
            catch (Exception ex)
            {
                acceptError = $"{ex.GetType().Name}: {ex.Message}";
            }

            string setFilterResult = "NOT_ATTEMPTED";
            string matchesDesc = "-";
            if (acceptable)
            {
                doc.ExecuteTransaction($"Spike P3 {label}", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    try
                    {
                        ParameterFilterElement pfe = ParameterFilterElement.Create(doc, $"Spike_P3_{label}", categories);
                        pfe.SetElementFilter(filter);
                        setFilterResult = "OK";
                        ElementFilter stored = pfe.GetElementFilter();
                        if (expectedUniverse.Count == 0)
                        {
                            matchesDesc = "n/a(no-instances)";
                        }
                        else
                        {
                            var matched = new FilteredElementCollector(doc, expectedUniverse)
                                .WhereElementIsNotElementType()
                                .WherePasses(stored)
                                .Select(describe)
                                .OrderBy(s => s)
                                .ToList();
                            matchesDesc = $"{matched.Count}=[{string.Join(",", matched)}]";
                        }
                    }
                    catch (Exception ex)
                    {
                        setFilterResult = $"{ex.GetType().Name}: {ex.Message}";
                    }
                });
            }

            LogSpike($"[SPIKE][P3][Rule] {label}: acceptable={acceptable} acceptErr={acceptError} setFilter={setFilterResult} matches={matchesDesc}");
        }

        private static string DescribeWallOrFloor(Element e, List<Wall> walls, List<Floor> floors)
        {
            int wi = walls.FindIndex(w => w.Id == e.Id);
            if (wi >= 0)
            {
                string tag = wi switch { 0 => "Alpha", 1 => "EmptyStr", 2 => "Spaces", _ => "Unset" };
                return $"W{wi}({tag})";
            }
            int fi = floors.FindIndex(f => f.Id == e.Id);
            if (fi >= 0)
            {
                string tag = fi == 0 ? "Alpha" : "Unset";
                return $"F{fi}({tag})";
            }
            return e.Id.ToLong().ToString();
        }

        [Test]
        public void Probe4_BoundarySafeDoubleRangeBuckets()
        {
            WithRolledBackDocument(doc =>
            {
                LogSpike($"[SPIKE][P4] RevitVersion={doc.Application.VersionNumber}");

                double a = UnitUtils.ConvertToInternalUnits(80.0, UnitTypeId.Inches);  // 6'-8"
                double b = UnitUtils.ConvertToInternalUnits(124.0, UnitTypeId.Inches); // 10'-4" (10.333333333333334 ft)
                double c = UnitUtils.ConvertToInternalUnits(168.0, UnitTypeId.Inches); // 14'-0"
                double bMetric = UnitUtils.ConvertToInternalUnits(3000.0, UnitTypeId.Millimeters);

                LogSpike($"[SPIKE][P4][Bounds] Imperial(6'-8\",10'-4\",14'-0\")=({a:R},{b:R},{c:R}) Metric(3000mm)={bMetric:R}");

                double[] epsilons = { 1e-6, 1e-9, 1e-12, 0.0 };

                // Part A: Direct evaluator probe (Imperial repeating decimal 10'-4" and Metric 3000 mm)
                var geEval = new FilterNumericGreaterOrEqual();
                var ltEval = new FilterNumericLess();
                foreach (var (unitTag, bVal) in new[] { ("Imperial_124in", b), ("Metric_3000mm", bMetric) })
                {
                    foreach (double eps in epsilons)
                    {
                        double step = eps > 0.0 ? eps : 1e-11;
                        var offsets = new (string Name, double Val)[]
                        {
                            ("b-2*d", bVal - 2.0 * step),
                            ("b-0.5*d", bVal - 0.5 * step),
                            ("b", bVal),
                            ("b+0.5*d", bVal + 0.5 * step),
                            ("b+2*d", bVal + 2.0 * step),
                        };

                        var cells = new List<string>();
                        foreach (var off in offsets)
                        {
                            bool ge = geEval.Evaluate(off.Val, bVal, eps);
                            bool lt = ltEval.Evaluate(off.Val, bVal, eps);
                            string flag = (ge && lt) ? "BOTH" : (!ge && !lt) ? "NEITHER" : ge ? "GE" : "LT";
                            cells.Add($"{off.Name}:{flag}(ge={ge},lt={lt})");
                        }
                        LogSpike($"[SPIKE][P4][Eval][{unitTag}] eps={eps:G}: {string.Join(" | ", cells)}");
                    }
                }

                // Part B: Live Wall + ParameterFilterElement probe across epsilons
                bool foundCleanPartition = false;
                var wallCats = new List<ElementId> { BuiltInCategory.OST_Walls.ToElementId() };
                var wallCommon = ParameterFilterUtilities.GetFilterableParametersInCommon(doc, wallCats);
                BuiltInParameter[] doubleCandidates =
                {
                    BuiltInParameter.WALL_USER_HEIGHT_PARAM,
                    BuiltInParameter.WALL_BASE_OFFSET,
                    BuiltInParameter.WALL_TOP_OFFSET,
                    BuiltInParameter.CURVE_ELEM_LENGTH,
                    BuiltInParameter.HOST_AREA_COMPUTED,
                    BuiltInParameter.HOST_VOLUME_COMPUTED,
                };
                foreach (BuiltInParameter cand in doubleCandidates)
                {
                    LogSpike($"[SPIKE][P4][WallDoubleParam] {cand} inCommon={wallCommon.Contains(cand.ToElementId())}");
                }

                // Prefer WALL_BASE_OFFSET (exact writable parameter), then CURVE_ELEM_LENGTH (exact line length)
                bool useLength = false;
                BuiltInParameter targetBip = BuiltInParameter.WALL_BASE_OFFSET;
                if (!wallCommon.Contains(targetBip.ToElementId()))
                {
                    targetBip = BuiltInParameter.CURVE_ELEM_LENGTH;
                    useLength = true;
                }
                Assert.IsTrue(wallCommon.Contains(targetBip.ToElementId()), $"Expected {targetBip} to be filterable on OST_Walls.");
                LogSpike($"[SPIKE][P4][LiveParam] Using {targetBip} (useLength={useLength})");
                ElementId targetPid = targetBip.ToElementId();

                Level? level = null;
                WallType? wallType = null;
                doc.ExecuteTransaction("Spike P4 Base Setup", FailurePipelines.ObserveOnly(), (Transaction _) =>
                {
                    level = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().FirstOrDefault() ?? Level.Create(doc, 0.0);
                    wallType = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().First(wt => wt.Kind == WallKind.Basic);
                });

                foreach (double eps in epsilons)
                {
                    double delta = eps > 0.0 ? eps : 1e-9;
                    var values = new (string Label, double V)[]
                    {
                        ("b-0.01", b - 0.01),
                        ("b-0.5*d", b - 0.5 * delta),
                        ("b", b),
                        ("b+0.5*d", b + 0.5 * delta),
                        ("b+0.01", b + 0.01),
                    };

                    var summary = new List<string>();
                    bool exactBInBucket1Only = false;
                    bool anyOverlap = false;
                    bool anyGap = false;

                    doc.ExecuteTransaction($"Spike P4 Live eps={eps:G}", FailurePipelines.ObserveOnly(), (Transaction _) =>
                    {
                        var testWalls = new List<(string Label, Wall Wall)>();
                        for (int i = 0; i < values.Length; i++)
                        {
                            double y = 100.0 * (Array.IndexOf(epsilons, eps) + 1) + i * 10.0;
                            double wallLen = useLength ? values[i].V : 10.0;
                            Wall w = Wall.Create(doc, Line.CreateBound(new XYZ(0, y, 0), new XYZ(wallLen, y, 0)), wallType!.Id, level!.Id, 10.0, 0.0, false, false);
                            if (!useLength)
                            {
                                w.get_Parameter(targetBip)!.Set(values[i].V);
                            }
                            testWalls.Add((values[i].Label, w));
                        }

                        var b0Filter = new LogicalAndFilter(
                            new ElementParameterFilter(new FilterDoubleRule(new ParameterValueProvider(targetPid), new FilterNumericGreaterOrEqual(), a, eps)),
                            new ElementParameterFilter(new FilterDoubleRule(new ParameterValueProvider(targetPid), new FilterNumericLess(), b, eps)));
                        var b1Filter = new LogicalAndFilter(
                            new ElementParameterFilter(new FilterDoubleRule(new ParameterValueProvider(targetPid), new FilterNumericGreaterOrEqual(), b, eps)),
                            new ElementParameterFilter(new FilterDoubleRule(new ParameterValueProvider(targetPid), new FilterNumericLess(), c, eps)));

                        string epsTag = eps.ToString("G").Replace("-", "m").Replace("+", "p").Replace(".", "_");
                        ParameterFilterElement pfe0 = ParameterFilterElement.Create(doc, $"Spike_P4_B0_{epsTag}", wallCats);
                        pfe0.SetElementFilter(b0Filter);
                        ParameterFilterElement pfe1 = ParameterFilterElement.Create(doc, $"Spike_P4_B1_{epsTag}", wallCats);
                        pfe1.SetElementFilter(b1Filter);

                        var universeIds = testWalls.Select(tw => tw.Wall.Id).ToList();
                        var inB0 = new HashSet<ElementId>(new FilteredElementCollector(doc, universeIds).OfCategory(BuiltInCategory.OST_Walls).WhereElementIsNotElementType().WherePasses(pfe0.GetElementFilter()).ToElementIds());
                        var inB1 = new HashSet<ElementId>(new FilteredElementCollector(doc, universeIds).OfCategory(BuiltInCategory.OST_Walls).WhereElementIsNotElementType().WherePasses(pfe1.GetElementFilter()).ToElementIds());

                        foreach (var tw in testWalls)
                        {
                            bool m0 = inB0.Contains(tw.Wall.Id);
                            bool m1 = inB1.Contains(tw.Wall.Id);
                            int count = (m0 ? 1 : 0) + (m1 ? 1 : 0);
                            if (count > 1) anyOverlap = true;
                            if (count == 0) anyGap = true;
                            if (tw.Label == "b" && !m0 && m1) exactBInBucket1Only = true;
                            summary.Add($"{tw.Label}:(B0={m0},B1={m1})");
                        }
                    });

                    LogSpike($"[SPIKE][P4][Live] eps={eps:G}: overlap={anyOverlap} gap={anyGap} bInB1Only={exactBInBucket1Only} | {string.Join(" | ", summary)}");
                    if (!anyOverlap && !anyGap && exactBInBucket1Only)
                    {
                        foundCleanPartition = true;
                    }
                }

                Assert.IsTrue(foundCleanPartition, "At least one epsilon configuration must cleanly partition exact boundary b into Bucket 1 only with zero gaps and zero overlaps.");

                // Part C: Integer range check [0, 10) and [10, 20)
                var intGe = new FilterNumericGreaterOrEqual();
                var intLt = new FilterNumericLess();
                bool intOk = true;
                var intCells = new List<string>();
                foreach (int v in new[] { 9, 10, 11 })
                {
                    bool in0 = intGe.Evaluate(v, 0) && intLt.Evaluate(v, 10);
                    bool in1 = intGe.Evaluate(v, 10) && intLt.Evaluate(v, 20);
                    int count = (in0 ? 1 : 0) + (in1 ? 1 : 0);
                    if (count != 1) intOk = false;
                    intCells.Add($"{v}:(B0={in0},B1={in1})");
                }
                LogSpike($"[SPIKE][P4][IntRange] ok={intOk} | {string.Join(" | ", intCells)}");
                Assert.IsTrue(intOk, "Integer [0, 10) and [10, 20) must partition cleanly.");
            });
        }
    }
}
