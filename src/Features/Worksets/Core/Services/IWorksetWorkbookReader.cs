using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Features.Worksets.Services
{
    /// <summary>
    /// Typed status for reading a workset workbook via <see cref="IWorksetWorkbookReader"/>.
    /// </summary>
    public enum WorksetWorkbookReadStatus
    {
        Success,
        FileNotFound,
        WorksheetNotFound,
        ComError
    }

    /// <summary>
    /// Typed outcome returned by <see cref="IWorksetWorkbookReader"/>.
    /// </summary>
    public sealed class WorksetWorkbookReadResult
    {
        /// <summary>
        /// Gets the read outcome status.
        /// </summary>
        public WorksetWorkbookReadStatus Status { get; }

        /// <summary>
        /// Gets a value indicating whether the read succeeded.
        /// </summary>
        public bool IsSuccess => Status == WorksetWorkbookReadStatus.Success;

        /// <summary>
        /// Gets the worksheet names discovered in the workbook.
        /// </summary>
        public IReadOnlyList<string> WorksheetNames { get; }

        /// <summary>
        /// Gets the raw cell matrix read from the target worksheet.
        /// </summary>
        public IReadOnlyList<IReadOnlyList<object>> Cells { get; }

        /// <summary>
        /// Gets the error message when <see cref="IsSuccess"/> is <c>false</c>.
        /// </summary>
        public string? ErrorMessage { get; }

        private WorksetWorkbookReadResult(
            WorksetWorkbookReadStatus status,
            IReadOnlyList<string> worksheetNames,
            IReadOnlyList<IReadOnlyList<object>> cells,
            string? errorMessage)
        {
            Status = status;
            WorksheetNames = worksheetNames;
            Cells = cells;
            ErrorMessage = errorMessage;
        }

        /// <summary>
        /// Creates a successful workbook read result.
        /// </summary>
        public static WorksetWorkbookReadResult Success(
            IReadOnlyList<string> worksheetNames,
            IReadOnlyList<IReadOnlyList<object>> cells)
        {
            return new WorksetWorkbookReadResult(
                WorksetWorkbookReadStatus.Success,
                worksheetNames ?? Array.Empty<string>(),
                cells ?? Array.Empty<IReadOnlyList<object>>(),
                null);
        }

        /// <summary>
        /// Creates a missing-file result.
        /// </summary>
        public static WorksetWorkbookReadResult FileNotFound(string filePath)
        {
            return new WorksetWorkbookReadResult(
                WorksetWorkbookReadStatus.FileNotFound,
                Array.Empty<string>(),
                Array.Empty<IReadOnlyList<object>>(),
                $"Workset file not found: '{filePath}'.");
        }

        /// <summary>
        /// Creates a missing-worksheet result.
        /// </summary>
        public static WorksetWorkbookReadResult WorksheetNotFound(string? worksheetName, IReadOnlyList<string> availableWorksheets)
        {
            return new WorksetWorkbookReadResult(
                WorksetWorkbookReadStatus.WorksheetNotFound,
                availableWorksheets ?? Array.Empty<string>(),
                Array.Empty<IReadOnlyList<object>>(),
                $"Workset group '{worksheetName}' was not found in the workbook.");
        }

        /// <summary>
        /// Creates a COM/read-failure result.
        /// </summary>
        public static WorksetWorkbookReadResult ComError(string errorMessage)
        {
            return new WorksetWorkbookReadResult(
                WorksetWorkbookReadStatus.ComError,
                Array.Empty<string>(),
                Array.Empty<IReadOnlyList<object>>(),
                string.IsNullOrWhiteSpace(errorMessage) ? "Failed to read Excel workbook." : errorMessage);
        }
    }

    /// <summary>
    /// Serialized, read-only reader for workset Excel workbooks returning typed outcomes.
    /// </summary>
    public interface IWorksetWorkbookReader
    {
        /// <summary>
        /// Reads a worksheet from the specified workbook synchronously.
        /// </summary>
        WorksetWorkbookReadResult ReadWorksheet(string filePath, string? worksheetName, CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads a worksheet from the specified workbook asynchronously.
        /// </summary>
        Task<WorksetWorkbookReadResult> ReadWorksheetAsync(string filePath, string? worksheetName, CancellationToken cancellationToken = default);
    }
}
