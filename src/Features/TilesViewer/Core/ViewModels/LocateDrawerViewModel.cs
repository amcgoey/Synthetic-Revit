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
        public const string NavigateInteractionMode = "navigate";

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
        private bool _isReadOnlySchema;
        private bool _isRevitBusy;
        private bool _suppressDraftUpdates;
        private double _trueNorthAngleDegrees;
        private string _trueNorthAngleText = "0.0";
        private LocateStatusBadge _statusBadgeKind = LocateStatusBadge.NotYetLocated;
        private string _statusBadgeText = "Not Yet Located";
        private string _errorBannerMessage = string.Empty;
        private string _activeInteractionMode = NavigateInteractionMode;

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
                _ => { },
                _ => false);
            ResetLocationCommand = new RelayCommand(
                _ => ResetLocation(),
                _ => CanEditLocation && IsDirty && !IsRevitBusy);
            ClearSavedLocationCommand = new RelayCommand(
                _ => _ = ClearSavedLocationAsync(),
                _ => (HasSavedAnchor || IsReadOnlySchema) && !IsRevitBusy);
        }

        public ICommand SaveLocationCommand { get; }
        public ICommand SyncToRevitCommand { get; }
        public ICommand ResetLocationCommand { get; }
        public ICommand ClearSavedLocationCommand { get; }

        public string SharedCoordinatesCalloutText =>
            "Geolocation Anchor binds to Revit's active Shared Site without moving Revit model geometry.";

        public bool HasSavedAnchor
        {
            get => _hasSavedAnchor;
            private set
            {
                if (SetProperty(ref _hasSavedAnchor, value))
                {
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
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsReadOnlySchema
        {
            get => _isReadOnlySchema;
            private set
            {
                if (SetProperty(ref _isReadOnlySchema, value))
                {
                    OnPropertyChanged(nameof(CanEditLocation));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsRevitBusy
        {
            get => _isRevitBusy;
            internal set
            {
                if (SetProperty(ref _isRevitBusy, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool CanEditLocation => _hasContext && !IsReadOnlySchema;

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

        public string ActiveInteractionMode
        {
            get => _activeInteractionMode;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? NavigateInteractionMode : value;
                SetProperty(ref _activeInteractionMode, normalized);
            }
        }

        public void ResetInteractionModeToNavigate()
        {
            ActiveInteractionMode = NavigateInteractionMode;
        }

        internal void ReplayPlacementIfDirty()
        {
            if (IsDirty && CanEditLocation)
            {
                PushPlacementUpdate(flyTo: false);
            }
        }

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
                IsReadOnlySchema = false;
                HasSavedAnchor = false;
                UpdateStatusBadge();
                return;
            }

            if (_latestGeoContext.StorageState == GeolocationStorageState.CorruptAnchor ||
                _latestGeoContext.StorageState == GeolocationStorageState.NewerSchemaVersion ||
                _latestGeoContext.StoredSchemaVersion > GeolocationAnchor.CurrentSchemaVersion)
            {
                IsReadOnlySchema = true;
                HasSavedAnchor = false;
                UpdateStatusBadge();
                return;
            }

            IsReadOnlySchema = false;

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
            if (_isDisposed())
            {
                return false;
            }

            if (!CanEditLocation || _draftAnchor == null)
            {
                ErrorBannerMessage = "Geolocation Anchor cannot be saved in the current state.";
                return false;
            }

            if (IsRevitBusy)
            {
                ErrorBannerMessage = "Revit is busy; unable to save Geolocation Anchor right now.";
                return false;
            }

            ErrorBannerMessage = string.Empty;
            IsRevitBusy = true;
            try
            {
                GeolocationAnchor toSave = _draftAnchor.Clone();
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
                    ErrorBannerMessage = _scrub(dispatchOutcome.ErrorMessage ?? "Unable to save Geolocation Anchor.");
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
                IsRevitBusy = false;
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
                string message = IsReadOnlySchema
                    ? "Clear the saved Geolocation Anchor? This will permanently remove the stored anchor data."
                    : "Clear the saved Geolocation Anchor from this Revit project?";
                if (!_promptService.ConfirmAction(message, "Clear Saved Location"))
                {
                    return false;
                }
            }

            ErrorBannerMessage = string.Empty;
            IsRevitBusy = true;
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
                    ErrorBannerMessage = _scrub(dispatchOutcome.ErrorMessage ?? "Unable to clear Geolocation Anchor.");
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
                IsReadOnlySchema = false;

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
                IsRevitBusy = false;
            }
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
            if (HasSavedAnchor && _savedAnchor?.NativeBaseline != null && _latestGeoContext != null)
            {
                GeolocationDriftReport drift = GeolocationDriftDetector.DetectRevitDrift(_savedAnchor.NativeBaseline, _latestGeoContext);
                if (drift.NativeDrifted)
                {
                    StatusBadgeKind = LocateStatusBadge.RevitLocationChanged;
                    StatusBadgeText = "Revit Location Changed";
                    return;
                }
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
