// THROWAWAY PROTOTYPE CODE FOR WAYFINDER #343 — DO NOT MERGE TO MAIN/DEVELOP
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Synthetic.Features.Prototype3DTilesSpike.Addin
{
    [Transaction(TransactionMode.Manual)]
    public sealed class CmdPrototype3DTilesSpike : IExternalCommand
    {
        private static Prototype3DTilesWindow? _activeWindow;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiApp = commandData.Application;
            UIDocument? uiDoc = uiApp.ActiveUIDocument;
            if (uiDoc == null)
            {
                message = "Open a Revit project before launching the 3D Tiles Prototype.";
                return Result.Failed;
            }

            if (_activeWindow != null && _activeWindow.IsLoaded)
            {
                if (_activeWindow.WindowState == System.Windows.WindowState.Minimized)
                {
                    _activeWindow.WindowState = System.Windows.WindowState.Normal;
                }
                _activeWindow.Activate();
                return Result.Succeeded;
            }

            _activeWindow = new Prototype3DTilesWindow(uiApp, uiDoc.Document);
            _activeWindow.Closed += (_, _) => _activeWindow = null;
            _activeWindow.Show();
            return Result.Succeeded;
        }
    }
}
