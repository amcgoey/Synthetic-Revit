using System;
using System.ComponentModel;
using System.Windows;
using Synthetic.Features.TilesViewer.ViewModels;
using Synthetic.Platform.UI;

namespace Synthetic.Features.TilesViewer.Views
{
    /// <summary>
    /// Modeless host window for the 3D Tiles Viewer (<see cref="TilesViewerCoordinator"/>).
    /// </summary>
    public partial class TilesViewerWindow : Window
    {
        private readonly IntPtr _revitMainWindowHandle;
        private readonly IDisposable? _dispatcherToDispose;
        private TilesViewerCoordinator? _boundCoordinator;
        private bool _bypassDirtyClosePrompt;
        private bool _isInsideOnClosing;
        private bool _isClosed;

        public TilesViewerWindow(IntPtr revitMainWindowHandle, IDisposable? dispatcherToDispose = null)
        {
            _revitMainWindowHandle = revitMainWindowHandle;
            _dispatcherToDispose = dispatcherToDispose;

            InitializeComponent();
            Loaded += OnWindowLoaded;
            Closed += OnWindowClosed;
        }

        public void SetHostContent(UIElement content)
        {
            if (content == null) throw new ArgumentNullException(nameof(content));
            ViewerHostContainer.Child = content;
        }

        /// <summary>
        /// Closes the viewer window without prompting for unsaved Locate changes.
        /// Reserved for Revit <c>DocumentClosing</c> teardown, confirmed document switches,
        /// and post-save close completion.
        /// </summary>
        public void CloseWithoutPrompt()
        {
            if (_isClosed)
            {
                return;
            }

            _bypassDirtyClosePrompt = true;
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel || _bypassDirtyClosePrompt || _isClosed)
            {
                return;
            }

            TilesViewerCoordinator? coordinator = _boundCoordinator ?? (DataContext as TilesViewerCoordinator);
            if (coordinator == null)
            {
                return;
            }

            _isInsideOnClosing = true;
            try
            {
                if (coordinator.TryHandleManualClose(ScheduleCloseWithoutPrompt, out _))
                {
                    e.Cancel = true;
                }
            }
            finally
            {
                _isInsideOnClosing = false;
            }
        }

        private void ScheduleCloseWithoutPrompt()
        {
            if (_isClosed)
            {
                return;
            }

            if (!_isInsideOnClosing && Dispatcher.CheckAccess())
            {
                CloseWithoutPrompt();
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(CloseWithoutPrompt));
            }
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is TilesViewerCoordinator coordinator && !ReferenceEquals(_boundCoordinator, coordinator))
            {
                _boundCoordinator = coordinator;
                _boundCoordinator.PinAboveRevitChanged += OnPinAboveRevitChanged;
                ApplyPinState(_boundCoordinator.PinAboveRevit);
                _boundCoordinator.InitializeSession();
            }
        }

        private void OnPinAboveRevitChanged(bool pinned)
        {
            ApplyPinState(pinned);
        }

        private void ApplyPinState(bool pinned)
        {
            if (pinned)
            {
                ShowInTaskbar = false;
                RevitWindowHelper.SetOwner(this, _revitMainWindowHandle);
            }
            else
            {
                RevitWindowHelper.ClearOwner(this);
            }
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            TilesViewerCoordinator? coordinatorToDispose = _boundCoordinator ?? (DataContext as TilesViewerCoordinator);
            if (coordinatorToDispose != null)
            {
                coordinatorToDispose.PinAboveRevitChanged -= OnPinAboveRevitChanged;
                coordinatorToDispose.Dispose();
                _boundCoordinator = null;
            }

            _dispatcherToDispose?.Dispose();
            ViewerHostContainer.Child = null;
            Loaded -= OnWindowLoaded;
            Closed -= OnWindowClosed;
        }
    }
}
