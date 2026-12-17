using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.UI;

namespace Synthetic.Features.TilesViewer.ViewModels
{
    public enum LocateStatusBadge
    {
        NotYetLocated = 0,
        Located = 1,
        RevitLocationChanged = 2,
        NeedsReview = 3
    }

    /// <summary>
    /// ViewModel for the docked Right Inspector Rail (<c>LocateDrawerView.xaml</c>),
    /// managing draft geolocation edits, live matrix-only <c>updatePlacement</c> IPC,
    /// and Save / Reset / Clear persistence over <see cref="ICoalescedRevitDispatcher{TAdapter}"/>.
    /// </summary>
    public sealed class LocateDrawerViewModel : ViewModelBase
    {
        private const double BostonFallbackLatitudeDegrees = 42.36;
        private const double BostonFallbackLongitudeDegrees = -71.06;

        private readonly ICoalescedRevitDispatcher<IRevitTilesViewerAdapter> _dispatcher;
        private readonly I3DTilesViewerHost _host;
        private readonly IUserPromptService? _promptService;
        private readonly Func<string?, string> _scrub;
        private readonly Action<string>? _setStatus;
        private readonly Func<bool> _isDisposed;

        private GeolocationReadContextOutcome? _latestGeoContext;
        private GeolocationAnchor? _savedAnchor;
        private GeolocationAnchor? _initialSeedAnchor;
        private GeolocationAnchor? _draftAnchor;

        private bool _hasContext;
        private bool _hasSavedAnchor;
        private bool _isDirty;
        private bool _isCorruptAnchor;
        private bool _isNewerSchemaVersion;
        private int _storedSchemaVersion;
        private bool _isRevitBusy;
        private bool _isLocalOperationBusy;
        private bool _isSharedRevitBusy;
        private bool _suppressDraftUpdates;
        private double _trueNorthAngleDegrees;
        private string _trueNorthAngleText = "0.0";
        private LocateStatusBadge _statusBadgeKind = LocateStatusBadge.NotYetLocated;
        private string _statusBadgeText = "Not Yet Located";
        private string _errorBannerMessage = string.Empty;
        private string _schemaWarningBannerMessage = string.Empty;
        private bool _nativeDrifted;
        private string _driftBannerMessage = string.Empty;

        public LocateDrawerViewModel(
            ICoalescedRevitDispatcher<IRevitTilesViewerAdapter> dispatcher,
            I3DTilesViewerHost host,
            IUserPromptService? promptService = null,
            Func<string?, string>? scrub = null,
            Action<string>? setStatus = null,
            Func<bool>? isDisposed = null)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _promptService = promptService;
            _scrub = scrub ?? (s => s ?? string.Empty);
            _setStatus = setStatus;
            _isDisposed = isDisposed ?? (() => false);

            SaveLocationCommand = new RelayCommand(
                _ => _ = SaveLocationAsync(),
                _ => CanEditLocation && IsDirty && !IsRevitBusy);
            SyncToRevitCommand = new RelayCommand(
                _ => _ = SyncToRevitAsync(),
                _ => CanEditLocation && HasSavedAnchor && !IsDirty && !IsRevitBusy);
            ResetLocationCommand = new RelayCommand(
                _ => ResetLocation(),
                _ => CanEditLocation && IsDirty && !IsRevitBusy);
            ClearSavedLocationCommand = new RelayCommand(
                _ => _ = ClearSavedLocationAsync(),
                _ => (HasSavedAnchor || IsReadOnlySchema) && !IsRevitBusy);
            KeepSyntheticCommand = new RelayCommand(
                _ => _ = KeepSyntheticAsync(),
                _ => CanEditLocation && HasSavedAnchor && NativeDrifted && !IsDirty && !IsRevitBusy);
            AdoptRevitChangesCommand = new RelayCommand(
                _ => AdoptRevitChanges(),
                _ => CanEditLocation && HasSavedAnchor && NativeDrifted && !IsRevitBusy);
        }

        public ICommand SaveLocationCommand { get; }
        public ICommand SyncToRevitCommand { get; }
        public ICommand ResetLocationCommand { get; }
        public ICommand ClearSavedLocationCommand { get; }
        public ICommand KeepSyntheticCommand { get; }
        public ICommand AdoptRevitChangesCommand { get; }

        public string SharedCoordinatesCalloutText =>
            "Geolocation Anchor binds to Revit's active Shared Site without moving Revit model geometry.";

        public string SyncToRevitToolTip
        {
            get
            {
                if (IsNewerSchemaVersion)
                {
                    return $"Cannot sync a newer-schema Geolocation Anchor (Schema v{StoredSchemaVersion} > v{GeolocationAnchor.CurrentSchemaVersion}).";
                }

                if (IsCorruptAnchor)
                {
                    return "Cannot sync a corrupt Geolocation Anchor. Clear the saved location first.";
                }

                if (IsDirty || !HasSavedAnchor)
                {
                    return "Save location first before syncing to Revit Site";
                }

                return "Push saved Geolocation Anchor to native Revit SiteLocation and ActiveProjectLocation";
            }
        }

        public bool HasSavedAnchor
        {
            get => _hasSavedAnchor;
            private set
            {
                if (SetProperty(ref _hasSavedAnchor, value))
                {
                    OnPropertyChanged(nameof(SyncToRevitToolTip));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsDirty
        {
            get => _isDirty;
            private set
            {
                if (SetProperty(ref _isDirty, value))
                {
                    OnPropertyChanged(nameof(SyncToRevitToolTip));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsCorruptAnchor
        {
            get => _isCorruptAnchor;
            private set
            {
                if (SetProperty(ref _isCorruptAnchor, value))
                {
                    NotifySchemaStateChanged();
                }
            }
        }

        public bool IsNewerSchemaVersion
        {
            get => _isNewerSchemaVersion;
            private set
            {
                if (SetProperty(ref _isNewerSchemaVersion, value))
                {
                    NotifySchemaStateChanged();
                }
            }
        }

        public int StoredSchemaVersion
        {
            get => _storedSchemaVersion;
            private set => SetProperty(ref _storedSchemaVersion, value);
        }

        public bool IsReadOnlySchema => IsCorruptAnchor || IsNewerSchemaVersion;

        internal event EventHandler? LocalOperationBusyChanged;
        internal event Action<TilesViewerPlacementOutcome>? PlacementUpdated;

        internal bool IsLocalOperationBusy => _isLocalOperationBusy;

        public bool IsRevitBusy
        {
            get => _isRevitBusy;
            internal set
            {
                if (SetProperty(ref _isRevitBusy, value))
                {
                    OnPropertyChanged(nameof(CanAcquireLocation));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        internal void SetSharedRevitBusy(bool busy)
        {
            if (_isSharedRevitBusy != busy)
            {
                _isSharedRevitBusy = busy;
                IsRevitBusy = _isLocalOperationBusy || _isSharedRevitBusy;
            }
        }

        private void SetLocalOperationBusy(bool busy)
        {
            if (_isLocalOperationBusy != busy)
            {
                _isLocalOperationBusy = busy;
                IsRevitBusy = _isLocalOperationBusy || _isSharedRevitBusy;
                LocalOperationBusyChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool CanEditLocation => _hasContext && !IsReadOnlySchema;
        public bool CanAcquireLocation => CanEditLocation && !IsRevitBusy;

        public string SchemaWarningBannerMessage
        {
            get => _schemaWarningBannerMessage;
            private set
            {
                if (SetProperty(ref _schemaWarningBannerMessage, value))
                {
                    OnPropertyChanged(nameof(HasSchemaWarningBanner));
                }
            }
        }

        public bool HasSchemaWarningBanner => !string.IsNullOrEmpty(SchemaWarningBannerMessage);

        public bool NativeDrifted
        {
            get => _nativeDrifted;
            private set
            {
                if (SetProperty(ref _nativeDrifted, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public string DriftBannerMessage
        {
            get => _driftBannerMessage;
            private set => SetProperty(ref _driftBannerMessage, value);
        }

        private void NotifySchemaStateChanged()
        {
            OnPropertyChanged(nameof(IsReadOnlySchema));
            OnPropertyChanged(nameof(CanEditLocation));
            OnPropertyChanged(nameof(CanAcquireLocation));
            OnPropertyChanged(nameof(SyncToRevitToolTip));
            CommandManager.InvalidateRequerySuggested();
        }

        public LocateStatusBadge StatusBadgeKind
        {
            get => _statusBadgeKind;
            private set => SetProperty(ref _statusBadgeKind, value);
        }

        public string StatusBadgeText
        {
            get => _statusBadgeText;
            private set => SetProperty(ref _statusBadgeText, value);
        }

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

        public double TrueNorthAngleDegrees
        {
            get => _trueNorthAngleDegrees;
            set
            {
                double normalized = NormalizeAngleDegrees(value);
                if (SetProperty(ref _trueNorthAngleDegrees, normalized))
                {
                    string formatted = FormatAngle(normalized);
                    if (!string.Equals(_trueNorthAngleText, formatted, StringComparison.Ordinal))
                    {
                        _trueNorthAngleText = formatted;
                        OnPropertyChanged(nameof(TrueNorthAngleText));
                    }

                    if (!_suppressDraftUpdates && _draftAnchor != null && CanEditLocation)
                    {
                        _draftAnchor.TrueNorthAngleDegrees = normalized;
                        IsDirty = true;
                        PushPlacementUpdate(flyTo: false);
                    }
                }
            }
        }

        public string TrueNorthAngleText
        {
            get => _trueNorthAngleText;
            set
            {
                if (string.Equals(_trueNorthAngleText, value, StringComparison.Ordinal))
                {
                    return;
                }

                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
                    !double.IsNaN(parsed) &&
                    !double.IsInfinity(parsed))
                {
                    TrueNorthAngleDegrees = parsed;
                }
                else
                {
                    _trueNorthAngleText = FormatAngle(_trueNorthAngleDegrees);
                    OnPropertyChanged(nameof(TrueNorthAngleText));
                }
            }
        }

        public string CoordinatesSummary
        {
            get
            {
                if (_draftAnchor == null)
                {
                    return "No location coordinates available.";
                }

                return string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:F6}°, {1:F6}°",
                    _draftAnchor.LatitudeDegrees,
                    _draftAnchor.LongitudeDegrees);
            }
        }

        public void ApplyContext(TilesViewerDocumentContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));

            _latestGeoContext = context.GeolocationContext;
            _hasContext = _latestGeoContext != null && _latestGeoContext.Succeeded;
            OnPropertyChanged(nameof(CanEditLocation));

            if (!_hasContext || _latestGeoContext == null)
            {
                IsCorruptAnchor = false;
                IsNewerSchemaVersion = false;
                StoredSchemaVersion = 0;
                SchemaWarningBannerMessage = string.Empty;
                HasSavedAnchor = false;
                UpdateStatusBadge();
                return;
            }

            if (_latestGeoContext.StorageState == GeolocationStorageState.CorruptAnchor)
            {
                IsCorruptAnchor = true;
                IsNewerSchemaVersion = false;
                StoredSchemaVersion = 0;
                HasSavedAnchor = false;
                IsDirty = false;
                _savedAnchor = null;
                _initialSeedAnchor = null;
                SchemaWarningBannerMessage =
                    "Saved Geolocation Anchor is corrupt. Previewing at Boston fallback — clear saved location to reset and re-locate.";
                SetDraftAnchor(TilesViewerPlacementBuilder.CreateBostonFallbackAnchor(_latestGeoContext));
                UpdateStatusBadge();
                return;
            }

            if (_latestGeoContext.StorageState == GeolocationStorageState.NewerSchemaVersion ||
                _latestGeoContext.StoredSchemaVersion > GeolocationAnchor.CurrentSchemaVersion)
            {
                int version = _latestGeoContext.StoredSchemaVersion > 0
                    ? _latestGeoContext.StoredSchemaVersion
                    : _latestGeoContext.StoredAnchor?.SchemaVersion ?? (GeolocationAnchor.CurrentSchemaVersion + 1);
                IsCorruptAnchor = false;
                IsNewerSchemaVersion = true;
                StoredSchemaVersion = version;
                HasSavedAnchor = false;
                IsDirty = false;
                _savedAnchor = null;
                _initialSeedAnchor = null;
                SchemaWarningBannerMessage =
                    $"Read-only: Saved Geolocation Anchor uses Schema v{version} (> v{GeolocationAnchor.CurrentSchemaVersion}). Update Synthetic to edit, or clear saved location (permanent data loss).";
                SetDraftAnchor(TilesViewerPlacementBuilder.CreateBostonFallbackAnchor(_latestGeoContext));
                UpdateStatusBadge();
                return;
            }

            IsCorruptAnchor = false;
            IsNewerSchemaVersion = false;
            StoredSchemaVersion = _latestGeoContext.StoredSchemaVersion;
            SchemaWarningBannerMessage = string.Empty;

            if (_latestGeoContext.StorageState == GeolocationStorageState.Valid &&
                _latestGeoContext.StoredAnchor != null)
            {
                _savedAnchor = _latestGeoContext.StoredAnchor.Clone();
                HasSavedAnchor = true;
                if (!IsDirty || _draftAnchor == null)
                {
                    SetDraftAnchor(_savedAnchor.Clone());
                }
            }
            else
            {
                _savedAnchor = null;
                HasSavedAnchor = false;
                if (_initialSeedAnchor == null)
                {
                    _initialSeedAnchor = CreateSeedAnchor(_latestGeoContext);
                }

                if (!IsDirty || _draftAnchor == null)
                {
                    SetDraftAnchor(_initialSeedAnchor.Clone());
                }
            }

            UpdateStatusBadge();
        }

        public TilesViewerPlacementOutcome BuildCurrentPlacement()
        {
            return TilesViewerPlacementBuilder.BuildForAnchor(_latestGeoContext, IsDirty ? _draftAnchor : null);
        }

        public async Task<bool> SaveLocationAsync()
        {
            if (!CanEditLocation || _draftAnchor == null || IsRevitBusy || _isDisposed())
            {
                return false;
            }

            ErrorBannerMessage = string.Empty;
            SetLocalOperationBusy(true);
            try
            {
                GeolocationAnchor toSave = _draftAnchor.Clone();
                if (_latestGeoContext != null && _latestGeoContext.Succeeded && !_latestGeoContext.IsUnsupportedDocument)
                {
                    toSave.NativeBaseline = GeolocationDriftDetector.CreateBaseline(_latestGeoContext);
                }

                RevitDispatchOutcome<TilesViewerGeolocationMutationOutcome> dispatchOutcome =
                    await _dispatcher.DispatchAsync<GeolocationAnchor, TilesViewerGeolocationMutationOutcome>(
                        toSave,
                        (adapter, anchor, _, __) => adapter.SaveGeolocationAnchor(anchor),
                        RevitDispatchMode.RejectIfBusy);

                if (_isDisposed())
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value == null)
                {
                    if (dispatchOutcome.Status == DispatchStatus.BusyRejected)
                    {
                        ErrorBannerMessage = "Revit is currently busy. Your uncommitted Locate edits are preserved — try Save Location again when Revit is idle.";
                        _setStatus?.Invoke("Revit is busy; uncommitted Locate edits preserved.");
                    }
                    else
                    {
                        ErrorBannerMessage = _scrub(dispatchOutcome.ErrorMessage ?? "Unable to save Geolocation Anchor.");
                    }

                    return false;
                }

                TilesViewerGeolocationMutationOutcome result = dispatchOutcome.Value;
                if (!result.Mutation.Succeeded)
                {
                    ErrorBannerMessage = _scrub(result.Mutation.ErrorMessage ?? "Failed to save Geolocation Anchor.");
                    return false;
                }

                IsDirty = false;
                if (result.RefreshedContext != null)
                {
                    ApplyContext(result.RefreshedContext);
                }
                else
                {
                    _savedAnchor = toSave;
                    HasSavedAnchor = true;
                    UpdateStatusBadge();
                }

                PlacementUpdated?.Invoke(BuildCurrentPlacement());
                _setStatus?.Invoke("Geolocation Anchor saved.");
                return true;
            }
            catch (Exception ex)
            {
                if (!_isDisposed())
                {
                    ErrorBannerMessage = _scrub(ex.Message);
                }

                return false;
            }
            finally
            {
                SetLocalOperationBusy(false);
            }
        }

        public void ResetLocation()
        {
            if (!CanEditLocation || !IsDirty || IsRevitBusy)
            {
                return;
            }

            GeolocationAnchor? baseline = _savedAnchor ?? _initialSeedAnchor;
            if (baseline == null)
            {
                return;
            }

            ErrorBannerMessage = string.Empty;
            SetDraftAnchor(baseline.Clone());
            IsDirty = false;
            UpdateStatusBadge();
            PushPlacementUpdate(flyTo: false);
            _setStatus?.Invoke("Reverted unsaved Locate edits.");
        }

        public async Task<bool> ClearSavedLocationAsync()
        {
            if ((!HasSavedAnchor && !IsReadOnlySchema) || IsRevitBusy || _isDisposed())
            {
                return false;
            }

            if (_promptService != null)
            {
                string message;
                string title;
                if (IsNewerSchemaVersion)
                {
                    message = $"This project stores a newer Geolocation Anchor (Schema v{StoredSchemaVersion} > v{GeolocationAnchor.CurrentSchemaVersion}). Clearing it will permanently delete data created by a newer version of Synthetic.\n\nAre you sure you want to clear it?";
                    title = "Clear Newer-Schema Geolocation Anchor";
                }
                else if (IsCorruptAnchor)
                {
                    message = "Clear the corrupt Geolocation Anchor from this Revit project? After clearing, you can locate and save a new anchor.";
                    title = "Clear Saved Location";
                }
                else
                {
                    message = "Clear the saved Geolocation Anchor from this Revit project?";
                    title = "Clear Saved Location";
                }

                if (!_promptService.ConfirmAction(message, title))
                {
                    return false;
                }
            }

            ErrorBannerMessage = string.Empty;
            SetLocalOperationBusy(true);
            try
            {
                RevitDispatchOutcome<TilesViewerGeolocationMutationOutcome> dispatchOutcome =
                    await _dispatcher.DispatchAsync<object?, TilesViewerGeolocationMutationOutcome>(
                        null,
                        (adapter, _, __, ___) => adapter.DeleteGeolocationAnchor(),
                        RevitDispatchMode.RejectIfBusy);

                if (_isDisposed())
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value == null)
                {
                    if (dispatchOutcome.Status == DispatchStatus.BusyRejected)
                    {
                        ErrorBannerMessage = "Revit is currently busy. Saved location was not cleared — try again when Revit is idle.";
                        _setStatus?.Invoke("Revit is busy; try again.");
                    }
                    else
                    {
                        ErrorBannerMessage = _scrub(dispatchOutcome.ErrorMessage ?? "Unable to clear Geolocation Anchor.");
                    }

                    return false;
                }

                TilesViewerGeolocationMutationOutcome result = dispatchOutcome.Value;
                if (!result.Mutation.Succeeded)
                {
                    ErrorBannerMessage = _scrub(result.Mutation.ErrorMessage ?? "Failed to clear Geolocation Anchor.");
                    return false;
                }

                IsDirty = false;
                HasSavedAnchor = false;
                _savedAnchor = null;
                _initialSeedAnchor = null;
                IsCorruptAnchor = false;
                IsNewerSchemaVersion = false;
                StoredSchemaVersion = 0;
                SchemaWarningBannerMessage = string.Empty;

                if (result.RefreshedContext != null)
                {
                    ApplyContext(result.RefreshedContext);
                }
                else
                {
                    UpdateStatusBadge();
                }

                PushPlacementUpdate(flyTo: false);
                _setStatus?.Invoke("Cleared saved Geolocation Anchor.");
                return true;
            }
            catch (Exception ex)
            {
                if (!_isDisposed())
                {
                    ErrorBannerMessage = _scrub(ex.Message);
                }

                return false;
            }
            finally
            {
                SetLocalOperationBusy(false);
            }
        }

        public async Task<bool> KeepSyntheticAsync()
        {
            if (!CanEditLocation || !HasSavedAnchor || !NativeDrifted || IsDirty ||
                _savedAnchor == null || _latestGeoContext == null || IsRevitBusy || _isDisposed())
            {
                return false;
            }

            ErrorBannerMessage = string.Empty;
            SetLocalOperationBusy(true);
            try
            {
                GeolocationAnchor updated = _savedAnchor.Clone();
                updated.NativeBaseline = GeolocationDriftDetector.CreateBaseline(_latestGeoContext);
                updated.SavedUtc = DateTime.UtcNow;

                RevitDispatchOutcome<TilesViewerGeolocationMutationOutcome> dispatchOutcome =
                    await _dispatcher.DispatchAsync<GeolocationAnchor, TilesViewerGeolocationMutationOutcome>(
                        updated,
                        (adapter, anchor, _, __) => adapter.SaveGeolocationAnchor(anchor),
                        RevitDispatchMode.RejectIfBusy);

                if (_isDisposed())
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value == null)
                {
                    if (dispatchOutcome.Status == DispatchStatus.BusyRejected)
                    {
                        ErrorBannerMessage = "Revit is currently busy. Uncommitted state is preserved — try Keep Synthetic again when Revit is idle.";
                        _setStatus?.Invoke("Revit is busy; try again.");
                    }
                    else
                    {
                        ErrorBannerMessage = _scrub(dispatchOutcome.ErrorMessage ?? "Failed to update native Revit baseline.");
                    }

                    return false;
                }

                TilesViewerGeolocationMutationOutcome result = dispatchOutcome.Value;
                if (!result.Mutation.Succeeded)
                {
                    ErrorBannerMessage = _scrub(result.Mutation.ErrorMessage ?? "Failed to update native Revit baseline.");
                    return false;
                }

                if (result.RefreshedContext != null)
                {
                    ApplyContext(result.RefreshedContext);
                }
                else
                {
                    _savedAnchor = updated;
                    UpdateStatusBadge();
                }

                _setStatus?.Invoke("Kept Synthetic anchor and updated native Revit baseline.");
                return true;
            }
            catch (Exception ex)
            {
                if (!_isDisposed())
                {
                    ErrorBannerMessage = _scrub(ex.Message);
                }

                return false;
            }
            finally
            {
                SetLocalOperationBusy(false);
            }
        }

        public async Task<bool> SyncToRevitAsync()
        {
            if (!CanEditLocation || !HasSavedAnchor || IsDirty ||
                _savedAnchor == null || _latestGeoContext == null || IsRevitBusy || _isDisposed())
            {
                return false;
            }

            GeolocationAnchor anchor = _savedAnchor.Clone();
            GeolocationSyncPreflight preflight = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                _latestGeoContext,
                HasSavedAnchor,
                IsDirty,
                _latestGeoContext.StoredSchemaVersion);

            if (!preflight.CanSync)
            {
                ErrorBannerMessage = _scrub(preflight.BlockReason ?? "Cannot sync Geolocation Anchor to Revit.");
                return false;
            }

            if (_promptService != null &&
                !_promptService.ConfirmAction(preflight.ConfirmationMessage, "Sync Geolocation to Revit"))
            {
                return false;
            }

            ErrorBannerMessage = string.Empty;
            SetLocalOperationBusy(true);
            try
            {
                RevitDispatchOutcome<TilesViewerGeolocationSyncOutcome> dispatchOutcome =
                    await _dispatcher.DispatchAsync<GeolocationAnchor, TilesViewerGeolocationSyncOutcome>(
                        anchor,
                        (adapter, payload, _, __) => adapter.SyncGeolocationToRevit(payload),
                        RevitDispatchMode.RejectIfBusy);

                if (_isDisposed())
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value == null)
                {
                    if (dispatchOutcome.Status == DispatchStatus.BusyRejected)
                    {
                        ErrorBannerMessage = "Revit is currently busy. Saved location is preserved — try Sync to Revit again when Revit is idle.";
                        _setStatus?.Invoke("Revit is busy; try again.");
                    }
                    else
                    {
                        ErrorBannerMessage = _scrub(dispatchOutcome.ErrorMessage ?? "Unable to sync Geolocation Anchor to Revit.");
                    }

                    return false;
                }

                TilesViewerGeolocationSyncOutcome result = dispatchOutcome.Value;
                if (!result.Sync.Succeeded)
                {
                    ErrorBannerMessage = _scrub(result.Sync.ErrorMessage ?? "Failed to sync Geolocation Anchor to Revit.");
                    return false;
                }

                IsDirty = false;
                if (result.RefreshedContext != null)
                {
                    ApplyContext(result.RefreshedContext);
                }
                else if (result.Sync.UpdatedAnchor != null)
                {
                    _savedAnchor = result.Sync.UpdatedAnchor.Clone();
                    SetDraftAnchor(_savedAnchor.Clone());
                    UpdateStatusBadge();
                }

                PlacementUpdated?.Invoke(BuildCurrentPlacement());
                _setStatus?.Invoke("Synced Geolocation Anchor to native Revit SiteLocation and ActiveProjectLocation.");
                return true;
            }
            catch (Exception ex)
            {
                if (!_isDisposed())
                {
                    ErrorBannerMessage = _scrub(ex.Message);
                }

                return false;
            }
            finally
            {
                SetLocalOperationBusy(false);
            }
        }

        public bool AdoptRevitChanges()
        {
            if (!CanEditLocation || !HasSavedAnchor || !NativeDrifted ||
                _latestGeoContext == null || _draftAnchor == null || IsRevitBusy)
            {
                return false;
            }

            if (IsDirty && _promptService != null)
            {
                bool confirmed = _promptService.ConfirmAction(
                    "You have unsaved Locate edits. Adopting Revit changes will overwrite your uncommitted location and True North edits while preserving Lot Boundaries.\n\nContinue?",
                    "Adopt Revit Changes");
                if (!confirmed)
                {
                    return false;
                }
            }

            ErrorBannerMessage = string.Empty;
            GeolocationAnchor adopted = _draftAnchor.Clone();
            adopted.LatitudeDegrees = _latestGeoContext.NativeLatitudeDegrees;
            adopted.LongitudeDegrees = _latestGeoContext.NativeLongitudeDegrees;
            adopted.TrueNorthAngleDegrees = _latestGeoContext.NativeTrueNorthDegrees;
            adopted.AnchorSharedEastFeet = _latestGeoContext.SurveyPointSharedEastFeet;
            adopted.AnchorSharedNorthFeet = _latestGeoContext.SurveyPointSharedNorthFeet;

            SetDraftAnchor(adopted);
            IsDirty = true;
            UpdateStatusBadge();
            PushPlacementUpdate(flyTo: false);
            _setStatus?.Invoke("Adopted live Revit values into unsaved draft. Click Save Location to persist.");
            return true;
        }

        private void SetDraftAnchor(GeolocationAnchor anchor)
        {
            _draftAnchor = anchor;
            _suppressDraftUpdates = true;
            try
            {
                TrueNorthAngleDegrees = anchor.TrueNorthAngleDegrees;
                OnPropertyChanged(nameof(CoordinatesSummary));
            }
            finally
            {
                _suppressDraftUpdates = false;
            }
        }

        private void PushPlacementUpdate(bool flyTo)
        {
            TilesViewerPlacementOutcome placement = BuildCurrentPlacement();
            PlacementUpdated?.Invoke(placement);
            if (!placement.CanLoadModel || placement.Placement == null)
            {
                return;
            }

            _host.SendUpdatePlacement(new UpdatePlacementPayload
            {
                Placement = placement.Placement,
                FlyTo = flyTo ? true : (bool?)null
            });
        }

        private void UpdateStatusBadge()
        {
            if (IsCorruptAnchor || IsNewerSchemaVersion)
            {
                NativeDrifted = false;
                DriftBannerMessage = string.Empty;
                StatusBadgeKind = LocateStatusBadge.NeedsReview;
                StatusBadgeText = "Needs Review";
                return;
            }

            if (HasSavedAnchor && _savedAnchor?.NativeBaseline != null && _latestGeoContext != null)
            {
                GeolocationDriftReport drift = GeolocationDriftDetector.DetectRevitDrift(_savedAnchor.NativeBaseline, _latestGeoContext);
                NativeDrifted = drift.NativeDrifted;
                DriftBannerMessage = drift.NativeDrifted ? drift.Summary : string.Empty;
                if (drift.NativeDrifted)
                {
                    StatusBadgeKind = LocateStatusBadge.RevitLocationChanged;
                    StatusBadgeText = "Revit Location Changed";
                    return;
                }
            }
            else
            {
                NativeDrifted = false;
                DriftBannerMessage = string.Empty;
            }

            if (_draftAnchor != null && _draftAnchor.NeedsRefinement)
            {
                StatusBadgeKind = LocateStatusBadge.NeedsReview;
                StatusBadgeText = "Needs Review";
                return;
            }

            if (HasSavedAnchor)
            {
                StatusBadgeKind = LocateStatusBadge.Located;
                StatusBadgeText = "Located";
                return;
            }

            StatusBadgeKind = LocateStatusBadge.NotYetLocated;
            StatusBadgeText = "Not Yet Located";
        }

        private static GeolocationAnchor CreateSeedAnchor(GeolocationReadContextOutcome context)
        {
            GeolocationAutoSeedResult seed = GeolocationAutoSeeder.SeedFromNativeContext(context);
            GeolocationAnchor anchor = seed.DraftAnchor.Clone();

            if (seed.Provenance == AutoSeedProvenance.BostonDefaultFiltered)
            {
                bool hasNativeLatLon = Math.Abs(context.NativeLatitudeDegrees) > 1e-6 ||
                                       Math.Abs(context.NativeLongitudeDegrees) > 1e-6;
                anchor.LatitudeDegrees = hasNativeLatLon ? context.NativeLatitudeDegrees : BostonFallbackLatitudeDegrees;
                anchor.LongitudeDegrees = hasNativeLatLon ? context.NativeLongitudeDegrees : BostonFallbackLongitudeDegrees;
            }
            else if (seed.Provenance == AutoSeedProvenance.Unlocated ||
                     (Math.Abs(anchor.LatitudeDegrees) < 1e-6 && Math.Abs(anchor.LongitudeDegrees) < 1e-6))
            {
                anchor.LatitudeDegrees = BostonFallbackLatitudeDegrees;
                anchor.LongitudeDegrees = BostonFallbackLongitudeDegrees;
            }

            return anchor;
        }

        private static double NormalizeAngleDegrees(double degrees)
        {
            if (double.IsNaN(degrees) || double.IsInfinity(degrees))
            {
                return 0.0;
            }

            double normalized = degrees % 360.0;
            if (normalized < 0.0)
            {
                normalized += 360.0;
            }

            return normalized;
        }

        private static string FormatAngle(double degrees)
        {
            return degrees.ToString("0.0", CultureInfo.InvariantCulture);
        }
    }
}
