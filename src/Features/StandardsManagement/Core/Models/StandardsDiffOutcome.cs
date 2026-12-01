using System;
using System.Collections.Generic;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Typed outcome returned by <see cref="Adapters.IStandardsManagementAdapter.AnalyzeDiff"/>.
    /// </summary>
    public sealed class StandardsDiffOutcome
    {
        /// <summary>
        /// Gets or sets the resolved duplicate/diff clusters against the active Revit document.
        /// </summary>
        public IReadOnlyList<DuplicateClusterModel> Clusters { get; set; } = Array.Empty<DuplicateClusterModel>();

        /// <summary>
        /// Gets or sets the active document context captured during the diff turn.
        /// </summary>
        public ActiveDocumentContext ActiveDocument { get; set; } = new ActiveDocumentContext();
    }
}
