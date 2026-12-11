using System.IO;
using Autodesk.Revit.DB;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;

namespace Synthetic.Features.Worksets.Utilities
{
    /// <summary>
    /// Resolves the three workbook source card descriptors for <see cref="WorksetWizardViewModel"/>
    /// from the active Revit <see cref="Document"/> and draft <see cref="WorksetSettings"/>.
    /// </summary>
    internal static class WorksetWizardSourceResolver
    {
        public static WorksetWizardSourceContext Resolve(Document? doc, WorksetSettings? draftSettings)
        {
            WorksetSourceCardDescriptor firmwide = ResolveFirmwideCard();
            WorksetSourceCardDescriptor project = ResolveProjectFolderCard(doc);
            WorksetSourceCardDescriptor custom = ResolveCustomCard(draftSettings, project);

            return new WorksetWizardSourceContext(firmwide, project, custom);
        }

        private static WorksetSourceCardDescriptor ResolveFirmwideCard()
        {
            WorksetSettings firmwideDefaults = SettingsManager.GetFirmwideDefault<WorksetSettings>();
            string file = !string.IsNullOrWhiteSpace(firmwideDefaults.WorksetFile)
                ? firmwideDefaults.WorksetFile!
                : "SyntheticWorksets.xlsx";
            string directory = !string.IsNullOrWhiteSpace(firmwideDefaults.WorksetPath)
                ? firmwideDefaults.WorksetPath!.Trim()
                : Config.addinPath;
            string fullPath = Path.Combine(directory, file);

            return File.Exists(fullPath)
                ? WorksetSourceCardDescriptor.Ready(
                    WorksetWorkbookSourceKind.FirmwideStandard,
                    "Firmwide Standard",
                    file,
                    null,
                    fullPath)
                : WorksetSourceCardDescriptor.MissingFile(
                    WorksetWorkbookSourceKind.FirmwideStandard,
                    "Firmwide Standard",
                    file,
                    null,
                    fullPath);
        }

        private static WorksetSourceCardDescriptor ResolveProjectFolderCard(Document? doc)
        {
            if (doc == null || !doc.IsValidObject)
            {
                return WorksetSourceCardDescriptor.Unavailable(
                    WorksetWorkbookSourceKind.ProjectFolder,
                    "Project Folder",
                    WorksetSourceStatus.Unsaved,
                    "Unsaved",
                    "Requires saved project");
            }

            if (doc.IsModelInCloud)
            {
                return WorksetSourceCardDescriptor.Unavailable(
                    WorksetWorkbookSourceKind.ProjectFolder,
                    "Project Folder",
                    WorksetSourceStatus.CloudModel,
                    "Cloud Model",
                    "Unavailable for cloud models");
            }

            string? docFilePath = DocumentUtil.GetFilePath(doc);
            string? folderPath = DocumentUtil.GetFolderPath(doc);

            if (string.IsNullOrWhiteSpace(docFilePath) || string.IsNullOrWhiteSpace(folderPath))
            {
                return WorksetSourceCardDescriptor.Unavailable(
                    WorksetWorkbookSourceKind.ProjectFolder,
                    "Project Folder",
                    WorksetSourceStatus.Unsaved,
                    "Unsaved",
                    "Requires saved project");
            }

            string projectName = Path.GetFileNameWithoutExtension(docFilePath);
            string fileName = $"{projectName} Worksets.xlsx";
            string fullPath = Path.Combine(folderPath!, fileName);

            return File.Exists(fullPath)
                ? WorksetSourceCardDescriptor.Ready(
                    WorksetWorkbookSourceKind.ProjectFolder,
                    "Project Folder",
                    fileName,
                    folderPath,
                    fullPath)
                : WorksetSourceCardDescriptor.MissingFile(
                    WorksetWorkbookSourceKind.ProjectFolder,
                    "Project Folder",
                    fileName,
                    folderPath,
                    fullPath);
        }

        private static WorksetSourceCardDescriptor ResolveCustomCard(
            WorksetSettings? draftSettings,
            WorksetSourceCardDescriptor projectCard)
        {
            if (draftSettings == null
                || string.IsNullOrWhiteSpace(draftSettings.WorksetPath)
                || string.IsNullOrWhiteSpace(draftSettings.WorksetFile))
            {
                return WorksetSourceCardDescriptor.Unselected(
                    WorksetWorkbookSourceKind.CustomLocation,
                    "Custom Location");
            }

            if (projectCard.IsAvailable
                && string.Equals(projectCard.WorksetPath, draftSettings.WorksetPath, System.StringComparison.OrdinalIgnoreCase)
                && string.Equals(projectCard.WorksetFile, draftSettings.WorksetFile, System.StringComparison.OrdinalIgnoreCase))
            {
                return WorksetSourceCardDescriptor.Unselected(
                    WorksetWorkbookSourceKind.CustomLocation,
                    "Custom Location");
            }

            string fullPath = Path.Combine(draftSettings.WorksetPath!, draftSettings.WorksetFile!);
            return File.Exists(fullPath)
                ? WorksetSourceCardDescriptor.Ready(
                    WorksetWorkbookSourceKind.CustomLocation,
                    "Custom Location",
                    draftSettings.WorksetFile!,
                    draftSettings.WorksetPath,
                    fullPath)
                : WorksetSourceCardDescriptor.MissingFile(
                    WorksetWorkbookSourceKind.CustomLocation,
                    "Custom Location",
                    draftSettings.WorksetFile!,
                    draftSettings.WorksetPath,
                    fullPath);
        }
    }
}
