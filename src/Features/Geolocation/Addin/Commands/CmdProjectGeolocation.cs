using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.Geolocation.Services;
using Synthetic.Features.Geolocation.ViewModels;
using Synthetic.Features.Geolocation.Views;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Geolocation.Commands
{
    /// <summary>
    /// External command launching the Project Geolocation dialog from the Site &amp; Geolocation ribbon panel.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CmdProjectGeolocation : IExternalCommand
    {
        /// <summary>
        /// Executes the Project Geolocation command.
        /// </summary>
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication uiapp = commandData.Application;
                UIDocument? uidoc = uiapp.ActiveUIDocument;
                Document? doc = uidoc?.Document;

                if (doc == null)
                {
                    message = "No active document found.";
                    return Result.Failed;
                }

                if (doc.IsFamilyDocument)
                {
                    if (!ProgressCoordinator.SuppressUI)
                    {
                        Autodesk.Revit.UI.TaskDialog.Show(
                            "Project Geolocation",
                            "Project Geolocation is only supported in Revit project documents (.rvt), not family documents (.rfa).");
                    }

                    return Result.Succeeded;
                }

                var adapter = new RevitGeolocationAdapter(doc);
                IUserPromptService promptService = new SuppressibleUserPromptService(
                    () => ProgressCoordinator.SuppressUI,
                    new WindowsUserPromptService());

                var acquirePicker = new WindowsGeolocationAcquirePicker(uiapp.MainWindowHandle);

                var vm = new ProjectGeolocationViewModel(adapter, promptService, acquirePicker);
                var window = new ProjectGeolocationWindow(uiapp.MainWindowHandle)
                {
                    DataContext = vm
                };

                window.ShowDialog();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message + "\n" + ex.StackTrace;
                return Result.Failed;
            }
        }
    }
}
