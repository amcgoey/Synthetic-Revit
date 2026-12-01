using System.Collections.ObjectModel;
using System.Linq;

using Synthetic.Platform.Revit;
using Synthetic.Platform.UI;
using Synthetic.Features.StandardsManagement;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// ViewModel for the import summary view, summarizing the results of an import operation.
    /// </summary>
    public class ImportSummaryViewModel : ViewModelBase
    {
        /// <summary>
        /// Gets the collection of import log items.
        /// </summary>
        public ObservableCollection<ImportLogItem> LogItems { get; }

        /// <summary>
        /// Gets the count of items that were created during import.
        /// </summary>
        public int CreatedCount => LogItems.Count(item => item.Action == "Created");

        /// <summary>
        /// Gets the count of items that were updated during import.
        /// </summary>
        public int UpdatedCount => LogItems.Count(item => item.Action == "Updated");

        /// <summary>
        /// Gets the count of items that were renamed during import.
        /// </summary>
        public int RenamedCount => LogItems.Count(item => item.Action == "Renamed");

        /// <summary>
        /// Gets the count of items that were unchanged during import.
        /// </summary>
        public int UnchangedCount => LogItems.Count(item => item.Action == "Unchanged");

        private readonly IFileDialogService? _dialogService;

        /// <summary>
        /// Gets the count of failed or rolled-back import operations.
        /// </summary>
        public int ErrorsCount => LogItems.Count(item =>
            item.Action == StandardsPipelineConstants.ActionFailed ||
            item.Action == StandardsPipelineConstants.ActionRolledBack);

        /// <summary>
        /// Gets the failure processing report captured during execution.
        /// </summary>
        public FailureProcessingReport FailureReport { get; }

        /// <summary>
        /// Gets the recorded failure and suppressed warning telemetry records.
        /// </summary>
        public ObservableCollection<FailureRecord> FailureRecords { get; }

        /// <summary>
        /// Gets the count of recorded warnings and failures in <see cref="FailureReport"/>.
        /// </summary>
        public int WarningsCount => FailureRecords.Count;

        /// <summary>
        /// Gets a value indicating whether any failure or warning telemetry records were captured.
        /// </summary>
        public bool HasWarnings => FailureRecords.Count > 0;

        /// <summary>
        /// Gets the command to export the execution log to a markdown file.
        /// </summary>
        public System.Windows.Input.ICommand ExportLogCommand { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ImportSummaryViewModel"/> class.
        /// </summary>
        /// <param name="logItems">The list of import log items to summarize.</param>
        /// <param name="dialogService">The dialog service for choosing file save paths.</param>
        /// <param name="failureReport">Optional failure processing report captured during execution.</param>
        public ImportSummaryViewModel(
            ObservableCollection<ImportLogItem> logItems,
            IFileDialogService? dialogService = null,
            FailureProcessingReport? failureReport = null)
        {
            LogItems = logItems;
            _dialogService = dialogService;
            FailureReport = failureReport ?? new FailureProcessingReport();
            FailureRecords = new ObservableCollection<FailureRecord>(FailureReport.Records);
            ExportLogCommand = new RelayCommand(ExecuteExportLog, CanExecuteExportLog);
        }

        /// <summary>
        /// Generates a formatted markdown report from the summary log items and failure telemetry.
        /// </summary>
        public string GenerateMarkdown()
        {
            return StandardsReportGenerator.GenerateMarkdown(LogItems, FailureReport);
        }

        private void ExecuteExportLog(object parameter)
        {
            if (_dialogService == null) return;

            string? path = _dialogService.SaveFileDialog("Markdown Files (*.md)|*.md", "Export Execution Log", "ExecutionSummary.md");
            if (!string.IsNullOrEmpty(path))
            {
                try
                {
                    string markdown = GenerateMarkdown();
                    System.IO.File.WriteAllText(path, markdown);
                }
                catch (System.Exception ex)
                {
                    System.Console.WriteLine($"Failed to write markdown log: {ex.Message}");
                }
            }
        }

        private bool CanExecuteExportLog(object parameter)
        {
            return _dialogService != null && LogItems != null && LogItems.Count > 0;
        }
    }
}
