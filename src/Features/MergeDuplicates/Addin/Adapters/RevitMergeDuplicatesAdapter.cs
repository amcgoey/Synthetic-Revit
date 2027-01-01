using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Features.MergeDuplicates.Services;
using Synthetic.Features.MergeDuplicates.Utilities;
using Synthetic.Platform.IO;
using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.Features.MergeDuplicates.Adapters
{
    /// <summary>
    /// Concrete Revit adapter implementing <see cref="IMergeDuplicatesAdapter"/>.
    /// Isolates Duplicate Candidate Harvesting and atomic merge execution behind pure POCO seams.
    /// </summary>
    public sealed class RevitMergeDuplicatesAdapter : IMergeDuplicatesAdapter
    {
        private const string MigratedSuffix = "_Migrated";

        private readonly Document _doc;
        private readonly UIDocument? _uidoc;
        private readonly string? _step6LogPathOverride;
        private readonly string? _deletionErrorLogPathOverride;

        /// <summary>
        /// Initializes a new instance of the <see cref="RevitMergeDuplicatesAdapter"/> class.
        /// </summary>
        /// <param name="doc">The pinned Revit project document.</param>
        /// <param name="uidoc">Optional UI document for reading active selection.</param>
        /// <param name="step6LogPathOverride">Optional Step 6 JSON report path override for isolated testing.</param>
        /// <param name="deletionErrorLogPathOverride">Optional deletion error log path override for isolated testing.</param>
        public RevitMergeDuplicatesAdapter(
            Document doc,
            UIDocument? uidoc = null,
            string? step6LogPathOverride = null,
            string? deletionErrorLogPathOverride = null)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
            _uidoc = uidoc;
            _step6LogPathOverride = step6LogPathOverride;
            _deletionErrorLogPathOverride = deletionErrorLogPathOverride;
        }

        /// <inheritdoc />
        public IReadOnlyList<ElementModel> HarvestAllCandidates(CancellationToken cancellationToken = default)
        {
            List<ElementModel> models = RevitMergeDataCollector.HarvestAllCandidateModels(_doc, cancellationToken);
            return StripLiveReferences(models);
        }

        /// <inheritdoc />
        public SelectedCandidatesHarvestResult HarvestSelectedCandidates(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ICollection<ElementId>? selectedIds = null;
            try
            {
                selectedIds = _uidoc?.Selection?.GetElementIds();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MergeDuplicates] Selection query failed: {ex.Message}");
            }

            if (selectedIds == null || selectedIds.Count == 0)
            {
                return new SelectedCandidatesHarvestResult(0, Array.Empty<ElementModel>());
            }

            List<ElementModel> models = RevitMergeDataCollector.HarvestSelectedCandidateModels(_doc, selectedIds, cancellationToken);
            return new SelectedCandidatesHarvestResult(selectedIds.Count, StripLiveReferences(models));
        }

        /// <inheritdoc />
        public IReadOnlyList<StragglerOption> GetStragglerOptions(
            string categoryName,
            IReadOnlyCollection<string> existingKeys,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(categoryName))
            {
                return Array.Empty<StragglerOption>();
            }

            return RevitMergeDataCollector.GetStragglerOptions(_doc, categoryName, existingKeys, cancellationToken)
                .AsReadOnly();
        }

        /// <inheritdoc />
        public IReadOnlyList<ElementModel> HarvestCandidatesByIds(
            IReadOnlyCollection<string> keys,
            CancellationToken cancellationToken = default)
        {
            List<ElementModel> models = RevitMergeDataCollector.HarvestCandidateModelsByUniqueIds(_doc, keys, cancellationToken);
            return StripLiveReferences(models);
        }

        /// <inheritdoc />
        public MergeBatchOutcome ExecuteMergePlan(
            MergePlanRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            var reports = new List<MergeExecutionReport>();
            var succeededClusterKeys = new List<string>();
            var batchFailureReport = new FailureProcessingReport();
            bool wasCancelled = false;
            string? deletionErrorLogPath = null;
            string? batchErrorMessage = null;

            if (request.Clusters.Count == 0)
            {
                return new MergeBatchOutcome(
                    succeeded: true,
                    wasCancelled: false,
                    succeededClusterKeys: succeededClusterKeys,
                    clusterReports: reports,
                    failureRecords: batchFailureReport.Records,
                    step6LogPath: null,
                    deletionErrorLogPath: null);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return new MergeBatchOutcome(
                    succeeded: false,
                    wasCancelled: true,
                    succeededClusterKeys: Array.Empty<string>(),
                    clusterReports: reports,
                    failureRecords: batchFailureReport.Records,
                    step6LogPath: null,
                    deletionErrorLogPath: null);
            }

            List<Family> eligibleFamilies = CollectEligibleFamiliesForCheckout(request.Clusters);
            if (eligibleFamilies.Count > 0
                && !_doc.TryCheckoutFamilyWorksets(eligibleFamilies, out string? checkoutError))
            {
                return new MergeBatchOutcome(
                    succeeded: false,
                    wasCancelled: false,
                    succeededClusterKeys: Array.Empty<string>(),
                    clusterReports: Array.Empty<MergeExecutionReport>(),
                    failureRecords: Array.Empty<FailureRecord>(),
                    step6LogPath: null,
                    deletionErrorLogPath: null,
                    errorMessage: checkoutError);
            }

            try
            {
                bool committed = _doc.ExecuteCommittedBatchGroup("Merge Duplicates", () =>
                {
                    int totalClusters = request.Clusters.Count;
                    for (int i = 0; i < totalClusters; i++)
                    {
                        DuplicateClusterModel cluster = request.Clusters[i];
                        ReportProgress(progress, cluster.ClusterName, i, totalClusters, isCompleted: false);
                        PumpBackgroundDispatcherIfAvailable();

                        if (cancellationToken.IsCancellationRequested)
                        {
                            wasCancelled = true;
                            return false;
                        }

                        bool clusterSucceeded = ProcessSingleCluster(
                            cluster,
                            batchFailureReport,
                            out MergeExecutionReport clusterReport,
                            ref deletionErrorLogPath);

                        reports.Add(clusterReport);
                        if (clusterSucceeded)
                        {
                            succeededClusterKeys.Add(MergePlanRequest.GetClusterKey(cluster));
                        }
                    }

                    ReportProgress(progress, string.Empty, totalClusters, totalClusters, isCompleted: true);
                    return true;
                });

                if (!committed)
                {
                    succeededClusterKeys.Clear();
                    string rollbackReason = wasCancelled
                        ? "Rolled back due to batch cancellation."
                        : "Rolled back before batch commit.";
                    MarkReportsRolledBack(reports, rollbackReason);
                }
            }
            catch (Exception ex)
            {
                succeededClusterKeys.Clear();
                batchErrorMessage = ex.Message;
                MarkReportsRolledBack(reports, $"Rolled back due to batch error: {ex.Message}");
                Debug.WriteLine($"[MergeDuplicates] Batch execution failed and rolled back: {ex}");
            }

            string? step6LogPath = ExportStep6ResultsSummary(reports);
            bool overallSuccess = !wasCancelled
                && string.IsNullOrEmpty(batchErrorMessage)
                && reports.All(r => r.ExecutionSuccessStatus);

            return new MergeBatchOutcome(
                succeeded: overallSuccess,
                wasCancelled: wasCancelled,
                succeededClusterKeys: succeededClusterKeys,
                clusterReports: reports,
                failureRecords: batchFailureReport.Records,
                step6LogPath: step6LogPath,
                deletionErrorLogPath: deletionErrorLogPath,
                errorMessage: batchErrorMessage);
        }

        private bool ProcessSingleCluster(
            DuplicateClusterModel cluster,
            FailureProcessingReport batchFailureReport,
            out MergeExecutionReport report,
            ref string? deletionErrorLogPath)
        {
            var clusterStopwatch = Stopwatch.StartNew();
            report = new MergeExecutionReport
            {
                ClusterName = cluster.ClusterName,
                ExecutionSuccessStatus = false
            };

            try
            {
                return ProcessSingleClusterCore(
                    cluster,
                    batchFailureReport,
                    report,
                    ref deletionErrorLogPath);
            }
            finally
            {
                clusterStopwatch.Stop();
                report.Duration = clusterStopwatch.Elapsed;
            }
        }

        private bool ProcessSingleClusterCore(
            DuplicateClusterModel cluster,
            FailureProcessingReport batchFailureReport,
            MergeExecutionReport report,
            ref string? deletionErrorLogPath)
        {

            DuplicateItemModel? primaryItem = cluster.SelectedPrimary;
            if (primaryItem == null || primaryItem.RevitElementId == null)
            {
                report.ErrorMessage = "No primary element selected for cluster.";
                return false;
            }

            ElementId primaryId = primaryItem.RevitElementId.ToElementId();
            Element? primElement = _doc.GetElement(primaryId);
            if (primElement == null || !primElement.IsValidObject)
            {
                report.ErrorMessage = $"Primary element '{primaryItem.ItemName}' is missing or invalid.";
                return false;
            }

            List<DuplicateItemModel> duplicateItems = cluster.Items
                .Where(item => item != primaryItem && item.IsIncludedForMerge)
                .ToList();

            // 1. Family Parameter Injection (isolated outside host transactions)
            if (!TryInjectMissingFamilyParameters(cluster, ref primaryId, ref primElement, batchFailureReport, out string? injectionError))
            {
                report.ErrorMessage = injectionError;
                return false;
            }

            // 2. Type Mapping & Parameter Resolution inside guarded host transaction
            var typeMap = new Dictionary<ElementId, ElementId>();
            try
            {
                _doc.ExecuteTransaction(
                    $"Merge Cluster Step 1: {cluster.ClusterName}",
                    FailurePipelines.DeleteAllWarningsRecorded(batchFailureReport),
                    () => ApplyTypeMappingsAndParameters(cluster, primElement, typeMap),
                    batchFailureReport);
            }
            catch (Exception ex)
            {
                report.ErrorMessage = AppendError(report.ErrorMessage, $"Step 1 failed: {ex.Message}");
                return false;
            }

            // 3. AliasSwapEngine reference redirection inside guarded host transaction
            bool clusterHasError = false;
            if (typeMap.Count > 0)
            {
                RedirectionResultModel? redirectionResult = null;
                try
                {
                    _doc.ExecuteTransaction(
                        $"Swap Alias References: {cluster.ClusterName}",
                        FailurePipelines.DeleteAllWarningsRecorded(batchFailureReport),
                        () => redirectionResult = AliasSwapEngine.SwapElementReferences(
                            _doc,
                            typeMap,
                            RedirectionDetailLevel.Itemized),
                        batchFailureReport);
                }
                catch (Exception ex)
                {
                    report.ErrorMessage = AppendError(report.ErrorMessage, $"Error swapping alias references: {ex.Message}");
                    return false;
                }

                if (redirectionResult != null)
                {
                    report.RedirectionResult = redirectionResult;
                    report.InstancesSwappedCount = redirectionResult.InstancesCount;
                    if (redirectionResult.Errors != null && redirectionResult.Errors.Count > 0)
                    {
                        clusterHasError = true;
                        report.ErrorMessage = AppendError(report.ErrorMessage, string.Join("; ", redirectionResult.Errors));
                    }

                    if (redirectionResult.Warnings != null)
                    {
                        foreach (string warning in redirectionResult.Warnings)
                        {
                            Debug.WriteLine($"[MergeDuplicates] AliasSwap warning: {warning}");
                        }
                    }
                }
            }

            // 4. Re-validate primary element and purge redundant duplicates inside guarded transaction
            primElement = _doc.GetElement(primaryId);
            if (primElement == null || !primElement.IsValidObject)
            {
                report.ErrorMessage = AppendError(report.ErrorMessage, $"Primary element '{primaryItem.ItemName}' is invalid before deletion.");
                return false;
            }

            string? capturedDeletionLogPath = null;
            string? step2Error = null;
            int purgedCount = 0;

            try
            {
                _doc.ExecuteTransaction(
                    $"Merge Cluster Step 2: {cluster.ClusterName}",
                    FailurePipelines.Purge(batchFailureReport),
                    () =>
                    {
                        purgedCount = DeleteRedundantDuplicates(
                            cluster,
                            primElement,
                            duplicateItems,
                            ref clusterHasError,
                            ref step2Error,
                            ref capturedDeletionLogPath);
                    },
                    batchFailureReport);
            }
            catch (Exception ex)
            {
                clusterHasError = true;
                step2Error = AppendError(step2Error, $"Step 2 deletion transaction failed: {ex.Message}");
            }

            if (!string.IsNullOrEmpty(capturedDeletionLogPath))
            {
                deletionErrorLogPath = capturedDeletionLogPath;
            }

            if (!string.IsNullOrEmpty(step2Error))
            {
                report.ErrorMessage = AppendError(report.ErrorMessage, step2Error!);
            }

            report.DuplicateTypesPurged = purgedCount;
            report.ExecutionSuccessStatus = !clusterHasError && string.IsNullOrEmpty(report.ErrorMessage);
            return report.ExecutionSuccessStatus;
        }

        private List<Family> CollectEligibleFamiliesForCheckout(IReadOnlyList<DuplicateClusterModel> clusters)
        {
            var eligibleFamilies = new List<Family>();
            var seenFamilyIds = new HashSet<ElementId>();

            foreach (DuplicateClusterModel cluster in clusters)
            {
                DuplicateItemModel? primaryItem = cluster.SelectedPrimary;
                if (primaryItem == null || primaryItem.RevitElementId == null)
                {
                    continue;
                }

                Element? primElement = _doc.GetElement(primaryItem.RevitElementId.ToElementId());
                if (TryGetEligibleFamilyForParameterInjection(cluster, primElement, out Family? primFamily, out _)
                    && primFamily != null
                    && seenFamilyIds.Add(primFamily.Id))
                {
                    eligibleFamilies.Add(primFamily);
                }
            }

            return eligibleFamilies;
        }

        private static bool TryGetEligibleFamilyForParameterInjection(
            DuplicateClusterModel cluster,
            Element? primElement,
            out Family? primFamily,
            out IReadOnlyList<string> parametersToInject)
        {
            primFamily = null;
            parametersToInject = Array.Empty<string>();

            if (!(primElement is Family fam) || !fam.IsValidObject || !fam.IsEditable || fam.IsInPlace)
            {
                return false;
            }

            List<string> resolvedParameters = cluster.TypeMappings
                .Where(m => m.RecommendedAction != RecommendedAction.Exclude)
                .SelectMany(m => m.ParameterResolutions)
                .Where(r => r.InjectParameter && !string.IsNullOrWhiteSpace(r.ParameterName))
                .Select(r => r.ParameterName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (resolvedParameters.Count == 0)
            {
                return false;
            }

            primFamily = fam;
            parametersToInject = resolvedParameters;
            return true;
        }

        private bool TryInjectMissingFamilyParameters(
            DuplicateClusterModel cluster,
            ref ElementId primaryId,
            ref Element primElement,
            FailureProcessingReport batchFailureReport,
            out string? errorMessage)
        {
            errorMessage = null;
            if (!TryGetEligibleFamilyForParameterInjection(
                cluster,
                primElement,
                out Family? primFamily,
                out IReadOnlyList<string> parametersToInject)
                || primFamily == null)
            {
                return true;
            }

            Family? loadedFamily = null;
            try
            {
                using FamilyEditScope scope = _doc.EditFamilyScope(primFamily);
                Document famDoc = scope.Document;

                bool anyInjected = false;
                famDoc.ExecuteTransaction(
                    "Inject Parameters",
                    FailurePipelines.DeleteAllWarningsRecorded(batchFailureReport),
                    () =>
                    {
                        FamilyManager famManager = famDoc.FamilyManager;
                        foreach (string paramName in parametersToInject)
                        {
                            if (FamilyHasParameter(famManager, paramName))
                            {
                                continue;
                            }

                            if (TryInjectParameterToFamily(famManager, paramName, cluster))
                            {
                                anyInjected = true;
                            }
                        }
                    },
                    batchFailureReport);

                if (anyInjected)
                {
                    loadedFamily = famDoc.LoadFamily(_doc, FamilyLoadOptions.OverwriteParameters);
                }
            }
            catch (Exception ex)
            {
                errorMessage = $"Family parameter injection failed: {ex.Message}";
                return false;
            }

            Element? reloadedPrimary = (loadedFamily != null && loadedFamily.IsValidObject)
                ? loadedFamily
                : _doc.GetElement(primaryId);
            if (reloadedPrimary == null || !reloadedPrimary.IsValidObject)
            {
                errorMessage = "Primary family reference became invalid after LoadFamily.";
                return false;
            }

            primaryId = reloadedPrimary.Id;
            primElement = reloadedPrimary;
            return true;
        }

        private static bool FamilyHasParameter(FamilyManager famManager, string paramName)
        {
            foreach (FamilyParameter fp in famManager.Parameters)
            {
                if (fp.Definition.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryInjectParameterToFamily(FamilyManager famManager, string paramName, DuplicateClusterModel cluster)
        {
            Parameter? sourceParam = FindSourceParameter(cluster, paramName);

#if REVIT2023
            ForgeTypeId groupTypeId = sourceParam?.Definition?.GetGroupTypeId()
                ?? ParameterUtils.GetParameterGroupTypeId(BuiltInParameterGroup.PG_DATA);
#else
            ForgeTypeId groupTypeId = sourceParam?.Definition?.GetGroupTypeId() ?? GroupTypeId.Data;
#endif
            ForgeTypeId specTypeId = sourceParam?.Definition?.GetDataType() ?? SpecTypeId.String.Text;
            famManager.AddParameter(paramName, groupTypeId, specTypeId, false);
            return true;
        }

        private Parameter? FindSourceParameter(DuplicateClusterModel cluster, string paramName)
        {
            foreach (TypeMappingModel mapping in cluster.TypeMappings)
            {
                if (mapping.RecommendedAction == RecommendedAction.Exclude || mapping.SourceType == null)
                {
                    continue;
                }

                Element? sourceElement = _doc.GetElement(mapping.SourceType.RevitTypeId.ToElementId());
                if (sourceElement == null || !sourceElement.IsValidObject)
                {
                    continue;
                }

                Parameter? param = sourceElement.LookupParameter(paramName);
                if (param != null)
                {
                    return param;
                }
            }

            return null;
        }

        private void ApplyTypeMappingsAndParameters(
            DuplicateClusterModel cluster,
            Element primElement,
            Dictionary<ElementId, ElementId> typeMap)
        {
            foreach (TypeMappingModel mapping in cluster.TypeMappings)
            {
                if (mapping.RecommendedAction == RecommendedAction.Exclude) continue;
                if (mapping.SourceType == null || mapping.TargetType == null) continue;

                ElementId resolvedTargetTypeId = mapping.TargetType.RevitTypeId.ToElementId();

                if (mapping.RecommendedAction == RecommendedAction.Migrate)
                {
                    ElementType? targetTypeElement = _doc.GetElement(resolvedTargetTypeId) as ElementType;
                    if (targetTypeElement != null && targetTypeElement.IsValidObject)
                    {
                        string targetName = string.IsNullOrWhiteSpace(mapping.MigrateRenameText)
                            ? mapping.SourceType.Name
                            : mapping.MigrateRenameText;
                        targetName = SanitizeRevitTypeName(targetName);

                        ElementType? existingSymbol = FindExistingTargetType(primElement, targetTypeElement, targetName);
                        if (existingSymbol != null)
                        {
                            resolvedTargetTypeId = existingSymbol.Id;
                        }
                        else
                        {
                            ElementType duplicatedType = DuplicateWithFallback(targetTypeElement, targetName);
                            resolvedTargetTypeId = duplicatedType.Id;

                            if (duplicatedType.Id != targetTypeElement.Id)
                            {
                                Element? sourceSymbol = _doc.GetElement(mapping.SourceType.RevitTypeId.ToElementId());
                                if (sourceSymbol != null && sourceSymbol.IsValidObject)
                                {
                                    CopyWritableParameters(sourceSymbol, duplicatedType);
                                }
                            }
                        }
                    }
                }

                Element? targetTypeObj = _doc.GetElement(resolvedTargetTypeId);
                if (targetTypeObj != null && targetTypeObj.IsValidObject)
                {
                    foreach (ParameterDiffRowModel row in mapping.ParameterResolutions)
                    {
                        Element? winningElement = _doc.GetElement(row.WinningValueElementId.ToElementId());
                        if (winningElement == null || !winningElement.IsValidObject) continue;

                        Parameter? winningParam = winningElement.LookupParameter(row.ParameterName);
                        Parameter? targetParam = targetTypeObj.LookupParameter(row.ParameterName);
                        if (winningParam != null && targetParam != null && !targetParam.IsReadOnly)
                        {
                            CopyParameterValue(winningParam, targetParam);
                        }
                    }
                }

                typeMap[mapping.SourceType.RevitTypeId.ToElementId()] = resolvedTargetTypeId;
            }
        }

        private ElementType? FindExistingTargetType(Element primElement, ElementType targetTypeElement, string targetName)
        {
            if (primElement is Family family)
            {
                foreach (ElementId symbolId in family.GetFamilySymbolIds())
                {
                    if (_doc.GetElement(symbolId) is FamilySymbol sym &&
                        sym.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        return sym;
                    }
                }

                return null;
            }

            return RevitMergeDataCollector.FindExistingElementType(_doc, targetTypeElement, targetName);
        }

        private static ElementType DuplicateWithFallback(ElementType targetTypeElement, string targetName)
        {
            try
            {
                return targetTypeElement.Duplicate(targetName);
            }
            catch (Exception primaryEx)
            {
                Debug.WriteLine($"[MergeDuplicates] Duplicate('{targetName}') failed: {primaryEx.Message}");
            }

            string fallbackName = SanitizeRevitTypeName(targetName + MigratedSuffix);
            try
            {
                return targetTypeElement.Duplicate(fallbackName);
            }
            catch (Exception fallbackEx)
            {
                Debug.WriteLine($"[MergeDuplicates] Duplicate('{fallbackName}') failed: {fallbackEx.Message}");
            }

            for (int counter = 1; counter <= 10; counter++)
            {
                try
                {
                    return targetTypeElement.Duplicate($"{targetName}{MigratedSuffix}_{counter}");
                }
                catch (Exception suffixEx)
                {
                    Debug.WriteLine($"[MergeDuplicates] Duplicate suffix {counter} failed: {suffixEx.Message}");
                }
            }

            return targetTypeElement;
        }

        private int DeleteRedundantDuplicates(
            DuplicateClusterModel cluster,
            Element primElement,
            List<DuplicateItemModel> duplicateItems,
            ref bool clusterHasError,
            ref string? step2Error,
            ref string? deletionErrorLogPath)
        {
            int purgedCount = 0;

            foreach (DuplicateItemModel dupItem in duplicateItems)
            {
                bool allTypesMergedOrMigrated = true;
                foreach (DuplicateTypeModel t in dupItem.Types)
                {
                    TypeMappingModel? mapping = cluster.TypeMappings.FirstOrDefault(
                        m => m.SourceType != null && m.SourceType.RevitTypeId.ToElementId() == t.RevitTypeId.ToElementId());
                    if (mapping != null && mapping.RecommendedAction == RecommendedAction.Exclude)
                    {
                        allTypesMergedOrMigrated = false;
                        break;
                    }
                }

                if (allTypesMergedOrMigrated)
                {
                    if (dupItem.RevitElementId == null)
                    {
                        clusterHasError = true;
                        step2Error = AppendError(step2Error, $"Duplicate item '{dupItem.ItemName}' has no ElementId.");
                        continue;
                    }

                    if (TryDeleteElement(
                        dupItem.RevitElementId.ToElementId(),
                        $"Duplicate element '{dupItem.ItemName}' is missing or invalid before deletion.",
                        $"Element deletion failed for '{dupItem.ItemName}'",
                        ref clusterHasError,
                        ref step2Error,
                        ref deletionErrorLogPath))
                    {
                        purgedCount++;
                    }
                }
                else if (primElement is Family || primElement is GroupType || primElement is AssemblyType)
                {
                    foreach (DuplicateTypeModel t in dupItem.Types)
                    {
                        TypeMappingModel? mapping = cluster.TypeMappings.FirstOrDefault(
                            m => m.SourceType != null && m.SourceType.RevitTypeId.ToElementId() == t.RevitTypeId.ToElementId());
                        if (mapping == null || mapping.RecommendedAction == RecommendedAction.Exclude)
                        {
                            continue;
                        }

                        if (TryDeleteElement(
                            t.RevitTypeId.ToElementId(),
                            $"Duplicate symbol '{t.Name}' is missing or invalid before deletion.",
                            $"Symbol deletion failed for '{t.Name}'",
                            ref clusterHasError,
                            ref step2Error,
                            ref deletionErrorLogPath))
                        {
                            purgedCount++;
                        }
                    }
                }
            }

            return purgedCount;
        }

        private bool TryDeleteElement(
            ElementId elementId,
            string missingMessage,
            string failurePrefix,
            ref bool clusterHasError,
            ref string? step2Error,
            ref string? deletionErrorLogPath)
        {
            Element? element = _doc.GetElement(elementId);
            if (element == null || !element.IsValidObject)
            {
                clusterHasError = true;
                step2Error = AppendError(step2Error, missingMessage);
                return false;
            }

            try
            {
                _doc.Delete(elementId);
                return true;
            }
            catch (Exception ex)
            {
                clusterHasError = true;
                step2Error = AppendError(step2Error, $"{failurePrefix}: {ex.Message}");
                deletionErrorLogPath = WriteDeletionErrorLog(ex);
                return false;
            }
        }

        private string? WriteDeletionErrorLog(Exception ex)
        {
            string logPath = !string.IsNullOrWhiteSpace(_deletionErrorLogPathOverride)
                ? _deletionErrorLogPathOverride!
                : MergeDiagnosticPaths.GetDeletionErrorLogPath();

            try
            {
                string? dir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(logPath, ex.ToString());
                return logPath;
            }
            catch (Exception ioEx) when (ioEx is IOException || ioEx is UnauthorizedAccessException)
            {
                Debug.WriteLine($"[MergeDuplicates] Failed to write deletion error log '{logPath}': {ioEx.Message}");
                return null;
            }
        }

        private string? ExportStep6ResultsSummary(List<MergeExecutionReport> summaries)
        {
            string logPath = !string.IsNullOrWhiteSpace(_step6LogPathOverride)
                ? _step6LogPathOverride!
                : DiagnosticLogPaths.GetStep6ResultsLogPath();

            try
            {
                var settings = new JsonSerializerSettings
                {
                    Formatting = Formatting.Indented,
                    Converters = new List<JsonConverter> { new StringEnumConverter() }
                };
                string json = JsonConvert.SerializeObject(summaries, settings);
                string? logDir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(logDir))
                {
                    Directory.CreateDirectory(logDir);
                }

                File.WriteAllText(logPath, json);
                return logPath;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MergeDuplicates] Failed to write Step 6 results summary '{logPath}': {ex.Message}");
                return null;
            }
        }

        private static IReadOnlyList<ElementModel> StripLiveReferences(List<ElementModel> models)
        {
            foreach (ElementModel model in models)
            {
                StripSingleModel(model);
            }

            return models.AsReadOnly();
        }

        private static void StripSingleModel(ElementModel model)
        {
            model.Element = null;
            model.Document = null;

            if (model.NestedTypes != null)
            {
                foreach (ElementModel nested in model.NestedTypes)
                {
                    StripSingleModel(nested);
                }
            }
        }

        private static void CopyWritableParameters(Element sourceSymbol, Element targetType)
        {
            foreach (Parameter sourceParam in sourceSymbol.Parameters)
            {
                if (sourceParam.IsReadOnly || !sourceParam.HasValue) continue;
                Parameter? targetParam = targetType.LookupParameter(sourceParam.Definition.Name);
                if (targetParam != null && !targetParam.IsReadOnly)
                {
                    CopyParameterValue(sourceParam, targetParam);
                }
            }
        }

        private static void CopyParameterValue(Parameter sourceParam, Parameter targetParam)
        {
            if (sourceParam == null || targetParam == null || targetParam.IsReadOnly || !sourceParam.HasValue) return;
            switch (sourceParam.StorageType)
            {
                case StorageType.Double:
                    targetParam.Set(sourceParam.AsDouble());
                    break;
                case StorageType.Integer:
                    targetParam.Set(sourceParam.AsInteger());
                    break;
                case StorageType.String:
                    targetParam.Set(sourceParam.AsString());
                    break;
                case StorageType.ElementId:
                    targetParam.Set(sourceParam.AsElementId());
                    break;
            }
        }

        private static string SanitizeRevitTypeName(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "Unnamed_Type";
            char[] illegalChars = { '\\', ':', '{', '}', '[', ']', '|', ';', '<', '>', '?', '\'', '~' };
            string sanitized = input;
            foreach (char c in illegalChars)
            {
                sanitized = sanitized.Replace(c.ToString(), string.Empty);
            }

            sanitized = sanitized.Trim();
            return string.IsNullOrWhiteSpace(sanitized) ? "Unnamed_Type" : sanitized;
        }

        private static void MarkReportsRolledBack(List<MergeExecutionReport> reports, string rollbackReason)
        {
            for (int i = 0; i < reports.Count; i++)
            {
                reports[i].ExecutionSuccessStatus = false;
                reports[i].ErrorMessage = AppendError(reports[i].ErrorMessage, rollbackReason);
            }
        }

        private static string AppendError(string? existing, string addition)
        {
            return string.IsNullOrWhiteSpace(existing) ? addition : $"{existing}; {addition}";
        }

        private static void ReportProgress(
            IProgress<ProgressState>? progress,
            string currentItemName,
            int index,
            int maxBounds,
            bool isCompleted)
        {
            progress?.Report(new ProgressState
            {
                TaskDescription = "Merging duplicate clusters...",
                CurrentItemName = currentItemName,
                ProgressIndex = index,
                MaximumBounds = maxBounds,
                IsCompleted = isCompleted
            });
        }

        private static void PumpBackgroundDispatcherIfAvailable()
        {
            Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                return;
            }

            try
            {
                dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MergeDuplicates] Dispatcher background pump failed: {ex.Message}");
            }
        }
    }
}
