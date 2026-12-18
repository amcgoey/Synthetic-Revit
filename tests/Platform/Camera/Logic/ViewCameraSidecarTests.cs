using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Platform.Camera;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.Camera
{
    [TestFixture]
    [UnitTest]
    public class ViewCameraSidecarTests
    {
        [Test]
        public void Defaults_MatchEnscapeHfovAndEmptyExtensions()
        {
            var sidecar = new ViewCameraSidecar();

            Assert.AreEqual(70.0, sidecar.HfovDegrees, 1e-12);
            Assert.IsFalse(sidecar.SyncRevitVfov);
            Assert.IsNull(sidecar.ProjectionOverride);
            Assert.IsNull(sidecar.VerticalShiftRad);
            Assert.IsNull(sidecar.TimeOfDayOverrideIso);
            Assert.IsNotNull(sidecar.Extensions);
            Assert.AreEqual(0, sidecar.Extensions.Count);
        }

        [Test]
        public void Serializer_RoundTripsSidecarsClampingValuesAndPreservingOpaqueExtensions()
        {
            var store = new ViewCameraSidecarStore();
            store.Sidecars["view-1"] = new ViewCameraSidecar
            {
                HfovDegrees = 180.0, // should clamp to 140
                SyncRevitVfov = true,
                ProjectionOverride = CameraProjectionMode.TwoPoint,
                VerticalShiftRad = 1.5, // should clamp to +pi/4
                TimeOfDayOverrideIso = "2026-06-21T18:30:00Z",
                Extensions = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["tilesViewer"] = "{\"safeFrame\":true,\"widthPx\":3840}"
                }
            };
            store.Sidecars["view-2"] = new ViewCameraSidecar
            {
                HfovDegrees = 4.0, // should clamp to 10
                ProjectionOverride = CameraProjectionMode.Orthographic,
                VerticalShiftRad = -2.0 // should clamp to -pi/4
            };

            string json = ViewCameraSidecarSerializer.Serialize(store);
            ViewCameraSidecarParseResult parsed = ViewCameraSidecarSerializer.Deserialize(json);

            Assert.AreEqual(ViewCameraSidecarStorageState.Valid, parsed.State);
            Assert.AreEqual(ViewCameraSidecarStore.CurrentSchemaVersion, parsed.StoredSchemaVersion);
            Assert.IsFalse(parsed.Store.IsReadOnlySchema);
            Assert.AreEqual(2, parsed.Store.Sidecars.Count);

            ViewCameraSidecar v1 = parsed.Store.Sidecars["view-1"];
            Assert.AreEqual(140.0, v1.HfovDegrees, 1e-9);
            Assert.IsTrue(v1.SyncRevitVfov);
            Assert.AreEqual(CameraProjectionMode.TwoPoint, v1.ProjectionOverride);
            Assert.AreEqual(Math.PI / 4.0, v1.VerticalShiftRad!.Value, 1e-9);
            Assert.AreEqual("2026-06-21T18:30:00Z", v1.TimeOfDayOverrideIso);
            Assert.AreEqual("{\"safeFrame\":true,\"widthPx\":3840}", v1.Extensions["tilesViewer"]);

            ViewCameraSidecar v2 = parsed.Store.Sidecars["view-2"];
            Assert.AreEqual(10.0, v2.HfovDegrees, 1e-9);
            Assert.AreEqual(CameraProjectionMode.Orthographic, v2.ProjectionOverride);
            Assert.AreEqual(-Math.PI / 4.0, v2.VerticalShiftRad!.Value, 1e-9);
            Assert.IsNotNull(v2.Extensions);
        }

        [Test]
        public void Deserialize_DetectsNewerSchemaVersionAsReadOnlyWithoutThrowing()
        {
            const string futureJson = "{\"SchemaVersion\": 2, \"Sidecars\": {\"v1\": {\"HfovDegrees\": 65.0}}}";

            ViewCameraSidecarParseResult parsed = ViewCameraSidecarSerializer.Deserialize(futureJson);

            Assert.AreEqual(ViewCameraSidecarStorageState.NewerSchemaVersion, parsed.State);
            Assert.AreEqual(2, parsed.StoredSchemaVersion);
            Assert.IsTrue(parsed.Store.IsReadOnlySchema);
            Assert.AreEqual(2, parsed.Store.StoredSchemaVersion);
            Assert.IsFalse(string.IsNullOrWhiteSpace(parsed.ErrorMessage));
        }

        [Test]
        public void Deserialize_ReportsCorruptOnEmptyMissingVersionOrInvalidJson()
        {
            Assert.AreEqual(ViewCameraSidecarStorageState.Corrupt, ViewCameraSidecarSerializer.Deserialize(null).State);
            Assert.AreEqual(ViewCameraSidecarStorageState.Corrupt, ViewCameraSidecarSerializer.Deserialize("   ").State);
            Assert.AreEqual(ViewCameraSidecarStorageState.Corrupt, ViewCameraSidecarSerializer.Deserialize("{not json").State);
            Assert.AreEqual(ViewCameraSidecarStorageState.Corrupt, ViewCameraSidecarSerializer.Deserialize("{\"Sidecars\":{}}").State);
            Assert.AreEqual(ViewCameraSidecarStorageState.Corrupt, ViewCameraSidecarSerializer.Deserialize("{\"SchemaVersion\":0}").State);
        }

        [Test]
        public void PruneOrphans_RemovesMissingViewsAndPreservesExistingViews()
        {
            var store = new ViewCameraSidecarStore();
            store.Sidecars["keep-1"] = new ViewCameraSidecar { HfovDegrees = 60.0 };
            store.Sidecars["orphan-1"] = new ViewCameraSidecar { HfovDegrees = 80.0 };
            store.Sidecars["keep-2"] = new ViewCameraSidecar { HfovDegrees = 75.0 };
            store.Sidecars["orphan-2"] = new ViewCameraSidecar { HfovDegrees = 90.0 };

            int pruned = store.PruneOrphans(new[] { "keep-1", "keep-2", "other-without-sidecar" });

            Assert.AreEqual(2, pruned);
            Assert.AreEqual(2, store.Sidecars.Count);
            Assert.IsTrue(store.Sidecars.ContainsKey("keep-1"));
            Assert.IsTrue(store.Sidecars.ContainsKey("keep-2"));
            Assert.IsFalse(store.Sidecars.ContainsKey("orphan-1"));
            Assert.IsFalse(store.Sidecars.ContainsKey("orphan-2"));
        }

        [Test]
        public void AreEquivalent_ComparesAllPropertiesToleranceAndExtensions()
        {
            var baseline = new ViewCameraSidecar
            {
                HfovDegrees = 75.0,
                SyncRevitVfov = true,
                ProjectionOverride = CameraProjectionMode.TwoPoint,
                VerticalShiftRad = 0.25,
                TimeOfDayOverrideIso = "2026-06-21T18:00:00Z",
                Extensions = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["tilesViewer"] = "{\"preset\":\"veras\"}",
                    ["other"] = "v1"
                }
            };

            Assert.IsTrue(ViewCameraSidecar.AreEquivalent(null, null));
            Assert.IsTrue(ViewCameraSidecar.AreEquivalent(baseline, baseline));
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, null));
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(null, baseline));

            // Identical clone with different Extensions insertion order and sub-tolerance numeric jitter
            ViewCameraSidecar equivalent = baseline.Clone();
            equivalent.HfovDegrees += 1e-10;
            equivalent.VerticalShiftRad = baseline.VerticalShiftRad!.Value - 1e-10;
            equivalent.Extensions = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["other"] = "v1",
                ["tilesViewer"] = "{\"preset\":\"veras\"}"
            };
            Assert.IsTrue(ViewCameraSidecar.AreEquivalent(baseline, equivalent));

            // Null vs empty Extensions dictionaries are equivalent
            var emptyExtA = new ViewCameraSidecar { Extensions = new Dictionary<string, string>(StringComparer.Ordinal) };
            var emptyExtB = new ViewCameraSidecar { Extensions = null! };
            Assert.IsTrue(ViewCameraSidecar.AreEquivalent(emptyExtA, emptyExtB));

            // Differing HfovDegrees (> 1e-9)
            ViewCameraSidecar diffHfov = baseline.Clone();
            diffHfov.HfovDegrees = 75.001;
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffHfov));

            // Differing SyncRevitVfov
            ViewCameraSidecar diffSync = baseline.Clone();
            diffSync.SyncRevitVfov = false;
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffSync));

            // Differing ProjectionOverride
            ViewCameraSidecar diffProj = baseline.Clone();
            diffProj.ProjectionOverride = CameraProjectionMode.Orthographic;
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffProj));

            // Differing VerticalShiftRad (null vs value, and > 1e-9 delta)
            ViewCameraSidecar diffShiftNull = baseline.Clone();
            diffShiftNull.VerticalShiftRad = null;
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffShiftNull));

            ViewCameraSidecar diffShiftVal = baseline.Clone();
            diffShiftVal.VerticalShiftRad = 0.26;
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffShiftVal));

            // Differing TimeOfDayOverrideIso (ordinal)
            ViewCameraSidecar diffTime = baseline.Clone();
            diffTime.TimeOfDayOverrideIso = "2026-06-21T19:00:00Z";
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffTime));

            ViewCameraSidecar diffTimeNull = baseline.Clone();
            diffTimeNull.TimeOfDayOverrideIso = null;
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffTimeNull));

            // Differing Extensions (count, key, value)
            ViewCameraSidecar diffExtCount = baseline.Clone();
            diffExtCount.Extensions.Remove("other");
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffExtCount));

            ViewCameraSidecar diffExtKey = baseline.Clone();
            diffExtKey.Extensions.Remove("other");
            diffExtKey.Extensions["differentKey"] = "v1";
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffExtKey));

            ViewCameraSidecar diffExtVal = baseline.Clone();
            diffExtVal.Extensions["other"] = "v2";
            Assert.IsFalse(ViewCameraSidecar.AreEquivalent(baseline, diffExtVal));
        }
    }
}
