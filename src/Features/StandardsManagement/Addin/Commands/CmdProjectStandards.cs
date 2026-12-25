using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using Synthetic.Features.StandardsManagement;
using Synthetic.Features.StandardsManagement.Adapters;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Features.StandardsManagement.Views;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;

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

                // Initialize ViewModel with Pure DI services and coalesced ExternalEvent dispatcher
                var fileDialog = new WindowsFileDialogService();
                var guardrail = new WindowsGuardrailPromptService();
                var exportService = new StandardsExportService(guardrail, fileDialog);
                var userPromptService = new WindowsUserPromptService();
                var findReplaceService = new FindReplaceService();
                var serializationEngine = new StandardSerializationEngine();
                var orchestrator = new StandardsExtractionOrchestrator(new RevitIdentityService(), serializationEngine);
                var pocoIdentityService = new PocoIdentityService();
                var pipeline = new StandardsExecutionPipeline(serializationEngine, exportService, new RevitFamilyEnforcer(serializationEngine));

                ActiveDocumentContext initialContext = new RevitStandardsManagementAdapter(
                    uiapp,
                    uiapp.ActiveUIDocument?.Document,
                    serializationEngine,
                    orchestrator,
                    pipeline).GetActiveDocumentContext();

                var standardsDispatcher = new CoalescedExternalEventDispatcher<IStandardsManagementAdapter>(
                    (app, activeDoc) => new RevitStandardsManagementAdapter(app, activeDoc, serializationEngine, orchestrator, pipeline),
                    bindingMode: DocumentBindingMode.ActiveDocument,
                    cancelOnDispose: true,
                    handlerName: "Synthetic Project Standards Dispatcher");
                var standardsDialogService = new WindowsStandardsDialogService(uiapp.MainWindowHandle);

                ProjectStandardsDashboardWindow? window = null;
                Func<IntPtr> resolveOwnerHandle = () =>
                {
                    if (window != null && window.IsLoaded)
                    {
                        IntPtr handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                        if (handle != IntPtr.Zero)
                        {
                            return handle;
                        }
                    }

                    return uiapp.MainWindowHandle != IntPtr.Zero
                        ? uiapp.MainWindowHandle
                        : RevitWindowHelper.MainWindowHandle;
                };
                IExecutionSummaryDialogService executionSummaryDialogService = new SuppressibleExecutionSummaryDialogService(
                    () => ProgressCoordinator.SuppressUI,
                    new WindowsExecutionSummaryDialogService(resolveOwnerHandle));

                var vm = new ProjectStandardsDashboardViewModel(
                    standardsDispatcher,
                    standardsDialogService,
                    executionSummaryDialogService,
                    fileDialog,
                    exportService,
                    userPromptService,
                    findReplaceService,
                    pocoIdentityService,
                    initialContext);

                window = new ProjectStandardsDashboardWindow(uiapp.MainWindowHandle) { DataContext = vm };
                _windowInstance = window;

                // Clear instance reference and dispose resources on close to allow reopening later
                window.Closed += (s, e) =>
                {
                    vm.Dispose();
                    standardsDispatcher.Dispose();
                    window.DataContext = null;
                    if (ReferenceEquals(_windowInstance, window))
                    {
                        _windowInstance = null;
                    }
                };

                window.Show(); // Modeless execution!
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
