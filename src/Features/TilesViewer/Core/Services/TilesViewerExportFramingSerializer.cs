using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Models;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Pure <c>Core/</c> serializer for versioned <c>Extensions["tilesViewer"]</c> export framing payloads.
    /// </summary>
    public static class TilesViewerExportFramingSerializer
    {
        public const int CurrentSchemaVersion = 1;

        private sealed class FramingDto
        {
            [JsonProperty("schemaVersion")]
            public int SchemaVersion { get; set; }

            [JsonProperty("exportPreset")]
            public string ExportPreset { get; set; } = SafeFramePresets.FullHd;

            [JsonProperty("widthPx")]
            public int WidthPx { get; set; }

            [JsonProperty("heightPx")]
            public int HeightPx { get; set; }

            [JsonProperty("lockAspectRatio")]
            public bool LockAspectRatio { get; set; }
        }

        public static string Serialize(TilesViewerExportFraming framing)
        {
            if (framing == null)
            {
                throw new ArgumentNullException(nameof(framing));
            }

            TilesViewerExportFraming normalized = framing.Normalize();
            var dto = new FramingDto
            {
                SchemaVersion = CurrentSchemaVersion,
                ExportPreset = ToContractPreset(normalized.Preset),
                WidthPx = normalized.WidthPx,
                HeightPx = normalized.HeightPx,
                LockAspectRatio = normalized.LockAspectRatio
            };

            return JsonConvert.SerializeObject(dto, Formatting.None);
        }

        public static bool TryDeserialize(
            string? rawJson,
            out TilesViewerExportFraming? framing,
            out string? warningReason)
        {
            framing = null;
            warningReason = null;

            if (string.IsNullOrWhiteSpace(rawJson))
            {
                warningReason = "Payload is empty.";
                return false;
            }

            JObject root;
            try
            {
                JToken token = JToken.Parse(rawJson!);
                if (token is not JObject obj)
                {
                    warningReason = "Payload must be a JSON object.";
                    return false;
                }

                root = obj;
            }
            catch (JsonException ex)
            {
                warningReason = SanitizeSingleLine($"Invalid JSON ({ex.Message}).");
                return false;
            }

            JToken? schemaToken = root["schemaVersion"];
            if (schemaToken == null || schemaToken.Type != JTokenType.Integer)
            {
                warningReason = "Missing or non-integer schemaVersion.";
                return false;
            }

            int schemaVersion = schemaToken.Value<int>();
            if (schemaVersion != CurrentSchemaVersion)
            {
                warningReason = $"Unsupported schemaVersion {schemaVersion} (expected {CurrentSchemaVersion}).";
                return false;
            }

            JToken? presetToken = root["exportPreset"];
            if (presetToken == null || presetToken.Type != JTokenType.String ||
                !TryParseContractPreset(presetToken.Value<string>(), out ExportResolutionPreset preset))
            {
                warningReason = "Missing or unrecognized exportPreset.";
                return false;
            }

            JToken? widthToken = root["widthPx"];
            if (widthToken == null || widthToken.Type != JTokenType.Integer)
            {
                warningReason = "Missing or non-integer widthPx.";
                return false;
            }

            int widthPx = widthToken.Value<int>();
            if (widthPx <= 0)
            {
                warningReason = $"Invalid widthPx ({widthPx}); must be positive.";
                return false;
            }

            JToken? heightToken = root["heightPx"];
            if (heightToken == null || heightToken.Type != JTokenType.Integer)
            {
                warningReason = "Missing or non-integer heightPx.";
                return false;
            }

            int heightPx = heightToken.Value<int>();
            if (heightPx <= 0)
            {
                warningReason = $"Invalid heightPx ({heightPx}); must be positive.";
                return false;
            }

            JToken? lockToken = root["lockAspectRatio"];
            bool lockAspectRatio = lockToken == null || lockToken.Type != JTokenType.Boolean || lockToken.Value<bool>();

            framing = new TilesViewerExportFraming(preset, widthPx, heightPx, lockAspectRatio).Normalize();
            return true;
        }

        internal static string ToContractPreset(
            ExportResolutionPreset preset,
            string fallback = SafeFramePresets.FullHd) => preset switch
        {
            ExportResolutionPreset.Viewport => SafeFramePresets.Viewport,
            ExportResolutionPreset.FullHd => SafeFramePresets.FullHd,
            ExportResolutionPreset.UltraHd => SafeFramePresets.UltraHd,
            ExportResolutionPreset.Custom => SafeFramePresets.Custom,
            _ => fallback
        };

        private static bool TryParseContractPreset(string? value, out ExportResolutionPreset preset)
        {
            switch (value)
            {
                case SafeFramePresets.Viewport:
                    preset = ExportResolutionPreset.Viewport;
                    return true;
                case SafeFramePresets.FullHd:
                    preset = ExportResolutionPreset.FullHd;
                    return true;
                case SafeFramePresets.UltraHd:
                    preset = ExportResolutionPreset.UltraHd;
                    return true;
                case SafeFramePresets.Custom:
                    preset = ExportResolutionPreset.Custom;
                    return true;
                default:
                    preset = ExportResolutionPreset.FullHd;
                    return false;
            }
        }

        private static string SanitizeSingleLine(string message) =>
            message.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }
}
