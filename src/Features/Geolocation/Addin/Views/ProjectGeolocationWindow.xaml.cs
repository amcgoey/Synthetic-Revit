using System;
using System.ComponentModel;
using System.Windows;
using Synthetic.Features.Geolocation.ViewModels;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Geolocation.Views
{
    /// <summary>
    /// Interaction logic for ProjectGeolocationWindow.xaml.
    /// </summary>
    public partial class ProjectGeolocationWindow : Window
    {
        private ProjectGeolocationViewModel? _boundViewModel;

        /// <summary>
        /// Initializes a new instance of the <see cref="ProjectGeolocationWindow"/> class.
        /// </summary>
        public ProjectGeolocationWindow(IntPtr mainWindowHandle)
        {
            InitializeComponent();
            RevitWindowHelper.SetOwner(this, mainWindowHandle);
            Loaded += OnLoaded;
            Closing += OnWindowClosing;
            Closed += OnWindowClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is ProjectGeolocationViewModel vm && !ReferenceEquals(_boundViewModel, vm))
            {
                _boundViewModel = vm;
                _boundViewModel.RequestClose += OnRequestClose;
            }
        }

        private void OnRequestClose(bool dialogResult)
        {
            DialogResult = dialogResult;
            Close();
        }

        private void OnWindowClosing(object? sender, CancelEventArgs e)
        {
            if (_boundViewModel != null && !_boundViewModel.TryHandleWindowClosing())
            {
                e.Cancel = true;
            }
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            if (_boundViewModel != null)
            {
                _boundViewModel.RequestClose -= OnRequestClose;
                _boundViewModel = null;
            }

            Loaded -= OnLoaded;
            Closing -= OnWindowClosing;
            Closed -= OnWindowClosed;
        }
    }
}
