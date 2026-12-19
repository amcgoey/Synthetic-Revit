using System;
using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Portable parameter identity value object separating parameter identity from element identity.
    /// Value equality and hashing key strictly on
    /// (<see cref="BuiltInParameterName"/>, <see cref="SharedGuid"/>, <see cref="Name"/>, <see cref="StorageType"/>, <c>Id &lt; -1 ? Id : 0</c>).
    /// </summary>
    public class ParameterIdModel : ObjectModel, IEquatable<ParameterIdModel>
    {
        /// <summary>
        /// Gets or sets the validated bare <c>BuiltInParameter</c> enum name (e.g., <c>"VIEW_SCALE"</c>).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? BuiltInParameterName { get; set; }

        /// <summary>
        /// Gets or sets the portable <c>SharedParameterElement.GuidValue</c> string for shared parameters.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? SharedGuid { get; set; }

        /// <summary>
        /// Gets or sets the parameter display or definition name.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? Name { get; set; }

        /// <summary>
        /// Gets or sets the Revit <c>StorageType</c> name (stored as string in <c>Core/</c>).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? StorageType { get; set; }

        /// <summary>
        /// Gets or sets the numeric parameter element ID (<c>&lt; -1</c> for built-in parameters; positive for document-local elements).
        /// </summary>
        public long Id { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this model represents a portable cross-document standards template.
        /// </summary>
        [JsonIgnore]
        public bool IsTemplate { get; set; }

        /// <summary>
        /// Preserves <see cref="Id"/> when live (<c>!IsTemplate</c>) or when representing a valid built-in parameter (<c>Id &lt; -1</c>).
        /// Suppresses <c>-1</c> (<c>INVALID</c>) and non-negative IDs in template mode.
        /// </summary>
        public bool ShouldSerializeId() => !IsTemplate || Id < -1;

        /// <summary>
        /// Determines whether the specified object is equal to the current <see cref="ParameterIdModel"/>.
        /// </summary>
        public override bool Equals(object? obj) => Equals(obj as ParameterIdModel);

        /// <summary>
        /// Indicates whether the current <see cref="ParameterIdModel"/> equals another using canonical, case-insensitive, trimmed identity fields.
        /// </summary>
        public bool Equals(ParameterIdModel? other)
        {
            if (ReferenceEquals(other, null)) return false;
            if (ReferenceEquals(this, other)) return true;

            long leftBuiltInId = Id < -1 ? Id : 0;
            long rightBuiltInId = other.Id < -1 ? other.Id : 0;

            return leftBuiltInId == rightBuiltInId
                && string.Equals(ElementIdModel.NormalizeToken(BuiltInParameterName), ElementIdModel.NormalizeToken(other.BuiltInParameterName), StringComparison.OrdinalIgnoreCase)
                && string.Equals(ElementIdModel.NormalizeToken(SharedGuid), ElementIdModel.NormalizeToken(other.SharedGuid), StringComparison.OrdinalIgnoreCase)
                && string.Equals(ElementIdModel.NormalizeToken(Name), ElementIdModel.NormalizeToken(other.Name), StringComparison.OrdinalIgnoreCase)
                && string.Equals(ElementIdModel.NormalizeToken(StorageType), ElementIdModel.NormalizeToken(other.StorageType), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Computes a hash code strictly consistent with <see cref="Equals(ParameterIdModel?)"/>.
        /// </summary>
        public override int GetHashCode()
        {
            unchecked
            {
                long builtInId = Id < -1 ? Id : 0;
                int hash = 17;
                hash = hash * 31 + builtInId.GetHashCode();
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(ElementIdModel.NormalizeToken(BuiltInParameterName));
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(ElementIdModel.NormalizeToken(SharedGuid));
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(ElementIdModel.NormalizeToken(Name));
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(ElementIdModel.NormalizeToken(StorageType));
                return hash;
            }
        }

        /// <summary>
        /// Determines whether two <see cref="ParameterIdModel"/> instances are equal.
        /// </summary>
        public static bool operator ==(ParameterIdModel? left, ParameterIdModel? right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (ReferenceEquals(left, null) || ReferenceEquals(right, null)) return false;
            return left.Equals(right);
        }

        /// <summary>
        /// Determines whether two <see cref="ParameterIdModel"/> instances are not equal.
        /// </summary>
        public static bool operator !=(ParameterIdModel? left, ParameterIdModel? right) => !(left == right);
    }
}
