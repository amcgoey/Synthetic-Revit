using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using NUnit.Framework;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Camera
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class RevitCameraAdapterRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ReadViewsAndSidecars_OnFreshProject_IsNonMutatingAndExcludesViewTemplates()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D perspectiveView = null!;
            View3D orthoView = null!;

            doc.ExecuteTransaction("Create 3D Views And Template", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                perspectiveView = View3D.CreatePerspective(doc, vft.Id);
                perspectiveView.Name = "Camera Persp A";

                orthoView = View3D.CreateIsometric(doc, vft.Id);
                orthoView.Name = "Camera Ortho B";

                View3D templateSource = View3D.CreateIsometric(doc, vft.Id);
                templateSource.Name = "Camera Template Source";
                View template = templateSource.CreateViewTemplate();
                template.Name = "Camera 3D Template";
            });

            var adapter = new RevitCameraAdapter(doc);
            CameraViewsAndSidecarsOutcome outcome = adapter.ReadViewsAndSidecars();

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsFalse(outcome.IsUnsupportedDocument);
            Assert.AreEqual(ViewCameraSidecarStorageState.None, outcome.StorageState);
            Assert.IsFalse(outcome.SidecarStore.IsReadOnlySchema);
            Assert.AreEqual(0, outcome.SidecarStore.Sidecars.Count);

            RevitCameraViewInfo? perspInfo = outcome.Views.FirstOrDefault(v => v.ViewUniqueId == perspectiveView.UniqueId);
            RevitCameraViewInfo? orthoInfo = outcome.Views.FirstOrDefault(v => v.ViewUniqueId == orthoView.UniqueId);
            Assert.IsNotNull(perspInfo);
            Assert.IsNotNull(orthoInfo);
            Assert.IsTrue(perspInfo!.IsPerspective);
            Assert.IsFalse(orthoInfo!.IsPerspective);
            Assert.IsFalse(outcome.Views.Any(v => string.Equals(v.ViewName, "Camera 3D Template", StringComparison.Ordinal)));
        }

        [Test]
        public void ReadCameraSnapshot_PerspectiveView_ProbesWithoutGeometryAndConvertsPoseViaRotationOnlyDirections()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D perspectiveView = null!;
            var eyeInternal = new XYZ(50.0, -30.0, 20.0);
            var forwardInternal = new XYZ(0.6, 0.8, 0.0).Normalize();
            var upInternal = new XYZ(0.0, 0.0, 1.0);

            doc.ExecuteTransaction("Create Wall And Perspective View", FailurePipelines.ObserveOnly(), () =>
            {
                Level level = GetFirstLevel(doc);
                Wall.Create(doc, Line.CreateBound(new XYZ(0, 0, 0), new XYZ(40, 0, 0)), level.Id, false);

                ViewFamilyType vft = Get3DViewFamilyType(doc);
                perspectiveView = View3D.CreatePerspective(doc, vft.Id);
                perspectiveView.Name = "Camera Probe Persp";
                perspectiveView.SetOrientation(new ViewOrientation3D(eyeInternal, upInternal, forwardInternal));
                doc.Regenerate();

                SymmetricCropBoundsFeet bounds = CameraFovMath.ComputeSymmetricPerspectiveCropBounds(80.0, 50.0);
                BoundingBoxXYZ crop = perspectiveView.CropBox;
                crop.Min = new XYZ(bounds.MinXFeet, bounds.MinYFeet, bounds.MinZFeet);
                crop.Max = new XYZ(bounds.MaxXFeet, bounds.MaxYFeet, bounds.MaxZFeet);
                perspectiveView.CropBox = crop;
                perspectiveView.CropBoxActive = true;
            });

            // Verify zero-geometry probe directly
            ProbedCameraMetrics probeMetrics = CameraProbeExportContext.ProbeView(doc, perspectiveView, out CameraProbeExportContext probeContext);
            Assert.AreEqual(0, probeContext.GeometryCallbackCount, "CameraProbeExportContext must skip all element/geometry traversal.");
            Assert.IsFalse(probeMetrics.UsedFovFallback);
            Assert.AreEqual(80.0, probeMetrics.HfovDegrees, 0.5);
            Assert.AreEqual(50.0, probeMetrics.VfovDegrees, 0.5);

            // Verify ReadCameraSnapshot applies affine point transform only to EyePosition and rotation-only to directions
            var anchor = new GeolocationAnchor
            {
                LatitudeDegrees = 37.7749,
                LongitudeDegrees = -122.4194,
                AnchorSharedEastFeet = 5000.0,
                AnchorSharedNorthFeet = -3000.0,
                TrueNorthAngleDegrees = 35.0,
                VerticalDatumMode = VerticalDatumMode.LocalReference,
                ReferenceLevelInternalZFeet = 10.0,
                GroundElevationAslMeters = 45.0,
                VerticalNudgeMeters = 1.5
            };
            var frame = new GeolocationFrame(
                anchor,
                internalOriginSharedEastFeet: 1200.0,
                internalOriginSharedNorthFeet: -800.0,
                internalOriginSharedElevationFeet: 25.0,
                nativeTrueNorthDegrees: 20.0,
                gridConvergenceDegrees: 5.0,
                headingOverrideDegrees: 10.0);

            var adapter = new RevitCameraAdapter(doc);
            CameraSnapshotOutcome snapshotOutcome = adapter.ReadCameraSnapshot(perspectiveView.UniqueId, frame);

            Assert.IsTrue(snapshotOutcome.Succeeded, snapshotOutcome.ErrorMessage);
            Assert.IsNotNull(snapshotOutcome.Snapshot);

            RevitCameraSnapshot snap = snapshotOutcome.Snapshot!;
            Assert.AreEqual(perspectiveView.UniqueId, snap.ViewUniqueId);
            Assert.IsTrue(snap.IsPerspective);
            Assert.AreEqual(CameraProjectionMode.ThreePoint, snap.EffectiveProjection);
            Assert.IsFalse(snap.UsedFovFallback);
            Assert.AreEqual(80.0, snap.RevitHfovDegrees, 0.5);
            Assert.AreEqual(50.0, snap.RevitVfovDegrees, 0.5);

            ViewOrientation3D actualOrientation = perspectiveView.GetOrientation();
            EnuPointMeters expectedPos = frame.RevitInternalToEnu(new GeoPoint3D(
                actualOrientation.EyePosition.X,
                actualOrientation.EyePosition.Y,
                actualOrientation.EyePosition.Z));
            EnuDirection expectedFwd = frame.RevitInternalDirectionToEnu(
                actualOrientation.ForwardDirection.X,
                actualOrientation.ForwardDirection.Y,
                actualOrientation.ForwardDirection.Z).Normalized();
            EnuDirection expectedUp = frame.RevitInternalDirectionToEnu(
                actualOrientation.UpDirection.X,
                actualOrientation.UpDirection.Y,
                actualOrientation.UpDirection.Z).Normalized();

            Assert.AreEqual(expectedPos.EastMeters, snap.PoseEnu.PositionEnu.EastMeters, 1e-9);
            Assert.AreEqual(expectedPos.NorthMeters, snap.PoseEnu.PositionEnu.NorthMeters, 1e-9);
            Assert.AreEqual(expectedPos.UpMeters, snap.PoseEnu.PositionEnu.UpMeters, 1e-9);

            Assert.AreEqual(expectedFwd.East, snap.PoseEnu.ForwardEnu.East, 1e-9);
            Assert.AreEqual(expectedFwd.North, snap.PoseEnu.ForwardEnu.North, 1e-9);
            Assert.AreEqual(expectedFwd.Up, snap.PoseEnu.ForwardEnu.Up, 1e-9);

            Assert.AreEqual(expectedUp.East, snap.PoseEnu.UpEnu.East, 1e-9);
            Assert.AreEqual(expectedUp.North, snap.PoseEnu.UpEnu.North, 1e-9);
            Assert.AreEqual(expectedUp.Up, snap.PoseEnu.UpEnu.Up, 1e-9);
        }

        [Test]
        public void ReadCameraSnapshot_OrthographicViews_UsesCropBoxWidthWhenCroppedAnd50mDefaultWhenUncropped()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D croppedOrtho = null!;
            View3D uncroppedOrtho = null!;

            doc.ExecuteTransaction("Create Cropped And Uncropped Ortho Views", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);

                croppedOrtho = View3D.CreateIsometric(doc, vft.Id);
                croppedOrtho.Name = "Ortho Cropped";
                croppedOrtho.CropBoxActive = true;
                BoundingBoxXYZ crop = croppedOrtho.CropBox;
                crop.Min = new XYZ(-50.0, -25.0, crop.Min.Z);
                crop.Max = new XYZ(50.0, 25.0, crop.Max.Z);
                croppedOrtho.CropBox = crop;

                uncroppedOrtho = View3D.CreateIsometric(doc, vft.Id);
                uncroppedOrtho.Name = "Ortho Uncropped";
                uncroppedOrtho.CropBoxActive = false;
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 40.7128, LongitudeDegrees = -74.0060 });
            var adapter = new RevitCameraAdapter(doc);

            CameraSnapshotOutcome croppedOutcome = adapter.ReadCameraSnapshot(croppedOrtho.UniqueId, frame);
            Assert.IsTrue(croppedOutcome.Succeeded, croppedOutcome.ErrorMessage);
            Assert.AreEqual(CameraProjectionMode.Orthographic, croppedOutcome.Snapshot!.EffectiveProjection);
            Assert.AreEqual(30.48, croppedOutcome.Snapshot.OrthoWidthMeters, 1e-6);

            CameraSnapshotOutcome uncroppedOutcome = adapter.ReadCameraSnapshot(uncroppedOrtho.UniqueId, frame);
            Assert.IsTrue(uncroppedOutcome.Succeeded, uncroppedOutcome.ErrorMessage);
            Assert.AreEqual(CameraProjectionMode.Orthographic, uncroppedOutcome.Snapshot!.EffectiveProjection);
            Assert.AreEqual(50.0, uncroppedOutcome.Snapshot.OrthoWidthMeters, 1e-6);
        }

        [Test]
        public void ReadCameraSnapshot_StillImageSunAndShadowSettings_ReadsUtcTimestampTimezoneAndDstWithoutMutating()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D perspectiveView = null!;
            var targetStartUtc = new DateTime(2026, 6, 21, 18, 0, 0, DateTimeKind.Utc);
            bool expectedUsesDst = false;

            doc.ExecuteTransaction("Configure StillImage SunAndShadowSettings", FailurePipelines.ObserveOnly(), () =>
            {
                doc.SiteLocation.TimeZone = -5.0;

                ViewFamilyType vft = Get3DViewFamilyType(doc);
                perspectiveView = View3D.CreatePerspective(doc, vft.Id);
                perspectiveView.Name = "Solar StillImage View";

                SunAndShadowSettings sun = perspectiveView.SunAndShadowSettings;
                sun.SunAndShadowType = SunAndShadowType.StillImage;
                sun.StartDateAndTime = targetStartUtc;
                expectedUsesDst = sun.UsesDST;
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc);
            CameraSnapshotOutcome outcome = adapter.ReadCameraSnapshot(perspectiveView.UniqueId, frame);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsNotNull(outcome.Snapshot?.SunState);

            RevitSunState sunState = outcome.Snapshot!.SunState!;
            Assert.AreEqual(RevitSunMode.StillImage, sunState.Mode);
            Assert.IsFalse(sunState.IsFallbackLightingLocalTime);
            Assert.AreEqual("2026-06-21T18:00:00Z", sunState.IsoUtc);
            Assert.AreEqual(-5.0, sunState.TimeZoneHours, 1e-6);
            Assert.AreEqual(expectedUsesDst, sunState.UsesDst);
            Assert.AreEqual(expectedUsesDst ? -4.0 : -5.0, sunState.EffectiveUtcOffsetHours, 1e-6);
            Assert.AreEqual(expectedUsesDst ? "Jun 21, 14:00" : "Jun 21, 13:00", sunState.SourceLabel);
        }

        [Test]
        public void ReadCameraSnapshot_LightingSunAndShadowSettings_FallsBackToInjectedLocalClock()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D lightingView = null!;

            doc.ExecuteTransaction("Configure Lighting SunAndShadowSettings", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                lightingView = View3D.CreatePerspective(doc, vft.Id);
                lightingView.Name = "Solar Lighting View";

                SunAndShadowSettings sun = lightingView.SunAndShadowSettings;
                sun.SunAndShadowType = SunAndShadowType.Lighting;
            });

            var fixedLocalClock = new DateTimeOffset(2026, 7, 4, 15, 45, 0, TimeSpan.FromHours(-7));
            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc, localClock: () => fixedLocalClock);
            CameraSnapshotOutcome outcome = adapter.ReadCameraSnapshot(lightingView.UniqueId, frame);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsNotNull(outcome.Snapshot?.SunState);

            RevitSunState sunState = outcome.Snapshot!.SunState!;
            Assert.AreEqual(RevitSunMode.Lighting, sunState.Mode);
            Assert.IsTrue(sunState.IsFallbackLightingLocalTime);
            Assert.AreEqual("2026-07-04T22:45:00Z", sunState.IsoUtc);
            Assert.AreEqual(-7.0, sunState.EffectiveUtcOffsetHours, 1e-6);
            Assert.AreEqual("Jul 4, 15:45", sunState.SourceLabel);
        }

        [Test]
        public void SaveViewSidecars_RoundTripsExtensionsAndPrunesOrphanKeysOnWritableSaves()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D viewA = null!;
            View3D viewB = null!;

            doc.ExecuteTransaction("Create Two Views", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                viewA = View3D.CreatePerspective(doc, vft.Id);
                viewA.Name = "Sidecar View A";
                viewB = View3D.CreateIsometric(doc, vft.Id);
                viewB.Name = "Sidecar View B";
            });

            var adapter = new RevitCameraAdapter(doc);
            var store = new ViewCameraSidecarStore();
            store.Sidecars[viewA.UniqueId] = new ViewCameraSidecar
            {
                HfovDegrees = 82.5,
                SyncRevitVfov = true,
                ProjectionOverride = CameraProjectionMode.TwoPoint,
                VerticalShiftRad = 0.2,
                TimeOfDayOverrideIso = "2026-06-21T19:00:00Z",
                Extensions = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["tilesViewer"] = "{\"preset\":\"veras\"}"
                }
            };
            store.Sidecars[viewB.UniqueId] = new ViewCameraSidecar
            {
                HfovDegrees = 65.0
            };
            store.Sidecars["deleted-orphan-unique-id"] = new ViewCameraSidecar
            {
                HfovDegrees = 90.0
            };

            CameraSidecarSaveOutcome save1 = adapter.SaveViewSidecars(store);
            Assert.IsTrue(save1.Succeeded, save1.ErrorMessage);
            Assert.AreEqual(1, save1.PrunedOrphanCount);
            Assert.AreEqual(1, save1.StoredSchemaVersion);

            CameraViewsAndSidecarsOutcome reload1 = adapter.ReadViewsAndSidecars();
            Assert.IsTrue(reload1.Succeeded, reload1.ErrorMessage);
            Assert.AreEqual(ViewCameraSidecarStorageState.Valid, reload1.StorageState);
            Assert.IsFalse(reload1.SidecarStore.IsReadOnlySchema);
            Assert.AreEqual(2, reload1.SidecarStore.Sidecars.Count);
            Assert.IsFalse(reload1.SidecarStore.Sidecars.ContainsKey("deleted-orphan-unique-id"));

            ViewCameraSidecar loadedA = reload1.SidecarStore.Sidecars[viewA.UniqueId];
            Assert.AreEqual(82.5, loadedA.HfovDegrees, 1e-9);
            Assert.IsTrue(loadedA.SyncRevitVfov);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, loadedA.ProjectionOverride);
            Assert.AreEqual(0.2, loadedA.VerticalShiftRad!.Value, 1e-9);
            Assert.AreEqual("2026-06-21T19:00:00Z", loadedA.TimeOfDayOverrideIso);
            Assert.AreEqual("{\"preset\":\"veras\"}", loadedA.Extensions["tilesViewer"]);

            // Delete viewB from Revit and verify next writable save prunes viewB automatically
            string viewBUniqueId = viewB.UniqueId;
            doc.ExecuteTransaction("Delete View B", FailurePipelines.ObserveOnly(), () =>
            {
                doc.Delete(viewB.Id);
            });

            CameraSidecarSaveOutcome save2 = adapter.SaveViewSidecars(reload1.SidecarStore);
            Assert.IsTrue(save2.Succeeded, save2.ErrorMessage);
            Assert.AreEqual(1, save2.PrunedOrphanCount);

            CameraViewsAndSidecarsOutcome reload2 = adapter.ReadViewsAndSidecars();
            Assert.AreEqual(1, reload2.SidecarStore.Sidecars.Count);
            Assert.IsTrue(reload2.SidecarStore.Sidecars.ContainsKey(viewA.UniqueId));
            Assert.IsFalse(reload2.SidecarStore.Sidecars.ContainsKey(viewBUniqueId));
        }

        [Test]
        public void StoredSchemaVersionGreaterThanOne_IsDetectedReadOnlyAndNeverOverwritten()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            const string futurePayload = "{\"SchemaVersion\": 2, \"Sidecars\": {\"future-view\": {\"HfovDegrees\": 68.0}}}";

            doc.ExecuteTransaction("Write Future Schema Payload", FailurePipelines.ObserveOnly(), () =>
            {
                Schema schema = SyntheticCameraStorage.GetOrCreateSchema();
                DataStorage storage = DataStorage.Create(doc);
                storage.Name = SyntheticCameraStorage.DataStorageName;
                var entity = new Entity(schema);
                entity.Set(schema.GetField(SyntheticCameraStorage.JsonDataFieldName), futurePayload);
                storage.SetEntity(entity);
            });

            var adapter = new RevitCameraAdapter(doc);
            CameraViewsAndSidecarsOutcome readOutcome = adapter.ReadViewsAndSidecars();
            Assert.IsTrue(readOutcome.Succeeded);
            Assert.AreEqual(ViewCameraSidecarStorageState.NewerSchemaVersion, readOutcome.StorageState);
            Assert.IsTrue(readOutcome.SidecarStore.IsReadOnlySchema);
            Assert.AreEqual(2, readOutcome.SidecarStore.StoredSchemaVersion);

            // Attempt to save a fresh v1 store must be refused without overwriting the v2 payload
            var attemptedOverwrite = new ViewCameraSidecarStore();
            CameraSidecarSaveOutcome saveOutcome = adapter.SaveViewSidecars(attemptedOverwrite);
            Assert.IsFalse(saveOutcome.Succeeded);
            Assert.IsTrue(saveOutcome.IsReadOnlySchema);
            Assert.AreEqual(2, saveOutcome.StoredSchemaVersion);

            // Confirm stored DataStorage payload is still v2 untouched
            CameraViewsAndSidecarsOutcome readAfter = adapter.ReadViewsAndSidecars();
            Assert.AreEqual(ViewCameraSidecarStorageState.NewerSchemaVersion, readAfter.StorageState);
            Assert.IsTrue(readAfter.SidecarStore.IsReadOnlySchema);
            Assert.AreEqual(2, readAfter.SidecarStore.StoredSchemaVersion);
        }

        [Test]
        public void PurgeSchema_CleansTargetDocumentWithoutAffectingOtherOpenDocument()
        {
            Document docA = NewTrackedProjectDocument(UnitSystem.Imperial);
            Document docB = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D viewA = null!;
            View3D viewB = null!;

            docA.ExecuteTransaction("Create View A", FailurePipelines.ObserveOnly(), () =>
            {
                viewA = View3D.CreatePerspective(docA, Get3DViewFamilyType(docA).Id);
            });
            docB.ExecuteTransaction("Create View B", FailurePipelines.ObserveOnly(), () =>
            {
                viewB = View3D.CreatePerspective(docB, Get3DViewFamilyType(docB).Id);
            });

            var adapterA = new RevitCameraAdapter(docA);
            var adapterB = new RevitCameraAdapter(docB);

            var storeA = new ViewCameraSidecarStore();
            storeA.Sidecars[viewA.UniqueId] = new ViewCameraSidecar { HfovDegrees = 62.0 };
            var storeB = new ViewCameraSidecarStore();
            storeB.Sidecars[viewB.UniqueId] = new ViewCameraSidecar { HfovDegrees = 78.0 };

            Assert.IsTrue(adapterA.SaveViewSidecars(storeA).Succeeded);
            Assert.IsTrue(adapterB.SaveViewSidecars(storeB).Succeeded);

            StoragePurgeOutcome purgeA = RevitCameraAdapter.PurgeSchema(docA);
            Assert.AreEqual(0, purgeA.Errors.Count, string.Join("; ", purgeA.Errors));
            Assert.GreaterOrEqual(purgeA.DeletedEntityCount, 1);
            Assert.GreaterOrEqual(purgeA.DeletedDataStorageCount, 1);

            CameraViewsAndSidecarsOutcome afterA = adapterA.ReadViewsAndSidecars();
            Assert.AreEqual(ViewCameraSidecarStorageState.None, afterA.StorageState);
            Assert.AreEqual(0, afterA.SidecarStore.Sidecars.Count);

            CameraViewsAndSidecarsOutcome afterB = adapterB.ReadViewsAndSidecars();
            Assert.AreEqual(ViewCameraSidecarStorageState.Valid, afterB.StorageState);
            Assert.AreEqual(78.0, afterB.SidecarStore.Sidecars[viewB.UniqueId].HfovDegrees, 1e-9);
        }

        [Test]
        public void FamilyDocument_IsRejectedCleanlyOnReadSnapshotAndSave()
        {
            string familyTemplate = FindFamilyTemplatePath();
            if (string.IsNullOrEmpty(familyTemplate))
            {
                Assert.Ignore("No family template (.rft) found in Revit installation.");
                return;
            }

            Document famDoc = App.NewFamilyDocument(familyTemplate);
            TrackDocument(famDoc);

            var adapter = new RevitCameraAdapter(famDoc);
            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 40.0, LongitudeDegrees = -74.0 });

            CameraViewsAndSidecarsOutcome read = adapter.ReadViewsAndSidecars();
            Assert.IsFalse(read.Succeeded);
            Assert.IsTrue(read.IsUnsupportedDocument);

            CameraSnapshotOutcome snap = adapter.ReadCameraSnapshot("any-id", frame);
            Assert.IsFalse(snap.Succeeded);
            Assert.IsTrue(snap.IsUnsupportedDocument);

            CameraSidecarSaveOutcome save = adapter.SaveViewSidecars(new ViewCameraSidecarStore());
            Assert.IsFalse(save.Succeeded);
            Assert.IsTrue(save.IsUnsupportedDocument);
        }

        [Test]
        public void UpdateRevitView_PerspectiveAndTwoPoint_WritesOrthonormalOrientationSymmetricCropBoxAndSidecar_AndKeepsSunReadOnly()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D perspectiveView = null!;
            var originalSunUtc = new DateTime(2026, 6, 21, 18, 0, 0, DateTimeKind.Utc);

            doc.ExecuteTransaction("Create Writable Perspective View With StillImage Sun", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                perspectiveView = View3D.CreatePerspective(doc, vft.Id);
                perspectiveView.Name = "Writable Persp Target";
                perspectiveView.CropBoxActive = true;
                BoundingBoxXYZ crop = perspectiveView.CropBox;
                crop.Min = new XYZ(-0.08, -0.06, -3200.0);
                crop.Max = new XYZ(0.08, 0.06, -0.1);
                perspectiveView.CropBox = crop;

                SunAndShadowSettings sun = perspectiveView.SunAndShadowSettings;
                sun.SunAndShadowType = SunAndShadowType.StillImage;
                sun.StartDateAndTime = originalSunUtc;
            });

            var frame = new GeolocationFrame(
                new GeolocationAnchor
                {
                    LatitudeDegrees = 42.3601,
                    LongitudeDegrees = -71.0589,
                    TrueNorthAngleDegrees = 25.0
                });

            // Isolated document with UiDocument == null must succeed safely without throwing
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);

            // 1. Standard 3-Point perspective write-back
            var threePointPose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(18.5, -24.0, 12.25),
                new EnuDirection(0.6, 0.8, -0.2).Normalized(),
                new EnuDirection(0.0, 0.0, 1.0));

            CameraWriteOutcome threePointOutcome = adapter.UpdateRevitView(
                new UpdateRevitViewRequest
                {
                    ViewUniqueId = perspectiveView.UniqueId,
                    PoseEnu = threePointPose,
                    HfovDegrees = 84.0,
                    VfovDegrees = 54.0,
                    SyncRevitVfov = false,
                    EffectiveProjection = CameraProjectionMode.ThreePoint,
                    VerticalShiftRad = 0.0,
                    OrthoWidthMeters = 50.0,
                    ViewSidecarToSave = new ViewCameraSidecar
                    {
                        HfovDegrees = 84.0,
                        SyncRevitVfov = false,
                        TimeOfDayOverrideIso = "2026-06-21T21:00:00Z"
                    }
                },
                frame);

            Assert.IsTrue(threePointOutcome.Succeeded, threePointOutcome.ErrorMessage);
            Assert.IsFalse(threePointOutcome.SidecarSkippedReadOnlySchema);
            Assert.AreEqual(perspectiveView.UniqueId, threePointOutcome.ViewUniqueId);
            Assert.AreEqual("Writable Persp Target", threePointOutcome.ViewName);

            ViewOrientation3D updatedOrient = perspectiveView.GetOrientation();
            Assert.AreEqual(1.0, updatedOrient.ForwardDirection.GetLength(), 1e-6);
            Assert.AreEqual(1.0, updatedOrient.UpDirection.GetLength(), 1e-6);
            Assert.AreEqual(0.0, updatedOrient.ForwardDirection.DotProduct(updatedOrient.UpDirection), 1e-6);
            Assert.IsTrue(perspectiveView.CropBoxActive);
            Assert.AreEqual(-0.1, perspectiveView.CropBox.Max.Z, 1e-4);
            Assert.Less(perspectiveView.CropBox.Min.Z, -0.1);
            double expectedHalfWidthFeet = 0.1 * Math.Tan((84.0 * Math.PI / 180.0) * 0.5);
            Assert.AreEqual(expectedHalfWidthFeet * 2.0, perspectiveView.CropBox.Max.X - perspectiveView.CropBox.Min.X, 1e-3);
            Assert.AreEqual(0.0, perspectiveView.CropBox.Max.X + perspectiveView.CropBox.Min.X, 1e-4);
            // SunAndShadowSettings must remain strictly read-only
            Assert.AreEqual(SunAndShadowType.StillImage, perspectiveView.SunAndShadowSettings.SunAndShadowType);
            Assert.AreEqual(originalSunUtc, perspectiveView.SunAndShadowSettings.StartDateAndTime);

            // Round-trip snapshot matches written ENU eye position and saved sidecar
            CameraSnapshotOutcome reread1 = adapter.ReadCameraSnapshot(perspectiveView.UniqueId, frame);
            Assert.IsTrue(reread1.Succeeded, reread1.ErrorMessage);
            Assert.AreEqual(18.5, reread1.Snapshot!.PoseEnu.PositionEnu.EastMeters, 1e-3);
            Assert.AreEqual(-24.0, reread1.Snapshot.PoseEnu.PositionEnu.NorthMeters, 1e-3);
            Assert.AreEqual(12.25, reread1.Snapshot.PoseEnu.PositionEnu.UpMeters, 1e-3);

            // 2. Two-Point perspective write-back maps verticalShiftRad into Revit pitch & persists VerticalShiftRad in sidecar
            double twoPointShiftRad = 22.0 * Math.PI / 180.0;
            var leveledTwoPointPose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(10.0, -30.0, 6.0),
                new EnuDirection(0.0, 1.0, 0.0),
                new EnuDirection(0.0, 0.0, 1.0),
                verticalShiftRad: twoPointShiftRad);

            CameraWriteOutcome twoPointOutcome = adapter.UpdateRevitView(
                new UpdateRevitViewRequest
                {
                    ViewUniqueId = perspectiveView.UniqueId,
                    PoseEnu = leveledTwoPointPose,
                    HfovDegrees = 70.0,
                    VfovDegrees = 45.0,
                    SyncRevitVfov = false,
                    EffectiveProjection = CameraProjectionMode.TwoPoint,
                    VerticalShiftRad = twoPointShiftRad,
                    OrthoWidthMeters = 50.0,
                    ViewSidecarToSave = new ViewCameraSidecar
                    {
                        HfovDegrees = 70.0,
                        ProjectionOverride = CameraProjectionMode.TwoPoint,
                        VerticalShiftRad = twoPointShiftRad
                    }
                },
                frame);

            Assert.IsTrue(twoPointOutcome.Succeeded, twoPointOutcome.ErrorMessage);

            CameraSnapshotOutcome reread2 = adapter.ReadCameraSnapshot(perspectiveView.UniqueId, frame);
            Assert.IsTrue(reread2.Succeeded, reread2.ErrorMessage);
            Assert.AreEqual(twoPointShiftRad, reread2.Snapshot!.PoseEnu.PitchRad, 1e-3);

            CameraViewsAndSidecarsOutcome sidecarsAfter = adapter.ReadViewsAndSidecars();
            Assert.IsTrue(sidecarsAfter.SidecarStore.Sidecars.TryGetValue(perspectiveView.UniqueId, out ViewCameraSidecar? savedSidecar));
            Assert.AreEqual(CameraProjectionMode.TwoPoint, savedSidecar!.ProjectionOverride);
            Assert.AreEqual(twoPointShiftRad, savedSidecar.VerticalShiftRad!.Value, 1e-6);
        }

        [Test]
        public void UpdateRevitView_Orthographic_ScalesCropBoxWidthWithoutApplyingPerspectiveNearPlane()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D orthoView = null!;
            double originalMaxZ = 0.0;

            doc.ExecuteTransaction("Create Writable Orthographic View", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                orthoView = View3D.CreateIsometric(doc, vft.Id);
                orthoView.Name = "Writable Ortho Target";
                orthoView.CropBoxActive = true;
                BoundingBoxXYZ crop = orthoView.CropBox;
                crop.Min = new XYZ(-50.0, -25.0, -300.0);
                crop.Max = new XYZ(50.0, 25.0, 200.0);
                orthoView.CropBox = crop;
                originalMaxZ = orthoView.CropBox.Max.Z;
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);

            var orthoPose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(40.0, -40.0, 35.0),
                new EnuDirection(-0.5, 0.5, -0.5).Normalized(),
                new EnuDirection(0.0, 0.0, 1.0),
                orthographicWidthMeters: 60.96); // 200 ft

            CameraWriteOutcome outcome = adapter.UpdateRevitView(
                new UpdateRevitViewRequest
                {
                    ViewUniqueId = orthoView.UniqueId,
                    PoseEnu = orthoPose,
                    HfovDegrees = 70.0,
                    VfovDegrees = 45.0,
                    EffectiveProjection = CameraProjectionMode.Orthographic,
                    OrthoWidthMeters = 60.96
                },
                frame);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            double updatedWidthFeet = orthoView.CropBox.Max.X - orthoView.CropBox.Min.X;
            Assert.AreEqual(200.0, updatedWidthFeet, 1e-3);
            Assert.AreEqual(originalMaxZ, orthoView.CropBox.Max.Z, 1e-3, "Orthographic write-back must never overwrite Max.Z with perspective nearFt = -0.1.");
        }

        [Test]
        public void UpdateRevitView_UncroppedOrthographic_ActivatesCropBoxAndPreservesOrthoWidthOnReadBack()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D uncroppedOrtho = null!;

            doc.ExecuteTransaction("Create Uncropped Orthographic View", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                uncroppedOrtho = View3D.CreateIsometric(doc, vft.Id);
                uncroppedOrtho.Name = "Writable Uncropped Ortho Target";
                uncroppedOrtho.CropBoxActive = false;
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);

            var orthoPose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(35.0, -35.0, 30.0),
                new EnuDirection(-0.5, 0.5, -0.5).Normalized(),
                new EnuDirection(0.0, 0.0, 1.0),
                orthographicWidthMeters: 60.96); // 200 ft

            CameraWriteOutcome outcome = adapter.UpdateRevitView(
                new UpdateRevitViewRequest
                {
                    ViewUniqueId = uncroppedOrtho.UniqueId,
                    PoseEnu = orthoPose,
                    HfovDegrees = 70.0,
                    VfovDegrees = 45.0,
                    EffectiveProjection = CameraProjectionMode.Orthographic,
                    OrthoWidthMeters = 60.96
                },
                frame);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsTrue(uncroppedOrtho.CropBoxActive, "Orthographic UpdateRevitView must activate CropBox so scaled width survives read-back.");

            CameraSnapshotOutcome reread = adapter.ReadCameraSnapshot(uncroppedOrtho.UniqueId, frame);
            Assert.IsTrue(reread.Succeeded, reread.ErrorMessage);
            Assert.AreEqual(60.96, reread.Snapshot!.OrthoWidthMeters, 0.05);
        }

        [Test]
        public void UpdateRevitView_Guards_BlockLockedViewDefault3DAndProjectionMismatch()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D lockedPersp = null!;
            View3D writablePersp = null!;
            View3D writableOrtho = null!;

            doc.ExecuteTransaction("Create Guard Test Views", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                lockedPersp = View3D.CreatePerspective(doc, vft.Id);
                lockedPersp.Name = "Locked Persp View";
                lockedPersp.SaveOrientationAndLock();

                writablePersp = View3D.CreatePerspective(doc, vft.Id);
                writablePersp.Name = "Writable Persp View";

                writableOrtho = View3D.CreateIsometric(doc, vft.Id);
                writableOrtho.Name = "Writable Ortho View";
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);
            var pose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(5, -10, 8),
                new EnuDirection(0, 1, 0),
                new EnuDirection(0, 0, 1));

            // 1. Locked view rejected
            CameraWriteOutcome lockedOutcome = adapter.UpdateRevitView(
                new UpdateRevitViewRequest
                {
                    ViewUniqueId = lockedPersp.UniqueId,
                    PoseEnu = pose,
                    EffectiveProjection = CameraProjectionMode.ThreePoint
                },
                frame);
            Assert.IsFalse(lockedOutcome.Succeeded);
            Assert.IsTrue(lockedOutcome.IsLocked);

            // 2. Projection mismatch: Orthographic on Perspective view rejected
            CameraWriteOutcome orthoOnPersp = adapter.UpdateRevitView(
                new UpdateRevitViewRequest
                {
                    ViewUniqueId = writablePersp.UniqueId,
                    PoseEnu = pose,
                    EffectiveProjection = CameraProjectionMode.Orthographic
                },
                frame);
            Assert.IsFalse(orthoOnPersp.Succeeded);
            Assert.IsTrue(orthoOnPersp.IsProjectionMismatch);

            // 3. Projection mismatch: TwoPoint on Orthographic view rejected
            CameraWriteOutcome twoPointOnOrtho = adapter.UpdateRevitView(
                new UpdateRevitViewRequest
                {
                    ViewUniqueId = writableOrtho.UniqueId,
                    PoseEnu = pose,
                    EffectiveProjection = CameraProjectionMode.TwoPoint
                },
                frame);
            Assert.IsFalse(twoPointOnOrtho.Succeeded);
            Assert.IsTrue(twoPointOnOrtho.IsProjectionMismatch);

            // 4. Default {3D} (!CanSaveOrientation()) rejected when present in template
            View3D? cannotSaveView = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .FirstOrDefault(v => !v.IsTemplate && !v.IsLocked && !v.CanSaveOrientation());
            if (cannotSaveView != null)
            {
                CameraWriteOutcome cannotSaveOutcome = adapter.UpdateRevitView(
                    new UpdateRevitViewRequest
                    {
                        ViewUniqueId = cannotSaveView.UniqueId,
                        PoseEnu = pose,
                        EffectiveProjection = cannotSaveView.IsPerspective
                            ? CameraProjectionMode.ThreePoint
                            : CameraProjectionMode.Orthographic
                    },
                    frame);
                Assert.IsFalse(cannotSaveOutcome.Succeeded);
                Assert.IsTrue(cannotSaveOutcome.CannotSaveOrientation);
            }
        }

        [Test]
        public void UpdateRevitView_OnNewerSchemaVersion_UpdatesNativeRevitViewAndSkipsSidecarWithoutOverwriting()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D perspectiveView = null!;
            const string futurePayload = "{\"SchemaVersion\": 2, \"Sidecars\": {\"future-view\": {\"HfovDegrees\": 68.0}}}";

            doc.ExecuteTransaction("Create Writable View And Future Schema Sidecar", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                perspectiveView = View3D.CreatePerspective(doc, vft.Id);
                perspectiveView.Name = "Future Schema Persp";

                Schema schema = SyntheticCameraStorage.GetOrCreateSchema();
                DataStorage storage = DataStorage.Create(doc);
                storage.Name = SyntheticCameraStorage.DataStorageName;
                var entity = new Entity(schema);
                entity.Set(schema.GetField(SyntheticCameraStorage.JsonDataFieldName), futurePayload);
                storage.SetEntity(entity);
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);
            var pose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(22.0, -15.0, 9.5),
                new EnuDirection(0.0, 1.0, 0.0),
                new EnuDirection(0.0, 0.0, 1.0));

            CameraWriteOutcome outcome = adapter.UpdateRevitView(
                new UpdateRevitViewRequest
                {
                    ViewUniqueId = perspectiveView.UniqueId,
                    PoseEnu = pose,
                    HfovDegrees = 78.0,
                    VfovDegrees = 48.0,
                    EffectiveProjection = CameraProjectionMode.ThreePoint,
                    ViewSidecarToSave = new ViewCameraSidecar { HfovDegrees = 78.0 }
                },
                frame);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsTrue(outcome.SidecarSkippedReadOnlySchema);
            Assert.AreEqual(2, outcome.StoredSchemaVersion);
            Assert.IsFalse(string.IsNullOrWhiteSpace(outcome.WarningMessage));

            // Native view orientation WAS updated
            CameraSnapshotOutcome reread = adapter.ReadCameraSnapshot(perspectiveView.UniqueId, frame);
            Assert.IsTrue(reread.Succeeded);
            Assert.AreEqual(22.0, reread.Snapshot!.PoseEnu.PositionEnu.EastMeters, 1e-3);

            // Newer schema DataStorage payload was NOT overwritten
            CameraViewsAndSidecarsOutcome storageAfter = adapter.ReadViewsAndSidecars();
            Assert.AreEqual(ViewCameraSidecarStorageState.NewerSchemaVersion, storageAfter.StorageState);
            Assert.AreEqual(2, storageAfter.SidecarStore.StoredSchemaVersion);
        }

        [Test]
        public void SaveAsNewView3D_PerspectiveAndTwoPoint_CreatesPerspectiveView_CopiesSectionBox_AndPersistsClonedSidecarWithNullUiDocument()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D sourceWithSectionBox = null!;
            View3D sourceWithoutSectionBox = null!;

            doc.ExecuteTransaction("Create Source 3D Views For SaveAs", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                sourceWithSectionBox = View3D.CreateIsometric(doc, vft.Id);
                sourceWithSectionBox.Name = "Source SectionBox Ortho";
                var sectionBox = new BoundingBoxXYZ
                {
                    Min = new XYZ(-25.0, -15.0, 0.0),
                    Max = new XYZ(35.0, 45.0, 30.0)
                };
                sourceWithSectionBox.SetSectionBox(sectionBox);
                sourceWithSectionBox.IsSectionBoxActive = true;

                sourceWithoutSectionBox = View3D.CreatePerspective(doc, vft.Id);
                sourceWithoutSectionBox.Name = "Source Unboxed Persp";
                sourceWithoutSectionBox.IsSectionBoxActive = false;
            });

            var frame = new GeolocationFrame(
                new GeolocationAnchor
                {
                    LatitudeDegrees = 42.3601,
                    LongitudeDegrees = -71.0589,
                    TrueNorthAngleDegrees = 20.0
                });

            // Isolated document with UiDocument == null must succeed safely without throwing
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);

            double twoPointShiftRad = 18.0 * Math.PI / 180.0;
            CameraPoseEnu twoPointPose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(16.0, -28.0, 10.5),
                new EnuDirection(0.0, 1.0, 0.0),
                new EnuDirection(0.0, 0.0, 1.0),
                verticalShiftRad: twoPointShiftRad);

            CameraWriteOutcome twoPointOutcome = adapter.SaveAsNewView3D(
                new SaveAsNewViewRequest
                {
                    SourceViewUniqueId = sourceWithSectionBox.UniqueId,
                    NewViewName = "Saved TwoPoint Copy",
                    PoseEnu = twoPointPose,
                    HfovDegrees = 82.0,
                    VfovDegrees = 52.0,
                    SyncRevitVfov = false,
                    EffectiveProjection = CameraProjectionMode.TwoPoint,
                    VerticalShiftRad = twoPointShiftRad,
                    OrthoWidthMeters = 50.0,
                    ViewSidecarToSave = new ViewCameraSidecar
                    {
                        HfovDegrees = 82.0,
                        SyncRevitVfov = false,
                        ProjectionOverride = CameraProjectionMode.TwoPoint,
                        VerticalShiftRad = twoPointShiftRad,
                        TimeOfDayOverrideIso = "2026-06-21T20:00:00Z",
                        Extensions = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["tilesViewer"] = "{\"preset\":\"veras\"}"
                        }
                    }
                },
                frame);

            Assert.IsTrue(twoPointOutcome.Succeeded, twoPointOutcome.ErrorMessage);
            Assert.IsTrue(twoPointOutcome.IsPerspective);
            Assert.IsTrue(twoPointOutcome.CopiedSectionBox);
            Assert.IsFalse(twoPointOutcome.SidecarSkippedReadOnlySchema);
            Assert.AreEqual("Saved TwoPoint Copy", twoPointOutcome.ViewName);
            Assert.IsFalse(string.IsNullOrWhiteSpace(twoPointOutcome.ViewUniqueId));

            View3D? createdPersp = doc.GetElement(twoPointOutcome.ViewUniqueId) as View3D;
            Assert.IsNotNull(createdPersp);
            Assert.IsTrue(createdPersp!.IsPerspective);
            Assert.IsTrue(createdPersp.IsSectionBoxActive);
            BoundingBoxXYZ copiedBox = createdPersp.GetSectionBox();
            Assert.AreEqual(-25.0, copiedBox.Min.X, 1e-4);
            Assert.AreEqual(-15.0, copiedBox.Min.Y, 1e-4);
            Assert.AreEqual(0.0, copiedBox.Min.Z, 1e-4);
            Assert.AreEqual(35.0, copiedBox.Max.X, 1e-4);
            Assert.AreEqual(45.0, copiedBox.Max.Y, 1e-4);
            Assert.AreEqual(30.0, copiedBox.Max.Z, 1e-4);

            ViewOrientation3D createdOrient = createdPersp.GetOrientation();
            Assert.AreEqual(1.0, createdOrient.ForwardDirection.GetLength(), 1e-6);
            Assert.AreEqual(1.0, createdOrient.UpDirection.GetLength(), 1e-6);
            Assert.AreEqual(0.0, createdOrient.ForwardDirection.DotProduct(createdOrient.UpDirection), 1e-6);
            Assert.IsTrue(createdPersp.CropBoxActive);
            Assert.AreEqual(-0.1, createdPersp.CropBox.Max.Z, 1e-4);

            CameraSnapshotOutcome reread = adapter.ReadCameraSnapshot(createdPersp.UniqueId, frame);
            Assert.IsTrue(reread.Succeeded, reread.ErrorMessage);
            Assert.AreEqual(16.0, reread.Snapshot!.PoseEnu.PositionEnu.EastMeters, 1e-3);
            Assert.AreEqual(-28.0, reread.Snapshot.PoseEnu.PositionEnu.NorthMeters, 1e-3);
            Assert.AreEqual(10.5, reread.Snapshot.PoseEnu.PositionEnu.UpMeters, 1e-3);
            Assert.AreEqual(twoPointShiftRad, reread.Snapshot.PoseEnu.PitchRad, 1e-3);

            CameraViewsAndSidecarsOutcome sidecarsAfter = adapter.ReadViewsAndSidecars();
            Assert.IsTrue(sidecarsAfter.SidecarStore.Sidecars.TryGetValue(createdPersp.UniqueId, out ViewCameraSidecar? savedSidecar));
            Assert.AreEqual(82.0, savedSidecar!.HfovDegrees, 1e-6);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, savedSidecar.ProjectionOverride);
            Assert.AreEqual(twoPointShiftRad, savedSidecar.VerticalShiftRad!.Value, 1e-6);
            Assert.AreEqual("2026-06-21T20:00:00Z", savedSidecar.TimeOfDayOverrideIso);
            Assert.AreEqual("{\"preset\":\"veras\"}", savedSidecar.Extensions["tilesViewer"]);

            // ThreePoint from a source view without an active SectionBox leaves SectionBox inactive
            CameraPoseEnu threePointPose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(5.0, -15.0, 8.0),
                new EnuDirection(0.0, 1.0, -0.1).Normalized(),
                new EnuDirection(0.0, 0.0, 1.0));
            CameraWriteOutcome threePointOutcome = adapter.SaveAsNewView3D(
                new SaveAsNewViewRequest
                {
                    SourceViewUniqueId = sourceWithoutSectionBox.UniqueId,
                    NewViewName = "Saved ThreePoint Copy",
                    PoseEnu = threePointPose,
                    HfovDegrees = 70.0,
                    VfovDegrees = 45.0,
                    EffectiveProjection = CameraProjectionMode.ThreePoint
                },
                frame);
            Assert.IsTrue(threePointOutcome.Succeeded, threePointOutcome.ErrorMessage);
            Assert.IsTrue(threePointOutcome.IsPerspective);
            Assert.IsFalse(threePointOutcome.CopiedSectionBox);
            View3D? createdThreePoint = doc.GetElement(threePointOutcome.ViewUniqueId) as View3D;
            Assert.IsNotNull(createdThreePoint);
            Assert.IsTrue(createdThreePoint!.IsPerspective);
            Assert.IsFalse(createdThreePoint.IsSectionBoxActive);
        }

        [Test]
        public void SaveAsNewView3D_Orthographic_CreatesIsometricView_CopiesSectionBox_AndScalesCropWidthWithoutPerspectiveNearPlane()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            View3D sourcePersp = null!;

            doc.ExecuteTransaction("Create Perspective Source With SectionBox", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType vft = Get3DViewFamilyType(doc);
                sourcePersp = View3D.CreatePerspective(doc, vft.Id);
                sourcePersp.Name = "Source Persp For Ortho SaveAs";
                sourcePersp.SetSectionBox(new BoundingBoxXYZ
                {
                    Min = new XYZ(-10.0, -20.0, -5.0),
                    Max = new XYZ(40.0, 30.0, 25.0)
                });
                sourcePersp.IsSectionBoxActive = true;
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);
            CameraPoseEnu orthoPose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(30.0, -30.0, 25.0),
                new EnuDirection(-0.5, 0.5, -0.5).Normalized(),
                new EnuDirection(0.0, 0.0, 1.0),
                orthographicWidthMeters: 60.96); // 200 ft

            CameraWriteOutcome outcome = adapter.SaveAsNewView3D(
                new SaveAsNewViewRequest
                {
                    SourceViewUniqueId = sourcePersp.UniqueId,
                    NewViewName = "Saved Isometric Copy",
                    PoseEnu = orthoPose,
                    EffectiveProjection = CameraProjectionMode.Orthographic,
                    OrthoWidthMeters = 60.96,
                    ViewSidecarToSave = new ViewCameraSidecar { HfovDegrees = 70.0 }
                },
                frame);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsFalse(outcome.IsPerspective);
            Assert.IsTrue(outcome.CopiedSectionBox);

            View3D? createdOrtho = doc.GetElement(outcome.ViewUniqueId) as View3D;
            Assert.IsNotNull(createdOrtho);
            Assert.IsFalse(createdOrtho!.IsPerspective);
            Assert.IsTrue(createdOrtho.IsSectionBoxActive);
            Assert.IsTrue(createdOrtho.CropBoxActive, "Orthographic SaveAsNewView3D must activate CropBox so scaled width survives read-back.");
            BoundingBoxXYZ copiedBox = createdOrtho.GetSectionBox();
            Assert.AreEqual(-10.0, copiedBox.Min.X, 1e-4);
            Assert.AreEqual(40.0, copiedBox.Max.X, 1e-4);
            double widthFeet = createdOrtho.CropBox.Max.X - createdOrtho.CropBox.Min.X;
            double heightFeet = createdOrtho.CropBox.Max.Y - createdOrtho.CropBox.Min.Y;
            Assert.AreEqual(200.0, widthFeet, 1e-3);
            Assert.Greater(
                heightFeet,
                10.0,
                "Isometric SaveAs must preserve orthographic crop extents rather than collapsing to perspective nearFt = 0.1 bounds.");

            CameraSnapshotOutcome reread = adapter.ReadCameraSnapshot(createdOrtho.UniqueId, frame);
            Assert.IsTrue(reread.Succeeded, reread.ErrorMessage);
            Assert.AreEqual(60.96, reread.Snapshot!.OrthoWidthMeters, 0.05);
        }

        [Test]
        public void SaveAsNewView3D_InvalidNamesAndCollisions_FailCleanly()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            doc.ExecuteTransaction("Create Existing Named View", FailurePipelines.ObserveOnly(), () =>
            {
                View3D existing = View3D.CreatePerspective(doc, Get3DViewFamilyType(doc).Id);
                existing.Name = "Existing Camera View";
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);
            CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(0, -20, 10),
                new EnuDirection(0, 1, 0),
                new EnuDirection(0, 0, 1));

            CameraWriteOutcome blankOutcome = adapter.SaveAsNewView3D(
                new SaveAsNewViewRequest { NewViewName = "   ", PoseEnu = pose },
                frame);
            Assert.IsFalse(blankOutcome.Succeeded);
            Assert.IsTrue(blankOutcome.IsInvalidViewName);

            CameraWriteOutcome invalidCharOutcome = adapter.SaveAsNewView3D(
                new SaveAsNewViewRequest { NewViewName = "Invalid:View{Name}", PoseEnu = pose },
                frame);
            Assert.IsFalse(invalidCharOutcome.Succeeded);
            Assert.IsTrue(invalidCharOutcome.IsInvalidViewName);

            CameraWriteOutcome collisionOutcome = adapter.SaveAsNewView3D(
                new SaveAsNewViewRequest { NewViewName = "existing camera view", PoseEnu = pose },
                frame);
            Assert.IsFalse(collisionOutcome.Succeeded);
            Assert.IsTrue(collisionOutcome.IsNameConflict);
        }

        [Test]
        public void SaveAsNewView3D_OnNewerSchemaVersion_CreatesNativeViewAndSkipsSidecarWithoutOverwriting()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Imperial);
            const string futurePayload = "{\"SchemaVersion\": 2, \"Sidecars\": {\"future-view\": {\"HfovDegrees\": 68.0}}}";

            doc.ExecuteTransaction("Write Future Schema Sidecar", FailurePipelines.ObserveOnly(), () =>
            {
                Schema schema = SyntheticCameraStorage.GetOrCreateSchema();
                DataStorage storage = DataStorage.Create(doc);
                storage.Name = SyntheticCameraStorage.DataStorageName;
                var entity = new Entity(schema);
                entity.Set(schema.GetField(SyntheticCameraStorage.JsonDataFieldName), futurePayload);
                storage.SetEntity(entity);
            });

            var frame = new GeolocationFrame(new GeolocationAnchor { LatitudeDegrees = 42.3601, LongitudeDegrees = -71.0589 });
            var adapter = new RevitCameraAdapter(doc, uiDocument: null);
            CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(
                new EnuPointMeters(12.0, -18.0, 9.0),
                new EnuDirection(0.0, 1.0, 0.0),
                new EnuDirection(0.0, 0.0, 1.0));

            CameraWriteOutcome outcome = adapter.SaveAsNewView3D(
                new SaveAsNewViewRequest
                {
                    NewViewName = "Future Schema SaveAs Copy",
                    PoseEnu = pose,
                    HfovDegrees = 76.0,
                    VfovDegrees = 48.0,
                    EffectiveProjection = CameraProjectionMode.ThreePoint,
                    ViewSidecarToSave = new ViewCameraSidecar { HfovDegrees = 76.0 }
                },
                frame);

            Assert.IsTrue(outcome.Succeeded, outcome.ErrorMessage);
            Assert.IsTrue(outcome.SidecarSkippedReadOnlySchema);
            Assert.AreEqual(2, outcome.StoredSchemaVersion);
            Assert.IsFalse(string.IsNullOrWhiteSpace(outcome.WarningMessage));

            View3D? created = doc.GetElement(outcome.ViewUniqueId) as View3D;
            Assert.IsNotNull(created);
            Assert.AreEqual("Future Schema SaveAs Copy", created!.Name);

            // Newer schema DataStorage payload was NOT overwritten
            CameraViewsAndSidecarsOutcome storageAfter = adapter.ReadViewsAndSidecars();
            Assert.AreEqual(ViewCameraSidecarStorageState.NewerSchemaVersion, storageAfter.StorageState);
            Assert.AreEqual(2, storageAfter.SidecarStore.StoredSchemaVersion);
        }

        private static ViewFamilyType Get3DViewFamilyType(Document doc) =>
            new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .First(vft => vft.ViewFamily == ViewFamily.ThreeDimensional);

        private static Level GetFirstLevel(Document doc) =>
            new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .First();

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
