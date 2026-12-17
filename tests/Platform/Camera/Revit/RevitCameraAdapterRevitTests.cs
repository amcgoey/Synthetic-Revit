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
            Assert.IsFalse(reload2.SidecarStore.Sidecars.ContainsKey(viewB.UniqueId));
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
