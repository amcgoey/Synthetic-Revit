using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevitView = Autodesk.Revit.DB.View;

using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;

namespace Synthetic.RevitDOM.Operations
{
    /// <summary>
    /// Decoupled utility class for deep-scanning a Revit Document and replacing references 
    /// of an aliased (merged) element ID with a target standard element ID.
    /// </summary>
    public static class AliasSwapEngine
    {
        private readonly struct PatternChecker
        {
            public PatternChecker(
                string name,
                Func<OverrideGraphicSettings, ElementId> getPattern,
                Action<OverrideGraphicSettings, ElementId> setPattern)
            {
                Name = name;
                GetPattern = getPattern;
                SetPattern = setPattern;
            }

            public string Name { get; }
            public Func<OverrideGraphicSettings, ElementId> GetPattern { get; }
            public Action<OverrideGraphicSettings, ElementId> SetPattern { get; }
        }

        private static readonly PatternChecker[] PatternCheckers =
            new PatternChecker[]
            {
                new PatternChecker("ProjectionLinePatternId", s => s.ProjectionLinePatternId, (s, id) => s.SetProjectionLinePatternId(id)),
                new PatternChecker("CutLinePatternId", s => s.CutLinePatternId, (s, id) => s.SetCutLinePatternId(id)),
                new PatternChecker("SurfaceForegroundPatternId", s => s.SurfaceForegroundPatternId, (s, id) => s.SetSurfaceForegroundPatternId(id)),
                new PatternChecker("SurfaceBackgroundPatternId", s => s.SurfaceBackgroundPatternId, (s, id) => s.SetSurfaceBackgroundPatternId(id)),
                new PatternChecker("CutForegroundPatternId", s => s.CutForegroundPatternId, (s, id) => s.SetCutForegroundPatternId(id)),
                new PatternChecker("CutBackgroundPatternId", s => s.CutBackgroundPatternId, (s, id) => s.SetCutBackgroundPatternId(id))
            };

        /// <summary>
        /// Swaps references from an old element ID to a new element ID across parameters, category styles, compound structures, and view overrides.
        /// Must be called within an active caller-owned transaction (<see cref="Document.IsModifiable"/> must be <c>true</c>).
        /// </summary>
        /// <param name="doc">The Revit document.</param>
        /// <param name="oldId">The old element ID (alias to replace).</param>
        /// <param name="newId">The new element ID (standard to use).</param>
        /// <param name="detailLevel">Controls whether itemized <see cref="RedirectionItemStatus.Swapped"/> audit entries are recorded.</param>
        /// <param name="maxItems">Maximum number of <see cref="RedirectionItemStatus.Swapped"/> audit entries retained when <paramref name="detailLevel"/> is <see cref="RedirectionDetailLevel.Itemized"/>.</param>
        /// <returns>A <see cref="RedirectionResultModel"/> capturing count metrics, phase timings, and telemetry logs.</returns>
        public static RedirectionResultModel SwapElementReferences(
            Document doc,
            ElementId oldId,
            ElementId newId,
            RedirectionDetailLevel detailLevel = RedirectionDetailLevel.SummaryOnly,
            int maxItems = RedirectionResultModel.DefaultMaxItems)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (oldId == null) throw new ArgumentNullException(nameof(oldId));
            if (newId == null) throw new ArgumentNullException(nameof(newId));
            if (maxItems < 0) throw new ArgumentOutOfRangeException(nameof(maxItems), "maxItems must be non-negative.");

            var map = new Dictionary<ElementId, ElementId> { { oldId, newId } };
            return SwapElementReferences(doc, map, detailLevel, maxItems);
        }

        /// <summary>
        /// Swaps references for a batch of element IDs across parameters, category styles, compound structures, and view overrides in a single pass.
        /// Must be called within an active caller-owned transaction (<see cref="Document.IsModifiable"/> must be <c>true</c>).
        /// </summary>
        /// <param name="doc">The Revit document.</param>
        /// <param name="oldIdToNewIdMap">Dictionary mapping old element IDs (aliases) to new element IDs (standards).</param>
        /// <param name="detailLevel">Controls whether itemized <see cref="RedirectionItemStatus.Swapped"/> audit entries are recorded.</param>
        /// <param name="maxItems">Maximum number of <see cref="RedirectionItemStatus.Swapped"/> audit entries retained when <paramref name="detailLevel"/> is <see cref="RedirectionDetailLevel.Itemized"/>.</param>
        /// <returns>A <see cref="RedirectionResultModel"/> capturing count metrics, phase timings, and telemetry logs.</returns>
        public static RedirectionResultModel SwapElementReferences(
            Document doc,
            IDictionary<ElementId, ElementId> oldIdToNewIdMap,
            RedirectionDetailLevel detailLevel = RedirectionDetailLevel.SummaryOnly,
            int maxItems = RedirectionResultModel.DefaultMaxItems)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (oldIdToNewIdMap == null) throw new ArgumentNullException(nameof(oldIdToNewIdMap));
            if (maxItems < 0) throw new ArgumentOutOfRangeException(nameof(maxItems), "maxItems must be non-negative.");
            if (!doc.IsModifiable)
            {
                throw new InvalidOperationException("AliasSwapEngine.SwapElementReferences must be called within an active modifiable transaction.");
            }

            RedirectionResultModel result = new RedirectionResultModel();
            if (oldIdToNewIdMap.Count == 0) return result;

            List<Category> allCats = GetAllCategories(doc);
            ExecuteSwapPhases(doc, oldIdToNewIdMap, allCats, result, detailLevel, maxItems);

            return result;
        }

        /// <summary>
        /// Executes all 4 outer collection passes covering the 6 redirection phases across elements,
        /// category styles, compound structures, and view graphic overrides for the redirection dictionary.
        /// </summary>
        private static void ExecuteSwapPhases(
            Document doc,
            IDictionary<ElementId, ElementId> oldIdToNewIdMap,
            List<Category> allCats,
            RedirectionResultModel result,
            RedirectionDetailLevel detailLevel,
            int maxItems)
        {
            long totalStart = Stopwatch.GetTimestamp();
            long[] phaseTicks = new long[6];
            int viewCategorySwappedCount = 0;
            int viewFilterAndElementSwappedCount = 0;

            try
            {
                // 1a. Remap Group and AssemblyInstance element types (InstanceAndTypeRemapping)
                long phaseStart = Stopwatch.GetTimestamp();
                try
                {
                    var groups = new FilteredElementCollector(doc)
                        .OfClass(typeof(Group))
                        .Cast<Group>();

                    bool groupsChanged = false;
                    foreach (Group group in groups)
                    {
                        if (group == null || !group.IsValidObject) continue;
                        ElementId groupTypeId = group.GetTypeId();
                        if (groupTypeId != null && oldIdToNewIdMap.TryGetValue(groupTypeId, out ElementId targetId))
                        {
                            GroupType? targetGroupType = doc.GetElement(targetId) as GroupType;
                            if (targetGroupType != null)
                            {
                                string targetElemId = FormatId(group.Id);
                                string targetCategory = GetCategoryName(group);
                                string oldIdStr = FormatId(groupTypeId);
                                string newIdStr = FormatId(targetId);

                                try
                                {
                                    group.GroupType = targetGroupType;
                                    result.InstancesCount++;
                                    groupsChanged = true;

                                    if (detailLevel == RedirectionDetailLevel.Itemized)
                                    {
                                        result.RecordAuditItem(CreateAuditItem(
                                            targetElemId,
                                            targetCategory,
                                            "GroupType",
                                            oldIdStr,
                                            newIdStr,
                                            RedirectionPhase.InstanceAndTypeRemapping,
                                            RedirectionItemStatus.Swapped,
                                            $"Remapped GroupType from {oldIdStr} to {newIdStr}."), detailLevel, maxItems);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    string warning = $"Error setting GroupType for group {targetElemId}: {ex.Message}";
                                    result.Warnings.Add(warning);
                                    result.RecordAuditItem(CreateAuditItem(
                                        targetElemId,
                                        targetCategory,
                                        "GroupType",
                                        oldIdStr,
                                        newIdStr,
                                        RedirectionPhase.InstanceAndTypeRemapping,
                                        RedirectionItemStatus.Warning,
                                        warning), detailLevel, maxItems);
                                }
                            }
                        }
                    }

                    if (groupsChanged)
                    {
                        doc.Regenerate();
                    }
                }
                catch (Exception ex)
                {
                    string err = $"Error remapping groups: {ex.Message}";
                    result.Errors.Add(err);
                    result.RecordAuditItem(CreateAuditItem(
                        string.Empty,
                        string.Empty,
                        "Groups",
                        string.Empty,
                        string.Empty,
                        RedirectionPhase.InstanceAndTypeRemapping,
                        RedirectionItemStatus.Failed,
                        err), detailLevel, maxItems);
                }

                try
                {
                    var assemblies = new FilteredElementCollector(doc)
                        .OfClass(typeof(AssemblyInstance))
                        .Cast<AssemblyInstance>();

                    bool assembliesChanged = false;
                    foreach (AssemblyInstance assembly in assemblies)
                    {
                        if (assembly == null || !assembly.IsValidObject) continue;
                        ElementId asmTypeId = assembly.GetTypeId();
                        if (asmTypeId != null && oldIdToNewIdMap.TryGetValue(asmTypeId, out ElementId targetId))
                        {
                            AssemblyType? targetAssemblyType = doc.GetElement(targetId) as AssemblyType;
                            if (targetAssemblyType != null)
                            {
                                string targetElemId = FormatId(assembly.Id);
                                string targetCategory = GetCategoryName(assembly);
                                string oldIdStr = FormatId(asmTypeId);
                                string newIdStr = FormatId(targetId);

                                try
                                {
                                    assembly.ChangeTypeId(targetId);
                                    result.InstancesCount++;
                                    assembliesChanged = true;

                                    if (detailLevel == RedirectionDetailLevel.Itemized)
                                    {
                                        result.RecordAuditItem(CreateAuditItem(
                                            targetElemId,
                                            targetCategory,
                                            "AssemblyType",
                                            oldIdStr,
                                            newIdStr,
                                            RedirectionPhase.InstanceAndTypeRemapping,
                                            RedirectionItemStatus.Swapped,
                                            $"Remapped AssemblyType from {oldIdStr} to {newIdStr}."), detailLevel, maxItems);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    string warning = $"Error changing type for assembly instance {targetElemId}: {ex.Message}";
                                    result.Warnings.Add(warning);
                                    result.RecordAuditItem(CreateAuditItem(
                                        targetElemId,
                                        targetCategory,
                                        "AssemblyType",
                                        oldIdStr,
                                        newIdStr,
                                        RedirectionPhase.InstanceAndTypeRemapping,
                                        RedirectionItemStatus.Warning,
                                        warning), detailLevel, maxItems);
                                }
                            }
                        }
                    }

                    if (assembliesChanged)
                    {
                        doc.Regenerate();
                    }
                }
                catch (Exception ex)
                {
                    string err = $"Error remapping assemblies: {ex.Message}";
                    result.Errors.Add(err);
                    result.RecordAuditItem(CreateAuditItem(
                        string.Empty,
                        string.Empty,
                        "Assemblies",
                        string.Empty,
                        string.Empty,
                        RedirectionPhase.InstanceAndTypeRemapping,
                        RedirectionItemStatus.Failed,
                        err), detailLevel, maxItems);
                }

                // 1b. Swap FamilyInstance symbols (InstanceAndTypeRemapping) and ElementId parameters of all elements (Parameters + ChangeTypeId)
                try
                {
                    var familyInstances = new FilteredElementCollector(doc)
                        .OfClass(typeof(FamilyInstance))
                        .Cast<FamilyInstance>()
                        .Where(fi => fi != null && fi.IsValidObject)
                        .ToList();

                    var activatedSymbols = new HashSet<ElementId>();

                    foreach (FamilyInstance fi in familyInstances)
                    {
                        // Skip family instances inside a group to prevent group definition corruption
                        if (fi.GroupId != null && fi.GroupId != ElementId.InvalidElementId) continue;

                        ElementId currentTypeId = fi.GetTypeId();
                        if (currentTypeId != null && oldIdToNewIdMap.TryGetValue(currentTypeId, out ElementId targetId))
                        {
                            FamilySymbol? targetSymbol = doc.GetElement(targetId) as FamilySymbol;
                            if (targetSymbol != null)
                            {
                                string targetElemId = FormatId(fi.Id);
                                string targetCategory = GetCategoryName(fi);
                                string oldIdStr = FormatId(currentTypeId);
                                string newIdStr = FormatId(targetId);

                                try
                                {
                                    if (!targetSymbol.IsActive && !activatedSymbols.Contains(targetSymbol.Id))
                                    {
                                        targetSymbol.Activate();
                                        doc.Regenerate();
                                        activatedSymbols.Add(targetSymbol.Id);
                                    }

                                    fi.Symbol = targetSymbol;
                                    result.InstancesCount++;

                                    if (detailLevel == RedirectionDetailLevel.Itemized)
                                    {
                                        result.RecordAuditItem(CreateAuditItem(
                                            targetElemId,
                                            targetCategory,
                                            "FamilySymbol",
                                            oldIdStr,
                                            newIdStr,
                                            RedirectionPhase.InstanceAndTypeRemapping,
                                            RedirectionItemStatus.Swapped,
                                            $"Remapped FamilySymbol from {oldIdStr} to {newIdStr}."), detailLevel, maxItems);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    string warning = $"Error remapping FamilyInstance {targetElemId} symbol: {ex.Message}";
                                    result.Warnings.Add(warning);
                                    result.RecordAuditItem(CreateAuditItem(
                                        targetElemId,
                                        targetCategory,
                                        "FamilySymbol",
                                        oldIdStr,
                                        newIdStr,
                                        RedirectionPhase.InstanceAndTypeRemapping,
                                        RedirectionItemStatus.Warning,
                                        warning), detailLevel, maxItems);
                                }
                            }
                        }
                    }

                    AddPhaseElapsed(phaseTicks, RedirectionPhase.InstanceAndTypeRemapping, phaseStart);

                    // Swap in all writeable ElementId parameters of all elements (instances and types) in a single outer collector pass
                    long elemPassStart = Stopwatch.GetTimestamp();
                    var instances = new FilteredElementCollector(doc)
                        .WhereElementIsNotElementType()
                        .ToElements();
                    var types = new FilteredElementCollector(doc)
                        .WhereElementIsElementType()
                        .ToElements();

                    var allElements = instances.Concat(types).ToList();
                    AddPhaseElapsed(phaseTicks, RedirectionPhase.Parameters, elemPassStart);

                    foreach (Element elem in allElements)
                    {
                        if (elem == null || !elem.IsValidObject) continue;

                        // Skip internal C++ unmanaged elements or elements without valid categories
                        Category? elemCategory;
                        try
                        {
                            elemCategory = elem.Category;
                            if (elemCategory == null) continue;
                        }
                        catch
                        {
                            continue;
                        }

                        // Skip Group instances, Group types, Assemblies, and member elements inside a group to avoid corrupting group definition consistency
                        if (elem is Group || elem is GroupType || elem is AssemblyInstance || elem is AssemblyType) continue;
                        try
                        {
                            if (elem.GroupId != null && elem.GroupId != ElementId.InvalidElementId) continue;
                        }
                        catch
                        {
                            continue;
                        }

                        try
                        {
                            ElementId catId = elemCategory.Id;
                            if (catId == BuiltInIdHelper.ToElementId(BuiltInCategory.OST_IOSModelGroups) ||
                                catId == BuiltInIdHelper.ToElementId(BuiltInCategory.OST_IOSDetailGroups))
                            {
                                continue;
                            }
                        }
                        catch
                        {
                            continue;
                        }

                        string elemIdStr = FormatId(elem.Id);
                        string elemCategoryName = elemCategory.Name ?? string.Empty;

                        long paramStart = Stopwatch.GetTimestamp();
                        ParameterSet? paramSet = null;
                        try
                        {
                            paramSet = elem.Parameters;
                        }
                        catch
                        {
                            AddPhaseElapsed(phaseTicks, RedirectionPhase.Parameters, paramStart);
                            continue;
                        }

                        if (paramSet != null)
                        {
                            foreach (Parameter param in paramSet)
                            {
                                try
                                {
                                    if (param == null || !param.HasValue || param.IsReadOnly || param.StorageType != StorageType.ElementId) continue;

                                    // Skip internal group management or type definition built-in parameters
                                    if (param.Definition is InternalDefinition internalDef)
                                    {
                                        BuiltInParameter bip = internalDef.BuiltInParameter;
                                        if (bip == BuiltInParameter.ELEM_TYPE_PARAM ||
                                            bip == BuiltInParameter.ELEM_CATEGORY_PARAM ||
                                            bip == BuiltInParameter.ELEM_FAMILY_PARAM ||
                                            bip == BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM)
                                        {
                                            continue;
                                        }
                                    }

                                    ElementId valId = param.AsElementId();
                                    if (valId != null && oldIdToNewIdMap.TryGetValue(valId, out ElementId targetId))
                                    {
                                        string paramName = param.Definition?.Name ?? "UnknownParameter";
                                        string oldIdStr = FormatId(valId);
                                        string newIdStr = FormatId(targetId);

                                        try
                                        {
                                            param.Set(targetId);
                                            result.ParametersCount++;

                                            if (detailLevel == RedirectionDetailLevel.Itemized)
                                            {
                                                result.RecordAuditItem(CreateAuditItem(
                                                    elemIdStr,
                                                    elemCategoryName,
                                                    $"Parameter:{paramName}",
                                                    oldIdStr,
                                                    newIdStr,
                                                    RedirectionPhase.Parameters,
                                                    RedirectionItemStatus.Swapped,
                                                    $"Swapped parameter '{paramName}' from {oldIdStr} to {newIdStr}."), detailLevel, maxItems);
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            string warning = $"Parameter set error on element {elemIdStr}: {ex.Message}";
                                            result.Warnings.Add(warning);
                                            result.RecordAuditItem(CreateAuditItem(
                                                elemIdStr,
                                                elemCategoryName,
                                                $"Parameter:{paramName}",
                                                oldIdStr,
                                                newIdStr,
                                                RedirectionPhase.Parameters,
                                                RedirectionItemStatus.Warning,
                                                warning), detailLevel, maxItems);
                                        }
                                    }
                                }
                                catch
                                {
                                    // Skip any unmanaged native C++ parameter read failures safely
                                    continue;
                                }
                            }
                        }
                        AddPhaseElapsed(phaseTicks, RedirectionPhase.Parameters, paramStart);

                        if (!(elem is ElementType))
                        {
                            long changeTypeStart = Stopwatch.GetTimestamp();
                            string oldTypeIdStr = string.Empty;
                            string newTypeIdStr = string.Empty;
                            try
                            {
                                ElementId typeId = elem.GetTypeId();
                                if (typeId != null && oldIdToNewIdMap.TryGetValue(typeId, out ElementId targetTypeId))
                                {
                                    oldTypeIdStr = FormatId(typeId);
                                    newTypeIdStr = FormatId(targetTypeId);
                                    if (elem.IsValidType(targetTypeId))
                                    {
                                        elem.ChangeTypeId(targetTypeId);
                                        result.InstancesCount++;

                                        if (detailLevel == RedirectionDetailLevel.Itemized)
                                        {
                                            result.RecordAuditItem(CreateAuditItem(
                                                elemIdStr,
                                                elemCategoryName,
                                                "ElementType",
                                                oldTypeIdStr,
                                                newTypeIdStr,
                                                RedirectionPhase.InstanceAndTypeRemapping,
                                                RedirectionItemStatus.Swapped,
                                                $"Changed element type from {oldTypeIdStr} to {newTypeIdStr}."), detailLevel, maxItems);
                                        }
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                string warning = $"ChangeTypeId error on element {elemIdStr}: {ex.Message}";
                                result.Warnings.Add(warning);
                                result.RecordAuditItem(CreateAuditItem(
                                    elemIdStr,
                                    elemCategoryName,
                                    "ElementType",
                                    oldTypeIdStr,
                                    newTypeIdStr,
                                    RedirectionPhase.InstanceAndTypeRemapping,
                                    RedirectionItemStatus.Warning,
                                    warning), detailLevel, maxItems);
                            }
                            finally
                            {
                                AddPhaseElapsed(phaseTicks, RedirectionPhase.InstanceAndTypeRemapping, changeTypeStart);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    string err = $"Error swapping parameters or family instances: {ex.Message}";
                    result.Errors.Add(err);
                    result.RecordAuditItem(CreateAuditItem(
                        string.Empty,
                        string.Empty,
                        "ElementsAndParameters",
                        string.Empty,
                        string.Empty,
                        RedirectionPhase.Parameters,
                        RedirectionItemStatus.Failed,
                        err), detailLevel, maxItems);
                }

                // 2. Swap in Category default styles (Material, LinePatternId for cut/projection)
                long catStart = Stopwatch.GetTimestamp();
                try
                {
                    foreach (Category cat in allCats)
                    {
                        if (cat == null) continue;
                        string catName = cat.Name ?? "Unknown Category";
                        string catIdStr = FormatId(cat.Id);

                        // Swap Material reference
                        if (cat.Material != null && oldIdToNewIdMap.TryGetValue(cat.Material.Id, out ElementId newMatId))
                        {
                            string oldMatIdStr = FormatId(cat.Material.Id);
                            string newMatIdStr = FormatId(newMatId);
                            try
                            {
                                cat.Material = doc.GetElement(newMatId) as Material;
                                result.CategoryStylesCount++;

                                if (detailLevel == RedirectionDetailLevel.Itemized)
                                {
                                    result.RecordAuditItem(CreateAuditItem(
                                        catIdStr,
                                        catName,
                                        "Category.Material",
                                        oldMatIdStr,
                                        newMatIdStr,
                                        RedirectionPhase.CategoryDefaultStyles,
                                        RedirectionItemStatus.Swapped,
                                        $"Swapped category material on '{catName}' from {oldMatIdStr} to {newMatIdStr}."), detailLevel, maxItems);
                                }
                            }
                            catch (Exception ex)
                            {
                                string warning = $"Error setting category material on category '{catName}': {ex.Message}";
                                result.Warnings.Add(warning);
                                result.RecordAuditItem(CreateAuditItem(
                                    catIdStr,
                                    catName,
                                    "Category.Material",
                                    oldMatIdStr,
                                    newMatIdStr,
                                    RedirectionPhase.CategoryDefaultStyles,
                                    RedirectionItemStatus.Warning,
                                    warning), detailLevel, maxItems);
                            }
                        }

                        // Swap projection/cut LinePatternId references
                        string oldProjIdStr = string.Empty;
                        string newProjIdStr = string.Empty;
                        try
                        {
                            ElementId projPatternId = cat.GetLinePatternId(GraphicsStyleType.Projection);
                            if (projPatternId != null && oldIdToNewIdMap.TryGetValue(projPatternId, out ElementId newProjId))
                            {
                                oldProjIdStr = FormatId(projPatternId);
                                newProjIdStr = FormatId(newProjId);
                                cat.SetLinePatternId(newProjId, GraphicsStyleType.Projection);
                                result.CategoryStylesCount++;

                                if (detailLevel == RedirectionDetailLevel.Itemized)
                                {
                                    result.RecordAuditItem(CreateAuditItem(
                                        catIdStr,
                                        catName,
                                        "Category.LinePattern.Projection",
                                        oldProjIdStr,
                                        newProjIdStr,
                                        RedirectionPhase.CategoryDefaultStyles,
                                        RedirectionItemStatus.Swapped,
                                        $"Swapped projection line pattern on '{catName}' from {oldProjIdStr} to {newProjIdStr}."), detailLevel, maxItems);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            string warning = $"Error setting projection line pattern on category '{catName}': {ex.Message}";
                            result.Warnings.Add(warning);
                            result.RecordAuditItem(CreateAuditItem(
                                catIdStr,
                                catName,
                                "Category.LinePattern.Projection",
                                oldProjIdStr,
                                newProjIdStr,
                                RedirectionPhase.CategoryDefaultStyles,
                                RedirectionItemStatus.Warning,
                                warning), detailLevel, maxItems);
                        }

                        string oldCutIdStr = string.Empty;
                        string newCutIdStr = string.Empty;
                        try
                        {
                            ElementId cutPatternId = cat.GetLinePatternId(GraphicsStyleType.Cut);
                            if (cutPatternId != null && oldIdToNewIdMap.TryGetValue(cutPatternId, out ElementId newCutId))
                            {
                                oldCutIdStr = FormatId(cutPatternId);
                                newCutIdStr = FormatId(newCutId);
                                cat.SetLinePatternId(newCutId, GraphicsStyleType.Cut);
                                result.CategoryStylesCount++;

                                if (detailLevel == RedirectionDetailLevel.Itemized)
                                {
                                    result.RecordAuditItem(CreateAuditItem(
                                        catIdStr,
                                        catName,
                                        "Category.LinePattern.Cut",
                                        oldCutIdStr,
                                        newCutIdStr,
                                        RedirectionPhase.CategoryDefaultStyles,
                                        RedirectionItemStatus.Swapped,
                                        $"Swapped cut line pattern on '{catName}' from {oldCutIdStr} to {newCutIdStr}."), detailLevel, maxItems);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            string warning = $"Error setting cut line pattern on category '{catName}': {ex.Message}";
                            result.Warnings.Add(warning);
                            result.RecordAuditItem(CreateAuditItem(
                                catIdStr,
                                catName,
                                "Category.LinePattern.Cut",
                                oldCutIdStr,
                                newCutIdStr,
                                RedirectionPhase.CategoryDefaultStyles,
                                RedirectionItemStatus.Warning,
                                warning), detailLevel, maxItems);
                        }
                    }
                }
                catch (Exception ex)
                {
                    string err = $"Error swapping categories: {ex.Message}";
                    result.Errors.Add(err);
                    result.RecordAuditItem(CreateAuditItem(
                        string.Empty,
                        string.Empty,
                        "CategoryDefaultStyles",
                        string.Empty,
                        string.Empty,
                        RedirectionPhase.CategoryDefaultStyles,
                        RedirectionItemStatus.Failed,
                        err), detailLevel, maxItems);
                }
                finally
                {
                    AddPhaseElapsed(phaseTicks, RedirectionPhase.CategoryDefaultStyles, catStart);
                }

                // 3. Swap in Compound Structures (WallTypes, FloorTypes, RoofTypes, CeilingTypes)
                long csStart = Stopwatch.GetTimestamp();
                try
                {
                    var hostTypes = new FilteredElementCollector(doc)
                        .OfClass(typeof(HostObjAttributes))
                        .Cast<HostObjAttributes>()
                        .ToList();

                    foreach (HostObjAttributes hostType in hostTypes)
                    {
                        if (hostType == null || !hostType.IsValidObject) continue;

                        CompoundStructure? cs = hostType.GetCompoundStructure();
                        if (cs != null)
                        {
                            IList<CompoundStructureLayer> layers = cs.GetLayers();
                            int pendingLayerSwaps = 0;
                            List<RedirectionAuditItem>? stagedItems = null;
                            string hostTypeIdStr = FormatId(hostType.Id);
                            string hostTypeCategory = GetCategoryName(hostType);

                            try
                            {
                                for (int i = 0; i < layers.Count; i++)
                                {
                                    CompoundStructureLayer layer = layers[i];
                                    if (layer.MaterialId != null && oldIdToNewIdMap.TryGetValue(layer.MaterialId, out ElementId newMatId))
                                    {
                                        string oldMatIdStr = FormatId(layer.MaterialId);
                                        string newMatIdStr = FormatId(newMatId);
                                        layer.MaterialId = newMatId;
                                        pendingLayerSwaps++;

                                        if (detailLevel == RedirectionDetailLevel.Itemized)
                                        {
                                            stagedItems ??= new List<RedirectionAuditItem>();
                                            stagedItems.Add(CreateAuditItem(
                                                hostTypeIdStr,
                                                hostTypeCategory,
                                                $"CompoundStructure.Layer[{i}].MaterialId",
                                                oldMatIdStr,
                                                newMatIdStr,
                                                RedirectionPhase.CompoundStructures,
                                                RedirectionItemStatus.Swapped,
                                                $"Swapped layer {i} MaterialId on '{hostType.Name}' from {oldMatIdStr} to {newMatIdStr}."));
                                        }
                                    }
                                    if (layer.DeckProfileId != null && oldIdToNewIdMap.TryGetValue(layer.DeckProfileId, out ElementId newProfileId))
                                    {
                                        string oldProfileIdStr = FormatId(layer.DeckProfileId);
                                        string newProfileIdStr = FormatId(newProfileId);
                                        layer.DeckProfileId = newProfileId;
                                        pendingLayerSwaps++;

                                        if (detailLevel == RedirectionDetailLevel.Itemized)
                                        {
                                            stagedItems ??= new List<RedirectionAuditItem>();
                                            stagedItems.Add(CreateAuditItem(
                                                hostTypeIdStr,
                                                hostTypeCategory,
                                                $"CompoundStructure.Layer[{i}].DeckProfileId",
                                                oldProfileIdStr,
                                                newProfileIdStr,
                                                RedirectionPhase.CompoundStructures,
                                                RedirectionItemStatus.Swapped,
                                                $"Swapped layer {i} DeckProfileId on '{hostType.Name}' from {oldProfileIdStr} to {newProfileIdStr}."));
                                        }
                                    }
                                }

                                if (pendingLayerSwaps > 0)
                                {
                                    cs.SetLayers(layers);
                                    hostType.SetCompoundStructure(cs);

                                    // Commit staged counts and audit items only after SetCompoundStructure succeeds
                                    result.CompoundStructureLayersCount += pendingLayerSwaps;
                                    if (stagedItems != null)
                                    {
                                        foreach (RedirectionAuditItem item in stagedItems)
                                        {
                                            result.RecordAuditItem(item, detailLevel, maxItems);
                                        }
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                string err = $"Error setting compound structure for '{hostType.Name}': {ex.Message}";
                                result.Errors.Add(err);
                                result.RecordAuditItem(CreateAuditItem(
                                    hostTypeIdStr,
                                    hostTypeCategory,
                                    "CompoundStructure",
                                    string.Empty,
                                    string.Empty,
                                    RedirectionPhase.CompoundStructures,
                                    RedirectionItemStatus.Failed,
                                    err), detailLevel, maxItems);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    string err = $"Error swapping compound structures: {ex.Message}";
                    result.Errors.Add(err);
                    result.RecordAuditItem(CreateAuditItem(
                        string.Empty,
                        string.Empty,
                        "CompoundStructures",
                        string.Empty,
                        string.Empty,
                        RedirectionPhase.CompoundStructures,
                        RedirectionItemStatus.Failed,
                        err), detailLevel, maxItems);
                }
                finally
                {
                    AddPhaseElapsed(phaseTicks, RedirectionPhase.CompoundStructures, csStart);
                }

                // 4. Swap in View Graphic Overrides (single outer views pass, split into ViewCategoryOverrides and ViewFilterAndElementOverrides timings)
                long viewSetupStart = Stopwatch.GetTimestamp();
                bool viewSetupTimed = false;
                try
                {
                    bool hasPatternKeys = oldIdToNewIdMap.Keys.Any(id =>
                    {
                        if (id == null || id == ElementId.InvalidElementId) return false;
                        Element? e = doc.GetElement(id);
                        return e is LinePatternElement || e is FillPatternElement;
                    });

                    if (hasPatternKeys)
                    {
                        var views = new FilteredElementCollector(doc)
                            .OfClass(typeof(RevitView))
                            .Cast<RevitView>()
                            .ToList();

                        AddPhaseElapsed(phaseTicks, RedirectionPhase.ViewCategoryOverrides, viewSetupStart);
                        viewSetupTimed = true;

                        foreach (RevitView view in views)
                        {
                            if (view == null || !view.IsValidObject) continue;

                            if (!IsAllowedGraphicalViewType(view.ViewType))
                            {
                                continue;
                            }

                            bool supportsOverrides = false;
                            try
                            {
                                supportsOverrides = view.IsTemplate || view.AreGraphicsOverridesAllowed();
                            }
                            catch
                            {
                                // Some view types throw on AreGraphicsOverridesAllowed
                            }

                            if (!supportsOverrides) continue;

                            string viewIdStr = "-1";
                            try
                            {
                                viewIdStr = FormatId(view.Id);
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"[AliasSwapEngine] Failed reading view ID: {ex.Message}");
                            }

                            string viewName = "Unknown View";
                            try
                            {
                                viewName = view.Name;
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"[AliasSwapEngine] Failed reading view name for view ID {viewIdStr}: {ex.Message}");
                            }

                            // 4a. View Category Overrides
                            long viewCatStart = Stopwatch.GetTimestamp();
                            foreach (Category cat in allCats)
                            {
                                if (cat == null) continue;
                                string catName = cat.Name ?? "Unknown Category";
                                try
                                {
                                    OverrideGraphicSettings settings = view.GetCategoryOverrides(cat.Id);
                                    if (SwapPatternOverrides(
                                        settings,
                                        oldIdToNewIdMap,
                                        detailLevel,
                                        viewIdStr,
                                        catName,
                                        $"View:{viewName}|Category:{catName}",
                                        RedirectionPhase.ViewCategoryOverrides,
                                        out int stagedCount,
                                        out List<RedirectionAuditItem>? stagedItems))
                                    {
                                        view.SetCategoryOverrides(cat.Id, settings);

                                        // Commit staged counts and audit items only after SetCategoryOverrides succeeds
                                        result.ViewGraphicOverridesCount += stagedCount;
                                        viewCategorySwappedCount += stagedCount;
                                        if (stagedItems != null)
                                        {
                                            foreach (RedirectionAuditItem item in stagedItems)
                                            {
                                                result.RecordAuditItem(item, detailLevel, maxItems);
                                            }
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    string warning = $"Error applying view graphic override on view '{viewName}' for category '{catName}': {ex.Message}";
                                    result.Warnings.Add(warning);
                                    result.RecordAuditItem(CreateAuditItem(
                                        viewIdStr,
                                        catName,
                                        $"View:{viewName}|Category:{catName}",
                                        string.Empty,
                                        string.Empty,
                                        RedirectionPhase.ViewCategoryOverrides,
                                        RedirectionItemStatus.Warning,
                                        warning), detailLevel, maxItems);
                                }
                            }
                            AddPhaseElapsed(phaseTicks, RedirectionPhase.ViewCategoryOverrides, viewCatStart);

                            // 4b. View Filter & Element-Level Graphic Overrides
                            long viewFilterElemStart = Stopwatch.GetTimestamp();
                            try
                            {
                                try
                                {
                                    ICollection<ElementId>? filterIds = view.GetFilters();
                                    if (filterIds != null && filterIds.Count > 0)
                                    {
                                        foreach (ElementId filterId in filterIds)
                                        {
                                            if (filterId == null || filterId == ElementId.InvalidElementId) continue;
                                            string filterIdStr = FormatId(filterId);
                                            try
                                            {
                                                OverrideGraphicSettings settings = view.GetFilterOverrides(filterId);
                                                if (SwapPatternOverrides(
                                                    settings,
                                                    oldIdToNewIdMap,
                                                    detailLevel,
                                                    viewIdStr,
                                                    "View Filter",
                                                    $"View:{viewName}|Filter:{filterIdStr}",
                                                    RedirectionPhase.ViewFilterAndElementOverrides,
                                                    out int stagedCount,
                                                    out List<RedirectionAuditItem>? stagedItems))
                                                {
                                                    view.SetFilterOverrides(filterId, settings);

                                                    // Commit staged counts and audit items only after SetFilterOverrides succeeds
                                                    result.ViewGraphicOverridesCount += stagedCount;
                                                    viewFilterAndElementSwappedCount += stagedCount;
                                                    if (stagedItems != null)
                                                    {
                                                        foreach (RedirectionAuditItem item in stagedItems)
                                                        {
                                                            result.RecordAuditItem(item, detailLevel, maxItems);
                                                        }
                                                    }
                                                }
                                            }
                                            catch (Exception ex)
                                            {
                                                string warning = $"Error applying view filter graphic override on view '{viewName}' for filter '{filterIdStr}': {ex.Message}";
                                                result.Warnings.Add(warning);
                                                result.RecordAuditItem(CreateAuditItem(
                                                    viewIdStr,
                                                    "View Filter",
                                                    $"View:{viewName}|Filter:{filterIdStr}",
                                                    string.Empty,
                                                    string.Empty,
                                                    RedirectionPhase.ViewFilterAndElementOverrides,
                                                    RedirectionItemStatus.Warning,
                                                    warning), detailLevel, maxItems);
                                            }
                                        }
                                    }
                                }
                                catch
                                {
                                    // Benign for view types that do not support filter retrieval
                                }

                                if (!view.IsTemplate)
                                {
                                    try
                                    {
                                        ICollection<ElementId> elementIdsInView = new FilteredElementCollector(doc, view.Id)
                                            .WhereElementIsNotElementType()
                                            .ToElementIds();

                                        foreach (ElementId elemId in elementIdsInView)
                                        {
                                            if (elemId == null || elemId == ElementId.InvalidElementId) continue;
                                            string elemIdStr = FormatId(elemId);

                                            try
                                            {
                                                Element? elem = doc.GetElement(elemId);
                                                if (elem == null || !elem.IsValidObject) continue;

                                                // Skip Group instances and elements inside groups as they do not support individual view graphic overrides
                                                if (elem is Group || (elem.GroupId != null && elem.GroupId != ElementId.InvalidElementId)) continue;

                                                string elemCatName = GetCategoryName(elem);
                                                OverrideGraphicSettings settings = view.GetElementOverrides(elemId);
                                                if (SwapPatternOverrides(
                                                    settings,
                                                    oldIdToNewIdMap,
                                                    detailLevel,
                                                    elemIdStr,
                                                    elemCatName,
                                                    $"View:{viewName}|Element:{elemIdStr}",
                                                    RedirectionPhase.ViewFilterAndElementOverrides,
                                                    out int stagedCount,
                                                    out List<RedirectionAuditItem>? stagedItems))
                                                {
                                                    view.SetElementOverrides(elemId, settings);

                                                    // Commit staged counts and audit items only after SetElementOverrides succeeds
                                                    result.ViewGraphicOverridesCount += stagedCount;
                                                    viewFilterAndElementSwappedCount += stagedCount;
                                                    if (stagedItems != null)
                                                    {
                                                        foreach (RedirectionAuditItem item in stagedItems)
                                                        {
                                                            result.RecordAuditItem(item, detailLevel, maxItems);
                                                        }
                                                    }
                                                }
                                            }
                                            catch (Exception ex)
                                            {
                                                string warning = $"Error applying element graphic override on view '{viewName}' for element '{elemIdStr}': {ex.Message}";
                                                result.Warnings.Add(warning);
                                                result.RecordAuditItem(CreateAuditItem(
                                                    elemIdStr,
                                                    string.Empty,
                                                    $"View:{viewName}|Element:{elemIdStr}",
                                                    string.Empty,
                                                    string.Empty,
                                                    RedirectionPhase.ViewFilterAndElementOverrides,
                                                    RedirectionItemStatus.Warning,
                                                    warning), detailLevel, maxItems);
                                            }
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        string warning = $"Error retrieving elements in view '{viewName}': {ex.Message}";
                                        result.Warnings.Add(warning);
                                        result.RecordAuditItem(CreateAuditItem(
                                            viewIdStr,
                                            "View",
                                            $"View:{viewName}",
                                            string.Empty,
                                            string.Empty,
                                            RedirectionPhase.ViewFilterAndElementOverrides,
                                            RedirectionItemStatus.Warning,
                                            warning), detailLevel, maxItems);
                                    }
                                }
                            }
                            finally
                            {
                                AddPhaseElapsed(phaseTicks, RedirectionPhase.ViewFilterAndElementOverrides, viewFilterElemStart);
                            }
                        }
                    }
                    else
                    {
                        AddPhaseElapsed(phaseTicks, RedirectionPhase.ViewCategoryOverrides, viewSetupStart);
                        viewSetupTimed = true;
                    }
                }
                catch (Exception ex)
                {
                    if (!viewSetupTimed)
                    {
                        AddPhaseElapsed(phaseTicks, RedirectionPhase.ViewCategoryOverrides, viewSetupStart);
                    }
                    string err = $"Error swapping view overrides: {ex.Message}";
                    result.Errors.Add(err);
                    result.RecordAuditItem(CreateAuditItem(
                        string.Empty,
                        string.Empty,
                        "ViewOverrides",
                        string.Empty,
                        string.Empty,
                        RedirectionPhase.ViewCategoryOverrides,
                        RedirectionItemStatus.Failed,
                        err), detailLevel, maxItems);
                }
            }
            finally
            {
                double ticksScale = (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency;
                result.TotalDuration = TimeSpan.FromTicks((long)((Stopwatch.GetTimestamp() - totalStart) * ticksScale));

                foreach (RedirectionPhaseMetric metric in result.PhaseMetrics)
                {
                    metric.Duration = TimeSpan.FromTicks((long)(phaseTicks[(int)metric.Phase] * ticksScale));
                    metric.SwappedCount = metric.Phase switch
                    {
                        RedirectionPhase.InstanceAndTypeRemapping => result.InstancesCount,
                        RedirectionPhase.Parameters => result.ParametersCount,
                        RedirectionPhase.CategoryDefaultStyles => result.CategoryStylesCount,
                        RedirectionPhase.CompoundStructures => result.CompoundStructureLayersCount,
                        RedirectionPhase.ViewCategoryOverrides => viewCategorySwappedCount,
                        RedirectionPhase.ViewFilterAndElementOverrides => viewFilterAndElementSwappedCount,
                        _ => 0
                    };
                }
            }
        }

        private static readonly HashSet<ViewType> AllowedGraphicalViewTypes = new HashSet<ViewType>
        {
            ViewType.FloorPlan,
            ViewType.CeilingPlan,
            ViewType.Elevation,
            ViewType.Section,
            ViewType.ThreeD,
            ViewType.EngineeringPlan,
            ViewType.AreaPlan,
            ViewType.DraftingView,
            ViewType.Detail,
            ViewType.Rendering,
            ViewType.Walkthrough
        };

        /// <summary>
        /// Determines whether a given view type supports graphical category and element overrides.
        /// </summary>
        /// <param name="viewType">The Revit view type.</param>
        /// <returns>True if the view type supports graphic overrides; otherwise false.</returns>
        private static bool IsAllowedGraphicalViewType(ViewType viewType)
        {
            return AllowedGraphicalViewTypes.Contains(viewType);
        }

        /// <summary>
        /// Swaps graphic pattern overrides within <see cref="OverrideGraphicSettings"/> and stages counts and audit items
        /// so callers commit telemetry only after the Revit setter succeeds.
        /// </summary>
        private static bool SwapPatternOverrides(
            OverrideGraphicSettings? settings,
            IDictionary<ElementId, ElementId> oldIdToNewIdMap,
            RedirectionDetailLevel detailLevel,
            string targetElementId,
            string targetCategory,
            string referencePrefix,
            RedirectionPhase phase,
            out int stagedCount,
            out List<RedirectionAuditItem>? stagedItems)
        {
            stagedCount = 0;
            stagedItems = null;
            if (settings == null) return false;

            foreach (PatternChecker checker in PatternCheckers)
            {
                ElementId patternId = checker.GetPattern(settings);
                if (patternId != null && oldIdToNewIdMap.TryGetValue(patternId, out ElementId newId))
                {
                    string oldIdStr = FormatId(patternId);
                    string newIdStr = FormatId(newId);
                    checker.SetPattern(settings, newId);
                    stagedCount++;

                    if (detailLevel == RedirectionDetailLevel.Itemized)
                    {
                        stagedItems ??= new List<RedirectionAuditItem>();
                        stagedItems.Add(CreateAuditItem(
                            targetElementId,
                            targetCategory,
                            $"{referencePrefix}.{checker.Name}",
                            oldIdStr,
                            newIdStr,
                            phase,
                            RedirectionItemStatus.Swapped,
                            $"Swapped {checker.Name} from {oldIdStr} to {newIdStr}."));
                    }
                }
            }

            return stagedCount > 0;
        }

        private static void AddPhaseElapsed(long[] phaseTicks, RedirectionPhase phase, long startTimestamp)
        {
            phaseTicks[(int)phase] += Stopwatch.GetTimestamp() - startTimestamp;
        }

        private static string FormatId(ElementId? id)
        {
            if (id == null || id == ElementId.InvalidElementId)
            {
                return "-1";
            }

            return BuiltInIdHelper.GetIdValue(id).ToString(CultureInfo.InvariantCulture);
        }

        private static string GetCategoryName(Element? element)
        {
            try
            {
                return element?.Category?.Name ?? string.Empty;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AliasSwapEngine] Failed reading category name for element: {ex.Message}");
                return string.Empty;
            }
        }

        private static RedirectionAuditItem CreateAuditItem(
            string targetElementId,
            string targetCategory,
            string referenceLocation,
            string oldId,
            string newId,
            RedirectionPhase phase,
            RedirectionItemStatus status,
            string message)
        {
            return new RedirectionAuditItem
            {
                TargetElementId = targetElementId,
                TargetCategory = targetCategory,
                ReferenceLocation = referenceLocation,
                OldId = oldId,
                NewId = newId,
                Phase = phase,
                Status = status,
                Message = message
            };
        }

        /// <summary>
        /// Recursively gathers all categories and subcategories in the document.
        /// </summary>
        /// <param name="doc">The Revit document.</param>
        /// <returns>A list of all Category objects present in the document.</returns>
        private static List<Category> GetAllCategories(Document doc)
        {
            List<Category> list = new List<Category>();
            if (doc?.Settings?.Categories != null)
            {
                foreach (Category cat in doc.Settings.Categories)
                {
                    AddCategoryAndSubcategories(cat, list);
                }
            }
            return list;
        }

        /// <summary>
        /// Recursively gathers a category and all of its subcategories.
        /// </summary>
        /// <param name="cat">The parent category.</param>
        /// <param name="list">The list to populate.</param>
        private static void AddCategoryAndSubcategories(Category cat, List<Category> list)
        {
            if (cat == null) return;
            list.Add(cat);
            if (cat.SubCategories != null)
            {
                foreach (Category subCat in cat.SubCategories)
                {
                    AddCategoryAndSubcategories(subCat, list);
                }
            }
        }
    }
}
