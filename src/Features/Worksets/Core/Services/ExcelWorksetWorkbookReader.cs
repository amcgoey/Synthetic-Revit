using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Synthetic.Platform.IO;

namespace Synthetic.Features.Worksets.Services
{
    /// <summary>
    /// Raw worksheet read payload produced by the underlying Excel COM boundary.
    /// </summary>
    public sealed class WorksetWorkbookRawRead
    {
        /// <summary>
        /// Gets a value indicating whether the target worksheet was found.
        /// </summary>
        public bool WorksheetFound { get; }

        /// <summary>
        /// Gets the worksheet names present in the workbook.
        /// </summary>
        public IReadOnlyList<string> WorksheetNames { get; }

        /// <summary>
        /// Gets the raw cell matrix read from the worksheet.
        /// </summary>
        public IReadOnlyList<IReadOnlyList<object>> Cells { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetWorkbookRawRead"/> class.
        /// </summary>
        public WorksetWorkbookRawRead(
            bool worksheetFound,
            IReadOnlyList<string> worksheetNames,
            IReadOnlyList<IReadOnlyList<object>> cells)
        {
            WorksheetFound = worksheetFound;
            WorksheetNames = worksheetNames ?? Array.Empty<string>();
            Cells = cells ?? Array.Empty<IReadOnlyList<object>>();
        }
    }

    /// <summary>
    /// Thread-safe, serialized <see cref="IWorksetWorkbookReader"/> backed by read-only Excel COM interop.
    /// </summary>
    public sealed class ExcelWorksetWorkbookReader : IWorksetWorkbookReader
    {
        private static readonly SemaphoreSlim ComReadLock = new SemaphoreSlim(1, 1);
        private readonly Func<string, string?, WorksetWorkbookRawRead> _readRaw;

        /// <summary>
        /// Initializes a new instance of the <see cref="ExcelWorksetWorkbookReader"/> class using <see cref="Excel"/> COM interop.
        /// </summary>
        public ExcelWorksetWorkbookReader()
            : this(ReadViaExcelCom)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ExcelWorksetWorkbookReader"/> class with a custom raw reader delegate for testing.
        /// </summary>
        public ExcelWorksetWorkbookReader(Func<string, string?, WorksetWorkbookRawRead> readRaw)
        {
            _readRaw = readRaw ?? throw new ArgumentNullException(nameof(readRaw));
        }

        /// <inheritdoc />
        public WorksetWorkbookReadResult ReadWorksheet(string filePath, string? worksheetName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return WorksetWorkbookReadResult.FileNotFound(filePath ?? string.Empty);
            }

            ComReadLock.Wait(cancellationToken);
            try
            {
                return ExecuteLockedRead(filePath, worksheetName, cancellationToken);
            }
            finally
            {
                ComReadLock.Release();
            }
        }

        /// <inheritdoc />
        public async Task<WorksetWorkbookReadResult> ReadWorksheetAsync(string filePath, string? worksheetName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return WorksetWorkbookReadResult.FileNotFound(filePath ?? string.Empty);
            }

            await ComReadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => ExecuteLockedRead(filePath, worksheetName, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                ComReadLock.Release();
            }
        }

        private WorksetWorkbookReadResult ExecuteLockedRead(string filePath, string? worksheetName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!File.Exists(filePath))
            {
                return WorksetWorkbookReadResult.FileNotFound(filePath);
            }

            try
            {
                WorksetWorkbookRawRead raw = _readRaw(filePath, worksheetName);
                cancellationToken.ThrowIfCancellationRequested();

                if (!raw.WorksheetFound)
                {
                    return WorksetWorkbookReadResult.WorksheetNotFound(worksheetName, raw.WorksheetNames);
                }

                return WorksetWorkbookReadResult.Success(raw.WorksheetNames, raw.Cells);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (COMException ex)
            {
                return WorksetWorkbookReadResult.ComError(ex.Message);
            }
            catch (Exception ex)
            {
                return WorksetWorkbookReadResult.ComError(ex.Message);
            }
        }

        private static WorksetWorkbookRawRead ReadViaExcelCom(string filePath, string? worksheetName)
        {
            var excel = new Excel(filePath, worksheetName);
            List<List<object>>? cells = excel.ReadWorksheetSnapshot(out IReadOnlyList<string> worksheetNames, out bool worksheetFound);
            IReadOnlyList<IReadOnlyList<object>> matrix = cells != null
                ? cells.ConvertAll<IReadOnlyList<object>>(row => row)
                : (IReadOnlyList<IReadOnlyList<object>>)Array.Empty<IReadOnlyList<object>>();
            return new WorksetWorkbookRawRead(worksheetFound, worksheetNames, matrix);
        }
    }
}
