using System;
using System.Collections.Generic;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.ViewManagement.Models;
using Synthetic.Features.ViewManagement.Services;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Features.ViewManagement.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using View = Autodesk.Revit.DB.View;

namespace Synthetic.Features.ViewManagement.Commands
{
    /// <summary>
    /// Revit Command to automatically number views on the active sheet based on a family that determines the origin point and the grid spacing.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ViewsAutoNumber : IExternalCommand
    {
        /// <summary>
        /// Execute a Revit Command.
        /// </summary>
        /// <param name="commandData">commandData</param>
        /// <param name="message">message</param>
        /// <param name="elements">Currently selected elements</param>
        /// <returns>An <see cref="Autodesk.Revit.UI.Result"/>.</returns>
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            Document? doc = commandData.Application.ActiveUIDocument?.Document;
            if (doc == null)
            {
                return Result.Cancelled;
            }

            ViewAutoNumSettings settings = SettingsManager.Get<ViewAutoNumSettings>(doc);

            ViewAutoNumberOutcome outcome;
            try
            {
                outcome = ExecuteAutoNumber(
                    doc,
                    doc.ActiveView,
                    settings,
                    onStarted: count => ProgressCoordinator.Initialize(
                        "Auto-Numbering Views",
                        "Renumbering views on sheet...",
                        count),
                    isCancelled: ProgressCoordinator.IsCancelled,
                    onProgress: ProgressCoordinator.UpdateProgress);
            }
            finally
            {
                ProgressCoordinator.Close();
            }

            if (!outcome.Succeeded)
            {
                if (outcome.Status == ViewAutoNumberStatus.Cancelled)
                {
                    return Result.Cancelled;
                }

                ShowDialog(
                    "Synthetic View Autonumber Settings",
                    GetFailureTitle(outcome.Status),
                    outcome.Message);
                return Result.Cancelled;
            }

            if (outcome.Collisions.Count > 0 || outcome.NegativeCoordinateViewports.Count > 0)
            {
                ShowDialog(
                    "Synthetic View Autonumber",
                    $"Renumbered {outcome.RenumberedCount} view(s) with notices",
                    FormatOutcomeNotices(outcome));
            }

            return Result.Succeeded;
        }

        internal static ViewAutoNumberOutcome ExecuteAutoNumber(
            Document doc,
            View? activeView,
            ViewAutoNumSettings? settings,
            Action<int>? onStarted = null,
            Func<bool>? isCancelled = null,
            Action<string>? onProgress = null)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            if (!(activeView is ViewSheet sheet))
            {
                return ViewAutoNumberOutcome.Failure(
                    ViewAutoNumberStatus.NotASheetView,
                    "Open a sheet view before running View Auto-Number.");
            }

            if (settings == null || !settings.IsValid())
            {
                return ViewAutoNumberOutcome.Failure(
                    ViewAutoNumberStatus.InvalidSettings,
                    "Run the View Auto-Number Configuration command first.");
            }

            FamilySymbol? symbol = ViewAutoNumberUtility.ResolveFamilySymbol(
                doc,
                settings.ViewAutoNumFamily,
                settings.ViewAutoNumFamilyType);
            if (symbol == null)
            {
                return ViewAutoNumberOutcome.Failure(
                    ViewAutoNumberStatus.FamilyNotFound,
                    $"Family '{settings.ViewAutoNumFamily} | {settings.ViewAutoNumFamilyType}' is not loaded in this document.");
            }

            if (!ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, settings.ViewAutoNumXGridName, out double gridX) ||
                !ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, settings.ViewAutoNumYGridName, out double gridY))
            {
                return ViewAutoNumberOutcome.Failure(
                    ViewAutoNumberStatus.InvalidSpacingParameter,
                    $"Grid spacing parameters '{settings.ViewAutoNumXGridName}' and '{settings.ViewAutoNumYGridName}' must be positive numeric parameters on '{symbol.Family.Name} | {symbol.Name}'.");
            }

            if (!ViewAutoNumberUtility.TryGetOriginPoint(doc, symbol, sheet, out XYZ originPoint))
            {
                return ViewAutoNumberOutcome.Failure(
                    ViewAutoNumberStatus.OriginMarkerNotFoundOnSheet,
                    $"Place an instance of '{symbol.Family.Name} | {symbol.Name}' on sheet '{sheet.SheetNumber}' to define the grid origin.");
            }

            ViewAutoNumberUtility.HarvestSheetViewports(
                doc,
                sheet,
                out List<ViewportGridInput> eligibleInputs,
                out Dictionary<string, Viewport> viewportsByKey,
                out HashSet<string> reservedNumbers);

            if (eligibleInputs.Count == 0)
            {
                return ViewAutoNumberOutcome.Failure(
                    ViewAutoNumberStatus.NoEligibleViewports,
                    $"Sheet '{sheet.SheetNumber}' has no eligible viewports to renumber.");
            }

            var spec = new SheetGridSpec(originPoint.X, originPoint.Y, gridX, gridY, reservedNumbers);
            SheetGridNumberingPlan plan = SheetGridNumberingEngine.BuildPlan(spec, eligibleInputs);

            onStarted?.Invoke(plan.Assignments.Count);

            var report = new FailureProcessingReport();
            bool cancelled = false;
            bool assimilated = doc.ExecuteCommittedBatchGroup("Autonumber views on sheet", () =>
            {
                doc.ExecuteTransaction(
                    "Autonumber views on sheet",
                    FailurePipelines.ObserveOnly(report),
                    () =>
                    {
                        if (!ViewAutoNumberUtility.ApplyPlan(doc, viewportsByKey, plan, isCancelled, onProgress))
                        {
                            cancelled = true;
                        }
                    });

                return !cancelled;
            });

            if (!assimilated || cancelled)
            {
                return new ViewAutoNumberOutcome(
                    ViewAutoNumberStatus.Cancelled,
                    renumberedCount: 0,
                    reservedCount: reservedNumbers.Count,
                    Array.Empty<SheetGridCollision>(),
                    Array.Empty<NegativeCoordinateViewport>(),
                    "View auto-numbering was cancelled and rolled back.",
                    report);
            }

            return new ViewAutoNumberOutcome(
                ViewAutoNumberStatus.Succeeded,
                plan.Assignments.Count,
                reservedNumbers.Count,
                plan.Collisions,
                plan.NegativeCoordinateViewports,
                $"Renumbered {plan.Assignments.Count} viewport(s).",
                report);
        }

        private static string GetFailureTitle(ViewAutoNumberStatus status)
        {
            switch (status)
            {
                case ViewAutoNumberStatus.NotASheetView:
                    return "Active view is not a sheet";
                case ViewAutoNumberStatus.InvalidSettings:
                    return "View Autonumber Settings not configured";
                case ViewAutoNumberStatus.FamilyNotFound:
                    return "View Autonumber Family cannot be found";
                case ViewAutoNumberStatus.InvalidSpacingParameter:
                    return "Invalid grid spacing parameter";
                case ViewAutoNumberStatus.OriginMarkerNotFoundOnSheet:
                    return "Origin marker not found on sheet";
                case ViewAutoNumberStatus.NoEligibleViewports:
                    return "No eligible viewports on sheet";
                default:
                    return "View Autonumber";
            }
        }

        private static string FormatOutcomeNotices(ViewAutoNumberOutcome outcome)
        {
            var sb = new StringBuilder();
            if (outcome.Collisions.Count > 0)
            {
                sb.AppendLine($"Disambiguated {outcome.Collisions.Count} cell collision(s):");
                foreach (SheetGridCollision collision in outcome.Collisions)
                {
                    sb.AppendLine($"- {collision.ViewName}: {collision.BaseCellNumber} -> {collision.AssignedDetailNumber}");
                }
            }

            if (outcome.NegativeCoordinateViewports.Count > 0)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine($"Detected {outcome.NegativeCoordinateViewports.Count} viewport(s) at negative coordinates relative to the origin:");
                foreach (NegativeCoordinateViewport neg in outcome.NegativeCoordinateViewports)
                {
                    sb.AppendLine($"- {neg.ViewName} ({neg.AssignedDetailNumber})");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static void ShowDialog(string title, string instruction, string content)
        {
            using (var taskDialog = new TaskDialog(title))
            {
                taskDialog.MainInstruction = instruction;
                taskDialog.MainContent = content;
                taskDialog.CommonButtons = TaskDialogCommonButtons.Close;
                taskDialog.DefaultButton = TaskDialogResult.Close;
                taskDialog.Show();
            }
        }
    }
}
