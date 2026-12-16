namespace Synthetic.Features.TilesViewer.Models
{
    /// <summary>
    /// Immutable descriptor for an eligible Revit <c>View3D</c> shown in the 3D Tiles Viewer picker.
    /// </summary>
    public sealed class TilesViewerViewOption
    {
        public TilesViewerViewOption(
            string uniqueId,
            string name,
            bool isDefault3D,
            bool isPerspective,
            bool isActive)
        {
            UniqueId = uniqueId;
            Name = name;
            IsDefault3D = isDefault3D;
            IsPerspective = isPerspective;
            IsActive = isActive;
        }

        public string UniqueId { get; }
        public string Name { get; }
        public bool IsDefault3D { get; }
        public bool IsPerspective { get; }
        public bool IsActive { get; }

        public override string ToString() => Name;
    }
}
