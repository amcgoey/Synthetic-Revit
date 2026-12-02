using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Synthetic.Features.ViewManagement.Models;
using Synthetic.Platform.Revit;
using View = Autodesk.Revit.DB.View;

namespace Synthetic.Features.ViewManagement.Utilities
{
    /// <summary>
    /// Outcome status for sheet viewport auto-numbering.
    /// </summary>
    public enum ViewAutoNumberStatus
    {
        Succeeded,
        NotASheetView,
        InvalidSettings,
        FamilyNotFound,
        InvalidSpacingParameter,
        OriginMarkerNotFoundOnSheet,
        NoEligibleViewports,
        Cancelled
    }

    /// <summary>
    /// Typed outcome returned by <see cref="Commands.ViewsAutoNumber"/> and <see cref="ViewAutoNumberUtility"/>.
    /// </summary>
    public sealed class ViewAutoNumberOutcome
    {
        /// <summary>
        /// Gets the execution status.
        /// </summary>
        public ViewAutoNumberStatus Status { get; }

        /// <summary>
        /// Gets whether auto-numbering succeeded.
        /// </summary>
        public bool Succeeded => Status == ViewAutoNumberStatus.Succeeded;

        /// <summary>
        /// Gets the number of viewports renumbered.
        /// </summary>
        public int RenumberedCount { get; }

        /// <summary>
        /// Gets the number of reserved detail numbers preserved on the sheet.
        /// </summary>
        public int ReservedCount { get; }

        /// <summary>
        /// Gets any same-cell or reserved-number collisions that were disambiguated.
        /// </summary>
        public IReadOnlyList<SheetGridCollision> Collisions { get; }

        /// <summary>
        /// Gets any viewports placed at negative coordinates relative to the grid origin.
        /// </summary>
        public IReadOnlyList<NegativeCoordinateViewport> NegativeCoordinateViewports { get; }

        /// <summary>
        /// Gets a diagnostic summary message.
        /// </summary>
        public string Message { get; }

        /// <summary>
        /// Gets the Revit failure processing report from the transaction, if a transaction ran.
        /// </summary>
        public FailureProcessingReport? FailureReport { get; }

        /// <summary>
        /// Initializes a new <see cref="ViewAutoNumberOutcome"/>.
        /// </summary>
        public ViewAutoNumberOutcome(
            ViewAutoNumberStatus status,
            int renumberedCount,
            int reservedCount,
            IReadOnlyList<SheetGridCollision> collisions,
            IReadOnlyList<NegativeCoordinateViewport> negativeCoordinateViewports,
            string message,
            FailureProcessingReport? failureReport = null)
        {
            Status = status;
            RenumberedCount = renumberedCount;
            ReservedCount = reservedCount;
            Collisions = collisions;
            NegativeCoordinateViewports = negativeCoordinateViewports;
            Message = message;
            FailureReport = failureReport;
        }

        internal static ViewAutoNumberOutcome Failure(ViewAutoNumberStatus status, string message) =>
            new ViewAutoNumberOutcome(
                status,
                renumberedCount: 0,
                reservedCount: 0,
                Array.Empty<SheetGridCollision>(),
                Array.Empty<NegativeCoordinateViewport>(),
                message);
    }

    /// <summary>
    /// Transaction-agnostic Revit viewport harvesting and plan application helpers for sheet auto-numbering.
    /// </summary>
    public static class ViewAutoNumberUtility
    {
        /// <summary>
        /// Resolves a Generic Annotation <see cref="FamilySymbol"/> by family and type name using case-insensitive comparison.
        /// </summary>
        public static FamilySymbol? ResolveFamilySymbol(Document doc, string familyName, string symbolName)
        {
            if (doc == null || !doc.IsValidObject || string.IsNullOrWhiteSpace(familyName) || string.IsNullOrWhiteSpace(symbolName))
            {
                return null;
            }

            return new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                .Cast<FamilySymbol>()
                .FirstOrDefault(fs =>
                    fs.Family != null &&
                    fs.Family.Name.Equals(familyName, StringComparison.OrdinalIgnoreCase) &&
                    fs.Name.Equals(symbolName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns distinct, sorted parameter names on <paramref name="familySymbol"/> with <see cref="StorageType.Double"/>.
        /// </summary>
        public static IReadOnlyList<string> GetGridSpacingParameterNames(FamilySymbol? familySymbol)
        {
            if (familySymbol == null || !familySymbol.IsValidObject)
            {
                return Array.Empty<string>();
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Parameter parameter in familySymbol.Parameters)
            {
                if (parameter == null || parameter.StorageType != StorageType.Double)
                {
                    continue;
                }

                string? name = parameter.Definition?.Name;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name!);
                }
            }

            return names.OrderBy(name => name, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Reads a strictly positive, finite <see cref="StorageType.Double"/> parameter from <paramref name="symbol"/>,
        /// resolving case-insensitively and preferring an exact ordinal match when case variants exist.
        /// </summary>
        public static bool TryGetPositiveDoubleParameter(FamilySymbol symbol, string parameterName, out double value)
        {
            value = 0.0;
            if (symbol == null || !symbol.IsValidObject || string.IsNullOrWhiteSpace(parameterName))
            {
                return false;
            }

            Parameter? exactMatch = null;
            Parameter? caseInsensitiveMatch = null;

            foreach (Parameter? p in symbol.Parameters)
            {
                if (p?.Definition == null || p.StorageType != StorageType.Double)
                {
                    continue;
                }

                string? name = p.Definition.Name;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (string.Equals(name, parameterName, StringComparison.Ordinal))
                {
                    exactMatch = p;
                    break;
                }

                if (caseInsensitiveMatch == null &&
                    string.Equals(name, parameterName, StringComparison.OrdinalIgnoreCase))
                {
                    caseInsensitiveMatch = p;
                }
            }

            Parameter? param = exactMatch ?? caseInsensitiveMatch;
            if (param == null)
            {
                return false;
            }

            double raw = param.AsDouble();
            if (double.IsNaN(raw) || double.IsInfinity(raw) || raw <= 0.0)
            {
                return false;
            }

            value = raw;
            return true;
        }

        /// <summary>
        /// Finds the placed origin marker instance on <paramref name="sheet"/> and extracts its <see cref="LocationPoint"/>.
        /// </summary>
        public static bool TryGetOriginPoint(Document doc, FamilySymbol symbol, ViewSheet sheet, out XYZ originPoint)
        {
            originPoint = XYZ.Zero;
            if (doc == null || symbol == null || sheet == null)
            {
                return false;
            }

            FamilyInstance? instance = FamilySymbolUtil
                .GetInstancesInView(doc, symbol, sheet)
                .OfType<FamilyInstance>()
                .FirstOrDefault();

            if (instance?.Location is LocationPoint location)
            {
                originPoint = location.Point;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Returns whether <paramref name="viewType"/> participates in grid-based sheet auto-numbering.
        /// </summary>
        public static bool IsEligibleViewType(ViewType viewType) =>
            viewType == ViewType.FloorPlan ||
            viewType == ViewType.CeilingPlan ||
            viewType == ViewType.Elevation ||
            viewType == ViewType.ThreeD ||
            viewType == ViewType.DraftingView ||
            viewType == ViewType.AreaPlan ||
            viewType == ViewType.Section ||
            viewType == ViewType.Detail ||
            viewType == ViewType.Rendering;

        /// <summary>
        /// Harvests eligible viewports and reserved detail numbers from <paramref name="sheet"/>.
        /// </summary>
        public static void HarvestSheetViewports(
            Document doc,
            ViewSheet sheet,
            out List<ViewportGridInput> eligibleInputs,
            out Dictionary<string, Viewport> viewportsByKey,
            out HashSet<string> reservedDetailNumbers)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (sheet == null) throw new ArgumentNullException(nameof(sheet));

            eligibleInputs = new List<ViewportGridInput>();
            viewportsByKey = new Dictionary<string, Viewport>(StringComparer.Ordinal);
            reservedDetailNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ICollection<ElementId> viewportIds = sheet.GetAllViewports();
            foreach (ElementId id in viewportIds)
            {
                if (!(doc.GetElement(id) is Viewport vp))
                {
                    continue;
                }

                View? view = doc.GetElement(vp.ViewId) as View;
                Parameter? detailParam = vp.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
                string currentNumber = detailParam?.AsString() ?? string.Empty;

                if (view != null &&
                    IsEligibleViewType(view.ViewType) &&
                    detailParam != null &&
                    !detailParam.IsReadOnly)
                {
                    XYZ anchor = GetViewportAnchorPoint(vp);
                    string key = vp.UniqueId;
                    viewportsByKey[key] = vp;
                    eligibleInputs.Add(new ViewportGridInput(key, view.Name, currentNumber, anchor.X, anchor.Y));
                }
                else if (!string.IsNullOrWhiteSpace(currentNumber))
                {
                    reservedDetailNumbers.Add(currentNumber.Trim());
                }
            }
        }

        /// <summary>
        /// Applies a precomputed <see cref="SheetGridNumberingPlan"/> inside an active modifiable transaction.
        /// </summary>
        public static bool ApplyPlan(
            Document doc,
            IReadOnlyDictionary<string, Viewport> viewportsByKey,
            SheetGridNumberingPlan plan,
            Func<bool>? isCancelled = null,
            Action<string>? onProgress = null)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (viewportsByKey == null) throw new ArgumentNullException(nameof(viewportsByKey));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            if (!doc.IsModifiable)
            {
                throw new InvalidOperationException("Document must have an active modifiable transaction before applying viewport numbering.");
            }

            foreach (ViewportNumberAssignment assignment in plan.Assignments)
            {
                if (isCancelled != null && isCancelled())
                {
                    return false;
                }

                Viewport vp = viewportsByKey[assignment.ViewportKey];
                Parameter? detailParam = vp.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
                detailParam?.Set(assignment.TemporaryDetailNumber);
            }

            foreach (ViewportNumberAssignment assignment in plan.Assignments)
            {
                if (isCancelled != null && isCancelled())
                {
                    return false;
                }

                Viewport vp = viewportsByKey[assignment.ViewportKey];
                Parameter? detailParam = vp.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
                detailParam?.Set(assignment.TargetDetailNumber);

                string label = string.IsNullOrEmpty(assignment.ViewName)
                    ? $"Detail: {assignment.TargetDetailNumber}"
                    : assignment.ViewName;
                onProgress?.Invoke(label);
            }

            return true;
        }

        private static XYZ GetViewportAnchorPoint(Viewport vp)
        {
            try
            {
                Outline? labelOutline = vp.GetLabelOutline();
                if (labelOutline != null &&
                    labelOutline.IsValidObject &&
                    !labelOutline.IsEmpty)
                {
                    XYZ min = labelOutline.MinimumPoint;
                    XYZ max = labelOutline.MaximumPoint;
                    if (min.X <= max.X &&
                        min.Y <= max.Y &&
                        Math.Abs(min.X) < 1e20 &&
                        Math.Abs(min.Y) < 1e20)
                    {
                        return min;
                    }
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                // Viewports with hidden title labels throw when querying GetLabelOutline(); fall back to box center.
            }
            catch (InvalidOperationException)
            {
                // Fall back to viewport box center if label outline is unavailable.
            }

            return vp.GetBoxCenter();
        }
    }
}
