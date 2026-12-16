using System;
using System.Windows;
using System.Windows.Threading;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Synthetic.Features.TilesViewer.Adapters;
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
        private static TilesViewerCoordinator? _coordinatorInstance;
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
                            if (_windowInstance.WindowState == WindowState.Minimized)
                            {
                                _windowInstance.WindowState = WindowState.Normal;
                            }

                            _windowInstance.Activate();
                            _windowInstance.Focus();
                            return Result.Succeeded;
                        }

                        bool switchDoc = promptService.ConfirmAction(
                            $"3D Tiles Viewer is currently open for '{_pinnedDocument.Title}'. Close it and open '{doc.Title}' instead?",
                            "Switch 3D Tiles Viewer Document");

                        if (!switchDoc)
                        {
                            if (_windowInstance.WindowState == WindowState.Minimized)
                            {
                                _windowInstance.WindowState = WindowState.Normal;
                            }

                            _windowInstance.Activate();
                            _windowInstance.Focus();
                            return Result.Succeeded;
                        }
                    }

                    _windowInstance.Close();
                    _windowInstance = null;
                    _coordinatorInstance = null;
                    _pinnedDocument = null;
                }

                var dispatcher = new CoalescedExternalEventDispatcher<IRevitTilesViewerAdapter>(
                    (app, pinnedDoc) => new RevitTilesViewerAdapter(pinnedDoc),
                    pinnedDocument: doc,
                    bindingMode: DocumentBindingMode.PinnedDocument,
                    handlerName: "3D Tiles Viewer",
                    faultMessageRedactor: faultMsg => SecretRedactor.Redact(
                        faultMsg,
                        WorkstationGoogleMapsConfigProvider.Shared.GetConfig().ApiKey));

                TilesViewerWindow? window = null;
                var host = new WebView2TilesViewerHost(element => window?.SetHostContent(element));
                var coordinator = new TilesViewerCoordinator(dispatcher, host, WorkstationGoogleMapsConfigProvider.Shared);

                window = new TilesViewerWindow(uiapp.MainWindowHandle, dispatcher)
                {
                    DataContext = coordinator
                };

                var dirtyTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(500)
                };
                dirtyTimer.Tick += (_, __) =>
                {
                    dirtyTimer.Stop();
                    _coordinatorInstance?.MarkDocumentDirty();
                };

                void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
                {
                    Document? changedDoc = e.GetDocument();
                    if (_pinnedDocument != null && changedDoc != null &&
                        (ReferenceEquals(_pinnedDocument, changedDoc) || _pinnedDocument.Equals(changedDoc)))
                    {
                        window?.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            dirtyTimer.Stop();
                            dirtyTimer.Start();
                        }));
                    }
                }

                void OnDocumentClosing(object? sender, DocumentClosingEventArgs e)
                {
                    if (_pinnedDocument != null && e.Document != null &&
                        (ReferenceEquals(_pinnedDocument, e.Document) || _pinnedDocument.Equals(e.Document)))
                    {
                        window?.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            window?.Close();
                        }));
                    }
                }

                uiapp.Application.DocumentChanged += OnDocumentChanged;
                uiapp.Application.DocumentClosing += OnDocumentClosing;

                window.Closed += (_, __) =>
                {
                    dirtyTimer.Stop();
                    uiapp.Application.DocumentChanged -= OnDocumentChanged;
                    uiapp.Application.DocumentClosing -= OnDocumentClosing;
                    _windowInstance = null;
                    _coordinatorInstance = null;
                    _pinnedDocument = null;
                };

                _windowInstance = window;
                _coordinatorInstance = coordinator;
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
    }
}
