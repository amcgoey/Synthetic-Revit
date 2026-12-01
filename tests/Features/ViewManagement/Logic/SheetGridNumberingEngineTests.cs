using System;
using System.Collections.Generic;
using System.Linq;
using CsCheck;
using NUnit.Framework;
using Synthetic.Features.ViewManagement.Models;
using Synthetic.Features.ViewManagement.Services;

namespace SyntheticTests.Features.ViewManagement
{
    [TestFixture]
    [UnitTest]
    public class SheetGridNumberingEngineTests
    {
        [Test]
        public void BuildPlan_SingleViewportInPositiveCells_AssignsExpectedGridCell()
        {
            var spec = new SheetGridSpec(originX: 0.0, originY: 0.0, gridX: 1.0, gridY: 1.0);
            var inputs = new[]
            {
                new ViewportGridInput("vp-1", "Floor Plan", "1", x: 1.5, y: 1.5)
            };

            SheetGridNumberingPlan plan = SheetGridNumberingEngine.BuildPlan(spec, inputs);

            Assert.AreEqual(1, plan.Assignments.Count);
            Assert.AreEqual("B2", plan.Assignments[0].TargetDetailNumber);
            Assert.AreEqual("B2", plan.Assignments[0].BaseCellNumber);
            Assert.AreEqual("!!1", plan.Assignments[0].TemporaryDetailNumber);
            Assert.IsFalse(plan.Assignments[0].IsCollision);
            Assert.IsFalse(plan.Assignments[0].IsNegativeCoordinate);
            Assert.IsEmpty(plan.Collisions);
            Assert.IsEmpty(plan.NegativeCoordinateViewports);
        }

        [Test]
        public void BuildPlan_MultiLetterRowAndZeroNegativeRows_PreservesCellFormula()
        {
            var spec = new SheetGridSpec(originX: 0.0, originY: 0.0, gridX: 1.0, gridY: 1.0);
            var inputs = new[]
            {
                new ViewportGridInput("vp-aa", "View AA", "1", x: 0.5, y: 26.5),
                new ViewportGridInput("vp-zero", "View Zero", "2", x: 0.5, y: -0.5),
                new ViewportGridInput("vp-neg", "View Neg", "3", x: -1.5, y: -1.5)
            };

            SheetGridNumberingPlan plan = SheetGridNumberingEngine.BuildPlan(spec, inputs);
            var byKey = plan.Assignments.ToDictionary(a => a.ViewportKey);

            Assert.AreEqual("AA1", byKey["vp-aa"].TargetDetailNumber);
            Assert.AreEqual("!1", byKey["vp-zero"].TargetDetailNumber);
            Assert.AreEqual("-A-1", byKey["vp-neg"].TargetDetailNumber);
            Assert.AreEqual(1, plan.NegativeCoordinateViewports.Count);
            Assert.AreEqual("vp-neg", plan.NegativeCoordinateViewports[0].ViewportKey);
        }

        [Test]
        public void BuildPlan_ZeroBandVsNegativeGridCoordinates_OnlyFlagsNegativeGridCells()
        {
            var spec = new SheetGridSpec(originX: 0.0, originY: 0.0, gridX: 1.0, gridY: 1.0);
            var inputs = new[]
            {
                new ViewportGridInput("vp-zero-col", "Zero Col", "1", x: -0.5, y: 0.5),
                new ViewportGridInput("vp-zero-row", "Zero Row", "2", x: 0.5, y: -0.5),
                new ViewportGridInput("vp-neg-col", "Neg Col", "3", x: -1.5, y: 0.5),
                new ViewportGridInput("vp-neg-row", "Neg Row", "4", x: 0.5, y: -1.5)
            };

            SheetGridNumberingPlan plan = SheetGridNumberingEngine.BuildPlan(spec, inputs);
            var byKey = plan.Assignments.ToDictionary(a => a.ViewportKey);

            Assert.AreEqual("A0", byKey["vp-zero-col"].TargetDetailNumber);
            Assert.IsFalse(byKey["vp-zero-col"].IsNegativeCoordinate);

            Assert.AreEqual("!1", byKey["vp-zero-row"].TargetDetailNumber);
            Assert.IsFalse(byKey["vp-zero-row"].IsNegativeCoordinate);

            Assert.AreEqual("A-1", byKey["vp-neg-col"].TargetDetailNumber);
            Assert.IsTrue(byKey["vp-neg-col"].IsNegativeCoordinate);

            Assert.AreEqual("-A1", byKey["vp-neg-row"].TargetDetailNumber);
            Assert.IsTrue(byKey["vp-neg-row"].IsNegativeCoordinate);

            CollectionAssert.AreEquivalent(
                new[] { "vp-neg-col", "vp-neg-row" },
                plan.NegativeCoordinateViewports.Select(v => v.ViewportKey).ToArray());
        }

        [Test]
        public void BuildPlan_SameCellCollisionTieBreak_OrdersByViewXBeforeViewY()
        {
            var spec = new SheetGridSpec(originX: 0.0, originY: 0.0, gridX: 1.0, gridY: 1.0);
            var inputs = new[]
            {
                new ViewportGridInput("vp-larger-x-smaller-y", "Larger X", "1", x: 0.8, y: 0.2),
                new ViewportGridInput("vp-smaller-x-larger-y", "Smaller X", "2", x: 0.2, y: 0.8)
            };

            SheetGridNumberingPlan plan = SheetGridNumberingEngine.BuildPlan(spec, inputs);
            var byKey = plan.Assignments.ToDictionary(a => a.ViewportKey);

            Assert.AreEqual("A1.1", byKey["vp-smaller-x-larger-y"].TargetDetailNumber);
            Assert.AreEqual("A1.2", byKey["vp-larger-x-smaller-y"].TargetDetailNumber);
        }

        [Test]
        public void BuildPlan_SameCellCollisionsAndReservedNumbers_DisambiguatesDeterministically()
        {
            var spec = new SheetGridSpec(
                originX: 0.0,
                originY: 0.0,
                gridX: 1.0,
                gridY: 1.0,
                reservedDetailNumbers: new[] { "A1", "B2.1", "!!1" });

            var inputs = new[]
            {
                new ViewportGridInput("vp-reserved", "Plan A1", "!!1", x: 0.5, y: 0.5),
                new ViewportGridInput("vp-b2-first", "Plan B2a", "2", x: 1.2, y: 1.2),
                new ViewportGridInput("vp-b2-second", "Plan B2b", "3", x: 1.4, y: 1.4)
            };

            SheetGridNumberingPlan plan = SheetGridNumberingEngine.BuildPlan(spec, inputs);
            var byKey = plan.Assignments.ToDictionary(a => a.ViewportKey);

            Assert.AreEqual("A1.1", byKey["vp-reserved"].TargetDetailNumber);
            Assert.IsTrue(byKey["vp-reserved"].IsCollision);

            Assert.AreEqual("B2.2", byKey["vp-b2-first"].TargetDetailNumber);
            Assert.AreEqual("B2.3", byKey["vp-b2-second"].TargetDetailNumber);
            Assert.IsTrue(byKey["vp-b2-first"].IsCollision);
            Assert.IsTrue(byKey["vp-b2-second"].IsCollision);

            Assert.AreEqual(3, plan.Collisions.Count);
            CollectionAssert.DoesNotContain(
                plan.Assignments.Select(a => a.TemporaryDetailNumber),
                "!!1");
        }

        [Test]
        public void SpecAndInput_NegativeZeroAndInvalidNumbers_ValidateAndNormalize()
        {
            var spec = new SheetGridSpec(-0.0, -0.0, 1.0, 1.0);
            var input = new ViewportGridInput("vp-0", "Plan", "1", -0.0, -0.0);

            Assert.IsFalse(double.IsNegativeInfinity(1.0 / spec.OriginX));
            Assert.IsFalse(double.IsNegativeInfinity(1.0 / spec.OriginY));
            Assert.IsFalse(double.IsNegativeInfinity(1.0 / input.X));
            Assert.IsFalse(double.IsNegativeInfinity(1.0 / input.Y));

            SheetGridNumberingPlan plan = SheetGridNumberingEngine.BuildPlan(spec, new[] { input });
            Assert.AreEqual("A1", plan.Assignments[0].TargetDetailNumber);
            Assert.IsEmpty(plan.NegativeCoordinateViewports);

            Assert.Throws<ArgumentOutOfRangeException>(() => new SheetGridSpec(double.NaN, 0.0, 1.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SheetGridSpec(0.0, double.PositiveInfinity, 1.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SheetGridSpec(0.0, 0.0, 0.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SheetGridSpec(0.0, 0.0, 1.0, -1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ViewportGridInput("vp", "V", "1", double.NaN, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                SheetGridNumberingEngine.CalculateViewNumber(1e300, 0.0, 1e-10, 1.0, 0.0, 0.0));
        }

        [Test]
        public void BuildPlan_CsCheckProperties_NoDuplicatesAndPermutationInvariant()
        {
            Gen<double> genCoord = Gen.Double[-50.0, 50.0];
            Gen<double> genSpacing = Gen.Double[0.1, 20.0];
            Gen<ViewportGridInput[]> genInputs = Gen.Select(genCoord, genCoord)
                .Array[1, 15]
                .Select(coords => coords
                    .Select((pt, idx) => new ViewportGridInput(
                        $"vp-{idx}",
                        $"View {idx}",
                        (idx + 1).ToString(),
                        pt.Item1,
                        pt.Item2))
                    .ToArray());

            Gen.Select(genCoord, genCoord, genSpacing, genSpacing, genInputs, Gen.Int)
                .Sample((ox, oy, gx, gy, inputs, seed) =>
                {
                    var spec = new SheetGridSpec(ox, oy, gx, gy, new[] { "A1", "B2", "!!1" });
                    SheetGridNumberingPlan plan = SheetGridNumberingEngine.BuildPlan(spec, inputs);

                    var targets = plan.Assignments.Select(a => a.TargetDetailNumber).ToList();
                    var temps = plan.Assignments.Select(a => a.TemporaryDetailNumber).ToList();

                    Assert.AreEqual(inputs.Length, targets.Distinct(StringComparer.OrdinalIgnoreCase).Count());
                    Assert.AreEqual(inputs.Length, temps.Distinct(StringComparer.OrdinalIgnoreCase).Count());
                    foreach (string reserved in spec.ReservedDetailNumbers)
                    {
                        CollectionAssert.DoesNotContain(targets, reserved);
                        CollectionAssert.DoesNotContain(temps, reserved);
                    }

                    var rng = new Random(seed);
                    ViewportGridInput[] shuffled = inputs.OrderBy(_ => rng.Next()).ToArray();
                    SheetGridNumberingPlan shuffledPlan = SheetGridNumberingEngine.BuildPlan(spec, shuffled);

                    var expectedByKey = plan.Assignments.ToDictionary(a => a.ViewportKey, a => a.TargetDetailNumber);
                    var actualByKey = shuffledPlan.Assignments.ToDictionary(a => a.ViewportKey, a => a.TargetDetailNumber);
                    CollectionAssert.AreEquivalent(expectedByKey, actualByKey);
                }, iter: 200);
        }
    }
}
