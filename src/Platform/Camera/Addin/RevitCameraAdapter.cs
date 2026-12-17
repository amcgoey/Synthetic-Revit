using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.Revit;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Revit API implementation of <see cref="IRevitCameraAdapter"/> backed by zero-geometry camera probing
    /// and project-only <see cref="SyntheticCameraStorage"/> DataStorage.
    /// </summary>
    public sealed class RevitCameraAdapter : IRevitCameraAdapter
    {
        private readonly Document _document;
        private readonly Func<DateTimeOffset> _localClock;

        /// <summary>
        /// Initializes a new instance of the <see cref="RevitCameraAdapter"/> class.
        /// </summary>
        public RevitCameraAdapter(
            Document document,
            UIDocument? uiDocument = null,
            Func<DateTimeOffset>? localClock = null)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
            UiDocument = uiDocument;
            _localClock = localClock ?? (() => DateTimeOffset.Now);
        }

        internal UIDocument? UiDocument { get; }

        /// <inheritdoc />
        public CameraViewsAndSidecarsOutcome ReadViewsAndSidecars()
        {
            if (!_document.IsValidObject)
            {
                return new CameraViewsAndSidecarsOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Revit document is no longer valid."
                };
            }

            if (_document.IsFamilyDocument)
            {
                return new CameraViewsAndSidecarsOutcome
                {
                    Succeeded = false,
                    IsUnsupportedDocument = true,
                    IsReadOnlyDocument = _document.IsReadOnly,
                    DocumentTitle = _document.Title,
                    ErrorMessage = "Camera views and sidecar storage are only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            string? activeViewUniqueId = _document.ActiveView != null && _document.ActiveView.IsValidObject
                ? _document.ActiveView.UniqueId
                : null;

            List<RevitCameraViewInfo> views = CollectEligibleViews(_document, activeViewUniqueId);

            Schema? schema = SyntheticCameraStorage.LookupSchema();
            ReadStoredSidecars(
                _document,
                schema,
                out ViewCameraSidecarStorageState storageState,
                out ViewCameraSidecarStore sidecarStore,
                out string? parseError);

            return new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                IsUnsupportedDocument = false,
                IsReadOnlyDocument = _document.IsReadOnly,
                DocumentTitle = _document.Title,
                ActiveViewUniqueId = activeViewUniqueId,
                Views = views,
                StorageState = storageState,
                SidecarStore = sidecarStore,
                ErrorMessage = parseError
            };
        }

        /// <inheritdoc />
        public CameraSnapshotOutcome ReadCameraSnapshot(string viewUniqueId, GeolocationFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            if (!_document.IsValidObject)
            {
                return new CameraSnapshotOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Revit document is no longer valid."
                };
            }

            if (_document.IsFamilyDocument)
            {
                return new CameraSnapshotOutcome
                {
                    Succeeded = false,
                    IsUnsupportedDocument = true,
                    ErrorMessage = "Camera snapshots are only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            if (string.IsNullOrWhiteSpace(viewUniqueId))
            {
                return new CameraSnapshotOutcome
                {
                    Succeeded = false,
                    IsViewNotFound = true,
                    ErrorMessage = "View UniqueId cannot be empty."
                };
            }

            View3D? view = _document.GetElement(viewUniqueId) as View3D;
            if (view == null || !view.IsValidObject || view.IsTemplate)
            {
                return new CameraSnapshotOutcome
                {
                    Succeeded = false,
                    IsViewNotFound = true,
                    ErrorMessage = $"Revit View3D '{viewUniqueId}' was not found or is a view template."
                };
            }

            ViewOrientation3D orientation = view.GetOrientation();
            XYZ eye = orientation.EyePosition;
            XYZ fwd = orientation.ForwardDirection;
            XYZ up = orientation.UpDirection;

            // Restrict affine point transforms strictly to eye position; use pure rotation-only helpers for directions.
            EnuPointMeters positionEnu = frame.RevitInternalToEnu(new GeoPoint3D(eye.X, eye.Y, eye.Z));
            EnuDirection forwardEnu = frame.RevitInternalDirectionToEnu(fwd.X, fwd.Y, fwd.Z).Normalized();
            EnuDirection upEnu = frame.RevitInternalDirectionToEnu(up.X, up.Y, up.Z).Normalized();

            ProbedCameraMetrics probed = CameraProbeExportContext.ProbeView(_document, view);

            Schema? schema = SyntheticCameraStorage.LookupSchema();
            ReadStoredSidecars(_document, schema, out _, out ViewCameraSidecarStore sidecarStore, out _);
            sidecarStore.Sidecars.TryGetValue(view.UniqueId, out ViewCameraSidecar? sidecar);

            CameraProjectionMode nativeProjection = view.IsPerspective
                ? CameraProjectionMode.ThreePoint
                : CameraProjectionMode.Orthographic;
            CameraProjectionMode effectiveProjection = sidecar?.ProjectionOverride ?? nativeProjection;

            CameraFovMath.ComputeHeadingAndPitch(forwardEnu, upEnu, out _, out double pitchRad);
            double verticalShiftRad = effectiveProjection == CameraProjectionMode.TwoPoint
                ? CameraFovMath.ClampVerticalShiftRad(sidecar?.VerticalShiftRad ?? pitchRad)
                : 0.0;

            CameraPoseEnu poseEnu = CameraFovMath.BuildPoseFromRevitOrientation(
                positionEnu: positionEnu,
                forwardEnu: forwardEnu,
                upEnu: upEnu,
                orthographicWidthMeters: probed.OrthoWidthMeters,
                verticalShiftRad: verticalShiftRad);

            RevitSunState sunState = ReadSunState(_document, view);

            var snapshot = new RevitCameraSnapshot(
                viewUniqueId: view.UniqueId,
                viewName: view.Name,
                isDefault3D: RevitCameraViewInfo.IsDefault3DViewName(view.Name),
                isPerspective: view.IsPerspective,
                isLocked: view.IsLocked,
                canSaveOrientation: view.CanSaveOrientation(),
                hasSectionBox: view.IsSectionBoxActive,
                revitHfovDegrees: probed.HfovDegrees,
                revitVfovDegrees: probed.VfovDegrees,
                orthoWidthMeters: probed.OrthoWidthMeters,
                usedFovFallback: probed.UsedFovFallback,
                poseEnu: poseEnu,
                effectiveProjection: effectiveProjection,
                sunState: sunState);

            return new CameraSnapshotOutcome
            {
                Succeeded = true,
                Snapshot = snapshot
            };
        }

        /// <inheritdoc />
        public CameraSidecarSaveOutcome SaveViewSidecars(ViewCameraSidecarStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));

            if (!_document.IsValidObject)
            {
                return new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Revit document is no longer valid."
                };
            }

            if (_document.IsFamilyDocument)
            {
                return new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    IsUnsupportedDocument = true,
                    ErrorMessage = "Camera sidecar storage is only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            if (_document.IsReadOnly)
            {
                return new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    IsReadOnlyDocument = true,
                    ErrorMessage = $"Document '{_document.Title}' is read-only and cannot save camera view sidecars."
                };
            }

            // Refuse to overwrite newer-schema payloads (> v1) on either caller store metadata or live DataStorage.
            if (store.IsReadOnlySchema || store.StoredSchemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion)
            {
                int version = Math.Max(store.StoredSchemaVersion, store.SchemaVersion);
                return new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    IsReadOnlySchema = true,
                    StoredSchemaVersion = version,
                    ErrorMessage = $"Camera view sidecar storage uses newer SchemaVersion {version} (> {ViewCameraSidecarStore.CurrentSchemaVersion}) and is read-only."
                };
            }

            Schema? existingSchema = SyntheticCameraStorage.LookupSchema();
            ReadStoredSidecars(
                _document,
                existingSchema,
                out ViewCameraSidecarStorageState existingState,
                out ViewCameraSidecarStore existingStore,
                out string? existingError);

            if (existingState == ViewCameraSidecarStorageState.NewerSchemaVersion ||
                existingStore.IsReadOnlySchema ||
                existingStore.StoredSchemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion)
            {
                return new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    IsReadOnlySchema = true,
                    StoredSchemaVersion = existingStore.StoredSchemaVersion,
                    ErrorMessage = existingError ??
                                   $"Camera view sidecar storage uses newer SchemaVersion {existingStore.StoredSchemaVersion} (> {ViewCameraSidecarStore.CurrentSchemaVersion}) and is read-only."
                };
            }

            List<string> validViewUniqueIds = CollectEligibleViews(_document, activeViewUniqueId: null)
                .Select(v => v.ViewUniqueId)
                .ToList();

            ViewCameraSidecarStore toPersist = store.CloneNormalized();
            int prunedCount = toPersist.PruneOrphans(validViewUniqueIds);
            string json = ViewCameraSidecarSerializer.Serialize(toPersist);

            FailureProcessingReport? failureReport = null;
            try
            {
                _document.ExecuteCommittedBatchGroup("Save Camera View Sidecars", () =>
                {
                    failureReport = _document.ExecuteTransaction(
                        "Save Camera View Sidecars",
                        FailurePipelines.ObserveOnly(),
                        () => WriteSidecarJsonToDataStorage(json));
                });

                return new CameraSidecarSaveOutcome
                {
                    Succeeded = true,
                    StoredSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion,
                    PrunedOrphanCount = prunedCount,
                    FailureReport = failureReport
                };
            }
            catch (Exception ex)
            {
                return new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    IsReadOnlyDocument = _document.IsReadOnly,
                    FailureReport = failureReport,
                    ErrorMessage = $"Failed to save camera view sidecars in '{_document.Title}': {ex.Message}"
                };
            }
        }

        /// <summary>
        /// Purges <see cref="SyntheticCameraStorage"/> entities and empty DataStorage elements from
        /// <paramref name="document"/> via <see cref="StorageUtil.PurgeSchema"/> across Revit 2023–2027.
        /// </summary>
        public static StoragePurgeOutcome PurgeSchema(Document document, bool eraseSchemaFromDocument = false)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));

            Schema? schema = SyntheticCameraStorage.LookupSchema();
            if (schema == null || !schema.IsValidObject)
            {
                return new StoragePurgeOutcome();
            }

            return StorageUtil.PurgeSchema(
                new[] { schema },
                document,
                eraseSchemaFromDocument);
        }

        private RevitSunState ReadSunState(Document doc, View3D view)
        {
            SunAndShadowSettings? sunSettings = ResolveSunAndShadowSettings(doc, view);
            SiteLocation? site = doc.SiteLocation;
            double timeZoneHours = site != null ? site.TimeZone : 0.0;
            bool usesDst = ResolveUsesDst(doc, view, sunSettings);

            if (sunSettings == null || !sunSettings.IsValidObject || sunSettings.SunAndShadowType == SunAndShadowType.Lighting)
            {
                return CameraSunMath.ResolveLightingFallback(_localClock);
            }

            RevitSunMode mode = sunSettings.SunAndShadowType switch
            {
                SunAndShadowType.OneDayStudy => RevitSunMode.SingleDay,
                SunAndShadowType.MultiDayStudy => RevitSunMode.MultiDay,
                _ => RevitSunMode.StillImage
            };

            DateTime startUtc = sunSettings.StartDateAndTime;
            return CameraSunMath.CreateFromRevitSunSettings(
                mode: mode,
                startDateAndTimeUtc: startUtc,
                timeZoneHours: timeZoneHours,
                usesDst: usesDst,
                localClock: _localClock);
        }

        private static SunAndShadowSettings? ResolveSunAndShadowSettings(Document doc, View3D view)
        {
            if (view.SunAndShadowSettings != null && view.SunAndShadowSettings.IsValidObject)
            {
                return view.SunAndShadowSettings;
            }

            View3D? fallbackView = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .FirstOrDefault(v =>
                    v.IsValidObject &&
                    !v.IsTemplate &&
                    v.SunAndShadowSettings != null &&
                    v.SunAndShadowSettings.IsValidObject);
            if (fallbackView?.SunAndShadowSettings != null)
            {
                return fallbackView.SunAndShadowSettings;
            }

            return SunAndShadowSettings.GetActiveSunAndShadowSettings(doc) as SunAndShadowSettings;
        }

        private static bool ResolveUsesDst(Document doc, View3D view, SunAndShadowSettings? resolvedSettings)
        {
            if (view.SunAndShadowSettings != null && view.SunAndShadowSettings.IsValidObject)
            {
                return view.SunAndShadowSettings.UsesDST;
            }

            if (resolvedSettings != null && resolvedSettings.IsValidObject)
            {
                return resolvedSettings.UsesDST;
            }

            SunAndShadowSettings? globalSun = SunAndShadowSettings.GetActiveSunAndShadowSettings(doc) as SunAndShadowSettings;
            return globalSun != null && globalSun.IsValidObject && globalSun.UsesDST;
        }

        private void WriteSidecarJsonToDataStorage(string json)
        {
            Schema schema = SyntheticCameraStorage.GetOrCreateSchema();
            List<DataStorage> existing = FindStorageElements(_document, schema);

            DataStorage target;
            if (existing.Count > 0)
            {
                target = existing[0];
                for (int i = 1; i < existing.Count; i++)
                {
                    _document.Delete(existing[i].Id);
                }
            }
            else
            {
                target = DataStorage.Create(_document);
                target.Name = SyntheticCameraStorage.DataStorageName;
            }

            var entity = new Entity(schema);
            entity.Set(schema.GetField(SyntheticCameraStorage.JsonDataFieldName), json);
            target.SetEntity(entity);
        }

        private static List<RevitCameraViewInfo> CollectEligibleViews(Document doc, string? activeViewUniqueId)
        {
            var views = new List<RevitCameraViewInfo>();
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (View3D view in collector.OfClass(typeof(View3D)).Cast<View3D>())
                {
                    if (!view.IsValidObject || view.IsTemplate)
                    {
                        continue;
                    }

                    bool isActive = activeViewUniqueId != null &&
                                    string.Equals(view.UniqueId, activeViewUniqueId, StringComparison.Ordinal);

                    views.Add(new RevitCameraViewInfo(
                        viewUniqueId: view.UniqueId,
                        viewName: view.Name,
                        isDefault3D: RevitCameraViewInfo.IsDefault3DViewName(view.Name),
                        isPerspective: view.IsPerspective,
                        isLocked: view.IsLocked,
                        canSaveOrientation: view.CanSaveOrientation(),
                        hasSectionBox: view.IsSectionBoxActive,
                        isActive: isActive));
                }
            }

            views.Sort((a, b) => string.Compare(a.ViewName, b.ViewName, StringComparison.OrdinalIgnoreCase));
            return views;
        }

        private static List<DataStorage> FindStorageElements(Document doc, Schema schema)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(DataStorage))
                .WherePasses(new ExtensibleStorageFilter(schema.GUID))
                .Cast<DataStorage>()
                .ToList();
        }

        private static void ReadStoredSidecars(
            Document doc,
            Schema? schema,
            out ViewCameraSidecarStorageState storageState,
            out ViewCameraSidecarStore sidecarStore,
            out string? errorMessage)
        {
            storageState = ViewCameraSidecarStorageState.None;
            sidecarStore = new ViewCameraSidecarStore();
            errorMessage = null;

            if (schema == null || !schema.IsValidObject)
            {
                return;
            }

            List<DataStorage> storages = FindStorageElements(doc, schema);
            if (storages.Count == 0)
            {
                return;
            }

            Entity entity = storages[0].GetEntity(schema);
            if (!entity.IsValid())
            {
                return;
            }

            Field? jsonField = schema.GetField(SyntheticCameraStorage.JsonDataFieldName);
            string? rawJson = jsonField != null ? entity.Get<string>(jsonField) : null;

            ViewCameraSidecarParseResult parsed = ViewCameraSidecarSerializer.Deserialize(rawJson);
            storageState = parsed.State;
            sidecarStore = parsed.Store;
            errorMessage = parsed.ErrorMessage;
        }
    }
}
