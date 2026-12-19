using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Self-contained, cache-free wrapper for Revit Category identities supporting recursive parent category scoping.
    /// Equality and hashing key strictly on (<see cref="Name"/>, <see cref="BuiltInCategoryName"/>, <c>Id &lt; -1 ? Id : 0</c>, <see cref="ParentCategory"/>)
    /// with cycle and depth guards.
    /// </summary>
    public class CategoryIdModel : ObjectModel, IEquatable<CategoryIdModel>
    {
        private const int MaxParentDepth = 16;

        /// <summary>
        /// Gets or sets the name of the category.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the validated bare <c>BuiltInCategory</c> enum name (e.g., <c>"OST_Walls"</c>), when applicable.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? BuiltInCategoryName { get; set; }

        /// <summary>
        /// Gets or sets the integer ID of the category.
        /// </summary>
        public long Id { get; set; }

        /// <summary>
        /// Gets or sets the parent category identity for subcategories, or null for top-level categories.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public CategoryIdModel? ParentCategory { get; set; }

        /// <summary>
        /// If true, this reference represents a portable cross-document standards template.
        /// If false, this reference targets a live document element and preserves positive IDs during JSON serialization.
        /// </summary>
        [JsonIgnore]
        public bool IsTemplate { get; set; }

        /// <summary>
        /// If <see cref="IsTemplate"/>, omit <c>-1</c> (<c>INVALID</c>) and non-negative document-specific IDs
        /// while preserving valid negative built-in category IDs (<c>Id &lt; -1</c>).
        /// </summary>
        public bool ShouldSerializeId()
        {
            return !IsTemplate || Id < -1;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="CategoryIdModel"/> class.
        /// </summary>
        public CategoryIdModel()
        {
            this.IsTemplate = false;
        }

        /// <summary>
        /// Creates a deep copy of this <see cref="CategoryIdModel"/> including its recursive <see cref="ParentCategory"/> chain,
        /// guarded against cycles and excessive nesting depth.
        /// </summary>
        public CategoryIdModel DeepClone()
        {
            return DeepCloneInternal(this, 0, new Dictionary<CategoryIdModel, CategoryIdModel>(RefEqualityComparer.Instance));
        }

        private static CategoryIdModel DeepCloneInternal(
            CategoryIdModel source,
            int depth,
            Dictionary<CategoryIdModel, CategoryIdModel> visited)
        {
            if (visited.TryGetValue(source, out CategoryIdModel? existing))
            {
                return existing;
            }

            var clone = new CategoryIdModel
            {
                Name = source.Name,
                BuiltInCategoryName = source.BuiltInCategoryName,
                Id = source.Id,
                IsTemplate = source.IsTemplate
            };
            visited[source] = clone;

            if (source.ParentCategory != null && depth < MaxParentDepth)
            {
                clone.ParentCategory = DeepCloneInternal(source.ParentCategory, depth + 1, visited);
            }

            return clone;
        }

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as CategoryIdModel);

        /// <inheritdoc />
        public bool Equals(CategoryIdModel? other)
        {
            if (ReferenceEquals(other, null)) return false;
            if (ReferenceEquals(this, other)) return true;

            var visitedLeft = new HashSet<CategoryIdModel>(RefEqualityComparer.Instance);
            var visitedRight = new HashSet<CategoryIdModel>(RefEqualityComparer.Instance);
            return EqualsInternal(this, other, 0, visitedLeft, visitedRight);
        }

        private static bool EqualsInternal(
            CategoryIdModel? left,
            CategoryIdModel? right,
            int depth,
            HashSet<CategoryIdModel> visitedLeft,
            HashSet<CategoryIdModel> visitedRight)
        {
            if (ReferenceEquals(left, right)) return true;
            if (ReferenceEquals(left, null) || ReferenceEquals(right, null)) return false;
            if (depth >= MaxParentDepth) return true;

            bool leftSeen = !visitedLeft.Add(left);
            bool rightSeen = !visitedRight.Add(right);
            if (leftSeen || rightSeen)
            {
                return leftSeen == rightSeen;
            }

            long leftBuiltInId = left.Id < -1 ? left.Id : 0;
            long rightBuiltInId = right.Id < -1 ? right.Id : 0;

            if (leftBuiltInId != rightBuiltInId
                || !string.Equals(ElementIdModel.NormalizeToken(left.Name), ElementIdModel.NormalizeToken(right.Name), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(ElementIdModel.NormalizeToken(left.BuiltInCategoryName), ElementIdModel.NormalizeToken(right.BuiltInCategoryName), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return EqualsInternal(left.ParentCategory, right.ParentCategory, depth + 1, visitedLeft, visitedRight);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            var visited = new HashSet<CategoryIdModel>(RefEqualityComparer.Instance);
            return GetHashCodeInternal(this, 0, visited);
        }

        private static int GetHashCodeInternal(CategoryIdModel? node, int depth, HashSet<CategoryIdModel> visited)
        {
            if (node == null || depth >= MaxParentDepth || !visited.Add(node))
            {
                return 0;
            }

            unchecked
            {
                long builtInId = node.Id < -1 ? node.Id : 0;
                int hash = 17;
                hash = hash * 31 + builtInId.GetHashCode();
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(ElementIdModel.NormalizeToken(node.Name));
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(ElementIdModel.NormalizeToken(node.BuiltInCategoryName));
                hash = hash * 31 + GetHashCodeInternal(node.ParentCategory, depth + 1, visited);
                return hash;
            }
        }

        /// <summary>
        /// Determines whether two <see cref="CategoryIdModel"/> instances are equal.
        /// </summary>
        public static bool operator ==(CategoryIdModel? left, CategoryIdModel? right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (ReferenceEquals(left, null) || ReferenceEquals(right, null)) return false;
            return left.Equals(right);
        }

        /// <summary>
        /// Determines whether two <see cref="CategoryIdModel"/> instances are not equal.
        /// </summary>
        public static bool operator !=(CategoryIdModel? left, CategoryIdModel? right) => !(left == right);

        private sealed class RefEqualityComparer : IEqualityComparer<CategoryIdModel>
        {
            public static readonly RefEqualityComparer Instance = new RefEqualityComparer();

            public bool Equals(CategoryIdModel? x, CategoryIdModel? y) => ReferenceEquals(x, y);

            public int GetHashCode(CategoryIdModel obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}

