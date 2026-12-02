using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Synthetic.Features.Worksets.Models
{
    /// <summary>
    /// Headless JSON snapshot model that tracks element unique IDs associated with a specific workset.
    /// Preserves legacy JSON property names (<c>WorksetName</c>, <c>WorksetUniqueId</c>, <c>ElementUniqueIds</c>).
    /// </summary>
    public class ElementsOnWorkset
    {
        private string _worksetName = string.Empty;
        private List<string> _elementUniqueIds = new List<string>();

        /// <summary>
        /// Gets or sets the name of the workset.
        /// </summary>
        public string WorksetName
        {
            get => _worksetName;
            set => _worksetName = value ?? string.Empty;
        }

        /// <summary>
        /// Gets or sets the unique identifier of the workset.
        /// </summary>
        public Guid WorksetUniqueId { get; set; }

        /// <summary>
        /// Gets or sets the list of element unique IDs recorded on the workset.
        /// </summary>
        public List<string> ElementUniqueIds
        {
            get => _elementUniqueIds;
            set => _elementUniqueIds = value ?? new List<string>();
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ElementsOnWorkset"/> class.
        /// </summary>
        public ElementsOnWorkset()
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ElementsOnWorkset"/> class with specific properties.
        /// </summary>
        /// <param name="worksetName">Name of the workset.</param>
        /// <param name="worksetUniqueId">Unique ID of the workset.</param>
        /// <param name="elementUniqueIds">List of element unique IDs.</param>
        public ElementsOnWorkset(string worksetName, Guid worksetUniqueId, List<string>? elementUniqueIds)
        {
            WorksetName = worksetName;
            WorksetUniqueId = worksetUniqueId;
            ElementUniqueIds = elementUniqueIds ?? new List<string>();
        }

        /// <summary>
        /// Appends an element's unique ID to <see cref="ElementUniqueIds"/>.
        /// </summary>
        /// <param name="uniqueId">A string representing the unique ID of the element.</param>
        /// <returns>This <see cref="ElementsOnWorkset"/> instance for chaining.</returns>
        public ElementsOnWorkset Add(string uniqueId)
        {
            if (!string.IsNullOrEmpty(uniqueId))
            {
                ElementUniqueIds.Add(uniqueId);
            }

            return this;
        }

        /// <summary>
        /// Serializes this snapshot to indented JSON.
        /// </summary>
        /// <returns>A JSON string.</returns>
        public string ToJSON()
        {
            return JsonConvert.SerializeObject(this, Formatting.Indented);
        }

        /// <summary>
        /// Deserializes an <see cref="ElementsOnWorkset"/> snapshot from a JSON string.
        /// </summary>
        /// <param name="json">A JSON string.</param>
        /// <returns>The deserialized <see cref="ElementsOnWorkset"/> instance.</returns>
        public static ElementsOnWorkset ByJSON(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new JsonSerializationException("Snapshot JSON cannot be empty.");
            }

            return JsonConvert.DeserializeObject<ElementsOnWorkset>(json)
                ?? throw new JsonSerializationException("Snapshot JSON deserialized to null.");
        }

        /// <summary>
        /// Attempts to deserialize an <see cref="ElementsOnWorkset"/> snapshot from a JSON string without throwing.
        /// </summary>
        /// <param name="json">A JSON string.</param>
        /// <param name="snapshot">The deserialized snapshot when successful; otherwise <c>null</c>.</param>
        /// <param name="errorMessage">A descriptive error message when deserialization fails; otherwise <c>null</c>.</param>
        /// <returns><c>true</c> if deserialization succeeded; otherwise <c>false</c>.</returns>
        public static bool TryByJSON(string? json, out ElementsOnWorkset? snapshot, out string? errorMessage)
        {
            snapshot = null;
            errorMessage = null;

            if (string.IsNullOrWhiteSpace(json))
            {
                errorMessage = "The selected JSON file is empty.";
                return false;
            }

            try
            {
                snapshot = JsonConvert.DeserializeObject<ElementsOnWorkset>(json!);
                if (snapshot == null)
                {
                    errorMessage = "The selected JSON file did not contain a valid workset element snapshot.";
                    return false;
                }

                return true;
            }
            catch (JsonException ex)
            {
                errorMessage = $"Invalid workset snapshot JSON: {ex.Message}";
                return false;
            }
        }
    }
}
