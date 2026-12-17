using System;
using Synthetic.Platform.UI;

namespace Synthetic.Features.TilesViewer.ViewModels
{
    /// <summary>
    /// Item ViewModel for a single lot boundary polygon listed in the Locate drawer.
    /// </summary>
    public sealed class LotBoundaryItemViewModel : ViewModelBase
    {
        private readonly Action<LotBoundaryItemViewModel, bool> _onEnabledChanged;
        private bool _isEnabled;

        public LotBoundaryItemViewModel(
            string id,
            string name,
            bool isEnabled,
            int vertexCount,
            Action<LotBoundaryItemViewModel, bool> onEnabledChanged)
        {
            Id = id ?? string.Empty;
            Name = name ?? string.Empty;
            _isEnabled = isEnabled;
            VertexCount = vertexCount;
            _onEnabledChanged = onEnabledChanged ?? throw new ArgumentNullException(nameof(onEnabledChanged));
        }

        public string Id { get; }
        public string Name { get; }
        public int VertexCount { get; }
        public string SummaryText => $"{VertexCount} vertices";

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (SetProperty(ref _isEnabled, value))
                {
                    _onEnabledChanged(this, value);
                }
            }
        }
    }
}
