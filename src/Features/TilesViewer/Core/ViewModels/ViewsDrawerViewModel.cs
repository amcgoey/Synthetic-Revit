using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Camera;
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
        private double _hfovDegrees;
        private bool _syncRevitVfov;

        public ViewsDrawerViewItem(
            TilesViewerViewOption option,
            string projectionLabel,
            double hfovDegrees,
            bool syncRevitVfov)
        {
            Option = option ?? throw new ArgumentNullException(nameof(option));
            _projectionLabel = projectionLabel ?? "3-Point";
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
        private bool _disposed;
        private bool _autoSyncViewGeometry = true;
        private string _loadedGeometryViewUniqueId = string.Empty;
        private string _loadedGeometryViewName = string.Empty;
        private string _staleGeometryBannerMessage = string.Empty;
        private double _hfovDegrees = CameraFovMath.DefaultHfovDegrees;
        private bool _syncRevitVfov;
        private CameraProjectionMode _effectiveProjection = CameraProjectionMode.ThreePoint;
        private string _revitAngleSummary = "Select a 3D view to synchronize camera framing.";

        public ViewsDrawerViewModel(
            Action<TilesViewerViewOption?> selectViewCallback,
            Action<SetCameraPayload> sendSetCameraCallback,
            Action<bool>? autoSyncViewGeometryChangedCallback = null)
        {
            _selectViewCallback = selectViewCallback ?? throw new ArgumentNullException(nameof(selectViewCallback));
            _sendSetCameraCallback = sendSetCameraCallback ?? throw new ArgumentNullException(nameof(sendSetCameraCallback));
            _autoSyncViewGeometryChangedCallback = autoSyncViewGeometryChangedCallback;
            ViewItems = new ObservableCollection<ViewsDrawerViewItem>();
        }

        public ObservableCollection<ViewsDrawerViewItem> ViewItems { get; }

        public ViewsDrawerViewItem? SelectedViewItem
        {
            get => _selectedViewItem;
            set
            {
                if (SetProperty(ref _selectedViewItem, value))
                {
                    OnPropertyChanged(nameof(HasSelectedView));
                    OnPropertyChanged(nameof(ActiveViewName));
                    OnPropertyChanged(nameof(IsHfovSliderEnabled));
                    OnPropertyChanged(nameof(IsMatchRevitAngleEnabled));

                    LoadActiveViewControlsFromState(value);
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
                        PushFovChangeToViewer(SelectedViewItem.UniqueId);
                    }
                }
            }
        }

        public string HfovDisplayLabel => $"{Math.Round(HfovDegrees):0}°";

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
                        PushFovChangeToViewer(SelectedViewItem.UniqueId);
                    }
                }
            }
        }

        // Ticket #396 will additionally disable HFOV when Orthographic frustum mode is active.
        public bool IsHfovSliderEnabled => HasSelectedView && !SyncRevitVfov;
        public bool IsMatchRevitAngleEnabled => HasSelectedView;

        public string RevitAngleSummary
        {
            get => _revitAngleSummary;
            private set => SetProperty(ref _revitAngleSummary, value);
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
                    CameraProjectionMode projection = ResolveEffectiveProjection(option, sidecar);
                    var item = new ViewsDrawerViewItem(
                        option,
                        FormatProjectionLabel(projection),
                        sidecar.HfovDegrees,
                        sidecar.SyncRevitVfov);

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
        /// Applies a newly probed <see cref="RevitCameraSnapshot"/> to the drawer and builds the corresponding
        /// <see cref="SetCameraPayload"/> for CesiumJS.
        /// </summary>
        public SetCameraPayload ApplyCameraSnapshot(RevitCameraSnapshot snapshot, bool preservePosition = false)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            _snapshotsByViewId[snapshot.ViewUniqueId] = snapshot;
            ViewCameraSidecar sidecar = GetOrCreateSidecar(snapshot.ViewUniqueId);
            CameraProjectionMode effectiveProjection = sidecar.ProjectionOverride ?? snapshot.EffectiveProjection;

            ViewsDrawerViewItem? item = ViewItems.FirstOrDefault(
                v => string.Equals(v.UniqueId, snapshot.ViewUniqueId, StringComparison.Ordinal));
            if (item != null)
            {
                item.ProjectionLabel = FormatProjectionLabel(effectiveProjection);
                item.HfovDegrees = sidecar.HfovDegrees;
                item.SyncRevitVfov = sidecar.SyncRevitVfov;
            }

            if (SelectedViewItem != null &&
                string.Equals(SelectedViewItem.UniqueId, snapshot.ViewUniqueId, StringComparison.Ordinal))
            {
                WithSuppressedFovPush(() =>
                {
                    SetEffectiveProjection(effectiveProjection);
                    HfovDegrees = sidecar.HfovDegrees;
                    SyncRevitVfov = sidecar.SyncRevitVfov;
                    RevitAngleSummary = FormatRevitAngleSummary(snapshot);
                });
            }

            return BuildSetCameraPayload(snapshot, sidecar, effectiveProjection, preservePosition);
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
                        East = snapshot.PoseEnu.ForwardEnu.East,
                        North = snapshot.PoseEnu.ForwardEnu.North,
                        Up = snapshot.PoseEnu.ForwardEnu.Up
                    },
                    UpEnu = new EnuVec3Payload
                    {
                        East = snapshot.PoseEnu.UpEnu.East,
                        North = snapshot.PoseEnu.UpEnu.North,
                        Up = snapshot.PoseEnu.UpEnu.Up
                    }
                },
                HfovDeg = CameraFovMath.ClampHfovDegrees(sidecar.HfovDegrees),
                VfovDeg = snapshot.RevitVfovDegrees,
                FovMode = sidecar.SyncRevitVfov ? ViewerCameraFovModes.Vfov : ViewerCameraFovModes.Hfov,
                Projection = MapProjectionToIpc(effectiveProjection),
                VerticalShiftRad = snapshot.PoseEnu.VerticalShiftRad,
                OrthoWidthMeters = snapshot.OrthoWidthMeters,
                PreservePosition = preservePosition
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

        private void PushFovChangeToViewer(string viewUniqueId)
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
                    SetEffectiveProjection(CameraProjectionMode.ThreePoint);
                    HfovDegrees = CameraFovMath.DefaultHfovDegrees;
                    SyncRevitVfov = false;
                    RevitAngleSummary = "Select a 3D view to synchronize camera framing.";
                    return;
                }

                ViewCameraSidecar sidecar = GetOrCreateSidecar(item.UniqueId);
                CameraProjectionMode projection = ResolveEffectiveProjection(item.Option, sidecar);
                SetEffectiveProjection(projection);
                HfovDegrees = sidecar.HfovDegrees;
                SyncRevitVfov = sidecar.SyncRevitVfov;

                if (_snapshotsByViewId.TryGetValue(item.UniqueId, out RevitCameraSnapshot? snapshot))
                {
                    RevitAngleSummary = FormatRevitAngleSummary(snapshot);
                }
                else
                {
                    RevitAngleSummary = "Syncs Cesium camera framing with this Revit 3D view.";
                }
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

        private static CameraProjectionMode ResolveEffectiveProjection(
            TilesViewerViewOption option,
            ViewCameraSidecar sidecar)
        {
            if (sidecar.ProjectionOverride.HasValue)
            {
                return sidecar.ProjectionOverride.Value;
            }

            return option.IsPerspective
                ? CameraProjectionMode.ThreePoint
                : CameraProjectionMode.Orthographic;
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
            if (_effectiveProjection != projection)
            {
                _effectiveProjection = projection;
                OnPropertyChanged(nameof(EffectiveProjection));
                OnPropertyChanged(nameof(ActiveProjectionLabel));
            }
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

        public void Dispose()
        {
            _disposed = true;
            _snapshotsByViewId.Clear();
            _sidecarsByViewId.Clear();
            _sessionEditedSidecarViewIds.Clear();
        }
    }
}
