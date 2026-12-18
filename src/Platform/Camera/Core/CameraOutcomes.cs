using System;
using System.Collections.Generic;
using Synthetic.Platform.Revit;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Lightweight metadata for a non-template Revit <c>View3D</c>.
    /// </summary>
    public sealed class RevitCameraViewInfo
    {
        public RevitCameraViewInfo(
            string viewUniqueId,
            string viewName,
            bool isDefault3D,
            bool isPerspective,
            bool isLocked,
            bool canSaveOrientation,
            bool hasSectionBox,
            bool isActive)
        {
            ViewUniqueId = viewUniqueId ?? string.Empty;
            ViewName = viewName ?? string.Empty;
            IsDefault3D = isDefault3D;
            IsPerspective = isPerspective;
            IsLocked = isLocked;
            CanSaveOrientation = canSaveOrientation;
            HasSectionBox = hasSectionBox;
            IsActive = isActive;
        }

        public string ViewUniqueId { get; }
        public string ViewName { get; }
        public bool IsDefault3D { get; }
        public bool IsPerspective { get; }
        public bool IsLocked { get; }
        public bool CanSaveOrientation { get; }
        public bool HasSectionBox { get; }
        public bool IsActive { get; }

        /// <summary>
        /// Identifies Revit's default 3D view naming (<c>{3D}</c> and workshared <c>{3D - Username}</c>).
        /// </summary>
        public static bool IsDefault3DViewName(string? viewName)
        {
            if (string.IsNullOrEmpty(viewName))
            {
                return false;
            }

            return string.Equals(viewName, "{3D}", StringComparison.Ordinal) ||
                   (viewName!.StartsWith("{3D - ", StringComparison.Ordinal) &&
                    viewName.EndsWith("}", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Complete geolocated camera snapshot harvested from a Revit <c>View3D</c>.
    /// </summary>
    public sealed class RevitCameraSnapshot
    {
        public RevitCameraSnapshot(
            string viewUniqueId,
            string viewName,
            bool isDefault3D,
            bool isPerspective,
            bool isLocked,
            bool canSaveOrientation,
            bool hasSectionBox,
            double revitHfovDegrees,
            double revitVfovDegrees,
            double orthoWidthMeters,
            bool usedFovFallback,
            CameraPoseEnu poseEnu,
            CameraProjectionMode effectiveProjection,
            RevitSunState? sunState = null)
        {
            ViewUniqueId = viewUniqueId ?? string.Empty;
            ViewName = viewName ?? string.Empty;
            IsDefault3D = isDefault3D;
            IsPerspective = isPerspective;
            IsLocked = isLocked;
            CanSaveOrientation = canSaveOrientation;
            HasSectionBox = hasSectionBox;
            RevitHfovDegrees = revitHfovDegrees;
            RevitVfovDegrees = revitVfovDegrees;
            OrthoWidthMeters = orthoWidthMeters;
            UsedFovFallback = usedFovFallback;
            PoseEnu = poseEnu ?? throw new ArgumentNullException(nameof(poseEnu));
            EffectiveProjection = effectiveProjection;
            SunState = sunState;
        }

        public string ViewUniqueId { get; }
        public string ViewName { get; }
        public bool IsDefault3D { get; }
        public bool IsPerspective { get; }
        public bool IsLocked { get; }
        public bool CanSaveOrientation { get; }
        public bool HasSectionBox { get; }
        public double RevitHfovDegrees { get; }
        public double RevitVfovDegrees { get; }
        public double OrthoWidthMeters { get; }
        public bool UsedFovFallback { get; }
        public CameraPoseEnu PoseEnu { get; }
        public CameraProjectionMode EffectiveProjection { get; }
        public RevitSunState? SunState { get; }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="IRevitCameraAdapter.ReadViewsAndSidecars"/>.
    /// </summary>
    public sealed class CameraViewsAndSidecarsOutcome
    {
        public bool Succeeded { get; set; }
        public bool IsUnsupportedDocument { get; set; }
        public bool IsReadOnlyDocument { get; set; }
        public string DocumentTitle { get; set; } = string.Empty;
        public string? ActiveViewUniqueId { get; set; }
        public IReadOnlyList<RevitCameraViewInfo> Views { get; set; } = Array.Empty<RevitCameraViewInfo>();
        public ViewCameraSidecarStorageState StorageState { get; set; }
        public ViewCameraSidecarStore SidecarStore { get; set; } = new ViewCameraSidecarStore();
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="IRevitCameraAdapter.ReadCameraSnapshot"/>.
    /// </summary>
    public sealed class CameraSnapshotOutcome
    {
        public bool Succeeded { get; set; }
        public bool IsUnsupportedDocument { get; set; }
        public bool IsViewNotFound { get; set; }
        public RevitCameraSnapshot? Snapshot { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="IRevitCameraAdapter.SaveViewSidecars"/>.
    /// </summary>
    public sealed class CameraSidecarSaveOutcome
    {
        public bool Succeeded { get; set; }
        public bool IsUnsupportedDocument { get; set; }
        public bool IsReadOnlyDocument { get; set; }
        public bool IsReadOnlySchema { get; set; }
        public int StoredSchemaVersion { get; set; }
        public int PrunedOrphanCount { get; set; }
        public FailureProcessingReport? FailureReport { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Pure request DTO for writing a viewer camera pose, FOV/orthographic width, and optional sidecar
    /// back to an existing compatible writable Revit <c>View3D</c>.
    /// </summary>
    public sealed class UpdateRevitViewRequest
    {
        public string ViewUniqueId { get; set; } = string.Empty;
        public CameraPoseEnu? PoseEnu { get; set; }
        public double HfovDegrees { get; set; } = CameraFovMath.DefaultHfovDegrees;
        public double VfovDegrees { get; set; } = CameraFovMath.FallbackVfovDegrees;
        public bool SyncRevitVfov { get; set; }
        public CameraProjectionMode EffectiveProjection { get; set; } = CameraProjectionMode.ThreePoint;
        public double VerticalShiftRad { get; set; }
        public double OrthoWidthMeters { get; set; } = CameraFovMath.DefaultOrthoWidthMeters;
        public double? OriginalRevitPitchRad { get; set; }
        public ViewCameraSidecar? ViewSidecarToSave { get; set; }
    }

    /// <summary>
    /// Pure request DTO for creating a brand-new Perspective or Orthographic Revit <c>View3D</c>
    /// from the live viewer camera pose, FOV/orthographic width, optional source <c>SectionBox</c>,
    /// and cloned <see cref="ViewCameraSidecar"/>.
    /// </summary>
    public sealed class SaveAsNewViewRequest
    {
        public string? SourceViewUniqueId { get; set; }
        public string NewViewName { get; set; } = string.Empty;
        public CameraPoseEnu? PoseEnu { get; set; }
        public double HfovDegrees { get; set; } = CameraFovMath.DefaultHfovDegrees;
        public double VfovDegrees { get; set; } = CameraFovMath.FallbackVfovDegrees;
        public bool SyncRevitVfov { get; set; }
        public CameraProjectionMode EffectiveProjection { get; set; } = CameraProjectionMode.ThreePoint;
        public double VerticalShiftRad { get; set; }
        public double OrthoWidthMeters { get; set; } = CameraFovMath.DefaultOrthoWidthMeters;
        public double? UneditedOriginalPitchRad { get; set; }
        public ViewCameraSidecar? ViewSidecarToSave { get; set; }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="IRevitCameraAdapter.UpdateRevitView"/>
    /// and <see cref="IRevitCameraAdapter.SaveAsNewView3D"/>.
    /// </summary>
    public sealed class CameraWriteOutcome
    {
        public bool Succeeded { get; set; }
        public string ViewUniqueId { get; set; } = string.Empty;
        public string ViewName { get; set; } = string.Empty;
        public bool IsPerspective { get; set; }
        public bool CopiedSectionBox { get; set; }
        public bool IsUnsupportedDocument { get; set; }
        public bool IsReadOnlyDocument { get; set; }
        public bool IsViewNotFound { get; set; }
        public bool IsLocked { get; set; }
        public bool CannotSaveOrientation { get; set; }
        public bool IsProjectionMismatch { get; set; }
        public bool IsInvalidViewName { get; set; }
        public bool IsNameConflict { get; set; }
        public bool SidecarSkippedReadOnlySchema { get; set; }
        public int StoredSchemaVersion { get; set; }
        public string? WarningMessage { get; set; }
        public string? ErrorMessage { get; set; }
        public FailureProcessingReport? FailureReport { get; set; }
    }
}
