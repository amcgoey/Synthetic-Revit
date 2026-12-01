using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.Features.StandardsManagement.Adapters
{
    /// <summary>
    /// Concrete Revit adapter implementing <see cref="IStandardsManagementAdapter"/>.
    /// Isolates open-document enumeration, active-document settings/path resolution, and BIM standards extraction.
    /// </summary>
    public sealed class RevitStandardsManagementAdapter : IStandardsManagementAdapter
    {
        private readonly UIApplication? _uiapp;
        private readonly Document? _activeDocOverride;
        private readonly IStandardSerializationEngine _serializationEngine;
        private readonly IStandardsExtractionOrchestrator _orchestrator;
        private readonly IStandardsExecutionPipeline _pipeline;

        /// <summary>
        /// Initializes a new instance of the <see cref="RevitStandardsManagementAdapter"/> class.
        /// </summary>
        public RevitStandardsManagementAdapter(
            UIApplication? uiapp,
            Document? activeDoc = null,
            IStandardSerializationEngine? serializationEngine = null,
            IStandardsExtractionOrchestrator? orchestrator = null,
            IStandardsExecutionPipeline? pipeline = null)
        {
            _uiapp = uiapp;
            _activeDocOverride = activeDoc;
            _serializationEngine = serializationEngine ?? new StandardSerializationEngine();
            _orchestrator = orchestrator ?? new StandardsExtractionOrchestrator(new RevitIdentityService(), _serializationEngine);
            _pipeline = pipeline ?? new StandardsExecutionPipeline(
                _serializationEngine,
                new NoOpStandardsExportService(),
                new RevitFamilyEnforcer(_serializationEngine));
        }

        /// <summary>
        /// Captures the active Revit document context for UI initialization.
        /// </summary>
        public ActiveDocumentContext GetActiveDocumentContext()
        {
            return BuildActiveDocumentContext(ResolveActiveDocument());
        }

        /// <inheritdoc />
        public StandardsSessionSnapshot GetOpenDocuments(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Document? activeDoc = ResolveActiveDocument();
            List<Document> openDocs = ResolveOpenDocuments(activeDoc);

            var descriptors = new List<RevitDocumentDescriptor>(openDocs.Count);
            foreach (Document doc in openDocs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsValidDocument(doc)) continue;

                descriptors.Add(new RevitDocumentDescriptor
                {
                    DocumentKey = BuildDocumentKey(doc),
                    Title = SafeGetTitle(doc),
                    PathName = SafeGetPathName(doc),
                    IsFamilyDocument = SafeGetIsFamilyDocument(doc),
                    IsActive = activeDoc != null && ReferenceEquals(doc, activeDoc)
                });
            }

            return new StandardsSessionSnapshot
            {
                OpenDocuments = descriptors.AsReadOnly(),
                ActiveDocument = BuildActiveDocumentContext(activeDoc)
            };
        }

        /// <inheritdoc />
        public StandardsExtractionOutcome ExtractStandards(
            StandardsExtractionRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            cancellationToken.ThrowIfCancellationRequested();

            Document? activeDoc = ResolveActiveDocument();
            List<Document> openDocs = ResolveOpenDocuments(activeDoc);

            var docsByKey = new Dictionary<string, Document>(StringComparer.Ordinal);
            foreach (Document doc in openDocs)
            {
                if (!IsValidDocument(doc)) continue;
                string key = BuildDocumentKey(doc);
                if (!docsByKey.ContainsKey(key))
                {
                    docsByKey[key] = doc;
                }
            }

            var sources = new List<StandardsExtractedSource>();
            var warnings = new List<string>();
            int total = request.DocumentKeys.Count;

            for (int i = 0; i < total; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string docKey = request.DocumentKeys[i];

                if (!docsByKey.TryGetValue(docKey, out Document? doc) || !IsValidDocument(doc))
                {
                    warnings.Add($"Document '{docKey}' is no longer open and was skipped.");
                    continue;
                }

                string title = SafeGetTitle(doc);
                if (string.IsNullOrEmpty(title))
                {
                    title = "Linked Revit Model";
                }

                progress?.Report(new ProgressState
                {
                    TaskDescription = $"Extracting from: {title}",
                    CurrentItemName = title,
                    ProgressIndex = i + 1,
                    MaximumBounds = total
                });

                try
                {
                    List<ElementModel> elements = ExtractDocumentElements(
                        doc,
                        request.SelectedGroupings,
                        cancellationToken,
                        progress);

                    string pathName = SafeGetPathName(doc);
                    sources.Add(new StandardsExtractedSource
                    {
                        DocumentKey = docKey,
                        DisplayName = title,
                        SourcePath = string.IsNullOrEmpty(pathName) ? "ActiveDoc" : pathName,
                        Elements = elements.AsReadOnly()
                    });
                }
                catch (Exception ex) when (ex.GetType().Name == "InvalidObjectException")
                {
                    warnings.Add($"Document '{docKey}' is no longer open and was skipped.");
                }
            }

            return new StandardsExtractionOutcome
            {
                Sources = sources.AsReadOnly(),
                SkippedDocumentWarnings = warnings.AsReadOnly(),
                ActiveDocument = BuildActiveDocumentContext(activeDoc)
            };
        }

        /// <inheritdoc />
        public StandardsEditorCatalogSnapshot GetEditorCatalog(
            IReadOnlyCollection<string>? requestedReferenceClasses = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Document? activeDoc = ResolveActiveDocument();
            ActiveDocumentContext activeContext = BuildActiveDocumentContext(activeDoc);

            if (activeDoc == null || !IsValidDocument(activeDoc))
            {
                return new StandardsEditorCatalogSnapshot
                {
                    ActiveDocument = activeContext
                };
            }

            IReadOnlyList<string> materials = Synthetic.Platform.Revit.Select.AllMaterials(activeDoc)
                .Where(m => !string.IsNullOrEmpty(m.Name))
                .Select(m => m.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList()
                .AsReadOnly();

            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<string> fillPatterns = new FilteredElementCollector(activeDoc)
                .OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>()
                .Where(fp => !string.IsNullOrEmpty(fp.Name))
                .Select(fp => fp.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList()
                .AsReadOnly();

            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<string> linePatterns = new FilteredElementCollector(activeDoc)
                .OfClass(typeof(LinePatternElement))
                .Cast<LinePatternElement>()
                .Where(lp => !string.IsNullOrEmpty(lp.Name))
                .Select(lp => lp.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList()
                .AsReadOnly();

            cancellationToken.ThrowIfCancellationRequested();

            var defaultOverrides = new List<CategoryGraphicOverridesModel>();
            foreach (Category category in activeDoc.Settings.Categories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!category.IsVisibleInUI) continue;

                defaultOverrides.Add(CreateDefaultCategoryOverride(category, activeDoc));

                CategoryIdModel parentCategoryId = category.ToCategoryIdModel(activeDoc, false);
                foreach (Category subCategory in category.SubCategories)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CategoryGraphicOverridesModel subOverride = CreateDefaultCategoryOverride(subCategory, activeDoc);
                    subOverride.ParentCategory = parentCategoryId;
                    defaultOverrides.Add(subOverride);
                }
            }

            var refNamesByClass = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            if (requestedReferenceClasses != null)
            {
                foreach (string className in requestedReferenceClasses)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(className) || refNamesByClass.ContainsKey(className))
                    {
                        continue;
                    }

                    if (string.Equals(className, "Autodesk.Revit.DB.Material", StringComparison.OrdinalIgnoreCase))
                    {
                        refNamesByClass[className] = materials;
                        continue;
                    }
                    if (string.Equals(className, "Autodesk.Revit.DB.FillPatternElement", StringComparison.OrdinalIgnoreCase))
                    {
                        refNamesByClass[className] = fillPatterns;
                        continue;
                    }
                    if (string.Equals(className, "Autodesk.Revit.DB.LinePatternElement", StringComparison.OrdinalIgnoreCase))
                    {
                        refNamesByClass[className] = linePatterns;
                        continue;
                    }

                    try
                    {
                        Type? elementType = typeof(Element).Assembly.GetType(className);
                        if (elementType != null && typeof(Element).IsAssignableFrom(elementType))
                        {
                            IReadOnlyList<string> names = new FilteredElementCollector(activeDoc)
                                .OfClass(elementType)
                                .ToElements()
                                .Where(e => !string.IsNullOrEmpty(e.Name))
                                .Select(e => e.Name)
                                .Distinct(StringComparer.Ordinal)
                                .OrderBy(n => n, StringComparer.Ordinal)
                                .ToList()
                                .AsReadOnly();
                            refNamesByClass[className] = names;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Failed to query reference class '{className}': {ex.Message}");
                    }
                }
            }

            return new StandardsEditorCatalogSnapshot
            {
                ActiveDocument = activeContext,
                AvailableMaterials = materials,
                AvailablePatterns = fillPatterns,
                AvailableLinePatterns = linePatterns,
                DefaultCategoryOverrides = defaultOverrides.AsReadOnly(),
                ElementReferenceNamesByClass = refNamesByClass
            };
        }

        /// <inheritdoc />
        public StandardsDiffOutcome AnalyzeDiff(
            IReadOnlyList<ObjectModel> models,
            CancellationToken cancellationToken = default)
        {
            if (models == null) throw new ArgumentNullException(nameof(models));
            cancellationToken.ThrowIfCancellationRequested();

            Document? activeDoc = ResolveActiveDocument();
            ActiveDocumentContext activeContext = BuildActiveDocumentContext(activeDoc);

            if (activeDoc == null || !IsValidDocument(activeDoc) || models.Count == 0)
            {
                return new StandardsDiffOutcome
                {
                    ActiveDocument = activeContext
                };
            }

            List<DuplicateClusterModel> clusters = _serializationEngine
                .Analyze(models, activeDoc, cancellationToken: cancellationToken)
                .ToList();

            return new StandardsDiffOutcome
            {
                Clusters = clusters.AsReadOnly(),
                ActiveDocument = activeContext
            };
        }

        /// <inheritdoc />
        public StandardsExecutionResult ExecuteStandardsPlan(
            StandardsExecutionRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ProgressState>? progress = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            cancellationToken.ThrowIfCancellationRequested();

            Document? activeDoc = ResolveActiveDocument();
            if (activeDoc == null || !IsValidDocument(activeDoc))
            {
                throw new InvalidOperationException("No active Revit document is available.");
            }

            var phase1Options = new StandardsExecutionOptions
            {
                ProcessFamilies = request.Options.ProcessFamilies,
                CategoryFilter = request.Options.CategoryFilter,
                PurgeUnusedStyleTypes = request.Options.PurgeUnusedStyleTypes,
                StandardsFilePath = string.Empty,
                WriteRevitDatabase = request.Options.WriteRevitDatabase,
                SaveLocalFiles = false,
                UseTransactionGroup = request.Options.UseTransactionGroup,
                ProtectedPaths = new List<string>()
            };

            StandardsExecutionResult result = _pipeline.Execute(
                activeDoc,
                request.Items,
                phase1Options,
                progress,
                cancellationToken);

            result.ActiveDocument = BuildActiveDocumentContext(activeDoc);
            return result;
        }

        private sealed class NoOpStandardsExportService : IStandardsExportService
        {
            public List<SerializationResultModel> Export(
                List<ViewModels.QueueItemModel> fileItems,
                string? targetPath,
                List<SerializationResultModel> dbResults,
                HashSet<string> protectedPaths,
                out string? finalPathUsed)
            {
                finalPathUsed = null;
                return new List<SerializationResultModel>();
            }
        }

        private static CategoryGraphicOverridesModel CreateDefaultCategoryOverride(Category category, Document doc)
        {
            var catOverride = new CategoryGraphicOverridesModel
            {
                Category = category.ToCategoryIdModel(doc, false),
                IsHidden = false,
                GraphicOverride = new OverrideGraphicSettingsModel
                {
                    IsModified = false,
                    SurfaceBackgroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    SurfaceForegroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    ProjectionLinePatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement", Category = "" },
                    CutBackgroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    CutForegroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    CutLinePatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement", Category = "" }
                }
            };
            if (category.Parent != null)
            {
                catOverride.ParentCategory = category.Parent.ToCategoryIdModel(doc, false);
            }
            return catOverride;
        }

        internal static string BuildDocumentKey(Document doc)
        {
            string creationGuid = string.Empty;
            try
            {
                Guid guid = SafeGetCreationGuid(doc);
                if (guid != Guid.Empty)
                {
                    creationGuid = guid.ToString("N");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read document CreationGUID: {ex.Message}");
            }

            if (string.IsNullOrEmpty(creationGuid))
            {
                creationGuid = RuntimeHelpers.GetHashCode(doc).ToString("X8");
            }

            string pathName = SafeGetPathName(doc);
            string normalizedPath = string.IsNullOrEmpty(pathName) ? string.Empty : Path.GetFullPath(pathName);
            string title = SafeGetTitle(doc);

            return $"{creationGuid}|{normalizedPath}|{title}";
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Guid SafeGetCreationGuid(Document doc)
        {
#if REVIT2023
            return Guid.Empty;
#else
            return doc.CreationGUID;
#endif
        }

        private List<ElementModel> ExtractDocumentElements(
            Document doc,
            IReadOnlyList<string>? selectedGroupings,
            CancellationToken cancellationToken,
            IProgress<ProgressState>? progress)
        {
            var list = new List<ElementModel>();

            if (selectedGroupings == null || selectedGroupings.Contains("Categories"))
            {
                foreach (Category cat in doc.Settings.Categories)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        ObjectModel? model = _serializationEngine.ExtractCategory(cat, doc, false);
                        if (model is CategoryModel categoryModel)
                        {
                            list.Add(categoryModel);
                        }
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Skipping non-extractable category '{cat?.Name}': {ex.Message}");
                    }
                }
            }

            IEnumerable<Element> rootElements = _serializationEngine.GatherRootElements(
                doc,
                selectedGroupings?.ToList(),
                cancellationToken);

            IProgress<string>? stringProgress = progress == null
                ? null
                : new Progress<string>(msg => progress.Report(new ProgressState { TaskDescription = msg }));

            List<ObjectModel> extractedPocos = _orchestrator.Extract(doc, rootElements, stringProgress, false);

            foreach (ObjectModel poco in extractedPocos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (poco is ElementModel elementModel)
                {
                    var representation = (ElementModel)elementModel.Clone();
                    representation.Element = null;
                    representation.Document = null;
                    list.Add(representation);
                }
            }

            return list;
        }

        private Document? ResolveActiveDocument()
        {
            if (_activeDocOverride != null && IsValidDocument(_activeDocOverride))
            {
                return _activeDocOverride;
            }

            try
            {
                return _uiapp?.ActiveUIDocument?.Document;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to resolve active UIDocument: {ex.Message}");
                return null;
            }
        }

        private List<Document> ResolveOpenDocuments(Document? activeDoc)
        {
            var docs = new List<Document>();

            try
            {
                if (_uiapp?.Application?.Documents != null)
                {
                    foreach (Document doc in _uiapp.Application.Documents)
                    {
                        if (IsValidDocument(doc))
                        {
                            docs.Add(doc);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to enumerate open Revit documents: {ex.Message}");
            }

            if (docs.Count == 0 && activeDoc != null && IsValidDocument(activeDoc))
            {
                docs.Add(activeDoc);
            }

            return docs;
        }

        private ActiveDocumentContext BuildActiveDocumentContext(Document? activeDoc)
        {
            string fallbackDirectory = GetRevitLocalFileSaveLocation(activeDoc);

            if (activeDoc == null || !IsValidDocument(activeDoc))
            {
                return new ActiveDocumentContext
                {
                    HasActiveDocument = false,
                    DefaultSaveFilePath = Path.Combine(fallbackDirectory, "Project Standards.json"),
                    ProtectedPaths = GetProtectedPaths(null)
                };
            }

            StandardsSettings? settings = null;
            try
            {
                settings = SettingsManager.Get<StandardsSettings>(activeDoc);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read project StandardsSettings: {ex.Message}");
            }

            string title = SafeGetTitle(activeDoc);
            bool isModelInCloud = false;
            bool isWorkshared = false;
            string? centralModelPathString = null;
            string localPathName = SafeGetPathName(activeDoc);

            try
            {
                isModelInCloud = SafeGetIsModelInCloud(activeDoc);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read IsModelInCloud: {ex.Message}");
            }

            try
            {
                isWorkshared = SafeGetIsWorkshared(activeDoc);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read IsWorkshared: {ex.Message}");
            }

            if (isWorkshared)
            {
                try
                {
                    centralModelPathString = SafeGetCentralModelPath(activeDoc);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read central model path: {ex.Message}");
                }
            }

            string defaultSavePath = PathResolutionUtility.GetDefaultSavePath(
                title,
                isModelInCloud,
                isWorkshared,
                centralModelPathString,
                localPathName,
                fallbackDirectory);

            return new ActiveDocumentContext
            {
                DocumentKey = BuildDocumentKey(activeDoc),
                StandardsSettings = settings,
                ProtectedPaths = GetProtectedPaths(settings),
                DefaultSaveFilePath = defaultSavePath,
                HasActiveDocument = true
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SafeGetIsModelInCloud(Document activeDoc)
        {
            return activeDoc.IsModelInCloud;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SafeGetIsWorkshared(Document activeDoc)
        {
            return activeDoc.IsWorkshared;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string? SafeGetCentralModelPath(Document activeDoc)
        {
            ModelPath? centralModelPath = activeDoc.GetWorksharingCentralModelPath();
            return centralModelPath != null
                ? ModelPathUtils.ConvertModelPathToUserVisiblePath(centralModelPath)
                : null;
        }

        private string GetRevitLocalFileSaveLocation(Document? activeDoc)
        {
            string? fallbackPath = null;
            try
            {
                object? appObj = (object?)_uiapp?.Application ?? activeDoc?.Application;
                fallbackPath = appObj?.GetType().GetProperty("DefaultUserFilePath")?.GetValue(appObj) as string;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read DefaultUserFilePath: {ex.Message}");
            }

            if (string.IsNullOrEmpty(fallbackPath) || !Directory.Exists(fallbackPath))
            {
                fallbackPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }

            return fallbackPath!;
        }

        private static IReadOnlyList<string> GetProtectedPaths(StandardsSettings? projectSettings)
        {
            var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(projectSettings?.StandardsFilePath))
            {
                protectedPaths.Add(Path.GetFullPath(projectSettings!.StandardsFilePath));
            }

            try
            {
                Config? appConfig = Config.ReadAppConfig();
                if (appConfig != null && appConfig.Contains(StandardsSettings.Name))
                {
                    var appSettings = appConfig.GetSettings<StandardsSettings>(StandardsSettings.Name);
                    if (appSettings != null && !string.IsNullOrEmpty(appSettings.StandardsFilePath))
                    {
                        protectedPaths.Add(Path.GetFullPath(appSettings.StandardsFilePath));
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read app config protected paths: {ex.Message}");
            }

            try
            {
                string defaultPath = Path.Combine(Config.addinPath, "SyntheticSettings.json");
                if (File.Exists(defaultPath))
                {
                    Config? defaultConfig = Config.ReadFromFile(defaultPath);
                    if (defaultConfig != null && defaultConfig.Contains(StandardsSettings.Name))
                    {
                        var appSettings = defaultConfig.GetSettings<StandardsSettings>(StandardsSettings.Name);
                        if (appSettings != null && !string.IsNullOrEmpty(appSettings.StandardsFilePath))
                        {
                            protectedPaths.Add(Path.GetFullPath(appSettings.StandardsFilePath));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read default settings protected paths: {ex.Message}");
            }

            return protectedPaths.ToList().AsReadOnly();
        }

        private static bool IsValidDocument(Document? doc)
        {
            return doc != null;
        }

        private static string SafeGetTitle(Document doc)
        {
            try
            {
                return doc.Title ?? string.Empty;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read document Title: {ex.Message}");
                return string.Empty;
            }
        }

        private static string SafeGetPathName(Document doc)
        {
            try
            {
                return doc.PathName ?? string.Empty;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read document PathName: {ex.Message}");
                return string.Empty;
            }
        }

        private static bool SafeGetIsFamilyDocument(Document doc)
        {
            try
            {
                return doc.IsFamilyDocument;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to read document IsFamilyDocument: {ex.Message}");
                return false;
            }
        }
    }
}
