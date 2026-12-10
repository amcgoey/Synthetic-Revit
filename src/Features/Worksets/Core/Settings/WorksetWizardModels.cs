using System;
using System.Collections.Generic;
using Synthetic.Features.Worksets.Models;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.Settings
{
    /// <summary>
    /// Identifies which workbook source card is selected in <see cref="WorksetWizardViewModel"/>.
    /// </summary>
    public enum WorksetWorkbookSourceKind
    {
        FirmwideStandard,
        ProjectFolder,
        CustomLocation
    }

    /// <summary>
    /// Availability and diagnostic state for a workbook source card.
    /// </summary>
    public enum WorksetSourceStatus
    {
        Ready,
        CloudModel,
        Unsaved,
        Missing,
        Error,
        Unselected
    }

    /// <summary>
    /// Immutable descriptor for one of the three workbook source cards in the wizard.
    /// </summary>
    public sealed class WorksetSourceCardDescriptor
    {
        /// <summary>
        /// Gets the source card kind.
        /// </summary>
        public WorksetWorkbookSourceKind Kind { get; }

        /// <summary>
        /// Gets the display title of the source card.
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// Gets the Excel file name (for example, <c>SyntheticWorksets.xlsx</c>).
        /// </summary>
        public string? WorksetFile { get; }

        /// <summary>
        /// Gets the directory path to persist in <see cref="WorksetSettings.WorksetPath"/> (<c>null</c> for firmwide default).
        /// </summary>
        public string? WorksetPath { get; }

        /// <summary>
        /// Gets the full filesystem path used to read the workbook, or empty if unavailable.
        /// </summary>
        public string ResolvedFullPath { get; }

        /// <summary>
        /// Gets the display path or diagnostic hint shown inside the source card.
        /// </summary>
        public string DisplayPath { get; }

        /// <summary>
        /// Gets a value indicating whether this source card can be selected.
        /// </summary>
        public bool IsAvailable { get; }

        /// <summary>
        /// Gets the status category for badge styling.
        /// </summary>
        public WorksetSourceStatus Status { get; }

        /// <summary>
        /// Gets the short badge label shown in the source card header.
        /// </summary>
        public string StatusBadge { get; }

        private WorksetSourceCardDescriptor(
            WorksetWorkbookSourceKind kind,
            string title,
            string? worksetFile,
            string? worksetPath,
            string resolvedFullPath,
            string displayPath,
            bool isAvailable,
            WorksetSourceStatus status,
            string statusBadge)
        {
            Kind = kind;
            Title = title;
            WorksetFile = worksetFile;
            WorksetPath = worksetPath;
            ResolvedFullPath = resolvedFullPath;
            DisplayPath = displayPath;
            IsAvailable = isAvailable;
            Status = status;
            StatusBadge = statusBadge;
        }

        /// <summary>
        /// Creates an available, ready source card descriptor.
        /// </summary>
        public static WorksetSourceCardDescriptor Ready(
            WorksetWorkbookSourceKind kind,
            string title,
            string worksetFile,
            string? worksetPath,
            string resolvedFullPath,
            string? statusBadge = null)
        {
            return new WorksetSourceCardDescriptor(
                kind,
                title,
                worksetFile,
                worksetPath,
                resolvedFullPath,
                resolvedFullPath,
                true,
                WorksetSourceStatus.Ready,
                statusBadge ?? "Ready");
        }

        /// <summary>
        /// Creates a selectable source card whose file does not yet exist on disk.
        /// </summary>
        public static WorksetSourceCardDescriptor MissingFile(
            WorksetWorkbookSourceKind kind,
            string title,
            string worksetFile,
            string? worksetPath,
            string resolvedFullPath,
            string statusBadge = "Missing")
        {
            return new WorksetSourceCardDescriptor(
                kind,
                title,
                worksetFile,
                worksetPath,
                resolvedFullPath,
                resolvedFullPath,
                true,
                WorksetSourceStatus.Missing,
                statusBadge);
        }

        /// <summary>
        /// Creates an unavailable source card (for example, cloud model or unsaved project).
        /// </summary>
        public static WorksetSourceCardDescriptor Unavailable(
            WorksetWorkbookSourceKind kind,
            string title,
            WorksetSourceStatus status,
            string statusBadge,
            string displayPath)
        {
            return new WorksetSourceCardDescriptor(
                kind,
                title,
                null,
                null,
                string.Empty,
                displayPath,
                false,
                status,
                statusBadge);
        }

        /// <summary>
        /// Creates an unselected custom location card prior to browsing.
        /// </summary>
        public static WorksetSourceCardDescriptor Unselected(
            WorksetWorkbookSourceKind kind,
            string title,
            string displayPath = "No custom workbook selected")
        {
            return new WorksetSourceCardDescriptor(
                kind,
                title,
                null,
                null,
                string.Empty,
                displayPath,
                true,
                WorksetSourceStatus.Unselected,
                "Browse");
        }
    }

    /// <summary>
    /// Bundles the three source card descriptors resolved for the current Revit document and draft settings.
    /// </summary>
    public sealed class WorksetWizardSourceContext
    {
        /// <summary>
        /// Gets the Firmwide Standard source card descriptor.
        /// </summary>
        public WorksetSourceCardDescriptor FirmwideStandard { get; }

        /// <summary>
        /// Gets the Project Folder source card descriptor.
        /// </summary>
        public WorksetSourceCardDescriptor ProjectFolder { get; }

        /// <summary>
        /// Gets the Custom Location source card descriptor.
        /// </summary>
        public WorksetSourceCardDescriptor CustomLocation { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetWizardSourceContext"/> class.
        /// </summary>
        public WorksetWizardSourceContext(
            WorksetSourceCardDescriptor firmwideStandard,
            WorksetSourceCardDescriptor projectFolder,
            WorksetSourceCardDescriptor customLocation)
        {
            FirmwideStandard = firmwideStandard ?? throw new ArgumentNullException(nameof(firmwideStandard));
            ProjectFolder = projectFolder ?? throw new ArgumentNullException(nameof(projectFolder));
            CustomLocation = customLocation ?? throw new ArgumentNullException(nameof(customLocation));
        }
    }

    /// <summary>
    /// Action requested when <see cref="WorksetWizardViewModel"/> closes.
    /// </summary>
    public enum WorksetWizardAction
    {
        Cancel,
        Save,
        SaveAndImport
    }

    /// <summary>
    /// Result emitted via <see cref="WorksetWizardViewModel.CloseRequested"/> when the wizard closes.
    /// </summary>
    public sealed class WorksetWizardResult
    {
        /// <summary>
        /// Gets the action requested by the user.
        /// </summary>
        public WorksetWizardAction Action { get; }

        /// <summary>
        /// Gets a value indicating whether the user confirmed saving settings.
        /// </summary>
        public bool Confirmed => Action != WorksetWizardAction.Cancel;

        /// <summary>
        /// Gets the resulting <see cref="WorksetSettings"/> when <see cref="Confirmed"/> is <c>true</c>; otherwise <c>null</c>.
        /// </summary>
        public WorksetSettings? Settings { get; }

        /// <summary>
        /// Gets the selected workset models to import when <see cref="Action"/> is <see cref="WorksetWizardAction.SaveAndImport"/>.
        /// </summary>
        public IReadOnlyList<WorksetModel> SelectedWorksets { get; }

        private WorksetWizardResult(
            WorksetWizardAction action,
            WorksetSettings? settings,
            IReadOnlyList<WorksetModel>? selectedWorksets = null)
        {
            Action = action;
            Settings = settings;
            SelectedWorksets = selectedWorksets ?? Array.Empty<WorksetModel>();
        }

        /// <summary>
        /// Creates a confirmed save result.
        /// </summary>
        public static WorksetWizardResult Saved(WorksetSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            return new WorksetWizardResult(WorksetWizardAction.Save, settings);
        }

        /// <summary>
        /// Creates a confirmed save-and-import result.
        /// </summary>
        public static WorksetWizardResult SavedAndImport(WorksetSettings settings, IReadOnlyList<WorksetModel> selectedWorksets)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (selectedWorksets == null) throw new ArgumentNullException(nameof(selectedWorksets));
            return new WorksetWizardResult(WorksetWizardAction.SaveAndImport, settings, selectedWorksets);
        }

        /// <summary>
        /// Creates a cancelled result.
        /// </summary>
        public static WorksetWizardResult Cancelled()
        {
            return new WorksetWizardResult(WorksetWizardAction.Cancel, null);
        }
    }

    /// <summary>
    /// Display row for a parsed <see cref="WorksetModel"/> in the wizard preview/selection table.
    /// </summary>
    public sealed class WorksetWizardRow : ViewModelBase
    {
        private bool _isSelected;

        /// <summary>
        /// Gets the underlying workset model.
        /// </summary>
        public WorksetModel Model { get; }

        /// <summary>
        /// Gets the workset name.
        /// </summary>
        public string Name => Model.Name;

        /// <summary>
        /// Gets a value indicating whether the workset is visible by default.
        /// </summary>
        public bool IsDefaultVisible => Model.Visibility;

        /// <summary>
        /// Gets the formatted default visibility label (<c>Visible</c> or <c>Hidden</c>).
        /// </summary>
        public string VisibilityText => Model.Visibility ? "Visible" : "Hidden";

        /// <summary>
        /// Gets the formatted alias label or <c>—</c> when empty.
        /// </summary>
        public string AliasText => string.IsNullOrWhiteSpace(Model.Alias) ? "—" : Model.Alias!;

        /// <summary>
        /// Gets the workset description.
        /// </summary>
        public string Description => Model.Description ?? string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether this workset is selected for import.
        /// </summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetWizardRow"/> class.
        /// </summary>
        public WorksetWizardRow(WorksetModel model, bool isSelected = true)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            _isSelected = isSelected;
        }
    }
}
