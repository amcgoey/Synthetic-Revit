using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Storage state of the project-only camera sidecar payload in Revit DataStorage.
    /// </summary>
    public enum ViewCameraSidecarStorageState
    {
        None = 0,
        Valid = 1,
        Corrupt = 2,
        NewerSchemaVersion = 3
    }

    /// <summary>
    /// Domain-universal per-view camera metadata stored alongside a Revit <c>View3D</c> in project-only DataStorage.
    /// Feature-specific metadata belongs inside <see cref="Extensions"/> so <c>Platform/Camera</c> stays viewer-agnostic.
    /// </summary>
    public sealed class ViewCameraSidecar
    {
        public double HfovDegrees { get; set; } = CameraFovMath.DefaultHfovDegrees;

        public bool SyncRevitVfov { get; set; }

        public CameraProjectionMode? ProjectionOverride { get; set; }

        public double? VerticalShiftRad { get; set; }

        public string? TimeOfDayOverrideIso { get; set; }

        public Dictionary<string, string> Extensions { get; set; } =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Clamps numeric fields to safe ranges and ensures <see cref="Extensions"/> is non-null.
        /// </summary>
        public void Normalize()
        {
            HfovDegrees = CameraFovMath.ClampHfovDegrees(HfovDegrees);
            if (VerticalShiftRad.HasValue)
            {
                VerticalShiftRad = CameraFovMath.ClampVerticalShiftRad(VerticalShiftRad.Value);
            }

            if (string.IsNullOrWhiteSpace(TimeOfDayOverrideIso))
            {
                TimeOfDayOverrideIso = null;
            }

            if (Extensions == null)
            {
                Extensions = new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        /// <summary>
        /// Returns a normalized deep copy of this sidecar.
        /// </summary>
        public ViewCameraSidecar Clone()
        {
            var copy = new ViewCameraSidecar
            {
                HfovDegrees = HfovDegrees,
                SyncRevitVfov = SyncRevitVfov,
                ProjectionOverride = ProjectionOverride,
                VerticalShiftRad = VerticalShiftRad,
                TimeOfDayOverrideIso = TimeOfDayOverrideIso,
                Extensions = Extensions != null
                    ? new Dictionary<string, string>(Extensions, StringComparer.Ordinal)
                    : new Dictionary<string, string>(StringComparer.Ordinal)
            };
            copy.Normalize();
            return copy;
        }

        /// <summary>
        /// Performs value-based structural comparison between two <see cref="ViewCameraSidecar"/> instances,
        /// including numeric tolerance (<c>1e-9</c>) and ordinal dictionary equality for <see cref="Extensions"/>.
        /// </summary>
        public static bool AreEquivalent(ViewCameraSidecar? left, ViewCameraSidecar? right)
        {
            if (ReferenceEquals(left, right))
            {
                return true;
            }

            if (left == null || right == null)
            {
                return false;
            }

            if (Math.Abs(left.HfovDegrees - right.HfovDegrees) > 1e-9)
            {
                return false;
            }

            if (left.SyncRevitVfov != right.SyncRevitVfov)
            {
                return false;
            }

            if (left.ProjectionOverride != right.ProjectionOverride)
            {
                return false;
            }

            if (left.VerticalShiftRad.HasValue != right.VerticalShiftRad.HasValue)
            {
                return false;
            }

            if (left.VerticalShiftRad.HasValue &&
                Math.Abs(left.VerticalShiftRad.Value - right.VerticalShiftRad!.Value) > 1e-9)
            {
                return false;
            }

            if (!string.Equals(left.TimeOfDayOverrideIso, right.TimeOfDayOverrideIso, StringComparison.Ordinal))
            {
                return false;
            }

            int leftCount = left.Extensions?.Count ?? 0;
            int rightCount = right.Extensions?.Count ?? 0;
            if (leftCount != rightCount)
            {
                return false;
            }

            if (leftCount > 0 && left.Extensions != null && right.Extensions != null)
            {
                foreach (KeyValuePair<string, string> kvp in left.Extensions)
                {
                    if (!right.Extensions.TryGetValue(kvp.Key, out string? otherValue) ||
                        !string.Equals(kvp.Value, otherValue, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Document-level container of per-<c>View3D.UniqueId</c> camera sidecars with schema-version metadata.
    /// </summary>
    public sealed class ViewCameraSidecarStore
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        public Dictionary<string, ViewCameraSidecar> Sidecars { get; set; } =
            new Dictionary<string, ViewCameraSidecar>(StringComparer.Ordinal);

        [JsonIgnore]
        public bool IsReadOnlySchema { get; set; }

        [JsonIgnore]
        public int StoredSchemaVersion { get; set; } = CurrentSchemaVersion;

        /// <summary>
        /// Removes sidecar entries whose keys do not match any ID in <paramref name="validViewUniqueIds"/>.
        /// </summary>
        public int PruneOrphans(IEnumerable<string> validViewUniqueIds)
        {
            if (validViewUniqueIds == null)
            {
                throw new ArgumentNullException(nameof(validViewUniqueIds));
            }

            if (Sidecars == null || Sidecars.Count == 0)
            {
                return 0;
            }

            var validSet = new HashSet<string>(validViewUniqueIds, StringComparer.Ordinal);
            var orphanKeys = new List<string>();
            foreach (string key in Sidecars.Keys)
            {
                if (!validSet.Contains(key))
                {
                    orphanKeys.Add(key);
                }
            }

            foreach (string orphanKey in orphanKeys)
            {
                Sidecars.Remove(orphanKey);
            }

            return orphanKeys.Count;
        }

        /// <summary>
        /// Returns a deep-cloned, normalized copy of this store.
        /// </summary>
        public ViewCameraSidecarStore CloneNormalized()
        {
            var copy = new ViewCameraSidecarStore
            {
                SchemaVersion = CurrentSchemaVersion,
                IsReadOnlySchema = IsReadOnlySchema,
                StoredSchemaVersion = StoredSchemaVersion
            };

            if (Sidecars != null)
            {
                foreach (KeyValuePair<string, ViewCameraSidecar> kvp in Sidecars)
                {
                    if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value == null)
                    {
                        continue;
                    }

                    copy.Sidecars[kvp.Key] = kvp.Value.Clone();
                }
            }

            return copy;
        }
    }

    /// <summary>
    /// Typed result of parsing a serialized <see cref="ViewCameraSidecarStore"/> payload.
    /// </summary>
    public sealed class ViewCameraSidecarParseResult
    {
        public ViewCameraSidecarStorageState State { get; set; }
        public ViewCameraSidecarStore Store { get; set; } = new ViewCameraSidecarStore();
        public int StoredSchemaVersion { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// Deterministic UTF-8 JSON serializer and defensive deserializer for <see cref="ViewCameraSidecarStore"/>.
    /// </summary>
    public static class ViewCameraSidecarSerializer
    {
        private static readonly JsonSerializerSettings SerializerSettings = CreateSettings();

        private static JsonSerializerSettings CreateSettings()
        {
            var settings = new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                DateParseHandling = DateParseHandling.None,
                DateTimeZoneHandling = DateTimeZoneHandling.Utc
            };
            settings.Converters.Add(new StringEnumConverter());
            return settings;
        }

        /// <summary>
        /// Serializes a normalized copy of <paramref name="store"/> to JSON using <see cref="ViewCameraSidecarStore.CurrentSchemaVersion"/>.
        /// </summary>
        public static string Serialize(ViewCameraSidecarStore store)
        {
            if (store == null)
            {
                throw new ArgumentNullException(nameof(store));
            }

            ViewCameraSidecarStore normalized = store.CloneNormalized();
            normalized.SchemaVersion = ViewCameraSidecarStore.CurrentSchemaVersion;
            return JsonConvert.SerializeObject(normalized, SerializerSettings);
        }

        /// <summary>
        /// Parses a JSON payload without throwing on corrupt or future-schema (<c>SchemaVersion &gt; 1</c>) data.
        /// </summary>
        public static ViewCameraSidecarParseResult Deserialize(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new ViewCameraSidecarParseResult
                {
                    State = ViewCameraSidecarStorageState.Corrupt,
                    Store = new ViewCameraSidecarStore { StoredSchemaVersion = 0 },
                    ErrorMessage = "Stored camera view sidecar JSON is empty."
                };
            }

            try
            {
                JObject root;
                using (var stringReader = new StringReader(json!))
                using (var jsonReader = new JsonTextReader(stringReader) { DateParseHandling = DateParseHandling.None })
                {
                    root = JObject.Load(jsonReader);
                }
                JToken? versionToken = root[nameof(ViewCameraSidecarStore.SchemaVersion)];
                if (versionToken == null || versionToken.Type != JTokenType.Integer)
                {
                    return new ViewCameraSidecarParseResult
                    {
                        State = ViewCameraSidecarStorageState.Corrupt,
                        Store = new ViewCameraSidecarStore { StoredSchemaVersion = 0 },
                        ErrorMessage = "Stored camera view sidecar JSON is missing an integer SchemaVersion."
                    };
                }

                int schemaVersion = versionToken.Value<int>();
                if (schemaVersion <= 0)
                {
                    return new ViewCameraSidecarParseResult
                    {
                        State = ViewCameraSidecarStorageState.Corrupt,
                        StoredSchemaVersion = schemaVersion,
                        Store = new ViewCameraSidecarStore { StoredSchemaVersion = schemaVersion },
                        ErrorMessage = $"Stored camera view sidecar payload has invalid SchemaVersion {schemaVersion}."
                    };
                }

                if (schemaVersion > ViewCameraSidecarStore.CurrentSchemaVersion)
                {
                    var readOnlyStore = new ViewCameraSidecarStore
                    {
                        SchemaVersion = schemaVersion,
                        IsReadOnlySchema = true,
                        StoredSchemaVersion = schemaVersion
                    };

                    return new ViewCameraSidecarParseResult
                    {
                        State = ViewCameraSidecarStorageState.NewerSchemaVersion,
                        StoredSchemaVersion = schemaVersion,
                        Store = readOnlyStore,
                        ErrorMessage = $"Stored camera view sidecars use SchemaVersion {schemaVersion}, which is newer than supported SchemaVersion {ViewCameraSidecarStore.CurrentSchemaVersion}. Sidecar storage is read-only to prevent data loss."
                    };
                }

                ViewCameraSidecarStore? deserialized = root.ToObject<ViewCameraSidecarStore>(
                    JsonSerializer.Create(SerializerSettings));
                if (deserialized == null)
                {
                    return new ViewCameraSidecarParseResult
                    {
                        State = ViewCameraSidecarStorageState.Corrupt,
                        StoredSchemaVersion = schemaVersion,
                        Store = new ViewCameraSidecarStore { StoredSchemaVersion = schemaVersion },
                        ErrorMessage = "Failed to materialize ViewCameraSidecarStore from JSON."
                    };
                }

                ViewCameraSidecarStore normalized = deserialized.CloneNormalized();
                normalized.SchemaVersion = schemaVersion;
                normalized.StoredSchemaVersion = schemaVersion;
                normalized.IsReadOnlySchema = false;

                return new ViewCameraSidecarParseResult
                {
                    State = ViewCameraSidecarStorageState.Valid,
                    StoredSchemaVersion = schemaVersion,
                    Store = normalized
                };
            }
            catch (Exception ex)
            {
                return new ViewCameraSidecarParseResult
                {
                    State = ViewCameraSidecarStorageState.Corrupt,
                    Store = new ViewCameraSidecarStore { StoredSchemaVersion = 0 },
                    ErrorMessage = $"Corrupt camera view sidecar JSON: {ex.Message}"
                };
            }
        }
    }
}
