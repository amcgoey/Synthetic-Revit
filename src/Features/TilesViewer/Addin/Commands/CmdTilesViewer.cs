using System;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Services;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Features.TilesViewer.Views;
using Synthetic.Platform.GoogleMaps;
using Synthetic.Platform.UI;

namespace Synthetic.Features.TilesViewer.Commands
{
    /// <summary>
    /// External command launching the single-per-session modeless 3D Tiles Viewer window.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CmdTilesViewer : IExternalCommand
    {
        private static TilesViewerWindow? _windowInstance;
        private static TilesViewerDocumentEventBridge? _eventBridge;
        private static Document? _pinnedDocument;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication uiapp = commandData.Application;
                Document? doc = uiapp.ActiveUIDocument?.Document;
                if (doc == null || !doc.IsValidObject)
                {
                    message = "No active document found.";
                    return Result.Failed;
                }

                IUserPromptService promptService = new SuppressibleUserPromptService(
                    () => ProgressCoordinator.SuppressUI,
                    new WindowsUserPromptService());

                if (doc.IsFamilyDocument)
                {
                    promptService.ShowMessage(
                        "3D Tiles Viewer is only supported in Revit project documents (.rvt), not family documents (.rfa).",
                        "3D Tiles Viewer");
                    return Result.Succeeded;
                }

                GoogleMapsRuntimeConfig config = WorkstationGoogleMapsConfigProvider.Shared.GetConfig();
                if (!config.IsConfigured)
                {
                    promptService.ShowMessage(
                        "No Google Maps API key is configured on this workstation (SYNTHETIC_GOOGLE_MAPS_API_KEY or HKLM\\SOFTWARE\\Synthetic\\GoogleMaps).",
                        "3D Tiles Viewer");
                    return Result.Succeeded;
                }

                if (_windowInstance != null && _windowInstance.IsLoaded)
                {
                    if (_pinnedDocument != null && _pinnedDocument.IsValidObject)
                    {
                        if (ReferenceEquals(_pinnedDocument, doc) || _pinnedDocument.Equals(doc))
                        {
                            RestoreAndFocusWindow(_windowInstance);
                            return Result.Succeeded;
                        }

                        TilesViewerCoordinator? existingCoordinator = _windowInstance.DataContext as TilesViewerCoordinator;
                        if (existingCoordinator != null)
                        {
                            Document pinnedDocToSave = _pinnedDocument;
                            bool switched = existingCoordinator.TrySwitchDocument(
                                pinnedDocToSave.Title,
                                doc.Title,
                                () =>
                                {
                                    _eventBridge?.UnsubscribeInRevitContext(uiapp.Application);
                                    _eventBridge = null;
                                },
                                () => _windowInstance.CloseWithoutPrompt(),
                                request => RevitPinnedDocumentSaveHelper.Save(
                                    pinnedDocToSave,
                                    request,
                                    suppressDocumentChanged: () => _eventBridge?.BeginSuppressDocumentChanged() ?? NoOpDisposable.Instance));

                            if (!switched)
                            {
                                RestoreAndFocusWindow(_windowInstance);
                                return Result.Succeeded;
                            }
                        }
                        else
                        {
                            bool switchDoc = promptService.ConfirmAction(
                                $"3D Tiles Viewer is currently open for '{_pinnedDocument.Title}'. Close it and open '{doc.Title}' instead?",
                                "Switch 3D Tiles Viewer Document");

                            if (!switchDoc)
                            {
                                RestoreAndFocusWindow(_windowInstance);
                                return Result.Succeeded;
                            }

                            _eventBridge?.UnsubscribeInRevitContext(uiapp.Application);
                            _eventBridge = null;
                            _windowInstance.CloseWithoutPrompt();
                        }
                    }
                    else
                    {
                        _eventBridge?.UnsubscribeInRevitContext(uiapp.Application);
                        _eventBridge = null;
                        _windowInstance.CloseWithoutPrompt();
                    }

                    _windowInstance = null;
                    _pinnedDocument = null;
                }

                _eventBridge?.UnsubscribeInRevitContext(uiapp.Application);
                _eventBridge = null;

                TilesViewerDocumentEventBridge? bridge = null;
                var dispatcher = new CoalescedExternalEventDispatcher<IRevitTilesViewerAdapter>(
                    (app, pinnedDoc) => new RevitTilesViewerAdapter(
                        pinnedDoc,
                        suppressDocumentChanged: () => bridge?.BeginSuppressDocumentChanged() ?? NoOpDisposable.Instance,
                        uiDocument: app.ActiveUIDocument != null &&
                                    app.ActiveUIDocument.Document != null &&
                                    app.ActiveUIDocument.Document.Equals(pinnedDoc)
                            ? app.ActiveUIDocument
                            : null),
                    pinnedDocument: doc,
                    bindingMode: DocumentBindingMode.PinnedDocument,
                    handlerName: "3D Tiles Viewer",
                    faultMessageRedactor: faultMsg => SecretRedactor.Redact(
                        faultMsg,
                        WorkstationGoogleMapsConfigProvider.Shared.GetConfig().ApiKey));

                TilesViewerWindow? window = null;
                Func<IntPtr> resolveOwnerHandle = () =>
                {
                    if (window != null && window.IsLoaded)
                    {
                        IntPtr viewerHandle = new WindowInteropHelper(window).Handle;
                        if (viewerHandle != IntPtr.Zero)
                        {
                            return viewerHandle;
                        }
                    }

                    return uiapp.MainWindowHandle != IntPtr.Zero
                        ? uiapp.MainWindowHandle
                        : RevitWindowHelper.MainWindowHandle;
                };

                var selectionService = new SuppressibleSingleItemSelectionService(
                    () => ProgressCoordinator.SuppressUI,
                    new WindowsSingleItemSelectionService(resolveOwnerHandle));
                var textInputPromptService = new SuppressibleTextInputPromptService(
                    () => ProgressCoordinator.SuppressUI,
                    new WindowsTextInputPromptService(resolveOwnerHandle));
                var folderDialogService = new SuppressibleFolderDialogService(
                    () => ProgressCoordinator.SuppressUI,
                    new WindowsFolderDialogService(resolveOwnerHandle));
                var exportCompletionDialogService = new SuppressibleExportCompletionDialogService(
                    () => ProgressCoordinator.SuppressUI,
                    new WindowsExportCompletionDialogService(resolveOwnerHandle));
                var host = new WebView2TilesViewerHost(element => window?.SetHostContent(element));
                TilesViewerUserPrefsStore? userPrefsStore = ProgressCoordinator.SuppressUI
                    ? null
                    : new TilesViewerUserPrefsStore();
                var coordinator = new TilesViewerCoordinator(
                    dispatcher,
                    host,
                    WorkstationGoogleMapsConfigProvider.Shared,
                    promptService: promptService,
                    quotaGuard: WorkstationGoogleMapsServices.SharedQuotaGuard,
                    selectionService: selectionService,
                    textInputPromptService: textInputPromptService,
                    userPrefsStore: userPrefsStore,
                    folderDialogService: folderDialogService,
                    exportCompletionDialogService: exportCompletionDialogService);

                window = new TilesViewerWindow(uiapp.MainWindowHandle, dispatcher)
                {
                    DataContext = coordinator
                };

                bridge = new TilesViewerDocumentEventBridge(window, coordinator, doc);
                bridge.Subscribe(uiapp.Application);

                window.Closed += (_, __) =>
                {
                    bridge.MarkWindowClosed();
                    _windowInstance = null;
                    _pinnedDocument = null;
                };

                _windowInstance = window;
                _eventBridge = bridge;
                _pinnedDocument = doc;

                window.Show();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message + "\n" + ex.StackTrace;
                return Result.Failed;
            }
        }

        private static void RestoreAndFocusWindow(TilesViewerWindow window)
        {
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            window.Activate();
            window.Focus();
        }

        private sealed class NoOpDisposable : IDisposable
        {
            public static readonly NoOpDisposable Instance = new NoOpDisposable();
            public void Dispose() { }
        }
    }
}
