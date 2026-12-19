using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Synthetic.RevitDOM.Models;

namespace Synthetic.RevitDOM.Operations
{
    /// <summary>
    /// Pure C# reflection utility to recursively scan an ObjectModel (POCO)
    /// and yield all nested ElementIdModel references.
    /// </summary>
    public static class RevitDomDependencyScanner
    {
        /// <summary>
        /// Scans an ObjectModel for all ElementIdModel references.
        /// </summary>
        /// <param name="rootModel">The root ObjectModel to scan.</param>
        /// <returns>A collection of all ElementIdModel references found.</returns>
        public static IEnumerable<ElementIdModel> Scan(ObjectModel rootModel)
        {
            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var results = new List<ElementIdModel>();
            ScanInternal(rootModel, visited, results);
            return results;
        }

        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();

            public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }

        private const long InvalidElementIdSentinel = -1L;
        private const long PlanViewRangeLevelAboveSentinel = -2L;
        private const long PlanViewRangeCurrentSentinel = -3L;
        private const long PlanViewRangeLevelBelowSentinel = -4L;
        private const long SolidLinePatternSentinel = -3000010L;

        private static bool IsNonExtractableSentinel(ElementIdModel idModel)
        {
            return idModel.Id == InvalidElementIdSentinel
                || idModel.Id == PlanViewRangeLevelAboveSentinel
                || idModel.Id == PlanViewRangeCurrentSentinel
                || idModel.Id == PlanViewRangeLevelBelowSentinel
                || idModel.Id == SolidLinePatternSentinel;
        }

        private static void ScanInternal(object? obj, HashSet<object> visited, List<ElementIdModel> results)
        {
            if (obj == null) return;
            if (obj is string || obj.GetType().IsValueType) return;
            if (!visited.Add(obj)) return;

            if (obj is ElementIdModel idModel)
            {
                if (!IsNonExtractableSentinel(idModel))
                {
                    results.Add(idModel);
                }
            }

            if (obj is IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    ScanInternal(item, visited, results);
                }
            }
            else
            {
                var ns = obj.GetType().Namespace;
                if (ns != null && ns.StartsWith("Synthetic", StringComparison.OrdinalIgnoreCase))
                {
                    var type = obj.GetType();
                    var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
                    foreach (var prop in properties)
                    {
                        if (prop.GetIndexParameters().Length > 0) continue;

                        if (prop.PropertyType == typeof(string) || prop.PropertyType.IsValueType)
                        {
                            continue;
                        }

                        try
                        {
                            var val = prop.GetValue(obj);
                            if (val != null)
                            {
                                ScanInternal(val, visited, results);
                            }
                        }
                        catch
                        {
                            // Ignore properties that throw
                        }
                    }
                }
            }
        }
    }
}
