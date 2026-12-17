using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Immutable option descriptor for <see cref="ISingleItemSelectionService"/>.
    /// </summary>
    public sealed class UserPickerOption
    {
        public UserPickerOption(string id, string label, string description = "")
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Label = label ?? throw new ArgumentNullException(nameof(label));
            Description = description ?? string.Empty;
        }

        public string Id { get; }
        public string Label { get; }
        public string Description { get; }
    }
}
