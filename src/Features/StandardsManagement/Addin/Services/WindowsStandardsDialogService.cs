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
            TryAssignOwner(window, onlyWhenZeroHandle: false);

            return window.ShowDialog();
        }

        /// <inheritdoc />
        public bool? ShowNestedDataEditor(NestedDataEditorViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            var window = new NestedDataEditorWindow(_mainWindowHandle, viewModel);
            TryAssignOwner(window, onlyWhenZeroHandle: true);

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
            TryAssignOwner(window, onlyWhenZeroHandle: true);

            return window.ShowDialog();
        }

        /// <inheritdoc />
        public void ShowImportSummary(ImportSummaryViewModel viewModel)
        {
            if (viewModel == null) throw new ArgumentNullException(nameof(viewModel));

            var window = new ImportSummaryWindow(_mainWindowHandle, viewModel);
            TryAssignOwner(window, onlyWhenZeroHandle: true);

            window.ShowDialog();
        }

        private void TryAssignOwner(System.Windows.Window window, bool onlyWhenZeroHandle)
        {
            if (onlyWhenZeroHandle && _mainWindowHandle != IntPtr.Zero)
            {
                return;
            }

            try
            {
                if (System.Windows.Application.Current?.MainWindow != null)
                {
                    window.Owner = System.Windows.Application.Current.MainWindow;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Unable to assign dialog owner: {ex.Message}");
            }
        }
    }
}
