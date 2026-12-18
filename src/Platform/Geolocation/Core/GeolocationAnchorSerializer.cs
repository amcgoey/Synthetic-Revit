using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Storage state of the project-only geolocation anchor in Revit DataStorage.
    /// </summary>
    public enum GeolocationStorageState
    {
        None = 0,
        Valid = 1,
        CorruptAnchor = 2,
        NewerSchemaVersion = 3
    }

    /// <summary>
    /// Result of parsing a serialized <see cref="GeolocationAnchor"/> JSON payload.
    /// </summary>
    public sealed class GeolocationAnchorParseResult
    {
        public GeolocationStorageState State { get; set; }
        public GeolocationAnchor? Anchor { get; set; }
        public int SchemaVersion { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Deterministic UTF-8 JSON serializer and defensive deserializer for <see cref="GeolocationAnchor"/>.
    /// </summary>
    public static class GeolocationAnchorSerializer
    {
        private static readonly JsonSerializerSettings SerializerSettings = CreateSettings();

        private static JsonSerializerSettings CreateSettings()
        {
            var settings = new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                DateTimeZoneHandling = DateTimeZoneHandling.Utc
            };
            settings.Converters.Add(new StringEnumConverter());
            return settings;
        }

        /// <summary>
        /// Serializes an anchor to JSON, normalizing null collections.
        /// </summary>
        public static string Serialize(GeolocationAnchor anchor)
        {
            if (anchor == null) throw new ArgumentNullException(nameof(anchor));

            if (anchor.LotBoundaries == null)
            {
                anchor.LotBoundaries = Array.Empty<LotBoundaryPolygon>();
            }

            return JsonConvert.SerializeObject(anchor, SerializerSettings);
        }

        /// <summary>
        /// Parses a JSON payload into a <see cref="GeolocationAnchorParseResult"/> without throwing on corrupt or future-schema data.
        /// </summary>
        public static GeolocationAnchorParseResult Deserialize(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new GeolocationAnchorParseResult
                {
                    State = GeolocationStorageState.CorruptAnchor,
                    ErrorMessage = "Stored geolocation anchor JSON is empty."
                };
            }

            try
            {
                JObject root = JObject.Parse(json!);
                JToken? versionToken = root[nameof(GeolocationAnchor.SchemaVersion)];
                if (versionToken == null || versionToken.Type != JTokenType.Integer)
                {
                    return new GeolocationAnchorParseResult
                    {
                        State = GeolocationStorageState.CorruptAnchor,
                        ErrorMessage = "Stored geolocation anchor JSON is missing an integer SchemaVersion."
                    };
                }

                int schemaVersion = versionToken.Value<int>();
                if (schemaVersion <= 0)
                {
                    return new GeolocationAnchorParseResult
                    {
                        State = GeolocationStorageState.CorruptAnchor,
                        SchemaVersion = schemaVersion,
                        ErrorMessage = $"Stored geolocation anchor has invalid SchemaVersion {schemaVersion}."
                    };
                }

                if (schemaVersion > GeolocationAnchor.CurrentSchemaVersion)
                {
                    return new GeolocationAnchorParseResult
                    {
                        State = GeolocationStorageState.NewerSchemaVersion,
                        SchemaVersion = schemaVersion,
                        ErrorMessage = $"Stored geolocation anchor uses SchemaVersion {schemaVersion}, which is newer than supported SchemaVersion {GeolocationAnchor.CurrentSchemaVersion}."
                    };
                }

                GeolocationAnchor? anchor = root.ToObject<GeolocationAnchor>(JsonSerializer.Create(SerializerSettings));
                if (anchor == null)
                {
                    return new GeolocationAnchorParseResult
                    {
                        State = GeolocationStorageState.CorruptAnchor,
                        ErrorMessage = "Failed to materialize GeolocationAnchor from JSON."
                    };
                }

                if (anchor.LotBoundaries == null)
                {
                    anchor.LotBoundaries = Array.Empty<LotBoundaryPolygon>();
                }
                else
                {
                    foreach (LotBoundaryPolygon poly in anchor.LotBoundaries)
                    {
                        if (poly.Vertices == null)
                        {
                            poly.Vertices = Array.Empty<LotBoundaryVertex>();
                        }
                    }
                }

                return new GeolocationAnchorParseResult
                {
                    State = GeolocationStorageState.Valid,
                    SchemaVersion = schemaVersion,
                    Anchor = anchor
                };
            }
            catch (Exception ex)
            {
                return new GeolocationAnchorParseResult
                {
                    State = GeolocationStorageState.CorruptAnchor,
                    ErrorMessage = $"Corrupt geolocation anchor JSON: {ex.Message}"
                };
            }
        }
    }
}
