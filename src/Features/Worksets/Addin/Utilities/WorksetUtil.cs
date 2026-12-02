using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Synthetic.Features.Worksets.Models;

using RevitDoc = Autodesk.Revit.DB.Document;
using revitWorkset = Autodesk.Revit.DB.Workset;

namespace Synthetic.Features.Worksets.Utilities
{
    /// <summary>
    /// Transaction-agnostic utilities for querying and mutating Revit worksets inside an active Revit transaction.
    /// </summary>
    public class WorksetUtil
    {
        /// <summary>
        /// Dictionary of WorksetModels keyed case-insensitively by Workset Name.
        /// </summary>
        public Dictionary<string, WorksetModel> Worksets { get; set; }

        /// <summary>
        /// Initializes a new empty <see cref="WorksetUtil"/> instance.
        /// </summary>
        public WorksetUtil()
        {
            Worksets = new Dictionary<string, WorksetModel>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Adds a <see cref="WorksetModel"/> to this collection.
        /// </summary>
        public WorksetUtil Add(WorksetModel workset)
        {
            if (workset == null) throw new ArgumentNullException(nameof(workset));
            Worksets[workset.Name] = workset;
            return this;
        }

        /// <summary>
        /// Gets the workset names in this collection.
        /// </summary>
        public List<string> Names()
        {
            return Worksets.Keys.ToList();
        }

        /// <summary>
        /// Filters this collection to only include worksets matching <paramref name="filters"/>.
        /// </summary>
        public WorksetUtil Filter(List<string> filters)
        {
            if (filters == null) throw new ArgumentNullException(nameof(filters));

            var filteredWorksets = new Dictionary<string, WorksetModel>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in filters)
            {
                if (name != null && Worksets.TryGetValue(name, out WorksetModel? model))
                {
                    filteredWorksets[model.Name] = model;
                }
            }

            Worksets = filteredWorksets;
            return this;
        }

        /// <summary>
        /// Applies a planned workset import (create, alias-rename, existing-workset default visibility update)
        /// inside an already-open Revit transaction (<see cref="RevitDoc.IsModifiable"/> must be <c>true</c>).
        /// </summary>
        public static WorksetImportOutcome ApplyImport(RevitDoc doc, IEnumerable<WorksetModel> worksets)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (worksets == null) throw new ArgumentNullException(nameof(worksets));
            if (!doc.IsWorkshared)
            {
                throw new InvalidOperationException("Document is not workshared.");
            }
            if (!doc.IsModifiable)
            {
                throw new InvalidOperationException("WorksetUtil.ApplyImport requires an open Revit transaction (doc.IsModifiable must be true).");
            }

            var userWorksetsByName = new Dictionary<string, revitWorkset>(StringComparer.OrdinalIgnoreCase);
            var reservedNonUserNames = new List<string>();

            using (var collector = new FilteredWorksetCollector(doc))
            {
                foreach (revitWorkset existing in collector)
                {
                    if (existing.Kind == WorksetKind.UserWorkset)
                    {
                        if (!userWorksetsByName.ContainsKey(existing.Name))
                        {
                            userWorksetsByName[existing.Name] = existing;
                        }
                    }
                    else
                    {
                        reservedNonUserNames.Add(existing.Name);
                    }
                }
            }

            WorksetImportPlan plan = WorksetImportPlanner.PlanImport(
                worksets,
                userWorksetsByName.Keys,
                reservedNonUserNames);

            var created = new List<string>();
            var renamed = new List<string>();
            var updated = new List<string>();
            var skipped = new List<string>();
            var warnings = new List<string>(plan.Warnings);

            using (WorksetDefaultVisibilitySettings defaultVisibility = WorksetDefaultVisibilitySettings.GetWorksetDefaultVisibilitySettings(doc))
            {
                foreach (WorksetImportPlanStep step in plan.Steps)
                {
                    switch (step.Action)
                    {
                        case WorksetImportActionKind.Create:
                        {
                            revitWorkset createdWorkset = revitWorkset.Create(doc, step.TargetName);
                            defaultVisibility.SetWorksetVisibility(createdWorkset.Id, step.Visibility);
                            userWorksetsByName[step.TargetName] = createdWorkset;
                            created.Add(step.TargetName);
                            break;
                        }

                        case WorksetImportActionKind.RenameAlias:
                        {
                            if (step.SourceWorksetName != null &&
                                userWorksetsByName.TryGetValue(step.SourceWorksetName, out revitWorkset? aliasWorkset))
                            {
                                WorksetTable.RenameWorkset(doc, aliasWorkset.Id, step.TargetName);
                                defaultVisibility.SetWorksetVisibility(aliasWorkset.Id, step.Visibility);
                                userWorksetsByName.Remove(step.SourceWorksetName);
                                userWorksetsByName[step.TargetName] = aliasWorkset;
                                renamed.Add($"{step.SourceWorksetName} -> {step.TargetName}");
                            }
                            else
                            {
                                skipped.Add(step.TargetName);
                                warnings.Add($"Skipped alias rename for '{step.TargetName}': source workset '{step.SourceWorksetName}' was not found.");
                            }
                            break;
                        }

                        case WorksetImportActionKind.UpdateExisting:
                        {
                            if (step.SourceWorksetName != null &&
                                userWorksetsByName.TryGetValue(step.SourceWorksetName, out revitWorkset? existingWorkset))
                            {
                                defaultVisibility.SetWorksetVisibility(existingWorkset.Id, step.Visibility);
                                updated.Add(existingWorkset.Name);
                            }
                            else
                            {
                                skipped.Add(step.TargetName);
                                warnings.Add($"Skipped existing workset '{step.TargetName}': user workset was not found.");
                            }
                            break;
                        }

                        case WorksetImportActionKind.SkipInvalid:
                        {
                            string label = string.IsNullOrWhiteSpace(step.TargetName) ? step.Model.Name : step.TargetName;
                            skipped.Add(label);
                            break;
                        }
                    }
                }
            }

            return new WorksetImportOutcome(created, renamed, updated, skipped, warnings);
        }

        /// <summary>
        /// Creates or updates worksets from a <see cref="WorksetUtil"/> collection inside an active transaction.
        /// </summary>
        public static Dictionary<string, revitWorkset>? Create(RevitDoc doc, WorksetUtil worksets)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (worksets == null) throw new ArgumentNullException(nameof(worksets));

            WorksetImportOutcome outcome = ApplyImport(doc, worksets.Worksets.Values);
            if (outcome.AppliedCount == 0)
            {
                return null;
            }

            var result = new Dictionary<string, revitWorkset>(StringComparer.OrdinalIgnoreCase);
            foreach (WorksetModel model in worksets.Worksets.Values)
            {
                revitWorkset? ws = GetByName(model.Name, doc);
                if (ws != null)
                {
                    result[model.Name] = ws;
                }
            }

            return result.Count > 0 ? result : null;
        }

        /// <summary>
        /// Creates or updates a single workset inside an active transaction.
        /// </summary>
        public static Dictionary<string, revitWorkset>? Create(RevitDoc doc, string name, bool visible = true, string alias = "", string description = "")
        {
            var worksets = new WorksetUtil();
            worksets.Add(new WorksetModel(name, visible, alias, description));
            return Create(doc, worksets);
        }

        /// <summary>
        /// Retrieves the user workset with the given name (case-insensitive).
        /// </summary>
        public static revitWorkset? GetByName(string name, RevitDoc doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            string trimmed = name.Trim();
            using (var collector = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
            {
                foreach (revitWorkset workset in collector)
                {
                    if (string.Equals(workset.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        return workset;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Retrieves the workset with the given <see cref="WorksetId"/>.
        /// </summary>
        public static revitWorkset GetByWorksetId(WorksetId worksetId, RevitDoc doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            return doc.GetWorksetTable().GetWorkset(worksetId);
        }

        /// <summary>
        /// Retrieves the workset with the given UniqueId.
        /// </summary>
        public static revitWorkset GetByWorksetUniqueId(Guid worksetUniqueId, RevitDoc doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            return doc.GetWorksetTable().GetWorkset(worksetUniqueId);
        }

        /// <summary>
        /// Retrieves all elements belonging to a specific workset in the document.
        /// </summary>
        public static IList<Element> GetElementsOnWorkset(revitWorkset workset, RevitDoc document)
        {
            if (workset == null) throw new ArgumentNullException(nameof(workset));
            if (document == null) throw new ArgumentNullException(nameof(document));

            using (var elementCollector = new FilteredElementCollector(document))
            using (var elementWorksetFilter = new ElementWorksetFilter(workset.Id, false))
            {
                return elementCollector.WherePasses(elementWorksetFilter).ToElements();
            }
        }

        /// <summary>
        /// Retrieves all user worksets from a document, excluding view and family worksets.
        /// </summary>
        public static List<revitWorkset> GetUserWorksets(RevitDoc doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            using (var collector = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
            {
                return collector.ToList();
            }
        }
    }
}
