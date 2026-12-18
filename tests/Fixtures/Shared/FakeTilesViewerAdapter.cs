using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Synthetic.Features.TilesViewer;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;

namespace SyntheticTests.Fixtures
{
    public sealed class FakeTilesViewerAdapter : IRevitTilesViewerAdapter
    {
        public TilesViewerDocumentContext ContextToReturn { get; set; } = new TilesViewerDocumentContext();
        public CameraViewsAndSidecarsOutcome? CameraContextOverride { get; set; }
        public RevitSunState? DefaultSunState { get; set; }
        public Dictionary<string, CameraSnapshotOutcome> CameraSnapshotsByViewId { get; } =
            new Dictionary<string, CameraSnapshotOutcome>(StringComparer.Ordinal);
        public Func<string, GeolocationFrame, CameraSnapshotOutcome>? CameraSnapshotFactory { get; set; }
        public Dictionary<string, GlbExportResult> ExportResultsByViewId { get; } = new Dictionary<string, GlbExportResult>(StringComparer.Ordinal);
        public List<string> ExportedViewIds { get; } = new List<string>();
        public List<(string ViewUniqueId, GeolocationFrame Frame)> ReadCameraSnapshotCalls { get; } =
            new List<(string, GeolocationFrame)>();
        public List<(string ViewUniqueId, GeolocationFrame? Frame)> BundledSnapshotAndExportCalls { get; } =
            new List<(string, GeolocationFrame?)>();
        public List<GeolocationAnchor> SavedAnchors { get; } = new List<GeolocationAnchor>();
        public List<GeolocationAnchor> SyncedAnchors { get; } = new List<GeolocationAnchor>();
        public List<ViewCameraSidecarStore> SavedSidecarStores { get; } = new List<ViewCameraSidecarStore>();
        public List<(UpdateRevitViewRequest Request, GeolocationFrame Frame)> UpdateRevitViewCalls { get; } =
            new List<(UpdateRevitViewRequest, GeolocationFrame)>();
        public List<(SaveAsNewViewRequest Request, GeolocationFrame Frame)> SaveAsNewViewCalls { get; } =
            new List<(SaveAsNewViewRequest, GeolocationFrame)>();
        public CameraSidecarSaveOutcome? SidecarSaveOutcomeOverride { get; set; }
        public CameraWriteOutcome? UpdateRevitViewOutcomeOverride { get; set; }
        public Func<UpdateRevitViewRequest, GeolocationFrame, CameraWriteOutcome>? UpdateRevitViewHandler { get; set; }
        public CameraWriteOutcome? SaveAsNewViewOutcomeOverride { get; set; }
        public Func<SaveAsNewViewRequest, GeolocationFrame, CameraWriteOutcome>? SaveAsNewViewHandler { get; set; }
        private int _createdViewCounter;
        public int HarvestCallCount { get; private set; }
        public int ReadCameraContextCallCount { get; private set; }
        public int DeleteAnchorCallCount { get; private set; }
        public int SyncCallCount { get; private set; }
        public int ImportPropertyLinesCallCount { get; private set; }
        public GeolocationMutationOutcome? MutationOutcomeOverride { get; set; }
        public GeolocationSyncOutcome? SyncOutcomeOverride { get; set; }
        public PropertyLineImportOutcome PropertyLineImportOutcomeToReturn { get; set; } = new PropertyLineImportOutcome();

        public TilesViewerDocumentContext HarvestViewerContext()
        {
            HarvestCallCount++;
            if (ContextToReturn.CameraContext == null)
            {
                ContextToReturn.CameraContext = BuildDefaultCameraContext();
            }

            return ContextToReturn;
        }

        public CameraViewsAndSidecarsOutcome ReadCameraContext()
        {
            ReadCameraContextCallCount++;
            return CameraContextOverride ?? ContextToReturn.CameraContext ?? BuildDefaultCameraContext();
        }

        public CameraSnapshotOutcome ReadViewCameraSnapshot(string viewUniqueId, GeolocationFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            ReadCameraSnapshotCalls.Add((viewUniqueId, frame));

            if (CameraSnapshotFactory != null)
            {
                return CameraSnapshotFactory(viewUniqueId, frame);
            }

            if (CameraSnapshotsByViewId.TryGetValue(viewUniqueId, out CameraSnapshotOutcome? configured))
            {
                return configured;
            }

            TilesViewerViewOption? match = ContextToReturn.EligibleViews.FirstOrDefault(
                v => string.Equals(v.UniqueId, viewUniqueId, StringComparison.Ordinal));
            if (match == null)
            {
                return new CameraSnapshotOutcome
                {
                    Succeeded = false,
                    IsViewNotFound = true,
                    ErrorMessage = $"View '{viewUniqueId}' not found."
                };
            }

            CameraProjectionMode effectiveProjection = match.IsPerspective
                ? CameraProjectionMode.ThreePoint
                : CameraProjectionMode.Orthographic;

            EnuPointMeters eyeEnu = frame.RevitInternalToEnu(new GeoPoint3D(0.0, -50.0, 15.0));
            EnuDirection fwdEnu = frame.RevitInternalDirectionToEnu(0.0, 1.0, -0.15).Normalized();
            EnuDirection upEnu = frame.RevitInternalDirectionToEnu(0.0, 0.15, 1.0).Normalized();
            CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(eyeEnu, fwdEnu, upEnu);

            RevitSunState sunState = DefaultSunState ?? CameraSunMath.CreateFromRevitSunSettings(
                RevitSunMode.StillImage,
                new DateTime(2026, 6, 21, 18, 0, 0, DateTimeKind.Utc),
                timeZoneHours: -5.0,
                usesDst: true);

            return new CameraSnapshotOutcome
            {
                Succeeded = true,
                Snapshot = new RevitCameraSnapshot(
                    viewUniqueId: match.UniqueId,
                    viewName: match.Name,
                    isDefault3D: match.IsDefault3D,
                    isPerspective: match.IsPerspective,
                    isLocked: false,
                    canSaveOrientation: !match.IsDefault3D,
                    hasSectionBox: false,
                    revitHfovDegrees: 62.0,
                    revitVfovDegrees: 38.0,
                    orthoWidthMeters: CameraFovMath.DefaultOrthoWidthMeters,
                    usedFovFallback: false,
                    poseEnu: pose,
                    effectiveProjection: effectiveProjection,
                    sunState: sunState)
            };
        }

        public CameraSidecarSaveOutcome SaveViewSidecars(ViewCameraSidecarStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));

            if (store.IsReadOnlySchema || store.StoredSchemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion)
            {
                int ver = Math.Max(store.StoredSchemaVersion, store.SchemaVersion);
                return new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    IsReadOnlySchema = true,
                    StoredSchemaVersion = ver,
                    ErrorMessage = $"Camera view sidecar storage uses newer SchemaVersion {ver} and is read-only."
                };
            }

            CameraViewsAndSidecarsOutcome? existingCtx = CameraContextOverride ?? ContextToReturn.CameraContext;
            if (existingCtx != null &&
                (existingCtx.StorageState == ViewCameraSidecarStorageState.NewerSchemaVersion ||
                 existingCtx.SidecarStore.IsReadOnlySchema ||
                 existingCtx.SidecarStore.StoredSchemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion))
            {
                int ver = Math.Max(existingCtx.SidecarStore.StoredSchemaVersion, existingCtx.SidecarStore.SchemaVersion);
                return new CameraSidecarSaveOutcome
                {
                    Succeeded = false,
                    IsReadOnlySchema = true,
                    StoredSchemaVersion = ver,
                    ErrorMessage = existingCtx.ErrorMessage ?? $"Camera view sidecar storage uses newer SchemaVersion {ver} and is read-only."
                };
            }

            if (SidecarSaveOutcomeOverride != null && !SidecarSaveOutcomeOverride.Succeeded)
            {
                return SidecarSaveOutcomeOverride;
            }

            ViewCameraSidecarStore toPersist = store.CloneNormalized();
            int pruned = toPersist.PruneOrphans(ContextToReturn.EligibleViews.Select(v => v.UniqueId));
            toPersist.SchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion;
            toPersist.StoredSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion;
            toPersist.IsReadOnlySchema = false;

            SavedSidecarStores.Add(toPersist.CloneNormalized());

            if (ContextToReturn.CameraContext == null)
            {
                ContextToReturn.CameraContext = BuildDefaultCameraContext();
            }

            ContextToReturn.CameraContext.StorageState = ViewCameraSidecarStorageState.Valid;
            ContextToReturn.CameraContext.SidecarStore = toPersist.CloneNormalized();

            return SidecarSaveOutcomeOverride ?? new CameraSidecarSaveOutcome
            {
                Succeeded = true,
                StoredSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion,
                PrunedOrphanCount = pruned
            };
        }

        public CameraWriteOutcome UpdateRevitView(UpdateRevitViewRequest request, GeolocationFrame frame)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            UpdateRevitViewCalls.Add((request, frame));

            if (UpdateRevitViewHandler != null)
            {
                return UpdateRevitViewHandler(request, frame);
            }

            if (UpdateRevitViewOutcomeOverride != null)
            {
                return UpdateRevitViewOutcomeOverride;
            }

            TilesViewerViewOption? match = ContextToReturn.EligibleViews.FirstOrDefault(
                v => string.Equals(v.UniqueId, request.ViewUniqueId, StringComparison.Ordinal));
            if (match == null)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = request.ViewUniqueId,
                    IsViewNotFound = true,
                    ErrorMessage = $"View '{request.ViewUniqueId}' not found."
                };
            }

            CameraViewsAndSidecarsOutcome? existingCtx = CameraContextOverride ?? ContextToReturn.CameraContext;
            RevitCameraViewInfo? info = existingCtx?.Views.FirstOrDefault(
                v => string.Equals(v.ViewUniqueId, request.ViewUniqueId, StringComparison.Ordinal));

            if (info != null && info.IsLocked)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = match.UniqueId,
                    ViewName = match.Name,
                    IsLocked = true,
                    ErrorMessage = $"View '{match.Name}' is locked."
                };
            }

            bool canSave = info != null ? info.CanSaveOrientation : !match.IsDefault3D;
            if (!canSave)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = match.UniqueId,
                    ViewName = match.Name,
                    CannotSaveOrientation = true,
                    ErrorMessage = $"View '{match.Name}' cannot save its orientation."
                };
            }

            if (!CameraFovMath.IsProjectionCompatibleWithView(match.IsPerspective, request.EffectiveProjection))
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = match.UniqueId,
                    ViewName = match.Name,
                    IsProjectionMismatch = true,
                    ErrorMessage = $"Projection '{request.EffectiveProjection}' is incompatible with view '{match.Name}'."
                };
            }

            bool isReadOnlySchema = existingCtx != null &&
                (existingCtx.StorageState == ViewCameraSidecarStorageState.NewerSchemaVersion ||
                 existingCtx.SidecarStore.IsReadOnlySchema ||
                 existingCtx.SidecarStore.StoredSchemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion);

            int storedVersion = isReadOnlySchema
                ? Math.Max(existingCtx!.SidecarStore.StoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1)
                : ViewCameraSidecarStore.CurrentSchemaVersion;

            if (request.ViewSidecarToSave != null && !isReadOnlySchema)
            {
                if (ContextToReturn.CameraContext == null)
                {
                    ContextToReturn.CameraContext = BuildDefaultCameraContext();
                }

                ViewCameraSidecarStore store = ContextToReturn.CameraContext.SidecarStore.CloneNormalized();
                ViewCameraSidecar sidecar = request.ViewSidecarToSave.Clone();
                sidecar.Normalize();
                store.Sidecars[match.UniqueId] = sidecar;
                store.PruneOrphans(ContextToReturn.EligibleViews.Select(v => v.UniqueId));
                ContextToReturn.CameraContext.StorageState = ViewCameraSidecarStorageState.Valid;
                ContextToReturn.CameraContext.SidecarStore = store;
                SavedSidecarStores.Add(store.CloneNormalized());
            }

            return new CameraWriteOutcome
            {
                Succeeded = true,
                ViewUniqueId = match.UniqueId,
                ViewName = match.Name,
                IsPerspective = match.IsPerspective,
                SidecarSkippedReadOnlySchema = request.ViewSidecarToSave != null && isReadOnlySchema,
                StoredSchemaVersion = storedVersion,
                WarningMessage = request.ViewSidecarToSave != null && isReadOnlySchema
                    ? $"Updated Revit view '{match.Name}', but skipped saving view camera settings because storage uses newer SchemaVersion {storedVersion}."
                    : null
            };
        }

        public CameraWriteOutcome SaveAsNewView3D(SaveAsNewViewRequest request, GeolocationFrame frame)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            SaveAsNewViewCalls.Add((request, frame));

            if (SaveAsNewViewHandler != null)
            {
                return SaveAsNewViewHandler(request, frame);
            }

            if (SaveAsNewViewOutcomeOverride != null)
            {
                return SaveAsNewViewOutcomeOverride;
            }

            string trimmedName = (request.NewViewName ?? string.Empty).Trim();
            string? validationError = RevitViewNameHelper.ValidateNewViewName(
                trimmedName,
                ContextToReturn.EligibleViews.Select(v => v.Name));
            if (validationError != null)
            {
                bool isConflict = ContextToReturn.EligibleViews.Any(
                    v => string.Equals(v.Name, trimmedName, StringComparison.OrdinalIgnoreCase));
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = trimmedName,
                    IsInvalidViewName = !isConflict,
                    IsNameConflict = isConflict,
                    ErrorMessage = validationError
                };
            }

            _createdViewCounter++;
            string newUniqueId = $"view-created-{_createdViewCounter}";
            bool isPerspective = request.EffectiveProjection == CameraProjectionMode.ThreePoint ||
                                 request.EffectiveProjection == CameraProjectionMode.TwoPoint;

            var newOption = new TilesViewerViewOption(
                uniqueId: newUniqueId,
                name: trimmedName,
                isDefault3D: false,
                isPerspective: isPerspective,
                isActive: true);

            var updatedEligible = ContextToReturn.EligibleViews
                .Select(v => new TilesViewerViewOption(v.UniqueId, v.Name, v.IsDefault3D, v.IsPerspective, isActive: false))
                .ToList();
            updatedEligible.Add(newOption);
            updatedEligible.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            ContextToReturn.EligibleViews = updatedEligible;
            ContextToReturn.ActiveViewUniqueId = newUniqueId;

            CameraViewsAndSidecarsOutcome? existingCtx = CameraContextOverride ?? ContextToReturn.CameraContext;
            bool sourceHasSectionBox = existingCtx?.Views.FirstOrDefault(
                v => string.Equals(v.ViewUniqueId, request.SourceViewUniqueId, StringComparison.Ordinal))?.HasSectionBox ?? false;

            bool isReadOnlySchema = existingCtx != null &&
                (existingCtx.StorageState == ViewCameraSidecarStorageState.NewerSchemaVersion ||
                 existingCtx.SidecarStore.IsReadOnlySchema ||
                 existingCtx.SidecarStore.StoredSchemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion);

            int storedVersion = isReadOnlySchema
                ? Math.Max(existingCtx!.SidecarStore.StoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1)
                : ViewCameraSidecarStore.CurrentSchemaVersion;

            if (ContextToReturn.CameraContext == null)
            {
                ContextToReturn.CameraContext = BuildDefaultCameraContext();
            }

            var updatedViewInfos = ContextToReturn.CameraContext.Views
                .Select(v => new RevitCameraViewInfo(
                    v.ViewUniqueId,
                    v.ViewName,
                    v.IsDefault3D,
                    v.IsPerspective,
                    v.IsLocked,
                    v.CanSaveOrientation,
                    v.HasSectionBox,
                    isActive: false))
                .ToList();
            updatedViewInfos.Add(new RevitCameraViewInfo(
                viewUniqueId: newUniqueId,
                viewName: trimmedName,
                isDefault3D: false,
                isPerspective: isPerspective,
                isLocked: false,
                canSaveOrientation: true,
                hasSectionBox: sourceHasSectionBox,
                isActive: true));
            updatedViewInfos.Sort((a, b) => string.Compare(a.ViewName, b.ViewName, StringComparison.OrdinalIgnoreCase));
            ContextToReturn.CameraContext.Views = updatedViewInfos;
            ContextToReturn.CameraContext.ActiveViewUniqueId = newUniqueId;

            if (request.ViewSidecarToSave != null && !isReadOnlySchema)
            {
                ViewCameraSidecarStore store = ContextToReturn.CameraContext.SidecarStore.CloneNormalized();
                ViewCameraSidecar sidecar = request.ViewSidecarToSave.Clone();
                sidecar.Normalize();
                store.Sidecars[newUniqueId] = sidecar;
                store.PruneOrphans(ContextToReturn.EligibleViews.Select(v => v.UniqueId));
                ContextToReturn.CameraContext.StorageState = ViewCameraSidecarStorageState.Valid;
                ContextToReturn.CameraContext.SidecarStore = store;
                SavedSidecarStores.Add(store.CloneNormalized());
            }

            return new CameraWriteOutcome
            {
                Succeeded = true,
                ViewUniqueId = newUniqueId,
                ViewName = trimmedName,
                IsPerspective = isPerspective,
                CopiedSectionBox = sourceHasSectionBox,
                SidecarSkippedReadOnlySchema = request.ViewSidecarToSave != null && isReadOnlySchema,
                StoredSchemaVersion = storedVersion,
                WarningMessage = request.ViewSidecarToSave != null && isReadOnlySchema
                    ? $"Created Revit view '{trimmedName}', but skipped saving view camera settings because storage uses newer SchemaVersion {storedVersion}."
                    : null
            };
        }

        public TilesViewerCameraAndExportOutcome ReadViewCameraSnapshotAndExportGlb(
            string viewUniqueId,
            GeolocationFrame? frame,
            CancellationToken cancellationToken)
        {
            BundledSnapshotAndExportCalls.Add((viewUniqueId, frame));
            TilesViewerDocumentContext context = HarvestViewerContext();
            GeolocationFrame? effectiveFrame = frame ?? TilesViewerPlacementBuilder.Build(context.GeolocationContext).ResolvedFrame;

            CameraSnapshotOutcome snapshot = effectiveFrame != null
                ? ReadViewCameraSnapshot(viewUniqueId, effectiveFrame)
                : new CameraSnapshotOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Geolocation frame unavailable."
                };

            GlbExportResult glb = ExportViewToGlb(viewUniqueId, cancellationToken);
            return new TilesViewerCameraAndExportOutcome
            {
                Context = context,
                CameraSnapshot = snapshot,
                GlbExport = glb
            };
        }

        private CameraViewsAndSidecarsOutcome BuildDefaultCameraContext()
        {
            if (CameraContextOverride != null)
            {
                return CameraContextOverride;
            }

            var views = new List<RevitCameraViewInfo>();
            foreach (TilesViewerViewOption opt in ContextToReturn.EligibleViews)
            {
                views.Add(new RevitCameraViewInfo(
                    viewUniqueId: opt.UniqueId,
                    viewName: opt.Name,
                    isDefault3D: opt.IsDefault3D,
                    isPerspective: opt.IsPerspective,
                    isLocked: false,
                    canSaveOrientation: !opt.IsDefault3D,
                    hasSectionBox: false,
                    isActive: opt.IsActive));
            }

            return new CameraViewsAndSidecarsOutcome
            {
                Succeeded = true,
                DocumentTitle = ContextToReturn.DocumentTitle,
                ActiveViewUniqueId = ContextToReturn.ActiveViewUniqueId,
                Views = views,
                StorageState = ViewCameraSidecarStorageState.None,
                SidecarStore = new ViewCameraSidecarStore()
            };
        }

        public GlbExportResult ExportViewToGlb(string viewUniqueId, CancellationToken cancellationToken)
        {
            ExportedViewIds.Add(viewUniqueId);
            if (ExportResultsByViewId.TryGetValue(viewUniqueId, out GlbExportResult? result))
            {
                return result;
            }

            return GlbExportResult.Succeeded(new byte[] { 0x67, 0x6C, 0x54, 0x46 }, 1, 3, 1);
        }

        public TilesViewerGeolocationMutationOutcome SaveGeolocationAnchor(GeolocationAnchor anchor)
        {
            if (MutationOutcomeOverride != null && !MutationOutcomeOverride.Succeeded)
            {
                return new TilesViewerGeolocationMutationOutcome
                {
                    Mutation = MutationOutcomeOverride,
                    RefreshedContext = ContextToReturn
                };
            }

            GeolocationAnchor saved = anchor.Clone();
            saved.SchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
            SavedAnchors.Add(saved);

            if (ContextToReturn.GeolocationContext != null)
            {
                ContextToReturn.GeolocationContext.StorageState = GeolocationStorageState.Valid;
                ContextToReturn.GeolocationContext.StoredSchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
                ContextToReturn.GeolocationContext.StoredAnchor = saved.Clone();
            }

            return new TilesViewerGeolocationMutationOutcome
            {
                Mutation = MutationOutcomeOverride ?? new GeolocationMutationOutcome { Succeeded = true },
                RefreshedContext = ContextToReturn
            };
        }

        public TilesViewerGeolocationMutationOutcome DeleteGeolocationAnchor()
        {
            DeleteAnchorCallCount++;
            if (MutationOutcomeOverride != null && !MutationOutcomeOverride.Succeeded)
            {
                return new TilesViewerGeolocationMutationOutcome
                {
                    Mutation = MutationOutcomeOverride,
                    RefreshedContext = ContextToReturn
                };
            }

            if (ContextToReturn.GeolocationContext != null)
            {
                ContextToReturn.GeolocationContext.StorageState = GeolocationStorageState.None;
                ContextToReturn.GeolocationContext.StoredSchemaVersion = 0;
                ContextToReturn.GeolocationContext.StoredAnchor = null;
            }

            return new TilesViewerGeolocationMutationOutcome
            {
                Mutation = MutationOutcomeOverride ?? new GeolocationMutationOutcome { Succeeded = true },
                RefreshedContext = ContextToReturn
            };
        }

        public TilesViewerGeolocationSyncOutcome SyncGeolocationToRevit(GeolocationAnchor anchor)
        {
            SyncCallCount++;
            GeolocationAnchor syncedInput = anchor.Clone();
            SyncedAnchors.Add(syncedInput);

            if (SyncOutcomeOverride != null && !SyncOutcomeOverride.Succeeded)
            {
                return new TilesViewerGeolocationSyncOutcome
                {
                    Sync = SyncOutcomeOverride,
                    RefreshedContext = ContextToReturn
                };
            }

            GeolocationAnchor updated = syncedInput.Clone();
            updated.SchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
            updated.SavedUtc = DateTime.UtcNow;

            if (ContextToReturn.GeolocationContext != null)
            {
                ContextToReturn.GeolocationContext.NativeLatitudeDegrees = syncedInput.LatitudeDegrees;
                ContextToReturn.GeolocationContext.NativeLongitudeDegrees = syncedInput.LongitudeDegrees;
                ContextToReturn.GeolocationContext.NativeTrueNorthDegrees = syncedInput.TrueNorthAngleDegrees;
                ContextToReturn.GeolocationContext.StorageState = GeolocationStorageState.Valid;
                ContextToReturn.GeolocationContext.StoredSchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
                updated.AnchorSharedEastFeet = ContextToReturn.GeolocationContext.SurveyPointSharedEastFeet;
                updated.AnchorSharedNorthFeet = ContextToReturn.GeolocationContext.SurveyPointSharedNorthFeet;
                updated.NativeBaseline = GeolocationDriftDetector.CreateBaseline(ContextToReturn.GeolocationContext);
                ContextToReturn.GeolocationContext.StoredAnchor = updated.Clone();
            }

            GeolocationSyncOutcome outcome = SyncOutcomeOverride ?? new GeolocationSyncOutcome
            {
                Succeeded = true,
                UpdatedAnchor = updated
            };

            return new TilesViewerGeolocationSyncOutcome
            {
                Sync = outcome,
                RefreshedContext = ContextToReturn
            };
        }

        public PropertyLineImportOutcome ImportSelectedPropertyLines()
        {
            ImportPropertyLinesCallCount++;
            return PropertyLineImportOutcomeToReturn;
        }
    }
}
