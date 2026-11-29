using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Autodesk.Revit.DB;

namespace Synthetic.Features.MaterialManagement.Commands
{
    /// <summary>
    /// Captures a single element failure from <see cref="PaintElements.ExecutePaintBatch"/>.
    /// </summary>
    public sealed class PaintElementFailure
    {
        /// <summary>
        /// Gets the failing element's <see cref="Autodesk.Revit.DB.ElementId"/>.
        /// </summary>
        public ElementId ElementId { get; }

        /// <summary>
        /// Gets the numeric element identifier across Revit versions.
        /// </summary>
        public long ElementIdValue { get; }

        /// <summary>
        /// Gets the resolved display name for the failing element.
        /// </summary>
        public string ElementName { get; }

        /// <summary>
        /// Gets the failure reason recorded for the element.
        /// </summary>
        public string ErrorMessage { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="PaintElementFailure"/> class.
        /// </summary>
        /// <param name="elementId">The failing element ID.</param>
        /// <param name="elementIdValue">The numeric element ID value.</param>
        /// <param name="elementName">The element display name.</param>
        /// <param name="errorMessage">The error message describing why painting failed.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="elementId"/> is <c>null</c>.</exception>
        public PaintElementFailure(
            ElementId elementId,
            long elementIdValue,
            string elementName,
            string errorMessage)
        {
            ElementId = elementId ?? throw new ArgumentNullException(nameof(elementId));
            ElementIdValue = elementIdValue;
            ElementName = string.IsNullOrWhiteSpace(elementName) ? "(Unnamed)" : elementName;
            ErrorMessage = string.IsNullOrWhiteSpace(errorMessage) ? "Paint failed." : errorMessage;
        }

        /// <summary>
        /// Formats a single diagnostic line describing this element failure.
        /// </summary>
        /// <returns>A formatted line in the form <c>"{ElementName} (Id: {ElementIdValue}): {ErrorMessage}"</c>.</returns>
        public string FormatLine()
        {
            return $"{ElementName} (Id: {ElementIdValue}): {ErrorMessage}";
        }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="PaintElements.ExecutePaintBatch"/> summarizing painted elements,
    /// per-element failures, and batch commit state.
    /// </summary>
    public sealed class PaintElementsBatchOutcome
    {
        /// <summary>
        /// Gets the element IDs that were successfully painted and committed.
        /// </summary>
        public IReadOnlyList<ElementId> PaintedElementIds { get; }

        /// <summary>
        /// Gets the per-element failures encountered during the batch.
        /// </summary>
        public IReadOnlyList<PaintElementFailure> Failures { get; }

        /// <summary>
        /// Gets the deduplicated number of elements requested for painting.
        /// </summary>
        public int TotalRequestedCount { get; }

        /// <summary>
        /// Gets a value indicating whether the outer <see cref="TransactionGroup"/> was assimilated.
        /// </summary>
        public bool BatchCommitted { get; }

        /// <summary>
        /// Gets the number of successfully painted elements.
        /// </summary>
        public int PaintedCount => PaintedElementIds.Count;

        /// <summary>
        /// Gets the number of failed elements.
        /// </summary>
        public int FailedCount => Failures.Count;

        /// <summary>
        /// Initializes a new instance of the <see cref="PaintElementsBatchOutcome"/> class.
        /// </summary>
        /// <param name="paintedElementIds">Element IDs that succeeded and committed.</param>
        /// <param name="failures">Per-element failure records.</param>
        /// <param name="totalRequestedCount">Total deduplicated requested element count.</param>
        /// <param name="batchCommitted">Whether the batch transaction group assimilated.</param>
        public PaintElementsBatchOutcome(
            IReadOnlyList<ElementId>? paintedElementIds,
            IReadOnlyList<PaintElementFailure>? failures,
            int totalRequestedCount,
            bool batchCommitted)
        {
            PaintedElementIds = paintedElementIds != null && paintedElementIds.Count > 0
                ? new ReadOnlyCollection<ElementId>(paintedElementIds.ToList())
                : Array.Empty<ElementId>();
            Failures = failures != null && failures.Count > 0
                ? new ReadOnlyCollection<PaintElementFailure>(failures.ToList())
                : Array.Empty<PaintElementFailure>();
            TotalRequestedCount = totalRequestedCount;
            BatchCommitted = batchCommitted;
        }

        /// <summary>
        /// Builds the inline summary content for a partial-failure <c>TaskDialog</c>, capped at <paramref name="maxInlineLines"/> lines.
        /// </summary>
        /// <param name="maxInlineLines">Maximum number of failure lines to display inline.</param>
        /// <returns>The formatted partial-failure main content.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maxInlineLines"/> is less than 1.</exception>
        public string BuildPartialFailureMainContent(int maxInlineLines = 15)
        {
            if (maxInlineLines < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxInlineLines));
            }

            if (Failures.Count == 0)
            {
                return string.Empty;
            }

            List<string> lines = Failures
                .Take(maxInlineLines)
                .Select(f => f.FormatLine())
                .ToList();

            if (Failures.Count > maxInlineLines)
            {
                int remaining = Failures.Count - maxInlineLines;
                lines.Add($"... and {remaining} more failure(s). Expand details below to view all failures.");
            }

            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// Builds the complete untruncated failure list suitable for <c>TaskDialog.ExpandedContent</c>.
        /// </summary>
        /// <returns>All failure lines separated by <see cref="Environment.NewLine"/>.</returns>
        public string BuildFullFailureDetails()
        {
            if (Failures.Count == 0)
            {
                return string.Empty;
            }

            return string.Join(Environment.NewLine, Failures.Select(f => f.FormatLine()));
        }

        /// <summary>
        /// Builds the command failure message returned via <c>ExternalCommand.Execute</c> when all elements fail,
        /// capped at <paramref name="maxLines"/> failure lines.
        /// </summary>
        /// <param name="maxLines">Maximum number of failure lines to include.</param>
        /// <returns>A formatted total-failure summary string.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maxLines"/> is less than 1.</exception>
        public string BuildTotalFailureMessage(int maxLines = 20)
        {
            if (maxLines < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxLines));
            }

            if (Failures.Count == 0)
            {
                return $"Failed to paint any of the {TotalRequestedCount} selected element(s).";
            }

            var lines = new List<string>
            {
                $"Failed to paint any of the {TotalRequestedCount} selected element(s):"
            };

            lines.AddRange(Failures.Take(maxLines).Select(f => f.FormatLine()));

            if (Failures.Count > maxLines)
            {
                int remaining = Failures.Count - maxLines;
                lines.Add($"... and {remaining} more failure(s).");
            }

            return string.Join(Environment.NewLine, lines);
        }
    }
}
