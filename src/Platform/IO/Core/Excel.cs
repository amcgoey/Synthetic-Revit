using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Synthetic.Platform.IO
{
    /// <summary>
    /// Helper class to read data from Microsoft Excel spreadsheets using COM Interop.
    /// </summary>
    public class Excel
    {
        /// <summary>
        /// Gets or sets the file path to the Excel workbook.
        /// </summary>
        public string path { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the name of the worksheet to read.
        /// </summary>
        public string? worksheetName { get; set; }

        /// <summary>
        /// Gets or sets the cell values read from the spreadsheet, stored as a 2D list of objects.
        /// </summary>
        public List<List<object>>? cells { get; set; }

        /// <summary>
        /// Initializes a new instance of the Excel class with a file path.
        /// </summary>
        /// <param name="path">The file path to the Excel workbook.</param>
        public Excel(string path)
        {
            this.path = path;
            this.worksheetName = null;
            this.cells = null;
        }

        /// <summary>
        /// Initializes a new instance of the Excel class with a file path and worksheet name.
        /// </summary>
        /// <param name="path">The file path to the Excel workbook.</param>
        /// <param name="worksheetName">The name of the worksheet to load.</param>
        public Excel(string path, string? worksheetName)
        {
            this.path = path;
            this.worksheetName = worksheetName;
            this.cells = null;
        }

        /// <summary>
        /// Reads the spreadsheet and returns cell contents as a 2D list.
        /// </summary>
        /// <returns>A list of rows, where each row is a list of cell values.</returns>
        public List<List<object>>? ReadExcel()
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }

            cells = ReadWorksheetSnapshot(out _, out bool worksheetFound);
            return worksheetFound ? cells : null;
        }

        /// <summary>
        /// Opens the workbook strictly read-only, collects worksheet names, and reads the target worksheet cells if present.
        /// </summary>
        /// <param name="worksheetNames">Receives all worksheet names found in the workbook.</param>
        /// <param name="worksheetFound">Receives whether the requested worksheet (or first sheet if unspecified) was found.</param>
        /// <returns>A 2D list of cell values when the worksheet is found; otherwise <c>null</c>.</returns>
        public List<List<object>>? ReadWorksheetSnapshot(out IReadOnlyList<string> worksheetNames, out bool worksheetFound)
        {
            var names = new List<string>();
            worksheetNames = names;
            worksheetFound = false;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }

            Microsoft.Office.Interop.Excel.Application? excelApp = null;
            Microsoft.Office.Interop.Excel.Workbooks? workbooks = null;
            Microsoft.Office.Interop.Excel.Workbook? excelWorkbook = null;
            Microsoft.Office.Interop.Excel.Sheets? worksheets = null;
            Microsoft.Office.Interop.Excel.Worksheet? targetWorksheet = null;

            try
            {
                excelApp = new Microsoft.Office.Interop.Excel.Application
                {
                    Visible = false,
                    DisplayAlerts = false
                };
                workbooks = excelApp.Workbooks;
                excelWorkbook = workbooks.Open(path, UpdateLinks: 0, ReadOnly: true);
                worksheets = excelWorkbook.Worksheets;

                foreach (object sheetObj in worksheets)
                {
                    var ws = sheetObj as Microsoft.Office.Interop.Excel.Worksheet;
                    if (ws == null)
                    {
                        ReleaseComObject(sheetObj);
                        continue;
                    }

                    string? wsName = ws.Name;
                    if (!string.IsNullOrEmpty(wsName))
                    {
                        names.Add(wsName);
                    }

                    bool isMatch = string.IsNullOrEmpty(worksheetName)
                        ? targetWorksheet == null
                        : string.Equals(wsName, worksheetName, StringComparison.OrdinalIgnoreCase);

                    if (isMatch && targetWorksheet == null)
                    {
                        targetWorksheet = ws;
                    }
                    else
                    {
                        ReleaseComObject(ws);
                    }
                }

                if (targetWorksheet == null)
                {
                    return null;
                }

                worksheetFound = true;
                cells = ReadWorksheetCells(targetWorksheet);
                return cells;
            }
            finally
            {
                ReleaseComObject(targetWorksheet);
                ReleaseComObject(worksheets);
                CloseAndReleaseWorkbook(excelWorkbook);
                ReleaseComObject(workbooks);
                QuitAndReleaseApplication(excelApp);
            }
        }

        /// <summary>
        /// Retrieves the list of worksheet names from the Excel workbook.
        /// </summary>
        /// <returns>A list of worksheet name strings.</returns>
        public List<string> WorkSheetNames()
        {
            var names = new List<string>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return names;
            }

            Microsoft.Office.Interop.Excel.Application? excelApp = null;
            Microsoft.Office.Interop.Excel.Workbooks? workbooks = null;
            Microsoft.Office.Interop.Excel.Workbook? excelWorkbook = null;
            Microsoft.Office.Interop.Excel.Sheets? worksheets = null;

            try
            {
                excelApp = new Microsoft.Office.Interop.Excel.Application
                {
                    Visible = false,
                    DisplayAlerts = false
                };
                workbooks = excelApp.Workbooks;
                excelWorkbook = workbooks.Open(path, UpdateLinks: 0, ReadOnly: true);
                worksheets = excelWorkbook.Worksheets;

                foreach (object sheetObj in worksheets)
                {
                    var ws = sheetObj as Microsoft.Office.Interop.Excel.Worksheet;
                    try
                    {
                        if (ws != null && !string.IsNullOrEmpty(ws.Name))
                        {
                            names.Add(ws.Name);
                        }
                    }
                    finally
                    {
                        ReleaseComObject(ws ?? sheetObj);
                    }
                }

                return names;
            }
            finally
            {
                ReleaseComObject(worksheets);
                CloseAndReleaseWorkbook(excelWorkbook);
                ReleaseComObject(workbooks);
                QuitAndReleaseApplication(excelApp);
            }
        }

        private static List<List<object>> ReadWorksheetCells(Microsoft.Office.Interop.Excel.Worksheet worksheet)
        {
            var result = new List<List<object>>();
            Microsoft.Office.Interop.Excel.Range? usedRange = null;
            Microsoft.Office.Interop.Excel.Range? rows = null;
            Microsoft.Office.Interop.Excel.Range? columns = null;
            Microsoft.Office.Interop.Excel.Range? rangeCells = null;

            try
            {
                usedRange = worksheet.UsedRange;
                rows = usedRange.Rows;
                columns = usedRange.Columns;
                rangeCells = usedRange.Cells;

                int rowCount = rows.Count;
                int columnCount = columns.Count;

                for (int row = 1; row <= rowCount; row++)
                {
                    var rowData = new List<object>(columnCount);
                    for (int col = 1; col <= columnCount; col++)
                    {
                        Microsoft.Office.Interop.Excel.Range? cellRange = null;
                        try
                        {
                            cellRange = rangeCells[row, col] as Microsoft.Office.Interop.Excel.Range;
                            object? cellVal = cellRange?.Value;
                            rowData.Add(cellVal?.ToString() ?? string.Empty);
                        }
                        finally
                        {
                            ReleaseComObject(cellRange);
                        }
                    }

                    result.Add(rowData);
                }

                return result;
            }
            finally
            {
                ReleaseComObject(rangeCells);
                ReleaseComObject(columns);
                ReleaseComObject(rows);
                ReleaseComObject(usedRange);
            }
        }

        private static void CloseAndReleaseWorkbook(Microsoft.Office.Interop.Excel.Workbook? workbook)
        {
            if (workbook == null)
            {
                return;
            }

            try
            {
                workbook.Close(SaveChanges: false);
            }
            finally
            {
                ReleaseComObject(workbook);
            }
        }

        private static void QuitAndReleaseApplication(Microsoft.Office.Interop.Excel.Application? application)
        {
            if (application == null)
            {
                return;
            }

            try
            {
                application.Quit();
            }
            finally
            {
                ReleaseComObject(application);
            }
        }

        private static void ReleaseComObject(object? comObject)
        {
            if (comObject != null && Marshal.IsComObject(comObject))
            {
                Marshal.FinalReleaseComObject(comObject);
            }
        }
    }
}
