using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Features.TilesViewer.Views;
using RevitApplication = Autodesk.Revit.ApplicationServices.Application;

namespace Synthetic.Features.TilesViewer.Adapters
{
    /// <summary>
    /// Bridges Revit <c>Application.DocumentChanged</c> and <c>Application.DocumentClosing</c>
    /// events to a modeless <see cref="TilesViewerWindow"/> and <see cref="TilesViewerCoordinator"/>,
    /// ensuring Revit API objects are never touched from <c>Window.Closed</c>.
    /// </summary>
    public sealed class TilesViewerDocumentEventBridge
    {
        private TilesViewerWindow? _window;
        private TilesViewerCoordinator? _coordinator;
        private Document? _pinnedDocument;
        private bool _isClosed;
        private bool _isSubscribed;
        private int _suppressDocumentChangedDepth;

        public TilesViewerDocumentEventBridge(
            TilesViewerWindow window,
            TilesViewerCoordinator coordinator,
            Document pinnedDocument)
        {
            _window = window ?? throw new ArgumentNullException(nameof(window));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _pinnedDocument = pinnedDocument ?? throw new ArgumentNullException(nameof(pinnedDocument));
        }

        public bool IsClosed => _isClosed;
        public bool IsSubscribed => _isSubscribed;

        /// <summary>
        /// Subscribes to <c>DocumentChanged</c> and <c>DocumentClosing</c> in Revit API context.
        /// </summary>
        public void Subscribe(RevitApplication application)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (_isClosed || _isSubscribed)
            {
                return;
            }

            application.DocumentChanged += OnDocumentChanged;
            application.DocumentClosing += OnDocumentClosing;
            _isSubscribed = true;
        }

        /// <summary>
        /// Unsubscribes from Revit application events while executing in Revit API context.
        /// </summary>
        public void UnsubscribeInRevitContext(RevitApplication application)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (!_isSubscribed)
            {
                return;
            }

            application.DocumentChanged -= OnDocumentChanged;
            application.DocumentClosing -= OnDocumentClosing;
            _isSubscribed = false;
        }

        /// <summary>
        /// Marks the viewer window closed and clears strong references without touching Revit API objects.
        /// </summary>
        public void MarkWindowClosed()
        {
            _isClosed = true;
            _window = null;
            _coordinator = null;
            _pinnedDocument = null;
        }

        /// <summary>
        /// Temporarily suppresses <c>DocumentChanged</c> dirty notifications while viewer-initiated
        /// geolocation persistence transactions execute on the Revit API thread.
        /// </summary>
        public IDisposable BeginSuppressDocumentChanged()
        {
            _suppressDocumentChangedDepth++;
            return new SuppressionScope(this);
        }

        private sealed class SuppressionScope : IDisposable
        {
            private TilesViewerDocumentEventBridge? _owner;

            public SuppressionScope(TilesViewerDocumentEventBridge owner)
            {
                _owner = owner;
            }

            public void Dispose()
            {
                if (_owner != null)
                {
                    if (_owner._suppressDocumentChangedDepth > 0)
                    {
                        _owner._suppressDocumentChangedDepth--;
                    }

                    _owner = null;
                }
            }
        }

        private void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
        {
            if (_suppressDocumentChangedDepth > 0)
            {
                return;
            }
            if (_isClosed)
            {
                if (sender is RevitApplication app)
                {
                    UnsubscribeInRevitContext(app);
                }

                return;
            }

            Document? pinned = _pinnedDocument;
            Document? changedDoc = e.GetDocument();
            if (pinned == null || changedDoc == null || !changedDoc.Equals(pinned))
            {
                return;
            }

            TilesViewerWindow? window = _window;
            TilesViewerCoordinator? coordinator = _coordinator;
            if (window == null || coordinator == null)
            {
                return;
            }

            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_isClosed)
                {
                    coordinator.NotifyDocumentChanged();
                }
            }));
        }

        private void OnDocumentClosing(object? sender, DocumentClosingEventArgs e)
        {
            if (_isClosed)
            {
                if (sender is RevitApplication closedApp)
                {
                    UnsubscribeInRevitContext(closedApp);
                }

                return;
            }

            Document? pinned = _pinnedDocument;
            if (pinned == null || e.Document == null || !e.Document.Equals(pinned))
            {
                return;
            }

            if (sender is RevitApplication closingApp)
            {
                UnsubscribeInRevitContext(closingApp);
            }

            TilesViewerWindow? window = _window;
            MarkWindowClosed();

            if (window == null)
            {
                return;
            }

            if (window.Dispatcher.CheckAccess())
            {
                window.CloseWithoutPrompt();
            }
            else
            {
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (window.IsLoaded)
                    {
                        window.CloseWithoutPrompt();
                    }
                }));
            }
        }
    }
}
