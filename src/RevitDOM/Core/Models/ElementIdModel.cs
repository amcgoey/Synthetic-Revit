using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Synthetic.RevitDOM.Operations;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Model that acts as a wrapper for Revit ElementIds to facilitate JSON serialization.
    /// Value equality and hashing represent canonical cross-document identity keys;
    /// contextual 5-step Identity Comparison lives on <c>IPocoIdentityService</c> and <c>IIdentityService</c>.
    /// </summary>
    public class ElementIdModel : ObjectModel, IEquatable<ElementIdModel>
    {
        /// <summary>
        /// Same-document comparer keyed on <see cref="UniqueId"/> (if non-empty), else positive <see cref="Id"/> (&gt; 0),
        /// falling back to canonical <see cref="ElementIdModel"/> value equality.
        /// Keeps identically named same-document elements distinct in Duplicate Merging rows.
        /// </summary>
        public static IEqualityComparer<ElementIdModel> SameDocumentComparer { get; } = new SameDocumentElementIdComparer();

        #region Public Properties

        /// <summary>
        /// Gets or sets the class name of the referenced Revit element.
        /// </summary>
        public string Class { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the category name of the referenced Revit element.
        /// </summary>
        public string Category { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the optional family name used to disambiguate <c>FamilySymbol</c> references
        /// when distinct families in the same category share a type name.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string? FamilyName { get; set; }

        /// <summary>
        /// Name of the element the Id belongs too.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the list of name aliases to search if the primary Name is not found.
        /// </summary>
        public List<string>? Aliases { get; set; }

        /// <summary>
        /// Value of the Element Id as an int
        /// </summary>
        public long Id { get; set; }

        /// <summary>
        /// Gets or sets the unique string identifier of the element.
        /// </summary>
        public string? UniqueId { get; set; }

        /// <summary>
        /// If true, SerialElement is intended to be deserialized as a template for use as standards or transfer to another project.
        /// If false, SerialElement is intended to modify an element inside the project and will include ElementIds and UniqueIds.
        /// </summary>
        [JsonIgnoreAttribute]
        public bool IsTemplate { get; set; }

        #endregion
        #region Conditional Serialization Methods for Properties

        /// <summary>
        /// Conditional serialization method for the Element Id.
        /// If IsTemplate is true, excludes the ID unless it is a built-in Revit element ID (represented by negative values).
        /// This ensures built-in/system IDs (e.g. built-in categories or solid line patterns) are preserved across document transfers.
        /// </summary>
        /// <returns>True if the Id should be serialized; otherwise, false.</returns>
        public bool ShouldSerializeId()
        {
            return !IsTemplate || Id < 0;
        }

        /// <summary>
        /// If IsTemplate, omit doc-local UniqueId except for portable SharedParameterElement GUIDs.
        /// </summary>
        /// <returns>True if UniqueId should be serialized; otherwise, false.</returns>
        public bool ShouldSerializeUniqueId()
        {
            return !IsTemplate || string.Equals(
                StandardTypeMetadataRegistry.NormalizeClassName(Class),
                "Autodesk.Revit.DB.SharedParameterElement",
                StringComparison.OrdinalIgnoreCase);
        }

        #endregion
        #region Public Constructors

        /// <summary>
        /// Initializes a new instance of the ElementIdModel class.
        /// </summary>
        public ElementIdModel ()
        {
            this.IsTemplate = false;
        }

        /// <summary>
        /// Initializes a new instance of the ElementIdModel class.
        /// </summary>
        /// <param name="IsTemplate">Flag indicating if this model is a template.</param>
        public ElementIdModel(bool IsTemplate)
        {
            this.IsTemplate = IsTemplate;
        }

        /// <summary>
        /// Initializes a new instance of the ElementIdModel class.
        /// </summary>
        /// <param name="Name">Name of the element.</param>
        /// <param name="ElementId">Revit element ID integer.</param>
        /// <param name="Class">Class name of the element.</param>
        /// <param name="Category">Category name of the element.</param>
        public ElementIdModel (string Name, int ElementId, string Class, string Category)
        {
            this.Id = ElementId;
            this.Name = Name;
            this.Class = Class;
            this.Category = Category;
            this.IsTemplate = false;
        }

        #endregion
        #region Equality and Hashing

        /// <summary>
        /// Trims whitespace from an identity token, returning <see cref="string.Empty"/> for null or whitespace-only values.
        /// </summary>
        public static string NormalizeToken(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? string.Empty : value!.Trim();
        }

        private readonly struct CanonicalKey
        {
            public readonly bool HasName;
            public readonly string NormClass;
            public readonly string NormCategory;
            public readonly string NormFamilyName;
            public readonly string NormName;
            public readonly string NormUniqueId;
            public readonly long BuiltInId;

            public CanonicalKey(
                bool hasName,
                string normClass,
                string normCategory,
                string normFamilyName,
                string normName,
                string normUniqueId,
                long builtInId)
            {
                HasName = hasName;
                NormClass = normClass;
                NormCategory = normCategory;
                NormFamilyName = normFamilyName;
                NormName = normName;
                NormUniqueId = normUniqueId;
                BuiltInId = builtInId;
            }
        }

        private static CanonicalKey GetCanonicalKey(ElementIdModel model)
        {
            string normClass = StandardTypeMetadataRegistry.NormalizeClassName(model.Class);
            string normName = NormalizeToken(model.Name);
            long builtInId = model.Id < -1 ? model.Id : 0;

            if (normName.Length > 0)
            {
                return new CanonicalKey(
                    hasName: true,
                    normClass: normClass,
                    normCategory: NormalizeToken(model.Category),
                    normFamilyName: NormalizeToken(model.FamilyName),
                    normName: normName,
                    normUniqueId: string.Empty,
                    builtInId: builtInId);
            }

            string normUniqueId = NormalizeToken(model.UniqueId);
            if (normUniqueId.Length > 0)
            {
                return new CanonicalKey(
                    hasName: false,
                    normClass: normClass,
                    normCategory: string.Empty,
                    normFamilyName: string.Empty,
                    normName: string.Empty,
                    normUniqueId: normUniqueId,
                    builtInId: 0);
            }

            return new CanonicalKey(
                hasName: false,
                normClass: normClass,
                normCategory: string.Empty,
                normFamilyName: string.Empty,
                normName: string.Empty,
                normUniqueId: string.Empty,
                builtInId: builtInId);
        }

        /// <summary>
        /// Determines whether the specified object is equal to the current <see cref="ElementIdModel"/>
        /// using strict, transitive canonical cross-document value equality.
        /// </summary>
        public override bool Equals(object? obj)
        {
            return Equals(obj as ElementIdModel);
        }

        /// <summary>
        /// Indicates whether the current <see cref="ElementIdModel"/> is equal to another <see cref="ElementIdModel"/>
        /// using strict, transitive canonical cross-document value equality (no Aliases or cross-step OR fallbacks).
        /// </summary>
        public bool Equals(ElementIdModel? other)
        {
            if (ReferenceEquals(other, null)) return false;
            if (ReferenceEquals(this, other)) return true;

            CanonicalKey left = GetCanonicalKey(this);
            CanonicalKey right = GetCanonicalKey(other);

            return left.HasName == right.HasName
                && left.BuiltInId == right.BuiltInId
                && string.Equals(left.NormClass, right.NormClass, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.NormCategory, right.NormCategory, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.NormFamilyName, right.NormFamilyName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.NormName, right.NormName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.NormUniqueId, right.NormUniqueId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Determines whether a collection of aliases contains a target string (trimmed, case-insensitive, ignoring null or whitespace items).
        /// </summary>
        /// <param name="aliases">The collection of aliases to search.</param>
        /// <param name="target">The target string to search for.</param>
        /// <returns>True if a matching alias is found; otherwise, false.</returns>
        public static bool HasMatchingAlias(IEnumerable<string>? aliases, string? target)
        {
            if (aliases == null) return false;
            string normTarget = NormalizeToken(target);
            if (normTarget.Length == 0) return false;

            foreach (var alias in aliases)
            {
                string normAlias = NormalizeToken(alias);
                if (normAlias.Length > 0 && string.Equals(normTarget, normAlias, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Determines whether two collections of aliases share any matching string (trimmed, case-insensitive, ignoring null or whitespace items).
        /// </summary>
        /// <param name="aliasesA">The first collection of aliases.</param>
        /// <param name="aliasesB">The second collection of aliases.</param>
        /// <returns>True if any matching alias pair is found; otherwise, false.</returns>
        public static bool HasMatchingAlias(IEnumerable<string>? aliasesA, IEnumerable<string>? aliasesB)
        {
            if (aliasesA == null || aliasesB == null) return false;
            foreach (var aliasA in aliasesA)
            {
                string normA = NormalizeToken(aliasA);
                if (normA.Length > 0 && HasMatchingAlias(aliasesB, normA))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Computes a hash code strictly consistent with canonical <see cref="Equals(ElementIdModel?)"/>.
        /// </summary>
        public override int GetHashCode()
        {
            unchecked
            {
                CanonicalKey key = GetCanonicalKey(this);
                int hash = 17;
                hash = hash * 31 + key.HasName.GetHashCode();
                hash = hash * 31 + key.BuiltInId.GetHashCode();
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(key.NormClass);
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(key.NormCategory);
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(key.NormFamilyName);
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(key.NormName);
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(key.NormUniqueId);
                return hash;
            }
        }

        private sealed class SameDocumentElementIdComparer : IEqualityComparer<ElementIdModel>
        {
            public bool Equals(ElementIdModel? x, ElementIdModel? y)
            {
                if (ReferenceEquals(x, y)) return true;
                if (ReferenceEquals(x, null) || ReferenceEquals(y, null)) return false;

                string xUid = NormalizeToken(x.UniqueId);
                string yUid = NormalizeToken(y.UniqueId);
                if (xUid.Length > 0 || yUid.Length > 0)
                {
                    if (xUid.Length == 0 || yUid.Length == 0) return false;
                    return string.Equals(xUid, yUid, StringComparison.OrdinalIgnoreCase);
                }

                long xPosId = x.Id > 0 ? x.Id : 0;
                long yPosId = y.Id > 0 ? y.Id : 0;
                if (xPosId > 0 || yPosId > 0)
                {
                    return xPosId == yPosId;
                }

                return x.Equals(y);
            }

            public int GetHashCode(ElementIdModel obj)
            {
                if (obj == null) return 0;

                string uid = NormalizeToken(obj.UniqueId);
                if (uid.Length > 0)
                {
                    return unchecked(397 ^ StringComparer.OrdinalIgnoreCase.GetHashCode(uid));
                }

                if (obj.Id > 0)
                {
                    return unchecked(7919 ^ obj.Id.GetHashCode());
                }

                return obj.GetHashCode();
            }
        }

        /// <summary>
        /// Determines whether two <see cref="ElementIdModel"/> instances are equal.
        /// </summary>
        public static bool operator ==(ElementIdModel? left, ElementIdModel? right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (ReferenceEquals(left, null) || ReferenceEquals(right, null)) return false;
            return left.Equals(right);
        }

        /// <summary>
        /// Determines whether two <see cref="ElementIdModel"/> instances are not equal.
        /// </summary>
        public static bool operator !=(ElementIdModel? left, ElementIdModel? right)
        {
            return !(left == right);
        }

        #endregion
        #region Public Methods

        /// <summary>
        /// Deserializes a JSON string into an ElementIdModel instance.
        /// </summary>
        /// <param name="JSON">The JSON string.</param>
        /// <returns>An ElementIdModel instance.</returns>
        public static ElementIdModel? ByJSON (string JSON)
        {
            return JsonConvert.DeserializeObject<ElementIdModel>(JSON);
        }

        /// <summary>
        /// Serializes an ElementIdModel instance to a JSON string.
        /// </summary>
        /// <param name="IdJSON">The instance to serialize.</param>
        /// <returns>A JSON string.</returns>
        public static string ToJSON (ElementIdModel IdJSON)
        {
            return JsonConvert.SerializeObject(IdJSON, Formatting.Indented);
        }

        #endregion
    }
}
