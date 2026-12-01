using System;
using System.Threading;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Platform.UI;

namespace Synthetic.Features.StandardsManagement.Adapters
{
    /// <summary>
    /// Single-seam CQS adapter isolating Revit document enumeration and standards extraction
    /// behind pure POCO snapshots and typed outcome objects.
    /// </summary>
    public interface IStandardsManagementAdapter
    {
        /// <summary>
        /// Enumerates open Revit documents and captures the active document context.
        /// </summary>
        StandardsSessionSnapshot GetOpenDocuments(CancellationToken cancellationToken = default);

        /// <summary>
        /// Extracts BIM standards from the requested session-scoped document keys.
        /// </summary>
        StandardsExtractionOutcome ExtractStandards(
            StandardsExtractionRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null);
    }
}
