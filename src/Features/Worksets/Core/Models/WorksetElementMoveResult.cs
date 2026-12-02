using System.Collections.Generic;

namespace Synthetic.Features.Worksets.Models
{
    /// <summary>
    /// Per-element categorization returned by <c>WorksetElementUtility.SetWorkset</c>.
    /// </summary>
    public class WorksetElementMoveResult
    {
        /// <summary>
        /// Gets the unique IDs of elements whose workset was updated.
        /// </summary>
        public List<string> MovedUniqueIds { get; } = new List<string>();

        /// <summary>
        /// Gets the unique IDs of elements that were already on the target workset.
        /// </summary>
        public List<string> AlreadyOnWorksetUniqueIds { get; } = new List<string>();

        /// <summary>
        /// Gets the unique IDs of elements that could not be modified (read-only, grouped, or borrowed).
        /// </summary>
        public List<string> UnmodifiableUniqueIds { get; } = new List<string>();
    }
}
