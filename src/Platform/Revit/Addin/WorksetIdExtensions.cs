using System;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Extension methods for converting between Revit <see cref="WorksetId"/> and <see cref="int"/> values.
    /// </summary>
    public static class WorksetIdExtensions
    {
        /// <summary>
        /// Converts a non-null <see cref="WorksetId"/> to its 32-bit integer value.
        /// </summary>
        /// <param name="id">The workset ID to convert.</param>
        /// <returns>The numeric workset ID value.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="id"/> is <c>null</c>.</exception>
        public static int ToInt(this WorksetId id)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            return id.IntegerValue;
        }

        /// <summary>
        /// Converts a 32-bit integer value to a <see cref="WorksetId"/>.
        /// </summary>
        /// <param name="value">The numeric workset ID value.</param>
        /// <returns>The corresponding <see cref="WorksetId"/>.</returns>
        public static WorksetId ToWorksetId(this int value)
        {
            return new WorksetId(value);
        }
    }
}
