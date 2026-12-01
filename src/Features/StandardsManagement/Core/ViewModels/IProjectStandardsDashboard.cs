using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// Specifies the active panel mode in the right column sub-workspace.
    /// </summary>
    public enum WorkspaceMode
    {
        Idle,
        Edit,
        Diff
    }

    /// <summary>
    /// Specifies the scope of a find and replace operation.
    /// </summary>
    public enum SearchScope
    {
        /// <summary>
        /// Search within element names.
        /// </summary>
        ElementNames,

        /// <summary>
        /// Search within parameter values.
        /// </summary>
        ParameterValues,

        /// <summary>
        /// Search within both element names and parameter values.
        /// </summary>
        Both
    }

    /// <summary>
    /// Defines the contract for the parent Project Standards Dashboard ViewModel.
    /// Breaks tight coupling and reduces Feature Envy/Inappropriate Intimacy between sub-ViewModels.
    /// </summary>
    public interface IProjectStandardsDashboard
    {
        /// <summary>
        /// Gets or sets the currently active source standard tab.
        /// </summary>
        ProjectStandardsSourceViewModel? SelectedSource { get; set; }

        /// <summary>
        /// Gets or sets the active panel mode in the right column sub-workspace.
        /// </summary>
        WorkspaceMode ActiveWorkspace { get; set; }

        /// <summary>
        /// Gets a value indicating whether an asynchronous Revit external event operation is currently pending or executing.
        /// </summary>
        bool IsBusy { get; }

        /// <summary>
        /// Gets a value indicating whether the parent dashboard has been disposed.
        /// </summary>
        bool IsDisposed { get; }

        /// <summary>
        /// Gets the staging queue collection.
        /// </summary>
        ObservableCollection<QueueItemModel> StagingQueue { get; }

        /// <summary>
        /// Gets the combined list of results from the last Run Queue execution.
        /// </summary>
        List<SerializationResultModel> LastExecutionResults { get; }

        /// <summary>
        /// Gets the find and replace utility service.
        /// </summary>
        IFindReplaceService FindReplaceService { get; }

        /// <summary>
        /// Traverses a source tree node hierarchy recursively and populates a flat list of ElementModels.
        /// </summary>
        void GetElementModelsFromHierarchy(SourceTreeItemViewModel node, List<ElementModel> list);

        /// <summary>
        /// Gathers the flat list of all checked element nodes in the active source tree.
        /// </summary>
        List<StandardElementModel> GetCheckedElements();

        /// <summary>
        /// Updates parameter value name references targeting an old name to the new name.
        /// </summary>
        void ReplaceReferences(ObjectModel oldElement, string oldName, string newName);

        /// <summary>
        /// Replaces name references targeting a list of consolidated old queue items to the new survivor name.
        /// </summary>
        void ReplaceQueueReferences(List<QueueItemModel> oldElements, string newName);
    }
}
