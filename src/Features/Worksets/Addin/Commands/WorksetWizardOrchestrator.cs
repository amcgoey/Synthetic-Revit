using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.Commands
{
    /// <summary>
    /// Shared Addin orchestration for launching <see cref="WorksetWizardWindow"/> and executing atomic Save &amp; Import batches.
    /// </summary>
    internal static class WorksetWizardOrchestrator
    {
        internal static WorksetWizardResult ShowWizardDialog(
            Document doc,
            IntPtr mainWindowHandle,
            WorksetSettings currentSettings,
            bool isDashboardMode)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (currentSettings == null) throw new ArgumentNullException(nameof(currentSettings));

            WorksetWizardSourceContext sourceContext = WorksetWizardSourceResolver.Resolve(doc, currentSettings);
            var wizardVm = new WorksetWizardViewModel(
                currentSettings,
                sourceContext,
                new WindowsFileDialogService(),
                new ExcelWorksetWorkbookReader(),
                isDashboardMode: isDashboardMode,
                isWorkshared: doc.IsWorkshared);

            WorksetWizardResult? wizardResult = null;
            wizardVm.CloseRequested += result => wizardResult = result;

            var wizardWindow = new WorksetWizardWindow(mainWindowHandle)
            {
                DataContext = wizardVm
            };

            bool? dialogResult = wizardWindow.ShowDialog();
            if (dialogResult != true || wizardResult == null || !wizardResult.Confirmed)
            {
                return WorksetWizardResult.Cancelled();
            }

            return wizardResult;
        }

        internal static WorksetImportOutcome ExecuteSaveAndImport(
            Document doc,
            WorksetSettings settingsToSave,
            IEnumerable<WorksetModel> selectedWorksets)
        {
            if (selectedWorksets == null) throw new ArgumentNullException(nameof(selectedWorksets));
            return ExecuteSaveAndImport(
                doc,
                settingsToSave,
                d => WorksetUtil.ApplyImport(d, selectedWorksets));
        }

        internal static WorksetImportOutcome ExecuteSaveAndImport(
            Document doc,
            WorksetSettings settingsToSave,
            Func<Document, WorksetImportOutcome> importAction)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (settingsToSave == null) throw new ArgumentNullException(nameof(settingsToSave));
            if (importAction == null) throw new ArgumentNullException(nameof(importAction));
            if (!doc.IsWorkshared)
            {
                throw new InvalidOperationException("Document is not workshared.");
            }

            WorksetImportOutcome? outcome = null;
            doc.ExecuteCommittedBatchGroup("Save and Import Worksets", () =>
            {
                doc.ExecuteTransaction(
                    $"Save Synthetic {settingsToSave.ModuleKey} Settings",
                    FailurePipelines.ObserveOnly(),
                    () => SettingsManager.SaveInTransaction(doc, settingsToSave));

                doc.ExecuteTransaction(
                    "Import Worksets",
                    FailurePipelines.ObserveOnly(),
                    () => outcome = importAction(doc));
            });

            // Only clear cache after the TransactionGroup assimilates so a rollback never poisons cached settings.
            SettingsManager.ClearCache(doc);

            return outcome ?? new WorksetImportOutcome(
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>());
        }
    }
}
