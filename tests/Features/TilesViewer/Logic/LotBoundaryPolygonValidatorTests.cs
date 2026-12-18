using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Services;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class LotBoundaryPolygonValidatorTests
    {
        [Test]
        public void ValidateAndNormalizeEnuRing_CcwQuad_ReturnsValidAndPreservesCcwWinding()
        {
            var input = new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 20.0, North = 0.0 },
                new EnuPoint2DPayload { East = 20.0, North = 15.0 },
                new EnuPoint2DPayload { East = 0.0, North = 15.0 }
            };

            LotBoundaryPolygonValidationResult result = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(input);

            Assert.IsTrue(result.IsValid);
            Assert.IsNull(result.ErrorMessage);
            Assert.AreEqual(4, result.NormalizedVerticesEnu.Count);
            Assert.Greater(ComputeSignedArea(result.NormalizedVerticesEnu), 0.0);
        }

        [Test]
        public void ValidateAndNormalizeEnuRing_CwQuadWithClosingAndDuplicateVertices_ReversesToCcwAndDeduplicates()
        {
            var input = new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 0.0, North = 15.0 },
                new EnuPoint2DPayload { East = 0.0001, North = 15.0 }, // near-duplicate
                new EnuPoint2DPayload { East = 20.0, North = 15.0 },
                new EnuPoint2DPayload { East = 20.0, North = 0.0 },
                new EnuPoint2DPayload { East = 0.0, North = 0.0 } // explicit closing duplicate
            };

            LotBoundaryPolygonValidationResult result = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(input);

            Assert.IsTrue(result.IsValid);
            Assert.AreEqual(4, result.NormalizedVerticesEnu.Count);
            Assert.Greater(ComputeSignedArea(result.NormalizedVerticesEnu), 0.0, "Normalized ring must be CCW.");
        }

        [Test]
        public void ValidateAndNormalizeEnuRing_ConcaveLShape_PreservesValidNonSelfIntersectingPolygon()
        {
            var input = new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 20.0, North = 0.0 },
                new EnuPoint2DPayload { East = 20.0, North = 10.0 },
                new EnuPoint2DPayload { East = 10.0, North = 10.0 },
                new EnuPoint2DPayload { East = 10.0, North = 20.0 },
                new EnuPoint2DPayload { East = 0.0, North = 20.0 }
            };

            LotBoundaryPolygonValidationResult result = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(input);

            Assert.IsTrue(result.IsValid);
            Assert.AreEqual(6, result.NormalizedVerticesEnu.Count);
            Assert.Greater(ComputeSignedArea(result.NormalizedVerticesEnu), 0.0);
        }

        [Test]
        public void ValidateAndNormalizeEnuRing_SelfIntersectingBowtie_RejectsWithErrorMessage()
        {
            var bowtie = new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 20.0, North = 20.0 },
                new EnuPoint2DPayload { East = 20.0, North = 0.0 },
                new EnuPoint2DPayload { East = 0.0, North = 20.0 }
            };

            LotBoundaryPolygonValidationResult result = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(bowtie);

            Assert.IsFalse(result.IsValid);
            Assert.IsNotEmpty(result.ErrorMessage);
            StringAssert.Contains("self-intersect", result.ErrorMessage!.ToLowerInvariant());
        }

        [Test]
        public void ValidateAndNormalizeEnuRing_TouchingNonAdjacentVertexOrPinch_RejectsAsSelfIntersecting()
        {
            // Polygon closes onto an earlier interior vertex (figure-8 pinch at (10,10))
            var figureEight = new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 10.0, North = 10.0 },
                new EnuPoint2DPayload { East = 20.0, North = 0.0 },
                new EnuPoint2DPayload { East = 20.0, North = 20.0 },
                new EnuPoint2DPayload { East = 10.0, North = 10.0 },
                new EnuPoint2DPayload { East = 0.0, North = 20.0 }
            };

            LotBoundaryPolygonValidationResult result = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(figureEight);

            Assert.IsFalse(result.IsValid);
            Assert.IsNotEmpty(result.ErrorMessage);
        }

        [Test]
        public void ValidateAndNormalizeEnuRing_CollinearOrTooFewOrNonFinite_RejectsCleanly()
        {
            LotBoundaryPolygonValidationResult tooFew = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 10.0, North = 0.0 }
            });
            Assert.IsFalse(tooFew.IsValid);

            LotBoundaryPolygonValidationResult collinear = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = 10.0, North = 0.0 },
                new EnuPoint2DPayload { East = 20.0, North = 0.0 }
            });
            Assert.IsFalse(collinear.IsValid);

            LotBoundaryPolygonValidationResult nan = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(new[]
            {
                new EnuPoint2DPayload { East = 0.0, North = 0.0 },
                new EnuPoint2DPayload { East = double.NaN, North = 0.0 },
                new EnuPoint2DPayload { East = 10.0, North = 10.0 }
            });
            Assert.IsFalse(nan.IsValid);
        }

        private static double ComputeSignedArea(IReadOnlyList<EnuPoint2DPayload> vertices)
        {
            double sum = 0.0;
            for (int i = 0; i < vertices.Count; i++)
            {
                EnuPoint2DPayload a = vertices[i];
                EnuPoint2DPayload b = vertices[(i + 1) % vertices.Count];
                sum += (a.East * b.North) - (b.East * a.North);
            }

            return 0.5 * sum;
        }
    }
}
