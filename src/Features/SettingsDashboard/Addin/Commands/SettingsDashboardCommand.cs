using System;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Features.SettingsDashboard.Views;
using Synthetic.Platform.UI;

namespace Synthetic.Features.SettingsDashboard.Commands
{
    /// <summary>
    /// Revit external command to display and edit the current project's configuration settings
    /// using the Unified Settings Dashboard.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class SettingsDashboardCommand : IExternalCommand
    {
        /// <summary>
        /// Executes the settings dashboard command.
        /// </summary>
        /// <param name="commandData">Revit external command data.</param>
        /// <param name="message">A message returning errors if any.</param>
        /// <param name="elements">Revit elements set.</param>
        /// <returns>Result code of the execution.</returns>
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "No active document open.";
                return Result.Failed;
            }
            Document doc = uidoc.Document;

            try
            {
                // Robustness Directive: Fetch the Revit main window handle using Process
                IntPtr mainWindowHandle = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;

                var modules = SettingsTabRegistry.Tabs
                    .Select(tab => tab.CreateViewModel(doc, mainWindowHandle))
                    .ToList();

                var viewModel = new SettingsDashboardViewModel(
                    modules,
                    () => doc.IsValidObject,
                    new WindowsUserPromptService());
                var window = new SettingsDashboardWindow(mainWindowHandle)
                {
                    DataContext = viewModel
                };

                window.ShowDialog();
                window.DataContext = null;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }

            return Result.Succeeded;
        }
    }
}
