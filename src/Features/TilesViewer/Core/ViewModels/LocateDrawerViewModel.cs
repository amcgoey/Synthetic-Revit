using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.GoogleMaps;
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

    public sealed class DisplayUnitOption
    {
        public DisplayUnitOption(ViewerDisplayUnit unit, string label)
        {
            Unit = unit;
            Label = label;
        }

        public ViewerDisplayUnit Unit { get; }
        public string Label { get; }
    }

    /// <summary>
    /// ViewModel for the docked Right Inspector Rail (<c>LocateDrawerView.xaml</c>),
    /// managing draft geolocation edits, online Smart Auto-Seed &amp; address search,
    /// live matrix-only <c>updatePlacement</c> IPC,
    /// and Save / Reset / Clear persistence over <see cref="ICoalescedRevitDispatcher{TAdapter}"/>.
    /// </summary>
    public sealed class LocateDrawerViewModel : ViewModelBase, IDisposable
    {
        private const double BostonFallbackLatitudeDegrees = 42.36;
        private const double BostonFallbackLongitudeDegrees = -71.06;
        private const string ElevationFallbackHint =
            "Using 0 m fallback — enter Ground Elevation (ASL) manually or click Pick Street Grade on Map.";
        public const string NavigateInteractionMode = "navigate";

        private readonly ICoalescedRevitDispatcher<IRevitTilesViewerAdapter> _dispatcher;
        private readonly I3DTilesViewerHost _host;
        private readonly GoogleMapsQuotaGuard? _quotaGuard;
        private readonly IUserPromptService? _promptService;
        private readonly ISingleItemSelectionService? _selectionService;
        private readonly Func<string?, string> _scrub;
        private readonly Action<string>? _setStatus;
        private readonly Func<bool> _isDisposed;
        private readonly Func<bool> _hasLoadedModel;
        private readonly Action? _onDraftPlacementChanged;
        private readonly CancellationTokenSource _sessionCts = new CancellationTokenSource();
        private readonly Dictionary<(long LatE6, long LonE6), double> _fetchedTerrainMeters =
            new Dictionary<(long LatE6, long LonE6), double>();

        private CancellationTokenSource? _lookupCts;
        private Task _activeOnlineLookupTask = Task.CompletedTask;
        private Task _initialAutoSeedTask = Task.CompletedTask;
        private bool _isApplyingLaunchAutoSeedResult;
        private long _draftGeneration;
        private long _activeSearchRequestId;
        private bool _hasAttemptedLaunchAutoSeed;
        private bool _disposed;

        private GeolocationReadContextOutcome? _latestGeoContext;
        private GeolocationAnchor? _savedAnchor;
        private GeolocationAnchor? _initialSeedAnchor;
        private GeolocationAnchor? _draftAnchor;
        private GeolocationAnchor? _dragStartAnchorSnapshot;
        private bool _dragStartWasDirty;

        private bool _hasContext;
        private bool _hasSavedAnchor;
        private bool _isDirty;
        private bool _isCorruptAnchor;
        private bool _isNewerSchemaVersion;
        private int _storedSchemaVersion;
        private bool _isRevitBusy;
        private bool _isLocalOperationBusy;
        private bool _isSharedRevitBusy;
        private bool _isSearching;
        private bool _hasOnlineSeededPlacement;
        private int _suppressDraftUpdateDepth;
        private bool IsSuppressingDraftUpdates => _suppressDraftUpdateDepth > 0;
        private bool _lotBoundariesEnabled = true;
        private double _trueNorthAngleDegrees;
        private string _trueNorthAngleText = "0.0";
        private string _searchQuery = string.Empty;
        private LocateStatusBadge _statusBadgeKind = LocateStatusBadge.NotYetLocated;
        private string _statusBadgeText = "Not Yet Located";
        private string _errorBannerMessage = string.Empty;
        private string _warningBannerMessage = string.Empty;
        private string _schemaWarningBannerMessage = string.Empty;
        private bool _nativeDrifted;
        private string _driftBannerMessage = string.Empty;
        private string _activeInteractionMode = ViewerInteractionModes.Navigate;
        private ViewerDisplayUnit _selectedDisplayUnit = ViewerDisplayUnit.ArchitecturalFeetInches;
        private bool _hasDisplayUnitOverride;
        private VerticalDatumMode _verticalDatumMode = VerticalDatumMode.LocalReference;
        private RevitLevelInfo? _selectedLevel;
        private RevitLevelInfo? _customProjectedLevel;
        private double _groundElevationAslMeters;
        private string _groundElevationAslText = "0'-0\"";
        private string _groundElevationValidationMessage = string.Empty;
        private double _verticalNudgeMeters;
        private string _verticalNudgeText = "0'-0\"";
        private string _verticalNudgeValidationMessage = string.Empty;

        public LocateDrawerViewModel(
            ICoalescedRevitDispatcher<IRevitTilesViewerAdapter> dispatcher,
            I3DTilesViewerHost host,
            IUserPromptService? promptService = null,
            Func<string?, string>? scrub = null,
            Action<string>? setStatus = null,
            Func<bool>? isDisposed = null,
            GoogleMapsQuotaGuard? quotaGuard = null,
            Action? onDraftPlacementChanged = null,
            ISingleItemSelectionService? selectionService = null,
            Func<bool>? hasLoadedModel = null)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _promptService = promptService;
            _selectionService = selectionService;
            _scrub = scrub ?? (s => s ?? string.Empty);
            _setStatus = setStatus;
            _isDisposed = isDisposed ?? (() => false);
            _hasLoadedModel = hasLoadedModel ?? (() => true);
            _quotaGuard = quotaGuard;
            _onDraftPlacementChanged = onDraftPlacementChanged;

            SearchCandidates = new ObservableCollection<GoogleMapsGeocodeCandidate>();
            SearchCandidates.CollectionChanged += (_, __) => OnPropertyChanged(nameof(HasSearchCandidates));
            LotBoundaries = new ObservableCollection<LotBoundaryItemViewModel>();
            LotBoundaries.CollectionChanged += (_, __) =>
            {
                OnPropertyChanged(nameof(HasLotBoundaries));
                OnPropertyChanged(nameof(HasNoLotBoundaries));
            };

            AvailableLevels = new ObservableCollection<RevitLevelInfo>();
            DisplayUnitOptions = new[]
            {
                new DisplayUnitOption(ViewerDisplayUnit.ArchitecturalFeetInches, DisplayUnitFormatter.GetDisplayName(ViewerDisplayUnit.ArchitecturalFeetInches)),
                new DisplayUnitOption(ViewerDisplayUnit.DecimalFeet, DisplayUnitFormatter.GetDisplayName(ViewerDisplayUnit.DecimalFeet)),
                new DisplayUnitOption(ViewerDisplayUnit.Metric, DisplayUnitFormatter.GetDisplayName(ViewerDisplayUnit.Metric))
            };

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
            ToggleMoveModelCommand = new RelayCommand(
                _ => ToggleMoveModel(),
                _ => (CanEditLocation && !IsRevitBusy) || IsMoveModelActive);
            ToggleDrawLotBoundaryCommand = new RelayCommand(
                _ => ToggleDrawLotBoundary(),
                _ => (CanEditLocation && !IsRevitBusy) || IsDrawLotBoundaryActive);
            ImportPropertyLinesCommand = new RelayCommand(
                _ => _ = ImportPropertyLinesAsync(),
                _ => CanEditLocation && !IsRevitBusy);
            DeleteLotBoundaryCommand = new RelayCommand(
                param => DeleteLotBoundary(param as LotBoundaryItemViewModel),
                param => param is LotBoundaryItemViewModel && CanEditLocation && !IsRevitBusy);
            TogglePickStreetGradeCommand = new RelayCommand(
                _ => TogglePickStreetGrade(),
                _ => (CanEditGroundLevel && !IsRevitBusy) || IsPickStreetGradeActive);
            AcquireFromModelCommand = new RelayCommand(
                _ => _ = AcquireFromModelAsync(),
                _ => CanEditLocation && !IsRevitBusy && !IsSearching);
            RedetectLocationCommand = new RelayCommand(
                _ => _ = RedetectLocationAsync(),
                _ => CanEditLocation && !IsRevitBusy && !IsSearching);
            SearchAddressCommand = new RelayCommand(
                _ => _ = SearchAddressAsync(),
                _ => CanSearchAddress);
            SelectSearchCandidateCommand = new RelayCommand(
                param => _ = SelectSearchCandidateAsync(param as GoogleMapsGeocodeCandidate),
                param => param is GoogleMapsGeocodeCandidate && CanEditLocation && !IsRevitBusy && !IsSearching);
        }

        public ICommand SaveLocationCommand { get; }
        public ICommand SyncToRevitCommand { get; }
        public ICommand ResetLocationCommand { get; }
        public ICommand ClearSavedLocationCommand { get; }
        public ICommand KeepSyntheticCommand { get; }
        public ICommand AdoptRevitChangesCommand { get; }
        public ICommand ToggleMoveModelCommand { get; }
        public ICommand ToggleDrawLotBoundaryCommand { get; }
        public ICommand ImportPropertyLinesCommand { get; }
        public ICommand DeleteLotBoundaryCommand { get; }
        public ICommand TogglePickStreetGradeCommand { get; }
        public ICommand AcquireFromModelCommand { get; }
        public ICommand RedetectLocationCommand { get; }
        public ICommand SearchAddressCommand { get; }
        public ICommand SelectSearchCandidateCommand { get; }

        public ObservableCollection<GoogleMapsGeocodeCandidate> SearchCandidates { get; }
        public ObservableCollection<LotBoundaryItemViewModel> LotBoundaries { get; }
        public ObservableCollection<RevitLevelInfo> AvailableLevels { get; }
        public IReadOnlyList<DisplayUnitOption> DisplayUnitOptions { get; }

        public bool HasSearchCandidates => SearchCandidates.Count > 0;
        public bool HasLotBoundaries => LotBoundaries.Count > 0;
        public bool HasNoLotBoundaries => LotBoundaries.Count == 0;

        public bool LotBoundariesEnabled
        {
            get => _lotBoundariesEnabled;
            set
            {
                if (SetProperty(ref _lotBoundariesEnabled, value) &&
                    !IsSuppressingDraftUpdates &&
                    _draftAnchor != null &&
                    CanEditLocation)
                {
                    _draftGeneration++;
                    _draftAnchor.LotBoundariesEnabled = value;
                    IsDirty = true;
                    _onDraftPlacementChanged?.Invoke();
                    PushLotBoundaries();
                }
            }
        }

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
        internal bool IsApplyingLaunchAutoSeedResult => _isApplyingLaunchAutoSeedResult;

        public bool IsRevitBusy
        {
            get => _isRevitBusy;
            internal set
            {
                if (SetProperty(ref _isRevitBusy, value))
                {
                    OnPropertyChanged(nameof(CanAcquireLocation));
                    OnPropertyChanged(nameof(CanSearchAddress));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsSearching
        {
            get => _isSearching;
            private set
            {
                if (SetProperty(ref _isSearching, value))
                {
                    OnPropertyChanged(nameof(CanSearchAddress));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                if (SetProperty(ref _searchQuery, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(CanSearchAddress));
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
            OnPropertyChanged(nameof(CanEditGroundLevel));
            OnPropertyChanged(nameof(CanAcquireLocation));
            OnPropertyChanged(nameof(SyncToRevitToolTip));
            CommandManager.InvalidateRequerySuggested();
        }

        public bool CanEditGroundLevel => CanEditLocation && IsGroundLevelMode;

        public bool IsGroundLevelMode => _verticalDatumMode == VerticalDatumMode.LocalReference;

        public bool IsSurveyedElevationMode => _verticalDatumMode == VerticalDatumMode.SurveyedAsl;

        public bool NeedsRefinement => _draftAnchor?.NeedsRefinement ?? false;

        public string? SourceModelTitle => _draftAnchor?.SourceModelTitle;

        public bool CanSearchAddress => CanEditLocation && !IsRevitBusy && !IsSearching && !string.IsNullOrWhiteSpace(SearchQuery);

        public bool HasOnlineSeededPlacement => _hasOnlineSeededPlacement;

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

        public string WarningBannerMessage
        {
            get => _warningBannerMessage;
            private set
            {
                if (SetProperty(ref _warningBannerMessage, value))
                {
                    OnPropertyChanged(nameof(HasWarningBanner));
                }
            }
        }

        public bool HasWarningBanner => !string.IsNullOrEmpty(WarningBannerMessage);

        public string ActiveInteractionMode
        {
            get => _activeInteractionMode;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? NavigateInteractionMode : value;
                if (SetProperty(ref _activeInteractionMode, normalized))
                {
                    OnPropertyChanged(nameof(IsMoveModelActive));
                    OnPropertyChanged(nameof(MoveModelButtonText));
                    OnPropertyChanged(nameof(IsDrawLotBoundaryActive));
                    OnPropertyChanged(nameof(DrawLotBoundaryButtonText));
                    OnPropertyChanged(nameof(IsPickStreetGradeActive));
                    OnPropertyChanged(nameof(PickStreetGradeButtonText));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsMoveModelActive =>
            string.Equals(_activeInteractionMode, ViewerInteractionModes.MoveModel, StringComparison.Ordinal);

        public string MoveModelButtonText => IsMoveModelActive ? "Done Moving Model" : "Move Model on Map";

        public bool IsDrawLotBoundaryActive =>
            string.Equals(_activeInteractionMode, ViewerInteractionModes.DrawLotBoundary, StringComparison.Ordinal);

        public string DrawLotBoundaryButtonText => IsDrawLotBoundaryActive ? "Cancel Drawing" : "Draw Boundary on Map";

        public bool IsPickStreetGradeActive =>
            string.Equals(_activeInteractionMode, ViewerInteractionModes.PickStreetGrade, StringComparison.Ordinal);

        public string PickStreetGradeButtonText => IsPickStreetGradeActive ? "Done Picking Grade" : "Pick Street Grade on Map";

        public ViewerDisplayUnit SelectedDisplayUnit
        {
            get => _selectedDisplayUnit;
            set
            {
                _hasDisplayUnitOverride = true;
                if (SetProperty(ref _selectedDisplayUnit, value))
                {
                    RefreshFormattedLengthFields();
                }
            }
        }

        public VerticalDatumMode VerticalDatumMode
        {
            get => _verticalDatumMode;
            set
            {
                if (SetProperty(ref _verticalDatumMode, value))
                {
                    OnPropertyChanged(nameof(IsGroundLevelMode));
                    OnPropertyChanged(nameof(IsSurveyedElevationMode));
                    OnPropertyChanged(nameof(CanEditGroundLevel));
                    CommandManager.InvalidateRequerySuggested();

                    if (!IsSuppressingDraftUpdates && _draftAnchor != null && CanEditLocation)
                    {
                        _draftGeneration++;
                        _draftAnchor.VerticalDatumMode = value;
                        IsDirty = true;

                        if (value == VerticalDatumMode.SurveyedAsl)
                        {
                            CancelPendingLookup();
                            if (IsPickStreetGradeActive)
                            {
                                SetInteractionMode(ViewerInteractionModes.Navigate);
                            }

                            _onDraftPlacementChanged?.Invoke();
                            PushPlacementUpdate(flyTo: false);
                            return;
                        }

                        if (_quotaGuard != null &&
                            HasValidNonZeroCoordinates(_draftAnchor.LatitudeDegrees, _draftAnchor.LongitudeDegrees) &&
                            !_fetchedTerrainMeters.ContainsKey(
                                ToTerrainCacheKey(_draftAnchor.LatitudeDegrees, _draftAnchor.LongitudeDegrees)))
                        {
                            _activeOnlineLookupTask = FetchTerrainElevationForCurrentDraftAsync();
                            return;
                        }

                        _onDraftPlacementChanged?.Invoke();
                        PushPlacementUpdate(flyTo: false);
                    }
                }
            }
        }

        public RevitLevelInfo? SelectedLevel
        {
            get => _selectedLevel;
            set
            {
                if (SetProperty(ref _selectedLevel, value) &&
                    !IsSuppressingDraftUpdates &&
                    _draftAnchor != null &&
                    CanEditLocation)
                {
                    _draftGeneration++;
                    _draftAnchor.ReferenceLevelName = value?.Name;
                    _draftAnchor.ReferenceLevelInternalZFeet = value?.InternalElevationFeet ?? 0.0;
                    IsDirty = true;
                    _onDraftPlacementChanged?.Invoke();
                    PushPlacementUpdate(flyTo: false);
                }
            }
        }

        public double GroundElevationAslMeters
        {
            get => _groundElevationAslMeters;
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value))
                {
                    return;
                }

                bool changed = SetProperty(ref _groundElevationAslMeters, value);
                SyncGroundElevationText();
                GroundElevationValidationMessage = string.Empty;

                if (changed && !IsSuppressingDraftUpdates && _draftAnchor != null && CanEditLocation)
                {
                    _draftGeneration++;
                    _draftAnchor.GroundElevationAslMeters = value;
                    IsDirty = true;
                    _onDraftPlacementChanged?.Invoke();
                    PushPlacementUpdate(flyTo: false);
                }
            }
        }

        public string GroundElevationAslText
        {
            get => _groundElevationAslText;
            set
            {
                if (string.Equals(_groundElevationAslText, value, StringComparison.Ordinal))
                {
                    return;
                }

                if (DisplayUnitFormatter.TryParseToMeters(value, _selectedDisplayUnit, out double parsedMeters))
                {
                    GroundElevationValidationMessage = string.Empty;
                    if (Math.Abs(parsedMeters - _groundElevationAslMeters) <= 1e-9)
                    {
                        SyncGroundElevationText();
                    }
                    else
                    {
                        GroundElevationAslMeters = parsedMeters;
                    }
                }
                else
                {
                    SyncGroundElevationText();
                    GroundElevationValidationMessage =
                        $"Invalid length for {DisplayUnitFormatter.GetDisplayName(_selectedDisplayUnit)}. Reverted to previous value.";
                }
            }
        }

        public string GroundElevationValidationMessage
        {
            get => _groundElevationValidationMessage;
            private set
            {
                if (SetProperty(ref _groundElevationValidationMessage, value))
                {
                    OnPropertyChanged(nameof(HasGroundElevationValidationError));
                }
            }
        }

        public bool HasGroundElevationValidationError => !string.IsNullOrEmpty(GroundElevationValidationMessage);

        public double VerticalNudgeMeters
        {
            get => _verticalNudgeMeters;
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value))
                {
                    return;
                }

                bool changed = SetProperty(ref _verticalNudgeMeters, value);
                SyncVerticalNudgeText();
                VerticalNudgeValidationMessage = string.Empty;

                if (changed && !IsSuppressingDraftUpdates && _draftAnchor != null && CanEditLocation)
                {
                    _draftGeneration++;
                    _draftAnchor.VerticalNudgeMeters = value;
                    IsDirty = true;
                    _onDraftPlacementChanged?.Invoke();
                    PushPlacementUpdate(flyTo: false);
                }
            }
        }

        public string VerticalNudgeText
        {
            get => _verticalNudgeText;
            set
            {
                if (string.Equals(_verticalNudgeText, value, StringComparison.Ordinal))
                {
                    return;
                }

                if (DisplayUnitFormatter.TryParseToMeters(value, _selectedDisplayUnit, out double parsedMeters))
                {
                    VerticalNudgeValidationMessage = string.Empty;
                    if (Math.Abs(parsedMeters - _verticalNudgeMeters) <= 1e-9)
                    {
                        SyncVerticalNudgeText();
                    }
                    else
                    {
                        VerticalNudgeMeters = parsedMeters;
                    }
                }
                else
                {
                    SyncVerticalNudgeText();
                    VerticalNudgeValidationMessage =
                        $"Invalid length for {DisplayUnitFormatter.GetDisplayName(_selectedDisplayUnit)}. Reverted to previous value.";
                }
            }
        }

        public string VerticalNudgeValidationMessage
        {
            get => _verticalNudgeValidationMessage;
            private set
            {
                if (SetProperty(ref _verticalNudgeValidationMessage, value))
                {
                    OnPropertyChanged(nameof(HasVerticalNudgeValidationError));
                }
            }
        }

        public bool HasVerticalNudgeValidationError => !string.IsNullOrEmpty(VerticalNudgeValidationMessage);

        public void ResetInteractionModeToNavigate()
        {
            _dragStartAnchorSnapshot = null;
            _dragStartWasDirty = false;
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

                    if (!IsSuppressingDraftUpdates && _draftAnchor != null && CanEditLocation)
                    {
                        _draftGeneration++;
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
            OnPropertyChanged(nameof(CanEditGroundLevel));

            if (!_hasDisplayUnitOverride && SetProperty(ref _selectedDisplayUnit, context.DefaultDisplayUnit, nameof(SelectedDisplayUnit)))
            {
                RefreshFormattedLengthFields();
            }

            RunWithDraftUpdatesSuppressed(() => RebuildAvailableLevels(_latestGeoContext?.Levels));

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
                WarningBannerMessage = string.Empty;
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
                WarningBannerMessage = string.Empty;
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
                _hasAttemptedLaunchAutoSeed = true;
                _savedAnchor = _latestGeoContext.StoredAnchor.Clone();
                HasSavedAnchor = true;
                if (!IsDirty || _draftAnchor == null)
                {
                    SetDraftAnchor(_savedAnchor.Clone());
                }
                else
                {
                    RunWithDraftUpdatesSuppressed(() => SyncSelectedLevelFromAnchor(_draftAnchor));
                }
            }
            else
            {
                _savedAnchor = null;
                HasSavedAnchor = false;
                GeolocationAutoSeedResult seed = GeolocationAutoSeeder.SeedFromNativeContext(_latestGeoContext);
                if (_initialSeedAnchor == null)
                {
                    _initialSeedAnchor = CreateSeedAnchorFromResult(seed, _latestGeoContext);
                }

                if (!IsDirty && _draftAnchor == null)
                {
                    SetDraftAnchor(_initialSeedAnchor.Clone());
                }
                else if (_draftAnchor != null)
                {
                    RunWithDraftUpdatesSuppressed(() => SyncSelectedLevelFromAnchor(_draftAnchor));
                }

                if (!_hasAttemptedLaunchAutoSeed)
                {
                    _hasAttemptedLaunchAutoSeed = true;
                    if (ShouldRunOnlineAutoSeed(_latestGeoContext, seed))
                    {
                        Task autoSeedTask = RunSmartAutoSeedAsync(_latestGeoContext, seed, isRedetect: false);
                        _initialAutoSeedTask = autoSeedTask;
                        _activeOnlineLookupTask = autoSeedTask;
                    }
                }
            }

            UpdateStatusBadge();
        }

        public TilesViewerPlacementOutcome BuildCurrentPlacement()
        {
            return TilesViewerPlacementBuilder.BuildForAnchor(_latestGeoContext, !IsReadOnlySchema ? _draftAnchor : null);
        }

        public Task WaitForPendingOnlineLookupAsync(TimeSpan? timeout = null) =>
            WaitWithOptionalTimeoutAsync(_activeOnlineLookupTask, timeout);

        public Task WaitForInitialLaunchAutoSeedAsync(TimeSpan timeout) =>
            WaitWithOptionalTimeoutAsync(_initialAutoSeedTask, timeout);

        private static async Task WaitWithOptionalTimeoutAsync(Task pending, TimeSpan? timeout)
        {
            if (pending == null || pending.IsCompleted)
            {
                if (pending != null && pending.IsFaulted)
                {
                    _ = pending.Exception;
                }

                return;
            }

            if (timeout == null)
            {
                await pending;
                return;
            }

            if (timeout.Value <= TimeSpan.Zero)
            {
                return;
            }

            using var delayCts = new CancellationTokenSource();
            try
            {
                Task delayTask = Task.Delay(timeout.Value, delayCts.Token);
                Task completed = await Task.WhenAny(pending, delayTask);
                if (completed == pending)
                {
                    await pending;
                }
            }
            finally
            {
                delayCts.Cancel();
            }
        }

        public Task RedetectLocationAsync()
        {
            if (!CanEditLocation || _latestGeoContext == null || IsRevitBusy || IsSearching || _disposed || _isDisposed())
            {
                return Task.CompletedTask;
            }

            _draftGeneration++;
            ErrorBannerMessage = string.Empty;
            ClearSearchCandidates();
            GeolocationAutoSeedResult seed = GeolocationAutoSeeder.SeedFromNativeContext(_latestGeoContext);
            Task task = RunSmartAutoSeedAsync(_latestGeoContext, seed, isRedetect: true);
            _activeOnlineLookupTask = task;
            return task;
        }

        private void ClearSearchCandidates()
        {
            if (SearchCandidates.Count > 0)
            {
                SearchCandidates.Clear();
                OnPropertyChanged(nameof(HasSearchCandidates));
            }
        }

        public Task SearchAddressAsync()
        {
            if (string.IsNullOrWhiteSpace(SearchQuery))
            {
                return Task.CompletedTask;
            }

            string query = SearchQuery.Trim();
            return ExecuteSearchOperationAsync(async (capturedGeneration, ct) =>
            {
                GoogleMapsGeocodeOutcome geocode = await _quotaGuard!.GeocodeAddressAsync(query, ct);
                if (IsStaleOrDisposed(capturedGeneration, ct))
                {
                    return;
                }

                if (!geocode.IsSuccess || geocode.Candidates.Count == 0)
                {
                    ErrorBannerMessage = FormatGoogleMapsErrorBanner(
                        geocode.ErrorKind,
                        geocode.ErrorMessage,
                        "address search");
                    return;
                }

                if (geocode.Candidates.Count == 1)
                {
                    await ApplyGeocodeCandidateAsync(geocode.Candidates[0], capturedGeneration, ct);
                    return;
                }

                foreach (GoogleMapsGeocodeCandidate candidate in geocode.Candidates)
                {
                    SearchCandidates.Add(candidate);
                }

                _setStatus?.Invoke($"Found {geocode.Candidates.Count} matching locations. Select one below.");
            });
        }

        public Task SelectSearchCandidateAsync(GoogleMapsGeocodeCandidate? candidate)
        {
            if (candidate == null)
            {
                return Task.CompletedTask;
            }

            return ExecuteSearchOperationAsync((capturedGeneration, ct) =>
                ApplyGeocodeCandidateAsync(candidate, capturedGeneration, ct));
        }

        private async Task ExecuteSearchOperationAsync(Func<long, CancellationToken, Task> operation)
        {
            if (!CanEditLocation || IsRevitBusy || _disposed || _isDisposed())
            {
                return;
            }

            if (_quotaGuard == null)
            {
                ErrorBannerMessage = "Google Maps search service is unavailable.";
                return;
            }

            long searchId = ++_activeSearchRequestId;
            long capturedGeneration = ++_draftGeneration;
            CancellationToken ct = BeginNewLookupToken();

            ErrorBannerMessage = string.Empty;
            ClearSearchCandidates();
            IsSearching = true;

            try
            {
                await operation(capturedGeneration, ct);
            }
            catch (OperationCanceledException)
            {
                // Cancelled by newer search/edit or window disposal.
            }
            catch (ObjectDisposedException)
            {
                // Disposed while lookup was in flight.
            }
            catch (Exception ex)
            {
                if (!IsStaleOrDisposed(capturedGeneration, ct))
                {
                    ErrorBannerMessage = _scrub(ex.Message);
                }
            }
            finally
            {
                if (!_disposed && searchId == _activeSearchRequestId)
                {
                    IsSearching = false;
                }
            }
        }

        private async Task ApplyGeocodeCandidateAsync(
            GoogleMapsGeocodeCandidate candidate,
            long capturedGeneration,
            CancellationToken ct)
        {
            if (_quotaGuard == null || _latestGeoContext == null)
            {
                return;
            }

            GeolocationAnchor updated = _draftAnchor != null
                ? _draftAnchor.Clone()
                : CreateSeedAnchorFromResult(GeolocationAutoSeeder.SeedFromNativeContext(_latestGeoContext), _latestGeoContext);

            updated.LatitudeDegrees = candidate.LatitudeDegrees;
            updated.LongitudeDegrees = candidate.LongitudeDegrees;
            updated.VerticalDatumMode = VerticalDatumMode.LocalReference;
            updated.NeedsRefinement = false;
            updated.Provenance = "Manual";

            if (!await TryApplyTerrainElevationAsync(updated, capturedGeneration, ct))
            {
                return;
            }

            _hasOnlineSeededPlacement = true;
            IsDirty = true;
            SetDraftAnchor(updated);
            UpdateStatusBadge();
            _onDraftPlacementChanged?.Invoke();
            PushPlacementUpdate(flyTo: true);
            _setStatus?.Invoke(_scrub($"Located '{candidate.FormattedAddress}'."));
        }

        private async Task<bool> TryApplyTerrainElevationAsync(
            GeolocationAnchor target,
            long capturedGeneration,
            CancellationToken ct)
        {
            GoogleMapsElevationOutcome elevation = await _quotaGuard!.GetElevationAsync(
                target.LatitudeDegrees,
                target.LongitudeDegrees,
                ct);

            if (IsStaleOrDisposed(capturedGeneration, ct))
            {
                return false;
            }

            if (elevation.IsSuccess && elevation.ElevationMeters.HasValue)
            {
                double terrainMeters = elevation.ElevationMeters.Value;
                target.GroundElevationAslMeters = terrainMeters;
                RecordFetchedTerrain(target.LatitudeDegrees, target.LongitudeDegrees, terrainMeters);
                target.VerticalNudgeMeters = 0.0;
            }
            else
            {
                target.GroundElevationAslMeters = 0.0;
                target.VerticalNudgeMeters = 0.0;
                ErrorBannerMessage = FormatGoogleMapsErrorBanner(
                    elevation.ErrorKind,
                    elevation.ErrorMessage,
                    "terrain elevation lookup",
                    ElevationFallbackHint);
            }

            return true;
        }

        private async Task FetchTerrainElevationForCurrentDraftAsync()
        {
            if (_quotaGuard == null || _draftAnchor == null || _disposed || _isDisposed())
            {
                return;
            }

            CancellationToken ct = BeginNewLookupToken();
            long capturedGeneration = _draftGeneration;
            GeolocationAnchor updated = _draftAnchor.Clone();
            ErrorBannerMessage = string.Empty;

            try
            {
                if (!await TryApplyTerrainElevationAsync(updated, capturedGeneration, ct))
                {
                    return;
                }

                RunWithDraftUpdatesSuppressed(() =>
                {
                    if (_draftAnchor != null)
                    {
                        _draftAnchor.GroundElevationAslMeters = updated.GroundElevationAslMeters;
                        _draftAnchor.VerticalNudgeMeters = 0.0;
                    }

                    GroundElevationAslMeters = updated.GroundElevationAslMeters;
                    VerticalNudgeMeters = 0.0;
                });

                UpdateStatusBadge();
                _onDraftPlacementChanged?.Invoke();
                PushPlacementUpdate(flyTo: false);
            }
            catch (OperationCanceledException)
            {
                // Cancelled by toggling back to SurveyedAsl, newer lookup, edit, or disposal.
            }
            catch (ObjectDisposedException)
            {
                // Disposed while lookup was in flight.
            }
            catch (Exception ex)
            {
                if (!IsStaleOrDisposed(capturedGeneration, ct))
                {
                    ErrorBannerMessage = _scrub(ex.Message);
                }
            }
        }

        /// <summary>
        /// Builds a cloned <see cref="GeolocationAnchor"/> ready for persistence (with current native Revit baseline
        /// attached), or returns <c>null</c> if the drawer is not in a writable state.
        /// </summary>
        public GeolocationAnchor? BuildAnchorForSave()
        {
            if (!CanEditLocation || _draftAnchor == null)
            {
                return null;
            }

            GeolocationAnchor toSave = _draftAnchor.Clone();
            if (_latestGeoContext != null && _latestGeoContext.Succeeded && !_latestGeoContext.IsUnsupportedDocument)
            {
                toSave.NativeBaseline = GeolocationDriftDetector.CreateBaseline(_latestGeoContext);
            }

            return toSave;
        }

        /// <summary>
        /// Promotes a synchronously saved <see cref="GeolocationAnchor"/> into the saved baseline and clears dirty state.
        /// </summary>
        public void MarkAnchorSaved(GeolocationAnchor savedAnchor, TilesViewerDocumentContext? refreshedContext = null)
        {
            if (savedAnchor == null) throw new ArgumentNullException(nameof(savedAnchor));
            if (_disposed || _isDisposed())
            {
                return;
            }

            _draftGeneration++;
            IsDirty = false;
            ErrorBannerMessage = string.Empty;
            WarningBannerMessage = string.Empty;
            _dragStartAnchorSnapshot = null;
            _dragStartWasDirty = false;
            if (refreshedContext != null)
            {
                ApplyContext(refreshedContext);
            }
            else
            {
                _savedAnchor = savedAnchor.Clone();
                HasSavedAnchor = true;
                UpdateStatusBadge();
            }

            PlacementUpdated?.Invoke(BuildCurrentPlacement());
            _onDraftPlacementChanged?.Invoke();
            _setStatus?.Invoke("Geolocation Anchor saved.");
        }

        public void SetErrorBanner(string? message)
        {
            if (_disposed || _isDisposed())
            {
                return;
            }

            ErrorBannerMessage = _scrub(message);
        }

        public async Task<bool> SaveLocationAsync()
        {
            if (_isDisposed())
            {
                return false;
            }

            GeolocationAnchor? toSave = BuildAnchorForSave();
            if (toSave == null)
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
            WarningBannerMessage = string.Empty;
            SetLocalOperationBusy(true);
            try
            {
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

                MarkAnchorSaved(toSave, result.RefreshedContext);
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

            _draftGeneration++;
            CancelPendingLookup();
            ErrorBannerMessage = string.Empty;
            WarningBannerMessage = string.Empty;
            _dragStartAnchorSnapshot = null;
            _dragStartWasDirty = false;
            SetDraftAnchor(baseline.Clone());
            IsDirty = false;
            UpdateStatusBadge();
            _onDraftPlacementChanged?.Invoke();
            PushPlacementUpdate(flyTo: false);
            _setStatus?.Invoke("Reverted unsaved Locate edits.");
        }

        /// <summary>
        /// Discards all unsaved Locate edits in memory (for example when choosing Discard on window close or document switch).
        /// </summary>
        public void DiscardUnsavedChanges()
        {
            if (_disposed || _isDisposed())
            {
                return;
            }

            _draftGeneration++;
            CancelPendingLookup();
            ClearSearchCandidates();
            ErrorBannerMessage = string.Empty;
            WarningBannerMessage = string.Empty;
            _dragStartAnchorSnapshot = null;
            _dragStartWasDirty = false;

            GeolocationAnchor? baseline = _savedAnchor ?? _initialSeedAnchor;
            if (baseline != null)
            {
                SetDraftAnchor(baseline.Clone());
            }

            IsDirty = false;
            UpdateStatusBadge();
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
            WarningBannerMessage = string.Empty;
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

                _draftGeneration++;
                CancelPendingLookup();
                IsDirty = false;
                HasSavedAnchor = false;
                _savedAnchor = null;
                _initialSeedAnchor = null;
                _dragStartAnchorSnapshot = null;
                _dragStartWasDirty = false;
                _draftAnchor = null;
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
                    SyncLotBoundariesFromDraft();
                    OnPropertyChanged(nameof(NeedsRefinement));
                    OnPropertyChanged(nameof(SourceModelTitle));
                    UpdateStatusBadge();
                }

                _onDraftPlacementChanged?.Invoke();
                PushPlacementUpdate(flyTo: false);
                PushLotBoundaries();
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
            WarningBannerMessage = string.Empty;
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
            WarningBannerMessage = string.Empty;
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
                _onDraftPlacementChanged?.Invoke();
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
            _onDraftPlacementChanged?.Invoke();
            PushPlacementUpdate(flyTo: false);
            _setStatus?.Invoke("Adopted live Revit values into unsaved draft. Click Save Location to persist.");
            return true;
        }

        public void ToggleMoveModel()
        {
            if (IsMoveModelActive)
            {
                SetInteractionMode(ViewerInteractionModes.Navigate);
            }
            else if (CanEditLocation && !IsRevitBusy)
            {
                SetInteractionMode(ViewerInteractionModes.MoveModel);
            }
        }

        public void ToggleDrawLotBoundary()
        {
            if (IsDrawLotBoundaryActive)
            {
                SetInteractionMode(ViewerInteractionModes.Navigate);
            }
            else if (CanEditLocation && !IsRevitBusy)
            {
                SetInteractionMode(ViewerInteractionModes.DrawLotBoundary);
            }
        }

        public void DeleteLotBoundary(LotBoundaryItemViewModel? item)
        {
            if (item == null || !CanEditLocation || IsRevitBusy || _draftAnchor == null)
            {
                return;
            }

            IReadOnlyList<LotBoundaryPolygon> current = _draftAnchor.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
            var remaining = new List<LotBoundaryPolygon>(current.Count);
            bool removed = false;
            foreach (LotBoundaryPolygon poly in current)
            {
                if (!removed && string.Equals(poly.Id, item.Id, StringComparison.Ordinal))
                {
                    removed = true;
                    continue;
                }

                remaining.Add(poly);
            }

            if (!removed)
            {
                return;
            }

            _draftGeneration++;
            _draftAnchor.LotBoundaries = remaining.ToArray();
            IsDirty = true;
            SyncLotBoundariesFromDraft();
            _onDraftPlacementChanged?.Invoke();
            PushLotBoundaries();
            _setStatus?.Invoke($"Removed '{item.Name}'.");
        }

        public void ApplyLotBoundaryDrawn(IReadOnlyList<EnuPoint2DPayload>? verticesEnu)
        {
            if (_isDisposed() || !CanEditLocation || _latestGeoContext == null || _draftAnchor == null)
            {
                return;
            }

            LotBoundaryPolygonValidationResult validation = LotBoundaryPolygonValidator.ValidateAndNormalizeEnuRing(verticesEnu);
            if (!validation.IsValid)
            {
                ErrorBannerMessage = validation.ErrorMessage ?? "Drawn lot boundary is invalid.";
                _setStatus?.Invoke(ErrorBannerMessage);
                return;
            }

            ErrorBannerMessage = string.Empty;
            GeolocationFrame frame = CreateGeolocationFrame(_draftAnchor);

            IReadOnlyList<EnuPoint2DPayload> ring = validation.NormalizedVerticesEnu;
            var sharedVertices = new LotBoundaryVertex[ring.Count];
            for (int i = 0; i < ring.Count; i++)
            {
                GeoPoint3D shared = frame.EnuToRevitShared(new EnuPointMeters(ring[i].East, ring[i].North, 0.0));
                sharedVertices[i] = new LotBoundaryVertex(shared.X, shared.Y);
            }

            IReadOnlyList<LotBoundaryPolygon> existing = _draftAnchor.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
            string name = NextDrawnLotName(existing);
            var addedPolygon = new LotBoundaryPolygon
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                IsEnabled = true,
                Vertices = sharedVertices
            };

            var updatedList = new List<LotBoundaryPolygon>(existing.Count + 1);
            updatedList.AddRange(existing);
            updatedList.Add(addedPolygon);

            _draftGeneration++;
            _draftAnchor.LotBoundaries = updatedList.ToArray();
            IsDirty = true;
            SyncLotBoundariesFromDraft();
            _onDraftPlacementChanged?.Invoke();
            PushLotBoundaries();
            _setStatus?.Invoke($"Added '{name}' ({sharedVertices.Length} vertices).");
        }

        public async Task<bool> ImportPropertyLinesAsync()
        {
            if (_isDisposed() || !CanEditLocation || IsRevitBusy || _draftAnchor == null)
            {
                return false;
            }

            ErrorBannerMessage = string.Empty;
            WarningBannerMessage = string.Empty;
            SetLocalOperationBusy(true);
            try
            {
                RevitDispatchOutcome<PropertyLineImportOutcome> dispatchOutcome =
                    await _dispatcher.DispatchAsync<object?, PropertyLineImportOutcome>(
                        null,
                        (adapter, _, __, ___) => adapter.ImportSelectedPropertyLines(),
                        RevitDispatchMode.CoalesceLatest);

                if (_isDisposed())
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value == null)
                {
                    ErrorBannerMessage = dispatchOutcome.Status == DispatchStatus.BusyRejected
                        ? "Revit is currently busy. Try Import Revit Property Lines again when Revit is idle."
                        : _scrub(dispatchOutcome.ErrorMessage ?? "Unable to import Revit Property Lines.");
                    return false;
                }

                PropertyLineImportOutcome result = dispatchOutcome.Value;
                if (!result.Succeeded)
                {
                    ErrorBannerMessage = _scrub(result.ErrorMessage ?? "Unable to import Revit Property Lines.");
                    return false;
                }

                var warnings = new List<string>();
                if (result.Warnings != null)
                {
                    foreach (string warning in result.Warnings)
                    {
                        if (!string.IsNullOrWhiteSpace(warning))
                        {
                            warnings.Add(_scrub(warning));
                        }
                    }
                }

                if (result.IgnoredNonPropertyLineCount > 0)
                {
                    warnings.Add(result.IgnoredNonPropertyLineCount == 1
                        ? "Ignored 1 selected non-PropertyLine element."
                        : $"Ignored {result.IgnoredNonPropertyLineCount} selected non-PropertyLine elements.");
                }

                IReadOnlyList<LotBoundaryPolygon> imported = result.ImportedPolygons ?? Array.Empty<LotBoundaryPolygon>();
                if (imported.Count == 0 && warnings.Count == 0)
                {
                    warnings.Add(result.SelectedCount == 0
                        ? "No elements selected in Revit. Select one or more Property Lines and try again."
                        : "No valid Property Lines found in selection.");
                }

                WarningBannerMessage = warnings.Count > 0 ? string.Join("\n", warnings) : string.Empty;

                if (imported.Count == 0)
                {
                    _setStatus?.Invoke(warnings.Count > 0 ? warnings[0] : "No valid Property Lines imported.");
                    return false;
                }

                IReadOnlyList<LotBoundaryPolygon> existing = _draftAnchor.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
                var updatedList = new List<LotBoundaryPolygon>(existing.Count + imported.Count);
                updatedList.AddRange(existing);

                foreach (LotBoundaryPolygon poly in imported)
                {
                    if (poly == null || poly.Vertices == null || poly.Vertices.Count < 3)
                    {
                        continue;
                    }

                    var vertices = new LotBoundaryVertex[poly.Vertices.Count];
                    for (int i = 0; i < poly.Vertices.Count; i++)
                    {
                        vertices[i] = new LotBoundaryVertex(poly.Vertices[i].EastFeet, poly.Vertices[i].NorthFeet);
                    }

                    updatedList.Add(new LotBoundaryPolygon
                    {
                        Id = string.IsNullOrWhiteSpace(poly.Id) ? Guid.NewGuid().ToString("N") : poly.Id,
                        Name = poly.Name ?? string.Empty,
                        IsEnabled = true,
                        Vertices = vertices
                    });
                }

                int addedCount = updatedList.Count - existing.Count;
                if (addedCount == 0)
                {
                    return false;
                }

                _draftGeneration++;
                _draftAnchor.LotBoundaries = updatedList.ToArray();
                IsDirty = true;
                SyncLotBoundariesFromDraft();
                _onDraftPlacementChanged?.Invoke();
                PushLotBoundaries();

                string boundaryWord = addedCount == 1 ? "boundary" : "boundaries";
                _setStatus?.Invoke($"Imported {addedCount} lot {boundaryWord} from Revit Property Lines.");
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

        public void PushLotBoundaries()
        {
            if (_isDisposed())
            {
                return;
            }

            _host.SendSetLotBoundaries(BuildCurrentLotBoundariesPayload());
        }

        public SetLotBoundariesPayload BuildCurrentLotBoundariesPayload()
        {
            if (_latestGeoContext == null || !_latestGeoContext.Succeeded || IsReadOnlySchema || _draftAnchor == null)
            {
                return new SetLotBoundariesPayload
                {
                    Enabled = true,
                    Polygons = Array.Empty<LotBoundaryPolygonPayload>()
                };
            }

            IReadOnlyList<LotBoundaryPolygon> sourcePolygons = _draftAnchor.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
            if (sourcePolygons.Count == 0)
            {
                return new SetLotBoundariesPayload
                {
                    Enabled = _draftAnchor.LotBoundariesEnabled,
                    Polygons = Array.Empty<LotBoundaryPolygonPayload>()
                };
            }

            GeolocationFrame frame = CreateGeolocationFrame(_draftAnchor);

            IReadOnlyList<ProjectedLotBoundary> projected = frame.ProjectLotBoundariesToEnu(sourcePolygons);
            var payloads = new List<LotBoundaryPolygonPayload>(projected.Count);
            for (int i = 0; i < projected.Count; i++)
            {
                ProjectedLotBoundary poly = projected[i];
                if (poly.Vertices == null || poly.Vertices.Count < 3)
                {
                    continue;
                }

                var verticesEnu = new EnuPoint2DPayload[poly.Vertices.Count];
                for (int j = 0; j < poly.Vertices.Count; j++)
                {
                    EnuPointMeters v = poly.Vertices[j];
                    verticesEnu[j] = new EnuPoint2DPayload
                    {
                        East = v.EastMeters,
                        North = v.NorthMeters
                    };
                }

                payloads.Add(new LotBoundaryPolygonPayload
                {
                    Id = string.IsNullOrWhiteSpace(poly.Id) ? $"lot-{i + 1}" : poly.Id,
                    Name = poly.Name ?? string.Empty,
                    Enabled = poly.IsEnabled,
                    VerticesEnu = verticesEnu
                });
            }

            return new SetLotBoundariesPayload
            {
                Enabled = _draftAnchor.LotBoundariesEnabled,
                Polygons = payloads.ToArray()
            };
        }

        public void TogglePickStreetGrade()
        {
            if (IsPickStreetGradeActive)
            {
                SetInteractionMode(ViewerInteractionModes.Navigate);
            }
            else if (CanEditGroundLevel && !IsRevitBusy)
            {
                SetInteractionMode(ViewerInteractionModes.PickStreetGrade);
            }
        }

        public void ApplyStreetGradePicked(double wgs84EllipsoidHeightMeters)
        {
            if (_isDisposed() ||
                !CanEditLocation ||
                _latestGeoContext == null ||
                _draftAnchor == null ||
                !IsGroundLevelMode ||
                double.IsNaN(wgs84EllipsoidHeightMeters) ||
                double.IsInfinity(wgs84EllipsoidHeightMeters))
            {
                return;
            }

            _draftGeneration++;
            CancelPendingLookup();
            ClearSearchCandidates();

            double undulationMeters = Egm96GeoidGrid.GetUndulationMeters(
                _draftAnchor.LatitudeDegrees,
                _draftAnchor.LongitudeDegrees);
            double groundAslMeters = wgs84EllipsoidHeightMeters - undulationMeters;

            _draftAnchor.GroundElevationAslMeters = groundAslMeters;
            _draftAnchor.VerticalNudgeMeters = 0.0;

            RunWithDraftUpdatesSuppressed(() =>
            {
                GroundElevationAslMeters = groundAslMeters;
                VerticalNudgeMeters = 0.0;
            });

            IsDirty = true;
            _onDraftPlacementChanged?.Invoke();
            PushPlacementUpdate(flyTo: false);
            _setStatus?.Invoke($"Picked street grade ({DisplayUnitFormatter.FormatFromMeters(groundAslMeters, _selectedDisplayUnit)} ASL).");
        }

        public void SetInteractionMode(string mode)
        {
            string normalized = NormalizeInteractionMode(mode);
            if (!CanEditLocation && !string.Equals(normalized, ViewerInteractionModes.Navigate, StringComparison.Ordinal))
            {
                return;
            }

            if (string.Equals(_activeInteractionMode, normalized, StringComparison.Ordinal))
            {
                return;
            }

            if (string.Equals(normalized, ViewerInteractionModes.Navigate, StringComparison.Ordinal))
            {
                _dragStartAnchorSnapshot = null;
                _dragStartWasDirty = false;
            }

            ActiveInteractionMode = normalized;
            _host.SendSetInteractionMode(new SetInteractionModePayload { Mode = normalized });
        }

        public void ApplyInteractionModeChanged(string mode)
        {
            if (_isDisposed())
            {
                return;
            }

            string normalized = NormalizeInteractionMode(mode);
            if (string.Equals(normalized, ViewerInteractionModes.Navigate, StringComparison.Ordinal))
            {
                _dragStartAnchorSnapshot = null;
                _dragStartWasDirty = false;
            }

            ActiveInteractionMode = normalized;
        }

        public void ApplyModelMoved(double deltaEastMeters, double deltaNorthMeters, bool final)
        {
            if (_isDisposed() || !CanEditLocation || _latestGeoContext == null || _draftAnchor == null)
            {
                return;
            }

            if (double.IsNaN(deltaEastMeters) || double.IsInfinity(deltaEastMeters) ||
                double.IsNaN(deltaNorthMeters) || double.IsInfinity(deltaNorthMeters))
            {
                return;
            }

            if (_dragStartAnchorSnapshot == null)
            {
                _dragStartAnchorSnapshot = _draftAnchor.Clone();
                _dragStartWasDirty = IsDirty;
            }

            GeolocationAnchor snapshot = _dragStartAnchorSnapshot;
            bool isZeroDelta = Math.Abs(deltaEastMeters) <= 1e-9 && Math.Abs(deltaNorthMeters) <= 1e-9;

            if (isZeroDelta)
            {
                _draftAnchor.LatitudeDegrees = snapshot.LatitudeDegrees;
                _draftAnchor.LongitudeDegrees = snapshot.LongitudeDegrees;
                _draftAnchor.Provenance = snapshot.Provenance;
                IsDirty = _dragStartWasDirty;
            }
            else
            {
                _draftGeneration++;
                CancelPendingLookup();
                ClearSearchCandidates();

                GeolocationFrame dragStartFrame = CreateGeolocationFrame(snapshot);

                Wgs84Coordinate movedCoord = dragStartFrame.EnuToWgs84(
                    new EnuPointMeters(deltaEastMeters, deltaNorthMeters, 0.0));

                _draftAnchor.LatitudeDegrees = movedCoord.LatitudeDegrees;
                _draftAnchor.LongitudeDegrees = movedCoord.LongitudeDegrees;
                _draftAnchor.Provenance = "Manual";
                IsDirty = true;
            }

            OnPropertyChanged(nameof(CoordinatesSummary));
            _onDraftPlacementChanged?.Invoke();
            PushPlacementUpdate(flyTo: false);

            if (final)
            {
                _dragStartAnchorSnapshot = null;
                _dragStartWasDirty = false;
            }
        }

        private static string NormalizeInteractionMode(string? mode)
        {
            if (string.Equals(mode, ViewerInteractionModes.MoveModel, StringComparison.Ordinal))
            {
                return ViewerInteractionModes.MoveModel;
            }

            if (string.Equals(mode, ViewerInteractionModes.DrawLotBoundary, StringComparison.Ordinal))
            {
                return ViewerInteractionModes.DrawLotBoundary;
            }

            if (string.Equals(mode, ViewerInteractionModes.PickStreetGrade, StringComparison.Ordinal))
            {
                return ViewerInteractionModes.PickStreetGrade;
            }

            return ViewerInteractionModes.Navigate;
        }

        public async Task<bool> AcquireFromModelAsync()
        {
            if (!CanEditLocation || IsRevitBusy || IsSearching || _disposed || _isDisposed())
            {
                return false;
            }

            ErrorBannerMessage = string.Empty;
            WarningBannerMessage = string.Empty;
            SetLocalOperationBusy(true);
            try
            {
                RevitDispatchOutcome<TilesViewerDocumentContext> dispatchOutcome =
                    await _dispatcher.DispatchAsync<object?, TilesViewerDocumentContext>(
                        null,
                        (adapter, _, __, ___) => adapter.HarvestViewerContext(),
                        RevitDispatchMode.CoalesceLatest);

                if (_disposed || _isDisposed())
                {
                    return false;
                }

                if (!dispatchOutcome.IsSuccess || dispatchOutcome.Value == null)
                {
                    ErrorBannerMessage = dispatchOutcome.Status == DispatchStatus.BusyRejected
                        ? "Revit is currently busy. Uncommitted Locate edits are preserved — try Acquire again when Revit is idle."
                        : _scrub(dispatchOutcome.ErrorMessage ?? "Unable to refresh linked and open model candidates.");
                    return false;
                }

                ApplyContext(dispatchOutcome.Value);
                if (!CanEditLocation || _latestGeoContext == null)
                {
                    ErrorBannerMessage = "Cannot acquire geolocation because the active project geolocation state is read-only or unavailable.";
                    return false;
                }

                IReadOnlyList<GeolocationAcquireCandidate> selectable =
                    GeolocationAcquireEngine.GetSelectableCandidates(_latestGeoContext.AcquireCandidates);
                if (selectable.Count == 0)
                {
                    bool hasNewerSchema = _latestGeoContext.AcquireCandidates != null &&
                                          _latestGeoContext.AcquireCandidates.Any(c => c.IsNewerSchemaVersion);
                    string emptyMessage = hasNewerSchema
                        ? $"No compatible saved Geolocation Anchors were found in loaded links or open projects (some models store Schema v > {GeolocationAnchor.CurrentSchemaVersion})."
                        : "No loaded linked models or open project documents with a saved Geolocation Anchor were found.";

                    ErrorBannerMessage = emptyMessage;
                    _setStatus?.Invoke(emptyMessage);
                    return false;
                }

                var options = new List<UserPickerOption>(selectable.Count);
                var candidateByOptionId = new Dictionary<string, GeolocationAcquireCandidate>(selectable.Count, StringComparer.Ordinal);
                for (int i = 0; i < selectable.Count; i++)
                {
                    GeolocationAcquireCandidate candidate = selectable[i];
                    string id = i.ToString(CultureInfo.InvariantCulture);
                    options.Add(new UserPickerOption(id, candidate.DisplayLabel, FormatCandidateDescription(candidate)));
                    candidateByOptionId[id] = candidate;
                }

                UserPickerOption? picked = _selectionService?.PickOption(
                    "Acquire Geolocation Anchor",
                    "Select a loaded linked model or open project with a saved Geolocation Anchor:",
                    options);
                if (picked == null || !candidateByOptionId.TryGetValue(picked.Id, out GeolocationAcquireCandidate? chosen))
                {
                    return false;
                }

                GeolocationAcquireOutcome outcome = GeolocationAcquireEngine.AcquireFromCandidate(_latestGeoContext, chosen);
                if (!outcome.Succeeded || outcome.AcquiredAnchor == null)
                {
                    string error = _scrub(outcome.ErrorMessage ?? $"Failed to acquire Geolocation Anchor from '{chosen.DocumentTitle}'.");
                    ErrorBannerMessage = error;
                    _setStatus?.Invoke(error);
                    return false;
                }

                if (outcome.RequiresUnlinkedConfirmation && _promptService != null)
                {
                    string prompt = $"{outcome.WarningMessage}\n\nProceed with acquiring geolocation from '{chosen.DocumentTitle}'?";
                    if (!_promptService.ConfirmAction(prompt, "Acquire from Unlinked Model"))
                    {
                        return false;
                    }
                }

                GeolocationAnchor acquired = outcome.AcquiredAnchor;
                _draftGeneration++;
                CancelPendingLookup();
                ClearSearchCandidates();
                SetDraftAnchor(acquired);
                IsDirty = true;
                UpdateStatusBadge();
                _onDraftPlacementChanged?.Invoke();
                PushPlacementUpdate(flyTo: true);

                string status = acquired.NeedsRefinement
                    ? $"Acquired draft from '{chosen.DocumentTitle}' (Needs Review — click Save Location to persist)."
                    : $"Acquired draft from '{chosen.DocumentTitle}' (click Save Location to persist).";
                _setStatus?.Invoke(status);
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

        private static string FormatCandidateDescription(GeolocationAcquireCandidate candidate)
        {
            if (candidate.StoredAnchor == null)
            {
                return string.Empty;
            }

            string coords = string.Format(
                CultureInfo.InvariantCulture,
                "{0:F6}°, {1:F6}°",
                candidate.StoredAnchor.LatitudeDegrees,
                candidate.StoredAnchor.LongitudeDegrees);

            if (candidate.SourceKind == GeolocationSourceKind.OpenUnlinkedDocument)
            {
                return $"{coords} — {GeolocationAcquireEngine.UnlinkedModelConfirmationWarning}";
            }

            if (candidate.IsSharedCoordinates)
            {
                return string.IsNullOrWhiteSpace(candidate.SharedSiteName)
                    ? $"{coords} — Shared Coordinates"
                    : $"{coords} — Shared site '{candidate.SharedSiteName}'";
            }

            return $"{coords} — Unshared link (projected via link transform; Needs Review)";
        }

        private void RunWithDraftUpdatesSuppressed(Action action)
        {
            _suppressDraftUpdateDepth++;
            try
            {
                action();
            }
            finally
            {
                _suppressDraftUpdateDepth--;
            }
        }

        private GeolocationFrame CreateGeolocationFrame(GeolocationAnchor anchor)
        {
            if (_latestGeoContext == null)
            {
                throw new InvalidOperationException("Geolocation context is unavailable.");
            }

            return new GeolocationFrame(
                anchor,
                internalOriginSharedEastFeet: _latestGeoContext.ActiveLocationEastWestFeet,
                internalOriginSharedNorthFeet: _latestGeoContext.ActiveLocationNorthSouthFeet,
                internalOriginSharedElevationFeet: _latestGeoContext.ActiveLocationElevationFeet,
                nativeTrueNorthDegrees: _latestGeoContext.NativeTrueNorthDegrees);
        }

        private void SetDraftAnchor(GeolocationAnchor anchor)
        {
            _dragStartAnchorSnapshot = null;
            _dragStartWasDirty = false;
            _draftAnchor = anchor;
            RunWithDraftUpdatesSuppressed(() =>
            {
                TrueNorthAngleDegrees = anchor.TrueNorthAngleDegrees;
                SyncLotBoundariesFromDraft();
                VerticalDatumMode = anchor.VerticalDatumMode;
                SyncSelectedLevelFromAnchor(anchor);
                GroundElevationAslMeters = anchor.GroundElevationAslMeters;
                VerticalNudgeMeters = anchor.VerticalNudgeMeters;
                RefreshFormattedLengthFields();
                OnPropertyChanged(nameof(CoordinatesSummary));
                OnPropertyChanged(nameof(NeedsRefinement));
                OnPropertyChanged(nameof(SourceModelTitle));
            });

            if (anchor.VerticalDatumMode == VerticalDatumMode.SurveyedAsl && IsPickStreetGradeActive)
            {
                SetInteractionMode(ViewerInteractionModes.Navigate);
            }
        }

        private void RebuildAvailableLevels(IReadOnlyList<RevitLevelInfo>? levels)
        {
            RunWithDraftUpdatesSuppressed(() =>
            {
                _customProjectedLevel = null;
                AvailableLevels.Clear();
                if (levels == null)
                {
                    return;
                }

                foreach (RevitLevelInfo level in levels)
                {
                    AvailableLevels.Add(level);
                }
            });
        }

        private void SyncSelectedLevelFromAnchor(GeolocationAnchor anchor)
        {
            RunWithDraftUpdatesSuppressed(() =>
            {
                if (_customProjectedLevel != null)
                {
                    AvailableLevels.Remove(_customProjectedLevel);
                    _customProjectedLevel = null;
                }

                RevitLevelInfo? matchedLevel = AvailableLevels.FirstOrDefault(l =>
                    string.Equals(l.Name, anchor.ReferenceLevelName, StringComparison.Ordinal) &&
                    Math.Abs(l.InternalElevationFeet - anchor.ReferenceLevelInternalZFeet) <= 1e-4);

                if (matchedLevel == null && anchor.VerticalDatumMode == VerticalDatumMode.LocalReference)
                {
                    if (string.IsNullOrWhiteSpace(anchor.ReferenceLevelName))
                    {
                        matchedLevel = AvailableLevels
                            .OrderBy(l => Math.Abs(l.InternalElevationFeet - anchor.ReferenceLevelInternalZFeet))
                            .FirstOrDefault(l => Math.Abs(l.InternalElevationFeet - anchor.ReferenceLevelInternalZFeet) <= 1e-4);
                    }

                    if (matchedLevel == null &&
                        (!string.IsNullOrWhiteSpace(anchor.ReferenceLevelName) || Math.Abs(anchor.ReferenceLevelInternalZFeet) > 1e-4))
                    {
                        string customName = string.IsNullOrWhiteSpace(anchor.ReferenceLevelName)
                            ? string.Format(CultureInfo.InvariantCulture, "Custom ({0:F2} ft)", anchor.ReferenceLevelInternalZFeet)
                            : string.Format(CultureInfo.InvariantCulture, "{0} ({1:F2} ft)", anchor.ReferenceLevelName, anchor.ReferenceLevelInternalZFeet);
                        _customProjectedLevel = new RevitLevelInfo(customName, anchor.ReferenceLevelInternalZFeet);
                        AvailableLevels.Add(_customProjectedLevel);
                        matchedLevel = _customProjectedLevel;
                    }
                }

                SelectedLevel = matchedLevel
                    ?? AvailableLevels.OrderBy(l => Math.Abs(l.InternalElevationFeet)).FirstOrDefault();
            });
        }

        private void RefreshFormattedLengthFields()
        {
            SyncGroundElevationText();
            SyncVerticalNudgeText();
            GroundElevationValidationMessage = string.Empty;
            VerticalNudgeValidationMessage = string.Empty;
        }

        private void SyncGroundElevationText()
        {
            _groundElevationAslText = DisplayUnitFormatter.FormatFromMeters(_groundElevationAslMeters, _selectedDisplayUnit);
            OnPropertyChanged(nameof(GroundElevationAslText));
        }

        private void SyncVerticalNudgeText()
        {
            _verticalNudgeText = DisplayUnitFormatter.FormatFromMeters(_verticalNudgeMeters, _selectedDisplayUnit);
            OnPropertyChanged(nameof(VerticalNudgeText));
        }

        private void SyncLotBoundariesFromDraft()
        {
            RunWithDraftUpdatesSuppressed(() =>
            {
                LotBoundariesEnabled = _draftAnchor?.LotBoundariesEnabled ?? true;
                LotBoundaries.Clear();
                IReadOnlyList<LotBoundaryPolygon>? polygons = _draftAnchor?.LotBoundaries;
                if (polygons != null)
                {
                    for (int i = 0; i < polygons.Count; i++)
                    {
                        LotBoundaryPolygon poly = polygons[i];
                        if (poly == null) continue;
                        string id = string.IsNullOrWhiteSpace(poly.Id) ? $"lot-{i + 1}" : poly.Id;
                        poly.Id = id;
                        string name = string.IsNullOrWhiteSpace(poly.Name) ? $"Lot {i + 1}" : poly.Name;
                        poly.Name = name;
                        LotBoundaries.Add(new LotBoundaryItemViewModel(
                            id,
                            name,
                            poly.IsEnabled,
                            poly.Vertices?.Count ?? 0,
                            OnLotBoundaryItemEnabledChanged));
                    }
                }
            });
        }

        private void OnLotBoundaryItemEnabledChanged(LotBoundaryItemViewModel item, bool isEnabled)
        {
            if (IsSuppressingDraftUpdates || !CanEditLocation || _draftAnchor == null)
            {
                return;
            }

            IReadOnlyList<LotBoundaryPolygon> polygons = _draftAnchor.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
            bool changed = false;
            foreach (LotBoundaryPolygon poly in polygons)
            {
                if (string.Equals(poly.Id, item.Id, StringComparison.Ordinal))
                {
                    if (poly.IsEnabled != isEnabled)
                    {
                        poly.IsEnabled = isEnabled;
                        changed = true;
                    }
                    break;
                }
            }

            if (!changed)
            {
                return;
            }

            _draftGeneration++;
            IsDirty = true;
            _onDraftPlacementChanged?.Invoke();
            PushLotBoundaries();
        }

        private static string NextDrawnLotName(IReadOnlyList<LotBoundaryPolygon> existing)
        {
            const string prefix = "Drawn Lot ";
            int maxIndex = 0;
            foreach (LotBoundaryPolygon poly in existing)
            {
                if (poly != null &&
                    !string.IsNullOrWhiteSpace(poly.Name) &&
                    poly.Name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    string suffix = poly.Name.Substring(prefix.Length).Trim();
                    if (int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > maxIndex)
                    {
                        maxIndex = n;
                    }
                }
            }

            return $"{prefix}{maxIndex + 1}";
        }

        private void PushPlacementUpdate(bool flyTo)
        {
            TilesViewerPlacementOutcome placement = BuildCurrentPlacement();
            if (placement.CanLoadModel && placement.Placement != null)
            {
                _host.SendUpdatePlacement(new UpdatePlacementPayload
                {
                    Placement = placement.Placement,
                    FlyTo = flyTo ? true : (bool?)null,
                    LotBoundaries = BuildCurrentLotBoundariesPayload()
                });
            }

            PlacementUpdated?.Invoke(placement);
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

        private bool ShouldRunOnlineAutoSeed(GeolocationReadContextOutcome context, GeolocationAutoSeedResult seed)
        {
            if (_quotaGuard == null)
            {
                return false;
            }

            if (seed.Provenance == AutoSeedProvenance.Unlocated ||
                seed.Provenance == AutoSeedProvenance.BostonDefaultFiltered)
            {
                return !string.IsNullOrWhiteSpace(context.ProjectAddress);
            }

            if (seed.Provenance == AutoSeedProvenance.NativeSiteLocation)
            {
                return seed.DraftAnchor.VerticalDatumMode == VerticalDatumMode.LocalReference &&
                       Math.Abs(seed.DraftAnchor.GroundElevationAslMeters) < 1e-9;
            }

            return false;
        }

        private async Task RunSmartAutoSeedAsync(
            GeolocationReadContextOutcome context,
            GeolocationAutoSeedResult seed,
            bool isRedetect)
        {
            CancellationToken ct = BeginNewLookupToken();
            long capturedGeneration = _draftGeneration;

            try
            {
                if (seed.Provenance == AutoSeedProvenance.LinkedModelAnchor)
                {
                    if (isRedetect)
                    {
                        ApplyRedetectDraft(seed.DraftAnchor.Clone(), capturedGeneration, ct);
                    }
                    return;
                }

                if (seed.Provenance == AutoSeedProvenance.Unlocated ||
                    seed.Provenance == AutoSeedProvenance.BostonDefaultFiltered)
                {
                    if (string.IsNullOrWhiteSpace(context.ProjectAddress) || _quotaGuard == null)
                    {
                        if (isRedetect)
                        {
                            GeolocationAnchor fallback = CreateBostonFallbackAnchor(seed, context);
                            ApplyRedetectDraft(fallback, capturedGeneration, ct);
                        }
                        return;
                    }

                    GoogleMapsGeocodeOutcome geocode = await _quotaGuard.GeocodeAddressAsync(
                        context.ProjectAddress!,
                        ct);

                    if (IsStaleOrDisposed(capturedGeneration, ct))
                    {
                        return;
                    }

                    if (!geocode.IsSuccess || geocode.Candidates.Count == 0)
                    {
                        ErrorBannerMessage = FormatGoogleMapsErrorBanner(
                            geocode.ErrorKind,
                            geocode.ErrorMessage,
                            "address lookup");
                        GeolocationAnchor fallback = CreateBostonFallbackAnchor(seed, context);
                        ApplyAutoSeedResult(fallback, isRedetect, flyTo: isRedetect);
                        return;
                    }

                    GoogleMapsGeocodeCandidate top = geocode.Candidates[0];
                    GeolocationAnchor seeded = seed.DraftAnchor.Clone();
                    seeded.LatitudeDegrees = top.LatitudeDegrees;
                    seeded.LongitudeDegrees = top.LongitudeDegrees;
                    seeded.NeedsRefinement = false;
                    seeded.Provenance = "AutoSeeded";

                    if (!await TryApplyTerrainElevationAsync(seeded, capturedGeneration, ct))
                    {
                        return;
                    }

                    _hasOnlineSeededPlacement = true;
                    ApplyAutoSeedResult(seeded, isRedetect, flyTo: isRedetect);
                    _setStatus?.Invoke($"Auto-seeded site from '{top.FormattedAddress}'.");
                    return;
                }

                if (seed.Provenance == AutoSeedProvenance.NativeSiteLocation)
                {
                    GeolocationAnchor seeded = seed.DraftAnchor.Clone();
                    seeded.NeedsRefinement = false;

                    if (seeded.VerticalDatumMode == VerticalDatumMode.LocalReference &&
                        Math.Abs(seeded.GroundElevationAslMeters) < 1e-9 &&
                        _quotaGuard != null)
                    {
                        GoogleMapsElevationOutcome elevation = await _quotaGuard.GetElevationAsync(
                            seeded.LatitudeDegrees,
                            seeded.LongitudeDegrees,
                            ct);

                        if (IsStaleOrDisposed(capturedGeneration, ct))
                        {
                            return;
                        }

                        if (elevation.IsSuccess && elevation.ElevationMeters.HasValue)
                        {
                            double terrainMeters = elevation.ElevationMeters.Value;
                            seeded.GroundElevationAslMeters = terrainMeters;
                            RecordFetchedTerrain(seeded.LatitudeDegrees, seeded.LongitudeDegrees, terrainMeters);
                            seeded.VerticalNudgeMeters = 0.0;
                            seeded.VerticalDatumMode = GeolocationAutoSeeder.ShouldUpgradeToSurveyedAsl(
                                context,
                                terrainMeters,
                                seeded.ReferenceLevelInternalZFeet)
                                ? VerticalDatumMode.SurveyedAsl
                                : VerticalDatumMode.LocalReference;
                            _hasOnlineSeededPlacement = true;
                            ApplyAutoSeedResult(seeded, isRedetect, flyTo: isRedetect);
                            return;
                        }

                        ErrorBannerMessage = FormatGoogleMapsErrorBanner(
                            elevation.ErrorKind,
                            elevation.ErrorMessage,
                            "terrain elevation lookup",
                            ElevationFallbackHint);
                    }

                    if (isRedetect)
                    {
                        ApplyRedetectDraft(seeded, capturedGeneration, ct);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelled by newer lookup or window disposal.
            }
            catch (ObjectDisposedException)
            {
                // Disposed while lookup was in flight.
            }
            catch (Exception ex)
            {
                if (!IsStaleOrDisposed(capturedGeneration, ct))
                {
                    ErrorBannerMessage = _scrub(ex.Message);
                }
            }
        }

        private void ApplyRedetectDraft(GeolocationAnchor anchor, long capturedGeneration, CancellationToken ct)
        {
            if (IsStaleOrDisposed(capturedGeneration, ct))
            {
                return;
            }

            ApplyAutoSeedResult(anchor, isRedetect: true, flyTo: true);
        }

        private void ApplyAutoSeedResult(GeolocationAnchor anchor, bool isRedetect, bool flyTo)
        {
            if (!isRedetect)
            {
                _initialSeedAnchor = anchor.Clone();
                IsDirty = false;
            }
            else
            {
                IsDirty = true;
            }

            SetDraftAnchor(anchor);
            UpdateStatusBadge();
            _onDraftPlacementChanged?.Invoke();

            bool priorApplyingLaunch = _isApplyingLaunchAutoSeedResult;
            if (!isRedetect)
            {
                _isApplyingLaunchAutoSeedResult = true;
            }

            try
            {
                if (flyTo && (isRedetect || _hasLoadedModel()))
                {
                    PushPlacementUpdate(flyTo: true);
                }
                else if (_hasLoadedModel())
                {
                    PushPlacementUpdate(flyTo: false);
                }
                else
                {
                    TilesViewerPlacementOutcome placement = BuildCurrentPlacement();
                    PlacementUpdated?.Invoke(placement);
                }
            }
            finally
            {
                _isApplyingLaunchAutoSeedResult = priorApplyingLaunch;
            }
        }

        private void RecordFetchedTerrain(double latitudeDegrees, double longitudeDegrees, double elevationMeters)
        {
            if (!HasValidNonZeroCoordinates(latitudeDegrees, longitudeDegrees) ||
                double.IsNaN(elevationMeters) ||
                double.IsInfinity(elevationMeters))
            {
                return;
            }

            _fetchedTerrainMeters[ToTerrainCacheKey(latitudeDegrees, longitudeDegrees)] = elevationMeters;
        }

        private static (long LatE6, long LonE6) ToTerrainCacheKey(double latitudeDegrees, double longitudeDegrees)
        {
            return (
                (long)Math.Round(latitudeDegrees * 1_000_000.0, MidpointRounding.AwayFromZero),
                (long)Math.Round(longitudeDegrees * 1_000_000.0, MidpointRounding.AwayFromZero));
        }

        private static bool HasValidNonZeroCoordinates(double latitudeDegrees, double longitudeDegrees)
        {
            return !double.IsNaN(latitudeDegrees) &&
                   !double.IsInfinity(latitudeDegrees) &&
                   !double.IsNaN(longitudeDegrees) &&
                   !double.IsInfinity(longitudeDegrees) &&
                   (Math.Abs(latitudeDegrees) > 1e-6 || Math.Abs(longitudeDegrees) > 1e-6);
        }

        private CancellationToken BeginNewLookupToken()
        {
            CancelPendingLookup();
            _lookupCts = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token);
            return _lookupCts.Token;
        }

        private void CancelPendingLookup()
        {
            CancellationTokenSource? prior = _lookupCts;
            _lookupCts = null;
            if (prior != null)
            {
                try
                {
                    prior.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                finally
                {
                    prior.Dispose();
                }
            }
        }

        private bool IsStaleOrDisposed(long capturedGeneration, CancellationToken ct)
        {
            return _disposed || _isDisposed() || ct.IsCancellationRequested || capturedGeneration != _draftGeneration;
        }

        private string FormatGoogleMapsErrorBanner(
            GoogleMapsApiErrorKind errorKind,
            string? rawMessage,
            string operationLabel,
            string? fallbackHint = null)
        {
            string detail = _scrub(rawMessage);
            string prefix = errorKind switch
            {
                GoogleMapsApiErrorKind.RequestDenied =>
                    $"Google Maps {operationLabel} was denied (403 / REQUEST_DENIED). Check API key restrictions or billing.",
                GoogleMapsApiErrorKind.OverQueryLimit =>
                    $"Google Maps {operationLabel} exceeded API rate/quota limits (OVER_QUERY_LIMIT).",
                GoogleMapsApiErrorKind.ZeroResults =>
                    $"Google Maps {operationLabel} returned no matching results (ZERO_RESULTS).",
                GoogleMapsApiErrorKind.OfflineOrTimeout =>
                    $"Google Maps {operationLabel} failed (offline or request timed out).",
                GoogleMapsApiErrorKind.QuotaExceeded =>
                    $"Session Google Maps quota limit reached during {operationLabel}.",
                GoogleMapsApiErrorKind.Throttled =>
                    $"Google Maps {operationLabel} was throttled; please wait a moment and try again.",
                GoogleMapsApiErrorKind.NotConfigured =>
                    "Google Maps API key is not configured on this workstation.",
                _ =>
                    $"Google Maps {operationLabel} failed."
            };

            string message = string.IsNullOrWhiteSpace(detail)
                ? prefix
                : $"{prefix} ({detail})";

            if (!string.IsNullOrWhiteSpace(fallbackHint))
            {
                message = $"{message} {fallbackHint}";
            }

            return _scrub(message);
        }

        private static GeolocationAnchor CreateBostonFallbackAnchor(
            GeolocationAutoSeedResult seed,
            GeolocationReadContextOutcome context)
        {
            GeolocationAnchor fallback = seed.DraftAnchor.Clone();
            fallback.LatitudeDegrees = BostonFallbackLatitudeDegrees;
            fallback.LongitudeDegrees = BostonFallbackLongitudeDegrees;
            fallback.GroundElevationAslMeters = 0.0;
            fallback.VerticalNudgeMeters = 0.0;
            fallback.NeedsRefinement = false;
            return fallback;
        }

        private static GeolocationAnchor CreateSeedAnchorFromResult(
            GeolocationAutoSeedResult seed,
            GeolocationReadContextOutcome context)
        {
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

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelPendingLookup();
            try
            {
                _sessionCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                _sessionCts.Dispose();
            }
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
