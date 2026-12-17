using System;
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
            NullValueHandling = NullValueHandling.Ignore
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

            JObject obj = JObject.Parse(json);
            if (!IsSupportedSchemaVersion(obj))
            {
                return null;
            }

            string? type = obj["type"]?.Value<string>();
            return type switch
            {
                "init" => obj.ToObject<InitMessage>(),
                "loadModel" => obj.ToObject<LoadModelMessage>(),
                "updatePlacement" => obj.ToObject<UpdatePlacementMessage>(),
                "flyToModel" => obj.ToObject<FlyToModelMessage>(),
                "setPlanView" => obj.ToObject<SetPlanViewMessage>(),
                "resetNorth" => obj.ToObject<ResetNorthMessage>(),
                "setInteractionMode" => obj.ToObject<SetInteractionModeMessage>(),
                "setLotBoundaries" => obj.ToObject<SetLotBoundariesMessage>(),
                "setCamera" => obj.ToObject<SetCameraMessage>(),
                _ => null
            };
        }

        public static TilesViewerIpcEnvelope? DeserializeViewerMessage(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            JObject obj = JObject.Parse(json);
            if (!IsSupportedSchemaVersion(obj))
            {
                return null;
            }

            string? type = obj["type"]?.Value<string>();
            return type switch
            {
                "ready" => obj.ToObject<ReadyMessage>(),
                "initialized" => obj.ToObject<InitializedMessage>(),
                "tilesStatus" => obj.ToObject<TilesStatusMessage>(),
                "interactionModeChanged" => obj.ToObject<InteractionModeChangedMessage>(),
                "modelMoved" => obj.ToObject<ModelMovedMessage>(),
                "lotBoundaryDrawn" => obj.ToObject<LotBoundaryDrawnMessage>(),
                "streetGradePicked" => obj.ToObject<StreetGradePickedMessage>(),
                "error" => obj.ToObject<ErrorMessage>(),
                "log" => obj.ToObject<LogMessage>(),
                _ => null
            };
        }

        private static bool IsSupportedSchemaVersion(JObject obj)
        {
            JToken? versionToken = obj["schemaVersion"];
            return versionToken != null && versionToken.Type == JTokenType.Integer && versionToken.Value<int>() == 1;
        }
    }
}
