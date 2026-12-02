using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Synthetic.Features.Worksets.Services;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [UnitTest]
    public class WorksetWorkbookReaderTests
    {
        private static (string Dir, string FilePath) CreateTempWorkbook()
        {
            string dir = Path.Combine(Path.GetTempPath(), "SyntheticWorkbookReader_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string filePath = Path.Combine(dir, "Worksets.xlsx");
            File.WriteAllText(filePath, "placeholder");
            return (dir, filePath);
        }

        private static void DeleteTempDir(string dir)
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Test]
        public void ReadWorksheet_WhenFileDoesNotExist_ReturnsFileNotFoundWithoutInvokingReader()
        {
            (string dir, _) = CreateTempWorkbook();
            try
            {
                bool readerCalled = false;
                var reader = new ExcelWorksetWorkbookReader((_, __) =>
                {
                    readerCalled = true;
                    return new WorksetWorkbookRawRead(true, new[] { "Worksets" }, new List<IReadOnlyList<object>>());
                });

                WorksetWorkbookReadResult result = reader.ReadWorksheet(Path.Combine(dir, "Missing.xlsx"), "Worksets");

                Assert.AreEqual(WorksetWorkbookReadStatus.FileNotFound, result.Status);
                Assert.IsFalse(result.IsSuccess);
                Assert.IsFalse(readerCalled);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        [Test]
        public void ReadWorksheet_WhenWorksheetMissing_ReturnsWorksheetNotFound()
        {
            (string dir, string existingFile) = CreateTempWorkbook();
            try
            {
                var reader = new ExcelWorksetWorkbookReader((_, __) =>
                    new WorksetWorkbookRawRead(false, new[] { "Default", "Custom" }, new List<IReadOnlyList<object>>()));

                WorksetWorkbookReadResult result = reader.ReadWorksheet(existingFile, "MissingSheet");

                Assert.AreEqual(WorksetWorkbookReadStatus.WorksheetNotFound, result.Status);
                Assert.IsFalse(result.IsSuccess);
                CollectionAssert.AreEqual(new[] { "Default", "Custom" }, result.WorksheetNames);
                StringAssert.Contains("MissingSheet", result.ErrorMessage);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        [Test]
        public void ReadWorksheet_WhenComThrows_ReturnsComError()
        {
            (string dir, string existingFile) = CreateTempWorkbook();
            try
            {
                var reader = new ExcelWorksetWorkbookReader((_, __) =>
                    throw new COMException("Excel RPC server unavailable", unchecked((int)0x800706BA)));

                WorksetWorkbookReadResult result = reader.ReadWorksheet(existingFile, "Worksets");

                Assert.AreEqual(WorksetWorkbookReadStatus.ComError, result.Status);
                Assert.IsFalse(result.IsSuccess);
                StringAssert.Contains("Excel RPC server unavailable", result.ErrorMessage);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        [Test]
        public void ReadWorksheet_WhenValid_ReturnsSuccessWithCellsAndSheets()
        {
            (string dir, string existingFile) = CreateTempWorkbook();
            try
            {
                var expectedCells = new List<IReadOnlyList<object>>
                {
                    new object[] { "A-Wall", "True", "", "Walls" }
                };
                var reader = new ExcelWorksetWorkbookReader((_, __) =>
                    new WorksetWorkbookRawRead(true, new[] { "Worksets", "MEP" }, expectedCells));

                WorksetWorkbookReadResult result = reader.ReadWorksheet(existingFile, "Worksets");

                Assert.AreEqual(WorksetWorkbookReadStatus.Success, result.Status);
                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual(1, result.Cells.Count);
                CollectionAssert.AreEqual(new[] { "Worksets", "MEP" }, result.WorksheetNames);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        [Test]
        public async Task ReadWorksheetAsync_SerializesConcurrentReadsWithSemaphore()
        {
            (string dir, string existingFile) = CreateTempWorkbook();
            try
            {
                int activeReaders = 0;
                int maxConcurrentReaders = 0;

                var reader = new ExcelWorksetWorkbookReader((_, __) =>
                {
                    int current = Interlocked.Increment(ref activeReaders);
                    if (current > maxConcurrentReaders)
                    {
                        Interlocked.Exchange(ref maxConcurrentReaders, current);
                    }

                    Thread.Sleep(50);
                    Interlocked.Decrement(ref activeReaders);
                    return new WorksetWorkbookRawRead(true, new[] { "Worksets" }, new List<IReadOnlyList<object>>());
                });

                Task<WorksetWorkbookReadResult> t1 = reader.ReadWorksheetAsync(existingFile, "Worksets");
                Task<WorksetWorkbookReadResult> t2 = reader.ReadWorksheetAsync(existingFile, "Worksets");
                Task<WorksetWorkbookReadResult> t3 = reader.ReadWorksheetAsync(existingFile, "Worksets");

                WorksetWorkbookReadResult[] results = await Task.WhenAll(t1, t2, t3);

                Assert.AreEqual(1, maxConcurrentReaders, "Concurrent COM reads must be serialized.");
                Assert.That(results, Has.All.Property(nameof(WorksetWorkbookReadResult.IsSuccess)).True);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        [Test]
        public void ReadWorksheet_WhenCancelledBeforeRead_ThrowsOperationCanceledException()
        {
            (string dir, string existingFile) = CreateTempWorkbook();
            try
            {
                var reader = new ExcelWorksetWorkbookReader((_, __) =>
                    new WorksetWorkbookRawRead(true, new[] { "Worksets" }, new List<IReadOnlyList<object>>()));

                using (var cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    Assert.Throws<OperationCanceledException>(() =>
                        reader.ReadWorksheet(existingFile, "Worksets", cts.Token));
                }
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }
    }
}
