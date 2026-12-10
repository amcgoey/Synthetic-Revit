using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Synthetic.Features.ViewManagement.Models
{
    /// <summary>
    /// Immutable specification of a sheet numbering grid, origin, and reserved detail numbers.
    /// </summary>
    public sealed class SheetGridSpec
    {
        /// <summary>
        /// Gets the grid origin X coordinate in sheet space.
        /// </summary>
        public double OriginX { get; }

        /// <summary>
        /// Gets the grid origin Y coordinate in sheet space.
        /// </summary>
        public double OriginY { get; }

        /// <summary>
        /// Gets the strictly positive horizontal grid cell spacing.
        /// </summary>
        public double GridX { get; }

        /// <summary>
        /// Gets the strictly positive vertical grid cell spacing.
        /// </summary>
        public double GridY { get; }

        /// <summary>
        /// Gets the detail numbers already held by non-eligible or read-only viewports on the sheet.
        /// </summary>
        public IReadOnlyCollection<string> ReservedDetailNumbers { get; }

        /// <summary>
        /// Initializes a new <see cref="SheetGridSpec"/> after validating finite coordinates and positive spacing.
        /// </summary>
        public SheetGridSpec(
            double originX,
            double originY,
            double gridX,
            double gridY,
            IEnumerable<string>? reservedDetailNumbers = null)
        {
            OriginX = ValidateFiniteCoordinate(originX, nameof(originX));
            OriginY = ValidateFiniteCoordinate(originY, nameof(originY));
            GridX = ValidatePositiveFiniteSpacing(gridX, nameof(gridX));
            GridY = ValidatePositiveFiniteSpacing(gridY, nameof(gridY));

            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (reservedDetailNumbers != null)
            {
                foreach (string number in reservedDetailNumbers)
                {
                    if (!string.IsNullOrWhiteSpace(number))
                    {
                        reserved.Add(number.Trim());
                    }
                }
            }

            ReservedDetailNumbers = new ReadOnlyCollection<string>(reserved.ToList());
        }

        internal static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

        internal static double ValidateFiniteCoordinate(double value, string paramName)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(paramName, value, "Coordinate must be a finite number.");
            }

            return NormalizeZero(value);
        }

        internal static double ValidatePositiveFiniteSpacing(double value, string paramName)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
            {
                throw new ArgumentOutOfRangeException(paramName, value, "Grid spacing must be a strictly positive finite number.");
            }

            return value;
        }
    }

    /// <summary>
    /// Immutable input describing an eligible viewport's anchor coordinates and identity.
    /// </summary>
    public sealed class ViewportGridInput
    {
        /// <summary>
        /// Gets the stable unique key identifying the viewport (for example, <c>Viewport.UniqueId</c>).
        /// </summary>
        public string ViewportKey { get; }

        /// <summary>
        /// Gets the display name of the viewport's view.
        /// </summary>
        public string ViewName { get; }

        /// <summary>
        /// Gets the viewport's current detail number before renumbering.
        /// </summary>
        public string CurrentDetailNumber { get; }

        /// <summary>
        /// Gets the viewport anchor X coordinate in sheet space.
        /// </summary>
        public double X { get; }

        /// <summary>
        /// Gets the viewport anchor Y coordinate in sheet space.
        /// </summary>
        public double Y { get; }

        /// <summary>
        /// Initializes a new <see cref="ViewportGridInput"/>.
        /// </summary>
        public ViewportGridInput(
            string viewportKey,
            string? viewName,
            string? currentDetailNumber,
            double x,
            double y)
        {
            if (string.IsNullOrWhiteSpace(viewportKey))
            {
                throw new ArgumentException("Viewport key cannot be null or whitespace.", nameof(viewportKey));
            }

            ViewportKey = viewportKey;
            ViewName = viewName ?? string.Empty;
            CurrentDetailNumber = currentDetailNumber ?? string.Empty;
            X = SheetGridSpec.ValidateFiniteCoordinate(x, nameof(x));
            Y = SheetGridSpec.ValidateFiniteCoordinate(y, nameof(y));
        }
    }

    /// <summary>
    /// Immutable Pass-1 temporary and Pass-2 target detail-number assignment for a single viewport.
    /// </summary>
    public sealed class ViewportNumberAssignment
    {
        /// <summary>
        /// Gets the viewport key.
        /// </summary>
        public string ViewportKey { get; }

        /// <summary>
        /// Gets the viewport's view name.
        /// </summary>
        public string ViewName { get; }

        /// <summary>
        /// Gets the collision-free Pass-1 temporary detail number (<c>!!{n}</c>).
        /// </summary>
        public string TemporaryDetailNumber { get; }

        /// <summary>
        /// Gets the final collision-free detail number assigned to the viewport.
        /// </summary>
        public string TargetDetailNumber { get; }

        /// <summary>
        /// Gets the un-suffixed grid cell number computed from coordinates.
        /// </summary>
        public string BaseCellNumber { get; }

        /// <summary>
        /// Gets whether this viewport collided with another viewport or a reserved detail number.
        /// </summary>
        public bool IsCollision { get; }

        /// <summary>
        /// Gets whether this viewport's anchor lies at a negative coordinate relative to the grid origin.
        /// </summary>
        public bool IsNegativeCoordinate { get; }

        /// <summary>
        /// Initializes a new <see cref="ViewportNumberAssignment"/>.
        /// </summary>
        public ViewportNumberAssignment(
            string viewportKey,
            string viewName,
            string temporaryDetailNumber,
            string targetDetailNumber,
            string baseCellNumber,
            bool isCollision,
            bool isNegativeCoordinate)
        {
            ViewportKey = viewportKey;
            ViewName = viewName;
            TemporaryDetailNumber = temporaryDetailNumber;
            TargetDetailNumber = targetDetailNumber;
            BaseCellNumber = baseCellNumber;
            IsCollision = isCollision;
            IsNegativeCoordinate = isNegativeCoordinate;
        }
    }

    /// <summary>
    /// Immutable record of a viewport whose base grid cell collided with another viewport or reserved number.
    /// </summary>
    public sealed class SheetGridCollision
    {
        /// <summary>
        /// Gets the viewport key.
        /// </summary>
        public string ViewportKey { get; }

        /// <summary>
        /// Gets the viewport's view name.
        /// </summary>
        public string ViewName { get; }

        /// <summary>
        /// Gets the un-suffixed grid cell number where the collision occurred.
        /// </summary>
        public string BaseCellNumber { get; }

        /// <summary>
        /// Gets the disambiguated detail number assigned to the viewport.
        /// </summary>
        public string AssignedDetailNumber { get; }

        /// <summary>
        /// Initializes a new <see cref="SheetGridCollision"/>.
        /// </summary>
        public SheetGridCollision(
            string viewportKey,
            string viewName,
            string baseCellNumber,
            string assignedDetailNumber)
        {
            ViewportKey = viewportKey;
            ViewName = viewName;
            BaseCellNumber = baseCellNumber;
            AssignedDetailNumber = assignedDetailNumber;
        }
    }

    /// <summary>
    /// Immutable record of a viewport placed at a negative coordinate relative to the grid origin.
    /// </summary>
    public sealed class NegativeCoordinateViewport
    {
        /// <summary>
        /// Gets the viewport key.
        /// </summary>
        public string ViewportKey { get; }

        /// <summary>
        /// Gets the viewport's view name.
        /// </summary>
        public string ViewName { get; }

        /// <summary>
        /// Gets the detail number assigned to the viewport.
        /// </summary>
        public string AssignedDetailNumber { get; }

        /// <summary>
        /// Gets the viewport's X coordinate.
        /// </summary>
        public double X { get; }

        /// <summary>
        /// Gets the viewport's Y coordinate.
        /// </summary>
        public double Y { get; }

        /// <summary>
        /// Gets the computed grid column index.
        /// </summary>
        public int GridColumn { get; }

        /// <summary>
        /// Gets the computed grid row index.
        /// </summary>
        public int GridRow { get; }

        /// <summary>
        /// Initializes a new <see cref="NegativeCoordinateViewport"/>.
        /// </summary>
        public NegativeCoordinateViewport(
            string viewportKey,
            string viewName,
            string assignedDetailNumber,
            double x,
            double y,
            int gridColumn,
            int gridRow)
        {
            ViewportKey = viewportKey;
            ViewName = viewName;
            AssignedDetailNumber = assignedDetailNumber;
            X = x;
            Y = y;
            GridColumn = gridColumn;
            GridRow = gridRow;
        }
    }

    /// <summary>
    /// Immutable two-pass renumbering plan produced by <c>SheetGridNumberingEngine</c>.
    /// </summary>
    public sealed class SheetGridNumberingPlan
    {
        /// <summary>
        /// Gets the ordered viewport numbering assignments.
        /// </summary>
        public IReadOnlyList<ViewportNumberAssignment> Assignments { get; }

        /// <summary>
        /// Gets all viewports involved in same-cell or reserved-number collisions.
        /// </summary>
        public IReadOnlyList<SheetGridCollision> Collisions { get; }

        /// <summary>
        /// Gets all viewports whose anchor lies at negative coordinates relative to the origin.
        /// </summary>
        public IReadOnlyList<NegativeCoordinateViewport> NegativeCoordinateViewports { get; }

        /// <summary>
        /// Initializes a new <see cref="SheetGridNumberingPlan"/>.
        /// </summary>
        public SheetGridNumberingPlan(
            IReadOnlyList<ViewportNumberAssignment> assignments,
            IReadOnlyList<SheetGridCollision> collisions,
            IReadOnlyList<NegativeCoordinateViewport> negativeCoordinateViewports)
        {
            Assignments = assignments;
            Collisions = collisions;
            NegativeCoordinateViewports = negativeCoordinateViewports;
        }
    }
}
