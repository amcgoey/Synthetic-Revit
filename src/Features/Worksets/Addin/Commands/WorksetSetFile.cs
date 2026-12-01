using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Worksets.Commands
{
    /// <summary>
    /// Configures the workset Excel workbook and group settings and persists them to Extensible Storage.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class WorksetSetFile : IExternalCommand
    {
        /// <summary>
        /// Execute a Revit Command.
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

            Document doc = uidoc.Document;
            WorksetSettings currentSettings = SettingsManager.Get<WorksetSettings>(doc);
            WorksetWizardSourceContext sourceContext = WorksetWizardSourceResolver.Resolve(doc, currentSettings);

            var wizardVm = new WorksetWizardViewModel(
                currentSettings,
                sourceContext,
                new WindowsFileDialogService(),
                new ExcelWorksetWorkbookReader(),
                isDashboardMode: false);

            WorksetWizardResult? wizardResult = null;
            wizardVm.CloseRequested += result => wizardResult = result;

            var wizardWindow = new WorksetWizardWindow(uiapp.MainWindowHandle)
            {
                DataContext = wizardVm
            };

            bool? dialogResult = wizardWindow.ShowDialog();
            if (dialogResult != true || wizardResult == null || !wizardResult.Confirmed || wizardResult.Settings == null)
            {
                return Result.Cancelled;
            }

            return ExecuteSave(doc, wizardResult.Settings);
        }

        internal static Result ExecuteSave(Document doc, WorksetSettings? settingsToSave)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            if (settingsToSave == null)
            {
                return Result.Cancelled;
            }

            SettingsManager.Save(doc, settingsToSave);
            return Result.Succeeded;
        }
    }
}
