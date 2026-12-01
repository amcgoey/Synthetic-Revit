using System;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Features.StandardsManagement.Views;
using Synthetic.Platform.UI;

namespace Synthetic.Features.StandardsManagement.Services
{
    /// <summary>
    /// WPF implementation of <see cref="IStandardsDialogService"/> injecting <c>MainWindowHandle</c> as dialog owner.
    /// </summary>
    public sealed class WindowsStandardsDialogService : IStandardsDialogService
    {
        private readonly IntPtr _mainWindowHandle;

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsStandardsDialogService"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">Owner Revit main window handle.</param>
        public WindowsStandardsDialogService(IntPtr mainWindowHandle)
        {
            _mainWindowHandle = mainWindowHandle;
        }

        /// <inheritdoc />
        public bool? ShowDocumentPicker(SelectRevitDocumentViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            var window = new SelectRevitDocumentWindow(viewModel, _mainWindowHandle);
            try
            {
                if (System.Windows.Application.Current?.MainWindow != null)
                {
                    window.Owner = System.Windows.Application.Current.MainWindow;
                }
            }
            catch
            {
                // Ignore if Application.Current is unavailable
            }

            return window.ShowDialog();
        }

        /// <inheritdoc />
        public bool? ShowNestedDataEditor(NestedDataEditorViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            var window = new NestedDataEditorWindow(_mainWindowHandle, viewModel);
            try
            {
                if (_mainWindowHandle == IntPtr.Zero && System.Windows.Application.Current?.MainWindow != null)
                {
                    window.Owner = System.Windows.Application.Current.MainWindow;
                }
            }
            catch
            {
                // Ignore if Application.Current is unavailable
            }

            return window.ShowDialog();
        }

        /// <inheritdoc />
        public bool? ShowMergeTargetDialog(SingleItemSelectionViewModel<QueueItemModel> viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            var window = new SingleItemSelectionWindow(_mainWindowHandle)
            {
                DataContext = viewModel
            };
            try
            {
                if (_mainWindowHandle == IntPtr.Zero && System.Windows.Application.Current?.MainWindow != null)
                {
                    window.Owner = System.Windows.Application.Current.MainWindow;
                }
            }
            catch
            {
                // Ignore if Application.Current is unavailable
            }

            return window.ShowDialog();
        }

        /// <inheritdoc />
        public void ShowImportSummary(ImportSummaryViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            var window = new ImportSummaryWindow(_mainWindowHandle, viewModel);
            try
            {
                if (_mainWindowHandle == IntPtr.Zero && System.Windows.Application.Current?.MainWindow != null)
                {
                    window.Owner = System.Windows.Application.Current.MainWindow;
                }
            }
            catch
            {
                // Ignore if Application.Current is unavailable
            }

            window.ShowDialog();
        }
    }
}
