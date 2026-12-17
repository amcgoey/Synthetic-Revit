using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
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
        Views = 1
    }

    /// <summary>
    /// Row ViewModel for a non-template Revit <c>View3D</c> shown in the <b>Views</b> inspector drawer.
    /// </summary>
    public sealed class ViewsDrawerViewItem : ViewModelBase
    {
        private string _projectionLabel;
        private bool _isProjectionOverridden;
        private double _hfovDegrees;
        private bool _syncRevitVfov;

        public ViewsDrawerViewItem(
            TilesViewerViewOption option,
            string projectionLabel,
            double hfovDegrees,
            bool syncRevitVfov,
            bool isProjectionOverridden = false)
        {
            Option = option ?? throw new ArgumentNullException(nameof(option));
            _projectionLabel = projectionLabel ?? "3-Point";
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

        public string HfovDisplayText => SyncRevitVfov
            ? "Revit FOV"
            : $"{Math.Round(HfovDegrees):0}°";
    }

    /// <summary>
    /// Headless <c>Core/</c> ViewModel for the <b>Views</b> tab inside the 3D Tiles Viewer right inspector rail.
    /// Unifies Saved Revit 3D Views selection with the top-toolbar picker and synchronizes per-view
    /// horizontal/vertical field-of-view settings into CesiumJS over <c>setCamera</c> IPC.
    /// </summary>
    public sealed class ViewsDrawerViewModel : ViewModelBase, IDisposable
    {
        private readonly Action<TilesViewerViewOption?> _selectViewCallback;
        private readonly Action<SetCameraPayload> _sendSetCameraCallback;
        private readonly Action<bool>? _autoSyncViewGeometryChangedCallback;
        private readonly Action<SetSunPayload> _sendSetSunCallback;
        private readonly Dictionary<string, ViewCameraSidecar> _sidecarsByViewId =
            new Dictionary<string, ViewCameraSidecar>(StringComparer.Ordinal);
        private readonly HashSet<string> _sessionEditedSidecarViewIds =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, RevitCameraSnapshot> _snapshotsByViewId =
            new Dictionary<string, RevitCameraSnapshot>(StringComparer.Ordinal);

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

        public ViewsDrawerViewModel(
            Action<TilesViewerViewOption?> selectViewCallback,
            Action<SetCameraPayload> sendSetCameraCallback,
            Action<bool>? autoSyncViewGeometryChangedCallback = null,
            Action<SetSunPayload>? sendSetSunCallback = null)
        {
            _selectViewCallback = selectViewCallback ?? throw new ArgumentNullException(nameof(selectViewCallback));
            _sendSetCameraCallback = sendSetCameraCallback ?? throw new ArgumentNullException(nameof(sendSetCameraCallback));
            _autoSyncViewGeometryChangedCallback = autoSyncViewGeometryChangedCallback;
            _sendSetSunCallback = sendSetSunCallback ?? (_ => { });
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
        }

        public ObservableCollection<ViewsDrawerViewItem> ViewItems { get; }
        public ICommand UseRevitSunCommand { get; }

        public ICommand SelectThreePointCommand { get; }
        public ICommand SelectTwoPointCommand { get; }
        public ICommand SelectOrthographicCommand { get; }
        public ICommand MatchRevitProjectionCommand { get; }

        public ViewsDrawerViewItem? SelectedViewItem
        {
            get => _selectedViewItem;
            set
            {
                if (SetProperty(ref _selectedViewItem, value))
                {
                    OnPropertyChanged(nameof(HasSelectedView));
                    OnPropertyChanged(nameof(ActiveViewName));
                    OnPropertyChanged(nameof(CanSelectProjection));
                    OnPropertyChanged(nameof(IsHfovSliderEnabled));
                    OnPropertyChanged(nameof(IsMatchRevitAngleEnabled));
                    OnPropertyChanged(nameof(IsTimeOfDayControlEnabled));
                    OnPropertyChanged(nameof(IsProjectionOverridden));
                    OnPropertyChanged(nameof(CanResetProjectionToRevit));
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
                        ViewCameraSidecar sidecar = GetOrCreateSidecar(SelectedViewItem.UniqueId);
                        sidecar.HfovDegrees = clamped;
                        _sessionEditedSidecarViewIds.Add(SelectedViewItem.UniqueId);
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
                        ViewCameraSidecar sidecar = GetOrCreateSidecar(SelectedViewItem.UniqueId);
                        sidecar.SyncRevitVfov = value;
                        _sessionEditedSidecarViewIds.Add(SelectedViewItem.UniqueId);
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

            ViewCameraSidecar sidecar = GetOrCreateSidecar(SelectedViewItem.UniqueId);
            sidecar.TimeOfDayOverrideIso = null;
            _sessionEditedSidecarViewIds.Add(SelectedViewItem.UniqueId);

            LoadSunControlsFromState(_activeSunState, sidecar);
            _sendSetSunCallback(BuildSetSunPayload(_activeSunState, sidecar));
        }

        /// <summary>
        /// Refreshes the list of eligible non-template Revit <c>View3D</c> items and seeds stored sidecars
        /// without overwriting in-session edits.
        /// </summary>
        public void ApplyContext(TilesViewerDocumentContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (_disposed) return;

            if (context.CameraContext?.SidecarStore?.Sidecars != null)
            {
                foreach (KeyValuePair<string, ViewCameraSidecar> kvp in context.CameraContext.SidecarStore.Sidecars)
                {
                    if (!_sessionEditedSidecarViewIds.Contains(kvp.Key) && kvp.Value != null)
                    {
                        _sidecarsByViewId[kvp.Key] = kvp.Value.Clone();
                    }
                }
            }

            string? currentSelectedId = SelectedViewItem?.UniqueId;

            WithSuppressedSelectionCallback(() =>
            {
                ViewItems.Clear();
                ViewsDrawerViewItem? matchingItem = null;

                foreach (TilesViewerViewOption option in context.EligibleViews)
                {
                    ViewCameraSidecar sidecar = GetOrCreateSidecar(option.UniqueId);
                    CameraProjectionMode nativeProjection = ResolveNativeProjection(option.IsPerspective);
                    CameraProjectionMode projection = ResolveEffectiveProjection(option, sidecar);
                    var item = new ViewsDrawerViewItem(
                        option,
                        FormatProjectionLabel(projection),
                        sidecar.HfovDegrees,
                        sidecar.SyncRevitVfov,
                        isProjectionOverridden: projection != nativeProjection);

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
            ViewCameraSidecar sidecar = GetOrCreateSidecar(SelectedViewItem.UniqueId);

            bool stateChanged = _effectiveProjection != mode ||
                                sidecar.ProjectionOverride != (isOverridden ? mode : (CameraProjectionMode?)null);
            if (!stateChanged)
            {
                return;
            }

            sidecar.ProjectionOverride = isOverridden ? mode : (CameraProjectionMode?)null;
            if (mode == CameraProjectionMode.TwoPoint)
            {
                if (!sidecar.VerticalShiftRad.HasValue &&
                    _snapshotsByViewId.TryGetValue(SelectedViewItem.UniqueId, out RevitCameraSnapshot? snapshot))
                {
                    TwoPointEntryResult entry = CameraFovMath.ComputeTwoPointEntry(
                        snapshot.PoseEnu.ForwardEnu,
                        snapshot.PoseEnu.UpEnu);
                    sidecar.VerticalShiftRad = entry.VerticalShiftRad;
                }
            }
            else
            {
                sidecar.VerticalShiftRad = null;
            }

            _sessionEditedSidecarViewIds.Add(SelectedViewItem.UniqueId);
            SelectedViewItem.ProjectionLabel = FormatProjectionLabel(mode);
            SelectedViewItem.IsProjectionOverridden = isOverridden;

            SetEffectiveProjection(mode);
            PushCameraOverrideToViewer(SelectedViewItem.UniqueId);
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
            ViewCameraSidecar sidecar = GetOrCreateSidecar(snapshot.ViewUniqueId);
            CameraProjectionMode nativeProjection = ResolveNativeProjection(snapshot.IsPerspective);
            CameraProjectionMode effectiveProjection = sidecar.ProjectionOverride ?? snapshot.EffectiveProjection;

            ViewsDrawerViewItem? item = ViewItems.FirstOrDefault(
                v => string.Equals(v.UniqueId, snapshot.ViewUniqueId, StringComparison.Ordinal));
            if (item != null)
            {
                item.ProjectionLabel = FormatProjectionLabel(effectiveProjection);
                item.IsProjectionOverridden = effectiveProjection != nativeProjection;
                item.HfovDegrees = sidecar.HfovDegrees;
                item.SyncRevitVfov = sidecar.SyncRevitVfov;
            }

            if (SelectedViewItem != null &&
                string.Equals(SelectedViewItem.UniqueId, snapshot.ViewUniqueId, StringComparison.Ordinal))
            {
                WithSuppressedFovPush(() =>
                {
                    ActiveOrthoWidthMeters = snapshot.OrthoWidthMeters;
                    SetEffectiveProjection(effectiveProjection);
                    HfovDegrees = sidecar.HfovDegrees;
                    SyncRevitVfov = sidecar.SyncRevitVfov;
                    RevitAngleSummary = FormatRevitAngleSummary(snapshot);
                });
                LoadSunControlsFromState(snapshot.SunState, sidecar);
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

            ViewCameraSidecar sidecar = GetOrCreateSidecar(snapshot.ViewUniqueId);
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
        /// Builds a <see cref="SetCameraPayload"/> from the cached snapshot and current sidecar for the active view,
        /// or returns <c>null</c> if no snapshot has been loaded for the active view yet.
        /// </summary>
        public SetCameraPayload? BuildCurrentSetCameraPayload(bool preservePosition = false)
        {
            if (SelectedViewItem == null ||
                !_snapshotsByViewId.TryGetValue(SelectedViewItem.UniqueId, out RevitCameraSnapshot? snapshot))
            {
                return null;
            }

            ViewCameraSidecar sidecar = GetOrCreateSidecar(snapshot.ViewUniqueId);
            CameraProjectionMode effectiveProjection = sidecar.ProjectionOverride ?? snapshot.EffectiveProjection;
            return BuildSetCameraPayload(snapshot, sidecar, effectiveProjection, preservePosition);
        }

        public static SetCameraPayload BuildSetCameraPayload(
            RevitCameraSnapshot snapshot,
            ViewCameraSidecar sidecar,
            CameraProjectionMode effectiveProjection,
            bool preservePosition)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (sidecar == null) throw new ArgumentNullException(nameof(sidecar));

            CameraProjectionMode nativeProjection = ResolveNativeProjection(snapshot.IsPerspective);
            bool isProjectionOverride = effectiveProjection != nativeProjection;

            EnuDirection forwardEnu = snapshot.PoseEnu.ForwardEnu;
            EnuDirection upEnu = snapshot.PoseEnu.UpEnu;
            double verticalShiftRad = 0.0;

            if (effectiveProjection == CameraProjectionMode.TwoPoint)
            {
                TwoPointEntryResult entry = CameraFovMath.ComputeTwoPointEntry(forwardEnu, upEnu);
                forwardEnu = entry.HorizontalForwardEnu;
                upEnu = entry.UpEnu;

                if (sidecar.VerticalShiftRad.HasValue)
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

            return new SetCameraPayload
            {
                Pose = new CameraPoseEnuPayload
                {
                    PositionEnu = new EnuVec3Payload
                    {
                        East = snapshot.PoseEnu.PositionEnu.EastMeters,
                        North = snapshot.PoseEnu.PositionEnu.NorthMeters,
                        Up = snapshot.PoseEnu.PositionEnu.UpMeters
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
                OrthoWidthMeters = CameraFovMath.ClampOrthoWidthMeters(snapshot.OrthoWidthMeters),
                PreservePosition = preservePosition,
                IsProjectionOverride = isProjectionOverride ? true : (bool?)null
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
            if (!_snapshotsByViewId.TryGetValue(viewUniqueId, out RevitCameraSnapshot? snapshot))
            {
                return;
            }

            ViewCameraSidecar sidecar = GetOrCreateSidecar(viewUniqueId);
            CameraProjectionMode effectiveProjection = sidecar.ProjectionOverride ?? snapshot.EffectiveProjection;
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

                ViewCameraSidecar sidecar = GetOrCreateSidecar(item.UniqueId);
                CameraProjectionMode projection = ResolveEffectiveProjection(item.Option, sidecar);

                if (_snapshotsByViewId.TryGetValue(item.UniqueId, out RevitCameraSnapshot? snapshot))
                {
                    ActiveOrthoWidthMeters = snapshot.OrthoWidthMeters;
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

        private ViewCameraSidecar GetOrCreateSidecar(string viewUniqueId)
        {
            if (!_sidecarsByViewId.TryGetValue(viewUniqueId, out ViewCameraSidecar? sidecar))
            {
                sidecar = new ViewCameraSidecar();
                sidecar.Normalize();
                _sidecarsByViewId[viewUniqueId] = sidecar;
            }

            return sidecar;
        }

        private static CameraProjectionMode ResolveNativeProjection(bool isPerspective) =>
            isPerspective ? CameraProjectionMode.ThreePoint : CameraProjectionMode.Orthographic;

        private static CameraProjectionMode ResolveEffectiveProjection(
            TilesViewerViewOption option,
            ViewCameraSidecar sidecar)
        {
            if (sidecar.ProjectionOverride.HasValue)
            {
                return sidecar.ProjectionOverride.Value;
            }

            return ResolveNativeProjection(option.IsPerspective);
        }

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
            ViewCameraSidecar sidecar = GetOrCreateSidecar(viewUniqueId);
            sidecar.TimeOfDayOverrideIso = CameraSunMath.LocalDateAndMinutesToUtcIso8601(
                localDate,
                minutesOfDay,
                sunState.EffectiveUtcOffsetHours);
            _sessionEditedSidecarViewIds.Add(viewUniqueId);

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
            _sidecarsByViewId.Clear();
            _sessionEditedSidecarViewIds.Clear();
        }
    }
}
