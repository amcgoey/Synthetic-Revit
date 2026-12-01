using System;
using System.Collections.Generic;

namespace Synthetic.Features.StandardsManagement.Models
{
    /// <summary>
    /// Request payload for executing a standards enforcement plan on the Revit API thread.
    /// </summary>
    public sealed class StandardsExecutionRequest
    {
        /// <summary>
        /// Gets or sets the deep-cloned standards execution items to enforce.
        /// </summary>
        public IReadOnlyList<StandardsExecutionItem> Items { get; set; } = Array.Empty<StandardsExecutionItem>();

        /// <summary>
        /// Gets or sets the execution options for Phase 1 Revit enforcement.
        /// </summary>
        public StandardsExecutionOptions Options { get; set; } = new StandardsExecutionOptions();
    }
}
