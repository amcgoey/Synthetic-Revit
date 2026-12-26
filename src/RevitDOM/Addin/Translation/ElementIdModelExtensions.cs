using System;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;

namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Extension methods for converting <see cref="ElementIdModel"/> POCOs to Revit <see cref="ElementId"/> values.
    /// </summary>
    public static class ElementIdModelExtensions
    {
        /// <summary>
        /// Converts a non-null <see cref="ElementIdModel"/> to a Revit <see cref="ElementId"/>,
        /// delegating numeric conversion and Revit 2023 overflow validation to <see cref="ElementIdExtensions.ToElementId(long)"/>.
        /// </summary>
        /// <param name="model">The element ID model to convert.</param>
        /// <returns>The corresponding <see cref="ElementId"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="model"/> is <c>null</c>.</exception>
        /// <exception cref="OverflowException">
        /// Thrown on Revit 2023 when <see cref="ElementIdModel.Id"/> is outside the 32-bit signed integer range.
        /// </exception>
        public static ElementId ToElementId(this ElementIdModel model)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            return model.Id.ToElementId();
        }
    }
}
