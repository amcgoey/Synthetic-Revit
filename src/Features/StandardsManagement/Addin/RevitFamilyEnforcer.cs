using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.StandardsManagement
{
    public class RevitFamilyEnforcer : IFamilyEnforcer
    {
        private readonly IStandardSerializationEngine _serializationEngine;

        public RevitFamilyEnforcer(IStandardSerializationEngine serializationEngine)
        {
            _serializationEngine = serializationEngine ?? throw new ArgumentNullException(nameof(serializationEngine));
        }

        public void Enforce(
            Document doc,
            IEnumerable<ElementModel> standards,
            StandardsExecutionOptions options,
            Action<string, string, int> reportProgress,
            List<SerializationResultModel> dbResults,
            CancellationToken cancellationToken,
            FailureProcessingReport? failureReport = null)
        {
            if (doc == null || !options.ProcessFamilies) return;
            if (dbResults == null) throw new ArgumentNullException(nameof(dbResults));

            FailureProcessingReport effectiveReport = failureReport ?? new FailureProcessingReport();

            cancellationToken.ThrowIfCancellationRequested();

            reportProgress("Consolidate Project Standards", "Collecting families to update...", dbResults.Count);

            IList<Family> allFamilies = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .ToList();

            List<Family> familiesToProcess = new List<Family>();
            foreach (Family family in allFamilies)
            {
                if (family.IsEditable)
                {
                    if (options.CategoryFilter == "Annotations Only" && (family.FamilyCategory == null || family.FamilyCategory.CategoryType != CategoryType.Annotation))
                        continue;
#if REVIT2023
                    if (options.CategoryFilter == "Title Blocks Only" && (family.FamilyCategory == null || family.FamilyCategory.Id.IntegerValue != (int)BuiltInCategory.OST_TitleBlocks))
#else
                    if (options.CategoryFilter == "Title Blocks Only" && (family.FamilyCategory == null || family.FamilyCategory.Id.Value != (long)BuiltInCategory.OST_TitleBlocks))
#endif
                        continue;

                    familiesToProcess.Add(family);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (doc.IsWorkshared && familiesToProcess.Count > 0)
            {
                reportProgress("Consolidate Project Standards", "Checking out family worksets...", dbResults.Count);
                List<WorksetId> worksetIds = familiesToProcess
                    .Select(f => f.WorksetId)
                    .Distinct()
                    .Where(id => id != WorksetId.InvalidWorksetId)
                    .ToList();

                if (worksetIds.Count > 0)
                {
                    WorksharingUtils.CheckoutWorksets(doc, worksetIds);
                }
            }

            List<string> familyNamesToProcess = familiesToProcess
                .Select(f => f.Name)
                .Distinct()
                .ToList();

            int familyIndex = 0;
            foreach (string familyName in familyNamesToProcess)
            {
                cancellationToken.ThrowIfCancellationRequested();

                familyIndex++;
                reportProgress(
                    "Consolidate Project Standards",
                    $"Updating family {familyIndex} of {familyNamesToProcess.Count}: {familyName}...",
                    dbResults.Count);

                Family? family = new FilteredElementCollector(doc)
                    .OfClass(typeof(Family))
                    .Cast<Family>()
                    .FirstOrDefault(f => f.Name == familyName);

                if (family != null && family.IsValidObject)
                {
                    try
                    {
                        UpdateFamilyRecursively(doc, family, standards, options, dbResults, effectiveReport, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        RecordFamilyFailure(dbResults, familyName, $"Family update failed for {familyName}: {ex.Message}", ex);
                    }
                }
            }
        }

        private void UpdateFamilyRecursively(
            Document parentDoc,
            Family family,
            IEnumerable<ElementModel> standards,
            StandardsExecutionOptions options,
            List<SerializationResultModel> dbResults,
            FailureProcessingReport failureReport,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (family == null || !family.IsEditable) return;

            string familyName = family.Name;
            Document? familyDoc = null;
            CompositeFailuresPreprocessor editPreprocessor = FailurePipelines.DeleteAllWarningsRecorded(failureReport);
            editPreprocessor.SetContext($"EditFamily:{familyName}");
            EventHandler<FailuresProcessingEventArgs> editFailuresHandler = (_, args) =>
            {
                args.SetProcessingResult(editPreprocessor.PreprocessFailures(args.GetFailuresAccessor()));
            };

            parentDoc.Application.FailuresProcessing += editFailuresHandler;
            try
            {
                familyDoc = parentDoc.EditFamily(family);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordFamilyFailure(dbResults, familyName, $"Failed to open family {familyName} for editing: {ex.Message}", ex);
                return;
            }
            finally
            {
                parentDoc.Application.FailuresProcessing -= editFailuresHandler;
            }

            if (familyDoc == null)
            {
                RecordFamilyFailure(dbResults, familyName, $"EditFamily returned null for {familyName}.");
                return;
            }

            try
            {
                IList<Family> nestedFamilies = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(Family))
                    .Cast<Family>()
                    .ToList();

                var nestedFamiliesInfo = nestedFamilies
                    .Select(nf => new { Id = nf.Id, Name = nf.Name, IsEditable = nf.IsEditable })
                    .ToList();

                foreach (var nfInfo in nestedFamiliesInfo)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (nfInfo.IsEditable)
                    {
                        Family? freshNestedFamily = new FilteredElementCollector(familyDoc)
                            .OfClass(typeof(Family))
                            .Cast<Family>()
                            .FirstOrDefault(nf => nf.Name == nfInfo.Name);
                        if (freshNestedFamily != null && freshNestedFamily.IsValidObject)
                        {
                            try
                            {
                                UpdateFamilyRecursively(familyDoc, freshNestedFamily, standards, options, dbResults, failureReport, cancellationToken);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                RecordFamilyFailure(dbResults, nfInfo.Name, $"Nested family update failed for {nfInfo.Name}: {ex.Message}", ex);
                            }
                        }
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();

                CompositeFailuresPreprocessor familyPreprocessor = FailurePipelines.DeleteAllWarningsRecorded(failureReport);
                familyPreprocessor.SetContext($"Family:{familyName}");

                familyDoc.ExecuteCommittedBatchGroup("Update Family Standards", () =>
                {
                    _serializationEngine.ToRevit(standards, familyDoc, null, cancellationToken, familyPreprocessor);

                    if (options.PurgeUnusedStyleTypes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            DocumentUtil.Purge(parentDoc.Application, familyDoc);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Family purge warning for {familyName}: {ex.Message}");
                        }
                    }
                });

                // Mark dirty outside any host transaction (SetIsChanged manages its own familyDoc transactions).
                Synthetic.Platform.Revit.FamilyUtil.SetIsChanged(parentDoc, familyDoc);

                string tempDir = Path.Combine(Path.GetTempPath(), "SyntheticFamilyEnforce_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    string sanitizedName = SanitizeFileName(familyName);
                    string tempPath = Path.Combine(tempDir, $"{sanitizedName}.rfa");
                    familyDoc.SaveAs(tempPath, new SaveAsOptions { OverwriteExistingFile = true });

                    // Close before loading from disk so the .rfa file is unlocked.
                    familyDoc.Close(false);
                    familyDoc = null;

                    CompositeFailuresPreprocessor loadPreprocessor = FailurePipelines.DeleteAllWarningsRecorded(failureReport);
                    loadPreprocessor.SetContext($"LoadFamily:{familyName}");
                    parentDoc.ExecuteTransaction("Load Family", loadPreprocessor, () =>
                    {
                        parentDoc.LoadFamily(tempPath, new ImportFamilyLoadOptions(), out _);
                    });
                }
                finally
                {
                    TryDeleteDirectory(tempDir);
                }
            }
            finally
            {
                if (familyDoc != null)
                {
                    try
                    {
                        familyDoc.Close(false);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Failed closing family doc {familyName}: {ex.Message}");
                    }
                }
            }
        }

        private static void RecordFamilyFailure(
            List<SerializationResultModel> dbResults,
            string familyName,
            string message,
            Exception? ex = null)
        {
            var failedModel = new ElementModel
            {
                Name = familyName,
                Class = "Autodesk.Revit.DB.Family"
            };
            var result = ex != null
                ? new SerializationResultModel(failedModel, message, ex)
                : new SerializationResultModel(failedModel, message);
            result.OperationTarget = StandardsPipelineConstants.TargetDatabase;
            result.Action = StandardsPipelineConstants.ActionFailed;
            result.Message = message;
            dbResults.Add(result);
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "Family";
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }

            return new string(chars);
        }

        private static void TryDeleteDirectory(string directoryPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(directoryPath) && Directory.Exists(directoryPath))
                {
                    Directory.Delete(directoryPath, recursive: true);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Failed cleaning up temp family directory {directoryPath}: {ex.Message}");
            }
        }



        private class ImportFamilyLoadOptions : IFamilyLoadOptions
        {
            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
            {
                overwriteParameterValues = true;
                return true;
            }

            public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
            {
                source = FamilySource.Family;
                overwriteParameterValues = true;
                return true;
            }
        }
    }
}
