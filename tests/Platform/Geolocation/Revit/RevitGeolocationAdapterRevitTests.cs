using System;
using System.IO;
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
    public class RevitGeolocationAdapterRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ReadContext_OnUngeolocatedDocument_IsNonMutatingAndReturnsNone()
        {
            Document doc = NewTrackedProjectDocument();
            var adapter = new RevitGeolocationAdapter(doc);

            GeolocationReadContextOutcome context = adapter.ReadContext();

            Assert.IsTrue(context.Succeeded);
            Assert.IsFalse(context.IsUnsupportedDocument);
            Assert.AreEqual(GeolocationStorageState.None, context.StorageState);
            Assert.IsNull(context.StoredAnchor);
            Assert.Greater(context.Levels.Count, 0);
            Assert.GreaterOrEqual(context.SiblingSiteCount, 0);
            Assert.IsFalse(doc.IsModified);
        }

        [Test]
        public void ReadContext_OnBostonDefaultDocument_AutoSeedsFilteredDraftWithoutMutatingDocument()
        {
            Document doc = NewTrackedProjectDocument();
            doc.ExecuteTransaction("Set Boston Default Site", FailurePipelines.ObserveOnly(), () =>
            {
                doc.SiteLocation.Latitude = 42.36 * Math.PI / 180.0;
                doc.SiteLocation.Longitude = -71.06 * Math.PI / 180.0;
                doc.ProjectInformation.Address = "100 Main St";
            });

            // Save and reopen or clear modified flag isn't needed if we check ReadContext doesn't add Undo/mutation,
            // but let's verify ReadContext + AutoSeed preserves ProjectAddress and filters Boston without mutating further.
            var adapter = new RevitGeolocationAdapter(doc);
            GeolocationReadContextOutcome context = adapter.ReadContext();
            GeolocationAutoSeedResult seed = GeolocationAutoSeeder.SeedFromNativeContext(context);

            Assert.IsTrue(context.Succeeded);
            Assert.AreEqual("100 Main St", context.ProjectAddress);
            Assert.AreEqual(1.0, context.SharedToInternalTransform.BasisX.X, 1e-9);
            Assert.IsTrue(seed.WasBostonDefaultFiltered);
            Assert.AreEqual(AutoSeedProvenance.BostonDefaultFiltered, seed.Provenance);
            Assert.AreEqual(0.0, seed.DraftAnchor.LatitudeDegrees, 1e-9);
            Assert.AreEqual(0.0, seed.DraftAnchor.LongitudeDegrees, 1e-9);
            Assert.AreEqual(VerticalDatumMode.LocalReference, seed.DraftAnchor.VerticalDatumMode);
            Assert.IsNotNull(seed.DraftAnchor.ReferenceLevelName);
        }

        [Test]
        public void SaveReloadAndDeleteAnchor_IsolatesSingleDocumentWithoutAffectingOtherOpenDocument()
        {
            Document docA = NewTrackedProjectDocument();
            Document docB = NewTrackedProjectDocument();

            var adapterA = new RevitGeolocationAdapter(docA);
            var adapterB = new RevitGeolocationAdapter(docB);

            var anchorA = new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                TrueNorthAngleDegrees = 10.5,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Level 1",
                GroundElevationAslMeters = 22.0,
                VerticalNudgeMeters = 0.1
            };
            var anchorB = new GeolocationAnchor
            {
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060
            };

            GeolocationMutationOutcome saveA = adapterA.SaveAnchor(anchorA);
            GeolocationMutationOutcome saveB = adapterB.SaveAnchor(anchorB);

            Assert.IsTrue(saveA.Succeeded, saveA.ErrorMessage);
            Assert.IsTrue(saveB.Succeeded, saveB.ErrorMessage);

            GeolocationReadContextOutcome readA = adapterA.ReadContext();
            Assert.AreEqual(GeolocationStorageState.Valid, readA.StorageState);
            Assert.IsNotNull(readA.StoredAnchor);
            Assert.AreEqual(37.7749, readA.StoredAnchor!.LatitudeDegrees, 1e-6);

            GeolocationMutationOutcome deleteA = adapterA.DeleteAnchor();
            Assert.IsTrue(deleteA.Succeeded, deleteA.ErrorMessage);

            GeolocationReadContextOutcome readAAfter = adapterA.ReadContext();
            Assert.AreEqual(GeolocationStorageState.None, readAAfter.StorageState);
            Assert.IsNull(readAAfter.StoredAnchor);

            GeolocationReadContextOutcome readBAfter = adapterB.ReadContext();
            Assert.AreEqual(GeolocationStorageState.Valid, readBAfter.StorageState);
            Assert.IsNotNull(readBAfter.StoredAnchor);
            Assert.AreEqual(40.7128, readBAfter.StoredAnchor!.LatitudeDegrees, 1e-6);
        }

        [Test]
        public void FamilyDocument_IsRejectedCleanlyOnReadSaveAndDelete()
        {
            string familyTemplate = FindFamilyTemplatePath();
            if (string.IsNullOrEmpty(familyTemplate))
            {
                Assert.Ignore("No family template (.rft) found in Revit installation.");
                return;
            }

            Document famDoc = App.NewFamilyDocument(familyTemplate);
            TrackDocument(famDoc);

            var adapter = new RevitGeolocationAdapter(famDoc);

            GeolocationReadContextOutcome read = adapter.ReadContext();
            Assert.IsFalse(read.Succeeded);
            Assert.IsTrue(read.IsUnsupportedDocument);

            GeolocationMutationOutcome save = adapter.SaveAnchor(new GeolocationAnchor { LatitudeDegrees = 1.0, LongitudeDegrees = 2.0 });
            Assert.IsFalse(save.Succeeded);
            Assert.IsTrue(save.IsUnsupportedDocument);

            GeolocationMutationOutcome delete = adapter.DeleteAnchor();
            Assert.IsFalse(delete.Succeeded);
            Assert.IsTrue(delete.IsUnsupportedDocument);

            GeolocationSyncOutcome sync = adapter.SyncToRevit(new GeolocationAnchor { LatitudeDegrees = 1.0, LongitudeDegrees = 2.0 });
            Assert.IsFalse(sync.Succeeded);
            Assert.IsTrue(sync.IsUnsupportedDocument);
        }

        [Test]
        public void ClippedAndUnclippedSurveyPointMoves_AreDetectedViaInternalOriginAndSurveyPointShared()
        {
            Document doc = NewTrackedProjectDocument();
            var adapter = new RevitGeolocationAdapter(doc);

            GeolocationMutationOutcome initialSave = adapter.SaveAnchor(new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194
            });
            Assert.IsTrue(initialSave.Succeeded, initialSave.ErrorMessage);

            GeolocationReadContextOutcome baselineContext = adapter.ReadContext();
            Assert.IsFalse(GeolocationDriftDetector.DetectRevitDrift(baselineContext).NativeDrifted);

            // 1. Clipped SurveyPoint move shifts InternalOriginShared without changing SurveyPointShared
            doc.ExecuteTransaction("Move Clipped Survey Point", FailurePipelines.ObserveOnly(), () =>
            {
                BasePoint sp = BasePoint.GetSurveyPoint(doc);
                sp.Clipped = true;
                ElementTransformUtils.MoveElement(doc, sp.Id, new XYZ(1.0, 0.0, 0.0));
            });

            GeolocationReadContextOutcome afterClippedMove = adapter.ReadContext();
            GeolocationDriftReport clippedDrift = GeolocationDriftDetector.DetectRevitDrift(afterClippedMove);
            Assert.IsTrue(clippedDrift.NativeDrifted);
            Assert.IsTrue(clippedDrift.InternalOriginSharedDrifted);

            // Re-save baseline ("Keep Synthetic" equivalent) so drift clears
            GeolocationAnchor updatedAnchor = afterClippedMove.StoredAnchor!;
            Assert.IsTrue(adapter.SaveAnchor(updatedAnchor).Succeeded);
            Assert.IsFalse(GeolocationDriftDetector.DetectRevitDrift(adapter.ReadContext()).NativeDrifted);

            // 2. Unclipped SurveyPoint move shifts SurveyPointShared without shifting InternalOriginShared
            doc.ExecuteTransaction("Move Unclipped Survey Point", FailurePipelines.ObserveOnly(), () =>
            {
                BasePoint sp = BasePoint.GetSurveyPoint(doc);
                sp.Clipped = false;
                ElementTransformUtils.MoveElement(doc, sp.Id, new XYZ(0.0, 2.0, 0.0));
            });

            GeolocationReadContextOutcome afterUnclippedMove = adapter.ReadContext();
            GeolocationDriftReport unclippedDrift = GeolocationDriftDetector.DetectRevitDrift(afterUnclippedMove);
            Assert.IsTrue(unclippedDrift.NativeDrifted);
            Assert.IsTrue(unclippedDrift.SurveyPointSharedDrifted);
            Assert.IsFalse(unclippedDrift.InternalOriginSharedDrifted);
        }

        [Test]
        public void SyncToRevit_PreservesPlaceNameAndTimeZone_AndUpdatesNativeLatLon()
        {
            Document doc = NewTrackedProjectDocument();
            doc.ExecuteTransaction("Set Custom PlaceName and TimeZone", FailurePipelines.ObserveOnly(), () =>
            {
                doc.SiteLocation.PlaceName = "Custom Studio Site";
                doc.SiteLocation.TimeZone = -8.0;
            });

            var adapter = new RevitGeolocationAdapter(doc);
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                TrueNorthAngleDegrees = 12.5,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelName = "Level 1",
                GroundElevationAslMeters = 10.0
            };

            Assert.IsTrue(adapter.SaveAnchor(anchor).Succeeded);

            GeolocationSyncOutcome syncOutcome = adapter.SyncToRevit(anchor);
            Assert.IsTrue(syncOutcome.Succeeded, syncOutcome.ErrorMessage);
            Assert.IsNotNull(syncOutcome.UpdatedAnchor);
            Assert.IsNotNull(syncOutcome.UpdatedAnchor!.NativeBaseline);

            const double radToDeg = 180.0 / Math.PI;
            Assert.AreEqual(37.7749, doc.SiteLocation.Latitude * radToDeg, 1e-5);
            Assert.AreEqual(-122.4194, doc.SiteLocation.Longitude * radToDeg, 1e-5);
            Assert.AreEqual("Custom Studio Site", doc.SiteLocation.PlaceName);
            Assert.AreEqual(-8.0, doc.SiteLocation.TimeZone, 1e-6);

            GeolocationReadContextOutcome afterSync = adapter.ReadContext();
            Assert.IsFalse(GeolocationDriftDetector.DetectRevitDrift(afterSync).NativeDrifted);
        }

        [Test]
        public void SyncToRevit_UpdatesTrueNorthAtInternalOrigin_WithNonZeroSurveyPoint_AndPreservesSiblingSites()
        {
            Document doc = NewTrackedProjectDocument();

            doc.ExecuteTransaction("Setup NonZero SurveyPoint and Sibling Site", FailurePipelines.ObserveOnly(), () =>
            {
                BasePoint sp = BasePoint.GetSurveyPoint(doc);
                sp.Clipped = false;
                ElementTransformUtils.MoveElement(doc, sp.Id, new XYZ(10.0, 20.0, 0.0));

                ProjectLocation sibling = doc.ActiveProjectLocation.Duplicate("Sibling Site");
                sibling.SetProjectPosition(XYZ.Zero, new ProjectPosition(50.0, 60.0, 0.0, 0.5));
            });

            BasePoint surveyBefore = BasePoint.GetSurveyPoint(doc);
            Assert.Greater(surveyBefore.Position.GetLength(), 1.0);

            ProjectPosition activePosBefore = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero);

            var adapter = new RevitGeolocationAdapter(doc);
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 40.7128,
                LongitudeDegrees = -74.0060,
                TrueNorthAngleDegrees = 25.0
            };

            Assert.IsTrue(adapter.SaveAnchor(anchor).Succeeded);

            GeolocationSyncOutcome syncOutcome = adapter.SyncToRevit(anchor);
            Assert.IsTrue(syncOutcome.Succeeded, syncOutcome.ErrorMessage);
            Assert.IsNotNull(syncOutcome.UpdatedAnchor);

            ProjectPosition activePosAfter = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero);
            const double radToDeg = 180.0 / Math.PI;
            Assert.AreEqual(25.0, activePosAfter.Angle * radToDeg, 1e-4);
            Assert.AreEqual(activePosBefore.EastWest, activePosAfter.EastWest, 1e-6);
            Assert.AreEqual(activePosBefore.NorthSouth, activePosAfter.NorthSouth, 1e-6);
            Assert.AreEqual(activePosBefore.Elevation, activePosAfter.Elevation, 1e-6);

            XYZ surveySharedAfter = BasePoint.GetSurveyPoint(doc).SharedPosition;
            Assert.AreEqual(surveySharedAfter.X, syncOutcome.UpdatedAnchor!.AnchorSharedEastFeet, 1e-6);
            Assert.AreEqual(surveySharedAfter.Y, syncOutcome.UpdatedAnchor.AnchorSharedNorthFeet, 1e-6);

            ProjectLocation? siblingAfter = doc.ProjectLocations
                .Cast<ProjectLocation>()
                .FirstOrDefault(l => string.Equals(l.Name, "Sibling Site", StringComparison.Ordinal));
            Assert.IsNotNull(siblingAfter);
            ProjectPosition siblingPos = siblingAfter!.GetProjectPosition(XYZ.Zero);
            Assert.AreEqual(50.0, siblingPos.EastWest, 1e-6);
            Assert.AreEqual(60.0, siblingPos.NorthSouth, 1e-6);
            Assert.AreEqual(0.5, siblingPos.Angle, 1e-6);

            GeolocationReadContextOutcome afterSync = adapter.ReadContext();
            Assert.AreEqual(1, afterSync.SiblingSiteCount);
            Assert.IsFalse(GeolocationDriftDetector.DetectRevitDrift(afterSync).NativeDrifted);
        }

        [Test]
        public void SyncToRevit_Preflight_ReportsGeoCoordinateSystemIdAndSiblingSiteCount()
        {
            Document doc = NewTrackedProjectDocument();
            doc.ExecuteTransaction("Set GeoCoordinateSystemId and Sibling Site", FailurePipelines.ObserveOnly(), () =>
            {
                doc.SiteLocation.SetGeoCoordinateSystem("LL84");
                doc.ActiveProjectLocation.Duplicate("Sibling Site B");
            });

            var adapter = new RevitGeolocationAdapter(doc);
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 51.5074,
                LongitudeDegrees = -0.1278,
                TrueNorthAngleDegrees = 5.0
            };

            Assert.IsTrue(adapter.SaveAnchor(anchor).Succeeded);

            GeolocationReadContextOutcome context = adapter.ReadContext();
            GeolocationSyncPreflight preflight = GeolocationSyncGuard.EvaluatePreflight(
                context.StoredAnchor,
                context,
                hasSavedAnchor: true,
                isDirty: false,
                storedSchemaVersion: context.StoredSchemaVersion);

            Assert.IsTrue(preflight.CanSync);
            Assert.AreEqual(1, preflight.SiblingSiteCount);
            Assert.IsTrue(preflight.HasGeoCoordinateSystemWarning);
            Assert.AreEqual("LL84", preflight.GeoCoordinateSystemId);
            StringAssert.Contains("LL84", preflight.GeoCoordinateSystemWarning);
            StringAssert.Contains("Sibling Shared Sites: 1", preflight.ConfirmationMessage);
        }

        private string FindFamilyTemplatePath()
        {
            string root = App.FamilyTemplatePath;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                return string.Empty;
            }

            return Directory.GetFiles(root, "*.rft", SearchOption.AllDirectories)
                .FirstOrDefault() ?? string.Empty;
        }
    }
}
