using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.ExtensibleStorage;
using Synthetic.Features.FamilyManagement.Utilities;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.FamilyManagement
{
    /// <summary>
    /// Options controlling <see cref="FamilyAuditPurgeRunner"/> execution.
    /// </summary>
    public sealed class FamilyAuditPurgeOptions
    {
        /// <summary>
        /// Gets or sets whether to purge unused elements from each editable family.
        /// </summary>
        public bool PurgeUnused { get; set; }

        /// <summary>
        /// Gets or sets whether to purge extensible storage schemas.
        /// </summary>
        public bool PurgeExtensibleStorage { get; set; }

        /// <summary>
        /// Gets or sets schema name substrings excluded from extensible storage purging.
        /// </summary>
        public IReadOnlyList<string>? SchemaExceptions { get; set; }
    }

    /// <summary>
    /// Structured outcome returned by <see cref="FamilyAuditPurgeRunner.Run"/>.
    /// </summary>
    public sealed class FamilyAuditPurgeOutcome
    {
        /// <summary>
        /// Gets the per-family audit/purge result rows.
        /// </summary>
        public List<List<string>> Results { get; } = new List<List<string>>();

        /// <summary>
        /// Gets the per-family error rows.
        /// </summary>
        public List<List<string>> Errors { get; } = new List<List<string>>();

        /// <summary>
        /// Gets the failure processing report populated during purge and reload operations.
        /// </summary>
        public FailureProcessingReport FailureReport { get; } = new FailureProcessingReport();

        /// <summary>
        /// Gets or sets an optional workset checkout error message.
        /// </summary>
        public string? WorksetCheckoutError { get; set; }

        /// <summary>
        /// Gets or sets whether execution was cancelled before completion.
        /// </summary>
        public bool WasCancelled { get; set; }
    }

    /// <summary>
    /// Synchronous runner that audits, purges, and reloads editable non-in-place families.
    /// </summary>
    public static class FamilyAuditPurgeRunner
    {
        private static readonly FailureDefinitionId UnstableConstraintInFamilyFailureId =
            new FailureDefinitionId(new Guid("1e68c4fe-9e0e-48c8-bf8a-22998bce3184"));

        /// <summary>
        /// Runs the family audit and optional purge/reload workflow against <paramref name="doc"/>.
        /// </summary>
        /// <param name="doc">The host Revit project document.</param>
        /// <param name="options">Audit and purge options; defaults to Audit-Only when <c>null</c>.</param>
        /// <param name="onProgress">Optional callback invoked with each processed family name.</param>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        /// <returns>A <see cref="FamilyAuditPurgeOutcome"/> summarizing results, errors, and failures.</returns>
        public static FamilyAuditPurgeOutcome Run(
            Document doc,
            FamilyAuditPurgeOptions? options = null,
            Action<string>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            options ??= new FamilyAuditPurgeOptions();
            var outcome = new FamilyAuditPurgeOutcome();

            IList<Family> families = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.IsEditable && !f.IsInPlace)
                .ToList();

            CompositeFailuresPreprocessor editFamilyPreprocessor = new CompositeFailuresPreprocessor(outcome.FailureReport)
                .AddRule(new TargetIdFailureRule(UnstableConstraintInFamilyFailureId));

            if (cancellationToken.IsCancellationRequested)
            {
                outcome.WasCancelled = true;
                return outcome;
            }

            bool isAuditOnly = !options.PurgeUnused && !options.PurgeExtensibleStorage;
            if (isAuditOnly)
            {
                ProcessFamilies(doc, families, options, isAuditOnly: true, outcome, onProgress, cancellationToken, editFamilyPreprocessor);
                return outcome;
            }

            if (families.Count > 0
                && !FamilyBatchHelper.TryCheckoutFamilyWorksets(doc, families, out string? checkoutError))
            {
                outcome.WorksetCheckoutError = checkoutError;
                return outcome;
            }

            CompositeFailuresPreprocessor purgePreprocessor = FailurePipelines.Purge(outcome.FailureReport);
            doc.ExecuteCommittedBatchGroup("Audit & Purge Families", () =>
            {
                ProcessFamilies(doc, families, options, isAuditOnly: false, outcome, onProgress, cancellationToken, editFamilyPreprocessor, purgePreprocessor);
                return !outcome.WasCancelled;
            });

            return outcome;
        }

        private static void ProcessFamilies(
            Document doc,
            IList<Family> families,
            FamilyAuditPurgeOptions options,
            bool isAuditOnly,
            FamilyAuditPurgeOutcome outcome,
            Action<string>? onProgress,
            CancellationToken cancellationToken,
            CompositeFailuresPreprocessor editFamilyPreprocessor,
            CompositeFailuresPreprocessor? purgePreprocessor = null)
        {
            foreach (Family family in families)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    outcome.WasCancelled = true;
                    break;
                }

                ElementId familyId = family.Id;
                string familyName = family.Name ?? string.Empty;
                var familyResult = new List<string>
                {
                    familyName,
                    familyId.ToString(),
                    family.UniqueId
                };

                Document? familyDoc = null;
                try
                {
                    Family? currentFamily = doc.GetElement(familyId) as Family;
                    if (currentFamily == null
                        || !currentFamily.IsValidObject
                        || !currentFamily.IsEditable
                        || currentFamily.IsInPlace)
                    {
                        familyResult.Add("Error: Family is no longer valid or editable.");
                        outcome.Errors.Add(familyResult);
                        continue;
                    }

                    familyName = currentFamily.Name ?? familyName;
                    familyResult[0] = familyName;

                    familyDoc = ExecuteWithFailuresProcessing(
                        doc.Application,
                        accessor => !Equals(accessor.GetDocument(), doc),
                        editFamilyPreprocessor,
                        $"EditFamily:{familyName}",
                        () => doc.EditFamily(currentFamily));
                    if (familyDoc == null || !familyDoc.IsValidObject)
                    {
                        familyResult.Add("Error: Failed to open valid family document.");
                        outcome.Errors.Add(familyResult);
                        continue;
                    }

                    familyResult.Add("Opened successfully");
                    AppendFamilyWarnings(familyDoc, familyResult);

                    bool familySucceeded = true;
                    bool storageModified = false;

                    if (options.PurgeUnused)
                    {
                        bool purged = ExecuteWithDocumentFailuresProcessing(
                            doc.Application,
                            familyDoc,
                            purgePreprocessor!,
                            $"PurgeFamily:{familyName}",
                            () => DocumentUtil.Purge(doc.Application, familyDoc));

                        if (!purged)
                        {
                            familyResult.Add("Error: DocumentUtil.Purge returned false.");
                            outcome.Errors.Add(familyResult);
                            familySucceeded = false;
                        }
                        else
                        {
                            familyResult.Add("Unused Purged");
                        }
                    }

                    if (options.PurgeExtensibleStorage && familySucceeded && StorageUtil.DoesAnyStorageExist(familyDoc))
                    {
                        List<Schema>? docSchemas = StorageUtil.GetDocumentSchemas(familyDoc);
                        if (docSchemas != null && docSchemas.Count > 0)
                        {
                            List<Schema> filteredSchemas = FilterSchemas(docSchemas, options.SchemaExceptions);
                            if (filteredSchemas.Count > 0)
                            {
                                StoragePurgeOutcome storageOutcome = StorageUtil.PurgeSchema(
                                    filteredSchemas,
                                    familyDoc,
                                    eraseSchemaFromDocument: true);

                                if (storageOutcome.Errors.Count > 0)
                                {
                                    foreach (string storageError in storageOutcome.Errors)
                                    {
                                        familyResult.Add("Error: " + storageError);
                                    }
                                    outcome.Errors.Add(familyResult);
                                    familySucceeded = false;
                                }
                                else if (storageOutcome.PurgedSchemas.Count > 0 || storageOutcome.ErasedDocumentSchemas.Count > 0)
                                {
                                    storageModified = true;
                                    familyResult.Add($"Storage Purged ({storageOutcome.ErasedDocumentSchemas.Count} erased, {storageOutcome.DeletedEntityCount} entities)");
                                }
                            }
                        }
                    }

                    bool shouldReload = !isAuditOnly && familySucceeded && (options.PurgeUnused || storageModified);
                    if (shouldReload)
                    {
                        Family? loadedFamily = ExecuteWithDocumentFailuresProcessing(
                            doc.Application,
                            doc,
                            purgePreprocessor!,
                            $"LoadFamily:{familyName}",
                            () => familyDoc.LoadFamily(doc, FamilyLoadOptions.PreserveParameters));

                        if (loadedFamily == null)
                        {
                            familyResult.Add("Error: LoadFamily returned null.");
                            outcome.Errors.Add(familyResult);
                            familySucceeded = false;
                        }
                    }

                    if (familySucceeded)
                    {
                        outcome.Results.Add(familyResult);
                    }
                }
                catch (OperationCanceledException)
                {
                    outcome.WasCancelled = true;
                    break;
                }
                catch (Exception ex)
                {
                    familyResult.Add("Error: " + ex.Message);
                    outcome.Errors.Add(familyResult);
                }
                finally
                {
                    FamilyBatchHelper.CloseAndDisposeFamilyDocument(familyDoc);
                }

                onProgress?.Invoke(familyName);
            }
        }

        private static List<Schema> FilterSchemas(
            IEnumerable<Schema> docSchemas,
            IReadOnlyList<string>? schemaExceptions)
        {
            if (schemaExceptions == null || schemaExceptions.Count == 0)
            {
                return docSchemas.ToList();
            }

            return docSchemas
                .Where(schema => !schemaExceptions.Any(exception =>
                    !string.IsNullOrEmpty(exception) &&
                    schema.SchemaName.Contains(exception)))
                .ToList();
        }

        private static void AppendFamilyWarnings(Document familyDoc, List<string> familyResult)
        {
            IList<FailureMessage> warnings = familyDoc.GetWarnings();
            if (warnings.Count == 0) return;

            var warningString = new StringBuilder();
            foreach (FailureMessage warning in warnings)
            {
                warningString.AppendLine(warning.GetDescriptionText());
            }
            familyResult.Add(warningString.ToString());
        }

        private static T ExecuteWithDocumentFailuresProcessing<T>(
            Autodesk.Revit.ApplicationServices.Application app,
            Document targetDoc,
            CompositeFailuresPreprocessor preprocessor,
            string contextTag,
            Func<T> action)
        {
            return ExecuteWithFailuresProcessing(
                app,
                accessor => Equals(accessor.GetDocument(), targetDoc),
                preprocessor,
                contextTag,
                action);
        }

        private static T ExecuteWithFailuresProcessing<T>(
            Autodesk.Revit.ApplicationServices.Application app,
            Func<FailuresAccessor, bool> documentFilter,
            CompositeFailuresPreprocessor preprocessor,
            string contextTag,
            Func<T> action)
        {
            preprocessor.SetContext(contextTag);
            EventHandler<FailuresProcessingEventArgs> handler = (_, e) =>
            {
                FailuresAccessor accessor = e.GetFailuresAccessor();
                if (accessor == null || !documentFilter(accessor))
                {
                    return;
                }

                FailureProcessingResult result = preprocessor.PreprocessFailures(accessor);
                e.SetProcessingResult(result);
            };

            app.FailuresProcessing += handler;
            try
            {
                return action();
            }
            finally
            {
                app.FailuresProcessing -= handler;
            }
        }
    }
}
