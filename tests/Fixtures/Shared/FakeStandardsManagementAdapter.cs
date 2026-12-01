using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.Fixtures
{
    public sealed class FakeStandardsManagementAdapter : IStandardsManagementAdapter
    {
        public List<RevitDocumentDescriptor> OpenDocuments { get; } = new List<RevitDocumentDescriptor>();
        public ActiveDocumentContext ActiveDocument { get; set; } = new ActiveDocumentContext();
        public Dictionary<string, IReadOnlyList<ElementModel>> ElementsByDocumentKey { get; } =
            new Dictionary<string, IReadOnlyList<ElementModel>>(StringComparer.Ordinal);
        public Func<StandardsExtractionRequest, CancellationToken, IProgress<ProgressState>?, StandardsExtractionOutcome>? ExtractStandardsHandler { get; set; }

        public int GetOpenDocumentsCallCount { get; private set; }
        public int GetEditorCatalogCallCount { get; private set; }
        public int AnalyzeDiffCallCount { get; private set; }
        public int ExecuteStandardsPlanCallCount { get; private set; }
        public List<StandardsExtractionRequest> ExecutedExtractionRequests { get; } = new List<StandardsExtractionRequest>();
        public List<IReadOnlyList<ObjectModel>> ExecutedDiffRequests { get; } = new List<IReadOnlyList<ObjectModel>>();
        public List<StandardsExecutionRequest> ExecutedPlans { get; } = new List<StandardsExecutionRequest>();
        public StandardsEditorCatalogSnapshot EditorCatalog { get; set; } = new StandardsEditorCatalogSnapshot();
        public List<DuplicateClusterModel> DiffClusters { get; } = new List<DuplicateClusterModel>();
        public Func<IReadOnlyList<ObjectModel>, CancellationToken, StandardsDiffOutcome>? AnalyzeDiffHandler { get; set; }
        public Func<StandardsExecutionRequest, CancellationToken, IProgress<ProgressState>?, StandardsExecutionResult>? ExecuteStandardsPlanHandler { get; set; }

        public StandardsSessionSnapshot GetOpenDocuments(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetOpenDocumentsCallCount++;
            return new StandardsSessionSnapshot
            {
                OpenDocuments = OpenDocuments.ToList().AsReadOnly(),
                ActiveDocument = ActiveDocument
            };
        }

        public StandardsExtractionOutcome ExtractStandards(
            StandardsExtractionRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            cancellationToken.ThrowIfCancellationRequested();
            ExecutedExtractionRequests.Add(request);

            if (ExtractStandardsHandler != null)
            {
                return ExtractStandardsHandler(request, cancellationToken, progress);
            }

            var sources = new List<StandardsExtractedSource>();
            var warnings = new List<string>();

            foreach (string docKey in request.DocumentKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RevitDocumentDescriptor? descriptor = OpenDocuments.FirstOrDefault(d => string.Equals(d.DocumentKey, docKey, StringComparison.Ordinal));
                if (descriptor == null)
                {
                    warnings.Add($"Document '{docKey}' is no longer open and was skipped.");
                    continue;
                }

                IReadOnlyList<ElementModel> elements = ElementsByDocumentKey.TryGetValue(docKey, out var configured)
                    ? configured
                    : Array.Empty<ElementModel>();

                sources.Add(new StandardsExtractedSource
                {
                    DocumentKey = descriptor.DocumentKey,
                    DisplayName = descriptor.Title,
                    SourcePath = string.IsNullOrEmpty(descriptor.PathName) ? "ActiveDoc" : descriptor.PathName,
                    Elements = elements.ToList().AsReadOnly()
                });
            }

            return new StandardsExtractionOutcome
            {
                Sources = sources.AsReadOnly(),
                SkippedDocumentWarnings = warnings.AsReadOnly(),
                ActiveDocument = ActiveDocument
            };
        }

        public StandardsEditorCatalogSnapshot GetEditorCatalog(
            IReadOnlyCollection<string>? requestedReferenceClasses = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetEditorCatalogCallCount++;
            return EditorCatalog;
        }

        public StandardsDiffOutcome AnalyzeDiff(
            IReadOnlyList<ObjectModel> models,
            CancellationToken cancellationToken = default)
        {
            if (models == null) throw new ArgumentNullException(nameof(models));
            cancellationToken.ThrowIfCancellationRequested();
            AnalyzeDiffCallCount++;
            ExecutedDiffRequests.Add(models);

            if (AnalyzeDiffHandler != null)
            {
                return AnalyzeDiffHandler(models, cancellationToken);
            }

            return new StandardsDiffOutcome
            {
                Clusters = DiffClusters.ToList().AsReadOnly(),
                ActiveDocument = ActiveDocument
            };
        }

        public StandardsExecutionResult ExecuteStandardsPlan(
            StandardsExecutionRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            cancellationToken.ThrowIfCancellationRequested();
            ExecuteStandardsPlanCallCount++;
            ExecutedPlans.Add(request);

            if (ExecuteStandardsPlanHandler != null)
            {
                return ExecuteStandardsPlanHandler(request, cancellationToken, progress);
            }

            var items = request.Items.Select(i => new StandardsExecutionItem(i.Model)
            {
                ItemKey = i.ItemKey,
                WillEnforce = i.WillEnforce,
                WillSave = i.WillSave,
                Action = Synthetic.Features.StandardsManagement.StandardsPipelineConstants.ActionCreated,
                Message = "Operation completed successfully."
            }).ToList();

            var rawResults = request.Items.Select(i => new SerializationResultModel(i.Model, null)
            {
                OperationTarget = Synthetic.Features.StandardsManagement.StandardsPipelineConstants.TargetDatabase,
                Action = Synthetic.Features.StandardsManagement.StandardsPipelineConstants.ActionCreated,
                Message = "Operation completed successfully."
            }).ToList();

            return new StandardsExecutionResult
            {
                Success = true,
                Items = items,
                RawResults = rawResults,
                ActiveDocument = ActiveDocument
            };
        }
    }
}
