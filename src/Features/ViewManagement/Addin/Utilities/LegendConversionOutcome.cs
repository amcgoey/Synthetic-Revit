using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.ViewManagement.Utilities
{
    /// <summary>
    /// Represents the terminal status of a view conversion batch.
    /// </summary>
    public enum LegendConversionStatus
    {
        Succeeded,
        NoSourceViewsSelected,
        MissingBaseLegend,
        MissingDraftingViewFamilyType,
        Cancelled,
        Failed
    }

    /// <summary>
    /// Typed outcome returned by Drafting-to-Legend and Legend-to-Drafting conversion workflows.
    /// </summary>
    public sealed class LegendConversionOutcome
    {
        public LegendConversionOutcome(
            LegendConversionStatus status,
            IReadOnlyList<ElementId>? createdViewIds = null,
            IReadOnlyList<string>? viewportSwapWarnings = null,
            FailureProcessingReport? failureReport = null,
            string? errorMessage = null)
        {
            Status = status;
            CreatedViewIds = createdViewIds ?? Array.Empty<ElementId>();
            ViewportSwapWarnings = viewportSwapWarnings ?? Array.Empty<string>();
            FailureReport = failureReport ?? new FailureProcessingReport();
            ErrorMessage = errorMessage;
        }

        public LegendConversionStatus Status { get; }

        public IReadOnlyList<ElementId> CreatedViewIds { get; }

        public IReadOnlyList<string> ViewportSwapWarnings { get; }

        public FailureProcessingReport FailureReport { get; }

        public string? ErrorMessage { get; }

        public int ConvertedCount => CreatedViewIds.Count;
    }
}
