using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.FamilyManagement.Utilities
{
    /// <summary>
    /// Forces annotation families in a Revit project to re-mark as changed and reload cleanly.
    /// </summary>
    public static class AnnotationFamilyReinserter
    {
        /// <summary>
        /// Collects editable, non-in-place annotation families in <paramref name="doc"/>.
        /// </summary>
        /// <param name="doc">The Revit Document.</param>
        /// <returns>The list of eligible annotation families.</returns>
        public static IReadOnlyList<Family> GetEligibleAnnotationFamilies(Document doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            return new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.FamilyCategory != null
                    && f.FamilyCategory.CategoryType == CategoryType.Annotation
                    && f.IsEditable
                    && !f.IsInPlace)
                .ToList();
        }

        /// <summary>
        /// Forces all eligible annotation families in the project to be reinserted/reloaded
        /// inside a single assimilated transaction group with per-family fault isolation.
        /// </summary>
        /// <param name="doc">The Revit Document.</param>
        /// <param name="onFamilyProcessed">Optional callback invoked with each processed family name.</param>
        /// <param name="cancellationToken">Optional cooperative cancellation token.</param>
        /// <returns>A typed <see cref="AnnotationReinsertOutcome"/> summarizing reloaded families, errors, and cancellation.</returns>
        public static AnnotationReinsertOutcome ForceReinsertAnnotation(
            Document doc,
            Action<string>? onFamilyProcessed = null,
            CancellationToken cancellationToken = default)
        {
            return ForceReinsertAnnotation(doc, onFamilyProcessed, cancellationToken, editFamilyOverride: null);
        }

        /// <summary>
        /// Forces all eligible annotation families in the project to be reinserted/reloaded
        /// inside a single assimilated transaction group with per-family fault isolation.
        /// </summary>
        /// <param name="doc">The Revit Document.</param>
        /// <param name="onFamilyProcessed">Optional callback invoked with each processed family name.</param>
        /// <param name="cancellationToken">Cooperative cancellation token.</param>
        /// <param name="editFamilyOverride">Optional delegate overriding <see cref="Document.EditFamily"/> for fault-isolation testing.</param>
        /// <returns>A typed <see cref="AnnotationReinsertOutcome"/> summarizing reloaded families, errors, and cancellation.</returns>
        public static AnnotationReinsertOutcome ForceReinsertAnnotation(
            Document doc,
            Action<string>? onFamilyProcessed,
            CancellationToken cancellationToken,
            Func<Document, Family, Document?>? editFamilyOverride)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            if (cancellationToken.IsCancellationRequested)
            {
                return new AnnotationReinsertOutcome(wasCancelled: true);
            }

            IReadOnlyList<Family> eligibleFamilies = GetEligibleAnnotationFamilies(doc);
            if (eligibleFamilies.Count == 0)
            {
                return new AnnotationReinsertOutcome();
            }

            if (doc.IsWorkshared)
            {
                List<WorksetId> worksetIds = eligibleFamilies
                    .Select(f => f.WorksetId)
                    .Where(id => id != null && id != WorksetId.InvalidWorksetId)
                    .Distinct()
                    .ToList();

                if (worksetIds.Count > 0)
                {
                    try
                    {
                        WorksharingUtils.CheckoutWorksets(doc, worksetIds);
                    }
                    catch (Exception ex)
                    {
                        return new AnnotationReinsertOutcome(worksetCheckoutError: ex.Message);
                    }
                }
            }

            var reloadedFamilies = new List<string>();
            var errors = new List<AnnotationReinsertError>();
            bool wasCancelled = false;
            IFamilyLoadOptions loadOptions = new ForceReinsertFamilyLoadOptions();

            try
            {
                doc.ExecuteCommittedBatchGroup("Force Reinsert Annotation Families", () =>
                {
                    foreach (Family family in eligibleFamilies)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            wasCancelled = true;
                            return false;
                        }

                        string familyName = family.Name ?? string.Empty;
                        Document? familyDoc = null;
                        try
                        {
                            if (!family.IsValidObject || !family.IsEditable || family.IsInPlace)
                            {
                                continue;
                            }

                            familyDoc = editFamilyOverride != null
                                ? editFamilyOverride(doc, family)
                                : doc.EditFamily(family);
                            if (familyDoc == null || !familyDoc.IsValidObject)
                            {
                                errors.Add(new AnnotationReinsertError(
                                    familyName,
                                    "EditFamily returned null or an invalid family document."));
                                continue;
                            }

                            Synthetic.Platform.Revit.FamilyUtil.SetIsChanged(doc, familyDoc);

                            Family? loadedFamily = null;
                            EventHandler<FailuresProcessingEventArgs> warningsHandler = ResolveWarnings;
                            doc.Application.FailuresProcessing += warningsHandler;
                            try
                            {
                                loadedFamily = familyDoc.LoadFamily(doc, loadOptions);
                            }
                            finally
                            {
                                doc.Application.FailuresProcessing -= warningsHandler;
                            }

                            if (loadedFamily == null)
                            {
                                errors.Add(new AnnotationReinsertError(familyName, "LoadFamily returned null."));
                            }
                            else
                            {
                                reloadedFamilies.Add(familyName);
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            wasCancelled = true;
                            throw;
                        }
                        catch (Exception ex)
                        {
                            errors.Add(new AnnotationReinsertError(familyName, ex.Message));
                        }
                        finally
                        {
                            if (familyDoc != null)
                            {
                                if (familyDoc.IsValidObject)
                                {
                                    familyDoc.Close(false);
                                }
                                familyDoc.Dispose();
                            }

                            if (!wasCancelled)
                            {
                                onFamilyProcessed?.Invoke(familyName);
                            }
                        }
                    }

                    if (cancellationToken.IsCancellationRequested)
                    {
                        wasCancelled = true;
                    }

                    return !wasCancelled;
                });
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
            }

            if (wasCancelled)
            {
                return new AnnotationReinsertOutcome(wasCancelled: true);
            }

            return new AnnotationReinsertOutcome(reloadedFamilies, errors);
        }

        private static void ResolveWarnings(object? sender, FailuresProcessingEventArgs e)
        {
            FailuresAccessor fa = e.GetFailuresAccessor();
            IList<FailureMessageAccessor> failList = fa.GetFailureMessages();

            if (failList == null || failList.Count == 0)
            {
                e.SetProcessingResult(FailureProcessingResult.Continue);
                return;
            }

            bool deletedAny = false;
            foreach (FailureMessageAccessor failure in failList)
            {
                FailureDefinitionId failID = failure.GetFailureDefinitionId();
                if (failID == BuiltInFailures.RoomFailures.RoomNotEnclosed)
                {
                    fa.DeleteWarning(failure);
                    deletedAny = true;
                }
            }

            e.SetProcessingResult(deletedAny ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue);
        }

        private sealed class ForceReinsertFamilyLoadOptions : IFamilyLoadOptions
        {
            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
            {
                overwriteParameterValues = true;
                return true;
            }

            public bool OnSharedFamilyFound(
                Family sharedFamily,
                bool familyInUse,
                out FamilySource source,
                out bool overwriteParameterValues)
            {
                source = FamilySource.Family;
                overwriteParameterValues = true;
                return true;
            }
        }
    }
}
