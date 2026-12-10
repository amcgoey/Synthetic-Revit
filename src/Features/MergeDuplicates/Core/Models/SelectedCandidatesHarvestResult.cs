using System;
using System.Collections.Generic;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates.Models
{
    /// <summary>
    /// Represents the result of harvesting duplicate candidate elements from the active Revit selection.
    /// Distinguishes an empty selection (<see cref="SelectedElementCount"/> == 0) from a non-empty selection
    /// that yields zero duplicate candidates.
    /// </summary>
    public sealed class SelectedCandidatesHarvestResult
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SelectedCandidatesHarvestResult"/> class.
        /// </summary>
        /// <param name="selectedElementCount">The number of elements currently selected in Revit.</param>
        /// <param name="candidateElements">The harvested pure POCO candidate elements.</param>
        public SelectedCandidatesHarvestResult(
            int selectedElementCount,
            IReadOnlyList<ElementModel> candidateElements)
        {
            if (selectedElementCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(selectedElementCount), "Selected element count cannot be negative.");
            }

            SelectedElementCount = selectedElementCount;
            CandidateElements = candidateElements ?? throw new ArgumentNullException(nameof(candidateElements));
        }

        /// <summary>
        /// Gets the number of elements selected in the active Revit view.
        /// </summary>
        public int SelectedElementCount { get; }

        /// <summary>
        /// Gets the harvested pure POCO candidate elements (with live Revit references stripped).
        /// </summary>
        public IReadOnlyList<ElementModel> CandidateElements { get; }
    }
}
