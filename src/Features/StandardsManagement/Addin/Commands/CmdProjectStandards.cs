using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using Synthetic.Platform.UI;
using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Features.StandardsManagement.Views;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Operations.Diffing;

namespace Synthetic.Features.StandardsManagement.Commands
{
    /// <summary>
    /// Command to display the Modeless Project Standards Dashboard window.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CmdProjectStandards : IExternalCommand
    {
        private static ProjectStandardsDashboardWindow? _windowInstance;

        /// <summary>
        /// Executes the command.
        /// </summary>
        public Result Execute(
          ExternalCommandData commandData,
          ref string message,
          ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;

            try
            {
                // If the window is already open, bring it to front
                if (_windowInstance != null && _windowInstance.IsLoaded)
                {
                    _windowInstance.Focus();
                    return Result.Succeeded;
                }

                // Initialize ViewModel with uiapp context and injected services
                var fileDialog = new WindowsFileDialogService();
                var guardrail = new WindowsGuardrailPromptService();
                var exportService = new StandardsExportService(guardrail, fileDialog);
                var userPromptService = new WindowsUserPromptService();
                var findReplaceService = new FindReplaceService();
                var serializationEngine = new StandardSerializationEngine();
                var orchestrator = new StandardsExtractionOrchestrator(new RevitIdentityService(), serializationEngine);
                var pocoIdentityService = new PocoIdentityService();
                var diffEngine = new PocoToRevitDiffEngine(new RevitIdentityService());
                var pipeline = new StandardsExecutionPipeline(serializationEngine, exportService, new RevitFamilyEnforcer(serializationEngine));

                var standardsDispatcher = new CoalescedExternalEventDispatcher<IStandardsManagementAdapter>(
                    (app, activeDoc) => new RevitStandardsManagementAdapter(app, activeDoc, null, serializationEngine, orchestrator),
                    bindingMode: DocumentBindingMode.ActiveDocument,
                    cancelOnDispose: true,
                    handlerName: "Synthetic Project Standards Dispatcher");
                var standardsDialogService = new WindowsStandardsDialogService(uiapp.MainWindowHandle);

                var vm = new ProjectStandardsDashboardViewModel(
                    uiapp,
                    fileDialog,
                    exportService,
                    null, // settings
                    userPromptService,
                    findReplaceService,
                    orchestrator,
                    pocoIdentityService,
                    diffEngine,
                    serializationEngine,
                    pipeline,
                    standardsDispatcher,
                    standardsDialogService);

                // Create external event for modeless execution
                var handler = new ProjectStandardsExternalEventHandler();
                var externalEvent = ExternalEvent.Create(handler);
                vm.SetExternalEvent(externalEvent, handler);

                // Create the modeless window instance
                _windowInstance = new ProjectStandardsDashboardWindow(uiapp.MainWindowHandle) { DataContext = vm };
                
                // Clear instance reference on close to allow reopening later
                _windowInstance.Closed += (s, e) =>
                {
                    standardsDispatcher.Dispose();
                    _windowInstance = null;
                };

                _windowInstance.Show(); // Modeless execution!
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}

