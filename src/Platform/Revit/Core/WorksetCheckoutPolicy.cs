using System;
using System.Collections.Generic;
using System.Linq;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Pure Revit-free evaluation policy for family workset checkout completeness,
    /// deterministic diagnostic formatting, and bounded central-lock waiting.
    /// </summary>
    public static class WorksetCheckoutPolicy
    {
        /// <summary>
        /// Computes the distinct, ascending-sorted numeric workset IDs requested for checkout
        /// that were not returned in <paramref name="acquiredWorksetIds"/>.
        /// </summary>
        /// <param name="requestedWorksetIds">The numeric workset IDs requested for checkout.</param>
        /// <param name="acquiredWorksetIds">The numeric workset IDs actually acquired.</param>
        /// <returns>The distinct sorted unacquired numeric workset IDs.</returns>
        /// <exception cref="ArgumentNullException">Thrown when either sequence is <c>null</c>.</exception>
        public static IReadOnlyList<int> FindUnacquiredWorksetIds(
            IEnumerable<int> requestedWorksetIds,
            IEnumerable<int> acquiredWorksetIds)
        {
            if (requestedWorksetIds == null) throw new ArgumentNullException(nameof(requestedWorksetIds));
            if (acquiredWorksetIds == null) throw new ArgumentNullException(nameof(acquiredWorksetIds));

            var acquiredSet = new HashSet<int>(acquiredWorksetIds);
            return requestedWorksetIds
                .Where(id => !acquiredSet.Contains(id))
                .Distinct()
                .OrderBy(id => id)
                .ToList();
        }

        /// <summary>
        /// Formats a deterministic, null-safe diagnostic message listing unacquired workset IDs
        /// and their resolved names (when available).
        /// </summary>
        /// <param name="unacquiredWorksetIds">The numeric IDs of worksets that could not be checked out.</param>
        /// <param name="worksetNames">Optional mapping from numeric workset ID to display name.</param>
        /// <returns>A formatted error message, or <see cref="string.Empty"/> when <paramref name="unacquiredWorksetIds"/> is empty.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="unacquiredWorksetIds"/> is <c>null</c>.</exception>
        public static string FormatUnacquiredWorksetsMessage(
            IEnumerable<int> unacquiredWorksetIds,
            IReadOnlyDictionary<int, string?>? worksetNames = null)
        {
            if (unacquiredWorksetIds == null) throw new ArgumentNullException(nameof(unacquiredWorksetIds));

            List<int> orderedIds = unacquiredWorksetIds
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            if (orderedIds.Count == 0)
            {
                return string.Empty;
            }

            IEnumerable<string> formattedEntries = orderedIds.Select(id =>
            {
                string displayName = worksetNames != null
                    && worksetNames.TryGetValue(id, out string? name)
                    && !string.IsNullOrWhiteSpace(name)
                    ? name!
                    : "<unknown>";
                return $"{id} ({displayName})";
            });

            return $"Failed to check out required family workset(s): {string.Join(", ", formattedEntries)}.";
        }

        /// <summary>
        /// Evaluates whether a bounded central-lock callback should continue waiting for lock availability.
        /// </summary>
        /// <param name="elapsed">Time elapsed since the checkout wait started.</param>
        /// <param name="timeout">Maximum allowed wait duration. <see cref="TimeSpan.Zero"/> (or negative values) abort immediately.</param>
        /// <returns><c>true</c> when <paramref name="timeout"/> is positive and <paramref name="elapsed"/> is less than <paramref name="timeout"/>; otherwise <c>false</c>.</returns>
        public static bool ShouldWait(TimeSpan elapsed, TimeSpan timeout)
        {
            return timeout > TimeSpan.Zero && elapsed < timeout;
        }
    }
}
