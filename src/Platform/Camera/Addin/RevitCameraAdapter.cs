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

        /// <inheritdoc />
        public CameraWriteOutcome UpdateRevitView(UpdateRevitViewRequest request, GeolocationFrame frame)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            if (!_document.IsValidObject)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = request.ViewUniqueId,
                    ErrorMessage = "Revit document is no longer valid."
                };
            }

            if (_document.IsFamilyDocument)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = request.ViewUniqueId,
                    IsUnsupportedDocument = true,
                    ErrorMessage = "Updating 3D camera views is only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            if (_document.IsReadOnly)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = request.ViewUniqueId,
                    IsReadOnlyDocument = true,
                    ErrorMessage = $"Document '{_document.Title}' is read-only and cannot update 3D views."
                };
            }

            if (request.PoseEnu == null)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = request.ViewUniqueId,
                    ErrorMessage = "Camera pose cannot be null."
                };
            }

            if (string.IsNullOrWhiteSpace(request.ViewUniqueId))
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    IsViewNotFound = true,
                    ErrorMessage = "View UniqueId cannot be empty."
                };
            }

            View3D? view = _document.GetElement(request.ViewUniqueId) as View3D;
            if (view == null || !view.IsValidObject || view.IsTemplate)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = request.ViewUniqueId,
                    IsViewNotFound = true,
                    ErrorMessage = $"Revit View3D '{request.ViewUniqueId}' was not found or is a view template."
                };
            }

            if (view.IsLocked)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = view.UniqueId,
                    ViewName = view.Name,
                    IsLocked = true,
                    ErrorMessage = $"View '{view.Name}' is locked and cannot be updated. Unlock the view in Revit or use Save As New View3D."
                };
            }

            if (!view.CanSaveOrientation())
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = view.UniqueId,
                    ViewName = view.Name,
                    CannotSaveOrientation = true,
                    ErrorMessage = $"View '{view.Name}' cannot save its orientation (such as default {{3D}}). Use Save As New View3D instead."
                };
            }

            if (!CameraFovMath.IsProjectionCompatibleWithView(view.IsPerspective, request.EffectiveProjection))
            {
                string mismatchMsg = view.IsPerspective
                    ? $"Cannot write Orthographic projection to perspective view '{view.Name}'. Use Save As New View3D instead."
                    : $"Cannot write perspective projection to orthographic view '{view.Name}'. Use Save As New View3D instead.";
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = view.UniqueId,
                    ViewName = view.Name,
                    IsProjectionMismatch = true,
                    ErrorMessage = mismatchMsg
                };
            }

            // Convert ENU eye position via affine point helper and ENU directions via pure rotation-only helpers.
            GeoPoint3D eyeInternal = frame.EnuToRevitInternal(request.PoseEnu.PositionEnu);

            EnuDirection targetForwardEnu;
            EnuDirection targetUpEnu;
            if (request.EffectiveProjection == CameraProjectionMode.TwoPoint)
            {
                double? originalPitchRad = request.OriginalRevitPitchRad;
                if (!originalPitchRad.HasValue)
                {
                    ViewOrientation3D currentOrientation = view.GetOrientation();
                    EnuDirection currentFwdEnu = frame.RevitInternalDirectionToEnu(
                        currentOrientation.ForwardDirection.X,
                        currentOrientation.ForwardDirection.Y,
                        currentOrientation.ForwardDirection.Z).Normalized();
                    EnuDirection currentUpEnu = frame.RevitInternalDirectionToEnu(
                        currentOrientation.UpDirection.X,
                        currentOrientation.UpDirection.Y,
                        currentOrientation.UpDirection.Z).Normalized();
                    CameraFovMath.ComputeHeadingAndPitch(currentFwdEnu, currentUpEnu, out _, out double probedPitchRad);
                    originalPitchRad = probedPitchRad;
                }

                CameraFovMath.ReconstructForwardUpFromTwoPoint(
                    request.PoseEnu.ForwardEnu,
                    request.VerticalShiftRad,
                    originalPitchRad,
                    out targetForwardEnu,
                    out targetUpEnu);
            }
            else
            {
                targetForwardEnu = request.PoseEnu.ForwardEnu.Normalized();
                targetUpEnu = request.PoseEnu.UpEnu.Normalized();
            }

            GeolocationVector3D rawFwdInternal = frame.EnuDirectionToRevitInternal(targetForwardEnu);
            GeolocationVector3D rawUpInternal = frame.EnuDirectionToRevitInternal(targetUpEnu);
            CameraFovMath.OrthonormalizeForwardUp(
                rawFwdInternal,
                rawUpInternal,
                out GeolocationVector3D unitFwdInternal,
                out GeolocationVector3D unitUpInternal);

            var newOrientation = new ViewOrientation3D(
                new XYZ(eyeInternal.X, eyeInternal.Y, eyeInternal.Z),
                new XYZ(unitUpInternal.X, unitUpInternal.Y, unitUpInternal.Z),
                new XYZ(unitFwdInternal.X, unitFwdInternal.Y, unitFwdInternal.Z));

            BoundingBoxXYZ? existingCrop = view.CropBox;
            bool hasExistingCrop = view.CropBoxActive && existingCrop != null;
            double existingWidthFeet = existingCrop != null ? (existingCrop.Max.X - existingCrop.Min.X) : 0.0;
            double existingHeightFeet = existingCrop != null ? (existingCrop.Max.Y - existingCrop.Min.Y) : 0.0;

            SymmetricCropBoundsFeet targetBounds = view.IsPerspective
                ? CameraFovMath.ComputePerspectiveWriteBackCropBounds(
                    activeHfovDegrees: request.HfovDegrees,
                    activeVfovDegrees: request.VfovDegrees,
                    syncRevitVfov: request.SyncRevitVfov,
                    hasExistingCropBox: hasExistingCrop,
                    existingCropWidthFeet: existingWidthFeet,
                    existingCropHeightFeet: existingHeightFeet,
                    existingCropMinZFeet: existingCrop?.Min.Z ?? -CameraFovMath.DefaultFarFeet)
                : CameraFovMath.ComputeScaledOrthographicCropBounds(
                    orthoWidthMeters: request.OrthoWidthMeters,
                    existingMinXFeet: existingCrop?.Min.X ?? -50.0,
                    existingMinYFeet: existingCrop?.Min.Y ?? -50.0,
                    existingMinZFeet: existingCrop?.Min.Z ?? -1000.0,
                    existingMaxXFeet: existingCrop?.Max.X ?? 50.0,
                    existingMaxYFeet: existingCrop?.Max.Y ?? 50.0,
                    existingMaxZFeet: existingCrop?.Max.Z ?? 1000.0);

            bool sidecarSkippedReadOnlySchema = false;
            int storedSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion;
            string? warningMessage = null;
            string? sidecarJsonToWrite = null;

            if (request.ViewSidecarToSave != null)
            {
                Schema? existingSchema = SyntheticCameraStorage.LookupSchema();
                ReadStoredSidecars(
                    _document,
                    existingSchema,
                    out ViewCameraSidecarStorageState existingState,
                    out ViewCameraSidecarStore existingStore,
                    out _);

                bool isReadOnlySchema =
                    existingState == ViewCameraSidecarStorageState.NewerSchemaVersion ||
                    existingStore.IsReadOnlySchema ||
                    existingStore.StoredSchemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion;

                if (isReadOnlySchema)
                {
                    sidecarSkippedReadOnlySchema = true;
                    storedSchemaVersion = Math.Max(existingStore.StoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1);
                    warningMessage =
                        $"Updated Revit view '{view.Name}', but skipped saving view camera settings because project storage uses newer SchemaVersion {storedSchemaVersion} (> {ViewCameraSidecarStore.CurrentSchemaVersion}).";
                }
                else
                {
                    List<string> validViewIds = CollectEligibleViews(_document, activeViewUniqueId: null)
                        .Select(v => v.ViewUniqueId)
                        .ToList();
                    ViewCameraSidecarStore updatedStore = existingStore.CloneNormalized();
                    ViewCameraSidecar viewSidecar = request.ViewSidecarToSave.Clone();
                    viewSidecar.Normalize();
                    updatedStore.Sidecars[view.UniqueId] = viewSidecar;
                    updatedStore.PruneOrphans(validViewIds);
                    sidecarJsonToWrite = ViewCameraSidecarSerializer.Serialize(updatedStore);
                }
            }

            FailureProcessingReport? failureReport = null;
            try
            {
                failureReport = _document.ExecuteTransaction(
                    $"Update Revit View '{view.Name}'",
                    FailurePipelines.ObserveOnly(),
                    () =>
                    {
                        view.SetOrientation(newOrientation);
                        _document.Regenerate();

                        if (view.IsPerspective)
                        {
                            view.CropBoxActive = true;
                        }

                        BoundingBoxXYZ crop = view.CropBox;
                        crop.Min = new XYZ(targetBounds.MinXFeet, targetBounds.MinYFeet, targetBounds.MinZFeet);
                        crop.Max = new XYZ(targetBounds.MaxXFeet, targetBounds.MaxYFeet, targetBounds.MaxZFeet);
                        view.CropBox = crop;

                        view.SaveOrientation();

                        if (sidecarJsonToWrite != null)
                        {
                            WriteSidecarJsonToDataStorage(sidecarJsonToWrite);
                        }
                    });
            }
            catch (Exception ex)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewUniqueId = view.UniqueId,
                    ViewName = view.Name,
                    IsReadOnlyDocument = _document.IsReadOnly,
                    FailureReport = failureReport,
                    ErrorMessage = $"Failed to update Revit view '{view.Name}': {ex.Message}"
                };
            }

            // Post-commit viewport refresh outside the transaction (safe when UiDocument is null on isolated documents).
            if (UiDocument != null &&
                UiDocument.Document != null &&
                UiDocument.Document.IsValidObject &&
                UiDocument.Document.Equals(_document))
            {
                UiDocument.RequestViewChange(view);
            }

            return new CameraWriteOutcome
            {
                Succeeded = true,
                ViewUniqueId = view.UniqueId,
                ViewName = view.Name,
                IsPerspective = view.IsPerspective,
                SidecarSkippedReadOnlySchema = sidecarSkippedReadOnlySchema,
                StoredSchemaVersion = storedSchemaVersion,
                WarningMessage = warningMessage,
                FailureReport = failureReport
            };
        }

        /// <inheritdoc />
        public CameraWriteOutcome SaveAsNewView3D(SaveAsNewViewRequest request, GeolocationFrame frame)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            if (!_document.IsValidObject)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = request.NewViewName,
                    ErrorMessage = "Revit document is no longer valid."
                };
            }

            if (_document.IsFamilyDocument)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = request.NewViewName,
                    IsUnsupportedDocument = true,
                    ErrorMessage = "Creating 3D camera views is only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            if (_document.IsReadOnly)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = request.NewViewName,
                    IsReadOnlyDocument = true,
                    ErrorMessage = $"Document '{_document.Title}' is read-only and cannot create new 3D views."
                };
            }

            if (request.PoseEnu == null)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = request.NewViewName,
                    ErrorMessage = "Camera pose cannot be null."
                };
            }

            string trimmedName = (request.NewViewName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    IsInvalidViewName = true,
                    ErrorMessage = "View name cannot be blank."
                };
            }

            if (RevitViewNameHelper.ContainsProhibitedCharacters(trimmedName) || !NamingUtils.IsValidName(trimmedName))
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = trimmedName,
                    IsInvalidViewName = true,
                    ErrorMessage = $"View name '{trimmedName}' contains prohibited characters ({RevitViewNameHelper.ProhibitedCharactersDisplay})."
                };
            }

            List<RevitCameraViewInfo> existingViews = CollectEligibleViews(_document, activeViewUniqueId: null);
            if (existingViews.Any(v => string.Equals(v.ViewName, trimmedName, StringComparison.OrdinalIgnoreCase)))
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = trimmedName,
                    IsNameConflict = true,
                    ErrorMessage = $"A 3D view named '{trimmedName}' already exists. Enter a different name."
                };
            }

            ElementId viewFamilyTypeId = ResolveDefault3DViewFamilyTypeId(_document);
            if (viewFamilyTypeId == ElementId.InvalidElementId)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = trimmedName,
                    ErrorMessage = "No 3D ViewFamilyType was found in this Revit project."
                };
            }

            View3D? sourceView = !string.IsNullOrWhiteSpace(request.SourceViewUniqueId)
                ? _document.GetElement(request.SourceViewUniqueId) as View3D
                : null;
            if (sourceView != null && (!sourceView.IsValidObject || sourceView.IsTemplate))
            {
                sourceView = null;
            }

            bool copySectionBox = sourceView != null && sourceView.IsSectionBoxActive;
            BoundingBoxXYZ? sourceSectionBox = copySectionBox ? sourceView!.GetSectionBox() : null;

            GeoPoint3D eyeInternal = frame.EnuToRevitInternal(request.PoseEnu.PositionEnu);

            EnuDirection targetForwardEnu;
            EnuDirection targetUpEnu;
            if (request.EffectiveProjection == CameraProjectionMode.TwoPoint)
            {
                double? originalPitchRad = request.UneditedOriginalPitchRad;
                if (!originalPitchRad.HasValue && sourceView != null)
                {
                    ViewOrientation3D currentOrientation = sourceView.GetOrientation();
                    EnuDirection currentFwdEnu = frame.RevitInternalDirectionToEnu(
                        currentOrientation.ForwardDirection.X,
                        currentOrientation.ForwardDirection.Y,
                        currentOrientation.ForwardDirection.Z).Normalized();
                    EnuDirection currentUpEnu = frame.RevitInternalDirectionToEnu(
                        currentOrientation.UpDirection.X,
                        currentOrientation.UpDirection.Y,
                        currentOrientation.UpDirection.Z).Normalized();
                    CameraFovMath.ComputeHeadingAndPitch(currentFwdEnu, currentUpEnu, out _, out double probedPitchRad);
                    originalPitchRad = probedPitchRad;
                }

                CameraFovMath.ReconstructForwardUpFromTwoPoint(
                    request.PoseEnu.ForwardEnu,
                    request.VerticalShiftRad,
                    originalPitchRad,
                    out targetForwardEnu,
                    out targetUpEnu);
            }
            else
            {
                targetForwardEnu = request.PoseEnu.ForwardEnu.Normalized();
                targetUpEnu = request.PoseEnu.UpEnu.Normalized();
            }

            GeolocationVector3D rawFwdInternal = frame.EnuDirectionToRevitInternal(targetForwardEnu);
            GeolocationVector3D rawUpInternal = frame.EnuDirectionToRevitInternal(targetUpEnu);
            CameraFovMath.OrthonormalizeForwardUp(
                rawFwdInternal,
                rawUpInternal,
                out GeolocationVector3D unitFwdInternal,
                out GeolocationVector3D unitUpInternal);

            var newOrientation = new ViewOrientation3D(
                new XYZ(eyeInternal.X, eyeInternal.Y, eyeInternal.Z),
                new XYZ(unitUpInternal.X, unitUpInternal.Y, unitUpInternal.Z),
                new XYZ(unitFwdInternal.X, unitFwdInternal.Y, unitFwdInternal.Z));

            bool sidecarSkippedReadOnlySchema = false;
            int storedSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion;
            string? warningMessage = null;
            ViewCameraSidecarStore? updatedStore = null;
            ViewCameraSidecar? sidecarToSave = null;

            if (request.ViewSidecarToSave != null)
            {
                Schema? existingSchema = SyntheticCameraStorage.LookupSchema();
                ReadStoredSidecars(
                    _document,
                    existingSchema,
                    out ViewCameraSidecarStorageState existingState,
                    out ViewCameraSidecarStore existingStore,
                    out _);

                bool isReadOnlySchema =
                    existingState == ViewCameraSidecarStorageState.NewerSchemaVersion ||
                    existingStore.IsReadOnlySchema ||
                    existingStore.StoredSchemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion;

                if (isReadOnlySchema)
                {
                    sidecarSkippedReadOnlySchema = true;
                    storedSchemaVersion = Math.Max(existingStore.StoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1);
                    warningMessage =
                        $"Created Revit view '{trimmedName}', but skipped saving view camera settings because project storage uses newer SchemaVersion {storedSchemaVersion} (> {ViewCameraSidecarStore.CurrentSchemaVersion}).";
                }
                else
                {
                    updatedStore = existingStore.CloneNormalized();
                    sidecarToSave = request.ViewSidecarToSave.Clone();
                    sidecarToSave.Normalize();
                }
            }

            bool createPerspective = request.EffectiveProjection == CameraProjectionMode.ThreePoint ||
                                     request.EffectiveProjection == CameraProjectionMode.TwoPoint;

            View3D? createdView = null;
            FailureProcessingReport? failureReport = null;
            try
            {
                failureReport = _document.ExecuteTransaction(
                    $"Save As New View3D '{trimmedName}'",
                    FailurePipelines.ObserveOnly(),
                    () =>
                    {
                        createdView = createPerspective
                            ? View3D.CreatePerspective(_document, viewFamilyTypeId)
                            : View3D.CreateIsometric(_document, viewFamilyTypeId);
                        createdView.Name = trimmedName;

                        if (copySectionBox && sourceSectionBox != null)
                        {
                            createdView.SetSectionBox(sourceSectionBox);
                            createdView.IsSectionBoxActive = true;
                        }

                        createdView.SetOrientation(newOrientation);
                        _document.Regenerate();

                        if (createPerspective)
                        {
                            createdView.CropBoxActive = true;
                            SymmetricCropBoundsFeet targetBounds = CameraFovMath.ComputePerspectiveWriteBackCropBounds(
                                activeHfovDegrees: request.HfovDegrees,
                                activeVfovDegrees: request.VfovDegrees,
                                syncRevitVfov: request.SyncRevitVfov,
                                hasExistingCropBox: false,
                                existingCropWidthFeet: 0.0,
                                existingCropHeightFeet: 0.0,
                                existingCropMinZFeet: -CameraFovMath.DefaultFarFeet);

                            BoundingBoxXYZ crop = createdView.CropBox;
                            crop.Min = new XYZ(targetBounds.MinXFeet, targetBounds.MinYFeet, targetBounds.MinZFeet);
                            crop.Max = new XYZ(targetBounds.MaxXFeet, targetBounds.MaxYFeet, targetBounds.MaxZFeet);
                            createdView.CropBox = crop;
                        }
                        else
                        {
                            BoundingBoxXYZ crop = createdView.CropBox;
                            SymmetricCropBoundsFeet targetBounds = CameraFovMath.ComputeScaledOrthographicCropBounds(
                                orthoWidthMeters: request.OrthoWidthMeters,
                                existingMinXFeet: crop?.Min.X ?? -50.0,
                                existingMinYFeet: crop?.Min.Y ?? -50.0,
                                existingMinZFeet: crop?.Min.Z ?? -1000.0,
                                existingMaxXFeet: crop?.Max.X ?? 50.0,
                                existingMaxYFeet: crop?.Max.Y ?? 50.0,
                                existingMaxZFeet: crop?.Max.Z ?? 1000.0);

                            if (crop != null)
                            {
                                crop.Min = new XYZ(targetBounds.MinXFeet, targetBounds.MinYFeet, targetBounds.MinZFeet);
                                crop.Max = new XYZ(targetBounds.MaxXFeet, targetBounds.MaxYFeet, targetBounds.MaxZFeet);
                                createdView.CropBox = crop;
                            }
                        }

                        createdView.SaveOrientation();

                        if (updatedStore != null && sidecarToSave != null)
                        {
                            updatedStore.Sidecars[createdView.UniqueId] = sidecarToSave;
                            List<string> validViewIds = CollectEligibleViews(_document, activeViewUniqueId: null)
                                .Select(v => v.ViewUniqueId)
                                .ToList();
                            if (!validViewIds.Contains(createdView.UniqueId, StringComparer.Ordinal))
                            {
                                validViewIds.Add(createdView.UniqueId);
                            }

                            updatedStore.PruneOrphans(validViewIds);
                            string sidecarJson = ViewCameraSidecarSerializer.Serialize(updatedStore);
                            WriteSidecarJsonToDataStorage(sidecarJson);
                        }
                    });
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException argEx)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = trimmedName,
                    IsInvalidViewName = true,
                    FailureReport = failureReport,
                    ErrorMessage = $"Failed to create Revit view '{trimmedName}': {argEx.Message}"
                };
            }
            catch (Exception ex)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = trimmedName,
                    IsReadOnlyDocument = _document.IsReadOnly,
                    FailureReport = failureReport,
                    ErrorMessage = $"Failed to create Revit view '{trimmedName}': {ex.Message}"
                };
            }

            if (createdView == null || !createdView.IsValidObject)
            {
                return new CameraWriteOutcome
                {
                    Succeeded = false,
                    ViewName = trimmedName,
                    FailureReport = failureReport,
                    ErrorMessage = $"Failed to create Revit view '{trimmedName}'."
                };
            }

            // Post-commit viewport switch outside the transaction (safe when UiDocument is null on isolated documents).
            if (UiDocument != null &&
                UiDocument.Document != null &&
                UiDocument.Document.IsValidObject &&
                UiDocument.Document.Equals(_document))
            {
                UiDocument.RequestViewChange(createdView);
            }

            return new CameraWriteOutcome
            {
                Succeeded = true,
                ViewUniqueId = createdView.UniqueId,
                ViewName = createdView.Name,
                IsPerspective = createdView.IsPerspective,
                CopiedSectionBox = copySectionBox,
                SidecarSkippedReadOnlySchema = sidecarSkippedReadOnlySchema,
                StoredSchemaVersion = storedSchemaVersion,
                WarningMessage = warningMessage,
                FailureReport = failureReport
            };
        }

        private static ElementId ResolveDefault3DViewFamilyTypeId(Document doc)
        {
            ElementId defaultId = doc.GetDefaultElementTypeId(ElementTypeGroup.ViewType3D);
            if (defaultId != null && defaultId != ElementId.InvalidElementId)
            {
                if (doc.GetElement(defaultId) is ViewFamilyType defaultType &&
                    defaultType.IsValidObject &&
                    defaultType.ViewFamily == ViewFamily.ThreeDimensional)
                {
                    return defaultType.Id;
                }
            }

            ViewFamilyType? fallback = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(vft => vft.IsValidObject && vft.ViewFamily == ViewFamily.ThreeDimensional);

            return fallback != null ? fallback.Id : ElementId.InvalidElementId;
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
