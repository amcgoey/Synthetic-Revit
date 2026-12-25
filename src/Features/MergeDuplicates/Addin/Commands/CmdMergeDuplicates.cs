using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.MergeDuplicates.Adapters;
using Synthetic.Features.MergeDuplicates.Services;
using Synthetic.Features.MergeDuplicates.ViewModels;
using Synthetic.Features.MergeDuplicates.Views;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates.Commands
{
    /// <summary>
    /// Revit command to scan a project model for duplicate elements and display the modeless Merge Duplicates UI.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CmdMergeDuplicates : IExternalCommand
    {
        private static MergeDuplicatesWindow? _windowInstance;
        private static Document? _pinnedDocument;

        /// <summary>
        /// Executes the merge duplicates command.
        /// </summary>
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication uiapp = commandData.Application;
                Document? doc = uiapp.ActiveUIDocument?.Document;
                if (doc == null)
                {
                    message = "No active document found.";
                    return Result.Failed;
                }

                var promptService = new WindowsUserPromptService();

                if (doc.IsFamilyDocument)
                {
                    promptService.ShowMessage(
                        "Duplicate Merging is only supported in project documents, not family documents.",
                        "Merge Duplicates");
                    return Result.Succeeded;
                }

                if (_windowInstance != null && _windowInstance.IsLoaded)
                {
                    if (_pinnedDocument != null && _pinnedDocument.IsValidObject)
                    {
                        if (_windowInstance.WindowState == WindowState.Minimized)
                        {
                            _windowInstance.WindowState = WindowState.Normal;
                        }

                        _windowInstance.Activate();
                        _windowInstance.Focus();
                        return Result.Succeeded;
                    }

                    // Pinned document closed: tear down stale session before opening a fresh one.
                    _windowInstance.Close();
                    _windowInstance = null;
                    _pinnedDocument = null;
                }

                // 1. Fast synchronous initial harvest
                var initialAdapter = new RevitMergeDuplicatesAdapter(doc, uiapp.ActiveUIDocument);
                IReadOnlyList<ElementModel> candidates = initialAdapter.HarvestAllCandidates(CancellationToken.None);
                ObservableCollection<DuplicateClusterModel> clusters =
                    MergeAnalysisEngine.BuildClustersFromModels(candidates, CancellationToken.None);

                if (clusters.Count == 0)
                {
                    promptService.ShowMessage(
                        "No duplicate clusters found in the project.",
                        "Merge Duplicates");
                    return Result.Succeeded;
                }

                foreach (DuplicateClusterModel cluster in clusters)
                {
                    MergeAnalysisEngine.RunDeepScan(cluster, CancellationToken.None);
                    MergeAnalysisEngine.GenerateRecommendations(cluster);
                }

                // 2. Pure DI wiring for modeless session
                var dispatcher = new CoalescedExternalEventDispatcher<IMergeDuplicatesAdapter>(
                    (app, pinnedDoc) => new RevitMergeDuplicatesAdapter(pinnedDoc, app.ActiveUIDocument),
                    pinnedDocument: doc,
                    bindingMode: DocumentBindingMode.PinnedDocument,
                    cancelOnDispose: true,
                    handlerName: "Merge Duplicates");

                MergeDuplicatesWindow? window = null;
                Func<IntPtr> resolveOwnerHandle = () =>
                {
                    if (window != null && window.IsLoaded)
                    {
                        IntPtr windowHandle = new WindowInteropHelper(window).Handle;
                        if (windowHandle != IntPtr.Zero)
                        {
                            return windowHandle;
                        }
                    }

                    return uiapp.MainWindowHandle != IntPtr.Zero
                        ? uiapp.MainWindowHandle
                        : RevitWindowHelper.MainWindowHandle;
                };

                var dialogService = new WindowsMergeDuplicatesDialogService(uiapp.MainWindowHandle);
                var executionSummaryDialogService = new SuppressibleExecutionSummaryDialogService(
                    () => ProgressCoordinator.SuppressUI,
                    new WindowsExecutionSummaryDialogService(resolveOwnerHandle));
                var fileDialogService = new WindowsFileDialogService();

                var vm = new MergeDuplicatesViewModel(
                    dispatcher,
                    dialogService,
                    promptService,
                    executionSummaryDialogService,
                    fileDialogService,
                    clusters);

                window = new MergeDuplicatesWindow(uiapp.MainWindowHandle)
                {
                    DataContext = vm
                };

                _windowInstance = window;
                _pinnedDocument = doc;

                window.Closed += (s, e) =>
                {
                    vm.Dispose();
                    dispatcher.Dispose();
                    window.DataContext = null;

                    if (ReferenceEquals(_windowInstance, window))
                    {
                        _windowInstance = null;
                        _pinnedDocument = null;
                    }
                };

                window.Show();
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
