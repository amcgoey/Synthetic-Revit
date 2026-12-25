using System;
using System.Windows;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Shared dark-themed dialog displaying execution KPIs, phase timings, searchable grouped
    /// detail rows, failure notices, truncation notices, and Markdown export.
    /// </summary>
    public partial class ExecutionSummaryWindow : Window
    {
        /// <summary>
        /// Gets the ViewModel driving this execution summary dialog.
        /// </summary>
        public ExecutionSummaryViewModel ViewModel { get; }

        /// <summary>
        /// Initializes a new instance of <see cref="ExecutionSummaryWindow"/> using a configured ViewModel.
        /// </summary>
        /// <param name="viewModel">The execution summary presentation ViewModel.</param>
        /// <param name="parentHandle">Optional parent Revit or modeless window handle.</param>
        public ExecutionSummaryWindow(ExecutionSummaryViewModel viewModel, IntPtr parentHandle = default)
        {
            ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            InitializeComponent();
            DataContext = ViewModel;
            SetCurrentValue(TitleProperty, ViewModel.WindowTitle);
            ViewModel.RequestClose += OnRequestClose;
            Closed += OnWindowClosed;
            RevitWindowHelper.SetOwner(this, parentHandle);
        }

        private void OnRequestClose()
        {
            Close();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            ViewModel.RequestClose -= OnRequestClose;
            Closed -= OnWindowClosed;
        }
    }
}
