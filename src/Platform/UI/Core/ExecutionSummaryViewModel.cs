using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Presentation ViewModel for the shared <c>ExecutionSummaryWindow</c>, supporting KPI cards,
    /// collapsible phase timings, searchable and status-filterable grouped detail rows,
    /// failure notices, truncation notices, and configurable Markdown export.
    /// </summary>
    public class ExecutionSummaryViewModel : ViewModelBase
    {
        /// <summary>
        /// Sentinel status filter value matching all rows regardless of status.
        /// </summary>
        public const string AllStatusesFilter = "All";

        /// <summary>
        /// Default Markdown filename used by <see cref="ExportLogCommand"/>.
        /// </summary>
        public const string DefaultExportFileName = "ExecutionSummary.md";

        private readonly IFileDialogService? _fileDialogService;
        private readonly Func<ExecutionSummaryViewModel, string> _markdownFormatter;
        private readonly Action<string, string> _writeFileAction;

        private string _statusFilter = AllStatusesFilter;
        private string _searchText = string.Empty;
        private IReadOnlyList<ExecutionSummaryRow> _filteredRows;
        private string? _errorMessage;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExecutionSummaryViewModel"/> class.
        /// </summary>
        public ExecutionSummaryViewModel(
            string windowTitle,
            string headerTitle,
            string summaryText,
            IEnumerable<SummaryKpiCard>? kpiCards = null,
            IEnumerable<ExecutionSummaryRow>? rows = null,
            IEnumerable<ExecutionPhaseMetric>? phaseMetrics = null,
            IEnumerable<ExecutionFailureNotice>? failureNotices = null,
            IFileDialogService? fileDialogService = null,
            string defaultFileName = DefaultExportFileName,
            Func<ExecutionSummaryViewModel, string>? markdownFormatter = null,
            Action<string, string>? writeFileAction = null,
            int truncatedItemCount = 0,
            string? truncatedNotice = null)
        {
            WindowTitle = windowTitle ?? string.Empty;
            HeaderTitle = headerTitle ?? string.Empty;
            SummaryText = summaryText ?? string.Empty;
            KpiCards = NormalizeList(kpiCards);
            Rows = NormalizeList(rows);
            PhaseMetrics = NormalizeList(phaseMetrics);
            FailureNotices = NormalizeList(failureNotices);

            TruncatedItemCount = Math.Max(0, truncatedItemCount);
            TruncatedNotice = BuildTruncatedNotice(TruncatedItemCount, truncatedNotice);

            long totalTicks = 0;
            for (int i = 0; i < PhaseMetrics.Count; i++)
            {
                totalTicks += PhaseMetrics[i].Duration.Ticks;
            }
            TotalDuration = TimeSpan.FromTicks(totalTicks);

            StatusOptions = BuildStatusOptions(Rows);
            _filteredRows = Rows;

            _fileDialogService = fileDialogService;
            DefaultFileName = string.IsNullOrWhiteSpace(defaultFileName) ? DefaultExportFileName : defaultFileName;
            _markdownFormatter = markdownFormatter ?? ExecutionSummaryMarkdownFormatter.Format;
            _writeFileAction = writeFileAction ?? File.WriteAllText;

            ExportLogCommand = new RelayCommand(_ => ExecuteExportLog(), _ => CanExecuteExportLog());
            CloseCommand = new RelayCommand(_ => RequestClose?.Invoke());
        }

        /// <summary>
        /// Gets the dialog window title.
        /// </summary>
        public string WindowTitle { get; }

        /// <summary>
        /// Gets the primary header text displayed at the top of the dialog.
        /// </summary>
        public string HeaderTitle { get; }

        /// <summary>
        /// Gets the concise summary line describing the execution run.
        /// </summary>
        public string SummaryText { get; }

        /// <summary>
        /// Gets the count of itemized rows omitted due to capping.
        /// </summary>
        public int TruncatedItemCount { get; }

        /// <summary>
        /// Gets the truncation banner message displayed when itemized entries were omitted.
        /// </summary>
        public string TruncatedNotice { get; }

        /// <summary>
        /// Gets a value indicating whether <see cref="TruncatedNotice"/> is populated.
        /// </summary>
        public bool HasTruncatedNotice => !string.IsNullOrWhiteSpace(TruncatedNotice);

        /// <summary>
        /// Gets the KPI summary cards (typically 3–5 cards).
        /// </summary>
        public IReadOnlyList<SummaryKpiCard> KpiCards { get; }

        /// <summary>
        /// Gets optional phase timing metrics.
        /// </summary>
        public IReadOnlyList<ExecutionPhaseMetric> PhaseMetrics { get; }

        /// <summary>
        /// Gets a value indicating whether <see cref="PhaseMetrics"/> contains any entries.
        /// </summary>
        public bool HasPhaseMetrics => PhaseMetrics.Count > 0;

        /// <summary>
        /// Gets the cumulative duration summed across <see cref="PhaseMetrics"/>.
        /// </summary>
        public TimeSpan TotalDuration { get; }

        /// <summary>
        /// Gets the collapsible header label for the phase-timings section.
        /// </summary>
        public string PhaseMetricsHeader => PhaseMetrics.Count == 0
            ? "Phase Timings"
            : TotalDuration > TimeSpan.Zero
                ? $"Phase Timings ({PhaseMetrics.Count} phases — {ExecutionSummaryMarkdownFormatter.FormatDuration(TotalDuration)})"
                : $"Phase Timings ({PhaseMetrics.Count} phases)";

        /// <summary>
        /// Gets all execution detail rows prior to filtering.
        /// </summary>
        public IReadOnlyList<ExecutionSummaryRow> Rows { get; }

        /// <summary>
        /// Gets the failure and warning notices captured during execution.
        /// </summary>
        public IReadOnlyList<ExecutionFailureNotice> FailureNotices { get; }

        /// <summary>
        /// Gets a value indicating whether <see cref="FailureNotices"/> contains any entries.
        /// </summary>
        public bool HasWarnings => FailureNotices.Count > 0;

        /// <summary>
        /// Gets the number of captured failure or warning notices.
        /// </summary>
        public int WarningsCount => FailureNotices.Count;

        /// <summary>
        /// Gets the available status filter choices beginning with <see cref="AllStatusesFilter"/>.
        /// </summary>
        public IReadOnlyList<string> StatusOptions { get; }

        /// <summary>
        /// Gets or sets the selected status filter (<see cref="AllStatusesFilter"/> matches all rows).
        /// </summary>
        public string StatusFilter
        {
            get => _statusFilter;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? AllStatusesFilter : value;
                if (SetProperty(ref _statusFilter, normalized))
                {
                    ApplyFilters();
                }
            }
        }

        /// <summary>
        /// Gets or sets the case-insensitive search query matched across
        /// <see cref="ExecutionSummaryRow.GroupKey"/>, <see cref="ExecutionSummaryRow.Category"/>,
        /// <see cref="ExecutionSummaryRow.ItemName"/>, and <see cref="ExecutionSummaryRow.Details"/>.
        /// </summary>
        public string SearchText
        {
            get => _searchText;
            set
            {
                string normalized = value ?? string.Empty;
                if (SetProperty(ref _searchText, normalized))
                {
                    ApplyFilters();
                }
            }
        }

        /// <summary>
        /// Gets the filtered rows snapshot. Replaced atomically on each filter pass with a single
        /// <c>PropertyChanged</c> notification.
        /// </summary>
        public IReadOnlyList<ExecutionSummaryRow> FilteredRows => _filteredRows;

        /// <summary>
        /// Gets the default filename pre-populated in the save file dialog.
        /// </summary>
        public string DefaultFileName { get; }

        /// <summary>
        /// Gets any formatting or file-write error message encountered during export.
        /// </summary>
        public string? ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        /// <summary>
        /// Gets a value indicating whether <see cref="ErrorMessage"/> is populated.
        /// </summary>
        public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

        /// <summary>
        /// Gets the command that exports the execution summary as a Markdown file.
        /// </summary>
        public ICommand ExportLogCommand { get; }

        /// <summary>
        /// Gets the command that closes the execution summary dialog.
        /// </summary>
        public ICommand CloseCommand { get; }

        /// <summary>
        /// Raised when the user triggers <see cref="CloseCommand"/>.
        /// </summary>
        public event Action? RequestClose;

        /// <summary>
        /// Generates the Markdown report string using the configured formatter delegate.
        /// </summary>
        public string GenerateMarkdown()
        {
            return _markdownFormatter(this);
        }

        private bool CanExecuteExportLog()
        {
            return _fileDialogService != null &&
                   (Rows.Count > 0 || PhaseMetrics.Count > 0 || FailureNotices.Count > 0);
        }

        private void ExecuteExportLog()
        {
            if (_fileDialogService == null)
            {
                return;
            }

            string? path = _fileDialogService.SaveFileDialog(
                "Markdown Files (*.md)|*.md",
                "Export Execution Log",
                DefaultFileName);

            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            ErrorMessage = null;
            try
            {
                string markdown = _markdownFormatter(this);
                _writeFileAction(path!, markdown);
            }
            catch (IOException ex)
            {
                ErrorMessage = $"Could not export execution log: {ex.Message}";
            }
            catch (UnauthorizedAccessException ex)
            {
                ErrorMessage = $"Could not export execution log: {ex.Message}";
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Could not format execution log: {ex.Message}";
            }
        }

        private void ApplyFilters()
        {
            bool filterByStatus = !string.Equals(_statusFilter, AllStatusesFilter, StringComparison.OrdinalIgnoreCase);
            string query = _searchText.Trim();
            bool filterBySearch = query.Length > 0;

            if (!filterByStatus && !filterBySearch)
            {
                _filteredRows = Rows.ToList().AsReadOnly();
                OnPropertyChanged(nameof(FilteredRows));
                return;
            }

            var matches = new List<ExecutionSummaryRow>(Rows.Count);
            for (int i = 0; i < Rows.Count; i++)
            {
                ExecutionSummaryRow row = Rows[i];

                if (filterByStatus &&
                    !string.Equals(row.ActionOrStatus, _statusFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (filterBySearch && !MatchesSearch(row, query))
                {
                    continue;
                }

                matches.Add(row);
            }

            _filteredRows = matches.AsReadOnly();
            OnPropertyChanged(nameof(FilteredRows));
        }

        private static bool MatchesSearch(ExecutionSummaryRow row, string query)
        {
            return ContainsIgnoreCase(row.GroupKey, query) ||
                   ContainsIgnoreCase(row.Category, query) ||
                   ContainsIgnoreCase(row.ItemName, query) ||
                   ContainsIgnoreCase(row.Details, query);
        }

        private static bool ContainsIgnoreCase(string? source, string query)
        {
            return !string.IsNullOrEmpty(source) &&
                   source!.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string BuildTruncatedNotice(int truncatedItemCount, string? explicitNotice)
        {
            if (!string.IsNullOrWhiteSpace(explicitNotice))
            {
                return explicitNotice!.Trim();
            }

            if (truncatedItemCount > 0)
            {
                return $"Showing capped itemized details; {truncatedItemCount:N0} additional swapped item(s) omitted to keep the summary responsive. All warnings and errors are retained.";
            }

            return string.Empty;
        }

        private static IReadOnlyList<string> BuildStatusOptions(IReadOnlyList<ExecutionSummaryRow> rows)
        {
            var options = new List<string> { AllStatusesFilter };
            var distinctStatuses = rows
                .Select(r => r.ActionOrStatus)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase);

            options.AddRange(distinctStatuses);
            return options.AsReadOnly();
        }

        private static IReadOnlyList<T> NormalizeList<T>(IEnumerable<T>? source) where T : class
        {
            if (source == null)
            {
                return Array.Empty<T>();
            }

            return source
                .Where(item => item != null)
                .ToList()
                .AsReadOnly();
        }
    }
}
