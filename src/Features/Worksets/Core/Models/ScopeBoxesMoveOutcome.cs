using System;
using System.Collections.Generic;
using System.Text;

namespace Synthetic.Features.Worksets.Models
{
    /// <summary>
    /// Typed outcome returned by moving scope boxes to a workset and updating scope-box view visibilities.
    /// </summary>
    public sealed class ScopeBoxesMoveOutcome
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ScopeBoxesMoveOutcome"/> class.
        /// </summary>
        public ScopeBoxesMoveOutcome(
            string worksetName,
            int movedCount,
            int alreadyOnWorksetCount,
            int skippedReadOnlyCount,
            int updatedViewCount,
            IReadOnlyList<string>? skippedIncompatibleViews = null)
        {
            WorksetName = worksetName ?? string.Empty;
            MovedCount = movedCount;
            AlreadyOnWorksetCount = alreadyOnWorksetCount;
            SkippedReadOnlyCount = skippedReadOnlyCount;
            UpdatedViewCount = updatedViewCount;
            SkippedIncompatibleViews = skippedIncompatibleViews ?? Array.Empty<string>();
        }

        /// <summary>
        /// Gets the target workset name.
        /// </summary>
        public string WorksetName { get; }

        /// <summary>
        /// Gets the number of scope boxes moved to <see cref="WorksetName"/>.
        /// </summary>
        public int MovedCount { get; }

        /// <summary>
        /// Gets the number of scope boxes that were already assigned to <see cref="WorksetName"/>.
        /// </summary>
        public int AlreadyOnWorksetCount { get; }

        /// <summary>
        /// Gets the number of scope boxes skipped because their workset parameter was missing or read-only.
        /// </summary>
        public int SkippedReadOnlyCount { get; }

        /// <summary>
        /// Gets the number of graphical scope-box views whose workset visibility was updated.
        /// </summary>
        public int UpdatedViewCount { get; }

        /// <summary>
        /// Gets the names of scope-box views skipped due to an applied view template or unsupported workset visibility.
        /// </summary>
        public IReadOnlyList<string> SkippedIncompatibleViews { get; }

        /// <summary>
        /// Formats a user-facing summary of the scope-box move and view-visibility update.
        /// </summary>
        public string FormatSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Moved {MovedCount} scope box(es) to workset '{WorksetName}'.");

            if (AlreadyOnWorksetCount > 0)
            {
                sb.AppendLine($"Already on workset: {AlreadyOnWorksetCount}");
            }

            if (SkippedReadOnlyCount > 0)
            {
                sb.AppendLine($"Skipped (read-only): {SkippedReadOnlyCount}");
            }

            int totalViews = UpdatedViewCount + SkippedIncompatibleViews.Count;
            if (totalViews > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"View Visibility Updated ({UpdatedViewCount}/{totalViews}):");
                if (SkippedIncompatibleViews.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("The following views were skipped because they have a view template or do not support workset visibility:");
                    foreach (string viewName in SkippedIncompatibleViews)
                    {
                        sb.AppendLine($"- {viewName}");
                    }
                }
            }

            return sb.ToString().TrimEnd();
        }
    }
}
