using System;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Multi-version extension methods for <see cref="ElementId"/>, numeric IDs, <see cref="Category"/>,
    /// <see cref="BuiltInCategory"/>, and <see cref="BuiltInParameter"/> conversions across Revit 2023–2027.
    /// </summary>
    public static class ElementIdExtensions
    {
        /// <summary>
        /// Converts a non-null <see cref="ElementId"/> to its 64-bit integer value across all Revit versions.
        /// Returns <c>-1L</c> for <see cref="ElementId.InvalidElementId"/>.
        /// </summary>
        /// <param name="id">The element ID to convert.</param>
        /// <returns>The numeric element ID value, or <c>-1L</c> for <see cref="ElementId.InvalidElementId"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="id"/> is <c>null</c>.</exception>
        public static long ToLong(this ElementId id)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            if (id == ElementId.InvalidElementId) return -1L;

#if REVIT2023
            return (long)id.IntegerValue;
#else
            return id.Value;
#endif
        }

        /// <summary>
        /// Converts a 64-bit integer value to an <see cref="ElementId"/>.
        /// On Revit 2023, throws <see cref="OverflowException"/> if <paramref name="value"/> is outside
        /// the 32-bit signed integer range instead of silently truncating.
        /// </summary>
        /// <param name="value">The numeric element ID value.</param>
        /// <returns>The corresponding <see cref="ElementId"/>.</returns>
        /// <exception cref="OverflowException">
        /// Thrown on Revit 2023 when <paramref name="value"/> is less than <see cref="int.MinValue"/>
        /// or greater than <see cref="int.MaxValue"/>.
        /// </exception>
        public static ElementId ToElementId(this long value)
        {
#if REVIT2023
            if (value < int.MinValue || value > int.MaxValue)
            {
                throw new OverflowException(
                    $"ElementId value {value} is outside the 32-bit signed integer range supported by Revit 2023.");
            }

            return new ElementId((int)value);
#else
            return new ElementId(value);
#endif
        }

        /// <summary>
        /// Attempts to convert a 64-bit integer value to an <see cref="ElementId"/> without throwing on overflow.
        /// On Revit 2023, returns <c>false</c> and sets <paramref name="id"/> to <see cref="ElementId.InvalidElementId"/>
        /// when <paramref name="value"/> is outside the 32-bit signed integer range.
        /// </summary>
        /// <param name="value">The numeric element ID value.</param>
        /// <param name="id">The constructed <see cref="ElementId"/>, or <see cref="ElementId.InvalidElementId"/> on overflow.</param>
        /// <returns><c>true</c> if conversion succeeded; otherwise <c>false</c>.</returns>
        public static bool TryToElementId(this long value, out ElementId id)
        {
#if REVIT2023
            if (value < int.MinValue || value > int.MaxValue)
            {
                id = ElementId.InvalidElementId;
                return false;
            }

            id = new ElementId((int)value);
            return true;
#else
            id = new ElementId(value);
            return true;
#endif
        }

        /// <summary>
        /// Converts a 32-bit integer value to an <see cref="ElementId"/> across all Revit versions.
        /// </summary>
        /// <param name="value">The numeric element ID value.</param>
        /// <returns>The corresponding <see cref="ElementId"/>.</returns>
        public static ElementId ToElementId(this int value)
        {
#if REVIT2023
            return new ElementId(value);
#else
            return new ElementId((long)value);
#endif
        }

        /// <summary>
        /// Converts a <see cref="BuiltInCategory"/> enum value to its corresponding <see cref="ElementId"/>.
        /// </summary>
        /// <param name="category">The built-in category value.</param>
        /// <returns>The corresponding <see cref="ElementId"/>.</returns>
        public static ElementId ToElementId(this BuiltInCategory category)
        {
            return new ElementId(category);
        }

        /// <summary>
        /// Converts a <see cref="BuiltInParameter"/> enum value to its corresponding <see cref="ElementId"/>.
        /// </summary>
        /// <param name="parameter">The built-in parameter value.</param>
        /// <returns>The corresponding <see cref="ElementId"/>.</returns>
        public static ElementId ToElementId(this BuiltInParameter parameter)
        {
            return new ElementId(parameter);
        }

        /// <summary>
        /// Resolves a required element of type <typeparamref name="T"/> from <paramref name="doc"/>,
        /// failing fast with explicit exceptions on null, invalid, missing, or mistyped results.
        /// </summary>
        /// <typeparam name="T">The expected <see cref="Element"/> subtype.</typeparam>
        /// <param name="id">The element ID to resolve.</param>
        /// <param name="doc">The document to query.</param>
        /// <returns>The resolved element cast to <typeparamref name="T"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="id"/> or <paramref name="doc"/> is <c>null</c>.</exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <paramref name="id"/> is <see cref="ElementId.InvalidElementId"/> or no matching element exists in <paramref name="doc"/>.
        /// </exception>
        /// <exception cref="InvalidCastException">
        /// Thrown when the resolved element is not of type <typeparamref name="T"/>.
        /// </exception>
        public static T ToElement<T>(this ElementId id, Document doc) where T : Element
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (id == ElementId.InvalidElementId)
            {
                throw new InvalidOperationException("Cannot resolve ElementId.InvalidElementId to an element.");
            }

            Element? element = doc.GetElement(id);
            if (element == null)
            {
                throw new InvalidOperationException(
                    $"No element with ID {id.ToLong()} was found in the document.");
            }

            if (element is T typed)
            {
                return typed;
            }

            throw new InvalidCastException(
                $"Element with ID {id.ToLong()} is of type '{element.GetType().FullName}', expected '{typeof(T).FullName}'.");
        }

        /// <summary>
        /// Safely resolves an optional element of type <typeparamref name="T"/> from <paramref name="doc"/>,
        /// returning <c>null</c> for <c>null</c>, <see cref="ElementId.InvalidElementId"/>, missing elements, or wrong types.
        /// </summary>
        /// <typeparam name="T">The expected <see cref="Element"/> subtype.</typeparam>
        /// <param name="id">The element ID to resolve.</param>
        /// <param name="doc">The document to query.</param>
        /// <returns>The resolved element cast to <typeparamref name="T"/>, or <c>null</c>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="doc"/> is <c>null</c>.</exception>
        public static T? ToElementOrDefault<T>(this ElementId? id, Document doc) where T : Element
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (id == null || id == ElementId.InvalidElementId) return null;

            return doc.GetElement(id) as T;
        }

        /// <summary>
        /// Determines whether <paramref name="id"/> represents the specified <see cref="BuiltInCategory"/>.
        /// Returns <c>false</c> for <c>null</c> and <see cref="ElementId.InvalidElementId"/> (including when
        /// compared against <see cref="BuiltInCategory.INVALID"/>).
        /// </summary>
        /// <param name="id">The category element ID to inspect.</param>
        /// <param name="category">The built-in category to compare against.</param>
        /// <returns><c>true</c> if <paramref name="id"/> is valid and matches <paramref name="category"/>; otherwise <c>false</c>.</returns>
        public static bool IsBuiltInCategory(this ElementId? id, BuiltInCategory category)
        {
            if (id == null || id == ElementId.InvalidElementId) return false;
            return id.ToLong() == (long)category;
        }

        /// <summary>
        /// Determines whether <paramref name="category"/> represents the specified <see cref="BuiltInCategory"/>.
        /// Returns <c>false</c> for <c>null</c> categories or <see cref="ElementId.InvalidElementId"/>.
        /// </summary>
        /// <param name="category">The category to inspect.</param>
        /// <param name="builtInCategory">The built-in category to compare against.</param>
        /// <returns><c>true</c> if <paramref name="category"/> is non-null, has a valid ID, and matches <paramref name="builtInCategory"/>; otherwise <c>false</c>.</returns>
        public static bool IsBuiltInCategory(this Category? category, BuiltInCategory builtInCategory)
        {
            return category?.Id.IsBuiltInCategory(builtInCategory) == true;
        }
    }
}
