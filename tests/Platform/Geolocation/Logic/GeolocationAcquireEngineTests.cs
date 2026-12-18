using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Platform.Geolocation;

namespace SyntheticTests.Platform.Geolocation
{
    [TestFixture]
    [UnitTest]
    public class GeolocationAcquireEngineTests
    {
        [Test]
        public void GetSelectableCandidates_ExcludesAnchorlessCorruptAndNewerSchema()
        {
            var candidates = new[]
            {
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.LinkedModel,
                    DocumentTitle = "ValidLink.rvt",
                    StorageState = GeolocationStorageState.Valid,
                    StoredSchemaVersion = 1,
                    StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 37.77, LongitudeDegrees = -122.42 }
                },
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.LinkedModel,
                    DocumentTitle = "NoAnchorLink.rvt",
                    StorageState = GeolocationStorageState.None
                },
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.LinkedModel,
                    DocumentTitle = "CorruptLink.rvt",
                    StorageState = GeolocationStorageState.CorruptAnchor
                },
                new GeolocationAcquireCandidate
                {
                    SourceKind = GeolocationSourceKind.OpenUnlinkedDocument,
                    DocumentTitle = "NewerSchemaOpen.rvt",
                    StorageState = GeolocationStorageState.NewerSchemaVersion,
                    StoredSchemaVersion = 2
                }
            };

            IReadOnlyList<GeolocationAcquireCandidate> selectable =
                GeolocationAcquireEngine.GetSelectableCandidates(candidates);

            Assert.AreEqual(1, selectable.Count);
            Assert.AreEqual("ValidLink.rvt", selectable[0].DocumentTitle);
        }

        [Test]
        public void AcquireFromCandidate_SharedLink_CopiesSharedAnchorAndProjectsLocalReferenceZ()
        {
            // Host internal origin is at Shared Z = +100 ft (Level-Based Shared Site offset)
            var hostContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                DocumentTitle = "Host.rvt",
                SharedToInternalTransform = CreateSharedToInternal(0.0, 0.0, 100.0, 0.0)
            };

            // Link internal origin is at Shared Z = +10 ft; Link ReferenceLevelInternalZFeet = 5 ft => Shared Z = 15 ft
            // Placed in Host at Link Internal (0,0,0) -> Host Internal (0, 0, -90), so Link LocalRef (5 ft) -> Host Internal -85 ft
            var linkAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060,
                AnchorSharedEastFeet = 500.0,
                AnchorSharedNorthFeet = 1200.0,
                TrueNorthAngleDegrees = 18.5,
                HeadingOverrideDegrees = 1.75,
                GridConvergenceDegrees = -0.5,
                Provenance = "NativeSiteLocation",
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Site Datum",
                ReferenceLevelInternalZFeet = 5.0,
                GroundElevationAslMeters = 25.0,
                VerticalNudgeMeters = 0.25,
                LotBoundaries = new[]
                {
                    new LotBoundaryPolygon
                    {
                        Id = "lot-1",
                        Name = "Parcel A",
                        Vertices = new[]
                        {
                            new LotBoundaryVertex(100.0, 200.0),
                            new LotBoundaryVertex(300.0, 200.0),
                            new LotBoundaryVertex(300.0, 400.0)
                        }
                    }
                }
            };

            var candidate = new GeolocationAcquireCandidate
            {
                SourceKind = GeolocationSourceKind.LinkedModel,
                DocumentTitle = "SiteModel.rvt",
                DocumentUniqueId = "site-uid-1",
                LinkInstanceName = "SiteModel.rvt : 1",
                IsSharedCoordinates = true,
                StorageState = GeolocationStorageState.Valid,
                StoredSchemaVersion = 1,
                StoredAnchor = linkAnchor,
                LinkInstanceTransform = new GeolocationTransform3D(
                    new GeolocationVector3D(0.0, 0.0, -90.0),
                    GeolocationVector3D.UnitX,
                    GeolocationVector3D.UnitY,
                    GeolocationVector3D.UnitZ),
                SharedToInternalTransform = CreateSharedToInternal(0.0, 0.0, 10.0, 0.0)
            };

            GeolocationAcquireOutcome outcome = GeolocationAcquireEngine.AcquireFromCandidate(hostContext, candidate);

            Assert.IsTrue(outcome.Succeeded);
            Assert.IsFalse(outcome.RequiresUnlinkedConfirmation);
            Assert.IsNotNull(outcome.AcquiredAnchor);
            GeolocationAnchor acquired = outcome.AcquiredAnchor!;

            Assert.IsFalse(acquired.NeedsRefinement);
            Assert.AreEqual(40.7128, acquired.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-74.0060, acquired.LongitudeDegrees, 1e-9);
            Assert.AreEqual(500.0, acquired.AnchorSharedEastFeet, 1e-9);
            Assert.AreEqual(1200.0, acquired.AnchorSharedNorthFeet, 1e-9);
            Assert.AreEqual(18.5, acquired.TrueNorthAngleDegrees, 1e-9);
            Assert.AreEqual(1.75, acquired.HeadingOverrideDegrees);
            Assert.AreEqual(-0.5, acquired.GridConvergenceDegrees);
            Assert.AreEqual("NativeSiteLocation", acquired.Provenance);
            Assert.AreEqual(-85.0, acquired.ReferenceLevelInternalZFeet, 1e-9);
            Assert.AreEqual("Site Datum", acquired.ReferenceLevelName);
            Assert.AreEqual(25.0, acquired.GroundElevationAslMeters, 1e-9);
            Assert.AreEqual(0.25, acquired.VerticalNudgeMeters, 1e-9);
            Assert.AreEqual("SiteModel.rvt", acquired.SourceModelTitle);
            Assert.AreEqual("site-uid-1", acquired.SourceDocumentUniqueId);
            Assert.AreEqual(1, acquired.LotBoundaries.Count);
            Assert.AreEqual(100.0, acquired.LotBoundaries[0].Vertices[0].EastFeet, 1e-9);
            Assert.AreEqual(200.0, acquired.LotBoundaries[0].Vertices[0].NorthFeet, 1e-9);
        }

        [Test]
        public void AcquireFromCandidate_UnsharedLink_ProjectsVia3TransformChainAndPreservesWgs84LotBoundaries()
        {
            // Host: Internal Origin at Host Shared (1000, 2000, 50), Native True North = 15 deg
            var hostContext = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                DocumentTitle = "Host.rvt",
                NativeTrueNorthDegrees = 15.0,
                ActiveLocationEastWestFeet = 1000.0,
                ActiveLocationNorthSouthFeet = 2000.0,
                ActiveLocationElevationFeet = 50.0,
                SharedToInternalTransform = CreateSharedToInternal(1000.0, 2000.0, 50.0, 15.0)
            };

            // Link: Internal Origin at Link Shared (100, 200, 10), Native True North = 10 deg
            // Link Anchor at Link Shared (100, 200), TrueNorth = 10 deg, LocalRef Z = 5 ft
            var linkAnchor = new GeolocationAnchor
            {
                SchemaVersion = 1,
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                AnchorSharedEastFeet = 100.0,
                AnchorSharedNorthFeet = 200.0,
                TrueNorthAngleDegrees = 10.0,
                HeadingOverrideDegrees = -3.25,
                GridConvergenceDegrees = 0.85,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Link Ground",
                ReferenceLevelInternalZFeet = 5.0,
                GroundElevationAslMeters = 12.0,
                LotBoundariesEnabled = false,
                LotBoundaries = new[]
                {
                    new LotBoundaryPolygon
                    {
                        Id = "lot-unshared",
                        Name = "Lot 1",
                        IsEnabled = false,
                        Vertices = new[]
                        {
                            new LotBoundaryVertex(150.0, 250.0),
                            new LotBoundaryVertex(250.0, 250.0),
                            new LotBoundaryVertex(250.0, 350.0)
                        }
                    }
                }
            };

            // Link instance placed in Host Internal at (20, 30, -40) rotated +30 deg CCW
            GeolocationTransform3D linkInst = CreateRotationZ(30.0, 20.0, 30.0, -40.0);
            GeolocationTransform3D linkTotal = CreateSharedToInternal(100.0, 200.0, 10.0, 10.0);

            var candidate = new GeolocationAcquireCandidate
            {
                SourceKind = GeolocationSourceKind.LinkedModel,
                DocumentTitle = "UnsharedLink.rvt",
                DocumentUniqueId = "unshared-uid",
                IsSharedCoordinates = false,
                StorageState = GeolocationStorageState.Valid,
                StoredSchemaVersion = 1,
                StoredAnchor = linkAnchor,
                NativeTrueNorthDegrees = 10.0,
                LinkInstanceTransform = linkInst,
                SharedToInternalTransform = linkTotal
            };

            GeolocationAcquireOutcome outcome = GeolocationAcquireEngine.AcquireFromCandidate(hostContext, candidate);

            Assert.IsTrue(outcome.Succeeded);
            Assert.IsFalse(outcome.RequiresUnlinkedConfirmation);
            GeolocationAnchor acquired = outcome.AcquiredAnchor!;

            Assert.IsTrue(acquired.NeedsRefinement);
            Assert.AreEqual(-3.25, acquired.HeadingOverrideDegrees);
            Assert.AreEqual(0.85, acquired.GridConvergenceDegrees);
            Assert.AreEqual("Acquired", acquired.Provenance);
            Assert.AreEqual("UnsharedLink.rvt", acquired.SourceModelTitle);
            Assert.AreEqual("unshared-uid", acquired.SourceDocumentUniqueId);
            Assert.AreEqual(-35.0, acquired.ReferenceLevelInternalZFeet, 1e-6);
            Assert.IsFalse(acquired.LotBoundariesEnabled);
            Assert.IsFalse(acquired.LotBoundaries[0].IsEnabled);

            // Verify physical alignment: Link Internal (0, 0, 5) and Host Internal (20, 30, -35)
            // must map to the exact same WGS84 coordinate!
            var linkFrame = new GeolocationFrame(
                linkAnchor,
                internalOriginSharedEastFeet: 100.0,
                internalOriginSharedNorthFeet: 200.0,
                internalOriginSharedElevationFeet: 10.0,
                nativeTrueNorthDegrees: 10.0);

            var hostFrame = new GeolocationFrame(
                acquired,
                internalOriginSharedEastFeet: 1000.0,
                internalOriginSharedNorthFeet: 2000.0,
                internalOriginSharedElevationFeet: 50.0,
                nativeTrueNorthDegrees: 15.0);

            Wgs84Coordinate expectedWgs84 = linkFrame.RevitInternalToWgs84(new GeoPoint3D(10.0, 0.0, 5.0));
            GeolocationVector3D hostIntPt = linkInst.OfPoint(new GeolocationVector3D(10.0, 0.0, 5.0));
            Wgs84Coordinate actualWgs84 = hostFrame.RevitInternalToWgs84(new GeoPoint3D(hostIntPt.X, hostIntPt.Y, hostIntPt.Z));

            Assert.AreEqual(expectedWgs84.LatitudeDegrees, actualWgs84.LatitudeDegrees, 1e-8);
            Assert.AreEqual(expectedWgs84.LongitudeDegrees, actualWgs84.LongitudeDegrees, 1e-8);
            Assert.AreEqual(expectedWgs84.EllipsoidHeightMeters, actualWgs84.EllipsoidHeightMeters, 1e-6);

            // Verify LotBoundaries preserve WGS84 parcel coordinates
            for (int i = 0; i < linkAnchor.LotBoundaries[0].Vertices.Count; i++)
            {
                LotBoundaryVertex lv = linkAnchor.LotBoundaries[0].Vertices[i];
                LotBoundaryVertex hv = acquired.LotBoundaries[0].Vertices[i];
                Wgs84Coordinate linkVertexWgs84 = linkFrame.RevitSharedToWgs84(new GeoPoint3D(lv.EastFeet, lv.NorthFeet, 15.0));
                Wgs84Coordinate hostVertexWgs84 = hostFrame.RevitSharedToWgs84(new GeoPoint3D(hv.EastFeet, hv.NorthFeet, 15.0));

                Assert.AreEqual(linkVertexWgs84.LatitudeDegrees, hostVertexWgs84.LatitudeDegrees, 1e-8);
                Assert.AreEqual(linkVertexWgs84.LongitudeDegrees, hostVertexWgs84.LongitudeDegrees, 1e-8);
            }
        }

        [Test]
        public void AcquireFromCandidate_MirroredLink_RejectsWithWarning()
        {
            var hostContext = new GeolocationReadContextOutcome { Succeeded = true };
            var candidate = new GeolocationAcquireCandidate
            {
                SourceKind = GeolocationSourceKind.LinkedModel,
                DocumentTitle = "MirroredLink.rvt",
                StorageState = GeolocationStorageState.Valid,
                StoredSchemaVersion = 1,
                StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 37.0, LongitudeDegrees = -122.0 },
                HasReflection = true,
                LinkInstanceTransform = new GeolocationTransform3D(
                    GeolocationVector3D.Zero,
                    new GeolocationVector3D(-1.0, 0.0, 0.0),
                    GeolocationVector3D.UnitY,
                    GeolocationVector3D.UnitZ)
            };

            GeolocationAcquireOutcome outcome = GeolocationAcquireEngine.AcquireFromCandidate(hostContext, candidate);

            Assert.IsFalse(outcome.Succeeded);
            Assert.IsNull(outcome.AcquiredAnchor);
            Assert.IsNotNull(outcome.ErrorMessage);
            StringAssert.Contains("mirror", outcome.ErrorMessage!.ToLowerInvariant());
        }

        [Test]
        public void AcquireFromCandidate_OpenUnlinkedDocument_RequiresConfirmationAndFlagsNeedsRefinement()
        {
            var hostContext = new GeolocationReadContextOutcome { Succeeded = true };
            var candidate = new GeolocationAcquireCandidate
            {
                SourceKind = GeolocationSourceKind.OpenUnlinkedDocument,
                DocumentTitle = "OtherProject.rvt",
                DocumentUniqueId = "open-uid-1",
                StorageState = GeolocationStorageState.Valid,
                StoredSchemaVersion = 1,
                StoredAnchor = new GeolocationAnchor
                {
                    LatitudeDegrees = 51.5074,
                    LongitudeDegrees = -0.1278,
                    AnchorSharedEastFeet = 250.0,
                    AnchorSharedNorthFeet = 750.0,
                    TrueNorthAngleDegrees = 5.0
                }
            };

            GeolocationAcquireOutcome outcome = GeolocationAcquireEngine.AcquireFromCandidate(hostContext, candidate);

            Assert.IsTrue(outcome.Succeeded);
            Assert.IsTrue(outcome.RequiresUnlinkedConfirmation);
            Assert.AreEqual("Unlinked model — Shared Coordinates assumed identical", outcome.WarningMessage);
            Assert.IsNotNull(outcome.AcquiredAnchor);
            Assert.IsTrue(outcome.AcquiredAnchor!.NeedsRefinement);
            Assert.AreEqual("OtherProject.rvt", outcome.AcquiredAnchor.SourceModelTitle);
            Assert.AreEqual("open-uid-1", outcome.AcquiredAnchor.SourceDocumentUniqueId);
            Assert.AreEqual(51.5074, outcome.AcquiredAnchor.LatitudeDegrees, 1e-9);
        }

        private static GeolocationTransform3D CreateSharedToInternal(double eastWest, double northSouth, double elev, double angleDeg)
        {
            double rad = angleDeg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            return new GeolocationTransform3D(
                new GeolocationVector3D((-cos * eastWest) - (sin * northSouth), (sin * eastWest) - (cos * northSouth), -elev),
                new GeolocationVector3D(cos, -sin, 0.0),
                new GeolocationVector3D(sin, cos, 0.0),
                GeolocationVector3D.UnitZ);
        }

        private static GeolocationTransform3D CreateRotationZ(double angleDeg, double tx, double ty, double tz)
        {
            double rad = angleDeg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            return new GeolocationTransform3D(
                new GeolocationVector3D(tx, ty, tz),
                new GeolocationVector3D(cos, sin, 0.0),
                new GeolocationVector3D(-sin, cos, 0.0),
                GeolocationVector3D.UnitZ);
        }
    }
}
