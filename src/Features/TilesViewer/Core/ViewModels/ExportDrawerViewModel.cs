using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Platform.Camera;
using Synthetic.Platform.UI;

namespace Synthetic.Features.TilesViewer.ViewModels
{
    public sealed class ExportResolutionPresetOption
    {
        public ExportResolutionPresetOption(ExportResolutionPreset preset, string label)
        {
            Preset = preset;
            Label = label;
        }

        public ExportResolutionPreset Preset { get; }
        public string Label { get; }
    }

    /// <summary>
    /// Headless <c>Core/</c> ViewModel for the <b>Export</b> inspector drawer,
    /// managing resolution presets, clamped dimensions, sticky aspect-ratio locking,
    /// Safe Frame preview state, and machine-local user preferences.
    /// </summary>
    public sealed class ExportDrawerViewModel : ViewModelBase
    {
        private readonly Action<SetSafeFramePayload> _sendSetSafeFrame;
        private readonly TilesViewerUserPrefsStore? _userPrefsStore;
        private readonly Func<string?>? _browseOutputFolder;
        private readonly Func<Task>? _exportPngAsync;
        private readonly Func<Task<bool>>? _saveFramingToViewAsync;
        private readonly Action? _resetFramingToView;
        private readonly Dictionary<string, TilesViewerExportFraming> _baselineFramingByViewId =
            new Dictionary<string, TilesViewerExportFraming>(StringComparer.Ordinal);
        private readonly Dictionary<string, TilesViewerExportFraming> _draftFramingByViewId =
            new Dictionary<string, TilesViewerExportFraming>(StringComparer.Ordinal);

        private ExportResolutionPreset _selectedPreset;
        private int _widthPx;
        private int _heightPx;
        private bool _lockAspectRatio;
        private bool _showSafeFrame;
        private string _outputFolder;
        private double _lockedAspectRatio;
        private SetSafeFramePayload _lastEmittedPayload;
        private bool _isExporting;
        private bool _isOperationBusy;
        private bool _isReadOnlySchema;
        private string? _activeViewUniqueId;
        private bool _canExportFromCoordinator;
        private string _exportStatusMessage = string.Empty;
        private string _exportErrorMessage = string.Empty;

        public ExportDrawerViewModel(
            Action<SetSafeFramePayload> sendSetSafeFrame,
            TilesViewerUserPrefsStore? userPrefsStore = null,
            Func<string?>? browseOutputFolder = null,
            Func<Task>? exportPngAsync = null,
            Func<Task<bool>>? saveFramingToViewAsync = null,
            Action? resetFramingToView = null)
        {
            _sendSetSafeFrame = sendSetSafeFrame ?? throw new ArgumentNullException(nameof(sendSetSafeFrame));
            _userPrefsStore = userPrefsStore;
            _browseOutputFolder = browseOutputFolder;
            _exportPngAsync = exportPngAsync;
            _saveFramingToViewAsync = saveFramingToViewAsync;
            _resetFramingToView = resetFramingToView;

            BrowseOutputFolderCommand = new RelayCommand(_ => ExecuteBrowseOutputFolder(), _ => !IsExporting && _browseOutputFolder != null);
            ExportPngCommand = new RelayCommand(_ => ExecuteExportPng(), _ => CanExport && _exportPngAsync != null);
            SaveFramingToViewCommand = new RelayCommand(_ => ExecuteSaveFramingToView(), _ => CanSaveFramingToView && _saveFramingToViewAsync != null);
            ResetFramingToViewCommand = new RelayCommand(_ => ExecuteResetFramingToView(), _ => CanResetFramingToView);

            PresetOptions = new[]
            {
                new ExportResolutionPresetOption(ExportResolutionPreset.Viewport, "Viewport"),
                new ExportResolutionPresetOption(ExportResolutionPreset.FullHd, "Full HD (1920\u00D71080)"),
                new ExportResolutionPresetOption(ExportResolutionPreset.UltraHd, "Ultra HD (3840\u00D72160)"),
                new ExportResolutionPresetOption(ExportResolutionPreset.Custom, "Custom")
            };

            TilesViewerUserPrefs prefs = _userPrefsStore?.Load() ?? new TilesViewerUserPrefs();
            _selectedPreset = prefs.DefaultPreset;
            _lockAspectRatio = prefs.LockAspectRatio;
            _showSafeFrame = prefs.ShowSafeFrame;
            _outputFolder = prefs.LastOutputFolder ?? string.Empty;

            switch (_selectedPreset)
            {
                case ExportResolutionPreset.FullHd:
                    _widthPx = 1920;
                    _heightPx = 1080;
                    break;
                case ExportResolutionPreset.UltraHd:
                    _widthPx = 3840;
                    _heightPx = 2160;
                    break;
                default:
                    _widthPx = TilesViewerUserPrefs.ClampWidth(prefs.CustomWidthPx);
                    _heightPx = TilesViewerUserPrefs.ClampHeight(prefs.CustomHeightPx);
                    break;
            }

            _lockedAspectRatio = (double)_widthPx / _heightPx;
            _lastEmittedPayload = BuildSafeFramePayload();
        }

        public IReadOnlyList<ExportResolutionPresetOption> PresetOptions { get; }
        public ICommand BrowseOutputFolderCommand { get; }
        public ICommand ExportPngCommand { get; }
        public ICommand SaveFramingToViewCommand { get; }
        public ICommand ResetFramingToViewCommand { get; }

        public bool IsExporting => _isExporting;
        public bool IsAdHocMode => string.IsNullOrEmpty(_activeViewUniqueId);
        public string? ActiveViewUniqueId => _activeViewUniqueId;
        public bool IsReadOnlySchema => _isReadOnlySchema;
        public bool HasUnsavedFramingChanges => _draftFramingByViewId.Count > 0;
        public bool HasActiveViewFramingChanges =>
            !IsAdHocMode && _draftFramingByViewId.ContainsKey(_activeViewUniqueId!);
        public bool ShowUnsavedFramingIndicator => HasUnsavedFramingChanges && !_isReadOnlySchema;

        public bool CanSaveFramingToView =>
            !IsAdHocMode &&
            !_isReadOnlySchema &&
            !_isExporting &&
            !_isOperationBusy &&
            HasActiveViewFramingChanges;

        public bool CanResetFramingToView =>
            !IsAdHocMode &&
            !_isReadOnlySchema &&
            !_isExporting &&
            !_isOperationBusy &&
            HasActiveViewFramingChanges;

        public string SaveFramingToViewToolTip
        {
            get
            {
                if (IsAdHocMode)
                {
                    return "Select a saved Revit 3D View to save export framing.";
                }

                if (_isReadOnlySchema)
                {
                    return "Camera sidecars use a newer read-only schema and cannot be modified.";
                }

                if (_isExporting || _isOperationBusy)
                {
                    return "Wait for the active operation or capture to finish.";
                }

                return HasActiveViewFramingChanges
                    ? "Save export framing (preset, dimensions, aspect lock) to the selected view without committing camera or sun edits."
                    : "No unsaved framing changes on the selected view.";
            }
        }

        public string ResetFramingToViewToolTip
        {
            get
            {
                if (IsAdHocMode)
                {
                    return "Select a saved Revit 3D View to reset export framing.";
                }

                if (_isReadOnlySchema)
                {
                    return "Camera sidecars use a newer read-only schema.";
                }

                if (_isExporting || _isOperationBusy)
                {
                    return "Wait for the active operation or capture to finish.";
                }

                return HasActiveViewFramingChanges
                    ? "Revert export framing to this view's saved baseline and update Safe Frame."
                    : "Export framing matches this view's saved baseline.";
            }
        }

        public bool CanExport =>
            _canExportFromCoordinator &&
            !_isExporting &&
            !string.IsNullOrWhiteSpace(_outputFolder);

        public string ExportStatusMessage => _exportStatusMessage;
        public bool HasExportStatus => !string.IsNullOrEmpty(_exportStatusMessage);

        public string ExportErrorMessage => _exportErrorMessage;
        public bool HasExportError => !string.IsNullOrEmpty(_exportErrorMessage);

        public ExportResolutionPreset SelectedPreset
        {
            get => _selectedPreset;
            set
            {
                if (_selectedPreset == value)
                {
                    return;
                }

                ExportResolutionPreset previous = _selectedPreset;
                _selectedPreset = value;

                if (value == ExportResolutionPreset.FullHd)
                {
                    _widthPx = 1920;
                    _heightPx = 1080;
                    _lockedAspectRatio = 1920.0 / 1080.0;
                }
                else if (value == ExportResolutionPreset.UltraHd)
                {
                    _widthPx = 3840;
                    _heightPx = 2160;
                    _lockedAspectRatio = 3840.0 / 2160.0;
                }
                else if (value == ExportResolutionPreset.Custom && previous == ExportResolutionPreset.Viewport)
                {
                    _lockedAspectRatio = (double)_widthPx / _heightPx;
                }

                OnPropertyChanged(nameof(SelectedPreset));
                OnPropertyChanged(nameof(WidthPx));
                OnPropertyChanged(nameof(HeightPx));
                OnPropertyChanged(nameof(AreDimensionsEditable));
                OnPropertyChanged(nameof(CanShowSafeFrame));
                OnPropertyChanged(nameof(SafeFrameToolTip));
                OnPropertyChanged(nameof(IsSafeFrameActive));

                CommitFramingEdit();
            }
        }

        public int WidthPx
        {
            get => _widthPx;
            set
            {
                int w = TilesViewerUserPrefs.ClampWidth(value);
                int h = _heightPx;

                if (_lockAspectRatio)
                {
                    if (_selectedPreset == ExportResolutionPreset.Viewport)
                    {
                        _lockedAspectRatio = (double)_widthPx / _heightPx;
                    }

                    h = (int)Math.Round(w / _lockedAspectRatio, MidpointRounding.AwayFromZero);
                    if (h < TilesViewerUserPrefs.MinHeightPx)
                    {
                        h = TilesViewerUserPrefs.MinHeightPx;
                        w = TilesViewerUserPrefs.ClampWidth((int)Math.Round(h * _lockedAspectRatio, MidpointRounding.AwayFromZero));
                    }
                    else if (h > TilesViewerUserPrefs.MaxHeightPx)
                    {
                        h = TilesViewerUserPrefs.MaxHeightPx;
                        w = TilesViewerUserPrefs.ClampWidth((int)Math.Round(h * _lockedAspectRatio, MidpointRounding.AwayFromZero));
                    }
                }

                bool dimensionsChanged = w != _widthPx || h != _heightPx;
                bool presetChanged = _selectedPreset != ExportResolutionPreset.Custom;
                if (!dimensionsChanged && !presetChanged)
                {
                    return;
                }

                _widthPx = w;
                _heightPx = h;
                if (presetChanged)
                {
                    _selectedPreset = ExportResolutionPreset.Custom;
                    OnPropertyChanged(nameof(SelectedPreset));
                    OnPropertyChanged(nameof(AreDimensionsEditable));
                    OnPropertyChanged(nameof(CanShowSafeFrame));
                    OnPropertyChanged(nameof(SafeFrameToolTip));
                    OnPropertyChanged(nameof(IsSafeFrameActive));
                }

                OnPropertyChanged(nameof(WidthPx));
                OnPropertyChanged(nameof(HeightPx));

                CommitFramingEdit();
            }
        }

        public int HeightPx
        {
            get => _heightPx;
            set
            {
                int h = TilesViewerUserPrefs.ClampHeight(value);
                int w = _widthPx;

                if (_lockAspectRatio)
                {
                    if (_selectedPreset == ExportResolutionPreset.Viewport)
                    {
                        _lockedAspectRatio = (double)_widthPx / _heightPx;
                    }

                    w = (int)Math.Round(h * _lockedAspectRatio, MidpointRounding.AwayFromZero);
                    if (w < TilesViewerUserPrefs.MinWidthPx)
                    {
                        w = TilesViewerUserPrefs.MinWidthPx;
                        h = TilesViewerUserPrefs.ClampHeight((int)Math.Round(w / _lockedAspectRatio, MidpointRounding.AwayFromZero));
                    }
                    else if (w > TilesViewerUserPrefs.MaxWidthPx)
                    {
                        w = TilesViewerUserPrefs.MaxWidthPx;
                        h = TilesViewerUserPrefs.ClampHeight((int)Math.Round(w / _lockedAspectRatio, MidpointRounding.AwayFromZero));
                    }
                }

                bool dimensionsChanged = w != _widthPx || h != _heightPx;
                bool presetChanged = _selectedPreset != ExportResolutionPreset.Custom;
                if (!dimensionsChanged && !presetChanged)
                {
                    return;
                }

                _widthPx = w;
                _heightPx = h;
                if (presetChanged)
                {
                    _selectedPreset = ExportResolutionPreset.Custom;
                    OnPropertyChanged(nameof(SelectedPreset));
                    OnPropertyChanged(nameof(AreDimensionsEditable));
                    OnPropertyChanged(nameof(CanShowSafeFrame));
                    OnPropertyChanged(nameof(SafeFrameToolTip));
                    OnPropertyChanged(nameof(IsSafeFrameActive));
                }

                OnPropertyChanged(nameof(WidthPx));
                OnPropertyChanged(nameof(HeightPx));

                CommitFramingEdit();
            }
        }

        public bool LockAspectRatio
        {
            get => _lockAspectRatio;
            set
            {
                if (SetProperty(ref _lockAspectRatio, value))
                {
                    if (value)
                    {
                        _lockedAspectRatio = (double)_widthPx / _heightPx;
                    }

                    CommitFramingEdit();
                }
            }
        }

        public bool ShowSafeFrame
        {
            get => _showSafeFrame;
            set
            {
                if (SetProperty(ref _showSafeFrame, value))
                {
                    OnPropertyChanged(nameof(IsSafeFrameActive));
                    PersistPrefs();
                    EmitSafeFrameIfChanged();
                }
            }
        }

        public string OutputFolder
        {
            get => _outputFolder;
            set
            {
                string normalized = value ?? string.Empty;
                if (SetProperty(ref _outputFolder, normalized))
                {
                    OnPropertyChanged(nameof(CanExport));
                    CommandManager.InvalidateRequerySuggested();
                    PersistPrefs();
                }
            }
        }

        public bool AreDimensionsEditable => SelectedPreset != ExportResolutionPreset.Viewport;

        public bool CanShowSafeFrame => SelectedPreset != ExportResolutionPreset.Viewport;

        public string SafeFrameToolTip => CanShowSafeFrame
            ? "Preview exact export framing over the live viewport."
            : "Safe Frame is unavailable in Viewport mode because the export matches the live viewport size.";

        public bool IsSafeFrameActive => ShowSafeFrame && SelectedPreset != ExportResolutionPreset.Viewport;

        public SetSafeFramePayload? BuildActiveSafeFramePayload() =>
            IsSafeFrameActive ? BuildSafeFramePayload() : null;

        public void SetIsExporting(bool isExporting)
        {
            if (SetProperty(ref _isExporting, isExporting, nameof(IsExporting)))
            {
                OnPropertyChanged(nameof(CanExport));
                NotifyFramingCommandStates();
            }
        }

        public void SetOperationBusy(bool isOperationBusy)
        {
            if (_isOperationBusy != isOperationBusy)
            {
                _isOperationBusy = isOperationBusy;
                NotifyFramingCommandStates();
            }
        }

        public void SetReadOnlySchema(bool isReadOnlySchema)
        {
            if (_isReadOnlySchema != isReadOnlySchema)
            {
                _isReadOnlySchema = isReadOnlySchema;
                OnPropertyChanged(nameof(IsReadOnlySchema));
                OnPropertyChanged(nameof(ShowUnsavedFramingIndicator));
                NotifyFramingCommandStates();
            }
        }

        public TilesViewerExportFraming BuildCurrentFraming() =>
            new TilesViewerExportFraming(_selectedPreset, _widthPx, _heightPx, _lockAspectRatio).Normalize();

        public void ApplyCameraContext(CameraViewsAndSidecarsOutcome? cameraContext)
        {
            if (cameraContext != null)
            {
                ViewCameraSidecarStore? store = cameraContext.SidecarStore;
                int rawVersion = store != null
                    ? Math.Max(store.StoredSchemaVersion, store.SchemaVersion)
                    : 0;
                bool isReadOnly = cameraContext.StorageState == ViewCameraSidecarStorageState.NewerSchemaVersion ||
                                  (store?.IsReadOnlySchema ?? false) ||
                                  rawVersion > ViewCameraSidecarStore.CurrentSchemaVersion;
                SetReadOnlySchema(isReadOnly);

                PopulateBaselinesFromStore(store);
                ReconcileDraftsAgainstBaselines();
            }

            if (!IsAdHocMode)
            {
                ApplyActiveViewFramingFromState();
            }

            NotifyFramingStateChanged();
        }

        public void SyncActiveView(string? viewUniqueId)
        {
            string? normalized = string.IsNullOrWhiteSpace(viewUniqueId) ? null : viewUniqueId;
            if (string.Equals(_activeViewUniqueId, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _activeViewUniqueId = normalized;
            OnPropertyChanged(nameof(ActiveViewUniqueId));
            OnPropertyChanged(nameof(IsAdHocMode));

            ApplyActiveViewFramingFromState();
            NotifyFramingStateChanged();
        }

        public void ResetActiveViewFramingToBaseline()
        {
            if (IsAdHocMode || _isReadOnlySchema || _isExporting || _isOperationBusy)
            {
                return;
            }

            _draftFramingByViewId.Remove(_activeViewUniqueId!);
            ApplyActiveViewFramingFromState();
            NotifyFramingStateChanged();
        }

        public void DiscardUnsavedFramingChanges()
        {
            _draftFramingByViewId.Clear();
            ApplyActiveViewFramingFromState();
            NotifyFramingStateChanged();
        }

        public void ApplyFramingDraftsToStore(ViewCameraSidecarStore store)
        {
            if (store == null)
            {
                throw new ArgumentNullException(nameof(store));
            }

            foreach (KeyValuePair<string, TilesViewerExportFraming> kvp in _draftFramingByViewId)
            {
                if (!store.Sidecars.TryGetValue(kvp.Key, out ViewCameraSidecar? sidecar) || sidecar == null)
                {
                    sidecar = new ViewCameraSidecar();
                    store.Sidecars[kvp.Key] = sidecar;
                }

                sidecar.Extensions[ViewsDrawerViewModel.TilesViewerExtensionKey] =
                    TilesViewerExportFramingSerializer.Serialize(kvp.Value);
            }
        }

        public void MarkViewFramingSaved(string viewUniqueId, TilesViewerExportFraming savedFraming)
        {
            if (string.IsNullOrWhiteSpace(viewUniqueId) || savedFraming == null)
            {
                return;
            }

            _baselineFramingByViewId[viewUniqueId] = savedFraming.Normalize();
            _draftFramingByViewId.Remove(viewUniqueId);
            if (string.Equals(_activeViewUniqueId, viewUniqueId, StringComparison.Ordinal))
            {
                ApplyActiveViewFramingFromState();
            }

            NotifyFramingStateChanged();
        }

        public void MarkFramingSaved(ViewCameraSidecarStore savedStore)
        {
            if (savedStore == null)
            {
                throw new ArgumentNullException(nameof(savedStore));
            }

            PopulateBaselinesFromStore(savedStore);
            _draftFramingByViewId.Clear();
            if (!IsAdHocMode)
            {
                ApplyActiveViewFramingFromState();
            }

            NotifyFramingStateChanged();
        }

        public void UpdateExportPreconditions(
            bool isCoordinatorExporting,
            bool isRevitBusy,
            bool isHostInitialized,
            bool isHostFaulted,
            bool hasLoadedModel)
        {
            bool next = !isCoordinatorExporting &&
                        !isRevitBusy &&
                        isHostInitialized &&
                        !isHostFaulted &&
                        hasLoadedModel;
            if (_canExportFromCoordinator != next)
            {
                _canExportFromCoordinator = next;
                OnPropertyChanged(nameof(CanExport));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public void SetExportStatus(string? message)
        {
            string normalized = message ?? string.Empty;
            if (SetProperty(ref _exportStatusMessage, normalized, nameof(ExportStatusMessage)))
            {
                OnPropertyChanged(nameof(HasExportStatus));
            }
        }

        public void SetExportError(string? message)
        {
            string normalized = message ?? string.Empty;
            if (SetProperty(ref _exportErrorMessage, normalized, nameof(ExportErrorMessage)))
            {
                OnPropertyChanged(nameof(HasExportError));
            }
        }

        public void ClearMessages()
        {
            SetExportStatus(string.Empty);
            SetExportError(string.Empty);
        }

        public void PersistCurrentPrefs() => PersistPrefs();

        private void ExecuteBrowseOutputFolder()
        {
            string? selected = _browseOutputFolder?.Invoke();
            if (!string.IsNullOrWhiteSpace(selected))
            {
                ClearMessages();
                OutputFolder = selected!;
            }
        }

        private async void ExecuteExportPng()
        {
            if (_exportPngAsync == null)
            {
                return;
            }

            try
            {
                await _exportPngAsync();
            }
            catch (Exception ex)
            {
                SetExportError(ex.Message);
            }
        }

        private async void ExecuteSaveFramingToView()
        {
            if (_saveFramingToViewAsync == null || !CanSaveFramingToView)
            {
                return;
            }

            try
            {
                await _saveFramingToViewAsync();
            }
            catch (Exception ex)
            {
                SetExportError(ex.Message);
            }
        }

        private void ExecuteResetFramingToView()
        {
            if (!CanResetFramingToView)
            {
                return;
            }

            if (_resetFramingToView != null)
            {
                _resetFramingToView();
            }
            else
            {
                ResetActiveViewFramingToBaseline();
            }
        }

        public SetSafeFramePayload BuildSafeFramePayload() => new SetSafeFramePayload
        {
            Enabled = IsSafeFrameActive,
            TargetWidthPx = _widthPx,
            TargetHeightPx = _heightPx,
            Preset = ToContractPreset(_selectedPreset)
        };

        private static string ToContractPreset(ExportResolutionPreset preset) => preset switch
        {
            ExportResolutionPreset.Viewport => SafeFramePresets.Viewport,
            ExportResolutionPreset.FullHd => SafeFramePresets.FullHd,
            ExportResolutionPreset.UltraHd => SafeFramePresets.UltraHd,
            ExportResolutionPreset.Custom => SafeFramePresets.Custom,
            _ => SafeFramePresets.Custom
        };

        private void EmitSafeFrameIfChanged()
        {
            SetSafeFramePayload next = BuildSafeFramePayload();
            if (!next.Enabled && !_lastEmittedPayload.Enabled)
            {
                return;
            }

            if (next.Enabled == _lastEmittedPayload.Enabled &&
                next.TargetWidthPx == _lastEmittedPayload.TargetWidthPx &&
                next.TargetHeightPx == _lastEmittedPayload.TargetHeightPx &&
                string.Equals(next.Preset, _lastEmittedPayload.Preset, StringComparison.Ordinal))
            {
                return;
            }

            _lastEmittedPayload = next;
            _sendSetSafeFrame(next);
        }

        private void PopulateBaselinesFromStore(ViewCameraSidecarStore? store)
        {
            _baselineFramingByViewId.Clear();
            if (store?.Sidecars == null)
            {
                return;
            }

            foreach (KeyValuePair<string, ViewCameraSidecar> kvp in store.Sidecars)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value?.Extensions == null)
                {
                    continue;
                }

                if (kvp.Value.Extensions.TryGetValue(ViewsDrawerViewModel.TilesViewerExtensionKey, out string? rawJson) &&
                    TilesViewerExportFramingSerializer.TryDeserialize(rawJson, out TilesViewerExportFraming? framing, out _) &&
                    framing != null)
                {
                    _baselineFramingByViewId[kvp.Key] = framing;
                }
            }
        }

        private void ReconcileDraftsAgainstBaselines()
        {
            if (_draftFramingByViewId.Count == 0)
            {
                return;
            }

            var toRemove = new List<string>();
            foreach (KeyValuePair<string, TilesViewerExportFraming> kvp in _draftFramingByViewId)
            {
                if (TilesViewerExportFraming.AreEquivalent(kvp.Value, GetEffectiveBaselineFraming(kvp.Key)))
                {
                    toRemove.Add(kvp.Key);
                }
            }

            foreach (string key in toRemove)
            {
                _draftFramingByViewId.Remove(key);
            }
        }

        private TilesViewerExportFraming GetEffectiveBaselineFraming(string viewUniqueId)
        {
            if (_baselineFramingByViewId.TryGetValue(viewUniqueId, out TilesViewerExportFraming? baseline))
            {
                return baseline.Normalize();
            }

            return TilesViewerExportFraming.FromUserPrefs(_userPrefsStore?.Load());
        }

        private void ApplyActiveViewFramingFromState()
        {
            TilesViewerExportFraming target;
            if (IsAdHocMode)
            {
                target = TilesViewerExportFraming.FromUserPrefs(_userPrefsStore?.Load());
            }
            else if (_draftFramingByViewId.TryGetValue(_activeViewUniqueId!, out TilesViewerExportFraming? draft))
            {
                target = draft.Normalize();
            }
            else
            {
                target = GetEffectiveBaselineFraming(_activeViewUniqueId!);
            }

            ApplyFramingValues(target);
            EmitSafeFrameIfChanged();
        }

        private void ApplyFramingValues(TilesViewerExportFraming framing)
        {
            TilesViewerExportFraming normalized = framing.Normalize();
            _selectedPreset = normalized.Preset;
            _widthPx = normalized.WidthPx;
            _heightPx = normalized.HeightPx;
            _lockAspectRatio = normalized.LockAspectRatio;
            _lockedAspectRatio = (double)_widthPx / _heightPx;

            OnPropertyChanged(nameof(SelectedPreset));
            OnPropertyChanged(nameof(WidthPx));
            OnPropertyChanged(nameof(HeightPx));
            OnPropertyChanged(nameof(LockAspectRatio));
            OnPropertyChanged(nameof(AreDimensionsEditable));
            OnPropertyChanged(nameof(CanShowSafeFrame));
            OnPropertyChanged(nameof(SafeFrameToolTip));
            OnPropertyChanged(nameof(IsSafeFrameActive));
        }

        private void CommitFramingEdit()
        {
            if (IsAdHocMode)
            {
                PersistPrefs();
            }
            else
            {
                TilesViewerExportFraming current = BuildCurrentFraming();
                TilesViewerExportFraming baseline = GetEffectiveBaselineFraming(_activeViewUniqueId!);
                if (TilesViewerExportFraming.AreEquivalent(current, baseline))
                {
                    _draftFramingByViewId.Remove(_activeViewUniqueId!);
                }
                else
                {
                    _draftFramingByViewId[_activeViewUniqueId!] = current;
                }

                NotifyFramingStateChanged();
            }

            EmitSafeFrameIfChanged();
        }

        private void NotifyFramingStateChanged()
        {
            OnPropertyChanged(nameof(HasUnsavedFramingChanges));
            OnPropertyChanged(nameof(HasActiveViewFramingChanges));
            OnPropertyChanged(nameof(ShowUnsavedFramingIndicator));
            NotifyFramingCommandStates();
        }

        private void NotifyFramingCommandStates()
        {
            OnPropertyChanged(nameof(CanSaveFramingToView));
            OnPropertyChanged(nameof(CanResetFramingToView));
            OnPropertyChanged(nameof(SaveFramingToViewToolTip));
            OnPropertyChanged(nameof(ResetFramingToViewToolTip));
            CommandManager.InvalidateRequerySuggested();
        }

        private void PersistPrefs()
        {
            if (_userPrefsStore == null)
            {
                return;
            }

            if (IsAdHocMode)
            {
                _userPrefsStore.TrySave(new TilesViewerUserPrefs
                {
                    LastOutputFolder = _outputFolder,
                    DefaultPreset = _selectedPreset,
                    CustomWidthPx = _widthPx,
                    CustomHeightPx = _heightPx,
                    LockAspectRatio = _lockAspectRatio,
                    ShowSafeFrame = _showSafeFrame
                });
                return;
            }

            TilesViewerUserPrefs existing = _userPrefsStore.Load();
            existing.LastOutputFolder = _outputFolder;
            existing.ShowSafeFrame = _showSafeFrame;
            _userPrefsStore.TrySave(existing);
        }
    }
}
