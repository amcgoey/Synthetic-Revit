using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using NUnit.Framework;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Geolocation
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class GeolocationAcquireRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ReadContext_EnumeratesOpenUnlinkedProjectAndExcludesSelfAndFamilyDocs()
        {
            Document hostDoc = NewTrackedProjectDocument();
            Document otherDoc = NewTrackedProjectDocument();
            Document? familyDoc = null;
            string familyTemplate = FindFamilyTemplatePath();
            if (!string.IsNullOrEmpty(familyTemplate))
            {
                familyDoc = TrackDocument(App.NewFamilyDocument(familyTemplate));
            }

            var otherAdapter = new RevitGeolocationAdapter(otherDoc);
            GeolocationMutationOutcome saveOutcome = otherAdapter.SaveAnchor(new GeolocationAnchor
            {
                LatitudeDegrees = 51.5074,
                LongitudeDegrees = -0.1278,
                AnchorSharedEastFeet = 100.0,
                AnchorSharedNorthFeet = 200.0,
                TrueNorthAngleDegrees = 5.0
            });
            Assert.IsTrue(saveOutcome.Succeeded);

            var hostAdapter = new RevitGeolocationAdapter(hostDoc);
            GeolocationReadContextOutcome context = hostAdapter.ReadContext();

            Assert.IsTrue(context.Succeeded);
            Assert.IsFalse(context.AcquireCandidates.Any(c =>
                string.Equals(c.DocumentTitle, hostDoc.Title, StringComparison.OrdinalIgnoreCase)));
            if (familyDoc != null)
            {
                Assert.IsFalse(context.AcquireCandidates.Any(c =>
                    string.Equals(c.DocumentTitle, familyDoc.Title, StringComparison.OrdinalIgnoreCase)));
            }

            GeolocationAcquireCandidate? openCandidate = context.AcquireCandidates.FirstOrDefault(c =>
                c.SourceKind == GeolocationSourceKind.OpenUnlinkedDocument &&
                string.Equals(c.DocumentTitle, otherDoc.Title, StringComparison.OrdinalIgnoreCase));
            Assert.IsNotNull(openCandidate);
            Assert.IsTrue(openCandidate!.HasValidAnchor);

            GeolocationAcquireOutcome acquireOutcome =
                GeolocationAcquireEngine.AcquireFromCandidate(context, openCandidate);
            Assert.IsTrue(acquireOutcome.Succeeded);
            Assert.IsTrue(acquireOutcome.RequiresUnlinkedConfirmation);
            Assert.AreEqual(GeolocationAcquireEngine.UnlinkedModelConfirmationWarning, acquireOutcome.WarningMessage);
            Assert.IsTrue(acquireOutcome.AcquiredAnchor!.NeedsRefinement);
            Assert.AreEqual(51.5074, acquireOutcome.AcquiredAnchor.LatitudeDegrees, 1e-9);
        }

        [Test]
        public void ReadContext_UnsharedLoadedLink_ProjectsVia3TransformChainAndZOffset()
        {
            string linkPath = GetTempFilePath("UnsharedLink_367.rvt");
            Document linkDoc = NewTrackedProjectDocument();
            var linkAdapter = new RevitGeolocationAdapter(linkDoc);
            var linkAnchor = new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                AnchorSharedEastFeet = 50.0,
                AnchorSharedNorthFeet = 75.0,
                TrueNorthAngleDegrees = 0.0,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Link Ground",
                ReferenceLevelInternalZFeet = 5.0,
                GroundElevationAslMeters = 10.0,
                LotBoundaries = new[]
                {
                    new LotBoundaryPolygon
                    {
                        Id = "p1",
                        Name = "Lot",
                        Vertices = new[]
                        {
                            new LotBoundaryVertex(50.0, 75.0),
                            new LotBoundaryVertex(150.0, 75.0),
                            new LotBoundaryVertex(150.0, 175.0)
                        }
                    }
                }
            };
            Assert.IsTrue(linkAdapter.SaveAnchor(linkAnchor).Succeeded);
            linkDoc.SaveAs(linkPath, new SaveAsOptions { OverwriteExistingFile = true });
            linkDoc.Close(false);

            Document hostDoc = NewTrackedProjectDocument();
            RevitLinkInstance? linkInstance = null;
            hostDoc.ExecuteTransaction("Link Unshared Model", FailurePipelines.ObserveOnly(), () =>
            {
                ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(linkPath);
                LinkLoadResult loadResult = RevitLinkType.Create(hostDoc, modelPath, new RevitLinkOptions(false));
                linkInstance = RevitLinkInstance.Create(hostDoc, loadResult.ElementId);
                ElementTransformUtils.MoveElement(hostDoc, linkInstance.Id, new XYZ(10.0, 20.0, -15.0));
                Line axis = Line.CreateBound(new XYZ(10.0, 20.0, -15.0), new XYZ(10.0, 20.0, 5.0));
                ElementTransformUtils.RotateElement(hostDoc, linkInstance.Id, axis, 30.0 * Math.PI / 180.0);
            });

            var hostAdapter = new RevitGeolocationAdapter(hostDoc);
            GeolocationReadContextOutcome context = hostAdapter.ReadContext();

            GeolocationAcquireCandidate? candidate = context.AcquireCandidates.FirstOrDefault(c =>
                c.SourceKind == GeolocationSourceKind.LinkedModel &&
                c.DocumentTitle.IndexOf("UnsharedLink_367", StringComparison.OrdinalIgnoreCase) >= 0);

            Assert.IsNotNull(candidate);
            Assert.IsFalse(candidate!.IsSharedCoordinates);
            Assert.IsTrue(candidate.HasValidAnchor);
            Assert.IsFalse(candidate.HasReflection);

            GeolocationAcquireOutcome acquired = GeolocationAcquireEngine.AcquireFromCandidate(context, candidate);
            Assert.IsTrue(acquired.Succeeded);
            Assert.IsFalse(acquired.RequiresUnlinkedConfirmation);
            Assert.IsTrue(acquired.AcquiredAnchor!.NeedsRefinement);
            Assert.AreEqual(-10.0, acquired.AcquiredAnchor.ReferenceLevelInternalZFeet, 1e-6);

            // Verify Smart Auto-Seed also picks up this linked anchor automatically
            GeolocationAutoSeedResult autoSeed = GeolocationAutoSeeder.SeedFromNativeContext(context);
            Assert.AreEqual(AutoSeedProvenance.LinkedModelAnchor, autoSeed.Provenance);
            Assert.IsTrue(autoSeed.DraftAnchor.NeedsRefinement);
        }

        [Test]
        public void ReadContext_SharedLoadedLinkWithZOffset_DetectsSharedCoordinatesAndAligns()
        {
            string sitePath = GetTempFilePath("SharedSite_367.rvt");
            Document siteDoc = NewTrackedProjectDocument();
            siteDoc.ExecuteTransaction("Set Site Project Position", FailurePipelines.ObserveOnly(), () =>
            {
#if REVIT2023
                ProjectPosition pos = siteDoc.Application.Create.NewProjectPosition(100.0, 200.0, 10.0, 0.0);
#else
                var pos = new ProjectPosition(100.0, 200.0, 10.0, 0.0);
#endif
                siteDoc.ActiveProjectLocation.SetProjectPosition(XYZ.Zero, pos);
            });
            var siteAdapter = new RevitGeolocationAdapter(siteDoc);
            Assert.IsTrue(siteAdapter.SaveAnchor(new GeolocationAnchor
            {
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060,
                AnchorSharedEastFeet = 200.0,
                AnchorSharedNorthFeet = 300.0,
                TrueNorthAngleDegrees = 0.0,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Site Datum",
                ReferenceLevelInternalZFeet = 4.0,
                GroundElevationAslMeters = 15.0
            }).Succeeded);
            siteDoc.SaveAs(sitePath, new SaveAsOptions { OverwriteExistingFile = true });
            siteDoc.Close(false);

            Document hostDoc = NewTrackedProjectDocument();
            RevitLinkInstance? linkInstance = null;
            hostDoc.ExecuteTransaction("Link Shared Model", FailurePipelines.ObserveOnly(), () =>
            {
                ModelPath modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(sitePath);
                LinkLoadResult loadResult = RevitLinkType.Create(hostDoc, modelPath, new RevitLinkOptions(false));
                linkInstance = RevitLinkInstance.Create(hostDoc, loadResult.ElementId);
                ElementTransformUtils.MoveElement(hostDoc, linkInstance.Id, new XYZ(0.0, 0.0, -20.0));
            });

            hostDoc.ExecuteTransaction("Acquire Shared Coordinates", FailurePipelines.ObserveOnly(), () =>
            {
                hostDoc.AcquireCoordinates(linkInstance!.Id);
            });

            var hostAdapter = new RevitGeolocationAdapter(hostDoc);
            GeolocationReadContextOutcome context = hostAdapter.ReadContext();

            GeolocationAcquireCandidate? candidate = context.AcquireCandidates.FirstOrDefault(c =>
                c.SourceKind == GeolocationSourceKind.LinkedModel &&
                c.DocumentTitle.IndexOf("SharedSite_367", StringComparison.OrdinalIgnoreCase) >= 0);

            Parameter? p = linkInstance!.get_Parameter(BuiltInParameter.GEO_LOCATION);
            Assert.IsNotNull(candidate);
            Assert.IsTrue(
                candidate!.IsSharedCoordinates,
                $"Expected IsSharedCoordinates=true. Name='{linkInstance.Name}', StorageType={p?.StorageType}, Id={p?.AsElementId()}, Val='{p?.AsValueString()}', Str='{p?.AsString()}'");
            Assert.IsTrue(candidate.HasValidAnchor);

            GeolocationAcquireOutcome acquired = GeolocationAcquireEngine.AcquireFromCandidate(context, candidate);
            Assert.IsTrue(acquired.Succeeded);
            Assert.IsFalse(acquired.AcquiredAnchor!.NeedsRefinement);
            Assert.AreEqual(40.7128, acquired.AcquiredAnchor.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-16.0, acquired.AcquiredAnchor.ReferenceLevelInternalZFeet, 1e-6);
        }

        [Test]
        public void ReadContext_AnchorlessAndNewerSchemaCandidates_ExcludedFromSelectable()
        {
            Document hostDoc = NewTrackedProjectDocument();
            Document anchorlessDoc = NewTrackedProjectDocument();
            Document newerSchemaDoc = NewTrackedProjectDocument();

            newerSchemaDoc.ExecuteTransaction("Write Newer Schema Anchor", FailurePipelines.ObserveOnly(), () =>
            {
                Schema schema = SyntheticGeolocationStorage.GetOrCreateSchema();
                DataStorage storage = DataStorage.Create(newerSchemaDoc);
                storage.Name = SyntheticGeolocationStorage.DataStorageName;
                var entity = new Entity(schema);
                entity.Set(schema.GetField(SyntheticGeolocationStorage.JsonDataFieldName), "{\"SchemaVersion\":99}");
                storage.SetEntity(entity);
            });

            var hostAdapter = new RevitGeolocationAdapter(hostDoc);
            GeolocationReadContextOutcome context = hostAdapter.ReadContext();

            GeolocationAcquireCandidate? anchorlessCandidate = context.AcquireCandidates.FirstOrDefault(c =>
                string.Equals(c.DocumentTitle, anchorlessDoc.Title, StringComparison.OrdinalIgnoreCase));
            GeolocationAcquireCandidate? newerCandidate = context.AcquireCandidates.FirstOrDefault(c =>
                string.Equals(c.DocumentTitle, newerSchemaDoc.Title, StringComparison.OrdinalIgnoreCase));

            Assert.IsNotNull(anchorlessCandidate);
            Assert.IsFalse(anchorlessCandidate!.HasValidAnchor);

            Assert.IsNotNull(newerCandidate);
            Assert.IsTrue(newerCandidate!.IsNewerSchemaVersion);
            Assert.IsFalse(newerCandidate.HasValidAnchor);

            IReadOnlyList<GeolocationAcquireCandidate> selectable =
                GeolocationAcquireEngine.GetSelectableCandidates(context.AcquireCandidates);
            Assert.IsFalse(selectable.Any(c =>
                string.Equals(c.DocumentTitle, anchorlessDoc.Title, StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(selectable.Any(c =>
                string.Equals(c.DocumentTitle, newerSchemaDoc.Title, StringComparison.OrdinalIgnoreCase)));
        }

        private string FindFamilyTemplatePath()
        {
            string root = App.FamilyTemplatePath;
            if (string.IsNullOrEmpty(root) || !System.IO.Directory.Exists(root))
            {
                return string.Empty;
            }

            return System.IO.Directory.GetFiles(root, "*.rft", System.IO.SearchOption.AllDirectories)
                .FirstOrDefault() ?? string.Empty;
        }
    }
}
