using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Revit;

namespace Synthetic.Features.Worksets.Commands
{
    /// <summary>
    /// Revit external command to reload recorded elements from a JSON file and move them back to their recorded workset.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ElementsOnWorksetReload : IExternalCommand
    {
        /// <summary>
        /// Executes the Revit command to reload recorded elements from a snapshot JSON file.
        /// </summary>
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument? uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null)
            {
                return Result.Failed;
            }

            Document document = uidoc.Document;
            if (!document.IsWorkshared)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Worksets", "Document is not workshared.");
                return Result.Failed;
            }

            string? fullPath = CommandUtil.OpenJSON();
            if (string.IsNullOrEmpty(fullPath))
            {
                return Result.Cancelled;
            }

            ElementsOnWorksetReloadOutcome outcome = ReloadFromFile(document, fullPath!);
            if (!outcome.Succeeded)
            {
                Autodesk.Revit.UI.TaskDialog.Show(
                    "Reload Elements on Workset",
                    outcome.ErrorMessage ?? "Failed to reload elements on workset.");
                return Result.Failed;
            }

            Autodesk.Revit.UI.TaskDialog.Show("Reload Elements on Workset", FormatSummary(outcome));
            return Result.Succeeded;
        }

        internal static ElementsOnWorksetReloadOutcome ReloadFromFile(Document document, string jsonPath)
        {
            if (document == null)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "No active Revit document."
                };
            }

            if (!document.IsWorkshared)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Document is not workshared."
                };
            }

            if (string.IsNullOrWhiteSpace(jsonPath) || !File.Exists(jsonPath))
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "The selected snapshot JSON file could not be found."
                };
            }

            string json = File.ReadAllText(jsonPath);
            return ReloadFromJson(
                document,
                json,
                Path.GetDirectoryName(jsonPath),
                Path.GetFileNameWithoutExtension(jsonPath),
                Path.GetExtension(jsonPath));
        }

        internal static ElementsOnWorksetReloadOutcome ReloadFromJson(
            Document document,
            string? json,
            string? logDirectory = null,
            string? logBaseName = null,
            string? logExtension = ".json")
        {
            if (document == null)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "No active Revit document."
                };
            }

            if (!document.IsWorkshared)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Document is not workshared."
                };
            }

            if (!ElementsOnWorkset.TryByJSON(json, out ElementsOnWorkset? snapshot, out string? parseError) || snapshot == null)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = parseError ?? "Invalid workset snapshot JSON."
                };
            }

            return ReloadSnapshot(document, snapshot, logDirectory, logBaseName, logExtension);
        }

        internal static ElementsOnWorksetReloadOutcome ReloadSnapshot(
            Document document,
            ElementsOnWorkset snapshot,
            string? logDirectory = null,
            string? logBaseName = null,
            string? logExtension = ".json")
        {
            if (document == null)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "No active Revit document."
                };
            }

            if (!document.IsWorkshared)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Document is not workshared."
                };
            }

            if (snapshot == null)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Workset snapshot cannot be null."
                };
            }

            if (snapshot.ElementUniqueIds == null || snapshot.ElementUniqueIds.Count == 0)
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = true,
                    IsNoOp = true,
                    WorksetName = snapshot.WorksetName ?? string.Empty
                };
            }

            Workset? targetWorkset = ResolveExistingWorkset(document, snapshot);
            if (targetWorkset == null && string.IsNullOrWhiteSpace(snapshot.WorksetName))
            {
                return new ElementsOnWorksetReloadOutcome
                {
                    Succeeded = false,
                    ErrorMessage = "Workset does not exist in the document and snapshot has no valid WorksetName to create it."
                };
            }

            var outcome = new ElementsOnWorksetReloadOutcome();

            bool committed = document.ExecuteCommittedBatchGroup("Reload Elements on Workset", () =>
            {
                if (targetWorkset == null)
                {
                    try
                    {
                        document.ExecuteTransaction($"Create Workset {snapshot.WorksetName}", FailurePipelines.ObserveOnly(), () =>
                        {
                            targetWorkset = Workset.Create(document, snapshot.WorksetName);
                        });
                        outcome.CreatedWorkset = true;
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                    {
                        outcome.Succeeded = false;
                        outcome.ErrorMessage = $"Failed to create workset '{snapshot.WorksetName}': {ex.Message}";
                        return false;
                    }
                }

                if (targetWorkset == null)
                {
                    outcome.Succeeded = false;
                    outcome.ErrorMessage = $"Failed to resolve or create workset '{snapshot.WorksetName}'.";
                    return false;
                }

                outcome.WorksetName = targetWorkset.Name;

                var foundElements = new List<Element>();
                foreach (string uniqueId in snapshot.ElementUniqueIds)
                {
                    if (string.IsNullOrWhiteSpace(uniqueId))
                    {
                        continue;
                    }

                    Element? element = document.GetElement(uniqueId);
                    if (element == null)
                    {
                        outcome.MissingUniqueIds.Add(uniqueId);
                        outcome.Errors.Add($"Element missing from project: {uniqueId}");
                    }
                    else
                    {
                        foundElements.Add(element);
                    }
                }

                if (foundElements.Count > 0)
                {
                    WorksetElementMoveResult? moveResult = null;
                    document.ExecuteTransaction(
                        $"Move {foundElements.Count} elements to workset {targetWorkset.Name}",
                        FailurePipelines.ObserveOnly(),
                        () =>
                        {
                            moveResult = WorksetElementUtility.SetWorkset(foundElements, targetWorkset, document);
                        });

                    if (moveResult != null)
                    {
                        outcome.MovedUniqueIds.AddRange(moveResult.MovedUniqueIds);
                        outcome.AlreadyOnWorksetUniqueIds.AddRange(moveResult.AlreadyOnWorksetUniqueIds);
                        outcome.UnmodifiableUniqueIds.AddRange(moveResult.UnmodifiableUniqueIds);

                        foreach (string unmodifiableId in moveResult.UnmodifiableUniqueIds)
                        {
                            outcome.Errors.Add($"Element could not be moved (read-only, grouped, or borrowed): {unmodifiableId}");
                        }
                    }
                }

                outcome.Succeeded = true;
                return true;
            });

            if (!committed && outcome.Succeeded)
            {
                outcome.Succeeded = false;
                outcome.ErrorMessage ??= "Reload transaction batch was rolled back.";
            }

            if (outcome.Succeeded && outcome.HasLogEntries && !string.IsNullOrWhiteSpace(logDirectory))
            {
                string baseName = string.IsNullOrWhiteSpace(logBaseName) ? "ElementsOnWorkset" : logBaseName!;
                string extension = string.IsNullOrWhiteSpace(logExtension) ? ".json" : logExtension!;
                string logFileName = $"{baseName} - {DateTime.Now:yyyy-MM-dd HH-mm-ss} Log Reload{extension}";
                string logFullPath = Path.Combine(logDirectory!, logFileName);
                File.WriteAllText(logFullPath, outcome.ToLogJson());
                outcome.LogFilePath = logFullPath;
            }

            return outcome;
        }

        private static Workset? ResolveExistingWorkset(Document document, ElementsOnWorkset snapshot)
        {
            if (snapshot.WorksetUniqueId != Guid.Empty)
            {
                Workset? byGuid = document.GetWorksetTable().GetWorkset(snapshot.WorksetUniqueId);
                if (byGuid != null)
                {
                    return byGuid;
                }
            }

            if (!string.IsNullOrWhiteSpace(snapshot.WorksetName))
            {
                return new FilteredWorksetCollector(document)
                    .OfKind(WorksetKind.UserWorkset)
                    .FirstOrDefault(w => string.Equals(w.Name, snapshot.WorksetName, StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }

        private static string FormatSummary(ElementsOnWorksetReloadOutcome outcome)
        {
            if (outcome.IsNoOp)
            {
                return $"No elements were recorded in the snapshot for workset '{outcome.WorksetName}'.";
            }

            var sb = new StringBuilder();
            sb.AppendLine(outcome.CreatedWorkset
                ? $"Workset '{outcome.WorksetName}' (created):"
                : $"Workset '{outcome.WorksetName}':");
            sb.AppendLine($"• Moved: {outcome.MovedUniqueIds.Count}");
            sb.AppendLine($"• Already on workset: {outcome.AlreadyOnWorksetUniqueIds.Count}");
            sb.AppendLine($"• Missing from project: {outcome.MissingUniqueIds.Count}");
            sb.AppendLine($"• Unmodifiable (read-only/grouped/borrowed): {outcome.UnmodifiableUniqueIds.Count}");

            if (!string.IsNullOrEmpty(outcome.LogFilePath))
            {
                sb.AppendLine($"Log written to: {outcome.LogFilePath}");
            }

            return sb.ToString().TrimEnd();
        }
    }
}
