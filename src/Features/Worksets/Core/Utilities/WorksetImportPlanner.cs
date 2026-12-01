using System;
using System.Collections.Generic;
using Synthetic.Features.Worksets.Models;

namespace Synthetic.Features.Worksets.Utilities
{
    /// <summary>
    /// Classifies the action to take for a requested workset during import.
    /// </summary>
    public enum WorksetImportActionKind
    {
        Create,
        RenameAlias,
        UpdateExisting,
        SkipInvalid
    }

    /// <summary>
    /// Represents a single planned workset import step.
    /// </summary>
    public sealed class WorksetImportPlanStep
    {
        /// <summary>
        /// Gets the planned action kind.
        /// </summary>
        public WorksetImportActionKind Action { get; }

        /// <summary>
        /// Gets the requested workset model.
        /// </summary>
        public WorksetModel Model { get; }

        /// <summary>
        /// Gets the normalized target workset name.
        /// </summary>
        public string TargetName { get; }

        /// <summary>
        /// Gets the existing workset name to rename or update, or <c>null</c> for new/skipped worksets.
        /// </summary>
        public string? SourceWorksetName { get; }

        /// <summary>
        /// Gets the target default visibility.
        /// </summary>
        public bool Visibility { get; }

        /// <summary>
        /// Gets an optional diagnostic or skip reason.
        /// </summary>
        public string? Reason { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetImportPlanStep"/> class.
        /// </summary>
        public WorksetImportPlanStep(
            WorksetImportActionKind action,
            WorksetModel model,
            string targetName,
            string? sourceWorksetName,
            bool visibility,
            string? reason = null)
        {
            Action = action;
            Model = model ?? throw new ArgumentNullException(nameof(model));
            TargetName = targetName ?? string.Empty;
            SourceWorksetName = sourceWorksetName;
            Visibility = visibility;
            Reason = reason;
        }
    }

    /// <summary>
    /// Represents a complete, deterministic workset import plan and its diagnostic warnings.
    /// </summary>
    public sealed class WorksetImportPlan
    {
        /// <summary>
        /// Gets the ordered list of planned steps.
        /// </summary>
        public IReadOnlyList<WorksetImportPlanStep> Steps { get; }

        /// <summary>
        /// Gets the warnings emitted while planning the import.
        /// </summary>
        public IReadOnlyList<string> Warnings { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetImportPlan"/> class.
        /// </summary>
        public WorksetImportPlan(IReadOnlyList<WorksetImportPlanStep> steps, IReadOnlyList<string> warnings)
        {
            Steps = steps ?? throw new ArgumentNullException(nameof(steps));
            Warnings = warnings ?? throw new ArgumentNullException(nameof(warnings));
        }
    }

    /// <summary>
    /// Summarizes the results of applying a <see cref="WorksetImportPlan"/> to a Revit document.
    /// </summary>
    public sealed class WorksetImportOutcome
    {
        /// <summary>
        /// Gets the names of newly created worksets.
        /// </summary>
        public IReadOnlyList<string> CreatedWorksets { get; }

        /// <summary>
        /// Gets the rename descriptions (e.g. <c>OldName -&gt; NewName</c>) for alias-renamed worksets.
        /// </summary>
        public IReadOnlyList<string> RenamedWorksets { get; }

        /// <summary>
        /// Gets the names of existing worksets whose default visibility was updated.
        /// </summary>
        public IReadOnlyList<string> UpdatedWorksets { get; }

        /// <summary>
        /// Gets the names of skipped or invalid workset entries.
        /// </summary>
        public IReadOnlyList<string> SkippedWorksets { get; }

        /// <summary>
        /// Gets any warnings emitted during planning or execution.
        /// </summary>
        public IReadOnlyList<string> Warnings { get; }

        /// <summary>
        /// Gets the total number of worksets applied (created, renamed, or updated).
        /// </summary>
        public int AppliedCount => CreatedWorksets.Count + RenamedWorksets.Count + UpdatedWorksets.Count;

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetImportOutcome"/> class.
        /// </summary>
        public WorksetImportOutcome(
            IReadOnlyList<string> createdWorksets,
            IReadOnlyList<string> renamedWorksets,
            IReadOnlyList<string> updatedWorksets,
            IReadOnlyList<string> skippedWorksets,
            IReadOnlyList<string> warnings)
        {
            CreatedWorksets = createdWorksets ?? throw new ArgumentNullException(nameof(createdWorksets));
            RenamedWorksets = renamedWorksets ?? throw new ArgumentNullException(nameof(renamedWorksets));
            UpdatedWorksets = updatedWorksets ?? throw new ArgumentNullException(nameof(updatedWorksets));
            SkippedWorksets = skippedWorksets ?? throw new ArgumentNullException(nameof(skippedWorksets));
            Warnings = warnings ?? throw new ArgumentNullException(nameof(warnings));
        }
    }

    /// <summary>
    /// Pure planner for workset creation, alias renaming, existing-workset visibility updates, and invalid/colliding skips.
    /// </summary>
    public static class WorksetImportPlanner
    {
        private static readonly char[] ProhibitedCharacters =
        {
            '\\', ':', '{', '}', '[', ']', '|', ';', '<', '>', '?', '`', '~'
        };

        /// <summary>
        /// Determines whether <paramref name="name"/> is non-empty and free of Revit prohibited naming characters.
        /// </summary>
        public static bool IsValidWorksetName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name!.Trim();
            if (trimmed.IndexOfAny(ProhibitedCharacters) >= 0)
            {
                return false;
            }

            foreach (char ch in trimmed)
            {
                if (char.IsControl(ch))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Plans workset import operations against existing user worksets and reserved non-user worksets
        /// using mutable case-insensitive batch state with first-wins alias claiming.
        /// </summary>
        public static WorksetImportPlan PlanImport(
            IEnumerable<WorksetModel>? requestedWorksets,
            IEnumerable<string>? existingUserWorksetNames,
            IEnumerable<string>? reservedNonUserWorksetNames = null)
        {
            var steps = new List<WorksetImportPlanStep>();
            var warnings = new List<string>();

            if (requestedWorksets == null)
            {
                return new WorksetImportPlan(steps, warnings);
            }

            var currentUserWorksets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (existingUserWorksetNames != null)
            {
                foreach (string? name in existingUserWorksetNames)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        string trimmed = name!.Trim();
                        if (!currentUserWorksets.ContainsKey(trimmed))
                        {
                            currentUserWorksets[trimmed] = trimmed;
                        }
                    }
                }
            }

            var reservedNonUserSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (reservedNonUserWorksetNames != null)
            {
                foreach (string? name in reservedNonUserWorksetNames)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        reservedNonUserSet.Add(name!.Trim());
                    }
                }
            }

            var processedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var claimedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (WorksetModel? model in requestedWorksets)
            {
                if (model == null)
                {
                    continue;
                }

                string targetName = model.Name?.Trim() ?? string.Empty;
                if (!IsValidWorksetName(targetName))
                {
                    string reason = $"Skipped invalid workset name '{model.Name ?? string.Empty}'.";
                    warnings.Add(reason);
                    steps.Add(new WorksetImportPlanStep(
                        WorksetImportActionKind.SkipInvalid,
                        model,
                        targetName,
                        null,
                        model.Visibility,
                        reason));
                    continue;
                }

                if (reservedNonUserSet.Contains(targetName))
                {
                    string reason = $"Skipped '{targetName}': collides with a reserved non-user workset.";
                    warnings.Add(reason);
                    steps.Add(new WorksetImportPlanStep(
                        WorksetImportActionKind.SkipInvalid,
                        model,
                        targetName,
                        null,
                        model.Visibility,
                        reason));
                    continue;
                }

                if (!processedTargets.Add(targetName))
                {
                    string reason = $"Skipped duplicate workset '{targetName}' in import batch.";
                    warnings.Add(reason);
                    steps.Add(new WorksetImportPlanStep(
                        WorksetImportActionKind.SkipInvalid,
                        model,
                        targetName,
                        null,
                        model.Visibility,
                        reason));
                    continue;
                }

                if (currentUserWorksets.TryGetValue(targetName, out string? existingName))
                {
                    steps.Add(new WorksetImportPlanStep(
                        WorksetImportActionKind.UpdateExisting,
                        model,
                        targetName,
                        existingName,
                        model.Visibility));
                    continue;
                }

                string? alias = string.IsNullOrWhiteSpace(model.Alias) ? null : model.Alias!.Trim();
                if (alias != null)
                {
                    if (reservedNonUserSet.Contains(alias))
                    {
                        warnings.Add($"Alias '{alias}' for '{targetName}' is a reserved non-user workset and cannot be renamed; '{targetName}' will be created instead.");
                    }
                    else if (currentUserWorksets.TryGetValue(alias, out string? existingAliasName))
                    {
                        currentUserWorksets.Remove(existingAliasName);
                        currentUserWorksets[targetName] = targetName;
                        claimedAliases.Add(alias);

                        steps.Add(new WorksetImportPlanStep(
                            WorksetImportActionKind.RenameAlias,
                            model,
                            targetName,
                            existingAliasName,
                            model.Visibility));
                        continue;
                    }
                    else if (claimedAliases.Contains(alias))
                    {
                        warnings.Add($"Alias '{alias}' for '{targetName}' was already claimed earlier in this batch; '{targetName}' will be created instead.");
                    }
                }

                currentUserWorksets[targetName] = targetName;
                steps.Add(new WorksetImportPlanStep(
                    WorksetImportActionKind.Create,
                    model,
                    targetName,
                    null,
                    model.Visibility));
            }

            return new WorksetImportPlan(steps, warnings);
        }
    }
}
