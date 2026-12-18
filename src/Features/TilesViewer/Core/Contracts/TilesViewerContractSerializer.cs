using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Synthetic.Features.TilesViewer.Contracts
{
    /// <summary>
    /// Serializes and deserializes locked v1 JSON IPC envelopes for the 3D Tiles Viewer.
    /// </summary>
    public static class TilesViewerContractSerializer
    {
        public const int MaxCaptureBase64Length = 64 * 1024 * 1024;

        private static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.None,
            NullValueHandling = NullValueHandling.Ignore,
            DateParseHandling = DateParseHandling.None
        };

        public static string Serialize(TilesViewerIpcEnvelope message)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }

            return JsonConvert.SerializeObject(message, SerializerSettings);
        }

        public static TilesViewerIpcEnvelope? DeserializeHostMessage(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            JObject obj = ParseObjectWithoutDateCoercion(json);
            if (!IsSupportedSchemaVersion(obj))
            {
                return null;
            }

            JsonSerializer serializer = JsonSerializer.Create(SerializerSettings);
            string? type = obj["type"]?.Value<string>();
            return type switch
            {
                "init" => obj.ToObject<InitMessage>(serializer),
                "loadModel" => obj.ToObject<LoadModelMessage>(serializer),
                "updatePlacement" => obj.ToObject<UpdatePlacementMessage>(serializer),
                "flyToModel" => obj.ToObject<FlyToModelMessage>(serializer),
                "setPlanView" => obj.ToObject<SetPlanViewMessage>(serializer),
                "resetNorth" => obj.ToObject<ResetNorthMessage>(serializer),
                "setInteractionMode" => obj.ToObject<SetInteractionModeMessage>(serializer),
                "setLotBoundaries" => obj.ToObject<SetLotBoundariesMessage>(serializer),
                "setCamera" => obj.ToObject<SetCameraMessage>(serializer),
                "requestCameraState" => obj.ToObject<RequestCameraStateMessage>(serializer),
                "setSun" => obj.ToObject<SetSunMessage>(serializer),
                "setSafeFrame" => obj.ToObject<SetSafeFrameMessage>(serializer),
                "captureImage" => obj.ToObject<CaptureImageMessage>(serializer),
                _ => null
            };
        }

        public static TilesViewerIpcEnvelope? DeserializeViewerMessage(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            if (json.IndexOf("\"captureResult\"", StringComparison.Ordinal) >= 0 &&
                TryPeekEnvelopeHeader(json, out int schemaVersion, out string? peekType) &&
                string.Equals(peekType, "captureResult", StringComparison.Ordinal))
            {
                return schemaVersion == 1 ? DeserializeCaptureResultStreaming(json) : null;
            }

            JObject obj = ParseObjectWithoutDateCoercion(json);
            if (!IsSupportedSchemaVersion(obj))
            {
                return null;
            }

            JsonSerializer serializer = JsonSerializer.Create(SerializerSettings);
            string? type = obj["type"]?.Value<string>();
            return type switch
            {
                "ready" => obj.ToObject<ReadyMessage>(serializer),
                "initialized" => obj.ToObject<InitializedMessage>(serializer),
                "tilesStatus" => obj.ToObject<TilesStatusMessage>(serializer),
                "interactionModeChanged" => obj.ToObject<InteractionModeChangedMessage>(serializer),
                "modelMoved" => obj.ToObject<ModelMovedMessage>(serializer),
                "lotBoundaryDrawn" => obj.ToObject<LotBoundaryDrawnMessage>(serializer),
                "streetGradePicked" => obj.ToObject<StreetGradePickedMessage>(serializer),
                "cameraState" => obj.ToObject<CameraStateMessage>(serializer),
                "cameraChanged" => obj.ToObject<CameraChangedMessage>(serializer),
                "captureResult" => DeserializeCaptureResultStreaming(json),
                "error" => obj.ToObject<ErrorMessage>(serializer),
                "log" => obj.ToObject<LogMessage>(serializer),
                _ => null
            };
        }

        private static bool TryPeekEnvelopeHeader(string json, out int schemaVersion, out string? type)
        {
            schemaVersion = 0;
            type = null;
            using var stringReader = new StringReader(json);
            using var reader = new JsonTextReader(stringReader) { DateParseHandling = DateParseHandling.None };

            if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
            {
                return false;
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonToken.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonToken.PropertyName)
                {
                    continue;
                }

                string prop = (string)reader.Value!;
                if (!reader.Read())
                {
                    break;
                }

                if (string.Equals(prop, "schemaVersion", StringComparison.Ordinal))
                {
                    if (reader.TokenType == JsonToken.Integer && reader.Value != null)
                    {
                        schemaVersion = Convert.ToInt32(reader.Value);
                    }
                }
                else if (string.Equals(prop, "type", StringComparison.Ordinal))
                {
                    if (reader.TokenType == JsonToken.String)
                    {
                        type = reader.Value as string;
                    }
                }
                else if (reader.TokenType == JsonToken.StartObject || reader.TokenType == JsonToken.StartArray)
                {
                    reader.Skip();
                }

                if (schemaVersion != 0 && type != null)
                {
                    return true;
                }
            }

            return type != null;
        }

        private static CaptureResultMessage DeserializeCaptureResultStreaming(string json)
        {
            using var stringReader = new StringReader(json);
            using var reader = new JsonTextReader(stringReader) { DateParseHandling = DateParseHandling.None };

            var message = new CaptureResultMessage();
            if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
            {
                throw new JsonSerializationException("Expected JSON object for captureResult.");
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonToken.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonToken.PropertyName)
                {
                    continue;
                }

                string prop = (string)reader.Value!;
                if (!reader.Read())
                {
                    break;
                }

                switch (prop)
                {
                    case "schemaVersion":
                        if (reader.TokenType == JsonToken.Integer && reader.Value != null)
                        {
                            message.SchemaVersion = Convert.ToInt32(reader.Value);
                        }
                        break;
                    case "type":
                        message.Type = reader.Value as string ?? "captureResult";
                        break;
                    case "requestId":
                        message.RequestId = reader.Value as string;
                        break;
                    case "payload":
                        if (reader.TokenType == JsonToken.StartObject)
                        {
                            ReadCaptureResultPayload(reader, message.Payload);
                        }
                        else if (reader.TokenType == JsonToken.StartArray)
                        {
                            reader.Skip();
                        }
                        break;
                    default:
                        if (reader.TokenType == JsonToken.StartObject || reader.TokenType == JsonToken.StartArray)
                        {
                            reader.Skip();
                        }
                        break;
                }
            }

            return message;
        }

        private static void ReadCaptureResultPayload(JsonTextReader reader, CaptureResultPayload payload)
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonToken.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonToken.PropertyName)
                {
                    continue;
                }

                string prop = (string)reader.Value!;
                if (!reader.Read())
                {
                    break;
                }

                switch (prop)
                {
                    case "pngBase64":
                    {
                        string base64 = reader.Value as string ?? string.Empty;
                        if (base64.Length > MaxCaptureBase64Length)
                        {
                            throw new InvalidOperationException(
                                $"Captured PNG Base64 payload exceeded the {MaxCaptureBase64Length} byte ceiling (CAPTURE_FAILED).");
                        }

                        payload.PngBase64 = base64;
                        break;
                    }
                    case "widthPx":
                        if (reader.Value != null) payload.WidthPx = Convert.ToInt32(reader.Value);
                        break;
                    case "heightPx":
                        if (reader.Value != null) payload.HeightPx = Convert.ToInt32(reader.Value);
                        break;
                    case "tilesTimedOut":
                        if (reader.Value != null) payload.TilesTimedOut = Convert.ToBoolean(reader.Value);
                        break;
                    case "tilesDegraded":
                        if (reader.Value != null) payload.TilesDegraded = Convert.ToBoolean(reader.Value);
                        break;
                    case "attributionText":
                        payload.AttributionText = reader.Value as string ?? string.Empty;
                        break;
                    case "warningMessage":
                        payload.WarningMessage = reader.Value as string;
                        break;
                    default:
                        if (reader.TokenType == JsonToken.StartObject || reader.TokenType == JsonToken.StartArray)
                        {
                            reader.Skip();
                        }
                        break;
                }
            }
        }

        private static JObject ParseObjectWithoutDateCoercion(string json)
        {
            using var stringReader = new StringReader(json);
            using var jsonReader = new JsonTextReader(stringReader) { DateParseHandling = DateParseHandling.None };
            return JObject.Load(jsonReader);
        }

        private static bool IsSupportedSchemaVersion(JObject obj)
        {
            JToken? versionToken = obj["schemaVersion"];
            return versionToken != null && versionToken.Type == JTokenType.Integer && versionToken.Value<int>() == 1;
        }
    }
}
