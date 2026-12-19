using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.RevitDOM.Operations
{
    /// <summary>
    /// The public interface and entry point for the RevitDOM serialization and transaction engine.
    /// Exposes methods to extract Revit elements to pure models, analyze differences, and write models back to Revit.
    /// </summary>
    public class StandardSerializationEngine : IStandardSerializationEngine
    {
        private readonly IIdentityService _identityService;
        private readonly ModelDispatcher _dispatcher;

        /// <summary>
        /// Initializes a new instance of the <see cref="StandardSerializationEngine"/> class.
        /// </summary>
        public StandardSerializationEngine() : this(null)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="StandardSerializationEngine"/> class with a custom identity service.
        /// </summary>
        internal StandardSerializationEngine(IIdentityService? identityService)
        {
            _identityService = identityService ?? new RevitIdentityService();
            _dispatcher = new ModelDispatcher(_identityService);
            StandardTypeRegistry.RegisterAllTranslators(_dispatcher, _identityService);
        }

        /// <summary>
        /// Gets the internal dispatcher orchestrating the type-specific translators.
        /// </summary>
        internal ModelDispatcher Dispatcher => _dispatcher;

        /// <summary>
        /// Gets the internal identity service instance.
        /// </summary>
        internal IIdentityService IdentityService => _identityService;

        /// <summary>
        /// Extracts Revit elements into pure ObjectModel state containers.
        /// </summary>
        /// <param name="elements">The elements to extract.</param>
        /// <param name="doc">The active Revit document.</param>
        /// <param name="isTemplate">Flag indicating if the elements should be extracted as document-agnostic templates.</param>
        /// <param name="progress">Optional progress reporting delegate.</param>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        /// <returns>A collection of extracted ObjectModel instances.</returns>
        public IEnumerable<ObjectModel> ByRevit(
            IEnumerable<Element> elements,
            Document doc,
            bool isTemplate,
            IProgress<string>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (elements == null) throw new ArgumentNullException(nameof(elements));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            var results = new List<ObjectModel>();
            foreach (var elem in elements)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (elem == null) continue;

                string elemName = elem.Name;
                progress?.Report($"Extracting {elemName}...");

                var model = _dispatcher.Extract(elem, isTemplate);
                if (model != null)
                {
                    results.Add(model);
                }
            }

            return results;
        }

        /// <summary>
        /// Analyzes a set of ObjectModel instances against the live Revit database and returns diff/duplicate report clusters.
        /// </summary>
        /// <param name="models">The incoming models to analyze.</param>
        /// <param name="doc">The active Revit document.</param>
        /// <param name="progress">Optional progress reporting delegate.</param>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        /// <returns>A collection of duplicate cluster models containing diff details.</returns>

        public IEnumerable<DuplicateClusterModel> Analyze(
            IEnumerable<ObjectModel> models,
            Document doc,
            IProgress<string>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var diffEngine = new Synthetic.RevitDOM.Operations.Diffing.PocoToRevitDiffEngine(_identityService);
            return diffEngine.Compare(models, doc, progress, cancellationToken);
        }

        /// <summary>
        /// Writes ObjectModel instances back to the Revit database, managing transaction assimilation and rollbacks.
        /// </summary>
        /// <param name="models">The models to inject/write.</param>
        /// <param name="doc">The active Revit document.</param>
        /// <param name="progress">Optional progress reporting delegate.</param>
        /// <param name="cancellationToken">Optional cancellation token.</param>
        /// <returns>A collection of serialization results.</returns>
        public IEnumerable<SerializationResultModel> ToRevit(
            IEnumerable<ObjectModel> models,
            Document doc,
            IProgress<string>? progress = null,
            CancellationToken cancellationToken = default,
            IFailuresPreprocessor? failuresPreprocessor = null)
        {
            if (models == null) throw new ArgumentNullException(nameof(models));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            var results = new List<SerializationResultModel>();
            var sortedModels = ImportExecutionRunner.Sort(models);

            // Establish the deferred post-commit queue and post-Tier-6 ViewFamilyType default-template queue
            var modelsWithAliases = new List<(ElementId PrimaryId, ElementModel Model)>();
            var pendingViewFamilyTypeBindings = new List<(ElementTypeModel Model, SerializationResultModel Result)>();
            bool postTier6PassExecuted = false;
            IFailuresPreprocessor effectivePreprocessor = failuresPreprocessor ?? FailurePipelines.ObserveOnly();

            doc.ExecuteCommittedBatchGroup("Import Models", () =>
            {
                foreach (var model in sortedModels)
                {
                    if (!postTier6PassExecuted && StandardTypeMetadataRegistry.GetTier(model) > 6)
                    {
                        ApplyViewFamilyTypeDefaultTemplatePostPass(pendingViewFamilyTypeBindings, doc, effectivePreprocessor);
                        postTier6PassExecuted = true;
                    }

                    SerializationResultModel.ClearWarnings();
                    if (cancellationToken.IsCancellationRequested)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    string modelName = (model is ElementModel em) ? em.Name : model.GetType().Name;
                    progress?.Report($"Importing {modelName}...");

                    bool isSameLiveDocument = false;
                    if (model is ElementModel incomingElementModel)
                    {
                        isSameLiveDocument = !incomingElementModel.IsTemplate && incomingElementModel.Document != null && ReferenceEquals(incomingElementModel.Document, doc);
                        if (!isSameLiveDocument)
                        {
                            incomingElementModel.Element = null;
                            incomingElementModel.Document = null;
                            if (incomingElementModel is ElementTypeModel elemTypeModel)
                            {
                                elemTypeModel.ElementType = null;
                            }
                            if (incomingElementModel is DimensionTypeModel dimTypeModel)
                            {
                                dimTypeModel.DimensionType = null;
                            }
                            if (incomingElementModel is HostObjTypeModel hostTypeModel)
                            {
                                hostTypeModel.WallType = null;
                            }
                            if (incomingElementModel is ViewModel viewModel)
                            {
                                viewModel.View = null;
                            }
                        }
                    }

                    if (!StandardTypeRegistry.IsInDocumentScope(model, doc.IsFamilyDocument))
                    {
                        string className = (model as ElementModel)?.Class ?? model.GetType().Name;
                        results.Add(new SerializationResultModel(model, (model as ElementModel)?.ElementId)
                        {
                            Action = "Skipped",
                            Message = $"Skipped '{modelName}' ({className}): out of scope for {(doc.IsFamilyDocument ? "family" : "project")} document."
                        });
                        continue;
                    }

                    if (model is ViewModel incomingViewModel && ShouldSkipNonPortableView(incomingViewModel, out string skipReason))
                    {
                        SerializationResultModel.LogWarning(skipReason);
                        results.Add(new SerializationResultModel(model, incomingViewModel.ElementId)
                        {
                            Action = "Skipped",
                            Message = skipReason
                        });
                        continue;
                    }

                    var translator = _dispatcher.GetTranslator(model);
                    if (translator == null)
                    {
                        results.Add(new SerializationResultModel(model, $"No translator registered for model: {modelName}")
                        {
                            Action = "Failed",
                            Message = $"No translator registered for model: {modelName}"
                        });
                        continue;
                    }

                    if (model is ElementModel elementModel)
                    {
                        SerializationResultModel.ClearWarnings();

                        var identityModel = elementModel.ElementId;

                        // Preserve aliases list before it gets cleared by identity model updates
                        var aliases = elementModel.Aliases != null ? new List<string>(elementModel.Aliases) : null;

                        // Resolve the primary element (or Category) using disambiguated target resolution without aliases
                        // to prevent resolving the primary element to its own alias elements.
                        object? targetObject = elementModel is CategoryModel incomingCategoryModel
                            ? (object?)StandardTypeRegistry.ResolveTargetCategory(
                                incomingCategoryModel,
                                doc,
                                _identityService,
                                isSameLiveDocument ? IdentityMatchMode.SameDocument : IdentityMatchMode.CrossDocument)
                            : StandardTypeRegistry.ResolveTargetElement(
                                elementModel,
                                doc,
                                _identityService,
                                allowPositiveId: isSameLiveDocument);

                        bool isUnchanged = false;
                        if (targetObject != null)
                        {
                            isUnchanged = IsElementSameAsModel(elementModel, targetObject, doc);
                        }

                        if (isUnchanged)
                        {
                            BindResultingElementToModel(targetObject!, elementModel, doc, aliases, modelsWithAliases);

                            var unchangedResult = new SerializationResultModel(model, identityModel)
                            {
                                Action = "Unchanged",
                                Message = "Object is identical to the target model. Edit skipped."
                            };
                            results.Add(unchangedResult);
                            QueueViewFamilyTypeForDefaultTemplatePostPass(elementModel, unchangedResult, pendingViewFamilyTypeBindings);
                        }
                        else
                        {
                            try
                            {
                                bool skippedDueToMissingSeed = false;
                                string? seedSkipReason = null;

                                doc.ExecuteTransaction($"Import {modelName}", effectivePreprocessor, () =>
                                {
                                    // Inject specific properties and handle creation
                                    var resultingElement = translator.InjectSpecifics(elementModel, targetObject, doc);
                                    if (resultingElement == null)
                                    {
                                        if (elementModel is ViewModel && SerializationResultModel.CurrentThreadWarnings.Count > 0)
                                        {
                                            skippedDueToMissingSeed = true;
                                            seedSkipReason = SerializationResultModel.CurrentThreadWarnings[SerializationResultModel.CurrentThreadWarnings.Count - 1];
                                            return;
                                        }

                                        throw new InvalidOperationException($"Element '{modelName}' could not be resolved or created.");
                                    }

                                    if (resultingElement is Element revitElement)
                                    {
                                        // Inject standard base parameters
                                        ParameterEngine.InjectParameters(elementModel, revitElement, _identityService);

                                        if (elementModel is ViewModel viewModel && revitElement is Autodesk.Revit.DB.View revitView)
                                        {
                                            ViewTranslator.RebindViewTemplate(viewModel, revitView, doc, _identityService);
                                        }
                                    }

                                    BindResultingElementToModel(resultingElement, elementModel, doc, aliases, modelsWithAliases);
                                });

                                if (skippedDueToMissingSeed)
                                {
                                    results.Add(new SerializationResultModel(model, identityModel)
                                    {
                                        Action = "Skipped",
                                        Message = seedSkipReason ?? $"Skipped '{modelName}': required target-document seed is missing."
                                    });
                                }
                                else
                                {
                                    string actionStr = (targetObject == null) ? "Created" : "Updated";
                                    var writeResult = new SerializationResultModel(model, identityModel) { Action = actionStr };
                                    results.Add(writeResult);
                                    QueueViewFamilyTypeForDefaultTemplatePostPass(elementModel, writeResult, pendingViewFamilyTypeBindings);
                                }
                            }
                            catch (Exception ex)
                            {
                                results.Add(new SerializationResultModel(model, ex.Message, ex)
                                {
                                    Action = "Failed",
                                    Message = ex.Message
                                });
                            }
                        }
                    }
                    else
                    {
                        results.Add(new SerializationResultModel(model, "Model must inherit from ElementModel to be imported.")
                        {
                            Action = "Failed",
                            Message = "Model must inherit from ElementModel to be imported."
                        });
                    }
                }

                if (!postTier6PassExecuted)
                {
                    ApplyViewFamilyTypeDefaultTemplatePostPass(pendingViewFamilyTypeBindings, doc, effectivePreprocessor);
                    postTier6PassExecuted = true;
                }

                // Alias processing inside TransactionGroup prior to Assimilate()
                foreach (var queuedItem in modelsWithAliases)
                {
                    var primaryId = queuedItem.PrimaryId;
                    var model = queuedItem.Model;

                    if (model.Aliases == null) continue;

                    foreach (var aliasString in model.Aliases)
                    {
                        if (string.IsNullOrEmpty(aliasString)) continue;

                        if (cancellationToken.IsCancellationRequested)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        try
                        {
                            SerializationResultModel.ClearWarnings();
                            // Resolve the redundant alias element via disambiguated target resolution (allowPositiveId: false)
                            ElementModel aliasLookupModel = model.DeepClone();
                            aliasLookupModel.Name = aliasString;
                            aliasLookupModel.ElementId = new ElementIdModel
                            {
                                Name = aliasString,
                                Class = model.Class,
                                Category = model.Category,
                                IsTemplate = model.IsTemplate
                            };
                            aliasLookupModel.Aliases = new List<string>();

                            Element? aliasElement = StandardTypeRegistry.ResolveTargetElement(
                                aliasLookupModel,
                                doc,
                                _identityService,
                                allowPositiveId: false);
                            ElementId aliasId = aliasElement != null
                                ? _identityService.ResolveElementId(
                                    new ElementIdModel
                                    {
                                        UniqueId = aliasElement.UniqueId,
                                        Name = aliasString,
                                        Class = model.Class,
                                        Category = model.Category,
                                        IsTemplate = model.IsTemplate
                                    },
                                    doc)
                                : ElementId.InvalidElementId;

                            if (aliasId == null || aliasId == ElementId.InvalidElementId)
                            {
                                // Skip silently if the alias does not exist in the document
                                continue;
                            }

                            if (aliasId != primaryId)
                            {
                                // Deep-swap references using AliasSwapEngine inside a caller-owned guarded transaction
                                RedirectionResultModel swapResult = null;
                                doc.ExecuteTransaction("Swap Element References", effectivePreprocessor, () =>
                                {
                                    swapResult = AliasSwapEngine.SwapElementReferences(doc, aliasId, primaryId);
                                });

                                // Delete the redundant alias element wrapped in a transaction
                                doc.ExecuteTransaction("Purge Alias Element", effectivePreprocessor, () =>
                                {
                                    doc.Delete(aliasId);
                                });

                                // Log success result
                                var successResult = new SerializationResultModel(model, _identityService.ToModel(primaryId, doc))
                                {
                                    Action = "Merged Alias",
                                    Message = $"Successfully swapped and purged alias '{aliasString}'",
                                    RedirectionResult = swapResult
                                };

                                if (swapResult != null && swapResult.Warnings != null && swapResult.Warnings.Count > 0)
                                {
                                    successResult.Warnings.AddRange(swapResult.Warnings);
                                }

                                results.Add(successResult);
                            }
                        }
                        catch (Exception ex)
                        {
                            // Graceful degradation: catch local exception and log failure, leaving primary element intact
                            var failureResult = new SerializationResultModel(model, ex.Message, ex)
                            {
                                Action = "Alias Swap Failed",
                                Message = $"Failed to swap and purge alias '{aliasString}': {ex.Message}"
                            };
                            results.Add(failureResult);
                        }
                    }
                }
            });

            return results;
        }
        internal class IgnoreIdContractResolver : Newtonsoft.Json.Serialization.DefaultContractResolver
        {
            protected override Newtonsoft.Json.Serialization.JsonProperty CreateProperty(System.Reflection.MemberInfo member, Newtonsoft.Json.MemberSerialization memberSerialization)
            {
                Newtonsoft.Json.Serialization.JsonProperty property = base.CreateProperty(member, memberSerialization);
                Type? declaringType = property.DeclaringType;
                if (declaringType == null) return property;

                bool isIdTarget = typeof(ElementIdModel).IsAssignableFrom(declaringType) ||
                                  typeof(ElementModel).IsAssignableFrom(declaringType) ||
                                  typeof(CategoryIdModel).IsAssignableFrom(declaringType) ||
                                  typeof(ParameterIdModel).IsAssignableFrom(declaringType);

                if (!isIdTarget) return property;

                if (property.PropertyName == "UniqueId")
                {
                    property.ShouldSerialize = _ => false;
                }
                else if (property.PropertyName == "Id")
                {
                    property.ShouldSerialize = instance =>
                    {
                        if (instance is ElementIdModel eid) return eid.Id < 0;
                        if (instance is ElementModel em) return em.Id < 0;
                        if (instance is CategoryIdModel cid) return cid.Id < -1;
                        if (instance is ParameterIdModel pid) return pid.Id < -1;
                        return false;
                    };
                }

                return property;
            }
        }

        private bool IsElementSameAsModel(ElementModel incomingModel, object liveObject, Document doc)
        {
            // 1. Extract the live object into an ElementModel to compare translator-specific properties
            //    and compare parameters under one ThreadStatic warning-isolation scope.
            var savedWarnings = new List<string>(SerializationResultModel.CurrentThreadWarnings);
            try
            {
                SerializationResultModel.ClearWarnings();
                ElementModel? liveModel;
                if (liveObject is Autodesk.Revit.DB.Category liveCategory)
                {
                    liveModel = _dispatcher.Extract(liveCategory, doc, isTemplate: true) as ElementModel;
                }
                else if (liveObject is Autodesk.Revit.DB.View liveView)
                {
                    liveModel = ViewTranslator.ExtractLiveViewModel(liveView, doc, _identityService, incomingModel.IsTemplate);
                }
                else if (liveObject is Element liveElem)
                {
                    liveModel = _dispatcher.Extract(liveElem, isTemplate: true) as ElementModel;
                }
                else
                {
                    return false;
                }

                if (liveModel == null) return false;

                // Clone both models to avoid modifying the original structures
                var incomingClone = (ElementModel)incomingModel.Clone();
                var liveClone = (ElementModel)liveModel.Clone();

                // Clear metadata/ignored fields on both clones
                ClearMetadataForComparison(incomingClone);
                ClearMetadataForComparison(liveClone);

                // Compare JSON representations of the non-parameter properties
                var settings = new JsonSerializerSettings
                {
                    ContractResolver = new IgnoreIdContractResolver(),
                    Formatting = Formatting.None
                };
                string json1 = JsonConvert.SerializeObject(incomingClone, settings);
                string json2 = JsonConvert.SerializeObject(liveClone, settings);

                if (json1 != json2)
                {
                    return false;
                }

                // 2. Compare parameters (Categories do not carry Revit Element parameters)
                if (liveObject is Element liveElement && incomingModel.Parameters != null)
                {
                    foreach (var paramModel in incomingModel.Parameters)
                    {
                        ParameterIdModel? pid = paramModel.ParameterId;
                        if (pid == null ||
                            (string.IsNullOrEmpty(pid.Name) &&
                             string.IsNullOrEmpty(pid.BuiltInParameterName) &&
                             string.IsNullOrEmpty(pid.SharedGuid)))
                        {
                            continue;
                        }
                        if (paramModel.IsReadOnly) continue;

                        Parameter? p = ParameterEngine.FindParameter(liveElement, pid, doc, IdentityMatchMode.CrossDocument, logWarnings: false);
                        if (p == null)
                        {
                            // Check if incoming parameter specifies a non-empty target value
                            bool hasTargetValue = (paramModel.Value != null) ||
                                                 (paramModel.ValueElemId != null &&
                                                  (!string.IsNullOrEmpty(paramModel.ValueElemId.Name) ||
                                                   !string.IsNullOrEmpty(paramModel.ValueElemId.UniqueId) ||
                                                   paramModel.ValueElemId.Id != 0));
                            if (hasTargetValue)
                            {
                                return false;
                            }
                            continue;
                        }

                        string srcStorage = p.StorageType.ToString();
                        string srcVal = Synthetic.RevitDOM.Operations.Diffing.PocoToRevitDiffEngine.GetParameterValueWithoutPrefix(p);

                        string tgtStorage = pid.StorageType ?? "String";
                        string tgtVal = Synthetic.RevitDOM.Operations.Diffing.PocoToRevitDiffEngine.GetJsonParameterValue(doc, paramModel, _identityService);

                        bool isSchemaMismatch = (srcStorage != tgtStorage);
                        bool hasConflict = (srcVal != tgtVal);

                        if (isSchemaMismatch || hasConflict)
                        {
                            return false;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Fallback to false if extraction/serialization errors out to be safe
                return false;
            }
            finally
            {
                SerializationResultModel.ClearWarnings();
                if (savedWarnings.Count > 0)
                {
                    SerializationResultModel.CurrentThreadWarnings.AddRange(savedWarnings);
                }
            }

            return true;
        }

        private void ClearMetadataForComparison(ElementModel model)
        {
            if (model == null) return;
            model.Parameters = null;
            model.Element = null;
            model.Document = null;
            model.DependencyOrigin = null;
        }

        private ElementId BindResultingElementToModel(object resultingElement, ElementModel elementModel, Document doc, List<string>? aliases, List<(ElementId PrimaryId, ElementModel Model)> modelsWithAliases)
        {
            ElementId primaryId = ElementId.InvalidElementId;
            bool isCategory = false;
            if (resultingElement is Element revitElement)
            {
                elementModel.Element = revitElement;
                elementModel.Document = doc;
                elementModel.ElementId = _identityService.ToModel(revitElement.Id, doc);
                primaryId = revitElement.Id;
            }
            else if (resultingElement is Autodesk.Revit.DB.Category revitCategory)
            {
                isCategory = true;
                CategoryIdModel catIdModel = _identityService.ToCategoryIdModel(revitCategory, doc, elementModel.IsTemplate);

                elementModel.Element = revitCategory;
                elementModel.Document = doc;
                elementModel.ElementId = new ElementIdModel
                {
                    Name = revitCategory.Name,
                    Class = "Autodesk.Revit.DB.Category",
                    Category = revitCategory.Name,
                    Id = catIdModel.Id,
                    IsTemplate = elementModel.IsTemplate
                };
                primaryId = revitCategory.Id;

                if (elementModel is CategoryModel categoryModel)
                {
                    categoryModel.CategoryId = catIdModel;
                }
            }
            else
            {
                throw new InvalidOperationException($"Resulting object '{resultingElement.GetType().Name}' is neither a Revit Element nor a Category.");
            }

            // Restore aliases list on the elementModel so it is not lost
            if (aliases != null)
            {
                elementModel.Aliases = aliases;
            }

            // Queue for alias processing if successful and aliases exist.
            // Categories are excluded from AliasSwapEngine and doc.Delete (ADR-0022).
            if (!isCategory && aliases != null && aliases.Count > 0 && primaryId != ElementId.InvalidElementId)
            {
                modelsWithAliases.Add((primaryId, elementModel));
            }

            return primaryId;
        }

        private static bool ShouldSkipNonPortableView(ViewModel viewModel, out string skipReason)
        {
            skipReason = string.Empty;
            if (viewModel.IsViewTemplate)
            {
                return false;
            }

            string? viewType = viewModel.ViewType?.Value;
            if (!string.IsNullOrWhiteSpace(viewType))
            {
                if (string.Equals(viewType, "DraftingView", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(viewType, "DrawingSheet", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(viewType, "Schedule", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(viewType, "Legend", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                skipReason = $"Skipped '{viewModel.Name}' ({viewType}): non-template physical Canvas Views and non-portable system views are excluded per ADR-0009.";
                return true;
            }

            string className = viewModel.Class ?? string.Empty;
            if (string.Equals(className, "Autodesk.Revit.DB.ViewDrafting", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(className, "ViewDrafting", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(className, "Autodesk.Revit.DB.ViewSheet", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(className, "ViewSheet", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(className, "Autodesk.Revit.DB.ViewSchedule", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(className, "ViewSchedule", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            skipReason = $"Skipped '{viewModel.Name}' ({(string.IsNullOrWhiteSpace(className) ? "View" : className)}): non-template physical Canvas Views and non-portable system views are excluded per ADR-0009.";
            return true;
        }

        private static void QueueViewFamilyTypeForDefaultTemplatePostPass(
            ElementModel elementModel,
            SerializationResultModel result,
            List<(ElementTypeModel Model, SerializationResultModel Result)> queue)
        {
            if (elementModel is ElementTypeModel vftModel &&
                string.Equals(vftModel.Class, "Autodesk.Revit.DB.ViewFamilyType", StringComparison.Ordinal) &&
                vftModel.Element is ViewFamilyType)
            {
                queue.Add((vftModel, result));
            }
        }

        private void ApplyViewFamilyTypeDefaultTemplatePostPass(
            List<(ElementTypeModel Model, SerializationResultModel Result)> vftEntries,
            Document doc,
            IFailuresPreprocessor effectivePreprocessor)
        {
            foreach (var (vftModel, result) in vftEntries)
            {
                if (!(vftModel.Element is ViewFamilyType vft) || !vft.IsValidObject)
                {
                    continue;
                }

                ParameterModel? defaultTemplateParam = vftModel.Parameters?
                    .FirstOrDefault(p => !p.IsReadOnly &&
                        (p.ParameterId?.Id == (long)BuiltInParameter.DEFAULT_VIEW_TEMPLATE ||
                         string.Equals(p.ParameterId?.BuiltInParameterName, nameof(BuiltInParameter.DEFAULT_VIEW_TEMPLATE), StringComparison.OrdinalIgnoreCase)));
                if (defaultTemplateParam == null)
                {
                    continue;
                }

                SerializationResultModel.ClearWarnings();
                try
                {
                    ElementIdModel? valModel = defaultTemplateParam.ValueElemId;
                    ElementId targetTemplateId;

                    if (valModel == null ||
                        string.IsNullOrEmpty(valModel.Name) ||
                        string.Equals(valModel.Name, "<None>", StringComparison.Ordinal) ||
                        string.Equals(valModel.Name, "<By Category>", StringComparison.Ordinal))
                    {
                        targetTemplateId = ElementId.InvalidElementId;
                    }
                    else
                    {
                        ViewType? expectedViewType = MapViewFamilyToViewType(vft.ViewFamily);
                        targetTemplateId = _identityService.ResolveViewTemplate(valModel, doc, expectedViewType);
                        if (targetTemplateId == ElementId.InvalidElementId)
                        {
                            SerializationResultModel.LogWarning(
                                $"Default ViewTemplate '{valModel.Name}' for ViewFamilyType '{vftModel.Name}' was missing or unresolved. Skipping default template assignment.");
                            continue;
                        }

                        if (!vft.IsValidDefaultTemplate(targetTemplateId))
                        {
                            SerializationResultModel.LogWarning(
                                $"Resolved ViewTemplate '{valModel.Name}' is not a valid default template for ViewFamilyType '{vftModel.Name}' ({vft.ViewFamily}). Skipping default template assignment.");
                            continue;
                        }
                    }

                    if (vft.DefaultTemplateId == targetTemplateId)
                    {
                        continue;
                    }

                    doc.ExecuteTransaction($"Bind Default Template for {vftModel.Name}", effectivePreprocessor, () =>
                    {
                        vft.DefaultTemplateId = targetTemplateId;
                    });

                    if (string.Equals(result.Action, "Unchanged", StringComparison.Ordinal))
                    {
                        result.Action = "Updated";
                        result.Message = "Updated default view template.";
                    }
                }
                catch (Exception ex)
                {
                    SerializationResultModel.LogWarning(
                        $"Failed to bind Default ViewTemplate for ViewFamilyType '{vftModel.Name}': {ex.Message}");
                }
                finally
                {
                    if (SerializationResultModel.CurrentThreadWarnings.Count > 0)
                    {
                        result.Warnings.AddRange(SerializationResultModel.CurrentThreadWarnings);
                        SerializationResultModel.ClearWarnings();
                    }
                }
            }
        }

        private static ViewType? MapViewFamilyToViewType(ViewFamily viewFamily)
        {
            switch (viewFamily)
            {
                case ViewFamily.FloorPlan:
                    return ViewType.FloorPlan;
                case ViewFamily.CeilingPlan:
                    return ViewType.CeilingPlan;
                case ViewFamily.StructuralPlan:
                    return ViewType.EngineeringPlan;
                case ViewFamily.AreaPlan:
                    return ViewType.AreaPlan;
                case ViewFamily.ThreeDimensional:
                    return ViewType.ThreeD;
                case ViewFamily.Section:
                    return ViewType.Section;
                case ViewFamily.Elevation:
                    return ViewType.Elevation;
                case ViewFamily.Detail:
                    return ViewType.Detail;
                case ViewFamily.Drafting:
                    return ViewType.DraftingView;
                case ViewFamily.Schedule:
                    return ViewType.Schedule;
                case ViewFamily.Legend:
                    return ViewType.Legend;
                default:
                    return null;
            }
        }

        public ObjectModel? ExtractCategory(Autodesk.Revit.DB.Category category, Document doc, bool isTemplate)
        {
            if (category == null) throw new ArgumentNullException(nameof(category));
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            return _dispatcher.Extract(category, doc, isTemplate);
        }

        public IEnumerable<Element> GatherRootElements(
            Document doc,
            IReadOnlyCollection<string>? selectedGroupings = null,
            CancellationToken cancellationToken = default)
        {
            return StandardTypeRegistry.GatherRootElements(doc, selectedGroupings, cancellationToken);
        }

        #region Headless Pure JSON Operations

        /// <summary>
        /// Pure headless serialization forwarding to <see cref="PocoJsonSerializer.ToJson"/>.
        /// </summary>
        public static string ToJson(IEnumerable<ObjectModel> models) => PocoJsonSerializer.ToJson(models);

        /// <summary>
        /// Pure headless deserialization forwarding to <see cref="PocoJsonSerializer.FromJson"/>.
        /// </summary>
        public static IEnumerable<ElementModel> FromJson(string json) => PocoJsonSerializer.FromJson(json);

        #endregion
    }
}

