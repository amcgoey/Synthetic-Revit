using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Geolocation.ViewModels
{
    /// <summary>
    /// ViewModel for inspecting, editing, saving, resetting, and clearing a project's geolocation anchor.
    /// </summary>
    public sealed class ProjectGeolocationViewModel : ViewModelBase
    {
        private readonly IRevitGeolocationAdapter _adapter;
        private readonly IUserPromptService _promptService;
        private readonly IGeolocationAcquirePicker? _acquirePicker;

        private GeolocationReadContextOutcome _latestContext = new GeolocationReadContextOutcome();
        private GeolocationAnchor _baselineDraft = new GeolocationAnchor();
        private IReadOnlyList<LotBoundaryPolygon> _preservedLotBoundaries = Array.Empty<LotBoundaryPolygon>();
        private NativeRevitBaseline? _preservedNativeBaseline;
        private string? _preservedSourceModelTitle;
        private string? _preservedSourceDocumentUniqueId;
        private double? _preservedHeadingOverrideDegrees;
        private double? _preservedGridConvergenceDegrees;
        private string? _preservedProvenance;
        private bool _needsRefinement;
        private RevitLevelInfo? _customProjectedLevel;

        private string _documentTitle = string.Empty;
        private bool _isUnsupportedDocument;
        private string _unsupportedMessage = string.Empty;
        private bool _isCorruptAnchor;
        private bool _isNewerSchemaVersion;
        private int _storedSchemaVersion;
        private bool _hasSavedAnchor;
        private bool _isDirty;
        private AutoSeedProvenance? _autoSeedProvenance;
        private bool _nativeDrifted;
        private string _driftBannerMessage = string.Empty;
        private string _statusMessage = string.Empty;

        private double _latitudeDegrees;
        private double _longitudeDegrees;
        private double _anchorSharedEastFeet;
        private double _anchorSharedNorthFeet;
        private double _trueNorthAngleDegrees;
        private VerticalDatumMode _verticalDatumMode = VerticalDatumMode.LocalReference;
        private RevitLevelInfo? _selectedLevel;
        private double _groundElevationAslMeters;
        private double _verticalNudgeMeters;

        private readonly RelayCommand _saveAnchorCommand;
        private readonly RelayCommand _acquireFromModelCommand;
        private readonly RelayCommand _resetCommand;
        private readonly RelayCommand _clearAnchorCommand;
        private readonly RelayCommand _syncToRevitCommand;
        private readonly RelayCommand _keepSyntheticCommand;
        private readonly RelayCommand _adoptRevitChangesCommand;
        private readonly RelayCommand _closeCommand;

        /// <summary>
        /// Raised when the ViewModel requests the host window to close.
        /// </summary>
        public event Action<bool>? RequestClose;

        /// <summary>
        /// Initializes a new instance of the <see cref="ProjectGeolocationViewModel"/> class.
        /// </summary>
        public ProjectGeolocationViewModel(
            IRevitGeolocationAdapter adapter,
            IUserPromptService promptService,
            IGeolocationAcquirePicker? acquirePicker = null)
        {
            _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
            _promptService = promptService ?? throw new ArgumentNullException(nameof(promptService));
            _acquirePicker = acquirePicker;

            AvailableLevels = new ObservableCollection<RevitLevelInfo>();
            VerticalDatumModes = new[] { VerticalDatumMode.LocalReference, VerticalDatumMode.SurveyedAsl };

            _saveAnchorCommand = new RelayCommand(_ => ExecuteSaveAnchor(), _ => CanExecuteSaveAnchor());
            _acquireFromModelCommand = new RelayCommand(_ => ExecuteAcquireFromModel(), _ => CanExecuteAcquireFromModel());
            _resetCommand = new RelayCommand(_ => ExecuteReset(), _ => CanExecuteReset());
            _clearAnchorCommand = new RelayCommand(_ => ExecuteClearAnchor(), _ => CanExecuteClearAnchor());
            _syncToRevitCommand = new RelayCommand(_ => ExecuteSyncToRevit(), _ => CanExecuteSyncToRevit());
            _keepSyntheticCommand = new RelayCommand(_ => ExecuteKeepSynthetic(), _ => CanExecuteDriftAction());
            _adoptRevitChangesCommand = new RelayCommand(_ => ExecuteAdoptRevitChanges(), _ => CanExecuteDriftAction());
            _closeCommand = new RelayCommand(_ => RequestClose?.Invoke(false));

            LoadFromAdapter();
        }

        public ObservableCollection<RevitLevelInfo> AvailableLevels { get; }
        public IReadOnlyList<VerticalDatumMode> VerticalDatumModes { get; }

        public ICommand SaveAnchorCommand => _saveAnchorCommand;
        public ICommand AcquireFromModelCommand => _acquireFromModelCommand;
        public ICommand ResetCommand => _resetCommand;
        public ICommand ClearAnchorCommand => _clearAnchorCommand;
        public ICommand SyncToRevitCommand => _syncToRevitCommand;
        public ICommand KeepSyntheticCommand => _keepSyntheticCommand;
        public ICommand AdoptRevitChangesCommand => _adoptRevitChangesCommand;
        public ICommand CloseCommand => _closeCommand;

        public string SyncToRevitToolTip
        {
            get
            {
                if (IsNewerSchemaVersion)
                {
                    return $"Cannot sync a newer-schema Geolocation Anchor (Schema v{StoredSchemaVersion} > v{GeolocationAnchor.CurrentSchemaVersion}).";
                }

                if (IsDirty || !HasSavedAnchor)
                {
                    return "Save Anchor before syncing to Revit";
                }

                return "Push saved Geolocation Anchor to native Revit SiteLocation and ActiveProjectLocation";
            }
        }

        public string DocumentTitle
        {
            get => _documentTitle;
            private set => SetProperty(ref _documentTitle, value);
        }

        public bool IsUnsupportedDocument
        {
            get => _isUnsupportedDocument;
            private set
            {
                if (SetProperty(ref _isUnsupportedDocument, value))
                {
                    OnPropertyChanged(nameof(IsEditable));
                    RefreshCommandStates();
                }
            }
        }

        public string UnsupportedMessage
        {
            get => _unsupportedMessage;
            private set => SetProperty(ref _unsupportedMessage, value);
        }

        public bool IsCorruptAnchor
        {
            get => _isCorruptAnchor;
            private set
            {
                if (SetProperty(ref _isCorruptAnchor, value))
                {
                    OnPropertyChanged(nameof(GeolocationStatusText));
                    RefreshCommandStates();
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
                    OnPropertyChanged(nameof(IsReadOnlyMode));
                    OnPropertyChanged(nameof(IsEditable));
                    OnPropertyChanged(nameof(GeolocationStatusText));
                    RefreshCommandStates();
                }
            }
        }

        public int StoredSchemaVersion
        {
            get => _storedSchemaVersion;
            private set => SetProperty(ref _storedSchemaVersion, value);
        }

        public bool IsReadOnlyMode => IsNewerSchemaVersion;
        public bool IsEditable => !IsUnsupportedDocument && !IsReadOnlyMode;

        public bool HasSavedAnchor
        {
            get => _hasSavedAnchor;
            private set
            {
                if (SetProperty(ref _hasSavedAnchor, value))
                {
                    OnPropertyChanged(nameof(IsGeolocated));
                    OnPropertyChanged(nameof(IsAutoSeededDraft));
                    OnPropertyChanged(nameof(GeolocationStatusText));
                    OnPropertyChanged(nameof(ProvenanceBadgeText));
                    RefreshCommandStates();
                }
            }
        }

        public bool IsGeolocated => HasSavedAnchor && !IsCorruptAnchor && !IsNewerSchemaVersion;
        public bool IsAutoSeededDraft => !HasSavedAnchor && !IsUnsupportedDocument && !IsCorruptAnchor && !IsNewerSchemaVersion;

        public AutoSeedProvenance? AutoSeedProvenance
        {
            get => _autoSeedProvenance;
            private set
            {
                if (SetProperty(ref _autoSeedProvenance, value))
                {
                    OnPropertyChanged(nameof(ProvenanceBadgeText));
                }
            }
        }

        public string ProvenanceBadgeText
        {
            get
            {
                if (IsUnsupportedDocument) return "Unsupported Document";
                if (IsNewerSchemaVersion) return "Newer Schema (Read-Only)";
                if (IsCorruptAnchor) return "Corrupt Anchor (Recovery)";
                if (HasSavedAnchor) return "Saved Anchor";

                return AutoSeedProvenance switch
                {
                    Platform.Geolocation.AutoSeedProvenance.LinkedModelAnchor => "Unsaved Draft • Acquired from Link",
                    Platform.Geolocation.AutoSeedProvenance.BostonDefaultFiltered => "Unsaved Draft • Default Boston Filtered",
                    Platform.Geolocation.AutoSeedProvenance.NativeSiteLocation => "Unsaved Draft • Native SiteLocation",
                    _ => "Unsaved Draft • Unlocated"
                };
            }
        }

        public bool NeedsRefinement
        {
            get => _needsRefinement;
            private set => SetProperty(ref _needsRefinement, value);
        }

        public string GeolocationStatusText
        {
            get
            {
                if (IsUnsupportedDocument) return "Unsupported Document";
                if (IsNewerSchemaVersion) return $"Read-Only (Schema v{StoredSchemaVersion} > v{GeolocationAnchor.CurrentSchemaVersion})";
                if (IsCorruptAnchor) return "Corrupt Stored Anchor (Recovery Mode)";
                if (HasSavedAnchor) return "Geolocated (Saved)";
                return "Not Geolocated";
            }
        }

        public bool IsDirty
        {
            get => _isDirty;
            private set
            {
                if (SetProperty(ref _isDirty, value))
                {
                    OnPropertyChanged(nameof(DirtyIndicatorText));
                    RefreshCommandStates();
                }
            }
        }

        public string DirtyIndicatorText => IsDirty ? "Unsaved changes" : string.Empty;

        public bool NativeDrifted
        {
            get => _nativeDrifted;
            private set
            {
                if (SetProperty(ref _nativeDrifted, value))
                {
                    RefreshCommandStates();
                }
            }
        }

        public string DriftBannerMessage
        {
            get => _driftBannerMessage;
            private set => SetProperty(ref _driftBannerMessage, value);
        }

        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetProperty(ref _statusMessage, value);
        }

        public double LatitudeDegrees
        {
            get => _latitudeDegrees;
            set
            {
                if (SetProperty(ref _latitudeDegrees, value))
                {
                    NotifyVerticalPreviewChanged();
                    RecomputeDirty();
                }
            }
        }

        public double LongitudeDegrees
        {
            get => _longitudeDegrees;
            set
            {
                if (SetProperty(ref _longitudeDegrees, value))
                {
                    NotifyVerticalPreviewChanged();
                    RecomputeDirty();
                }
            }
        }

        public double AnchorSharedEastFeet
        {
            get => _anchorSharedEastFeet;
            set
            {
                if (SetProperty(ref _anchorSharedEastFeet, value))
                {
                    RecomputeDirty();
                }
            }
        }

        public double AnchorSharedNorthFeet
        {
            get => _anchorSharedNorthFeet;
            set
            {
                if (SetProperty(ref _anchorSharedNorthFeet, value))
                {
                    RecomputeDirty();
                }
            }
        }

        public double TrueNorthAngleDegrees
        {
            get => _trueNorthAngleDegrees;
            set
            {
                if (SetProperty(ref _trueNorthAngleDegrees, value))
                {
                    RecomputeDirty();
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
                    OnPropertyChanged(nameof(IsLocalReferenceMode));
                    NotifyVerticalPreviewChanged();
                    RecomputeDirty();
                }
            }
        }

        public bool IsLocalReferenceMode => VerticalDatumMode == VerticalDatumMode.LocalReference;

        public RevitLevelInfo? SelectedLevel
        {
            get => _selectedLevel;
            set
            {
                if (SetProperty(ref _selectedLevel, value))
                {
                    NotifyVerticalPreviewChanged();
                    RecomputeDirty();
                }
            }
        }

        public double GroundElevationAslMeters
        {
            get => _groundElevationAslMeters;
            set
            {
                if (SetProperty(ref _groundElevationAslMeters, value))
                {
                    NotifyVerticalPreviewChanged();
                    RecomputeDirty();
                }
            }
        }

        public double VerticalNudgeMeters
        {
            get => _verticalNudgeMeters;
            set
            {
                if (SetProperty(ref _verticalNudgeMeters, value))
                {
                    NotifyVerticalPreviewChanged();
                    RecomputeDirty();
                }
            }
        }

        public double Egm96UndulationMeters =>
            Egm96GeoidGrid.GetUndulationMeters(LatitudeDegrees, LongitudeDegrees);

        public double PreviewOrthometricAslMeters =>
            VerticalDatumMode == VerticalDatumMode.SurveyedAsl ? 0.0 : GroundElevationAslMeters;

        public double PreviewWgs84EllipsoidHeightMeters =>
            PreviewOrthometricAslMeters + Egm96UndulationMeters + VerticalNudgeMeters;

        public double PreviewInternalOriginWgs84HeightMeters =>
            BuildPreviewFrame().RevitInternalToWgs84(new GeoPoint3D(0.0, 0.0, 0.0)).EllipsoidHeightMeters;

        public string Egm96UndulationPreviewText =>
            string.Format(CultureInfo.InvariantCulture, "{0:F3} m", Egm96UndulationMeters);

        public string PreviewOrthometricAslText =>
            string.Format(CultureInfo.InvariantCulture, "{0:F3} m", PreviewOrthometricAslMeters);

        public string PreviewWgs84EllipsoidHeightText =>
            string.Format(CultureInfo.InvariantCulture, "{0:F3} m", PreviewWgs84EllipsoidHeightMeters);

        public string PreviewInternalOriginWgs84HeightText =>
            string.Format(CultureInfo.InvariantCulture, "{0:F3} m", PreviewInternalOriginWgs84HeightMeters);

        /// <summary>
        /// Evaluates unsaved changes when the window is closing.
        /// Returns true to allow closing, or false to cancel close (e.g., user cancelled or save failed).
        /// </summary>
        public bool TryHandleWindowClosing()
        {
            if (!IsDirty || IsReadOnlyMode || IsUnsupportedDocument)
            {
                return true;
            }

            UnsavedChangesChoice choice = _promptService.PromptSaveDiscardCancel(
                "You have unsaved Geolocation Anchor changes.\n\nYes = Save Anchor\nNo = Discard Changes\nCancel = Keep Editing",
                "Unsaved Geolocation Changes");

            if (choice == UnsavedChangesChoice.Cancel)
            {
                return false;
            }

            if (choice == UnsavedChangesChoice.Discard)
            {
                ApplyAnchorToFields(_baselineDraft);
                IsDirty = false;
                return true;
            }

            return TrySaveAnchorInternal();
        }

        private void LoadFromAdapter()
        {
            GeolocationReadContextOutcome context = _adapter.ReadContext();
            _latestContext = context;
            DocumentTitle = context.DocumentTitle;

            AvailableLevels.Clear();
            foreach (RevitLevelInfo level in context.Levels)
            {
                AvailableLevels.Add(level);
            }

            if (!context.Succeeded || context.IsUnsupportedDocument)
            {
                IsUnsupportedDocument = true;
                UnsupportedMessage = context.ErrorMessage ?? "This document type does not support Project Geolocation.";
                StatusMessage = UnsupportedMessage;
                return;
            }

            IsUnsupportedDocument = false;
            UnsupportedMessage = string.Empty;

            if (context.StorageState == GeolocationStorageState.Valid && context.StoredAnchor != null)
            {
                HasSavedAnchor = true;
                IsCorruptAnchor = false;
                IsNewerSchemaVersion = false;
                AutoSeedProvenance = null;
                StoredSchemaVersion = context.StoredAnchor.SchemaVersion;
                _preservedLotBoundaries = context.StoredAnchor.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
                _preservedNativeBaseline = context.StoredAnchor.NativeBaseline;
                _preservedSourceModelTitle = context.StoredAnchor.SourceModelTitle;
                _preservedSourceDocumentUniqueId = context.StoredAnchor.SourceDocumentUniqueId;
                _preservedHeadingOverrideDegrees = context.StoredAnchor.HeadingOverrideDegrees;
                _preservedGridConvergenceDegrees = context.StoredAnchor.GridConvergenceDegrees;
                _preservedProvenance = context.StoredAnchor.Provenance;
                NeedsRefinement = context.StoredAnchor.NeedsRefinement;
                _baselineDraft = context.StoredAnchor.Clone();
                ApplyAnchorToFields(_baselineDraft);
                GeolocationDriftReport drift = GeolocationDriftDetector.DetectRevitDrift(context);
                NativeDrifted = drift.NativeDrifted;
                DriftBannerMessage = drift.NativeDrifted ? drift.Summary : string.Empty;
                StatusMessage = "Loaded saved Geolocation Anchor.";
            }
            else if (context.StorageState == GeolocationStorageState.CorruptAnchor)
            {
                HasSavedAnchor = false;
                IsCorruptAnchor = true;
                IsNewerSchemaVersion = false;
                AutoSeedProvenance = null;
                StoredSchemaVersion = 0;
                NativeDrifted = false;
                DriftBannerMessage = string.Empty;
                _preservedLotBoundaries = Array.Empty<LotBoundaryPolygon>();
                _preservedNativeBaseline = null;
                _preservedSourceModelTitle = null;
                _preservedSourceDocumentUniqueId = null;
                _preservedHeadingOverrideDegrees = null;
                _preservedGridConvergenceDegrees = null;
                _preservedProvenance = null;
                NeedsRefinement = false;
                _baselineDraft = GeolocationAutoSeeder.SeedFromNativeContext(context).DraftAnchor;
                ApplyAnchorToFields(_baselineDraft);
                StatusMessage = context.ErrorMessage ?? "Stored Geolocation Anchor JSON is corrupt. You can Clear Anchor or Save Anchor to overwrite.";
            }
            else if (context.StorageState == GeolocationStorageState.NewerSchemaVersion)
            {
                HasSavedAnchor = true;
                IsCorruptAnchor = false;
                IsNewerSchemaVersion = true;
                AutoSeedProvenance = null;
                StoredSchemaVersion = context.StoredSchemaVersion;
                NativeDrifted = false;
                DriftBannerMessage = string.Empty;
                _preservedLotBoundaries = Array.Empty<LotBoundaryPolygon>();
                _preservedNativeBaseline = null;
                _preservedSourceModelTitle = null;
                _preservedSourceDocumentUniqueId = null;
                _preservedHeadingOverrideDegrees = null;
                _preservedGridConvergenceDegrees = null;
                _preservedProvenance = null;
                NeedsRefinement = false;
                _baselineDraft = GeolocationAutoSeeder.SeedFromNativeContext(context).DraftAnchor;
                ApplyAnchorToFields(_baselineDraft);
                StatusMessage = $"This project stores a newer Geolocation Anchor (Schema v{context.StoredSchemaVersion}). Upgrade Synthetic to edit, or Clear Anchor to remove it.";
            }
            else
            {
                HasSavedAnchor = false;
                IsCorruptAnchor = false;
                IsNewerSchemaVersion = false;
                StoredSchemaVersion = 0;
                NativeDrifted = false;
                DriftBannerMessage = string.Empty;
                _preservedLotBoundaries = Array.Empty<LotBoundaryPolygon>();
                _preservedNativeBaseline = null;
                GeolocationAutoSeedResult seedResult = GeolocationAutoSeeder.SeedFromNativeContext(context);
                AutoSeedProvenance = seedResult.Provenance;
                _preservedSourceModelTitle = seedResult.DraftAnchor.SourceModelTitle;
                _preservedSourceDocumentUniqueId = seedResult.DraftAnchor.SourceDocumentUniqueId;
                _preservedHeadingOverrideDegrees = seedResult.DraftAnchor.HeadingOverrideDegrees;
                _preservedGridConvergenceDegrees = seedResult.DraftAnchor.GridConvergenceDegrees;
                _preservedProvenance = seedResult.DraftAnchor.Provenance;
                NeedsRefinement = seedResult.DraftAnchor.NeedsRefinement;
                _baselineDraft = seedResult.DraftAnchor;
                ApplyAnchorToFields(_baselineDraft);
                StatusMessage = $"No Geolocation Anchor saved yet ({seedResult.ProvenanceSummary}).";
            }

            IsDirty = false;
        }

        private void ApplyAnchorToFields(GeolocationAnchor anchor)
        {
            _preservedHeadingOverrideDegrees = anchor.HeadingOverrideDegrees;
            _preservedGridConvergenceDegrees = anchor.GridConvergenceDegrees;
            _preservedProvenance = anchor.Provenance;
            _latitudeDegrees = anchor.LatitudeDegrees;
            _longitudeDegrees = anchor.LongitudeDegrees;
            _anchorSharedEastFeet = anchor.AnchorSharedEastFeet;
            _anchorSharedNorthFeet = anchor.AnchorSharedNorthFeet;
            _trueNorthAngleDegrees = anchor.TrueNorthAngleDegrees;
            _verticalDatumMode = anchor.VerticalDatumMode;
            _groundElevationAslMeters = anchor.GroundElevationAslMeters;
            _verticalNudgeMeters = anchor.VerticalNudgeMeters;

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

                if (matchedLevel == null)
                {
                    string customName = string.IsNullOrWhiteSpace(anchor.ReferenceLevelName)
                        ? string.Format(CultureInfo.InvariantCulture, "Custom ({0:F2} ft)", anchor.ReferenceLevelInternalZFeet)
                        : string.Format(CultureInfo.InvariantCulture, "{0} ({1:F2} ft)", anchor.ReferenceLevelName, anchor.ReferenceLevelInternalZFeet);
                    _customProjectedLevel = new RevitLevelInfo(customName, anchor.ReferenceLevelInternalZFeet);
                    AvailableLevels.Add(_customProjectedLevel);
                    matchedLevel = _customProjectedLevel;
                }
            }

            _selectedLevel = matchedLevel
                ?? AvailableLevels.OrderBy(l => Math.Abs(l.InternalElevationFeet)).FirstOrDefault();

            OnPropertyChanged(nameof(LatitudeDegrees));
            OnPropertyChanged(nameof(LongitudeDegrees));
            OnPropertyChanged(nameof(AnchorSharedEastFeet));
            OnPropertyChanged(nameof(AnchorSharedNorthFeet));
            OnPropertyChanged(nameof(TrueNorthAngleDegrees));
            OnPropertyChanged(nameof(VerticalDatumMode));
            OnPropertyChanged(nameof(IsLocalReferenceMode));
            OnPropertyChanged(nameof(SelectedLevel));
            OnPropertyChanged(nameof(GroundElevationAslMeters));
            OnPropertyChanged(nameof(VerticalNudgeMeters));
            NotifyVerticalPreviewChanged();
        }

        private GeolocationFrame BuildPreviewFrame()
        {
            double internalOriginSharedEastFeet = _preservedNativeBaseline?.InternalOriginSharedEastFeet ?? 0.0;
            double internalOriginSharedNorthFeet = _preservedNativeBaseline?.InternalOriginSharedNorthFeet ?? 0.0;
            double internalOriginSharedElevFeet = _preservedNativeBaseline?.InternalOriginSharedElevationFeet ?? 0.0;

            return new GeolocationFrame(
                BuildCurrentDraftAnchor(),
                internalOriginSharedEastFeet,
                internalOriginSharedNorthFeet,
                internalOriginSharedElevFeet);
        }

        private void NotifyVerticalPreviewChanged()
        {
            OnPropertyChanged(nameof(Egm96UndulationMeters));
            OnPropertyChanged(nameof(PreviewOrthometricAslMeters));
            OnPropertyChanged(nameof(PreviewWgs84EllipsoidHeightMeters));
            OnPropertyChanged(nameof(PreviewInternalOriginWgs84HeightMeters));
            OnPropertyChanged(nameof(Egm96UndulationPreviewText));
            OnPropertyChanged(nameof(PreviewOrthometricAslText));
            OnPropertyChanged(nameof(PreviewWgs84EllipsoidHeightText));
            OnPropertyChanged(nameof(PreviewInternalOriginWgs84HeightText));
        }

        private GeolocationAnchor BuildCurrentDraftAnchor()
        {
            GeolocationAnchor draft = _baselineDraft.Clone();
            draft.SchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
            draft.LatitudeDegrees = LatitudeDegrees;
            draft.LongitudeDegrees = LongitudeDegrees;
            draft.AnchorSharedEastFeet = AnchorSharedEastFeet;
            draft.AnchorSharedNorthFeet = AnchorSharedNorthFeet;
            draft.TrueNorthAngleDegrees = TrueNorthAngleDegrees;
            draft.HeadingOverrideDegrees = _preservedHeadingOverrideDegrees;
            draft.GridConvergenceDegrees = _preservedGridConvergenceDegrees;
            draft.VerticalDatumMode = VerticalDatumMode;
            draft.ReferenceLevelName = SelectedLevel?.Name;
            draft.ReferenceLevelInternalZFeet = SelectedLevel?.InternalElevationFeet ?? 0.0;
            draft.GroundElevationAslMeters = GroundElevationAslMeters;
            draft.VerticalNudgeMeters = VerticalNudgeMeters;
            draft.LotBoundaries = _preservedLotBoundaries;
            draft.NeedsRefinement = NeedsRefinement;
            draft.Provenance = _preservedProvenance;
            draft.SourceModelTitle = _preservedSourceModelTitle;
            draft.SourceDocumentUniqueId = _preservedSourceDocumentUniqueId;
            draft.SavedUtc = DateTime.UtcNow;
            draft.NativeBaseline = _preservedNativeBaseline;
            return draft;
        }

        private void RecomputeDirty()
        {
            bool dirty =
                !AreClose(LatitudeDegrees, _baselineDraft.LatitudeDegrees) ||
                !AreClose(LongitudeDegrees, _baselineDraft.LongitudeDegrees) ||
                !AreClose(AnchorSharedEastFeet, _baselineDraft.AnchorSharedEastFeet) ||
                !AreClose(AnchorSharedNorthFeet, _baselineDraft.AnchorSharedNorthFeet) ||
                !AreClose(TrueNorthAngleDegrees, _baselineDraft.TrueNorthAngleDegrees) ||
                VerticalDatumMode != _baselineDraft.VerticalDatumMode ||
                !string.Equals(SelectedLevel?.Name, _baselineDraft.ReferenceLevelName, StringComparison.Ordinal) ||
                !AreClose(SelectedLevel?.InternalElevationFeet ?? 0.0, _baselineDraft.ReferenceLevelInternalZFeet) ||
                !AreClose(GroundElevationAslMeters, _baselineDraft.GroundElevationAslMeters) ||
                !AreClose(VerticalNudgeMeters, _baselineDraft.VerticalNudgeMeters) ||
                NeedsRefinement != _baselineDraft.NeedsRefinement;

            IsDirty = dirty;
        }

        private static bool AreClose(double a, double b) => Math.Abs(a - b) <= 1e-9;

        private bool CanExecuteSaveAnchor() => IsEditable;
        private bool CanExecuteAcquireFromModel() => IsEditable;
        private bool CanExecuteReset() => IsEditable && IsDirty;
        private bool CanExecuteClearAnchor() => !IsUnsupportedDocument && (HasSavedAnchor || IsCorruptAnchor || IsNewerSchemaVersion);
        private bool CanExecuteSyncToRevit() => !IsUnsupportedDocument && !IsNewerSchemaVersion && !IsCorruptAnchor && HasSavedAnchor && !IsDirty;
        private bool CanExecuteDriftAction() => !IsUnsupportedDocument && !IsNewerSchemaVersion && NativeDrifted;

        private void ExecuteAcquireFromModel()
        {
            GeolocationReadContextOutcome context = _adapter.ReadContext();
            IReadOnlyList<GeolocationAcquireCandidate> selectable =
                GeolocationAcquireEngine.GetSelectableCandidates(context.AcquireCandidates);

            if (selectable.Count == 0)
            {
                bool hasNewerSchema = context.AcquireCandidates != null &&
                                      context.AcquireCandidates.Any(c => c.IsNewerSchemaVersion);
                string emptyMessage = hasNewerSchema
                    ? $"No compatible saved Geolocation Anchors were found in loaded links or open projects (some models store Schema v > {GeolocationAnchor.CurrentSchemaVersion})."
                    : "No loaded linked models or open project documents with a saved Geolocation Anchor were found.";

                _promptService.ShowMessage(emptyMessage, "Acquire Geolocation Anchor");
                StatusMessage = emptyMessage;
                return;
            }

            GeolocationAcquireCandidate? chosen = _acquirePicker?.PickCandidate(selectable);
            if (chosen == null)
            {
                return;
            }

            GeolocationAcquireOutcome outcome = GeolocationAcquireEngine.AcquireFromCandidate(context, chosen);
            if (!outcome.Succeeded || outcome.AcquiredAnchor == null)
            {
                string err = outcome.ErrorMessage ?? $"Failed to acquire Geolocation Anchor from '{chosen.DocumentTitle}'.";
                _promptService.ShowMessage(err, "Acquire Geolocation Anchor");
                StatusMessage = err;
                return;
            }

            if (outcome.RequiresUnlinkedConfirmation)
            {
                string prompt = $"{outcome.WarningMessage}\n\nProceed with acquiring geolocation from '{chosen.DocumentTitle}'?";
                if (!_promptService.ConfirmAction(prompt, "Acquire from Unlinked Model"))
                {
                    return;
                }
            }

            GeolocationAnchor acquired = outcome.AcquiredAnchor;
            _preservedLotBoundaries = acquired.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
            _preservedSourceModelTitle = acquired.SourceModelTitle;
            _preservedSourceDocumentUniqueId = acquired.SourceDocumentUniqueId;
            _preservedHeadingOverrideDegrees = acquired.HeadingOverrideDegrees;
            _preservedGridConvergenceDegrees = acquired.GridConvergenceDegrees;
            _preservedProvenance = acquired.Provenance;
            NeedsRefinement = acquired.NeedsRefinement;

            ApplyAnchorToFields(acquired);
            IsDirty = true;
            StatusMessage = acquired.NeedsRefinement
                ? $"Acquired draft from '{chosen.DocumentTitle}' (Partially Geolocated — click Save Anchor to persist)."
                : $"Acquired draft from '{chosen.DocumentTitle}' (click Save Anchor to persist).";
        }

        private void ExecuteSaveAnchor()
        {
            TrySaveAnchorInternal();
        }

        private bool TrySaveAnchorInternal()
        {
            _preservedNativeBaseline = _latestContext.Succeeded && !_latestContext.IsUnsupportedDocument
                ? GeolocationDriftDetector.CreateBaseline(_latestContext)
                : _preservedNativeBaseline;

            GeolocationAnchor draft = BuildCurrentDraftAnchor();
            GeolocationMutationOutcome outcome = _adapter.SaveAnchor(draft);
            if (!outcome.Succeeded)
            {
                StatusMessage = outcome.ErrorMessage ?? "Failed to save Geolocation Anchor.";
                return false;
            }

            _baselineDraft = draft.Clone();
            HasSavedAnchor = true;
            IsCorruptAnchor = false;
            IsNewerSchemaVersion = false;
            AutoSeedProvenance = null;
            StoredSchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
            NativeDrifted = false;
            DriftBannerMessage = string.Empty;
            IsDirty = false;
            StatusMessage = "Geolocation Anchor saved.";
            return true;
        }

        private void ExecuteKeepSynthetic()
        {
            GeolocationAnchor updated = _baselineDraft.Clone();
            updated.NativeBaseline = GeolocationDriftDetector.CreateBaseline(_latestContext);
            updated.SavedUtc = DateTime.UtcNow;

            GeolocationMutationOutcome outcome = _adapter.SaveAnchor(updated);
            if (!outcome.Succeeded)
            {
                StatusMessage = outcome.ErrorMessage ?? "Failed to update native Revit baseline.";
                return;
            }

            LoadFromAdapter();
            StatusMessage = "Kept Synthetic anchor and updated native Revit baseline.";
        }

        private void ExecuteAdoptRevitChanges()
        {
            LatitudeDegrees = _latestContext.NativeLatitudeDegrees;
            LongitudeDegrees = _latestContext.NativeLongitudeDegrees;
            TrueNorthAngleDegrees = _latestContext.NativeTrueNorthDegrees;
            AnchorSharedEastFeet = _latestContext.SurveyPointSharedEastFeet;
            AnchorSharedNorthFeet = _latestContext.SurveyPointSharedNorthFeet;
            StatusMessage = "Adopted live Revit values into unsaved draft. Click Save Anchor to persist.";
        }

        private void ExecuteReset()
        {
            _preservedLotBoundaries = _baselineDraft.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
            _preservedNativeBaseline = _baselineDraft.NativeBaseline;
            _preservedSourceModelTitle = _baselineDraft.SourceModelTitle;
            _preservedSourceDocumentUniqueId = _baselineDraft.SourceDocumentUniqueId;
            _preservedHeadingOverrideDegrees = _baselineDraft.HeadingOverrideDegrees;
            _preservedGridConvergenceDegrees = _baselineDraft.GridConvergenceDegrees;
            _preservedProvenance = _baselineDraft.Provenance;
            NeedsRefinement = _baselineDraft.NeedsRefinement;
            ApplyAnchorToFields(_baselineDraft);
            IsDirty = false;
            StatusMessage = "Reverted uncommitted changes.";
        }

        private void ExecuteClearAnchor()
        {
            string confirmPrompt = IsNewerSchemaVersion
                ? $"This project stores a newer Geolocation Anchor (Schema v{StoredSchemaVersion}). Clearing it will permanently delete data created by a newer version of Synthetic.\n\nAre you sure you want to clear it?"
                : "Clear the stored Geolocation Anchor from this project?";

            string confirmTitle = IsNewerSchemaVersion
                ? "Clear Newer-Schema Geolocation Anchor"
                : "Clear Geolocation Anchor";

            if (!_promptService.ConfirmAction(confirmPrompt, confirmTitle))
            {
                return;
            }

            GeolocationMutationOutcome outcome = _adapter.DeleteAnchor();
            if (!outcome.Succeeded)
            {
                StatusMessage = outcome.ErrorMessage ?? "Failed to clear Geolocation Anchor.";
                return;
            }

            _preservedLotBoundaries = Array.Empty<LotBoundaryPolygon>();
            _preservedNativeBaseline = null;
            _preservedSourceModelTitle = null;
            _preservedSourceDocumentUniqueId = null;
            NeedsRefinement = false;

            HasSavedAnchor = false;
            IsCorruptAnchor = false;
            IsNewerSchemaVersion = false;
            StoredSchemaVersion = 0;

            GeolocationReadContextOutcome refreshed = _adapter.ReadContext();
            _latestContext = refreshed;
            NativeDrifted = false;
            DriftBannerMessage = string.Empty;
            GeolocationAutoSeedResult seedResult = GeolocationAutoSeeder.SeedFromNativeContext(refreshed);
            AutoSeedProvenance = seedResult.Provenance;
            _preservedLotBoundaries = seedResult.DraftAnchor.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>();
            _preservedSourceModelTitle = seedResult.DraftAnchor.SourceModelTitle;
            _preservedSourceDocumentUniqueId = seedResult.DraftAnchor.SourceDocumentUniqueId;
            NeedsRefinement = seedResult.DraftAnchor.NeedsRefinement;
            _baselineDraft = seedResult.DraftAnchor;
            ApplyAnchorToFields(_baselineDraft);
            IsDirty = false;
            StatusMessage = $"Geolocation Anchor cleared ({seedResult.ProvenanceSummary}).";
        }

        private void ExecuteSyncToRevit()
        {
            GeolocationAnchor anchor = _baselineDraft.Clone();
            GeolocationSyncPreflight preflight = GeolocationSyncGuard.EvaluatePreflight(
                anchor,
                _latestContext,
                HasSavedAnchor,
                IsDirty,
                StoredSchemaVersion);

            if (!preflight.CanSync)
            {
                StatusMessage = preflight.BlockReason ?? "Cannot sync Geolocation Anchor to Revit.";
                return;
            }

            if (!_promptService.ConfirmAction(preflight.ConfirmationMessage, "Sync Geolocation to Revit"))
            {
                return;
            }

            GeolocationSyncOutcome outcome = _adapter.SyncToRevit(anchor);
            if (!outcome.Succeeded)
            {
                StatusMessage = outcome.ErrorMessage ?? "Failed to sync Geolocation Anchor to Revit.";
                return;
            }

            LoadFromAdapter();
            StatusMessage = "Synced Geolocation Anchor to native Revit SiteLocation and ActiveProjectLocation.";
        }

        private void RefreshCommandStates()
        {
            OnPropertyChanged(nameof(SyncToRevitToolTip));
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
