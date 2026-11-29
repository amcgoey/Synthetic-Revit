using System;

namespace Synthetic.Features.MergeDuplicates.Models
{
    /// <summary>
    /// Represents a candidate straggler element that can be added to an existing duplicate cluster,
    /// keyed by its stable <see cref="Key"/> (<c>Element.UniqueId</c>).
    /// </summary>
    public sealed class StragglerOption
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="StragglerOption"/> class.
        /// </summary>
        /// <param name="displayName">The human-readable display name for UI selection.</param>
        /// <param name="key">The stable element key (<c>Element.UniqueId</c>).</param>
        public StragglerOption(string displayName, string key)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                throw new ArgumentException("Display name cannot be null or whitespace.", nameof(displayName));
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Key cannot be null or whitespace.", nameof(key));
            }

            DisplayName = displayName;
            Key = key;
        }

        /// <summary>
        /// Gets the human-readable display name of the straggler candidate.
        /// </summary>
        public string DisplayName { get; }

        /// <summary>
        /// Gets the stable unique key (<c>Element.UniqueId</c>) of the straggler candidate.
        /// </summary>
        public string Key { get; }
    }
}
