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
                _ => null
            };
        }

        public static TilesViewerIpcEnvelope? DeserializeViewerMessage(string json)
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
                "ready" => obj.ToObject<ReadyMessage>(serializer),
                "initialized" => obj.ToObject<InitializedMessage>(serializer),
                "tilesStatus" => obj.ToObject<TilesStatusMessage>(serializer),
                "interactionModeChanged" => obj.ToObject<InteractionModeChangedMessage>(serializer),
                "modelMoved" => obj.ToObject<ModelMovedMessage>(serializer),
                "lotBoundaryDrawn" => obj.ToObject<LotBoundaryDrawnMessage>(serializer),
                "streetGradePicked" => obj.ToObject<StreetGradePickedMessage>(serializer),
                "cameraState" => obj.ToObject<CameraStateMessage>(serializer),
                "cameraChanged" => obj.ToObject<CameraChangedMessage>(serializer),
                "error" => obj.ToObject<ErrorMessage>(serializer),
                "log" => obj.ToObject<LogMessage>(serializer),
                _ => null
            };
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
