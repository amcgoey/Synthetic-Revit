using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Synthetic.Features.ViewManagement.Models;

namespace Synthetic.Features.ViewManagement.Services
{
    /// <summary>
    /// Pure, deterministic engine that computes two-pass sheet viewport detail-number assignments
    /// from grid coordinates, reserved detail numbers, and canonical collision disambiguation.
    /// </summary>
    public static class SheetGridNumberingEngine
    {
        private readonly struct ComputedCell
        {
            public ViewportGridInput Input { get; }
            public int GridColumn { get; }
            public int GridRow { get; }
            public string BaseCellNumber { get; }
            public bool IsNegativeCoordinate { get; }

            public ComputedCell(
                ViewportGridInput input,
                int gridColumn,
                int gridRow,
                string baseCellNumber,
                bool isNegativeCoordinate)
            {
                Input = input;
                GridColumn = gridColumn;
                GridRow = gridRow;
                BaseCellNumber = baseCellNumber;
                IsNegativeCoordinate = isNegativeCoordinate;
            }
        }

        /// <summary>
        /// Computes a deterministic, permutation-invariant two-pass numbering plan for <paramref name="viewports"/>.
        /// </summary>
        public static SheetGridNumberingPlan BuildPlan(
            SheetGridSpec spec,
            IEnumerable<ViewportGridInput> viewports)
        {
            if (spec == null)
            {
                throw new ArgumentNullException(nameof(spec));
            }

            if (viewports == null)
            {
                throw new ArgumentNullException(nameof(viewports));
            }

            var computed = new List<ComputedCell>();
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            var cellCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (ViewportGridInput input in viewports)
            {
                if (input == null)
                {
                    throw new ArgumentException("Viewport input collection cannot contain null elements.", nameof(viewports));
                }

                if (!seenKeys.Add(input.ViewportKey))
                {
                    throw new ArgumentException($"Duplicate viewport key '{input.ViewportKey}'.", nameof(viewports));
                }

                (int col, int row, string baseCell, bool isNegative) = ComputeCell(
                    input.X,
                    input.Y,
                    spec.GridX,
                    spec.GridY,
                    spec.OriginX,
                    spec.OriginY);

                computed.Add(new ComputedCell(input, col, row, baseCell, isNegative));
                cellCounts[baseCell] = cellCounts.TryGetValue(baseCell, out int count) ? count + 1 : 1;
            }

            // Canonical sort guarantees permutation invariance regardless of Revit collector order.
            computed.Sort((a, b) =>
            {
                int cmp = a.GridRow.CompareTo(b.GridRow);
                if (cmp != 0) return cmp;
                cmp = a.GridColumn.CompareTo(b.GridColumn);
                if (cmp != 0) return cmp;
                cmp = a.Input.Y.CompareTo(b.Input.Y);
                if (cmp != 0) return cmp;
                cmp = a.Input.X.CompareTo(b.Input.X);
                if (cmp != 0) return cmp;
                return string.CompareOrdinal(a.Input.ViewportKey, b.Input.ViewportKey);
            });

            var reserved = new HashSet<string>(spec.ReservedDetailNumbers, StringComparer.OrdinalIgnoreCase);
            var pass1Blocked = new HashSet<string>(reserved, StringComparer.OrdinalIgnoreCase);
            foreach (ComputedCell cell in computed)
            {
                if (!string.IsNullOrWhiteSpace(cell.Input.CurrentDetailNumber))
                {
                    pass1Blocked.Add(cell.Input.CurrentDetailNumber.Trim());
                }
            }

            var pass2Used = new HashSet<string>(reserved, StringComparer.OrdinalIgnoreCase);
            var assignments = new List<ViewportNumberAssignment>(computed.Count);
            var collisions = new List<SheetGridCollision>();
            var negativeCoords = new List<NegativeCoordinateViewport>();

            int tempCounter = 1;
            foreach (ComputedCell cell in computed)
            {
                string tempToken;
                do
                {
                    tempToken = "!!" + tempCounter.ToString(CultureInfo.InvariantCulture);
                    tempCounter++;
                }
                while (!pass1Blocked.Add(tempToken));

                bool hasSameCellCollision = cellCounts[cell.BaseCellNumber] > 1;
                bool isReservedConflict = reserved.Contains(cell.BaseCellNumber);
                bool isCollision = hasSameCellCollision || isReservedConflict;

                string targetNumber;
                if (!hasSameCellCollision && !pass2Used.Contains(cell.BaseCellNumber))
                {
                    targetNumber = cell.BaseCellNumber;
                    pass2Used.Add(targetNumber);
                }
                else
                {
                    int suffix = 1;
                    string candidate;
                    do
                    {
                        candidate = cell.BaseCellNumber + "." + suffix.ToString(CultureInfo.InvariantCulture);
                        suffix++;
                    }
                    while (!pass2Used.Add(candidate));

                    targetNumber = candidate;
                    isCollision = true;
                }

                assignments.Add(new ViewportNumberAssignment(
                    cell.Input.ViewportKey,
                    cell.Input.ViewName,
                    tempToken,
                    targetNumber,
                    cell.BaseCellNumber,
                    isCollision,
                    cell.IsNegativeCoordinate));

                if (isCollision)
                {
                    collisions.Add(new SheetGridCollision(
                        cell.Input.ViewportKey,
                        cell.Input.ViewName,
                        cell.BaseCellNumber,
                        targetNumber));
                }

                if (cell.IsNegativeCoordinate)
                {
                    negativeCoords.Add(new NegativeCoordinateViewport(
                        cell.Input.ViewportKey,
                        cell.Input.ViewName,
                        targetNumber,
                        cell.Input.X,
                        cell.Input.Y,
                        cell.GridColumn,
                        cell.GridRow));
                }
            }

            return new SheetGridNumberingPlan(
                new ReadOnlyCollection<ViewportNumberAssignment>(assignments),
                new ReadOnlyCollection<SheetGridCollision>(collisions),
                new ReadOnlyCollection<NegativeCoordinateViewport>(negativeCoords));
        }

        /// <summary>
        /// Computes the grid column, grid row, base cell label, and negative-coordinate flag for a point.
        /// </summary>
        public static string CalculateViewNumber(
            double viewX,
            double viewY,
            double gridX,
            double gridY,
            double originX,
            double originY)
        {
            SheetGridSpec.ValidateFiniteCoordinate(viewX, nameof(viewX));
            SheetGridSpec.ValidateFiniteCoordinate(viewY, nameof(viewY));
            SheetGridSpec.ValidatePositiveFiniteSpacing(gridX, nameof(gridX));
            SheetGridSpec.ValidatePositiveFiniteSpacing(gridY, nameof(gridY));
            SheetGridSpec.ValidateFiniteCoordinate(originX, nameof(originX));
            SheetGridSpec.ValidateFiniteCoordinate(originY, nameof(originY));

            (_, _, string baseCell, _) = ComputeCell(viewX, viewY, gridX, gridY, originX, originY);
            return baseCell;
        }

        /// <summary>
        /// Converts a 1-based positive integer into spreadsheet-style uppercase letters (<c>1 -&gt; A</c>, <c>27 -&gt; AA</c>).
        /// </summary>
        public static string IntToLetters(int value)
        {
            if (value <= 0)
            {
                return string.Empty;
            }

            string result = string.Empty;
            while (--value >= 0)
            {
                result = (char)('A' + value % 26) + result;
                value /= 26;
            }

            return result;
        }

        private static (int Column, int Row, string BaseCell, bool IsNegative) ComputeCell(
            double viewX,
            double viewY,
            double gridX,
            double gridY,
            double originX,
            double originY)
        {
            double rawX = Math.Floor((viewX - originX) / gridX + 1.0);
            double rawY = Math.Floor((viewY - originY) / gridY + 1.0);

            if (double.IsNaN(rawX) || double.IsInfinity(rawX) || rawX < int.MinValue || rawX > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(viewX), viewX, "Grid column calculation overflows Int32.");
            }

            if (double.IsNaN(rawY) || double.IsInfinity(rawY) || rawY <= int.MinValue || rawY > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(viewY), viewY, "Grid row calculation overflows Int32.");
            }

            int col = (int)rawX;
            int row = (int)rawY;

            string stringX = col.ToString(CultureInfo.InvariantCulture);
            string stringY = IntToLetters(Math.Abs(row));

            if (row < 0)
            {
                stringY = "-" + stringY;
            }
            else if (row == 0)
            {
                stringY = "!" + stringY;
            }

            bool isNegative = viewX < originX || viewY < originY;
            return (col, row, stringY + stringX, isNegative);
        }
    }
}
