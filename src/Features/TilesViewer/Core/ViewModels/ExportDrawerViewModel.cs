using System;
using System.Collections.Generic;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;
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

        private ExportResolutionPreset _selectedPreset;
        private int _widthPx;
        private int _heightPx;
        private bool _lockAspectRatio;
        private bool _showSafeFrame;
        private string _outputFolder;
        private double _lockedAspectRatio;
        private SetSafeFramePayload _lastEmittedPayload;

        public ExportDrawerViewModel(
            Action<SetSafeFramePayload> sendSetSafeFrame,
            TilesViewerUserPrefsStore? userPrefsStore = null)
        {
            _sendSetSafeFrame = sendSetSafeFrame ?? throw new ArgumentNullException(nameof(sendSetSafeFrame));
            _userPrefsStore = userPrefsStore;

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

                PersistPrefs();
                EmitSafeFrameIfChanged();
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

                PersistPrefs();
                EmitSafeFrameIfChanged();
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

                PersistPrefs();
                EmitSafeFrameIfChanged();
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

                    PersistPrefs();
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

        private void PersistPrefs()
        {
            _userPrefsStore?.TrySave(new TilesViewerUserPrefs
            {
                LastOutputFolder = _outputFolder,
                DefaultPreset = _selectedPreset,
                CustomWidthPx = _widthPx,
                CustomHeightPx = _heightPx,
                LockAspectRatio = _lockAspectRatio,
                ShowSafeFrame = _showSafeFrame
            });
        }
    }
}
