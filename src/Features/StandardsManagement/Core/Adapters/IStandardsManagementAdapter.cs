using System;
using System.Collections.Generic;
using System.Threading;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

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

        /// <summary>
        /// Harvests active-document reference names and default category visibility overrides
        /// for parameter and nested data editors.
        /// </summary>
        StandardsEditorCatalogSnapshot GetEditorCatalog(
            IReadOnlyCollection<string>? requestedReferenceClasses = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Compares incoming standard models against live elements in the active Revit document.
        /// </summary>
        StandardsDiffOutcome AnalyzeDiff(
            IReadOnlyList<ObjectModel> models,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Executes Phase 1 Revit database and family standards enforcement for the requested plan.
        /// </summary>
        StandardsExecutionResult ExecuteStandardsPlan(
            StandardsExecutionRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null);
    }
}
