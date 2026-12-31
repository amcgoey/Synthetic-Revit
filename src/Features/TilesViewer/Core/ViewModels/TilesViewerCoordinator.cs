using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.GoogleMaps;
using Synthetic.Platform.UI;

namespace Synthetic.Features.TilesViewer.ViewModels
{
    /// <summary>
    /// Headless <c>Core/</c> coordinator for the modeless 3D Tiles Viewer session.
    /// Orchestrates <see cref="IRevitTilesViewerAdapter"/> over <see cref="ICoalescedRevitDispatcher{TAdapter}"/>
    /// and <see cref="I3DTilesViewerHost"/> over locked v1 JSON IPC.
    /// </summary>
    public sealed class TilesViewerCoordinator : ViewModelBase, IDisposable
    {
        public static readonly TimeSpan DirtyDebounceDelay = TimeSpan.FromMilliseconds(1500);
        private const int MaxReloadsPerWindow = 2;
        private static readonly TimeSpan CrashRetryWindow = TimeSpan.FromSeconds(60);

        private readonly ICoalescedRevitDispatcher<IRevitTilesViewerAdapter> _dispatcher;
        private readonly I3DTilesViewerHost _host;
        private readonly IGoogleMapsConfigProvider _configProvider;
        private readonly IUserPromptService? _promptService;
        private readonly ITextInputPromptService? _textInputPromptService;
        private readonly IFolderDialogService? _folderDialogService;
        private readonly IExportCompletionDialogService? _exportCompletionDialogService;
        private readonly Func<DateTime> _localNow;
        private readonly Func<DateTimeOffset> _utcNow;
        private readonly Func<TimeSpan, Action, IDisposable> _scheduleDebounce;
        private readonly Queue<DateTimeOffset> _crashTimestamps = new Queue<DateTimeOffset>();

        private enum ViewerRecoveryAction
        {
            None = 0,
            Reload = 1,
            Recreate = 2
        }

        private bool _disposed;
        private bool _isReady;
        private bool _isInitialized;
        private bool _isExporting;
        private bool _isRevitBusy;
        private bool _hasLoadedModel;
        private bool _isModelDirty;
        private bool _pinAboveRevit;
        private bool _autoSyncViewGeometry = true;
        private bool _suppressSelectionExport;
        private bool _hasPlacementDiagnostic;
        private bool _needsReplayAfterProcessFailed;
        private int _modelRevision;
        private ViewerRecoveryAction _pendingRecoveryAction = ViewerRecoveryAction.None;
        private string _documentTitle = string.Empty;
        private string _statusMessage = "Initializing 3D Tiles Viewer...";
        private string _diagnosticMessage = string.Empty;
        private string _lastLogMessage = string.Empty;
        private string _unsavedLocationBannerMessage = string.Empty;
        private string _defaultPreviewBannerMessage = string.Empty;
        private string _staleGeometryBannerMessage = string.Empty;
        private TilesViewerViewOption? _selectedView;
        private TilesViewerViewOption? _previousSelectedView;
        private TilesViewerViewOption? _lastLoadedView;
        private TilesViewerInspectorTab _activeInspectorTab = TilesViewerInspectorTab.Locate;
        private LoadModelPayload? _pendingLoadModel;
        private byte[]? _pendingGlbBytes;
        private LoadModelPayload? _lastSentLoadModel;
        private byte[]? _lastSentGlbBytes;
        private SetCameraPayload? _pendingSetCamera;
        private VerticalDatumMode? _pendingSetCameraDatumMode;
        private SetCameraPayload? _lastSentSetCamera;
        private VerticalDatumMode? _lastSentSetCameraDatumMode;
        private SetSunPayload? _pendingSetSun;
        private SetSunPayload? _lastSentSetSun;
        private SetSafeFramePayload? _pendingSetSafeFrame;
        private IDisposable? _dirtyDebounceTimer;
        private Task<bool>? _saveAndCloseTask;
        private CancellationTokenSource? _activePngCaptureCts;
        private long _exportSequence;
        private long _lateDatumRefreshSequence;
        private bool _isAwaitingLateDatumCameraRefresh;

        public TilesViewerCoordinator(
            ICoalescedRevitDispatcher<IRevitTilesViewerAdapter> dispatcher,
            I3DTilesViewerHost host,
            IGoogleMapsConfigProvider configProvider,
            Func<DateTimeOffset>? utcNow = null,
            Func<TimeSpan, Action, IDisposable>? scheduleDebounce = null,
            IUserPromptService? promptService = null,
            GoogleMapsQuotaGuard? quotaGuard = null,
            ISingleItemSelectionService? selectionService = null,
            ITextInputPromptService? textInputPromptService = null,
            ITilesViewerUserPrefsStore? userPrefsStore = null,
            IFolderDialogService? folderDialogService = null,
            IExportCompletionDialogService? exportCompletionDialogService = null,
            Func<DateTime>? localNow = null)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _promptService = promptService;
            _textInputPromptService = textInputPromptService;
            _folderDialogService = folderDialogService;
            _exportCompletionDialogService = exportCompletionDialogService;
            _localNow = localNow ?? (() => DateTime.Now);
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
            _scheduleDebounce = scheduleDebounce ?? CreateDispatcherDebounceTimer;

            EligibleViews = new ObservableCollection<TilesViewerViewOption>();
            LocateDrawer = new LocateDrawerViewModel(
                _dispatcher,
                _host,
                promptService,
                Scrub,
                status => StatusMessage = status,
                () => _disposed,
                quotaGuard,
                SyncPlacementBannersFromLocateDrawer,
                selectionService,
                () => HasLoadedModel);
            ViewsDrawer = new ViewsDrawerViewModel(
                view => SelectedView = view,
                SendCameraFromViewsDrawer,
                autoSync => AutoSyncViewGeometry = autoSync,
                SendSunFromViewsDrawer,
                SaveViewSettingsAsync,
                ResetToRevitView,
                UpdateRevitViewAsync,
                SaveAsNewViewAsync);
            ExportDrawer = new ExportDrawerViewModel(
                SendSafeFrameFromExportDrawer,
                userPrefsStore,
                BrowseExportOutputFolder,
                ExportPngAsync,
                SaveFramingToViewAsync,
                ResetFramingToView);

            FlyToModelCommand = new RelayCommand(_ => FlyToModel(), _ => HasLoadedModel && _isInitialized);
            RefreshCommand = new RelayCommand(_ => RefreshSelectedView(), _ => SelectedView != null && !IsExporting && !IsRevitBusy);
            RetryViewerCommand = new RelayCommand(_ => RetryViewer(), _ => CanRetryViewer);

            _dispatcher.IsBusyChanged += OnDispatcherIsBusyChanged;
            LocateDrawer.LocalOperationBusyChanged += OnLocateLocalBusyChanged;
            ViewsDrawer.LocalOperationBusyChanged += OnViewsLocalBusyChanged;
            LocateDrawer.PlacementUpdated += OnLocatePlacementUpdated;

            _host.ReadyReceived += OnHostReady;
            _host.InitializedReceived += OnHostInitialized;
            _host.TilesStatusReceived += OnHostTilesStatus;
            _host.InteractionModeChangedReceived += OnHostInteractionModeChanged;
            _host.ModelMovedReceived += OnHostModelMoved;
            _host.LotBoundaryDrawnReceived += OnHostLotBoundaryDrawn;
            _host.StreetGradePickedReceived += OnHostStreetGradePicked;
            _host.CameraChangedReceived += OnHostCameraChanged;
            _host.ErrorReceived += OnHostError;
            _host.LogReceived += OnHostLog;
            _host.ProcessFailed += OnHostProcessFailed;
        }

        public ObservableCollection<TilesViewerViewOption> EligibleViews { get; }
        public LocateDrawerViewModel LocateDrawer { get; }
        public ViewsDrawerViewModel ViewsDrawer { get; }
        public ExportDrawerViewModel ExportDrawer { get; }

        public TilesViewerInspectorTab ActiveInspectorTab
        {
            get => _activeInspectorTab;
            set
            {
                if (SetProperty(ref _activeInspectorTab, value))
                {
                    OnPropertyChanged(nameof(IsLocateTabActive));
                    OnPropertyChanged(nameof(IsViewsTabActive));
                    OnPropertyChanged(nameof(IsExportTabActive));
                }
            }
        }

        public bool IsLocateTabActive => ActiveInspectorTab == TilesViewerInspectorTab.Locate;
        public bool IsViewsTabActive => ActiveInspectorTab == TilesViewerInspectorTab.Views;
        public bool IsExportTabActive => ActiveInspectorTab == TilesViewerInspectorTab.Export;

        public ICommand FlyToModelCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand RetryViewerCommand { get; }

        public event Action<bool>? PinAboveRevitChanged;

        public string DocumentTitle
        {
            get => _documentTitle;
            private set => SetProperty(ref _documentTitle, value);
        }

        public TilesViewerViewOption? SelectedView
        {
            get => _selectedView;
            set
            {
                TilesViewerViewOption? previous = _selectedView;
                if (SetProperty(ref _selectedView, value))
                {
                    ViewsDrawer.SyncSelectedView(value);
                    ExportDrawer.SyncActiveView(value?.UniqueId);
                    UpdateStaleGeometryIndicator();
                    if (!_suppressSelectionExport)
                    {
                        _previousSelectedView = previous;
                        if (value != null)
                        {
                            bool needsGeometryExport = AutoSyncViewGeometry &&
                                !string.Equals(value.UniqueId, LoadedGeometryViewUniqueId, StringComparison.Ordinal);
                            if (needsGeometryExport)
                            {
                                ExportAndLoadView(value);
                            }
                            else
                            {
                                ReadCameraSnapshotForView(value);
                            }
                        }
                        else
                        {
                            StatusMessage = "Select a 3D View to load";
                        }
                    }
                }
            }
        }

        public bool AutoSyncViewGeometry
        {
            get => _autoSyncViewGeometry;
            set
            {
                if (SetProperty(ref _autoSyncViewGeometry, value))
                {
                    ViewsDrawer.SyncAutoSyncViewGeometry(value);
                    if (value &&
                        !_disposed &&
                        SelectedView != null &&
                        !string.Equals(SelectedView.UniqueId, LoadedGeometryViewUniqueId, StringComparison.Ordinal))
                    {
                        _previousSelectedView = SelectedView;
                        ExportAndLoadView(SelectedView, syncCamera: false);
                    }
                }
            }
        }

        public string LoadedGeometryViewUniqueId => _lastLoadedView?.UniqueId ?? string.Empty;
        public string LoadedGeometryViewName => _lastLoadedView?.Name ?? string.Empty;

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

        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetProperty(ref _statusMessage, value);
        }

        public string DiagnosticMessage
        {
            get => _diagnosticMessage;
            private set
            {
                if (SetProperty(ref _diagnosticMessage, value))
                {
                    OnPropertyChanged(nameof(HasDiagnostic));
                }
            }
        }

        public bool HasDiagnostic => !string.IsNullOrEmpty(DiagnosticMessage);

        public bool CanRetryViewer => _pendingRecoveryAction != ViewerRecoveryAction.None;

        public string LastLogMessage
        {
            get => _lastLogMessage;
            private set => SetProperty(ref _lastLogMessage, value);
        }

        public string UnsavedLocationBannerMessage
        {
            get => _unsavedLocationBannerMessage;
            private set
            {
                if (SetProperty(ref _unsavedLocationBannerMessage, value))
                {
                    OnPropertyChanged(nameof(HasUnsavedLocationBanner));
                }
            }
        }

        public bool HasUnsavedLocationBanner => !string.IsNullOrEmpty(UnsavedLocationBannerMessage);

        public string DefaultPreviewBannerMessage
        {
            get => _defaultPreviewBannerMessage;
            private set
            {
                if (SetProperty(ref _defaultPreviewBannerMessage, value))
                {
                    OnPropertyChanged(nameof(HasDefaultPreviewBanner));
                }
            }
        }

        public bool HasDefaultPreviewBanner => !string.IsNullOrEmpty(DefaultPreviewBannerMessage);
        public bool IsExporting
        {
            get => _isExporting;
            private set
            {
                if (SetProperty(ref _isExporting, value))
                {
                    UpdateSharedRevitBusy();
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsRevitBusy
        {
            get => _isRevitBusy;
            private set
            {
                if (SetProperty(ref _isRevitBusy, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool HasLoadedModel
        {
            get => _hasLoadedModel;
            private set
            {
                if (SetProperty(ref _hasLoadedModel, value))
                {
                    UpdateExportDrawerPreconditions();
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsModelDirty
        {
            get => _isModelDirty;
            private set => SetProperty(ref _isModelDirty, value);
        }

        public bool PinAboveRevit
        {
            get => _pinAboveRevit;
            set
            {
                if (SetProperty(ref _pinAboveRevit, value))
                {
                    PinAboveRevitChanged?.Invoke(value);
                }
            }
        }

        public async void InitializeSession()
        {
            try
            {
                _host.Start();

                RevitDispatchOutcome<TilesViewerDocumentContext> outcome = await _dispatcher.DispatchAsync<object?, TilesViewerDocumentContext>(
                    null,
                    (adapter, _, __, ___) => adapter.HarvestViewerContext(),
                    RevitDispatchMode.CoalesceLatest);

                if (_disposed)
                {
                    return;
                }

                if (!outcome.IsSuccess || outcome.Value == null)
                {
                    DiagnosticMessage = Scrub(outcome.ErrorMessage ?? "Unable to read Revit document context.");
                    StatusMessage = "Failed to load Revit context.";
                    return;
                }

                ApplyHarvestedContext(outcome.Value);
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    DiagnosticMessage = Scrub(ex.Message);
                    StatusMessage = "Failed to load Revit context.";
                }
            }
        }

        public void NotifyDocumentChanged()
        {
            if (_disposed || !HasLoadedModel)
            {
                return;
            }

            _dirtyDebounceTimer?.Dispose();
            _dirtyDebounceTimer = _scheduleDebounce(DirtyDebounceDelay, () =>
            {
                if (!_disposed)
                {
                    MarkDocumentDirty();
                }
            });
        }

        public void MarkDocumentDirty()
        {
            if (!_disposed && HasLoadedModel)
            {
                IsModelDirty = true;
            }
        }

        public void RefreshSelectedView()
        {
            if (SelectedView != null)
            {
                _previousSelectedView = SelectedView;
                ExportAndLoadView(SelectedView, syncCamera: false);
            }
        }

        public void FlyToModel()
        {
            if (HasLoadedModel && _isInitialized)
            {
                _host.SendFlyToModel();
            }
        }

        /// <summary>
        /// Explicitly saves pending <see cref="ViewCameraSidecar"/> drafts to project-only <c>SyntheticCameraStorage</c>
        /// through the single <c>PinnedDocument</c> dispatcher (<see cref="RevitDispatchMode.RejectIfBusy"/>) without
        /// modifying native Revit <c>View3D</c> orientations.
        /// </summary>
        public Task<bool> SaveViewSettingsAsync()
        {
            if (_disposed ||
                ViewsDrawer.IsReadOnlySchema ||
                !ViewsDrawer.HasUnsavedSidecarChanges)
            {
                return Task.FromResult(false);
            }

            return SaveSidecarStoreAsync(ViewsDrawer.BuildSidecarStoreForSave(), markFramingSaved: false);
        }

        private Task<bool> SaveMergedSidecarsAsync()
        {
            if (_disposed || !HasWritableDirtyViewsOrExport())
            {
                return Task.FromResult(false);
            }

            return SaveSidecarStoreAsync(BuildMergedSidecarStoreForSave(), markFramingSaved: true);
        }

        private async Task<bool> SaveSidecarStoreAsync(ViewCameraSidecarStore storeToSave, bool markFramingSaved)
        {
            if (IsRevitBusy)
            {
                ViewsDrawer.SetErrorBanner("Revit is busy; unable to save view settings right now.");
                StatusMessage = "Revit is busy; try Save View Settings again.";
                return false;
            }

            ViewsDrawer.SetErrorBanner(string.Empty);
            ViewsDrawer.SetLocalOperationBusy(true);
            try
            {
                StatusMessage = "Saving view settings...";
                RevitDispatchOutcome<CameraSidecarSaveOutcome> dispatchOutcome =
                    await _dispatcher.DispatchAsync<ViewCameraSidecarStore, CameraSidecarSaveOutcome>(
                        storeToSave,
                        (adapter, store, _, __) => adapter.SaveViewSidecars(store),
                        RevitDispatchMode.RejectIfBusy);

                if (_disposed)
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value == null)
                {
                    string reason = dispatchOutcome.Status == DispatchStatus.BusyRejected
                        ? "Revit is busy; try Save View Settings again."
                        : (dispatchOutcome.ErrorMessage ?? FormatDispatchRejectionStatus(dispatchOutcome.Status));
                    string scrubbed = Scrub(reason);
                    ViewsDrawer.SetErrorBanner(scrubbed);
                    StatusMessage = "Failed to save view settings.";
                    return false;
                }

                CameraSidecarSaveOutcome saveOutcome = dispatchOutcome.Value;
                if (saveOutcome.IsReadOnlySchema)
                {
                    int version = Math.Max(saveOutcome.StoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1);
                    ViewsDrawer.SetReadOnlySchemaState(true, version, Scrub(saveOutcome.ErrorMessage));
                    ExportDrawer.SetReadOnlySchema(true);
                    StatusMessage = "Camera sidecars are read-only (newer schema).";
                    return false;
                }

                if (!saveOutcome.Succeeded)
                {
                    string scrubbed = Scrub(saveOutcome.ErrorMessage ?? "Failed to save view settings.");
                    ViewsDrawer.SetErrorBanner(scrubbed);
                    StatusMessage = "Failed to save view settings.";
                    return false;
                }

                storeToSave.PruneOrphans(EligibleViews.Select(v => v.UniqueId));
                ViewsDrawer.MarkSidecarsSaved(storeToSave);
                if (markFramingSaved)
                {
                    ExportDrawer.MarkFramingSaved(storeToSave);
                }

                StatusMessage = "Saved view settings.";
                return true;
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    ViewsDrawer.SetErrorBanner(Scrub(ex.Message));
                    StatusMessage = "Failed to save view settings.";
                }

                return false;
            }
            finally
            {
                ViewsDrawer.SetLocalOperationBusy(false);
            }
        }

        /// <summary>
        /// Commits only the active view's export framing (<c>Extensions["tilesViewer"]</c>) onto the saved
        /// sidecar baseline without committing unrelated uncommitted <see cref="ViewsDrawer"/> camera/sun edits.
        /// </summary>
        public async Task<bool> SaveFramingToViewAsync()
        {
            if (_disposed ||
                SelectedView == null ||
                ViewsDrawer.IsReadOnlySchema ||
                ExportDrawer.IsReadOnlySchema ||
                !ExportDrawer.HasActiveViewFramingChanges)
            {
                return false;
            }

            if (IsRevitBusy)
            {
                ExportDrawer.SetExportError("Revit is busy; unable to save framing right now.");
                StatusMessage = "Revit is busy; try Save Framing to View again.";
                return false;
            }

            string viewId = SelectedView.UniqueId;
            string viewName = SelectedView.Name;
            TilesViewerExportFraming framing = ExportDrawer.BuildCurrentFraming();
            string framingJson = TilesViewerExportFramingSerializer.Serialize(framing);
            ViewCameraSidecarStore storeToSave = ViewsDrawer.BuildBaselineSidecarStoreWithExtension(
                viewId,
                ViewsDrawerViewModel.TilesViewerExtensionKey,
                framingJson);

            ExportDrawer.ClearMessages();
            ViewsDrawer.SetLocalOperationBusy(true);
            try
            {
                StatusMessage = $"Saving framing to '{viewName}'...";
                RevitDispatchOutcome<CameraSidecarSaveOutcome> dispatchOutcome =
                    await _dispatcher.DispatchAsync<ViewCameraSidecarStore, CameraSidecarSaveOutcome>(
                        storeToSave,
                        (adapter, store, _, __) => adapter.SaveViewSidecars(store),
                        RevitDispatchMode.RejectIfBusy);

                if (_disposed)
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value == null)
                {
                    string reason = dispatchOutcome.Status == DispatchStatus.BusyRejected
                        ? "Revit is busy; try Save Framing to View again."
                        : (dispatchOutcome.ErrorMessage ?? FormatDispatchRejectionStatus(dispatchOutcome.Status));
                    ExportDrawer.SetExportError(Scrub(reason));
                    StatusMessage = "Failed to save export framing.";
                    return false;
                }

                CameraSidecarSaveOutcome saveOutcome = dispatchOutcome.Value;
                if (saveOutcome.IsReadOnlySchema)
                {
                    int version = Math.Max(saveOutcome.StoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1);
                    ViewsDrawer.SetReadOnlySchemaState(true, version, Scrub(saveOutcome.ErrorMessage));
                    ExportDrawer.SetReadOnlySchema(true);
                    StatusMessage = "Camera sidecars are read-only (newer schema).";
                    return false;
                }

                if (!saveOutcome.Succeeded)
                {
                    ExportDrawer.SetExportError(Scrub(saveOutcome.ErrorMessage ?? "Failed to save export framing."));
                    StatusMessage = "Failed to save export framing.";
                    return false;
                }

                ViewsDrawer.MarkViewBaselineExtensionSaved(viewId, ViewsDrawerViewModel.TilesViewerExtensionKey, framingJson);
                ExportDrawer.MarkViewFramingSaved(viewId, framing);
                ExportDrawer.SetExportStatus($"Saved framing to view '{viewName}'.");
                StatusMessage = $"Saved export framing to '{viewName}'.";
                return true;
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    ExportDrawer.SetExportError(Scrub(ex.Message));
                    StatusMessage = "Failed to save export framing.";
                }

                return false;
            }
            finally
            {
                ViewsDrawer.SetLocalOperationBusy(false);
            }
        }

        /// <summary>
        /// Reverts only the active view's export framing to its saved baseline and updates Safe Frame.
        /// </summary>
        public void ResetFramingToView()
        {
            if (_disposed || !ExportDrawer.CanResetFramingToView)
            {
                return;
            }

            ExportDrawer.ResetActiveViewFramingToBaseline();
            if (SelectedView != null)
            {
                ExportDrawer.SetExportStatus($"Reset framing to view '{SelectedView.Name}'.");
            }
        }

        /// <summary>
        /// Captures the live CesiumJS viewer camera via <c>requestCameraState</c> and writes the orthonormal
        /// pose, FOV/orthographic width, and view sidecar back to the selected compatible writable Revit <c>View3D</c>
        /// under a <see cref="ViewsDrawer"/> local-busy lock and <see cref="RevitDispatchMode.RejectIfBusy"/>.
        /// </summary>
        public async Task<bool> UpdateRevitViewAsync()
        {
            if (_disposed || SelectedView == null || !ViewsDrawer.CanUpdateRevitView || IsRevitBusy)
            {
                return false;
            }

            if (!_isInitialized)
            {
                ViewsDrawer.SetErrorBanner("3D Tiles Viewer is not initialized yet. Wait for the viewer to finish loading and try again.");
                StatusMessage = "Viewer not ready.";
                return false;
            }

            GeolocationFrame? liveFrame = LocateDrawer.BuildCurrentPlacement().ResolvedFrame;
            if (liveFrame == null)
            {
                string message = "Geolocation frame is unavailable for camera write-back.";
                ViewsDrawer.SetErrorBanner(message);
                DiagnosticMessage = message;
                StatusMessage = "Geolocation required.";
                return false;
            }

            string capturedViewUniqueId = SelectedView.UniqueId;
            string capturedViewName = SelectedView.Name;
            ViewsDrawer.SetErrorBanner(string.Empty);
            ViewsDrawer.SetLocalOperationBusy(true);

            try
            {
                StatusMessage = $"Capturing camera from viewer for '{capturedViewName}'...";
                CameraStatePayload? cameraState;
                try
                {
                    cameraState = await _host.RequestCameraStateAsync(CancellationToken.None);
                }
                catch (OperationCanceledException)
                {
                    if (!_disposed)
                    {
                        ViewsDrawer.SetErrorBanner("Camera capture was cancelled or timed out before the viewer responded. Try Update Revit View again.");
                        StatusMessage = "Camera capture cancelled.";
                    }

                    return false;
                }

                if (_disposed)
                {
                    return false;
                }

                // Post-await invariance guards: viewer must still be initialized and SelectedView unchanged.
                if (!_isInitialized)
                {
                    ViewsDrawer.SetErrorBanner("3D Tiles Viewer reloaded or became unavailable during camera capture. Try Update Revit View again.");
                    StatusMessage = "Viewer interrupted.";
                    return false;
                }

                if (SelectedView == null ||
                    !string.Equals(SelectedView.UniqueId, capturedViewUniqueId, StringComparison.Ordinal))
                {
                    ViewsDrawer.SetErrorBanner("Active 3D view changed during camera capture; Update Revit View was cancelled.");
                    StatusMessage = "Update cancelled (view changed).";
                    return false;
                }

                if (cameraState == null || cameraState.Pose == null)
                {
                    ViewsDrawer.SetErrorBanner("Unable to capture live camera state from the 3D Tiles Viewer.");
                    StatusMessage = "Camera capture failed.";
                    return false;
                }

                CameraProjectionMode effectiveProjection = ParseProjectionFromIpc(
                    cameraState.Projection,
                    ViewsDrawer.EffectiveProjection);

                if (ViewsDrawer.TryGetViewWriteability(
                    capturedViewUniqueId,
                    out bool isPerspective,
                    out bool isLocked,
                    out bool canSaveOrientation))
                {
                    if (isLocked ||
                        !canSaveOrientation ||
                        !CameraFovMath.IsProjectionCompatibleWithView(isPerspective, effectiveProjection))
                    {
                        ViewsDrawer.SetErrorBanner(ViewsDrawer.UpdateRevitViewToolTip);
                        StatusMessage = "View cannot be updated.";
                        return false;
                    }
                }

                CameraPoseEnu capturedPose = CameraFovMath.BuildPoseFromRevitOrientation(
                    positionEnu: new EnuPointMeters(
                        cameraState.Pose.PositionEnu.East,
                        cameraState.Pose.PositionEnu.North,
                        cameraState.Pose.PositionEnu.Up),
                    forwardEnu: new EnuDirection(
                        cameraState.Pose.ForwardEnu.East,
                        cameraState.Pose.ForwardEnu.North,
                        cameraState.Pose.ForwardEnu.Up),
                    upEnu: new EnuDirection(
                        cameraState.Pose.UpEnu.East,
                        cameraState.Pose.UpEnu.North,
                        cameraState.Pose.UpEnu.Up),
                    orthographicWidthMeters: cameraState.OrthoWidthMeters,
                    verticalShiftRad: effectiveProjection == CameraProjectionMode.TwoPoint
                        ? cameraState.VerticalShiftRad
                        : 0.0);

                ViewCameraSidecar sidecarToSave = ViewsDrawer.BuildEffectiveSidecarForView(
                    capturedViewUniqueId,
                    effectiveProjection,
                    cameraState.VerticalShiftRad);
                TilesViewerExportFraming? framingToSave = ExportDrawer.HasActiveViewFramingChanges
                    ? ExportDrawer.BuildCurrentFraming()
                    : null;
                if (framingToSave != null)
                {
                    sidecarToSave.Extensions[ViewsDrawerViewModel.TilesViewerExtensionKey] =
                        TilesViewerExportFramingSerializer.Serialize(framingToSave);
                    sidecarToSave.Normalize();
                }

                double? originalRevitPitchRad = ViewsDrawer.GetCachedSnapshotPitchRad(capturedViewUniqueId);
                GeolocationFrame effectiveFrame = LocateDrawer.BuildCurrentPlacement().ResolvedFrame ?? liveFrame;

                var request = new UpdateRevitViewRequest
                {
                    ViewUniqueId = capturedViewUniqueId,
                    PoseEnu = capturedPose,
                    HfovDegrees = cameraState.HfovDeg,
                    VfovDegrees = cameraState.VfovDeg,
                    SyncRevitVfov = sidecarToSave.SyncRevitVfov,
                    EffectiveProjection = effectiveProjection,
                    VerticalShiftRad = effectiveProjection == CameraProjectionMode.TwoPoint
                        ? CameraFovMath.ClampVerticalShiftRad(cameraState.VerticalShiftRad)
                        : 0.0,
                    OrthoWidthMeters = CameraFovMath.ClampOrthoWidthMeters(cameraState.OrthoWidthMeters),
                    OriginalRevitPitchRad = originalRevitPitchRad,
                    ViewSidecarToSave = sidecarToSave
                };

                StatusMessage = $"Updating Revit view '{capturedViewName}'...";
                RevitDispatchOutcome<(CameraWriteOutcome WriteOutcome, CameraSnapshotOutcome? RefreshedSnapshot)> dispatchOutcome =
                    await _dispatcher.DispatchAsync<
                        (UpdateRevitViewRequest Request, GeolocationFrame Frame),
                        (CameraWriteOutcome WriteOutcome, CameraSnapshotOutcome? RefreshedSnapshot)>(
                        (request, effectiveFrame),
                        (adapter, input, _, __) =>
                        {
                            CameraWriteOutcome write = adapter.UpdateRevitView(input.Request, input.Frame);
                            CameraSnapshotOutcome? refreshed = write.Succeeded
                                ? adapter.ReadViewCameraSnapshot(input.Request.ViewUniqueId, input.Frame)
                                : null;
                            return (write, refreshed);
                        },
                        RevitDispatchMode.RejectIfBusy);

                if (_disposed)
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value.WriteOutcome == null)
                {
                    string reason = dispatchOutcome.Status == DispatchStatus.BusyRejected
                        ? "Revit is busy; try Update Revit View again."
                        : (dispatchOutcome.ErrorMessage ?? FormatDispatchRejectionStatus(dispatchOutcome.Status));
                    ViewsDrawer.SetErrorBanner(Scrub(reason));
                    StatusMessage = "Failed to update Revit view.";
                    return false;
                }

                CameraWriteOutcome writeOutcome = dispatchOutcome.Value.WriteOutcome;
                if (!writeOutcome.Succeeded)
                {
                    ViewsDrawer.SetErrorBanner(Scrub(writeOutcome.ErrorMessage ?? $"Failed to update Revit view '{capturedViewName}'."));
                    StatusMessage = "Failed to update Revit view.";
                    return false;
                }

                ViewsDrawer.ClearCameraPoseDrift();

                if (writeOutcome.SidecarSkippedReadOnlySchema)
                {
                    int version = Math.Max(writeOutcome.StoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1);
                    ViewsDrawer.SetReadOnlySchemaState(true, version, Scrub(writeOutcome.WarningMessage));
                    ExportDrawer.SetReadOnlySchema(true);
                    StatusMessage = $"Updated Revit view '{writeOutcome.ViewName}' (sidecar skipped: schema v{version}).";
                }
                else
                {
                    ViewsDrawer.MarkViewSidecarSaved(capturedViewUniqueId, sidecarToSave);
                    if (framingToSave != null)
                    {
                        ExportDrawer.MarkViewFramingSaved(capturedViewUniqueId, framingToSave);
                    }
                    StatusMessage = $"Updated Revit view '{writeOutcome.ViewName}'.";
                }

                CameraSnapshotOutcome? refreshedSnapshot = dispatchOutcome.Value.RefreshedSnapshot;
                if (refreshedSnapshot != null &&
                    refreshedSnapshot.Succeeded &&
                    refreshedSnapshot.Snapshot != null)
                {
                    ViewsDrawer.UpdateSnapshotBaseline(refreshedSnapshot.Snapshot);
                }

                return true;
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    ViewsDrawer.SetErrorBanner(Scrub(ex.Message));
                    StatusMessage = "Failed to update Revit view.";
                }

                return false;
            }
            finally
            {
                ViewsDrawer.SetLocalOperationBusy(false);
            }
        }

        /// <summary>
        /// Prompts for a collision-free view name, captures the live CesiumJS viewer camera via
        /// <c>requestCameraState</c>, creates a new Perspective or Isometric Revit <c>View3D</c> copying any
        /// active <c>SectionBox</c> and cloned sidecar under a <see cref="ViewsDrawer"/> local-busy lock,
        /// refreshes <see cref="EligibleViews"/>, switches selection to the new view, and updates
        /// <see cref="LoadedGeometryViewUniqueId"/> deterministically per <see cref="AutoSyncViewGeometry"/>.
        /// </summary>
        public async Task<bool> SaveAsNewViewAsync()
        {
            if (_disposed || SelectedView == null || !ViewsDrawer.CanSaveAsNewView || IsRevitBusy)
            {
                return false;
            }

            if (!_isInitialized)
            {
                ViewsDrawer.SetErrorBanner("3D Tiles Viewer is not initialized yet. Wait for the viewer to finish loading and try again.");
                StatusMessage = "Viewer not ready.";
                return false;
            }

            GeolocationFrame? liveFrame = LocateDrawer.BuildCurrentPlacement().ResolvedFrame;
            if (liveFrame == null)
            {
                string message = "Geolocation frame is unavailable for saving a new 3D view.";
                ViewsDrawer.SetErrorBanner(message);
                DiagnosticMessage = message;
                StatusMessage = "Geolocation required.";
                return false;
            }

            if (_textInputPromptService == null)
            {
                ViewsDrawer.SetErrorBanner("Unable to prompt for a new 3D view name.");
                StatusMessage = "Prompt unavailable.";
                return false;
            }

            string capturedViewUniqueId = SelectedView.UniqueId;
            string capturedViewName = SelectedView.Name;
            List<string> existingNames = EligibleViews.Select(v => v.Name).ToList();
            string suggestedName = RevitViewNameHelper.SuggestCopyName(capturedViewName, existingNames);

            string? promptedName = _textInputPromptService.PromptText(
                title: "Save As New View3D",
                promptMessage: $"Enter a name for the new Revit 3D view (copying from '{capturedViewName}'):",
                initialValue: suggestedName,
                validator: candidate => RevitViewNameHelper.ValidateNewViewName(candidate, existingNames));

            if (promptedName == null)
            {
                // User dismissed/cancelled the dialog cleanly.
                return false;
            }

            string? validationError = RevitViewNameHelper.ValidateNewViewName(promptedName, existingNames);
            if (validationError != null)
            {
                ViewsDrawer.SetErrorBanner(validationError);
                StatusMessage = "Invalid view name.";
                return false;
            }

            if (_disposed ||
                !_isInitialized ||
                SelectedView == null ||
                !string.Equals(SelectedView.UniqueId, capturedViewUniqueId, StringComparison.Ordinal))
            {
                return false;
            }

            string newViewName = promptedName.Trim();
            ViewsDrawer.SetErrorBanner(string.Empty);
            ViewsDrawer.SetLocalOperationBusy(true);

            TilesViewerViewOption? createdViewOption = null;
            RevitCameraSnapshot? createdViewSnapshot = null;
            bool sidecarSkippedReadOnlySchema = false;
            int readOnlySchemaVersion = 0;
            string? readOnlySchemaWarning = null;

            try
            {
                StatusMessage = $"Capturing camera from viewer for '{newViewName}'...";
                CameraStatePayload? cameraState;
                try
                {
                    cameraState = await _host.RequestCameraStateAsync(CancellationToken.None);
                }
                catch (OperationCanceledException)
                {
                    if (!_disposed)
                    {
                        ViewsDrawer.SetErrorBanner("Camera capture was cancelled or timed out before the viewer responded. Try Save As New View3D again.");
                        StatusMessage = "Camera capture cancelled.";
                    }

                    return false;
                }

                if (_disposed)
                {
                    return false;
                }

                // Post-await invariance guards: viewer must still be initialized and SelectedView unchanged.
                if (!_isInitialized)
                {
                    ViewsDrawer.SetErrorBanner("3D Tiles Viewer reloaded or became unavailable during camera capture. Try Save As New View3D again.");
                    StatusMessage = "Viewer interrupted.";
                    return false;
                }

                if (SelectedView == null ||
                    !string.Equals(SelectedView.UniqueId, capturedViewUniqueId, StringComparison.Ordinal))
                {
                    ViewsDrawer.SetErrorBanner("Active 3D view changed during camera capture; Save As New View3D was cancelled.");
                    StatusMessage = "Save As cancelled (view changed).";
                    return false;
                }

                if (cameraState == null || cameraState.Pose == null)
                {
                    ViewsDrawer.SetErrorBanner("Unable to capture live camera state from the 3D Tiles Viewer.");
                    StatusMessage = "Camera capture failed.";
                    return false;
                }

                CameraProjectionMode effectiveProjection = ParseProjectionFromIpc(
                    cameraState.Projection,
                    ViewsDrawer.EffectiveProjection);

                CameraPoseEnu capturedPose = CameraFovMath.BuildPoseFromRevitOrientation(
                    positionEnu: new EnuPointMeters(
                        cameraState.Pose.PositionEnu.East,
                        cameraState.Pose.PositionEnu.North,
                        cameraState.Pose.PositionEnu.Up),
                    forwardEnu: new EnuDirection(
                        cameraState.Pose.ForwardEnu.East,
                        cameraState.Pose.ForwardEnu.North,
                        cameraState.Pose.ForwardEnu.Up),
                    upEnu: new EnuDirection(
                        cameraState.Pose.UpEnu.East,
                        cameraState.Pose.UpEnu.North,
                        cameraState.Pose.UpEnu.Up),
                    orthographicWidthMeters: cameraState.OrthoWidthMeters,
                    verticalShiftRad: effectiveProjection == CameraProjectionMode.TwoPoint
                        ? cameraState.VerticalShiftRad
                        : 0.0);

                ViewCameraSidecar clonedSidecar = ViewsDrawer.BuildClonedSidecarForNewView(
                    capturedViewUniqueId,
                    effectiveProjection,
                    cameraState.VerticalShiftRad);
                TilesViewerExportFraming? framingToClone = ExportDrawer.HasActiveViewFramingChanges
                    ? ExportDrawer.BuildCurrentFraming()
                    : null;
                if (framingToClone != null)
                {
                    clonedSidecar.Extensions[ViewsDrawerViewModel.TilesViewerExtensionKey] =
                        TilesViewerExportFramingSerializer.Serialize(framingToClone);
                    clonedSidecar.Normalize();
                }

                double? uneditedOriginalPitchRad = ViewsDrawer.GetCachedSnapshotPitchRad(capturedViewUniqueId);
                GeolocationFrame effectiveFrame = LocateDrawer.BuildCurrentPlacement().ResolvedFrame ?? liveFrame;

                var request = new SaveAsNewViewRequest
                {
                    SourceViewUniqueId = capturedViewUniqueId,
                    NewViewName = newViewName,
                    PoseEnu = capturedPose,
                    HfovDegrees = cameraState.HfovDeg,
                    VfovDegrees = cameraState.VfovDeg,
                    SyncRevitVfov = clonedSidecar.SyncRevitVfov,
                    EffectiveProjection = effectiveProjection,
                    VerticalShiftRad = effectiveProjection == CameraProjectionMode.TwoPoint
                        ? CameraFovMath.ClampVerticalShiftRad(cameraState.VerticalShiftRad)
                        : 0.0,
                    OrthoWidthMeters = CameraFovMath.ClampOrthoWidthMeters(cameraState.OrthoWidthMeters),
                    UneditedOriginalPitchRad = uneditedOriginalPitchRad,
                    ViewSidecarToSave = clonedSidecar
                };

                StatusMessage = $"Creating Revit 3D view '{newViewName}'...";
                RevitDispatchOutcome<(CameraWriteOutcome WriteOutcome, TilesViewerDocumentContext? RefreshedContext, CameraSnapshotOutcome? NewViewSnapshot)> dispatchOutcome =
                    await _dispatcher.DispatchAsync<
                        (SaveAsNewViewRequest Request, GeolocationFrame Frame),
                        (CameraWriteOutcome WriteOutcome, TilesViewerDocumentContext? RefreshedContext, CameraSnapshotOutcome? NewViewSnapshot)>(
                        (request, effectiveFrame),
                        (adapter, input, _, __) =>
                        {
                            CameraWriteOutcome write = adapter.SaveAsNewView3D(input.Request, input.Frame);
                            if (!write.Succeeded || string.IsNullOrWhiteSpace(write.ViewUniqueId))
                            {
                                return (write, (TilesViewerDocumentContext?)null, (CameraSnapshotOutcome?)null);
                            }

                            TilesViewerDocumentContext refreshedCtx = adapter.HarvestViewerContext();
                            CameraSnapshotOutcome refreshedSnap = adapter.ReadViewCameraSnapshot(write.ViewUniqueId, input.Frame);
                            return (write, refreshedCtx, refreshedSnap);
                        },
                        RevitDispatchMode.RejectIfBusy);

                if (_disposed)
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value.WriteOutcome == null)
                {
                    string reason = dispatchOutcome.Status == DispatchStatus.BusyRejected
                        ? "Revit is busy; try Save As New View3D again."
                        : (dispatchOutcome.ErrorMessage ?? FormatDispatchRejectionStatus(dispatchOutcome.Status));
                    ViewsDrawer.SetErrorBanner(Scrub(reason));
                    StatusMessage = "Failed to create new Revit view.";
                    return false;
                }

                CameraWriteOutcome writeOutcome = dispatchOutcome.Value.WriteOutcome;
                if (!writeOutcome.Succeeded || string.IsNullOrWhiteSpace(writeOutcome.ViewUniqueId))
                {
                    ViewsDrawer.SetErrorBanner(Scrub(writeOutcome.ErrorMessage ?? $"Failed to create Revit view '{newViewName}'."));
                    StatusMessage = "Failed to create new Revit view.";
                    return false;
                }

                TilesViewerDocumentContext? refreshedContext = dispatchOutcome.Value.RefreshedContext;
                List<TilesViewerViewOption> nextEligibleViews = refreshedContext?.EligibleViews != null
                    ? refreshedContext.EligibleViews.ToList()
                    : EligibleViews.ToList();

                createdViewOption = nextEligibleViews.FirstOrDefault(
                    v => string.Equals(v.UniqueId, writeOutcome.ViewUniqueId, StringComparison.Ordinal));
                if (createdViewOption == null)
                {
                    createdViewOption = new TilesViewerViewOption(
                        uniqueId: writeOutcome.ViewUniqueId,
                        name: string.IsNullOrWhiteSpace(writeOutcome.ViewName) ? newViewName : writeOutcome.ViewName,
                        isDefault3D: false,
                        isPerspective: writeOutcome.IsPerspective,
                        isActive: true);
                    nextEligibleViews.Add(createdViewOption);
                    nextEligibleViews.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                }

                if (refreshedContext != null)
                {
                    ViewsDrawer.ApplyContext(refreshedContext);
                    ExportDrawer.ApplyCameraContext(refreshedContext.CameraContext);
                }

                ViewsDrawer.ClearCameraPoseDrift();

                if (writeOutcome.SidecarSkippedReadOnlySchema)
                {
                    sidecarSkippedReadOnlySchema = true;
                    readOnlySchemaVersion = Math.Max(writeOutcome.StoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1);
                    readOnlySchemaWarning = Scrub(writeOutcome.WarningMessage);
                    ViewsDrawer.SetReadOnlySchemaState(true, readOnlySchemaVersion, readOnlySchemaWarning);
                    ExportDrawer.SetReadOnlySchema(true);
                }
                else
                {
                    ViewsDrawer.MarkViewSidecarSaved(writeOutcome.ViewUniqueId, clonedSidecar);
                    if (clonedSidecar.Extensions.TryGetValue(ViewsDrawerViewModel.TilesViewerExtensionKey, out string? clonedFramingJson) &&
                        TilesViewerExportFramingSerializer.TryDeserialize(clonedFramingJson, out TilesViewerExportFraming? clonedFraming, out _) &&
                        clonedFraming != null)
                    {
                        ExportDrawer.MarkViewFramingSaved(writeOutcome.ViewUniqueId, clonedFraming);
                    }
                }

                CameraSnapshotOutcome? newViewSnapshot = dispatchOutcome.Value.NewViewSnapshot;
                if (newViewSnapshot != null &&
                    newViewSnapshot.Succeeded &&
                    newViewSnapshot.Snapshot != null)
                {
                    createdViewSnapshot = newViewSnapshot.Snapshot;
                    ViewsDrawer.UpdateSnapshotBaseline(createdViewSnapshot);
                }

                ReplaceEligibleViews(
                    nextEligibleViews,
                    view => string.Equals(view.UniqueId, createdViewOption.UniqueId, StringComparison.Ordinal));
                ViewsDrawer.SyncSelectedView(createdViewOption);
                ExportDrawer.SyncActiveView(createdViewOption.UniqueId);
                UpdateStaleGeometryIndicator();

                StatusMessage = sidecarSkippedReadOnlySchema
                    ? $"Created Revit view '{createdViewOption.Name}' (sidecar skipped: schema v{readOnlySchemaVersion})."
                    : $"Created Revit view '{createdViewOption.Name}'.";
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    ViewsDrawer.SetErrorBanner(Scrub(ex.Message));
                    StatusMessage = "Failed to create new Revit view.";
                }

                return false;
            }
            finally
            {
                ViewsDrawer.SetLocalOperationBusy(false);
            }

            if (createdViewOption != null && !_disposed && AutoSyncViewGeometry)
            {
                await ExportAndLoadViewAsync(createdViewOption);
                if (sidecarSkippedReadOnlySchema && !_disposed)
                {
                    ViewsDrawer.SetReadOnlySchemaState(true, readOnlySchemaVersion, readOnlySchemaWarning);
                }
            }
            else if (createdViewOption != null && !_disposed && createdViewSnapshot != null)
            {
                SetCameraPayload cameraPayload = ViewsDrawer.ApplyCameraSnapshot(createdViewSnapshot, preservePosition: true);
                SendCameraFromViewsDrawer(cameraPayload);

                SetSunPayload? sunPayload = ViewsDrawer.BuildCurrentSetSunPayload();
                if (sunPayload != null)
                {
                    SendSunFromViewsDrawer(sunPayload);
                }
            }

            return true;
        }

        private static CameraProjectionMode ParseProjectionFromIpc(string? ipcProjection, CameraProjectionMode fallback)
        {
            if (string.Equals(ipcProjection, ViewerCameraProjections.TwoPoint, StringComparison.OrdinalIgnoreCase))
            {
                return CameraProjectionMode.TwoPoint;
            }

            if (string.Equals(ipcProjection, ViewerCameraProjections.Orthographic, StringComparison.OrdinalIgnoreCase))
            {
                return CameraProjectionMode.Orthographic;
            }

            if (string.Equals(ipcProjection, ViewerCameraProjections.ThreePoint, StringComparison.OrdinalIgnoreCase))
            {
                return CameraProjectionMode.ThreePoint;
            }

            return fallback;
        }

        /// <summary>
        /// Discards unsaved camera pose drift and re-reads canonical Revit <c>View3D</c> pose and
        /// <c>SunAndShadowSettings</c> into CesiumJS without mutating the Revit model, preserving
        /// saved or draft sidecar overrides unless explicitly reset.
        /// </summary>
        public void ResetToRevitView()
        {
            _ = ResetToRevitViewAsync();
        }

        public async Task<bool> ResetToRevitViewAsync()
        {
            if (_disposed || SelectedView == null || IsRevitBusy)
            {
                return false;
            }

            TilesViewerViewOption view = SelectedView;
            GeolocationFrame? liveFrame = LocateDrawer.BuildCurrentPlacement().ResolvedFrame;
            if (liveFrame == null)
            {
                string message = "Geolocation frame is unavailable for camera alignment.";
                ViewsDrawer.SetErrorBanner(message);
                DiagnosticMessage = message;
                StatusMessage = "Geolocation required.";
                return false;
            }

            ViewsDrawer.SetErrorBanner(string.Empty);
            StatusMessage = $"Resetting camera to '{view.Name}'...";

            try
            {
                RevitDispatchOutcome<CameraSnapshotOutcome> outcome =
                    await _dispatcher.DispatchAsync<(string ViewId, GeolocationFrame Frame), CameraSnapshotOutcome>(
                        (view.UniqueId, liveFrame),
                        (adapter, input, _, __) => adapter.ReadViewCameraSnapshot(input.ViewId, input.Frame),
                        RevitDispatchMode.CoalesceLatest);

                if (_disposed)
                {
                    return false;
                }

                if (outcome.Status == DispatchStatus.Superseded || outcome.Status == DispatchStatus.Cancelled)
                {
                    return false;
                }

                bool isStillSelected = SelectedView != null &&
                    string.Equals(SelectedView.UniqueId, view.UniqueId, StringComparison.Ordinal);
                if (!isStillSelected)
                {
                    return false;
                }

                if (!outcome.IsSuccess || outcome.Value == null)
                {
                    string reason = outcome.ErrorMessage ?? FormatDispatchRejectionStatus(outcome.Status);
                    ViewsDrawer.SetErrorBanner(Scrub(reason));
                    StatusMessage = "Failed to reset view camera.";
                    return false;
                }

                CameraSnapshotOutcome snapshotOutcome = outcome.Value;
                if (!snapshotOutcome.Succeeded || snapshotOutcome.Snapshot == null)
                {
                    string err = Scrub(snapshotOutcome.ErrorMessage ?? $"Unable to read camera for '{view.Name}'.");
                    ViewsDrawer.SetErrorBanner(err);
                    DiagnosticMessage = err;
                    StatusMessage = snapshotOutcome.IsViewNotFound
                        ? $"View '{view.Name}' is no longer available."
                        : "Failed to reset view camera.";
                    return false;
                }

                RevitCameraSnapshot snapshot = snapshotOutcome.Snapshot;
                if (SelectedView == null ||
                    !string.Equals(snapshot.ViewUniqueId, SelectedView.UniqueId, StringComparison.Ordinal))
                {
                    return false;
                }

                if (!_hasPlacementDiagnostic)
                {
                    DiagnosticMessage = string.Empty;
                }

                ViewsDrawer.ClearCameraPoseDrift();
                SetCameraPayload cameraPayload = ViewsDrawer.ApplyCameraSnapshot(snapshot, preservePosition: false);
                SendCameraFromViewsDrawer(cameraPayload);
                SetSunPayload? sunPayload = ViewsDrawer.BuildCurrentSetSunPayload();
                if (sunPayload != null)
                {
                    SendSunFromViewsDrawer(sunPayload);
                }

                StatusMessage = $"Reset camera to Revit view '{view.Name}'.";
                return true;
            }
            catch (Exception ex)
            {
                if (!_disposed &&
                    SelectedView != null &&
                    string.Equals(SelectedView.UniqueId, view.UniqueId, StringComparison.Ordinal))
                {
                    string scrubbed = Scrub(ex.Message);
                    ViewsDrawer.SetErrorBanner(scrubbed);
                    DiagnosticMessage = scrubbed;
                    StatusMessage = "Failed to reset view camera.";
                }

                return false;
            }
        }

        /// <summary>
        /// Evaluates a manual window close request while <see cref="LocateDrawer"/> and/or <see cref="ViewsDrawer"/>
        /// may have unsaved writable edits.
        /// Returns <c>true</c> if the immediate synchronous close must be cancelled (because the user
        /// cancelled or an asynchronous save-before-close was initiated).
        /// </summary>
        public bool TryHandleManualClose(Action closeWithoutPrompt, out Task<bool> completion)
        {
            if (closeWithoutPrompt == null)
            {
                throw new ArgumentNullException(nameof(closeWithoutPrompt));
            }

            if (_disposed)
            {
                completion = Task.FromResult(true);
                return false;
            }

            if (_saveAndCloseTask != null)
            {
                completion = _saveAndCloseTask;
                return true;
            }

            bool hasDirtyLocate = HasWritableDirtyLocate();
            bool hasDirtyViewsOrExport = HasWritableDirtyViewsOrExport();
            if (!hasDirtyLocate && !hasDirtyViewsOrExport)
            {
                CancelActivePngCapture();
                completion = Task.FromResult(true);
                return false;
            }

            (string message, string title) = FormatManualClosePrompt(hasDirtyLocate, hasDirtyViewsOrExport);
            UnsavedChangesChoice choice = _promptService?.PromptSaveDiscardCancel(message, title)
                ?? UnsavedChangesChoice.Discard;

            switch (choice)
            {
                case UnsavedChangesChoice.Cancel:
                    completion = Task.FromResult(false);
                    return true;

                case UnsavedChangesChoice.Save:
                    Task<bool> saveTask = SaveAndCloseAsync(closeWithoutPrompt);
                    if (!saveTask.IsCompleted)
                    {
                        _saveAndCloseTask = saveTask;
                    }

                    completion = saveTask;
                    return true;

                case UnsavedChangesChoice.Discard:
                default:
                    LocateDrawer.DiscardUnsavedChanges();
                    ViewsDrawer.DiscardUnsavedSidecars();
                    ExportDrawer.DiscardUnsavedFramingChanges();
                    CancelActivePngCapture();
                    completion = Task.FromResult(true);
                    return false;
            }
        }

        private bool HasWritableDirtyLocate() => LocateDrawer.IsDirty && !LocateDrawer.IsReadOnlySchema;

        private bool HasWritableDirtyViewsOrExport() =>
            (ViewsDrawer.IsDirty && !ViewsDrawer.IsReadOnlySchema) ||
            (ExportDrawer.HasUnsavedFramingChanges && !ViewsDrawer.IsReadOnlySchema && !ExportDrawer.IsReadOnlySchema);

        private ViewCameraSidecarStore BuildMergedSidecarStoreForSave()
        {
            ViewCameraSidecarStore store = ViewsDrawer.BuildSidecarStoreForSave();
            ExportDrawer.ApplyFramingDraftsToStore(store);
            return store.CloneNormalized();
        }

        private static (string Message, string Title) FormatManualClosePrompt(bool hasDirtyLocate, bool hasDirtyViews)
        {
            if (hasDirtyLocate && hasDirtyViews)
            {
                return (
                    "You have unsaved Locate and Views edits. Choose Yes to Save Changes, No to Discard changes, or Cancel to keep the viewer open.",
                    "Unsaved Viewer Changes");
            }

            if (hasDirtyViews)
            {
                return (
                    "You have unsaved Views edits. Choose Yes to Save View Settings, No to Discard changes, or Cancel to keep the viewer open.",
                    "Unsaved Views Changes");
            }

            return (
                "You have unsaved Locate edits. Choose Yes to Save Location, No to Discard changes, or Cancel to keep the viewer open.",
                "Unsaved Locate Changes");
        }

        private async Task<bool> SaveAndCloseAsync(Action closeWithoutPrompt)
        {
            try
            {
                if (HasWritableDirtyLocate())
                {
                    bool locateSaved = await LocateDrawer.SaveLocationAsync();
                    if (!locateSaved || _disposed)
                    {
                        return false;
                    }
                }

                if (HasWritableDirtyViewsOrExport())
                {
                    bool viewsSaved = await SaveMergedSidecarsAsync();
                    if (!viewsSaved || _disposed)
                    {
                        return false;
                    }
                }

                if (!_disposed)
                {
                    closeWithoutPrompt();
                    return true;
                }

                return false;
            }
            finally
            {
                _saveAndCloseTask = null;
            }
        }

        /// <summary>
        /// Evaluates a switch from the currently pinned document to <paramref name="targetDocumentTitle"/>.
        /// Prompts Save / Discard / Cancel whenever <see cref="LocateDrawer"/> or writable <see cref="ViewsDrawer"/>
        /// has unsaved edits, executing <paramref name="saveDirtyPinnedDocument"/> synchronously against the still-open
        /// pinned document on Save (keeping <c>CoalescedExternalEventDispatcher</c>'s <c>PinnedDocument</c> guard intact)
        /// and aborting the switch on failure.
        /// </summary>
        public bool TrySwitchDocument(
            string currentDocumentTitle,
            string targetDocumentTitle,
            Action unsubscribeEventBridge,
            Action closeWithoutPrompt,
            Func<TilesViewerPinnedDocumentSaveRequest, TilesViewerPinnedDocumentSaveOutcome>? saveDirtyPinnedDocument = null)
        {
            if (unsubscribeEventBridge == null)
            {
                throw new ArgumentNullException(nameof(unsubscribeEventBridge));
            }

            if (closeWithoutPrompt == null)
            {
                throw new ArgumentNullException(nameof(closeWithoutPrompt));
            }

            if (!_disposed)
            {
                bool hasDirtyLocate = HasWritableDirtyLocate();
                bool hasDirtyViews = HasWritableDirtyViewsOrExport();

                if (!hasDirtyLocate && !hasDirtyViews)
                {
                    string cleanMessage =
                        $"3D Tiles Viewer is currently open for '{currentDocumentTitle}'. Close it and open '{targetDocumentTitle}' instead?";
                    bool confirmed = _promptService?.ConfirmAction(cleanMessage, "Switch 3D Tiles Viewer Document") ?? true;
                    if (!confirmed)
                    {
                        return false;
                    }
                }
                else
                {
                    (string dirtyMessage, string dirtyTitle) = FormatDocumentSwitchPrompt(
                        currentDocumentTitle,
                        targetDocumentTitle,
                        hasDirtyLocate,
                        hasDirtyViews);

                    UnsavedChangesChoice choice = _promptService?.PromptSaveDiscardCancel(dirtyMessage, dirtyTitle)
                        ?? UnsavedChangesChoice.Discard;

                    switch (choice)
                    {
                        case UnsavedChangesChoice.Cancel:
                            return false;

                        case UnsavedChangesChoice.Discard:
                            LocateDrawer.DiscardUnsavedChanges();
                            ViewsDrawer.DiscardUnsavedSidecars();
                            ExportDrawer.DiscardUnsavedFramingChanges();
                            break;

                        case UnsavedChangesChoice.Save:
                            if (!TryExecuteSynchronousPinnedDocumentSave(
                                    hasDirtyLocate,
                                    hasDirtyViews,
                                    saveDirtyPinnedDocument))
                            {
                                return false;
                            }

                            break;
                    }
                }
            }

            CancelActivePngCapture();
            unsubscribeEventBridge();
            closeWithoutPrompt();
            return true;
        }

        private static (string Message, string Title) FormatDocumentSwitchPrompt(
            string currentDocumentTitle,
            string targetDocumentTitle,
            bool hasDirtyLocate,
            bool hasDirtyViews)
        {
            if (hasDirtyLocate && hasDirtyViews)
            {
                return (
                    $"3D Tiles Viewer is currently open for '{currentDocumentTitle}' with unsaved Locate and Views edits. Choose Yes to Save changes to '{currentDocumentTitle}' and switch to '{targetDocumentTitle}', No to Discard edits and switch, or Cancel to stay on '{currentDocumentTitle}'.",
                    "Unsaved Viewer Changes");
            }

            if (hasDirtyViews)
            {
                return (
                    $"3D Tiles Viewer is currently open for '{currentDocumentTitle}' with unsaved Views edits. Choose Yes to Save View Settings to '{currentDocumentTitle}' and switch to '{targetDocumentTitle}', No to Discard edits and switch, or Cancel to stay on '{currentDocumentTitle}'.",
                    "Unsaved Views Changes");
            }

            return (
                $"3D Tiles Viewer is currently open for '{currentDocumentTitle}' with unsaved Locate edits. Choose Yes to Save Location to '{currentDocumentTitle}' and switch to '{targetDocumentTitle}', No to Discard edits and switch, or Cancel to stay on '{currentDocumentTitle}'.",
                "Unsaved Locate Changes");
        }

        private bool TryExecuteSynchronousPinnedDocumentSave(
            bool hasDirtyLocate,
            bool hasDirtyViews,
            Func<TilesViewerPinnedDocumentSaveRequest, TilesViewerPinnedDocumentSaveOutcome>? saveDirtyPinnedDocument)
        {
            var request = new TilesViewerPinnedDocumentSaveRequest();

            if (hasDirtyLocate)
            {
                GeolocationAnchor? anchorToSave = LocateDrawer.BuildAnchorForSave();
                if (anchorToSave == null)
                {
                    string message = "Geolocation Anchor cannot be saved in the current state.";
                    LocateDrawer.SetErrorBanner(message);
                    DiagnosticMessage = message;
                    StatusMessage = "Document switch aborted; save failed.";
                    return false;
                }

                request.GeolocationAnchor = anchorToSave;
            }

            if (hasDirtyViews)
            {
                request.SidecarStore = BuildMergedSidecarStoreForSave();
            }

            if (!request.HasGeolocationAnchor && !request.HasSidecarStore)
            {
                return true;
            }

            if (saveDirtyPinnedDocument == null)
            {
                string missingMessage = "Unable to save changes to the pinned Revit document before switching.";
                if (request.HasGeolocationAnchor)
                {
                    LocateDrawer.SetErrorBanner(missingMessage);
                }

                if (request.HasSidecarStore)
                {
                    ViewsDrawer.SetErrorBanner(missingMessage);
                }

                DiagnosticMessage = missingMessage;
                StatusMessage = "Document switch aborted; save failed.";
                return false;
            }

            if (request.HasGeolocationAnchor)
            {
                LocateDrawer.SetErrorBanner(string.Empty);
            }

            if (request.HasSidecarStore)
            {
                ViewsDrawer.SetErrorBanner(string.Empty);
            }

            TilesViewerPinnedDocumentSaveOutcome? outcome;
            try
            {
                outcome = saveDirtyPinnedDocument(request);
            }
            catch (Exception ex)
            {
                string scrubbedEx = Scrub(ex.Message);
                if (request.HasGeolocationAnchor)
                {
                    LocateDrawer.SetErrorBanner(scrubbedEx);
                }

                if (request.HasSidecarStore)
                {
                    ViewsDrawer.SetErrorBanner(scrubbedEx);
                }

                DiagnosticMessage = scrubbedEx;
                StatusMessage = "Document switch aborted; save failed.";
                return false;
            }

            if (outcome == null)
            {
                string nullOutcomeMsg = "Pinned document save returned no outcome.";
                if (request.HasGeolocationAnchor)
                {
                    LocateDrawer.SetErrorBanner(nullOutcomeMsg);
                }

                if (request.HasSidecarStore)
                {
                    ViewsDrawer.SetErrorBanner(nullOutcomeMsg);
                }

                DiagnosticMessage = nullOutcomeMsg;
                StatusMessage = "Document switch aborted; save failed.";
                return false;
            }

            if (outcome.LocateAttempted && outcome.LocateSucceeded && request.GeolocationAnchor != null)
            {
                LocateDrawer.MarkAnchorSaved(request.GeolocationAnchor, outcome.LocateOutcome?.RefreshedContext);
            }

            if (outcome.ViewsAttempted && outcome.ViewsSucceeded && request.SidecarStore != null)
            {
                request.SidecarStore.PruneOrphans(EligibleViews.Select(v => v.UniqueId));
                ViewsDrawer.MarkSidecarsSaved(request.SidecarStore);
                ExportDrawer.MarkFramingSaved(request.SidecarStore);
            }

            if (outcome.Succeeded)
            {
                return true;
            }

            string fallbackError = Scrub(outcome.ErrorMessage ?? "Failed to save changes to the pinned Revit document.");

            if (outcome.LocateAttempted && !outcome.LocateSucceeded)
            {
                LocateDrawer.SetErrorBanner(Scrub(outcome.LocateErrorMessage ?? fallbackError));
            }

            if (outcome.ViewsAttempted && !outcome.ViewsSucceeded)
            {
                if (outcome.ViewsIsReadOnlySchema)
                {
                    int version = Math.Max(outcome.ViewsStoredSchemaVersion, ViewCameraSidecarStore.CurrentSchemaVersion + 1);
                    ViewsDrawer.SetReadOnlySchemaState(true, version, Scrub(outcome.ViewsErrorMessage ?? fallbackError));
                    ExportDrawer.SetReadOnlySchema(true);
                }
                else
                {
                    ViewsDrawer.SetErrorBanner(Scrub(outcome.ViewsErrorMessage ?? fallbackError));
                }
            }

            if (!outcome.LocateAttempted && !outcome.ViewsAttempted)
            {
                if (request.HasGeolocationAnchor)
                {
                    LocateDrawer.SetErrorBanner(fallbackError);
                }

                if (request.HasSidecarStore)
                {
                    ViewsDrawer.SetErrorBanner(fallbackError);
                }
            }

            DiagnosticMessage = fallbackError;
            StatusMessage = "Document switch aborted; save failed.";
            return false;
        }

        public void RetryViewer()
        {
            if (_disposed || _pendingRecoveryAction == ViewerRecoveryAction.None)
            {
                return;
            }

            ViewerRecoveryAction action = _pendingRecoveryAction;
            SetRecoveryAction(ViewerRecoveryAction.None);
            DiagnosticMessage = string.Empty;
            _crashTimestamps.Clear();
            _isReady = false;
            _isInitialized = false;
            HasLoadedModel = false;
            _needsReplayAfterProcessFailed = true;
            LocateDrawer.ResetInteractionModeToNavigate();
            StatusMessage = action == ViewerRecoveryAction.Recreate
                ? "Recreating 3D Tiles Viewer..."
                : "Reloading 3D Tiles Viewer...";

            if (action == ViewerRecoveryAction.Recreate)
            {
                _host.Recreate();
            }
            else
            {
                _host.Reload();
            }
        }

        private void SetRecoveryAction(ViewerRecoveryAction action)
        {
            if (_pendingRecoveryAction != action)
            {
                _pendingRecoveryAction = action;
                OnPropertyChanged(nameof(CanRetryViewer));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void WithSuppressedSelectionExport(Action action)
        {
            _suppressSelectionExport = true;
            try
            {
                action();
            }
            finally
            {
                _suppressSelectionExport = false;
            }
        }

        private void ReplaceEligibleViews(IReadOnlyList<TilesViewerViewOption> views, Func<TilesViewerViewOption, bool>? shouldSelect = null)
        {
            WithSuppressedSelectionExport(() =>
            {
                EligibleViews.Clear();
                TilesViewerViewOption? autoSelect = null;
                foreach (TilesViewerViewOption view in views)
                {
                    EligibleViews.Add(view);
                    if (shouldSelect != null && shouldSelect(view))
                    {
                        autoSelect = view;
                    }
                }

                SelectedView = autoSelect;
                _previousSelectedView = autoSelect;
            });
        }

        private void ApplyHarvestedContext(TilesViewerDocumentContext context)
        {
            DocumentTitle = context.DocumentTitle;
            LocateDrawer.ApplyContext(context);
            ViewsDrawer.ApplyContext(context);
            ExportDrawer.ApplyCameraContext(context.CameraContext);

            ReplaceEligibleViews(context.EligibleViews, view => view.IsActive && !view.IsDefault3D);
            ExportDrawer.SyncActiveView(SelectedView?.UniqueId);

            if (SelectedView != null)
            {
                if (AutoSyncViewGeometry)
                {
                    ExportAndLoadView(SelectedView);
                }
                else
                {
                    ReadCameraSnapshotForView(SelectedView);
                }
            }
            else
            {
                SyncPlacementBannersFromLocateDrawer();
                StatusMessage = EligibleViews.Count == 0
                    ? "No eligible 3D Views found in this project."
                    : "Select a 3D View to load";
            }

            if (_isInitialized)
            {
                LocateDrawer.PushLotBoundaries();
            }
        }

        private void SyncPlacementBannersFromLocateDrawer()
        {
            if (_disposed)
            {
                return;
            }

            TilesViewerPlacementOutcome placement = LocateDrawer.BuildCurrentPlacement();
            if (!placement.CanLoadModel || placement.Placement == null)
            {
                return;
            }

            UnsavedLocationBannerMessage = Scrub(placement.UnsavedBannerMessage);
            DefaultPreviewBannerMessage = Scrub(placement.DefaultPreviewBannerMessage);
            if (_pendingLoadModel != null)
            {
                _pendingLoadModel.Placement = placement.Placement;
            }
        }

        private void ResetToEmptyViewPicker(TilesViewerDocumentContext context, string missingViewName)
        {
            DocumentTitle = context.DocumentTitle;
            ViewsDrawer.ApplyContext(context);
            ExportDrawer.ApplyCameraContext(context.CameraContext);

            ReplaceEligibleViews(context.EligibleViews);
            ExportDrawer.SyncActiveView(SelectedView?.UniqueId);

            IsModelDirty = false;
            SetLastLoadedView(null);
            _previousSelectedView = null;
            DiagnosticMessage = $"View '{missingViewName}' is no longer available.";
            StatusMessage = EligibleViews.Count == 0
                ? "No eligible 3D Views found in this project."
                : "Select a 3D View to load";
        }

        private void SetLastLoadedView(TilesViewerViewOption? view)
        {
            string previousId = LoadedGeometryViewUniqueId;
            string previousName = LoadedGeometryViewName;
            _lastLoadedView = view;

            if (!string.Equals(previousId, LoadedGeometryViewUniqueId, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(LoadedGeometryViewUniqueId));
            }

            if (!string.Equals(previousName, LoadedGeometryViewName, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(LoadedGeometryViewName));
            }

            ViewsDrawer.SyncLoadedGeometryView(view);
            UpdateStaleGeometryIndicator();
        }

        private void UpdateStaleGeometryIndicator()
        {
            bool isStale = !string.IsNullOrEmpty(LoadedGeometryViewUniqueId) &&
                           SelectedView != null &&
                           !string.Equals(SelectedView.UniqueId, LoadedGeometryViewUniqueId, StringComparison.Ordinal);

            StaleGeometryBannerMessage = isStale
                ? $"Showing geometry from {LoadedGeometryViewName}"
                : string.Empty;
        }

        private void RevertSelectedViewOnRejection()
        {
            WithSuppressedSelectionExport(() => SelectedView = _previousSelectedView);
        }

        private static string FormatDispatchRejectionStatus(DispatchStatus status) => status switch
        {
            DispatchStatus.BusyRejected => "Revit is busy; try Refresh again.",
            DispatchStatus.DocumentMismatch => "Active Revit document does not match the viewer's pinned document.",
            DispatchStatus.DocumentClosed => "The pinned Revit document is closed.",
            DispatchStatus.RaiseDenied => "Revit could not process the request right now; try again.",
            DispatchStatus.Cancelled => "Export cancelled.",
            _ => "Export failed."
        };

        private async void ExportAndLoadView(TilesViewerViewOption view, bool syncCamera = true)
        {
            await ExportAndLoadViewAsync(view, syncCamera);
        }

        private async Task ExportAndLoadViewAsync(TilesViewerViewOption view, bool syncCamera = true)
        {
            long exportId = ++_exportSequence;
            ++_lateDatumRefreshSequence;
            _isAwaitingLateDatumCameraRefresh = false;
            try
            {
                IsExporting = true;
                StatusMessage = $"Exporting '{view.Name}'...";
                DiagnosticMessage = string.Empty;

                GeolocationFrame? liveFrame = syncCamera
                    ? LocateDrawer.BuildCurrentPlacement().ResolvedFrame
                    : null;
                VerticalDatumMode? initialDatumMode = liveFrame?.VerticalDatumMode;

                RevitDispatchOutcome<TilesViewerCameraAndExportOutcome> outcome =
                    await _dispatcher.DispatchAsync<(string ViewId, GeolocationFrame? Frame, bool SyncCamera), TilesViewerCameraAndExportOutcome>(
                        (view.UniqueId, liveFrame, syncCamera),
                        (adapter, input, ct, _) => input.SyncCamera
                            ? adapter.ReadViewCameraSnapshotAndExportGlb(input.ViewId, input.Frame, ct)
                            : new TilesViewerCameraAndExportOutcome
                            {
                                Context = adapter.HarvestViewerContext(),
                                CameraSnapshot = null,
                                GlbExport = adapter.ExportViewToGlb(input.ViewId, ct)
                            },
                        RevitDispatchMode.RejectIfBusy);

                if (_disposed || !string.Equals(SelectedView?.UniqueId, view.UniqueId, StringComparison.Ordinal))
                {
                    return;
                }

                if (!outcome.IsSuccess || outcome.Value == null)
                {
                    RevertSelectedViewOnRejection();
                    StatusMessage = FormatDispatchRejectionStatus(outcome.Status);
                    if (outcome.Status == DispatchStatus.BusyRejected)
                    {
                        _hasPlacementDiagnostic = false;
                        DiagnosticMessage = "Revit is currently busy; try Refresh again. Uncommitted Locate edits are preserved.";
                    }
                    else if (outcome.Status == DispatchStatus.Faulted || outcome.Status == DispatchStatus.NoActiveDocument)
                    {
                        _hasPlacementDiagnostic = false;
                        DiagnosticMessage = Scrub(outcome.ErrorMessage ?? StatusMessage);
                    }

                    return;
                }

                TilesViewerDocumentContext harvestedCtx = outcome.Value.Context;
                LocateDrawer.ApplyContext(harvestedCtx);
                GlbExportResult exportedGlb = outcome.Value.GlbExport;
                if (exportedGlb.Status == GlbExportStatus.ViewNotFound)
                {
                    ResetToEmptyViewPicker(harvestedCtx, view.Name);
                    return;
                }

                if (exportedGlb.Status == GlbExportStatus.EmptyGeometry)
                {
                    RevertSelectedViewOnRejection();
                    DiagnosticMessage = $"View '{view.Name}' contains no visible geometry to export.";
                    StatusMessage = "No geometry exported.";
                    return;
                }

                if (exportedGlb.Status != GlbExportStatus.Success || exportedGlb.GlbBytes.Length == 0)
                {
                    RevertSelectedViewOnRejection();
                    DiagnosticMessage = $"Export of '{view.Name}' did not succeed ({exportedGlb.Status}).";
                    StatusMessage = "Export failed.";
                    return;
                }

                await LocateDrawer.WaitForInitialLaunchAutoSeedAsync(TimeSpan.FromSeconds(2));

                if (_disposed || !string.Equals(SelectedView?.UniqueId, view.UniqueId, StringComparison.Ordinal))
                {
                    return;
                }

                TilesViewerPlacementOutcome placement = LocateDrawer.BuildCurrentPlacement();
                if (!placement.CanLoadModel || placement.Placement == null)
                {
                    RevertSelectedViewOnRejection();
                    DiagnosticMessage = Scrub(placement.DiagnosticMessage ?? "Unable to determine geolocation placement.");
                    UnsavedLocationBannerMessage = string.Empty;
                    DefaultPreviewBannerMessage = string.Empty;
                    StatusMessage = "Geolocation required.";
                    return;
                }

                ViewsDrawer.ApplyContext(harvestedCtx);
                ExportDrawer.ApplyCameraContext(harvestedCtx.CameraContext);
                ViewsDrawer.SyncSelectedView(SelectedView ?? view);
                ExportDrawer.SyncActiveView((SelectedView ?? view).UniqueId);

                UnsavedLocationBannerMessage = Scrub(placement.UnsavedBannerMessage);
                DefaultPreviewBannerMessage = Scrub(placement.DefaultPreviewBannerMessage);
                if (!string.IsNullOrEmpty(placement.DiagnosticMessage))
                {
                    _hasPlacementDiagnostic = true;
                    DiagnosticMessage = Scrub(placement.DiagnosticMessage);
                }
                else if (_hasPlacementDiagnostic)
                {
                    _hasPlacementDiagnostic = false;
                    DiagnosticMessage = string.Empty;
                }

                _modelRevision++;
                var loadPayload = new LoadModelPayload
                {
                    Revision = _modelRevision,
                    ModelUrl = TilesViewerModelUrl.Build(_modelRevision),
                    Placement = placement.Placement
                };

                _pendingLoadModel = loadPayload;
                _pendingGlbBytes = exportedGlb.GlbBytes;
                SetLastLoadedView(view);
                _previousSelectedView = view;
                IsModelDirty = false;

                bool snapshotRefreshFailed = false;
                if (syncCamera &&
                    initialDatumMode.HasValue &&
                    placement.ResolvedFrame != null &&
                    initialDatumMode.Value != placement.ResolvedFrame.VerticalDatumMode)
                {
                    RevitDispatchOutcome<CameraSnapshotOutcome> refreshOutcome =
                        await _dispatcher.DispatchAsync<(string ViewId, GeolocationFrame Frame), CameraSnapshotOutcome>(
                            (view.UniqueId, placement.ResolvedFrame),
                            (adapter, input, _, __) => adapter.ReadViewCameraSnapshot(input.ViewId, input.Frame),
                            RevitDispatchMode.CoalesceLatest);

                    if (_disposed || !string.Equals(SelectedView?.UniqueId, view.UniqueId, StringComparison.Ordinal))
                    {
                        return;
                    }

                    if (!refreshOutcome.IsSuccess || refreshOutcome.Value == null)
                    {
                        snapshotRefreshFailed = true;
                        _pendingSetCamera = null;
                        _pendingSetCameraDatumMode = null;
                        StatusMessage = FormatDispatchRejectionStatus(refreshOutcome.Status);
                        if (refreshOutcome.Status == DispatchStatus.BusyRejected)
                        {
                            _hasPlacementDiagnostic = false;
                            DiagnosticMessage = "Revit is currently busy; camera alignment could not refresh after datum upgrade. Click Refresh to sync camera.";
                        }
                        else if (refreshOutcome.Status == DispatchStatus.Faulted || refreshOutcome.Status == DispatchStatus.NoActiveDocument)
                        {
                            _hasPlacementDiagnostic = false;
                            DiagnosticMessage = Scrub(refreshOutcome.ErrorMessage ?? StatusMessage);
                        }
                    }
                    else if (!refreshOutcome.Value.Succeeded || refreshOutcome.Value.Snapshot == null)
                    {
                        snapshotRefreshFailed = true;
                        _pendingSetCamera = null;
                        _pendingSetCameraDatumMode = null;
                        DiagnosticMessage = Scrub(refreshOutcome.Value.ErrorMessage ?? $"Unable to read camera for '{view.Name}'.");
                        StatusMessage = refreshOutcome.Value.IsViewNotFound
                            ? $"View '{view.Name}' is no longer available."
                            : "Failed to read view camera.";
                    }
                    else
                    {
                        _pendingSetCamera = ViewsDrawer.ApplyCameraSnapshot(
                            refreshOutcome.Value.Snapshot,
                            preservePosition: false);
                        _pendingSetCameraDatumMode = placement.ResolvedFrame.VerticalDatumMode;
                        _pendingSetSun = ViewsDrawer.BuildCurrentSetSunPayload();
                    }
                }
                else if (syncCamera &&
                         outcome.Value.CameraSnapshot != null &&
                         outcome.Value.CameraSnapshot.Succeeded &&
                         outcome.Value.CameraSnapshot.Snapshot != null &&
                         SelectedView != null &&
                         string.Equals(outcome.Value.CameraSnapshot.Snapshot.ViewUniqueId, SelectedView.UniqueId, StringComparison.Ordinal))
                {
                    _pendingSetCamera = ViewsDrawer.ApplyCameraSnapshot(
                        outcome.Value.CameraSnapshot.Snapshot,
                        preservePosition: false);
                    _pendingSetCameraDatumMode = placement.ResolvedFrame?.VerticalDatumMode;
                    _pendingSetSun = ViewsDrawer.BuildCurrentSetSunPayload();
                }

                if (!snapshotRefreshFailed)
                {
                    StatusMessage = $"Prepared '{view.Name}' ({exportedGlb.TriangleCount:N0} triangles).";
                }

                TryFlushPendingLoadModel();
            }
            catch (Exception ex)
            {
                if (!_disposed && exportId == _exportSequence)
                {
                    RevertSelectedViewOnRejection();
                    DiagnosticMessage = Scrub(ex.Message);
                    StatusMessage = "Export failed.";
                }
            }
            finally
            {
                if (!_disposed && exportId == _exportSequence)
                {
                    IsExporting = false;
                }
            }
        }

        private async void ReadCameraSnapshotForView(TilesViewerViewOption view)
        {
            try
            {
                GeolocationFrame? liveFrame = LocateDrawer.BuildCurrentPlacement().ResolvedFrame;
                if (liveFrame == null)
                {
                    DiagnosticMessage = "Geolocation frame is unavailable for camera alignment.";
                    StatusMessage = "Geolocation required.";
                    return;
                }

                StatusMessage = $"Switching camera to '{view.Name}'...";

                RevitDispatchOutcome<CameraSnapshotOutcome> outcome =
                    await _dispatcher.DispatchAsync<(string ViewId, GeolocationFrame Frame), CameraSnapshotOutcome>(
                        (view.UniqueId, liveFrame),
                        (adapter, input, _, __) => adapter.ReadViewCameraSnapshot(input.ViewId, input.Frame),
                        RevitDispatchMode.CoalesceLatest);

                if (_disposed)
                {
                    return;
                }

                if (outcome.Status == DispatchStatus.Superseded || outcome.Status == DispatchStatus.Cancelled)
                {
                    return;
                }

                bool isStillSelected = SelectedView != null &&
                    string.Equals(SelectedView.UniqueId, view.UniqueId, StringComparison.Ordinal);

                if (!outcome.IsSuccess || outcome.Value == null)
                {
                    if (isStillSelected)
                    {
                        StatusMessage = FormatDispatchRejectionStatus(outcome.Status);
                        if (outcome.Status == DispatchStatus.Faulted || outcome.Status == DispatchStatus.NoActiveDocument)
                        {
                            _hasPlacementDiagnostic = false;
                            DiagnosticMessage = Scrub(outcome.ErrorMessage ?? StatusMessage);
                        }
                    }

                    return;
                }

                CameraSnapshotOutcome snapshotOutcome = outcome.Value;
                if (!snapshotOutcome.Succeeded || snapshotOutcome.Snapshot == null)
                {
                    if (isStillSelected)
                    {
                        DiagnosticMessage = Scrub(snapshotOutcome.ErrorMessage ?? $"Unable to read camera for '{view.Name}'.");
                        StatusMessage = snapshotOutcome.IsViewNotFound
                            ? $"View '{view.Name}' is no longer available."
                            : "Failed to read view camera.";
                    }

                    return;
                }

                RevitCameraSnapshot snapshot = snapshotOutcome.Snapshot;

                // Stale-view currency check: drop out-of-date responses if the active selection has moved on.
                if (SelectedView == null ||
                    !string.Equals(snapshot.ViewUniqueId, SelectedView.UniqueId, StringComparison.Ordinal))
                {
                    return;
                }

                if (!_hasPlacementDiagnostic)
                {
                    DiagnosticMessage = string.Empty;
                }

                SetCameraPayload payload = ViewsDrawer.ApplyCameraSnapshot(snapshot, preservePosition: false);
                SendCameraFromViewsDrawer(payload, liveFrame.VerticalDatumMode);
                SetSunPayload? sunPayload = ViewsDrawer.BuildCurrentSetSunPayload();
                if (sunPayload != null)
                {
                    SendSunFromViewsDrawer(sunPayload);
                }
                StatusMessage = HasStaleGeometryBanner
                    ? $"Camera synced to '{view.Name}' ({StaleGeometryBannerMessage})."
                    : $"Camera synced to '{view.Name}'.";
            }
            catch (Exception ex)
            {
                if (!_disposed &&
                    SelectedView != null &&
                    string.Equals(SelectedView.UniqueId, view.UniqueId, StringComparison.Ordinal))
                {
                    DiagnosticMessage = Scrub(ex.Message);
                    StatusMessage = "Failed to read view camera.";
                }
            }
        }

        private void OnHostReady()
        {
            if (_disposed)
            {
                return;
            }

            _isReady = true;
            GoogleMapsRuntimeConfig config = _configProvider.GetConfig();
            if (!config.IsConfigured)
            {
                DiagnosticMessage = "Google Maps API key is not configured on this workstation.";
                StatusMessage = "Configuration required.";
                return;
            }

            _host.SendInit(new InitPayload
            {
                ApiKey = config.ApiKey,
                CacheBytes = config.Guardrails.TileCacheMaxMb * 1024L * 1024L,
                CacheOverflowBytes = config.Guardrails.TileCacheOverflowMb * 1024L * 1024L
            });
        }

        private void OnHostInitialized(string cesiumVersion)
        {
            if (_disposed)
            {
                return;
            }

            _isInitialized = true;
            UpdateExportDrawerPreconditions();
            CommandManager.InvalidateRequerySuggested();

            bool wasCrashReplay = _needsReplayAfterProcessFailed;
            if (wasCrashReplay)
            {
                _needsReplayAfterProcessFailed = false;
                LocateDrawer.ResetInteractionModeToNavigate();
            }

            // 1. Model load or placement update
            if (_pendingLoadModel != null && _pendingGlbBytes != null)
            {
                TryFlushPendingLoadModel(sendLotBoundariesAndCameraSun: false);
            }
            else if (_lastSentLoadModel != null && _lastSentGlbBytes != null)
            {
                TilesViewerPlacementOutcome latest = LocateDrawer.BuildCurrentPlacement();
                if (latest.CanLoadModel && latest.Placement != null)
                {
                    _lastSentLoadModel.Placement = latest.Placement;
                    UnsavedLocationBannerMessage = Scrub(latest.UnsavedBannerMessage);
                    DefaultPreviewBannerMessage = Scrub(latest.DefaultPreviewBannerMessage);
                }

                _host.SendLoadModel(_lastSentLoadModel, _lastSentGlbBytes);
                HasLoadedModel = true;
                StatusMessage = $"Reloaded model (CesiumJS {cesiumVersion}).";
            }
            else if (LocateDrawer.HasOnlineSeededPlacement)
            {
                TilesViewerPlacementOutcome latest = LocateDrawer.BuildCurrentPlacement();
                if (latest.CanLoadModel && latest.Placement != null)
                {
                    _host.SendUpdatePlacement(new UpdatePlacementPayload
                    {
                        Placement = latest.Placement,
                        FlyTo = true,
                        LotBoundaries = LocateDrawer.BuildCurrentLotBoundariesPayload()
                    });
                }
            }
            else if (wasCrashReplay)
            {
                LocateDrawer.ReplayPlacementIfDirty();
            }

            // 2. Lot boundaries strictly after loadModel and before setCamera/setSun
            LocateDrawer.PushLotBoundaries();

            // 3. Replay active setCamera (always preservePosition = false on fresh host init)
            SetCameraPayload? pendingCam = _pendingSetCamera;
            VerticalDatumMode? pendingCamDatum = _pendingSetCameraDatumMode;
            _pendingSetCamera = null;
            _pendingSetCameraDatumMode = null;
            if (!_isAwaitingLateDatumCameraRefresh &&
                (pendingCam != null || wasCrashReplay || _lastSentSetCamera != null))
            {
                SetCameraPayload? replayCam = ViewsDrawer.BuildCurrentSetCameraPayload(preservePosition: false)
                    ?? pendingCam
                    ?? _lastSentSetCamera;
                if (replayCam != null)
                {
                    replayCam.PreservePosition = false;
                    _lastSentSetCamera = replayCam;
                    _lastSentSetCameraDatumMode = pendingCamDatum ?? _lastSentSetCameraDatumMode;
                    _host.SendSetCamera(replayCam);
                }
            }

            // 4. Replay active setSun strictly after setCamera
            SetSunPayload? pendingSun = _pendingSetSun;
            _pendingSetSun = null;
            if (pendingSun != null || wasCrashReplay || _lastSentSetSun != null)
            {
                SetSunPayload? replaySun = ViewsDrawer.BuildCurrentSetSunPayload()
                    ?? pendingSun
                    ?? _lastSentSetSun;
                if (replaySun != null)
                {
                    _lastSentSetSun = replaySun;
                    _host.SendSetSun(replaySun);
                }
            }

            // 5. Replay active Safe Frame (without altering init order when inactive)
            SetSafeFramePayload? pendingSafeFrame = _pendingSetSafeFrame;
            _pendingSetSafeFrame = null;
            SetSafeFramePayload? activeSafeFrame = ExportDrawer.BuildActiveSafeFramePayload();
            if (activeSafeFrame != null)
            {
                _host.SendSetSafeFrame(activeSafeFrame);
            }
            else if (pendingSafeFrame != null)
            {
                _host.SendSetSafeFrame(pendingSafeFrame);
            }
        }

        private void SendSafeFrameFromExportDrawer(SetSafeFramePayload payload)
        {
            if (_disposed || payload == null)
            {
                return;
            }

            if (_isInitialized)
            {
                _host.SendSetSafeFrame(payload);
            }
            else
            {
                _pendingSetSafeFrame = payload;
            }
        }

        private void SendCameraFromViewsDrawer(SetCameraPayload payload)
        {
            SendCameraFromViewsDrawer(payload, LocateDrawer.BuildCurrentPlacement().ResolvedFrame?.VerticalDatumMode);
        }

        private void SendCameraFromViewsDrawer(SetCameraPayload payload, VerticalDatumMode? datumMode)
        {
            if (_disposed || payload == null)
            {
                return;
            }

            _lastSentSetCamera = payload;
            _lastSentSetCameraDatumMode = datumMode;
            if (_isInitialized)
            {
                _host.SendSetCamera(payload);
            }
            else
            {
                _pendingSetCamera = payload;
                _pendingSetCameraDatumMode = datumMode;
            }
        }

        private void SendSunFromViewsDrawer(SetSunPayload payload)
        {
            if (_disposed || payload == null)
            {
                return;
            }

            _lastSentSetSun = payload;
            if (_isInitialized)
            {
                _host.SendSetSun(payload);
            }
            else
            {
                _pendingSetSun = payload;
            }
        }

        private void TryFlushPendingLoadModel(bool sendLotBoundariesAndCameraSun = true)
        {
            if (!_isReady || !_isInitialized || _pendingLoadModel == null || _pendingGlbBytes == null)
            {
                return;
            }

            LoadModelPayload payload = _pendingLoadModel;
            byte[] bytes = _pendingGlbBytes;
            _pendingLoadModel = null;
            _pendingGlbBytes = null;

            TilesViewerPlacementOutcome latest = LocateDrawer.BuildCurrentPlacement();
            if (latest.CanLoadModel && latest.Placement != null)
            {
                payload.Placement = latest.Placement;
                UnsavedLocationBannerMessage = Scrub(latest.UnsavedBannerMessage);
                DefaultPreviewBannerMessage = Scrub(latest.DefaultPreviewBannerMessage);
            }

            _lastSentLoadModel = payload;
            _lastSentGlbBytes = bytes;

            _host.SendLoadModel(payload, bytes);

            if (sendLotBoundariesAndCameraSun)
            {
                _host.SendSetLotBoundaries(LocateDrawer.BuildCurrentLotBoundariesPayload());

                if (_pendingSetCamera != null)
                {
                    SetCameraPayload cameraPayload = _pendingSetCamera;
                    VerticalDatumMode? cameraDatum = _pendingSetCameraDatumMode;
                    _pendingSetCamera = null;
                    _pendingSetCameraDatumMode = null;
                    _lastSentSetCamera = cameraPayload;
                    _lastSentSetCameraDatumMode = cameraDatum;
                    _host.SendSetCamera(cameraPayload);
                }

                if (_pendingSetSun != null)
                {
                    SetSunPayload sunPayload = _pendingSetSun;
                    _pendingSetSun = null;
                    _lastSentSetSun = sunPayload;
                    _host.SendSetSun(sunPayload);
                }
            }

            HasLoadedModel = true;
            StatusMessage = $"Loaded '{_lastLoadedView?.Name ?? SelectedView?.Name ?? "Model"}' (rev {payload.Revision}).";
        }

        private void OnHostTilesStatus(string status, string? message)
        {
            if (_disposed)
            {
                return;
            }

            string scrubbed = Scrub(message);
            if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            {
                DiagnosticMessage = string.IsNullOrEmpty(scrubbed)
                    ? "Google Maps 3D Tiles reported a loading error."
                    : scrubbed;
            }
            else if (string.Equals(status, "loaded", StringComparison.OrdinalIgnoreCase))
            {
                StatusMessage = "3D Tiles loaded.";
            }
        }

        private void OnHostInteractionModeChanged(string mode)
        {
            if (_disposed)
            {
                return;
            }

            LocateDrawer.ApplyInteractionModeChanged(mode);
        }

        private void OnHostModelMoved(double deltaEastMeters, double deltaNorthMeters, bool final)
        {
            if (_disposed)
            {
                return;
            }

            LocateDrawer.ApplyModelMoved(deltaEastMeters, deltaNorthMeters, final);
        }

        private void OnHostLotBoundaryDrawn(IReadOnlyList<EnuPoint2DPayload> verticesEnu)
        {
            if (_disposed)
            {
                return;
            }

            LocateDrawer.ApplyLotBoundaryDrawn(verticesEnu);
        }

        private void OnHostStreetGradePicked(double wgs84EllipsoidHeightMeters)
        {
            if (_disposed)
            {
                return;
            }

            LocateDrawer.ApplyStreetGradePicked(wgs84EllipsoidHeightMeters);
        }

        private void OnHostCameraChanged(object? sender, CameraChangedPayload payload)
        {
            if (_disposed || payload == null)
            {
                return;
            }

            ViewsDrawer.ApplyCameraChanged(payload);
        }

        private void OnHostError(string code, string message)
        {
            if (_disposed)
            {
                return;
            }

            string scrubbedCode = Scrub(code);
            string scrubbedMessage = Scrub(message);
            DiagnosticMessage = $"Viewer error ({scrubbedCode}): {scrubbedMessage}";
            if (string.Equals(code, "WEBVIEW2_INIT_FAILED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(code, "WEBVIEW2_UDF_CONTENTION", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(code, "WEBVIEW2_RUNTIME_MISSING", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(code, "WEBVIEW_ASSETS_MISSING", StringComparison.OrdinalIgnoreCase))
            {
                SetRecoveryAction(ViewerRecoveryAction.Recreate);
            }
        }

        private void OnHostLog(string level, string message)
        {
            if (_disposed)
            {
                return;
            }

            string scrubbed = Scrub(message);
            LastLogMessage = scrubbed;
            if (string.Equals(level, "error", StringComparison.OrdinalIgnoreCase))
            {
                DiagnosticMessage = scrubbed;
            }
        }

        private void OnHostProcessFailed(string reason)
        {
            if (_disposed)
            {
                return;
            }

            if (string.Equals(reason, "RenderProcessUnresponsive", StringComparison.OrdinalIgnoreCase))
            {
                DiagnosticMessage = "WebView2 render process is unresponsive. Wait for it to recover or click Retry to reload.";
                StatusMessage = "Viewer unresponsive.";
                SetRecoveryAction(ViewerRecoveryAction.Reload);
                return;
            }

            _isReady = false;
            _isInitialized = false;
            HasLoadedModel = false;
            _needsReplayAfterProcessFailed = true;
            LocateDrawer.ResetInteractionModeToNavigate();
            CommandManager.InvalidateRequerySuggested();

            if (string.Equals(reason, "BrowserProcessExited", StringComparison.OrdinalIgnoreCase))
            {
                DiagnosticMessage = "WebView2 browser process exited unexpectedly. Click Retry to recreate the viewer.";
                StatusMessage = "Viewer browser process exited.";
                SetRecoveryAction(ViewerRecoveryAction.Recreate);
                return;
            }

            DateTimeOffset now = _utcNow();
            while (_crashTimestamps.Count > 0 && (now - _crashTimestamps.Peek()) > CrashRetryWindow)
            {
                _crashTimestamps.Dequeue();
            }

            if (_crashTimestamps.Count >= MaxReloadsPerWindow)
            {
                DiagnosticMessage = "WebView2 render process crashed repeatedly. Click Retry, Refresh, or reopen the viewer.";
                StatusMessage = "Viewer stopped.";
                SetRecoveryAction(ViewerRecoveryAction.Reload);
                return;
            }

            _crashTimestamps.Enqueue(now);
            SetRecoveryAction(ViewerRecoveryAction.None);
            StatusMessage = $"Recovering viewer ({Scrub(reason)})...";
            _host.Reload();
        }

        private void OnDispatcherIsBusyChanged(object? sender, EventArgs e)
        {
            if (!_disposed)
            {
                UpdateSharedRevitBusy();
            }
        }

        private void OnLocateLocalBusyChanged(object? sender, EventArgs e)
        {
            if (!_disposed)
            {
                UpdateSharedRevitBusy();
            }
        }

        private void OnViewsLocalBusyChanged(object? sender, EventArgs e)
        {
            if (!_disposed)
            {
                UpdateSharedRevitBusy();
            }
        }

        private void UpdateSharedRevitBusy()
        {
            bool busy = IsExporting ||
                        ExportDrawer.IsExporting ||
                        _dispatcher.IsBusy ||
                        LocateDrawer.IsLocalOperationBusy ||
                        ViewsDrawer.IsLocalOperationBusy;
            IsRevitBusy = busy;
            LocateDrawer.SetSharedRevitBusy(busy);
            ViewsDrawer.SetSharedRevitBusy(busy);
            ExportDrawer.SetOperationBusy(busy);
            UpdateExportDrawerPreconditions();
        }

        private void UpdateExportDrawerPreconditions()
        {
            ExportDrawer.UpdateExportPreconditions(
                isCoordinatorExporting: IsExporting,
                isRevitBusy: IsRevitBusy,
                isHostInitialized: _isInitialized,
                isHostFaulted: _pendingRecoveryAction != ViewerRecoveryAction.None,
                hasLoadedModel: HasLoadedModel);
        }

        private string? BrowseExportOutputFolder()
        {
            if (_folderDialogService == null)
            {
                return null;
            }

            string? initialPath = !string.IsNullOrWhiteSpace(ExportDrawer.OutputFolder) &&
                                  Directory.Exists(ExportDrawer.OutputFolder)
                ? ExportDrawer.OutputFolder
                : null;
            return _folderDialogService.SelectFolder("Select 3D Tiles Viewer Export Folder", initialPath);
        }

        public async Task ExportPngAsync()
        {
            if (_disposed || !ExportDrawer.CanExport)
            {
                return;
            }

            string projectTitle = DocumentTitle;
            string? viewName = SelectedView?.Name;
            string outputFolder = ExportDrawer.OutputFolder;
            ExportResolutionPreset preset = ExportDrawer.SelectedPreset;
            int widthPx = ExportDrawer.WidthPx;
            int heightPx = ExportDrawer.HeightPx;

            var cts = new CancellationTokenSource();
            _activePngCaptureCts = cts;

            ExportDrawer.ClearMessages();
            ExportDrawer.SetIsExporting(true);
            UpdateSharedRevitBusy();
            StatusMessage = "Capturing PNG...";

            try
            {
                var request = new CaptureImageRequest
                {
                    WidthPx = preset == ExportResolutionPreset.Viewport ? 0 : widthPx,
                    HeightPx = preset == ExportResolutionPreset.Viewport ? 0 : heightPx,
                    UseViewportSize = preset == ExportResolutionPreset.Viewport,
                    TimeoutMs = 15000
                };

                CaptureImageResult result = await _host.CaptureImageAsync(request, cts.Token);
                if (_disposed || cts.IsCancellationRequested)
                {
                    return;
                }

                Directory.CreateDirectory(outputFolder);
                string filePath = TilesViewerExportFileNaming.ResolveUniqueFilePath(
                    outputFolder,
                    projectTitle,
                    viewName,
                    result.WidthPx,
                    result.HeightPx,
                    _localNow);

                File.WriteAllBytes(filePath, result.PngBytes);

                ExportDrawer.PersistCurrentPrefs();
                string fileName = Path.GetFileName(filePath);
                ExportDrawer.SetExportStatus($"Saved {fileName} ({result.WidthPx}\u00D7{result.HeightPx}).");
                StatusMessage = $"Exported {fileName}.";

                List<string>? warnings = null;
                if (result.TilesTimedOut || result.TilesDegraded || !string.IsNullOrWhiteSpace(result.WarningMessage))
                {
                    warnings = new List<string>();
                    if (!string.IsNullOrWhiteSpace(result.WarningMessage))
                    {
                        warnings.Add(result.WarningMessage!);
                    }
                    else
                    {
                        if (result.TilesTimedOut)
                        {
                            warnings.Add("3D Tiles timed out before settling; saved best-effort capture.");
                        }
                        if (result.TilesDegraded)
                        {
                            warnings.Add("Some 3D Tiles failed to load; saved best-effort capture.");
                        }
                    }
                }

                var completionVm = ExportCompletionViewModel.ForSingleFile(
                    filePath,
                    headerTitle: null,
                    warningNotices: warnings);
                _exportCompletionDialogService?.Show(completionVm);
            }
            catch (OperationCanceledException)
            {
                // Clean cancellation on close/dispose/switch
            }
            catch (Exception ex) when (
                ex is IOException ||
                ex is UnauthorizedAccessException ||
                ex is PathTooLongException ||
                ex is NotSupportedException ||
                ex is ArgumentException ||
                ex is InvalidOperationException ||
                ex is TimeoutException)
            {
                if (!_disposed && !cts.IsCancellationRequested)
                {
                    ExportDrawer.SetExportError(Scrub(ex.Message));
                    StatusMessage = "PNG export failed.";
                }
            }
            finally
            {
                if (ReferenceEquals(_activePngCaptureCts, cts))
                {
                    _activePngCaptureCts = null;
                }

                cts.Dispose();

                if (!_disposed)
                {
                    ExportDrawer.SetIsExporting(false);
                    UpdateSharedRevitBusy();
                }
            }
        }

        private void CancelActivePngCapture()
        {
            CancellationTokenSource? cts = _activePngCaptureCts;
            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed
            }
        }

        private void OnLocatePlacementUpdated(TilesViewerPlacementOutcome placement)
        {
            if (_disposed || placement == null)
            {
                return;
            }

            UnsavedLocationBannerMessage = Scrub(placement.UnsavedBannerMessage);
            DefaultPreviewBannerMessage = Scrub(placement.DefaultPreviewBannerMessage);
            if (!string.IsNullOrEmpty(placement.DiagnosticMessage))
            {
                _hasPlacementDiagnostic = true;
                DiagnosticMessage = Scrub(placement.DiagnosticMessage);
            }
            else if (_hasPlacementDiagnostic)
            {
                _hasPlacementDiagnostic = false;
                DiagnosticMessage = string.Empty;
            }

            VerticalDatumMode? nextDatumMode = placement.ResolvedFrame?.VerticalDatumMode;
            if (!nextDatumMode.HasValue ||
                placement.ResolvedFrame == null ||
                !LocateDrawer.IsApplyingLaunchAutoSeedResult)
            {
                return;
            }

            bool shouldRefreshForDatumFlip = false;
            if (_pendingSetCamera != null &&
                _pendingSetCameraDatumMode.HasValue &&
                _pendingSetCameraDatumMode.Value != nextDatumMode.Value)
            {
                _pendingSetCamera = null;
                _pendingSetCameraDatumMode = null;
                shouldRefreshForDatumFlip = true;
            }
            else if (_pendingSetCamera == null &&
                     (HasLoadedModel || !_isInitialized) &&
                     _lastSentSetCameraDatumMode.HasValue &&
                     _lastSentSetCameraDatumMode.Value != nextDatumMode.Value)
            {
                shouldRefreshForDatumFlip = true;
            }
            else if (!_isInitialized &&
                     _pendingSetCamera == null &&
                     _pendingLoadModel != null &&
                     !IsExporting)
            {
                shouldRefreshForDatumFlip = true;
            }

            if (shouldRefreshForDatumFlip && SelectedView != null)
            {
                _ = RefreshCameraSnapshotForDatumFlipAsync(SelectedView, placement.ResolvedFrame);
            }
        }

        private async Task RefreshCameraSnapshotForDatumFlipAsync(
            TilesViewerViewOption view,
            GeolocationFrame upgradedFrame)
        {
            long refreshId = ++_lateDatumRefreshSequence;
            _isAwaitingLateDatumCameraRefresh = true;
            try
            {
                RevitDispatchOutcome<CameraSnapshotOutcome> outcome =
                    await _dispatcher.DispatchAsync<(string ViewId, GeolocationFrame Frame), CameraSnapshotOutcome>(
                        (view.UniqueId, upgradedFrame),
                        (adapter, input, _, __) => adapter.ReadViewCameraSnapshot(input.ViewId, input.Frame),
                        RevitDispatchMode.CoalesceLatest);

                if (refreshId == _lateDatumRefreshSequence)
                {
                    _isAwaitingLateDatumCameraRefresh = false;
                }

                if (_disposed ||
                    refreshId != _lateDatumRefreshSequence ||
                    !string.Equals(SelectedView?.UniqueId, view.UniqueId, StringComparison.Ordinal))
                {
                    return;
                }

                if (outcome.Status == DispatchStatus.Superseded || outcome.Status == DispatchStatus.Cancelled)
                {
                    return;
                }

                if (!outcome.IsSuccess || outcome.Value == null)
                {
                    _pendingSetCamera = null;
                    _pendingSetCameraDatumMode = null;
                    StatusMessage = FormatDispatchRejectionStatus(outcome.Status);
                    if (outcome.Status == DispatchStatus.BusyRejected)
                    {
                        _hasPlacementDiagnostic = false;
                        DiagnosticMessage = "Revit is currently busy; camera alignment could not refresh after datum upgrade. Click Refresh to sync camera.";
                    }
                    else if (outcome.Status == DispatchStatus.Faulted || outcome.Status == DispatchStatus.NoActiveDocument)
                    {
                        _hasPlacementDiagnostic = false;
                        DiagnosticMessage = Scrub(outcome.ErrorMessage ?? StatusMessage);
                    }

                    return;
                }

                CameraSnapshotOutcome snapshotOutcome = outcome.Value;
                if (!snapshotOutcome.Succeeded || snapshotOutcome.Snapshot == null)
                {
                    _pendingSetCamera = null;
                    _pendingSetCameraDatumMode = null;
                    DiagnosticMessage = Scrub(snapshotOutcome.ErrorMessage ?? $"Unable to read camera for '{view.Name}'.");
                    StatusMessage = snapshotOutcome.IsViewNotFound
                        ? $"View '{view.Name}' is no longer available."
                        : "Failed to read view camera.";
                    return;
                }

                if (!string.Equals(snapshotOutcome.Snapshot.ViewUniqueId, view.UniqueId, StringComparison.Ordinal))
                {
                    return;
                }

                SetCameraPayload payload = ViewsDrawer.ApplyCameraSnapshot(snapshotOutcome.Snapshot, preservePosition: false);
                SendCameraFromViewsDrawer(payload, upgradedFrame.VerticalDatumMode);
            }
            catch (Exception ex)
            {
                if (refreshId == _lateDatumRefreshSequence)
                {
                    _isAwaitingLateDatumCameraRefresh = false;
                }

                if (!_disposed &&
                    refreshId == _lateDatumRefreshSequence &&
                    string.Equals(SelectedView?.UniqueId, view.UniqueId, StringComparison.Ordinal))
                {
                    DiagnosticMessage = Scrub(ex.Message);
                    StatusMessage = "Failed to read view camera.";
                }
            }
        }

        private string Scrub(string? text)
        {
            string activeKey = _configProvider.GetConfig().ApiKey;
            return SecretRedactor.Redact(text, activeKey);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isAwaitingLateDatumCameraRefresh = false;
            CancelActivePngCapture();
            LocateDrawer.Dispose();
            ViewsDrawer.Dispose();
            _dirtyDebounceTimer?.Dispose();
            _dirtyDebounceTimer = null;
            _pendingLoadModel = null;
            _pendingGlbBytes = null;
            _lastSentLoadModel = null;
            _lastSentGlbBytes = null;
            _pendingSetCamera = null;
            _pendingSetCameraDatumMode = null;
            _lastSentSetCamera = null;
            _lastSentSetCameraDatumMode = null;
            _pendingSetSun = null;
            _lastSentSetSun = null;
            _dispatcher.IsBusyChanged -= OnDispatcherIsBusyChanged;
            LocateDrawer.LocalOperationBusyChanged -= OnLocateLocalBusyChanged;
            ViewsDrawer.LocalOperationBusyChanged -= OnViewsLocalBusyChanged;
            LocateDrawer.PlacementUpdated -= OnLocatePlacementUpdated;
            _host.ReadyReceived -= OnHostReady;
            _host.InitializedReceived -= OnHostInitialized;
            _host.TilesStatusReceived -= OnHostTilesStatus;
            _host.InteractionModeChangedReceived -= OnHostInteractionModeChanged;
            _host.ModelMovedReceived -= OnHostModelMoved;
            _host.LotBoundaryDrawnReceived -= OnHostLotBoundaryDrawn;
            _host.StreetGradePickedReceived -= OnHostStreetGradePicked;
            _host.CameraChangedReceived -= OnHostCameraChanged;
            _host.ErrorReceived -= OnHostError;
            _host.LogReceived -= OnHostLog;
            _host.ProcessFailed -= OnHostProcessFailed;
            _host.Dispose();
        }

        private static IDisposable CreateDispatcherDebounceTimer(TimeSpan delay, Action callback)
        {
            var timer = new DispatcherTimer
            {
                Interval = delay
            };

            EventHandler? tickHandler = null;
            tickHandler = (_, __) =>
            {
                timer.Stop();
                if (tickHandler != null)
                {
                    timer.Tick -= tickHandler;
                }

                callback();
            };

            timer.Tick += tickHandler;
            timer.Start();
            return new ActionDisposable(() =>
            {
                timer.Stop();
                if (tickHandler != null)
                {
                    timer.Tick -= tickHandler;
                }
            });
        }

        private sealed class ActionDisposable : IDisposable
        {
            private Action? _onDispose;

            public ActionDisposable(Action onDispose)
            {
                _onDispose = onDispose;
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _onDispose, null)?.Invoke();
            }
        }
    }
}
