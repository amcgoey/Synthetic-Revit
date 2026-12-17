using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.UI;

namespace Synthetic.Features.TilesViewer.ViewModels
{
    /// <summary>
    /// Active tab in the docked right inspector rail of <c>TilesViewerWindow</c>.
    /// </summary>
    public enum TilesViewerInspectorTab
    {
        Locate = 0,
        Views = 1,
        Export = 2
    }

    /// <summary>
    /// Row ViewModel for a non-template Revit <c>View3D</c> shown in the <b>Views</b> inspector drawer.
    /// </summary>
    public sealed class ViewsDrawerViewItem : ViewModelBase
    {
        private string _projectionLabel;
        private bool _isOrthographic;
        private bool _isProjectionOverridden;
        private double _hfovDegrees;
        private bool _syncRevitVfov;

        public ViewsDrawerViewItem(
            TilesViewerViewOption option,
            string projectionLabel,
            double hfovDegrees,
            bool syncRevitVfov,
            bool isProjectionOverridden = false,
            bool? isOrthographic = null)
        {
            Option = option ?? throw new ArgumentNullException(nameof(option));
            _projectionLabel = projectionLabel ?? "3-Point";
            _isOrthographic = isOrthographic ?? string.Equals(_projectionLabel, "Orthographic", StringComparison.Ordinal);
            _isProjectionOverridden = isProjectionOverridden;
            _hfovDegrees = CameraFovMath.ClampHfovDegrees(hfovDegrees);
            _syncRevitVfov = syncRevitVfov;
        }

        public TilesViewerViewOption Option { get; }
        public string UniqueId => Option.UniqueId;
        public string Name => Option.Name;
        public bool IsDefault3D => Option.IsDefault3D;
        public bool IsPerspective => Option.IsPerspective;

        public string ProjectionLabel
        {
            get => _projectionLabel;
            internal set => SetProperty(ref _projectionLabel, value);
        }

        public bool IsOrthographic
        {
            get => _isOrthographic;
            internal set
            {
                if (SetProperty(ref _isOrthographic, value))
                {
                    OnPropertyChanged(nameof(HfovDisplayText));
                }
            }
        }

        public bool IsProjectionOverridden
        {
            get => _isProjectionOverridden;
            internal set => SetProperty(ref _isProjectionOverridden, value);
        }

        public double HfovDegrees
        {
            get => _hfovDegrees;
            internal set
            {
                double clamped = CameraFovMath.ClampHfovDegrees(value);
                if (SetProperty(ref _hfovDegrees, clamped))
                {
                    OnPropertyChanged(nameof(HfovDisplayText));
                }
            }
        }

        public bool SyncRevitVfov
        {
            get => _syncRevitVfov;
            internal set
            {
                if (SetProperty(ref _syncRevitVfov, value))
                {
                    OnPropertyChanged(nameof(HfovDisplayText));
                }
            }
        }

        public string HfovDisplayText => IsOrthographic
            ? "Parallel"
            : (SyncRevitVfov ? "Revit FOV" : $"{Math.Round(HfovDegrees):0}°");

        internal void ApplySidecar(
            ViewCameraSidecar sidecar,
            CameraProjectionMode effectiveProjection,
            CameraProjectionMode nativeProjection)
        {
            if (sidecar == null) throw new ArgumentNullException(nameof(sidecar));

            ProjectionLabel = ViewsDrawerViewModel.FormatProjectionLabel(effectiveProjection);
            IsOrthographic = effectiveProjection == CameraProjectionMode.Orthographic;
            IsProjectionOverridden = effectiveProjection != nativeProjection;
            HfovDegrees = sidecar.HfovDegrees;
            SyncRevitVfov = sidecar.SyncRevitVfov;
        }
    }

    /// <summary>
    /// Headless <c>Core/</c> ViewModel for the <b>Views</b> tab inside the 3D Tiles Viewer right inspector rail.
    /// Unifies Saved Revit 3D Views selection with the top-toolbar picker and synchronizes per-view
    /// horizontal/vertical field-of-view settings into CesiumJS over <c>setCamera</c> IPC.
    /// </summary>
    public sealed class ViewsDrawerViewModel : ViewModelBase, IDisposable
    {
        public const string TilesViewerExtensionKey = "tilesViewer";

        private static readonly ViewCameraSidecar DefaultBaselineSidecar = CreateDefaultSidecar();

        private readonly Action<TilesViewerViewOption?> _selectViewCallback;
        private readonly Action<SetCameraPayload> _sendSetCameraCallback;
        private readonly Action<bool>? _autoSyncViewGeometryChangedCallback;
        private readonly Action<SetSunPayload> _sendSetSunCallback;
        private readonly Func<Task<bool>>? _saveViewSettingsCallback;
        private readonly Func<Task<bool>>? _updateRevitViewCallback;
        private readonly Func<Task<bool>>? _saveAsNewViewCallback;
        private readonly Action? _resetToRevitViewCallback;
        private readonly Dictionary<string, ViewCameraSidecar> _baselineSidecarsByViewId =
            new Dictionary<string, ViewCameraSidecar>(StringComparer.Ordinal);
        private readonly Dictionary<string, ViewCameraSidecar> _draftSidecarsByViewId =
            new Dictionary<string, ViewCameraSidecar>(StringComparer.Ordinal);
        private readonly Dictionary<string, RevitCameraSnapshot> _snapshotsByViewId =
            new Dictionary<string, RevitCameraSnapshot>(StringComparer.Ordinal);
        private readonly Dictionary<string, RevitCameraViewInfo> _viewInfoByViewId =
            new Dictionary<string, RevitCameraViewInfo>(StringComparer.Ordinal);

        private ViewsDrawerViewItem? _selectedViewItem;
        private bool _suppressSelectionCallback;
        private bool _suppressAutoSyncCallback;
        private bool _suppressFovCameraPush;
        private bool _suppressSunPush;
        private bool _disposed;
        private bool _autoSyncViewGeometry = true;
        private string _loadedGeometryViewUniqueId = string.Empty;
        private string _loadedGeometryViewName = string.Empty;
        private string _staleGeometryBannerMessage = string.Empty;
        private double _hfovDegrees = CameraFovMath.DefaultHfovDegrees;
        private bool _syncRevitVfov;
        private CameraProjectionMode _effectiveProjection = CameraProjectionMode.ThreePoint;
        private double _activeOrthoWidthMeters = CameraFovMath.DefaultOrthoWidthMeters;
        private string _revitAngleSummary = "Select a 3D view to synchronize camera framing.";
        private RevitSunState? _activeSunState;
        private string _projectClockOffsetLabel = "--";
        private string _activeSunStatusLabel = "Select a 3D view to synchronize solar time.";
        private bool _isLightingModeFallback;
        private bool _hasTimeOfDayOverride;
        private int _timeOfDayMinutes = 12 * 60;
        private string _timeOfDayText = "12:00";
        private DateTime? _overrideDate;
        private bool _hasUnsavedSidecarChanges;
        private bool _hasCameraPoseDrift;
        private bool _isReadOnlySchema;
        private int _storedSchemaVersion;
        private string _readOnlySchemaWarningMessage = string.Empty;
        private string _errorBannerMessage = string.Empty;
        private bool _isSharedRevitBusy;
        private bool _isLocalOperationBusy;
        private CameraChangedPayload? _latestCameraChangedPayload;
        private CameraProjectionMode? _latestCameraChangedProjection;

        public ViewsDrawerViewModel(
            Action<TilesViewerViewOption?> selectViewCallback,
            Action<SetCameraPayload> sendSetCameraCallback,
            Action<bool>? autoSyncViewGeometryChangedCallback = null,
            Action<SetSunPayload>? sendSetSunCallback = null,
            Func<Task<bool>>? saveViewSettingsCallback = null,
            Action? resetToRevitViewCallback = null,
            Func<Task<bool>>? updateRevitViewCallback = null,
            Func<Task<bool>>? saveAsNewViewCallback = null)
        {
            _selectViewCallback = selectViewCallback ?? throw new ArgumentNullException(nameof(selectViewCallback));
            _sendSetCameraCallback = sendSetCameraCallback ?? throw new ArgumentNullException(nameof(sendSetCameraCallback));
            _autoSyncViewGeometryChangedCallback = autoSyncViewGeometryChangedCallback;
            _sendSetSunCallback = sendSetSunCallback ?? (_ => { });
            _saveViewSettingsCallback = saveViewSettingsCallback;
            _resetToRevitViewCallback = resetToRevitViewCallback;
            _updateRevitViewCallback = updateRevitViewCallback;
            _saveAsNewViewCallback = saveAsNewViewCallback;
            ViewItems = new ObservableCollection<ViewsDrawerViewItem>();
            UseRevitSunCommand = new RelayCommand(
                _ => ResetToRevitSun(),
                _ => HasSelectedView && _activeSunState != null && HasTimeOfDayOverride);

            SelectThreePointCommand = new RelayCommand(
                _ => SetProjection(CameraProjectionMode.ThreePoint),
                _ => CanSelectProjection);
            SelectTwoPointCommand = new RelayCommand(
                _ => SetProjection(CameraProjectionMode.TwoPoint),
                _ => CanSelectProjection);
            SelectOrthographicCommand = new RelayCommand(
                _ => SetProjection(CameraProjectionMode.Orthographic),
                _ => CanSelectProjection);
            MatchRevitProjectionCommand = new RelayCommand(
                _ => ResetProjectionToRevit(),
                _ => CanResetProjectionToRevit);
            SaveViewSettingsCommand = new RelayCommand(
                _ => _ = SaveViewSettingsAsync(),
                _ => CanSaveViewSettings);
            UpdateRevitViewCommand = new RelayCommand(
                _ => _ = UpdateRevitViewAsync(),
                _ => CanUpdateRevitView);
            SaveAsNewViewCommand = new RelayCommand(
                _ => _ = SaveAsNewViewAsync(),
                _ => CanSaveAsNewView);
            ResetToRevitViewCommand = new RelayCommand(
                _ => _resetToRevitViewCallback?.Invoke(),
                _ => CanResetToRevitView);
        }

        public ObservableCollection<ViewsDrawerViewItem> ViewItems { get; }
        public ICommand UseRevitSunCommand { get; }

        public ICommand SelectThreePointCommand { get; }
        public ICommand SelectTwoPointCommand { get; }
        public ICommand SelectOrthographicCommand { get; }
        public ICommand MatchRevitProjectionCommand { get; }
        public ICommand SaveViewSettingsCommand { get; }
        public ICommand UpdateRevitViewCommand { get; }
        public ICommand SaveAsNewViewCommand { get; }
        public ICommand ResetToRevitViewCommand { get; }

        public event EventHandler? LocalOperationBusyChanged;

        /// <summary>
        /// True when any view's in-memory sidecar draft differs from the last-saved baseline store.
        /// </summary>
        public bool HasUnsavedSidecarChanges
        {
            get => _hasUnsavedSidecarChanges;
            private set
            {
                if (SetProperty(ref _hasUnsavedSidecarChanges, value))
                {
                    OnPropertyChanged(nameof(IsDirty));
                    OnPropertyChanged(nameof(ShowUnsavedSidecarIndicator));
                    OnPropertyChanged(nameof(CanSaveViewSettings));
                    OnPropertyChanged(nameof(SaveViewSettingsToolTip));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Drawer dirty contract backed by <see cref="HasUnsavedSidecarChanges"/> (distinct from free-orbit camera pose drift).
        /// </summary>
        public bool IsDirty => HasUnsavedSidecarChanges;

        /// <summary>
        /// Controls the Views Action Bar unsaved indicator dot; suppressed when stored sidecars use a newer read-only schema.
        /// </summary>
        public bool ShowUnsavedSidecarIndicator => HasUnsavedSidecarChanges && !IsReadOnlySchema;

        /// <summary>
        /// True when user navigation in CesiumJS (<c>cameraChanged</c>) has moved the viewport camera away from the loaded Revit view pose.
        /// </summary>
        public bool HasCameraPoseDrift
        {
            get => _hasCameraPoseDrift;
            private set
            {
                if (SetProperty(ref _hasCameraPoseDrift, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// True when project <c>SyntheticCameraStorage</c> uses <c>SchemaVersion &gt; 1</c> and must not be overwritten.
        /// </summary>
        public bool IsReadOnlySchema
        {
            get => _isReadOnlySchema;
            private set
            {
                if (SetProperty(ref _isReadOnlySchema, value))
                {
                    OnPropertyChanged(nameof(HasReadOnlySchemaWarning));
                    OnPropertyChanged(nameof(ShowUnsavedSidecarIndicator));
                    OnPropertyChanged(nameof(CanSaveViewSettings));
                    OnPropertyChanged(nameof(SaveViewSettingsToolTip));
                    OnPropertyChanged(nameof(CanUpdateRevitView));
                    OnPropertyChanged(nameof(UpdateRevitViewToolTip));
                    OnPropertyChanged(nameof(CanSaveAsNewView));
                    OnPropertyChanged(nameof(SaveAsNewViewToolTip));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Schema version detected in project <c>SyntheticCameraStorage</c> (<c>0</c> if none exists yet).
        /// </summary>
        public int StoredSchemaVersion
        {
            get => _storedSchemaVersion;
            private set
            {
                if (SetProperty(ref _storedSchemaVersion, value))
                {
                    OnPropertyChanged(nameof(SaveViewSettingsToolTip));
                    OnPropertyChanged(nameof(UpdateRevitViewToolTip));
                    OnPropertyChanged(nameof(SaveAsNewViewToolTip));
                }
            }
        }

        public string ReadOnlySchemaWarningMessage
        {
            get => _readOnlySchemaWarningMessage;
            private set
            {
                if (SetProperty(ref _readOnlySchemaWarningMessage, value))
                {
                    OnPropertyChanged(nameof(HasReadOnlySchemaWarning));
                }
            }
        }

        public bool HasReadOnlySchemaWarning => IsReadOnlySchema && !string.IsNullOrEmpty(ReadOnlySchemaWarningMessage);

        public string ErrorBannerMessage
        {
            get => _errorBannerMessage;
            private set
            {
                if (SetProperty(ref _errorBannerMessage, value))
                {
                    OnPropertyChanged(nameof(HasErrorBanner));
                }
            }
        }

        public bool HasErrorBanner => !string.IsNullOrEmpty(ErrorBannerMessage);

        public bool IsLocalOperationBusy => _isLocalOperationBusy;

        public bool IsBusy => _isSharedRevitBusy || _isLocalOperationBusy;

        public bool CanSaveViewSettings => HasUnsavedSidecarChanges && !IsReadOnlySchema && !IsBusy;

        public bool CanSaveAsNewView => HasSelectedView && !IsBusy;

        public bool CanResetToRevitView => HasSelectedView && !IsBusy;

        public string SaveAsNewViewToolTip
        {
            get
            {
                if (!HasSelectedView)
                {
                    return "Select a 3D view to save as a new Revit View3D.";
                }

                if (IsBusy)
                {
                    return "Wait for the current operation to finish before saving as a new Revit view.";
                }

                if (IsReadOnlySchema)
                {
                    return $"Create a new Perspective or Orthographic Revit 3D view from the current viewer framing (view sidecar write will be skipped because storage uses newer schema v{StoredSchemaVersion}).";
                }

                return "Create a new Perspective or Orthographic Revit 3D view from the current viewer framing, copying any active section box and view settings.";
            }
        }

        public bool CanUpdateRevitView
        {
            get
            {
                if (!HasSelectedView || IsBusy || SelectedViewItem == null)
                {
                    return false;
                }

                if (!TryGetViewWriteability(
                    SelectedViewItem.UniqueId,
                    out bool isPerspective,
                    out bool isLocked,
                    out bool canSaveOrientation))
                {
                    return false;
                }

                if (isLocked || !canSaveOrientation)
                {
                    return false;
                }

                return CameraFovMath.IsProjectionCompatibleWithView(isPerspective, _effectiveProjection);
            }
        }

        public string UpdateRevitViewToolTip
        {
            get
            {
                if (!HasSelectedView || SelectedViewItem == null)
                {
                    return "Select a 3D view to update in Revit.";
                }

                if (IsBusy)
                {
                    return "Wait for the current operation to finish before updating the Revit view.";
                }

                TryGetViewWriteability(
                    SelectedViewItem.UniqueId,
                    out bool isPerspective,
                    out bool isLocked,
                    out bool canSaveOrientation);

                if (isLocked)
                {
                    return "Disabled: this Revit 3D view is locked. Unlock the view in Revit or use Save As New View3D.";
                }

                if (!canSaveOrientation)
                {
                    return "Disabled: this Revit 3D view (such as {3D}) cannot save its orientation. Use Save As New View3D instead.";
                }

                if (!CameraFovMath.IsProjectionCompatibleWithView(isPerspective, _effectiveProjection))
                {
                    return isPerspective
                        ? "Disabled: Orthographic projection cannot be written to a Perspective Revit view. Switch back to 3-Point/2-Point or use Save As New View3D."
                        : "Disabled: Perspective projection cannot be written to an Orthographic Revit view. Switch back to Orthographic or use Save As New View3D.";
                }

                if (IsReadOnlySchema)
                {
                    return $"Update native Revit 3D view orientation and framing from the viewer camera (view sidecar write will be skipped because storage uses newer schema v{StoredSchemaVersion}).";
                }

                return "Capture the current viewer camera pose and field of view and write them back to this Revit 3D view.";
            }
        }

        public string SaveViewSettingsToolTip
        {
            get
            {
                if (IsReadOnlySchema)
                {
                    return $"Disabled: saved camera view settings use schema v{StoredSchemaVersion} from a newer version of Synthetic and are read-only.";
                }

                if (HasUnsavedSidecarChanges)
                {
                    return "Save per-view camera settings (FOV, projection, time of day) to the project without changing Revit 3D view orientations.";
                }

                return "No unsaved view settings to save.";
            }
        }

        public ViewsDrawerViewItem? SelectedViewItem
        {
            get => _selectedViewItem;
            set
            {
                string? previousUniqueId = _selectedViewItem?.UniqueId;
                if (SetProperty(ref _selectedViewItem, value))
                {
                    if (!string.Equals(previousUniqueId, value?.UniqueId, StringComparison.Ordinal))
                    {
                        _latestCameraChangedPayload = null;
                        _latestCameraChangedProjection = null;
                    }
                    OnPropertyChanged(nameof(HasSelectedView));
                    OnPropertyChanged(nameof(ActiveViewName));
                    OnPropertyChanged(nameof(CanSelectProjection));
                    OnPropertyChanged(nameof(IsHfovSliderEnabled));
                    OnPropertyChanged(nameof(IsMatchRevitAngleEnabled));
                    OnPropertyChanged(nameof(IsTimeOfDayControlEnabled));
                    OnPropertyChanged(nameof(IsProjectionOverridden));
                    OnPropertyChanged(nameof(CanResetProjectionToRevit));
                    OnPropertyChanged(nameof(CanResetToRevitView));
                    OnPropertyChanged(nameof(CanUpdateRevitView));
                    OnPropertyChanged(nameof(UpdateRevitViewToolTip));
                    OnPropertyChanged(nameof(CanSaveAsNewView));
                    OnPropertyChanged(nameof(SaveAsNewViewToolTip));
                    OnPropertyChanged(nameof(HfovDisplayLabel));

                    LoadActiveViewControlsFromState(value);
                    CommandManager.InvalidateRequerySuggested();
                    UpdateStaleGeometryIndicator();

                    if (!_suppressSelectionCallback && !_disposed)
                    {
                        _selectViewCallback(value?.Option);
                    }
                }
            }
        }

        public bool AutoSyncViewGeometry
        {
            get => _autoSyncViewGeometry;
            set
            {
                if (SetProperty(ref _autoSyncViewGeometry, value) &&
                    !_suppressAutoSyncCallback &&
                    !_disposed)
                {
                    _autoSyncViewGeometryChangedCallback?.Invoke(value);
                }
            }
        }

        public string LoadedGeometryViewUniqueId => _loadedGeometryViewUniqueId;
        public string LoadedGeometryViewName => _loadedGeometryViewName;

        public string StaleGeometryBannerMessage
        {
            get => _staleGeometryBannerMessage;
            private set
            {
                if (SetProperty(ref _staleGeometryBannerMessage, value))
                {
                    OnPropertyChanged(nameof(HasStaleGeometryBanner));
                }
            }
        }

        public bool HasStaleGeometryBanner => !string.IsNullOrEmpty(StaleGeometryBannerMessage);

        public bool HasSelectedView => SelectedViewItem != null;
        public bool HasViews => ViewItems.Count > 0;
        public bool HasNoViews => ViewItems.Count == 0;
        public string ActiveViewName => SelectedViewItem?.Name ?? "No view selected";
        public string ActiveProjectionLabel => FormatProjectionLabel(_effectiveProjection);
        public CameraProjectionMode EffectiveProjection => _effectiveProjection;
        public bool IsThreePointSelected => _effectiveProjection == CameraProjectionMode.ThreePoint;
        public bool IsTwoPointSelected => _effectiveProjection == CameraProjectionMode.TwoPoint;
        public bool IsOrthographicSelected => _effectiveProjection == CameraProjectionMode.Orthographic;
        public bool IsOrthographicProjection => _effectiveProjection == CameraProjectionMode.Orthographic;
        public bool CanSelectProjection => HasSelectedView;

        public bool IsProjectionOverridden
        {
            get
            {
                if (SelectedViewItem == null)
                {
                    return false;
                }

                CameraProjectionMode native = ResolveNativeProjection(SelectedViewItem.IsPerspective);
                return _effectiveProjection != native;
            }
        }

        public bool CanResetProjectionToRevit => HasSelectedView && IsProjectionOverridden;

        public double ActiveOrthoWidthMeters
        {
            get => _activeOrthoWidthMeters;
            private set
            {
                double clamped = CameraFovMath.ClampOrthoWidthMeters(value);
                if (SetProperty(ref _activeOrthoWidthMeters, clamped))
                {
                    OnPropertyChanged(nameof(HfovDisplayLabel));
                }
            }
        }

        public double HfovDegrees
        {
            get => _hfovDegrees;
            set
            {
                double clamped = CameraFovMath.ClampHfovDegrees(value);
                if (SetProperty(ref _hfovDegrees, clamped))
                {
                    OnPropertyChanged(nameof(HfovDisplayLabel));
                    if (!_suppressFovCameraPush && !_disposed && SelectedViewItem != null)
                    {
                        MutateDraftSidecar(SelectedViewItem.UniqueId, sidecar => sidecar.HfovDegrees = clamped);
                        SelectedViewItem.HfovDegrees = clamped;
                        PushCameraOverrideToViewer(SelectedViewItem.UniqueId);
                    }
                }
            }
        }

        public string HfovDisplayLabel => IsOrthographicProjection
            ? $"Parallel ({ActiveOrthoWidthMeters:0.#} m)"
            : $"{Math.Round(HfovDegrees):0}°";

        public bool SyncRevitVfov
        {
            get => _syncRevitVfov;
            set
            {
                if (SetProperty(ref _syncRevitVfov, value))
                {
                    OnPropertyChanged(nameof(IsHfovSliderEnabled));
                    if (!_suppressFovCameraPush && !_disposed && SelectedViewItem != null)
                    {
                        MutateDraftSidecar(SelectedViewItem.UniqueId, sidecar => sidecar.SyncRevitVfov = value);
                        SelectedViewItem.SyncRevitVfov = value;
                        PushCameraOverrideToViewer(SelectedViewItem.UniqueId);
                    }
                }
            }
        }

        public bool IsHfovSliderEnabled => HasSelectedView && !SyncRevitVfov && !IsOrthographicProjection;
        public bool IsMatchRevitAngleEnabled => HasSelectedView && !IsOrthographicProjection;

        public string RevitAngleSummary
        {
            get => _revitAngleSummary;
            private set => SetProperty(ref _revitAngleSummary, value);
        }

        public bool IsTimeOfDayControlEnabled => HasSelectedView && _activeSunState != null;

        public string ProjectClockOffsetLabel
        {
            get => _projectClockOffsetLabel;
            private set => SetProperty(ref _projectClockOffsetLabel, value);
        }

        public string ActiveSunStatusLabel
        {
            get => _activeSunStatusLabel;
            private set => SetProperty(ref _activeSunStatusLabel, value);
        }

        public bool IsLightingModeFallback
        {
            get => _isLightingModeFallback;
            private set
            {
                if (SetProperty(ref _isLightingModeFallback, value))
                {
                    OnPropertyChanged(nameof(LightingModeIndicatorText));
                }
            }
        }

        public string LightingModeIndicatorText => IsLightingModeFallback
            ? CameraSunMath.LightingModeIndicatorText
            : string.Empty;

        public bool HasTimeOfDayOverride
        {
            get => _hasTimeOfDayOverride;
            private set
            {
                if (SetProperty(ref _hasTimeOfDayOverride, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public int TimeOfDayMinutes
        {
            get => _timeOfDayMinutes;
            set
            {
                int clamped = CameraSunMath.ClampMinutesOfDay(value);
                if (SetProperty(ref _timeOfDayMinutes, clamped))
                {
                    string formatted = CameraSunMath.FormatMinutesAsHHmm(clamped);
                    if (!string.Equals(_timeOfDayText, formatted, StringComparison.Ordinal))
                    {
                        _timeOfDayText = formatted;
                        OnPropertyChanged(nameof(TimeOfDayText));
                    }

                    if (!_suppressSunPush && !_disposed && SelectedViewItem != null && _activeSunState != null)
                    {
                        ApplyManualTimeOverride(SelectedViewItem.UniqueId, _activeSunState, _overrideDate ?? _activeSunState.EffectiveLocalDateTime.Date, clamped);
                    }
                }
            }
        }

        public string TimeOfDayText
        {
            get => _timeOfDayText;
            set
            {
                if (_suppressSunPush)
                {
                    SetProperty(ref _timeOfDayText, value ?? string.Empty);
                    return;
                }

                if (_disposed || SelectedViewItem == null || _activeSunState == null)
                {
                    return;
                }

                if (!CameraSunMath.TryParseTimeOfDayMinutes(value, out int parsedMinutes))
                {
                    string current = CameraSunMath.FormatMinutesAsHHmm(_timeOfDayMinutes);
                    _timeOfDayText = current;
                    OnPropertyChanged(nameof(TimeOfDayText));
                    return;
                }

                string canonical = CameraSunMath.FormatMinutesAsHHmm(parsedMinutes);
                bool minutesChanged = _timeOfDayMinutes != parsedMinutes;
                _timeOfDayMinutes = parsedMinutes;
                _timeOfDayText = canonical;
                if (minutesChanged)
                {
                    OnPropertyChanged(nameof(TimeOfDayMinutes));
                }
                OnPropertyChanged(nameof(TimeOfDayText));

                ApplyManualTimeOverride(
                    SelectedViewItem.UniqueId,
                    _activeSunState,
                    _overrideDate ?? _activeSunState.EffectiveLocalDateTime.Date,
                    parsedMinutes);
            }
        }

        public DateTime? OverrideDate
        {
            get => _overrideDate;
            set
            {
                DateTime? normalized = value?.Date;
                if (_suppressSunPush)
                {
                    SetProperty(ref _overrideDate, normalized);
                    return;
                }

                if (_disposed || SelectedViewItem == null || _activeSunState == null)
                {
                    return;
                }

                DateTime targetDate = normalized ?? _activeSunState.EffectiveLocalDateTime.Date;
                if (SetProperty(ref _overrideDate, targetDate))
                {
                    ApplyManualTimeOverride(SelectedViewItem.UniqueId, _activeSunState, targetDate, _timeOfDayMinutes);
                }
            }
        }

        /// <summary>
        /// Clears any manual time-of-day override on the active view and restores its Revit solar time.
        /// </summary>
        public void ResetToRevitSun()
        {
            if (_disposed || SelectedViewItem == null || _activeSunState == null)
            {
                return;
            }

            ViewCameraSidecar sidecar = MutateDraftSidecar(
                SelectedViewItem.UniqueId,
                draft => draft.TimeOfDayOverrideIso = null);

            LoadSunControlsFromState(_activeSunState, sidecar);
            _sendSetSunCallback(BuildSetSunPayload(_activeSunState, sidecar));
        }

        /// <summary>
        /// Refreshes the list of eligible non-template Revit <c>View3D</c> items, updates stored sidecar baselines
        /// and schema gating metadata, and preserves any in-memory per-view drafts across view switches.
        /// </summary>
        public void ApplyContext(TilesViewerDocumentContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (_disposed) return;

            if (context.CameraContext != null)
            {
                CameraViewsAndSidecarsOutcome cameraCtx = context.CameraContext;
                ViewCameraSidecarStore? store = cameraCtx.SidecarStore;
                int rawVersion = store != null
                    ? Math.Max(store.StoredSchemaVersion, store.SchemaVersion)
                    : 0;
                bool isReadOnly = cameraCtx.StorageState == ViewCameraSidecarStorageState.NewerSchemaVersion ||
                                  (store?.IsReadOnlySchema ?? false) ||
                                  rawVersion > ViewCameraSidecarStore.CurrentSchemaVersion;
                int effectiveStoredVersion = isReadOnly
                    ? Math.Max(rawVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1)
                    : (cameraCtx.StorageState == ViewCameraSidecarStorageState.None ? 0 : rawVersion);

                SetReadOnlySchemaState(
                    isReadOnly,
                    effectiveStoredVersion,
                    isReadOnly ? cameraCtx.ErrorMessage : null);

                _viewInfoByViewId.Clear();
                if (cameraCtx.Views != null)
                {
                    foreach (RevitCameraViewInfo info in cameraCtx.Views)
                    {
                        if (!string.IsNullOrWhiteSpace(info.ViewUniqueId))
                        {
                            _viewInfoByViewId[info.ViewUniqueId] = info;
                        }
                    }
                }

                _baselineSidecarsByViewId.Clear();
                if (store?.Sidecars != null)
                {
                    foreach (KeyValuePair<string, ViewCameraSidecar> kvp in store.Sidecars)
                    {
                        if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value != null)
                        {
                            _baselineSidecarsByViewId[kvp.Key] = kvp.Value.Clone();
                        }
                    }
                }

                ReconcileDraftsAgainstBaseline();
            }

            string? currentSelectedId = SelectedViewItem?.UniqueId;

            WithSuppressedSelectionCallback(() =>
            {
                ViewItems.Clear();
                ViewsDrawerViewItem? matchingItem = null;

                foreach (TilesViewerViewOption option in context.EligibleViews)
                {
                    ViewCameraSidecar sidecar = GetEffectiveSidecar(option.UniqueId);
                    CameraProjectionMode nativeProjection = ResolveNativeProjection(option.IsPerspective);
                    CameraProjectionMode projection = ResolveEffectiveProjection(option, sidecar);
                    var item = new ViewsDrawerViewItem(
                        option,
                        FormatProjectionLabel(projection),
                        sidecar.HfovDegrees,
                        sidecar.SyncRevitVfov,
                        isProjectionOverridden: projection != nativeProjection,
                        isOrthographic: projection == CameraProjectionMode.Orthographic);

                    ViewItems.Add(item);
                    if (currentSelectedId != null &&
                        string.Equals(option.UniqueId, currentSelectedId, StringComparison.Ordinal))
                    {
                        matchingItem = item;
                    }
                }

                SelectedViewItem = matchingItem;
            });

            OnPropertyChanged(nameof(HasViews));
            OnPropertyChanged(nameof(HasNoViews));
            OnPropertyChanged(nameof(CanUpdateRevitView));
            OnPropertyChanged(nameof(UpdateRevitViewToolTip));
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>
        /// Reads a feature-owned extension value (for example <c>Extensions["tilesViewer"]</c>) from the
        /// effective sidecar (draft or saved baseline) for <paramref name="viewUniqueId"/>.
        /// </summary>
        public string? GetViewExtension(string viewUniqueId, string extensionKey = TilesViewerExtensionKey)
        {
            if (string.IsNullOrWhiteSpace(viewUniqueId) || string.IsNullOrWhiteSpace(extensionKey))
            {
                return null;
            }

            ViewCameraSidecar sidecar = GetEffectiveSidecar(viewUniqueId);
            return sidecar.Extensions.TryGetValue(extensionKey, out string? value) ? value : null;
        }

        /// <summary>
        /// Updates a feature-owned extension value (for example <c>Extensions["tilesViewer"]</c>) in the
        /// per-view in-memory draft dictionary without touching Revit until explicitly saved.
        /// </summary>
        public void SetViewExtension(string viewUniqueId, string? value, string extensionKey = TilesViewerExtensionKey)
        {
            if (_disposed || string.IsNullOrWhiteSpace(viewUniqueId) || string.IsNullOrWhiteSpace(extensionKey))
            {
                return;
            }

            MutateDraftSidecar(viewUniqueId, draft =>
            {
                if (value == null)
                {
                    draft.Extensions.Remove(extensionKey);
                }
                else
                {
                    draft.Extensions[extensionKey] = value;
                }
            });
        }

        /// <summary>
        /// Records user camera navigation (<c>cameraChanged</c>) as viewport pose drift without marking
        /// sidecar settings dirty.
        /// </summary>
        public void ApplyCameraChanged(CameraChangedPayload payload)
        {
            if (_disposed || payload == null || SelectedViewItem == null)
            {
                return;
            }

            _latestCameraChangedPayload = CloneCameraChangedPayload(payload);
            _latestCameraChangedProjection = _effectiveProjection;
            HasCameraPoseDrift = true;
            if (IsOrthographicProjection && payload.OrthoWidthMeters > 0.0)
            {
                ActiveOrthoWidthMeters = payload.OrthoWidthMeters;
            }
        }

        /// <summary>
        /// Clears unsaved viewport camera pose drift (for example after Reset to Revit View or view switch).
        /// </summary>
        public void ClearCameraPoseDrift()
        {
            if (_disposed) return;
            _latestCameraChangedPayload = null;
            _latestCameraChangedProjection = null;
            HasCameraPoseDrift = false;
        }

        /// <summary>
        /// Builds a normalized <see cref="ViewCameraSidecarStore"/> merging saved baselines with all pending
        /// per-view in-memory drafts (including feature-owned <c>Extensions</c>).
        /// </summary>
        public ViewCameraSidecarStore BuildSidecarStoreForSave()
        {
            var merged = new ViewCameraSidecarStore
            {
                SchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion,
                IsReadOnlySchema = IsReadOnlySchema,
                StoredSchemaVersion = StoredSchemaVersion
            };

            foreach (KeyValuePair<string, ViewCameraSidecar> kvp in _baselineSidecarsByViewId)
            {
                merged.Sidecars[kvp.Key] = kvp.Value.Clone();
            }

            foreach (KeyValuePair<string, ViewCameraSidecar> kvp in _draftSidecarsByViewId)
            {
                merged.Sidecars[kvp.Key] = kvp.Value.Clone();
            }

            return merged.CloneNormalized();
        }

        /// <summary>
        /// Builds a normalized <see cref="ViewCameraSidecarStore"/> from saved baselines only (excluding
        /// uncommitted camera/sun drafts) with a single view's extension key updated.
        /// </summary>
        public ViewCameraSidecarStore BuildBaselineSidecarStoreWithExtension(
            string viewUniqueId,
            string extensionKey,
            string extensionValue)
        {
            if (string.IsNullOrWhiteSpace(viewUniqueId)) throw new ArgumentNullException(nameof(viewUniqueId));
            if (string.IsNullOrWhiteSpace(extensionKey)) throw new ArgumentNullException(nameof(extensionKey));

            var baselineStore = new ViewCameraSidecarStore
            {
                SchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion,
                IsReadOnlySchema = IsReadOnlySchema,
                StoredSchemaVersion = StoredSchemaVersion
            };

            foreach (KeyValuePair<string, ViewCameraSidecar> kvp in _baselineSidecarsByViewId)
            {
                baselineStore.Sidecars[kvp.Key] = kvp.Value.Clone();
            }

            if (!baselineStore.Sidecars.TryGetValue(viewUniqueId, out ViewCameraSidecar? target) || target == null)
            {
                target = CreateDefaultSidecar();
                baselineStore.Sidecars[viewUniqueId] = target;
            }

            target.Extensions[extensionKey] = extensionValue;
            return baselineStore.CloneNormalized();
        }

        /// <summary>
        /// Promotes a single view's saved extension value into the baseline (and syncs any active draft's
        /// extension value) without committing or discarding unrelated camera/sun drafts.
        /// </summary>
        public void MarkViewBaselineExtensionSaved(
            string viewUniqueId,
            string extensionKey,
            string extensionValue)
        {
            if (_disposed || string.IsNullOrWhiteSpace(viewUniqueId) || string.IsNullOrWhiteSpace(extensionKey))
            {
                return;
            }

            ViewCameraSidecar baseline = GetBaselineSidecar(viewUniqueId).Clone();
            baseline.Extensions[extensionKey] = extensionValue;
            baseline.Normalize();
            _baselineSidecarsByViewId[viewUniqueId] = baseline;

            if (_draftSidecarsByViewId.TryGetValue(viewUniqueId, out ViewCameraSidecar? draft))
            {
                draft.Extensions[extensionKey] = extensionValue;
                draft.Normalize();
                ReconcileDraftsAgainstBaseline();
            }

            if (!IsReadOnlySchema)
            {
                StoredSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion;
            }
        }

        /// <summary>
        /// Promotes the saved sidecar store into the baseline and clears all unsaved sidecar draft flags.
        /// </summary>
        public void MarkSidecarsSaved(ViewCameraSidecarStore? savedStore = null)
        {
            if (_disposed) return;

            ViewCameraSidecarStore baseline = savedStore != null
                ? savedStore.CloneNormalized()
                : BuildSidecarStoreForSave();

            _baselineSidecarsByViewId.Clear();
            foreach (KeyValuePair<string, ViewCameraSidecar> kvp in baseline.Sidecars)
            {
                _baselineSidecarsByViewId[kvp.Key] = kvp.Value.Clone();
            }

            _draftSidecarsByViewId.Clear();
            ErrorBannerMessage = string.Empty;
            if (!IsReadOnlySchema)
            {
                StoredSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion;
            }

            UpdateUnsavedSidecarChangesState();
            RefreshViewItemSummaries();
        }

        /// <summary>
        /// Discards all unsaved in-memory sidecar drafts across all views and restores controls from the last-saved baseline.
        /// </summary>
        public void DiscardUnsavedSidecars()
        {
            if (_disposed) return;

            _draftSidecarsByViewId.Clear();
            ErrorBannerMessage = string.Empty;
            UpdateUnsavedSidecarChangesState();
            RefreshViewItemSummaries();
            LoadActiveViewControlsFromState(SelectedViewItem);
        }

        /// <summary>
        /// Persists all pending sidecar drafts through the wired coordinator save callback.
        /// </summary>
        public Task<bool> SaveViewSettingsAsync()
        {
            if (_disposed || !CanSaveViewSettings || _saveViewSettingsCallback == null)
            {
                return Task.FromResult(false);
            }

            return _saveViewSettingsCallback();
        }

        /// <summary>
        /// Captures the live viewer camera and writes it back to the selected Revit <c>View3D</c>.
        /// </summary>
        public Task<bool> UpdateRevitViewAsync()
        {
            if (_disposed || !CanUpdateRevitView || _updateRevitViewCallback == null)
            {
                return Task.FromResult(false);
            }

            return _updateRevitViewCallback();
        }

        /// <summary>
        /// Prompts for a new view name, captures the live viewer camera, and creates a brand-new Revit <c>View3D</c>.
        /// </summary>
        public Task<bool> SaveAsNewViewAsync()
        {
            if (_disposed || !CanSaveAsNewView || _saveAsNewViewCallback == null)
            {
                return Task.FromResult(false);
            }

            return _saveAsNewViewCallback();
        }

        /// <summary>
        /// Resolves immutable perspective, lock, and <c>CanSaveOrientation</c> flags for <paramref name="viewUniqueId"/>
        /// from the latest snapshot or harvested camera context.
        /// </summary>
        public bool TryGetViewWriteability(
            string viewUniqueId,
            out bool isPerspective,
            out bool isLocked,
            out bool canSaveOrientation)
        {
            if (_snapshotsByViewId.TryGetValue(viewUniqueId, out RevitCameraSnapshot? snapshot))
            {
                isPerspective = snapshot.IsPerspective;
                isLocked = snapshot.IsLocked;
                canSaveOrientation = snapshot.CanSaveOrientation;
                return true;
            }

            if (_viewInfoByViewId.TryGetValue(viewUniqueId, out RevitCameraViewInfo? info))
            {
                isPerspective = info.IsPerspective;
                isLocked = info.IsLocked;
                canSaveOrientation = info.CanSaveOrientation;
                return true;
            }

            ViewsDrawerViewItem? item = ViewItems.FirstOrDefault(
                v => string.Equals(v.UniqueId, viewUniqueId, StringComparison.Ordinal));
            if (item != null)
            {
                isPerspective = item.IsPerspective;
                isLocked = false;
                canSaveOrientation = !item.IsDefault3D;
                return true;
            }

            isPerspective = false;
            isLocked = false;
            canSaveOrientation = false;
            return false;
        }

        /// <summary>
        /// Builds a normalized <see cref="ViewCameraSidecar"/> for <paramref name="viewUniqueId"/> incorporating
        /// the live captured projection and two-point vertical shift for same-transaction persistence.
        /// </summary>
        public ViewCameraSidecar BuildEffectiveSidecarForView(
            string viewUniqueId,
            CameraProjectionMode effectiveProjection,
            double verticalShiftRad)
        {
            ViewCameraSidecar sidecar = GetEffectiveSidecar(viewUniqueId).Clone();
            if (effectiveProjection == CameraProjectionMode.TwoPoint)
            {
                sidecar.VerticalShiftRad = CameraFovMath.ClampVerticalShiftRad(verticalShiftRad);
            }
            else
            {
                sidecar.VerticalShiftRad = null;
            }

            sidecar.Normalize();
            return sidecar;
        }

        /// <summary>
        /// Clones the source view's effective <see cref="ViewCameraSidecar"/> (including unsaved drafts
        /// and feature-owned extensions) for a brand-new Revit <c>View3D</c>, normalizing <c>ProjectionOverride</c>
        /// relative to the new view's native perspective/orthographic type.
        /// </summary>
        public ViewCameraSidecar BuildClonedSidecarForNewView(
            string sourceViewUniqueId,
            CameraProjectionMode effectiveProjection,
            double verticalShiftRad)
        {
            ViewCameraSidecar sidecar = GetEffectiveSidecar(sourceViewUniqueId).Clone();
            if (effectiveProjection == CameraProjectionMode.TwoPoint)
            {
                sidecar.ProjectionOverride = CameraProjectionMode.TwoPoint;
                sidecar.VerticalShiftRad = CameraFovMath.ClampVerticalShiftRad(verticalShiftRad);
            }
            else
            {
                // ThreePoint is native on newly created Perspective View3D; Orthographic is native on Isometric View3D.
                sidecar.ProjectionOverride = null;
                sidecar.VerticalShiftRad = null;
            }

            sidecar.Normalize();
            return sidecar;
        }

        /// <summary>
        /// Returns the cached canonical Revit pitch (in radians) from the last harvested snapshot for
        /// <paramref name="viewUniqueId"/>, or <c>null</c> if unavailable.
        /// </summary>
        public double? GetCachedSnapshotPitchRad(string viewUniqueId)
        {
            if (string.IsNullOrWhiteSpace(viewUniqueId))
            {
                return null;
            }

            return _snapshotsByViewId.TryGetValue(viewUniqueId, out RevitCameraSnapshot? snapshot)
                ? snapshot.PoseEnu.PitchRad
                : (double?)null;
        }

        /// <summary>
        /// Promotes a single view's saved <see cref="ViewCameraSidecar"/> into the baseline and clears that
        /// view's pending draft without disturbing unsaved drafts on other views.
        /// </summary>
        public void MarkViewSidecarSaved(string viewUniqueId, ViewCameraSidecar savedSidecar)
        {
            if (_disposed || string.IsNullOrWhiteSpace(viewUniqueId) || savedSidecar == null)
            {
                return;
            }

            ViewCameraSidecar normalized = savedSidecar.Clone();
            normalized.Normalize();
            _baselineSidecarsByViewId[viewUniqueId] = normalized;
            _draftSidecarsByViewId.Remove(viewUniqueId);
            ErrorBannerMessage = string.Empty;
            if (!IsReadOnlySchema)
            {
                StoredSchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion;
            }

            UpdateUnsavedSidecarChangesState();
            RefreshViewItemSummaries();
        }

        /// <summary>
        /// Refreshes the cached <see cref="RevitCameraSnapshot"/> baseline after an in-place <c>UpdateRevitView</c>
        /// commit without pushing a redundant camera reset back to CesiumJS.
        /// </summary>
        public void UpdateSnapshotBaseline(RevitCameraSnapshot snapshot)
        {
            if (_disposed || snapshot == null)
            {
                return;
            }

            _snapshotsByViewId[snapshot.ViewUniqueId] = snapshot;
            _viewInfoByViewId[snapshot.ViewUniqueId] = new RevitCameraViewInfo(
                snapshot.ViewUniqueId,
                snapshot.ViewName,
                snapshot.IsDefault3D,
                snapshot.IsPerspective,
                snapshot.IsLocked,
                snapshot.CanSaveOrientation,
                snapshot.HasSectionBox,
                isActive: true);

            if (SelectedViewItem != null &&
                string.Equals(SelectedViewItem.UniqueId, snapshot.ViewUniqueId, StringComparison.Ordinal))
            {
                WithSuppressedFovPush(() =>
                {
                    ActiveOrthoWidthMeters = snapshot.OrthoWidthMeters;
                    RevitAngleSummary = FormatRevitAngleSummary(snapshot);
                });
            }

            OnPropertyChanged(nameof(CanUpdateRevitView));
            OnPropertyChanged(nameof(UpdateRevitViewToolTip));
            CommandManager.InvalidateRequerySuggested();
        }

        public void SetSharedRevitBusy(bool isBusy)
        {
            if (_isSharedRevitBusy != isBusy)
            {
                _isSharedRevitBusy = isBusy;
                NotifyBusyStateChanged();
            }
        }

        public void SetLocalOperationBusy(bool isBusy)
        {
            if (_isLocalOperationBusy != isBusy)
            {
                _isLocalOperationBusy = isBusy;
                NotifyBusyStateChanged();
                LocalOperationBusyChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public void SetErrorBanner(string? message)
        {
            if (_disposed) return;
            ErrorBannerMessage = message ?? string.Empty;
        }

        public void SetReadOnlySchemaState(bool isReadOnlySchema, int storedSchemaVersion, string? warningMessage = null)
        {
            if (_disposed) return;

            StoredSchemaVersion = storedSchemaVersion;
            IsReadOnlySchema = isReadOnlySchema;
            ReadOnlySchemaWarningMessage = isReadOnlySchema
                ? (!string.IsNullOrWhiteSpace(warningMessage)
                    ? warningMessage!
                    : $"Saved camera view settings use SchemaVersion {storedSchemaVersion}, which is newer than supported SchemaVersion {ViewCameraSidecarStore.CurrentSchemaVersion}. Saving view settings is disabled to prevent overwriting newer data.")
                : string.Empty;
        }

        /// <summary>
        /// Synchronizes <see cref="SelectedViewItem"/> when the unified active view changes from the coordinator
        /// or top-toolbar picker, without re-entering selection callbacks.
        /// </summary>
        public void SyncSelectedView(TilesViewerViewOption? selectedView)
        {
            if (_disposed) return;

            ViewsDrawerViewItem? match = selectedView == null
                ? null
                : ViewItems.FirstOrDefault(
                    item => string.Equals(item.UniqueId, selectedView.UniqueId, StringComparison.Ordinal));

            WithSuppressedSelectionCallback(() => SelectedViewItem = match);
        }

        /// <summary>
        /// Synchronizes <see cref="AutoSyncViewGeometry"/> from the coordinator without re-entering change callbacks.
        /// </summary>
        public void SyncAutoSyncViewGeometry(bool autoSync)
        {
            if (_disposed) return;

            bool prior = _suppressAutoSyncCallback;
            _suppressAutoSyncCallback = true;
            try
            {
                AutoSyncViewGeometry = autoSync;
            }
            finally
            {
                _suppressAutoSyncCallback = prior;
            }
        }

        /// <summary>
        /// Synchronizes the view whose <c>.glb</c> geometry is currently loaded in CesiumJS and refreshes the stale-geometry indicator.
        /// </summary>
        public void SyncLoadedGeometryView(TilesViewerViewOption? loadedView)
        {
            if (_disposed) return;

            string nextId = loadedView?.UniqueId ?? string.Empty;
            string nextName = loadedView?.Name ?? string.Empty;

            if (!string.Equals(_loadedGeometryViewUniqueId, nextId, StringComparison.Ordinal))
            {
                _loadedGeometryViewUniqueId = nextId;
                OnPropertyChanged(nameof(LoadedGeometryViewUniqueId));
            }

            if (!string.Equals(_loadedGeometryViewName, nextName, StringComparison.Ordinal))
            {
                _loadedGeometryViewName = nextName;
                OnPropertyChanged(nameof(LoadedGeometryViewName));
            }

            UpdateStaleGeometryIndicator();
        }

        /// <summary>
        /// Sets the active view's camera projection mode, storing an in-session override when it differs
        /// from the view's native Revit <c>View3D.IsPerspective</c> projection, and sends <c>setCamera</c>
        /// with <c>preservePosition: true</c> to CesiumJS.
        /// </summary>
        public void SetProjection(CameraProjectionMode mode)
        {
            if (_disposed || SelectedViewItem == null)
            {
                return;
            }

            CameraProjectionMode nativeProjection = ResolveNativeProjection(SelectedViewItem.IsPerspective);
            bool isOverridden = mode != nativeProjection;
            ViewCameraSidecar current = GetEffectiveSidecar(SelectedViewItem.UniqueId);

            bool stateChanged = _effectiveProjection != mode ||
                                current.ProjectionOverride != (isOverridden ? mode : (CameraProjectionMode?)null);
            if (!stateChanged)
            {
                return;
            }

            string viewId = SelectedViewItem.UniqueId;
            ViewCameraSidecar updatedSidecar = MutateDraftSidecar(viewId, sidecar =>
            {
                sidecar.ProjectionOverride = isOverridden ? mode : (CameraProjectionMode?)null;
                if (mode == CameraProjectionMode.TwoPoint)
                {
                    if (!sidecar.VerticalShiftRad.HasValue)
                    {
                        if (_latestCameraChangedPayload?.Pose?.ForwardEnu != null &&
                            _latestCameraChangedPayload.Pose.UpEnu != null)
                        {
                            var latestFwd = new EnuDirection(
                                _latestCameraChangedPayload.Pose.ForwardEnu.East,
                                _latestCameraChangedPayload.Pose.ForwardEnu.North,
                                _latestCameraChangedPayload.Pose.ForwardEnu.Up).Normalized();
                            var latestUp = new EnuDirection(
                                _latestCameraChangedPayload.Pose.UpEnu.East,
                                _latestCameraChangedPayload.Pose.UpEnu.North,
                                _latestCameraChangedPayload.Pose.UpEnu.Up).Normalized();
                            TwoPointEntryResult entry = CameraFovMath.ComputeTwoPointEntry(latestFwd, latestUp);
                            sidecar.VerticalShiftRad = entry.VerticalShiftRad;
                        }
                        else if (_snapshotsByViewId.TryGetValue(viewId, out RevitCameraSnapshot? snapshot))
                        {
                            TwoPointEntryResult entry = CameraFovMath.ComputeTwoPointEntry(
                                snapshot.PoseEnu.ForwardEnu,
                                snapshot.PoseEnu.UpEnu);
                            sidecar.VerticalShiftRad = entry.VerticalShiftRad;
                        }
                    }
                }
                else
                {
                    sidecar.VerticalShiftRad = null;
                }
            });

            SelectedViewItem.ApplySidecar(updatedSidecar, mode, nativeProjection);

            SetEffectiveProjection(mode);
            PushCameraOverrideToViewer(viewId);
        }

        /// <summary>
        /// Clears any per-view projection override on the active view, restoring Revit's native
        /// <c>View3D.IsPerspective</c> projection (<c>ThreePoint</c> or <c>Orthographic</c>) and
        /// pushing <c>setCamera</c> with <c>preservePosition: true</c>.
        /// </summary>
        public void ResetProjectionToRevit()
        {
            if (_disposed || SelectedViewItem == null)
            {
                return;
            }

            CameraProjectionMode nativeProjection = ResolveNativeProjection(SelectedViewItem.IsPerspective);
            SetProjection(nativeProjection);
        }

        /// <summary>
        /// Applies a newly probed <see cref="RevitCameraSnapshot"/> to the drawer and builds the corresponding
        /// <see cref="SetCameraPayload"/> for CesiumJS.
        /// </summary>
        public SetCameraPayload ApplyCameraSnapshot(RevitCameraSnapshot snapshot, bool preservePosition = false)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            _snapshotsByViewId[snapshot.ViewUniqueId] = snapshot;
            _viewInfoByViewId[snapshot.ViewUniqueId] = new RevitCameraViewInfo(
                snapshot.ViewUniqueId,
                snapshot.ViewName,
                snapshot.IsDefault3D,
                snapshot.IsPerspective,
                snapshot.IsLocked,
                snapshot.CanSaveOrientation,
                snapshot.HasSectionBox,
                isActive: SelectedViewItem != null &&
                          string.Equals(SelectedViewItem.UniqueId, snapshot.ViewUniqueId, StringComparison.Ordinal));
            ViewCameraSidecar sidecar = GetEffectiveSidecar(snapshot.ViewUniqueId);
            CameraProjectionMode nativeProjection = ResolveNativeProjection(snapshot.IsPerspective);
            CameraProjectionMode effectiveProjection = ResolveEffectiveProjection(snapshot.IsPerspective, sidecar);

            ViewsDrawerViewItem? item = ViewItems.FirstOrDefault(
                v => string.Equals(v.UniqueId, snapshot.ViewUniqueId, StringComparison.Ordinal));
            if (item != null)
            {
                item.ApplySidecar(sidecar, effectiveProjection, nativeProjection);
            }

            if (SelectedViewItem != null &&
                string.Equals(SelectedViewItem.UniqueId, snapshot.ViewUniqueId, StringComparison.Ordinal))
            {
                if (!preservePosition)
                {
                    _latestCameraChangedPayload = null;
                    _latestCameraChangedProjection = null;
                    HasCameraPoseDrift = false;
                }

                WithSuppressedFovPush(() =>
                {
                    ActiveOrthoWidthMeters = snapshot.OrthoWidthMeters;
                    SetEffectiveProjection(effectiveProjection);
                    HfovDegrees = sidecar.HfovDegrees;
                    SyncRevitVfov = sidecar.SyncRevitVfov;
                    RevitAngleSummary = FormatRevitAngleSummary(snapshot);
                });
                LoadSunControlsFromState(snapshot.SunState, sidecar);
                OnPropertyChanged(nameof(CanUpdateRevitView));
                OnPropertyChanged(nameof(UpdateRevitViewToolTip));
                CommandManager.InvalidateRequerySuggested();
            }

            return BuildSetCameraPayload(snapshot, sidecar, effectiveProjection, preservePosition);
        }

        /// <summary>
        /// Builds a <see cref="SetSunPayload"/> from the cached snapshot's solar state and the active view's
        /// optional <see cref="ViewCameraSidecar.TimeOfDayOverrideIso"/>, or returns <c>null</c> if unavailable.
        /// </summary>
        public SetSunPayload? BuildCurrentSetSunPayload()
        {
            if (SelectedViewItem == null ||
                !_snapshotsByViewId.TryGetValue(SelectedViewItem.UniqueId, out RevitCameraSnapshot? snapshot) ||
                snapshot.SunState == null)
            {
                return null;
            }

            ViewCameraSidecar sidecar = GetEffectiveSidecar(snapshot.ViewUniqueId);
            return BuildSetSunPayload(snapshot.SunState, sidecar);
        }

        public static SetSunPayload BuildSetSunPayload(RevitSunState sunState, ViewCameraSidecar? sidecar)
        {
            if (sunState == null) throw new ArgumentNullException(nameof(sunState));

            if (sidecar != null &&
                CameraSunMath.TryParseUtcIso8601(sidecar.TimeOfDayOverrideIso, out DateTime overrideUtc))
            {
                DateTime overrideLocal = CameraSunMath.UtcToLocal(overrideUtc, sunState.EffectiveUtcOffsetHours);
                DateTime baseLocalDate = sunState.EffectiveLocalDateTime.Date;
                return new SetSunPayload
                {
                    IsoUtc = CameraSunMath.FormatUtcIso8601(overrideUtc),
                    SourceLabel = CameraSunMath.FormatManualOverrideLabel(overrideLocal, baseLocalDate),
                    IsOverride = true
                };
            }

            return new SetSunPayload
            {
                IsoUtc = sunState.IsoUtc,
                SourceLabel = sunState.SourceLabel,
                IsOverride = false
            };
        }

        /// <summary>
        /// Builds a <see cref="SetCameraPayload"/> from the cached snapshot, current sidecar, and any latest
        /// user-navigated pose/shift/orthographic width for the active view, or returns <c>null</c> if no snapshot
        /// has been loaded for the active view yet.
        /// </summary>
        public SetCameraPayload? BuildCurrentSetCameraPayload(bool preservePosition = false)
        {
            if (SelectedViewItem == null ||
                !_snapshotsByViewId.TryGetValue(SelectedViewItem.UniqueId, out RevitCameraSnapshot? snapshot))
            {
                return null;
            }

            ViewCameraSidecar sidecar = GetEffectiveSidecar(snapshot.ViewUniqueId);
            CameraProjectionMode effectiveProjection = ResolveEffectiveProjection(snapshot.IsPerspective, sidecar);
            return BuildSetCameraPayload(
                snapshot,
                sidecar,
                effectiveProjection,
                preservePosition,
                _latestCameraChangedPayload,
                _latestCameraChangedProjection,
                ActiveOrthoWidthMeters);
        }

        public static SetCameraPayload BuildSetCameraPayload(
            RevitCameraSnapshot snapshot,
            ViewCameraSidecar sidecar,
            CameraProjectionMode effectiveProjection,
            bool preservePosition)
        {
            return BuildSetCameraPayload(
                snapshot,
                sidecar,
                effectiveProjection,
                preservePosition,
                latestCameraChanged: null,
                latestCameraChangedProjection: null,
                activeOrthoWidthMeters: null);
        }

        private static SetCameraPayload BuildSetCameraPayload(
            RevitCameraSnapshot snapshot,
            ViewCameraSidecar sidecar,
            CameraProjectionMode effectiveProjection,
            bool preservePosition,
            CameraChangedPayload? latestCameraChanged,
            CameraProjectionMode? latestCameraChangedProjection,
            double? activeOrthoWidthMeters)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (sidecar == null) throw new ArgumentNullException(nameof(sidecar));

            CameraProjectionMode nativeProjection = ResolveNativeProjection(snapshot.IsPerspective);
            bool isProjectionOverride = effectiveProjection != nativeProjection;

            EnuPointMeters positionEnu = latestCameraChanged?.Pose?.PositionEnu != null
                ? new EnuPointMeters(
                    latestCameraChanged.Pose.PositionEnu.East,
                    latestCameraChanged.Pose.PositionEnu.North,
                    latestCameraChanged.Pose.PositionEnu.Up)
                : snapshot.PoseEnu.PositionEnu;

            EnuDirection forwardEnu = latestCameraChanged?.Pose?.ForwardEnu != null
                ? new EnuDirection(
                    latestCameraChanged.Pose.ForwardEnu.East,
                    latestCameraChanged.Pose.ForwardEnu.North,
                    latestCameraChanged.Pose.ForwardEnu.Up).Normalized()
                : snapshot.PoseEnu.ForwardEnu;

            EnuDirection upEnu = latestCameraChanged?.Pose?.UpEnu != null
                ? new EnuDirection(
                    latestCameraChanged.Pose.UpEnu.East,
                    latestCameraChanged.Pose.UpEnu.North,
                    latestCameraChanged.Pose.UpEnu.Up).Normalized()
                : snapshot.PoseEnu.UpEnu;

            double verticalShiftRad = 0.0;

            if (effectiveProjection == CameraProjectionMode.TwoPoint)
            {
                TwoPointEntryResult entry = CameraFovMath.ComputeTwoPointEntry(forwardEnu, upEnu);
                forwardEnu = entry.HorizontalForwardEnu;
                upEnu = entry.UpEnu;

                if (latestCameraChanged != null &&
                    latestCameraChangedProjection == CameraProjectionMode.TwoPoint)
                {
                    verticalShiftRad = CameraFovMath.ClampVerticalShiftRad(latestCameraChanged.VerticalShiftRad);
                }
                else if (sidecar.VerticalShiftRad.HasValue)
                {
                    verticalShiftRad = CameraFovMath.ClampVerticalShiftRad(sidecar.VerticalShiftRad.Value);
                }
                else if (snapshot.EffectiveProjection == CameraProjectionMode.TwoPoint &&
                         Math.Abs(snapshot.PoseEnu.VerticalShiftRad) > 1e-12)
                {
                    verticalShiftRad = CameraFovMath.ClampVerticalShiftRad(snapshot.PoseEnu.VerticalShiftRad);
                }
                else
                {
                    verticalShiftRad = entry.VerticalShiftRad;
                }
            }

            double resolvedOrthoWidth = activeOrthoWidthMeters.HasValue && activeOrthoWidthMeters.Value > 0.0
                ? activeOrthoWidthMeters.Value
                : snapshot.OrthoWidthMeters;

            return new SetCameraPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload
                    {
                        East = positionEnu.EastMeters,
                        North = positionEnu.NorthMeters,
                        Up = positionEnu.UpMeters
                    },
                    ForwardEnu = new EnuVec3Payload
                    {
                        East = forwardEnu.East,
                        North = forwardEnu.North,
                        Up = forwardEnu.Up
                    },
                    UpEnu = new EnuVec3Payload
                    {
                        East = upEnu.East,
                        North = upEnu.North,
                        Up = upEnu.Up
                    }
                },
                HfovDeg = CameraFovMath.ClampHfovDegrees(sidecar.HfovDegrees),
                VfovDeg = snapshot.RevitVfovDegrees,
                FovMode = sidecar.SyncRevitVfov ? ViewerCameraFovModes.Vfov : ViewerCameraFovModes.Hfov,
                Projection = MapProjectionToIpc(effectiveProjection),
                VerticalShiftRad = verticalShiftRad,
                OrthoWidthMeters = CameraFovMath.ClampOrthoWidthMeters(resolvedOrthoWidth),
                PreservePosition = preservePosition,
                IsProjectionOverride = isProjectionOverride ? true : (bool?)null
            };
        }

        private static CameraChangedPayload CloneCameraChangedPayload(CameraChangedPayload payload)
        {
            return new CameraChangedPayload
            {
                Pose = payload.Pose == null
                    ? new CameraPoseEnuPayload()
                    : new CameraPoseEnuPayload
                    {
                        PositionEnu = payload.Pose.PositionEnu == null
                            ? new EnuVec3Payload()
                            : new EnuVec3Payload
                            {
                                East = payload.Pose.PositionEnu.East,
                                North = payload.Pose.PositionEnu.North,
                                Up = payload.Pose.PositionEnu.Up
                            },
                        ForwardEnu = payload.Pose.ForwardEnu == null
                            ? new EnuVec3Payload()
                            : new EnuVec3Payload
                            {
                                East = payload.Pose.ForwardEnu.East,
                                North = payload.Pose.ForwardEnu.North,
                                Up = payload.Pose.ForwardEnu.Up
                            },
                        UpEnu = payload.Pose.UpEnu == null
                            ? new EnuVec3Payload()
                            : new EnuVec3Payload
                            {
                                East = payload.Pose.UpEnu.East,
                                North = payload.Pose.UpEnu.North,
                                Up = payload.Pose.UpEnu.Up
                            }
                    },
                VerticalShiftRad = payload.VerticalShiftRad,
                OrthoWidthMeters = payload.OrthoWidthMeters
            };
        }

        public static string FormatProjectionLabel(CameraProjectionMode mode) => mode switch
        {
            CameraProjectionMode.TwoPoint => "2-Point",
            CameraProjectionMode.Orthographic => "Orthographic",
            _ => "3-Point"
        };

        public static string MapProjectionToIpc(CameraProjectionMode mode) => mode switch
        {
            CameraProjectionMode.TwoPoint => ViewerCameraProjections.TwoPoint,
            CameraProjectionMode.Orthographic => ViewerCameraProjections.Orthographic,
            _ => ViewerCameraProjections.ThreePoint
        };

        private void PushCameraOverrideToViewer(string viewUniqueId)
        {
            if (SelectedViewItem != null &&
                string.Equals(SelectedViewItem.UniqueId, viewUniqueId, StringComparison.Ordinal))
            {
                SetCameraPayload? currentPayload = BuildCurrentSetCameraPayload(preservePosition: true);
                if (currentPayload != null)
                {
                    _sendSetCameraCallback(currentPayload);
                }

                return;
            }

            if (!_snapshotsByViewId.TryGetValue(viewUniqueId, out RevitCameraSnapshot? snapshot))
            {
                return;
            }

            ViewCameraSidecar sidecar = GetEffectiveSidecar(viewUniqueId);
            CameraProjectionMode effectiveProjection = ResolveEffectiveProjection(snapshot.IsPerspective, sidecar);
            SetCameraPayload payload = BuildSetCameraPayload(
                snapshot,
                sidecar,
                effectiveProjection,
                preservePosition: true);
            _sendSetCameraCallback(payload);
        }

        private void LoadActiveViewControlsFromState(ViewsDrawerViewItem? item)
        {
            WithSuppressedFovPush(() =>
            {
                if (item == null)
                {
                    ActiveOrthoWidthMeters = CameraFovMath.DefaultOrthoWidthMeters;
                    SetEffectiveProjection(CameraProjectionMode.ThreePoint);
                    HfovDegrees = CameraFovMath.DefaultHfovDegrees;
                    SyncRevitVfov = false;
                    RevitAngleSummary = "Select a 3D view to synchronize camera framing.";
                    LoadSunControlsFromState(null, null);
                    return;
                }

                ViewCameraSidecar sidecar = GetEffectiveSidecar(item.UniqueId);
                CameraProjectionMode projection = ResolveEffectiveProjection(item.Option, sidecar);

                if (_snapshotsByViewId.TryGetValue(item.UniqueId, out RevitCameraSnapshot? snapshot))
                {
                    ActiveOrthoWidthMeters = _latestCameraChangedPayload != null && _latestCameraChangedPayload.OrthoWidthMeters > 0.0
                        ? _latestCameraChangedPayload.OrthoWidthMeters
                        : snapshot.OrthoWidthMeters;
                    RevitAngleSummary = FormatRevitAngleSummary(snapshot);
                    LoadSunControlsFromState(snapshot.SunState, sidecar);
                }
                else
                {
                    ActiveOrthoWidthMeters = CameraFovMath.DefaultOrthoWidthMeters;
                    RevitAngleSummary = "Syncs Cesium camera framing with this Revit 3D view.";
                    LoadSunControlsFromState(null, sidecar);
                }

                SetEffectiveProjection(projection);
                HfovDegrees = sidecar.HfovDegrees;
                SyncRevitVfov = sidecar.SyncRevitVfov;
            });
        }

        private static ViewCameraSidecar CreateDefaultSidecar()
        {
            var sidecar = new ViewCameraSidecar();
            sidecar.Normalize();
            return sidecar;
        }

        private ViewCameraSidecar GetBaselineSidecar(string viewUniqueId)
        {
            return _baselineSidecarsByViewId.TryGetValue(viewUniqueId, out ViewCameraSidecar? baseline)
                ? baseline
                : DefaultBaselineSidecar;
        }

        private ViewCameraSidecar GetEffectiveSidecar(string viewUniqueId)
        {
            if (_draftSidecarsByViewId.TryGetValue(viewUniqueId, out ViewCameraSidecar? draft))
            {
                return draft;
            }

            return GetBaselineSidecar(viewUniqueId);
        }

        private ViewCameraSidecar MutateDraftSidecar(string viewUniqueId, Action<ViewCameraSidecar> mutate)
        {
            if (!_draftSidecarsByViewId.TryGetValue(viewUniqueId, out ViewCameraSidecar? draft))
            {
                draft = GetBaselineSidecar(viewUniqueId).Clone();
            }

            mutate(draft);
            draft.Normalize();

            ViewCameraSidecar baseline = GetBaselineSidecar(viewUniqueId);
            if (ViewCameraSidecar.AreEquivalent(draft, baseline))
            {
                _draftSidecarsByViewId.Remove(viewUniqueId);
                UpdateUnsavedSidecarChangesState();
                return baseline;
            }

            _draftSidecarsByViewId[viewUniqueId] = draft;
            UpdateUnsavedSidecarChangesState();
            return draft;
        }

        private void ReconcileDraftsAgainstBaseline()
        {
            if (_draftSidecarsByViewId.Count > 0)
            {
                var matchedKeys = new List<string>();
                foreach (KeyValuePair<string, ViewCameraSidecar> kvp in _draftSidecarsByViewId)
                {
                    if (ViewCameraSidecar.AreEquivalent(kvp.Value, GetBaselineSidecar(kvp.Key)))
                    {
                        matchedKeys.Add(kvp.Key);
                    }
                }

                foreach (string key in matchedKeys)
                {
                    _draftSidecarsByViewId.Remove(key);
                }
            }

            UpdateUnsavedSidecarChangesState();
        }

        private void UpdateUnsavedSidecarChangesState()
        {
            HasUnsavedSidecarChanges = _draftSidecarsByViewId.Count > 0;
        }

        private void NotifyBusyStateChanged()
        {
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(IsLocalOperationBusy));
            OnPropertyChanged(nameof(CanSaveViewSettings));
            OnPropertyChanged(nameof(CanUpdateRevitView));
            OnPropertyChanged(nameof(UpdateRevitViewToolTip));
            OnPropertyChanged(nameof(CanSaveAsNewView));
            OnPropertyChanged(nameof(SaveAsNewViewToolTip));
            OnPropertyChanged(nameof(CanResetToRevitView));
            CommandManager.InvalidateRequerySuggested();
        }

        private void RefreshViewItemSummaries()
        {
            foreach (ViewsDrawerViewItem item in ViewItems)
            {
                ViewCameraSidecar sidecar = GetEffectiveSidecar(item.UniqueId);
                CameraProjectionMode nativeProjection = ResolveNativeProjection(item.IsPerspective);
                CameraProjectionMode effectiveProjection = ResolveEffectiveProjection(item.Option, sidecar);
                item.ApplySidecar(sidecar, effectiveProjection, nativeProjection);
            }
        }

        private static CameraProjectionMode ResolveNativeProjection(bool isPerspective) =>
            isPerspective ? CameraProjectionMode.ThreePoint : CameraProjectionMode.Orthographic;

        private static CameraProjectionMode ResolveEffectiveProjection(
            bool isPerspective,
            ViewCameraSidecar sidecar) =>
            sidecar.ProjectionOverride ?? ResolveNativeProjection(isPerspective);

        private static CameraProjectionMode ResolveEffectiveProjection(
            TilesViewerViewOption option,
            ViewCameraSidecar sidecar) =>
            ResolveEffectiveProjection(option.IsPerspective, sidecar);

        private static string FormatRevitAngleSummary(RevitCameraSnapshot snapshot)
        {
            if (!snapshot.IsPerspective)
            {
                return $"Revit orthographic view (width {snapshot.OrthoWidthMeters:0.#} m).";
            }

            if (snapshot.UsedFovFallback)
            {
                return $"Revit angle unavailable; fallback {snapshot.RevitVfovDegrees:0.#}° vertical.";
            }

            return $"Revit view angle: {snapshot.RevitVfovDegrees:0.#}° vertical ({snapshot.RevitHfovDegrees:0.#}° horizontal).";
        }

        private void SetEffectiveProjection(CameraProjectionMode projection)
        {
            bool changed = _effectiveProjection != projection;
            _effectiveProjection = projection;

            if (changed)
            {
                OnPropertyChanged(nameof(EffectiveProjection));
                OnPropertyChanged(nameof(ActiveProjectionLabel));
                OnPropertyChanged(nameof(IsThreePointSelected));
                OnPropertyChanged(nameof(IsTwoPointSelected));
                OnPropertyChanged(nameof(IsOrthographicSelected));
                OnPropertyChanged(nameof(IsOrthographicProjection));
            }

            OnPropertyChanged(nameof(IsProjectionOverridden));
            OnPropertyChanged(nameof(CanResetProjectionToRevit));
            OnPropertyChanged(nameof(CanUpdateRevitView));
            OnPropertyChanged(nameof(UpdateRevitViewToolTip));
            OnPropertyChanged(nameof(IsHfovSliderEnabled));
            OnPropertyChanged(nameof(IsMatchRevitAngleEnabled));
            OnPropertyChanged(nameof(HfovDisplayLabel));
            CommandManager.InvalidateRequerySuggested();
        }

        private void UpdateStaleGeometryIndicator()
        {
            bool isStale = !string.IsNullOrEmpty(_loadedGeometryViewUniqueId) &&
                           SelectedViewItem != null &&
                           !string.Equals(SelectedViewItem.UniqueId, _loadedGeometryViewUniqueId, StringComparison.Ordinal);

            StaleGeometryBannerMessage = isStale
                ? $"Showing geometry from {_loadedGeometryViewName}"
                : string.Empty;
        }

        private void WithSuppressedSelectionCallback(Action action)
        {
            bool prior = _suppressSelectionCallback;
            _suppressSelectionCallback = true;
            try
            {
                action();
            }
            finally
            {
                _suppressSelectionCallback = prior;
            }
        }

        private void WithSuppressedFovPush(Action action)
        {
            bool prior = _suppressFovCameraPush;
            _suppressFovCameraPush = true;
            try
            {
                action();
            }
            finally
            {
                _suppressFovCameraPush = prior;
            }
        }

        private void ApplyManualTimeOverride(
            string viewUniqueId,
            RevitSunState sunState,
            DateTime localDate,
            int minutesOfDay)
        {
            string overrideIso = CameraSunMath.LocalDateAndMinutesToUtcIso8601(
                localDate,
                minutesOfDay,
                sunState.EffectiveUtcOffsetHours);
            ViewCameraSidecar sidecar = MutateDraftSidecar(
                viewUniqueId,
                draft => draft.TimeOfDayOverrideIso = overrideIso);

            SetSunPayload payload = BuildSetSunPayload(sunState, sidecar);
            HasTimeOfDayOverride = payload.IsOverride;
            ActiveSunStatusLabel = payload.SourceLabel;
            _sendSetSunCallback(payload);
        }

        private void LoadSunControlsFromState(RevitSunState? sunState, ViewCameraSidecar? sidecar)
        {
            _activeSunState = sunState;
            OnPropertyChanged(nameof(IsTimeOfDayControlEnabled));

            WithSuppressedSunPush(() =>
            {
                if (sunState == null)
                {
                    ProjectClockOffsetLabel = "--";
                    IsLightingModeFallback = false;
                    HasTimeOfDayOverride = false;
                    ActiveSunStatusLabel = HasSelectedView
                        ? "Loading Revit solar time..."
                        : "Select a 3D view to synchronize solar time.";
                    TimeOfDayMinutes = 12 * 60;
                    TimeOfDayText = "12:00";
                    OverrideDate = null;
                    return;
                }

                ProjectClockOffsetLabel = CameraSunMath.FormatUtcOffset(sunState.EffectiveUtcOffsetHours);
                IsLightingModeFallback = sunState.IsFallbackLightingLocalTime;

                DateTime displayLocal;
                bool isOverride = false;
                if (sidecar != null &&
                    CameraSunMath.TryParseUtcIso8601(sidecar.TimeOfDayOverrideIso, out DateTime overrideUtc))
                {
                    displayLocal = CameraSunMath.UtcToLocal(overrideUtc, sunState.EffectiveUtcOffsetHours);
                    isOverride = true;
                }
                else
                {
                    displayLocal = sunState.EffectiveLocalDateTime;
                }

                int minutes = CameraSunMath.ClampMinutesOfDay(displayLocal.Hour * 60 + displayLocal.Minute);
                TimeOfDayMinutes = minutes;
                TimeOfDayText = CameraSunMath.FormatMinutesAsHHmm(minutes);
                OverrideDate = displayLocal.Date;
                HasTimeOfDayOverride = isOverride;
                ActiveSunStatusLabel = isOverride
                    ? CameraSunMath.FormatManualOverrideLabel(displayLocal, sunState.EffectiveLocalDateTime.Date)
                    : sunState.SourceLabel;
            });

            CommandManager.InvalidateRequerySuggested();
        }

        private void WithSuppressedSunPush(Action action)
        {
            bool prior = _suppressSunPush;
            _suppressSunPush = true;
            try
            {
                action();
            }
            finally
            {
                _suppressSunPush = prior;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _activeSunState = null;
            _snapshotsByViewId.Clear();
            _baselineSidecarsByViewId.Clear();
            _draftSidecarsByViewId.Clear();
        }
    }
}
