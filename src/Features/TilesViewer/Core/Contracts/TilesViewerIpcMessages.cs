using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Synthetic.Features.TilesViewer.Contracts
{
    /// <summary>
    /// Base envelope for locked v1 JSON IPC messages between the Revit host and <c>web/3d-tiles-viewer</c>.
    /// </summary>
    public abstract class TilesViewerIpcEnvelope
    {
        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; } = 1;

        [JsonProperty("type")]
        public string Type { get; set; } = string.Empty;

        [JsonProperty("requestId", NullValueHandling = NullValueHandling.Ignore)]
        public string? RequestId { get; set; }
    }

    public sealed class EmptyIpcPayload
    {
    }

    public sealed class GeoOriginPayload
    {
        [JsonProperty("latDeg")]
        public double LatDeg { get; set; }

        [JsonProperty("lonDeg")]
        public double LonDeg { get; set; }

        [JsonProperty("ellipsoidHeightMeters")]
        public double EllipsoidHeightMeters { get; set; }
    }

    public sealed class EnuOffsetMetersPayload
    {
        [JsonProperty("east")]
        public double East { get; set; }

        [JsonProperty("north")]
        public double North { get; set; }

        [JsonProperty("up")]
        public double Up { get; set; }
    }

    public sealed class ModelPlacementPayload
    {
        [JsonProperty("origin")]
        public GeoOriginPayload Origin { get; set; } = new GeoOriginPayload();

        [JsonProperty("internalToEnuYawRad")]
        public double InternalToEnuYawRad { get; set; }

        [JsonProperty("originOffsetEnuMeters")]
        public EnuOffsetMetersPayload OriginOffsetEnuMeters { get; set; } = new EnuOffsetMetersPayload();
    }

    public sealed class InitPayload
    {
        [JsonProperty("apiKey")]
        public string ApiKey { get; set; } = string.Empty;

        [JsonProperty("cacheBytes")]
        public long CacheBytes { get; set; }

        [JsonProperty("cacheOverflowBytes")]
        public long CacheOverflowBytes { get; set; }
    }

    public sealed class InitMessage : TilesViewerIpcEnvelope
    {
        public InitMessage()
        {
            Type = "init";
        }

        [JsonProperty("payload")]
        public InitPayload Payload { get; set; } = new InitPayload();
    }

    public sealed class LoadModelPayload
    {
        [JsonProperty("revision")]
        public int Revision { get; set; }

        [JsonProperty("modelUrl")]
        public string ModelUrl { get; set; } = string.Empty;

        [JsonProperty("placement")]
        public ModelPlacementPayload Placement { get; set; } = new ModelPlacementPayload();
    }

    public sealed class LoadModelMessage : TilesViewerIpcEnvelope
    {
        public LoadModelMessage()
        {
            Type = "loadModel";
        }

        [JsonProperty("payload")]
        public LoadModelPayload Payload { get; set; } = new LoadModelPayload();
    }

    public sealed class EnuPoint2DPayload
    {
        [JsonProperty("east")]
        public double East { get; set; }

        [JsonProperty("north")]
        public double North { get; set; }
    }

    public sealed class LotBoundaryPolygonPayload
    {
        [JsonProperty("id")]
        public string Id { get; set; } = string.Empty;

        [JsonProperty("name")]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonProperty("verticesEnu")]
        public IReadOnlyList<EnuPoint2DPayload> VerticesEnu { get; set; } = Array.Empty<EnuPoint2DPayload>();
    }

    public sealed class SetLotBoundariesPayload
    {
        [JsonProperty("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonProperty("polygons")]
        public IReadOnlyList<LotBoundaryPolygonPayload> Polygons { get; set; } = Array.Empty<LotBoundaryPolygonPayload>();
    }

    public sealed class SetLotBoundariesMessage : TilesViewerIpcEnvelope
    {
        public SetLotBoundariesMessage()
        {
            Type = "setLotBoundaries";
        }

        [JsonProperty("payload")]
        public SetLotBoundariesPayload Payload { get; set; } = new SetLotBoundariesPayload();
    }

    public static class ViewerCameraFovModes
    {
        public const string Hfov = "hfov";
        public const string Vfov = "vfov";
    }

    public static class ViewerCameraProjections
    {
        public const string ThreePoint = "threePoint";
        public const string TwoPoint = "twoPoint";
        public const string Orthographic = "orthographic";
    }

    public sealed class EnuVec3Payload
    {
        [JsonProperty("east")]
        public double East { get; set; }

        [JsonProperty("north")]
        public double North { get; set; }

        [JsonProperty("up")]
        public double Up { get; set; }
    }

    public sealed class CameraPoseEnuPayload
    {
        [JsonProperty("positionEnu")]
        public EnuVec3Payload PositionEnu { get; set; } = new EnuVec3Payload();

        [JsonProperty("forwardEnu")]
        public EnuVec3Payload ForwardEnu { get; set; } = new EnuVec3Payload();

        [JsonProperty("upEnu")]
        public EnuVec3Payload UpEnu { get; set; } = new EnuVec3Payload();
    }

    public sealed class SetCameraPayload
    {
        [JsonProperty("pose")]
        public CameraPoseEnuPayload Pose { get; set; } = new CameraPoseEnuPayload();

        [JsonProperty("hfovDeg")]
        public double HfovDeg { get; set; } = 70.0;

        [JsonProperty("vfovDeg")]
        public double VfovDeg { get; set; } = 45.0;

        [JsonProperty("fovMode")]
        public string FovMode { get; set; } = ViewerCameraFovModes.Hfov;

        [JsonProperty("projection")]
        public string Projection { get; set; } = ViewerCameraProjections.ThreePoint;

        [JsonProperty("verticalShiftRad")]
        public double VerticalShiftRad { get; set; }

        [JsonProperty("orthoWidthMeters")]
        public double OrthoWidthMeters { get; set; } = 50.0;

        [JsonProperty("preservePosition", NullValueHandling = NullValueHandling.Ignore)]
        public bool? PreservePosition { get; set; }

        [JsonProperty("isProjectionOverride", NullValueHandling = NullValueHandling.Ignore)]
        public bool? IsProjectionOverride { get; set; }
    }

    public sealed class SetCameraMessage : TilesViewerIpcEnvelope
    {
        public SetCameraMessage()
        {
            Type = "setCamera";
        }

        [JsonProperty("payload")]
        public SetCameraPayload Payload { get; set; } = new SetCameraPayload();
    }

    public sealed class RequestCameraStateMessage : TilesViewerIpcEnvelope
    {
        public RequestCameraStateMessage()
        {
            Type = "requestCameraState";
        }

        [JsonProperty("payload")]
        public EmptyIpcPayload Payload { get; set; } = new EmptyIpcPayload();
    }

    public sealed class SetSunPayload
    {
        [JsonProperty("isoUtc")]
        public string IsoUtc { get; set; } = string.Empty;

        [JsonProperty("sourceLabel")]
        public string SourceLabel { get; set; } = string.Empty;

        [JsonProperty("isOverride")]
        public bool IsOverride { get; set; }
    }

    public sealed class SetSunMessage : TilesViewerIpcEnvelope
    {
        public SetSunMessage()
        {
            Type = "setSun";
        }

        [JsonProperty("payload")]
        public SetSunPayload Payload { get; set; } = new SetSunPayload();
    }

    public static class SafeFramePresets
    {
        public const string Viewport = "viewport";
        public const string FullHd = "fullHd";
        public const string UltraHd = "ultraHd";
        public const string Custom = "custom";
    }

    public sealed class SetSafeFramePayload
    {
        [JsonProperty("enabled")]
        public bool Enabled { get; set; }

        [JsonProperty("targetWidthPx")]
        public int TargetWidthPx { get; set; } = 1920;

        [JsonProperty("targetHeightPx")]
        public int TargetHeightPx { get; set; } = 1080;

        [JsonProperty("preset")]
        public string Preset { get; set; } = SafeFramePresets.FullHd;
    }

    public sealed class SetSafeFrameMessage : TilesViewerIpcEnvelope
    {
        public SetSafeFrameMessage()
        {
            Type = "setSafeFrame";
        }

        [JsonProperty("payload")]
        public SetSafeFramePayload Payload { get; set; } = new SetSafeFramePayload();
    }

    public sealed class CaptureImagePayload
    {
        [JsonProperty("widthPx")]
        public int WidthPx { get; set; }

        [JsonProperty("heightPx")]
        public int HeightPx { get; set; }

        [JsonProperty("useViewportSize")]
        public bool UseViewportSize { get; set; }

        [JsonProperty("timeoutMs")]
        public int TimeoutMs { get; set; } = 15000;
    }

    public sealed class CaptureImageMessage : TilesViewerIpcEnvelope
    {
        public CaptureImageMessage()
        {
            Type = "captureImage";
        }

        [JsonProperty("payload")]
        public CaptureImagePayload Payload { get; set; } = new CaptureImagePayload();
    }

    public sealed class CaptureImageRequest
    {
        public int WidthPx { get; set; }
        public int HeightPx { get; set; }
        public bool UseViewportSize { get; set; }
        public int TimeoutMs { get; set; } = 15000;
    }

    public sealed class CaptureImageResult
    {
        public byte[] PngBytes { get; set; } = Array.Empty<byte>();
        public int WidthPx { get; set; }
        public int HeightPx { get; set; }
        public bool TilesTimedOut { get; set; }
        public bool TilesDegraded { get; set; }
        public string AttributionText { get; set; } = string.Empty;
        public string? WarningMessage { get; set; }
    }

    public sealed class UpdatePlacementPayload
    {
        [JsonProperty("placement")]
        public ModelPlacementPayload Placement { get; set; } = new ModelPlacementPayload();

        [JsonProperty("flyTo", NullValueHandling = NullValueHandling.Ignore)]
        public bool? FlyTo { get; set; }

        [JsonProperty("lotBoundaries", NullValueHandling = NullValueHandling.Ignore)]
        public SetLotBoundariesPayload? LotBoundaries { get; set; }
    }

    public sealed class UpdatePlacementMessage : TilesViewerIpcEnvelope
    {
        public UpdatePlacementMessage()
        {
            Type = "updatePlacement";
        }

        [JsonProperty("payload")]
        public UpdatePlacementPayload Payload { get; set; } = new UpdatePlacementPayload();
    }

    public sealed class FlyToModelMessage : TilesViewerIpcEnvelope
    {
        public FlyToModelMessage()
        {
            Type = "flyToModel";
        }

        [JsonProperty("payload")]
        public EmptyIpcPayload Payload { get; set; } = new EmptyIpcPayload();
    }

    public sealed class SetPlanViewMessage : TilesViewerIpcEnvelope
    {
        public SetPlanViewMessage()
        {
            Type = "setPlanView";
        }

        [JsonProperty("payload")]
        public EmptyIpcPayload Payload { get; set; } = new EmptyIpcPayload();
    }

    public sealed class ResetNorthMessage : TilesViewerIpcEnvelope
    {
        public ResetNorthMessage()
        {
            Type = "resetNorth";
        }

        [JsonProperty("payload")]
        public EmptyIpcPayload Payload { get; set; } = new EmptyIpcPayload();
    }

    public static class ViewerInteractionModes
    {
        public const string Navigate = "navigate";
        public const string MoveModel = "moveModel";
        public const string PickStreetGrade = "pickStreetGrade";
        public const string DrawLotBoundary = "drawLotBoundary";
    }

    public sealed class SetInteractionModePayload
    {
        [JsonProperty("mode")]
        public string Mode { get; set; } = ViewerInteractionModes.Navigate;
    }

    public sealed class SetInteractionModeMessage : TilesViewerIpcEnvelope
    {
        public SetInteractionModeMessage()
        {
            Type = "setInteractionMode";
        }

        [JsonProperty("payload")]
        public SetInteractionModePayload Payload { get; set; } = new SetInteractionModePayload();
    }

    public sealed class InteractionModeChangedPayload
    {
        [JsonProperty("mode")]
        public string Mode { get; set; } = ViewerInteractionModes.Navigate;
    }

    public sealed class InteractionModeChangedMessage : TilesViewerIpcEnvelope
    {
        public InteractionModeChangedMessage()
        {
            Type = "interactionModeChanged";
        }

        [JsonProperty("payload")]
        public InteractionModeChangedPayload Payload { get; set; } = new InteractionModeChangedPayload();
    }

    public sealed class ModelMovedPayload
    {
        [JsonProperty("deltaEastMeters")]
        public double DeltaEastMeters { get; set; }

        [JsonProperty("deltaNorthMeters")]
        public double DeltaNorthMeters { get; set; }

        [JsonProperty("final")]
        public bool Final { get; set; }
    }

    public sealed class ModelMovedMessage : TilesViewerIpcEnvelope
    {
        public ModelMovedMessage()
        {
            Type = "modelMoved";
        }

        [JsonProperty("payload")]
        public ModelMovedPayload Payload { get; set; } = new ModelMovedPayload();
    }

    public sealed class LotBoundaryDrawnPayload
    {
        [JsonProperty("verticesEnu")]
        public IReadOnlyList<EnuPoint2DPayload> VerticesEnu { get; set; } = Array.Empty<EnuPoint2DPayload>();
    }

    public sealed class LotBoundaryDrawnMessage : TilesViewerIpcEnvelope
    {
        public LotBoundaryDrawnMessage()
        {
            Type = "lotBoundaryDrawn";
        }

        [JsonProperty("payload")]
        public LotBoundaryDrawnPayload Payload { get; set; } = new LotBoundaryDrawnPayload();
    }

    public sealed class StreetGradePickedPayload
    {
        [JsonProperty("wgs84EllipsoidHeightMeters")]
        public double Wgs84EllipsoidHeightMeters { get; set; }
    }

    public sealed class StreetGradePickedMessage : TilesViewerIpcEnvelope
    {
        public StreetGradePickedMessage()
        {
            Type = "streetGradePicked";
        }

        [JsonProperty("payload")]
        public StreetGradePickedPayload Payload { get; set; } = new StreetGradePickedPayload();
    }

    public sealed class CameraStatePayload
    {
        [JsonProperty("pose")]
        public CameraPoseEnuPayload Pose { get; set; } = new CameraPoseEnuPayload();

        [JsonProperty("hfovDeg")]
        public double HfovDeg { get; set; } = 70.0;

        [JsonProperty("vfovDeg")]
        public double VfovDeg { get; set; } = 45.0;

        [JsonProperty("projection")]
        public string Projection { get; set; } = ViewerCameraProjections.ThreePoint;

        [JsonProperty("verticalShiftRad")]
        public double VerticalShiftRad { get; set; }

        [JsonProperty("orthoWidthMeters")]
        public double OrthoWidthMeters { get; set; } = 50.0;
    }

    public sealed class CameraStateMessage : TilesViewerIpcEnvelope
    {
        public CameraStateMessage()
        {
            Type = "cameraState";
        }

        [JsonProperty("payload")]
        public CameraStatePayload Payload { get; set; } = new CameraStatePayload();
    }

    public sealed class CameraChangedPayload
    {
        [JsonProperty("pose")]
        public CameraPoseEnuPayload Pose { get; set; } = new CameraPoseEnuPayload();

        [JsonProperty("verticalShiftRad")]
        public double VerticalShiftRad { get; set; }

        [JsonProperty("orthoWidthMeters")]
        public double OrthoWidthMeters { get; set; } = 50.0;
    }

    public sealed class CameraChangedMessage : TilesViewerIpcEnvelope
    {
        public CameraChangedMessage()
        {
            Type = "cameraChanged";
        }

        [JsonProperty("payload")]
        public CameraChangedPayload Payload { get; set; } = new CameraChangedPayload();
    }

    public sealed class CaptureResultPayload
    {
        [JsonProperty("pngBase64")]
        public string PngBase64 { get; set; } = string.Empty;

        [JsonProperty("widthPx")]
        public int WidthPx { get; set; }

        [JsonProperty("heightPx")]
        public int HeightPx { get; set; }

        [JsonProperty("tilesTimedOut")]
        public bool TilesTimedOut { get; set; }

        [JsonProperty("tilesDegraded")]
        public bool TilesDegraded { get; set; }

        [JsonProperty("attributionText")]
        public string AttributionText { get; set; } = string.Empty;

        [JsonProperty("warningMessage", NullValueHandling = NullValueHandling.Ignore)]
        public string? WarningMessage { get; set; }
    }

    public sealed class CaptureResultMessage : TilesViewerIpcEnvelope
    {
        public CaptureResultMessage()
        {
            Type = "captureResult";
        }

        [JsonProperty("payload")]
        public CaptureResultPayload Payload { get; set; } = new CaptureResultPayload();
    }

    public sealed class ReadyMessage : TilesViewerIpcEnvelope
    {
        public ReadyMessage()
        {
            Type = "ready";
        }

        [JsonProperty("payload")]
        public EmptyIpcPayload Payload { get; set; } = new EmptyIpcPayload();
    }

    public sealed class InitializedPayload
    {
        [JsonProperty("cesiumVersion")]
        public string CesiumVersion { get; set; } = string.Empty;
    }

    public sealed class InitializedMessage : TilesViewerIpcEnvelope
    {
        public InitializedMessage()
        {
            Type = "initialized";
        }

        [JsonProperty("payload")]
        public InitializedPayload Payload { get; set; } = new InitializedPayload();
    }

    public sealed class TilesStatusPayload
    {
        [JsonProperty("status")]
        public string Status { get; set; } = string.Empty;

        [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
        public string? Message { get; set; }
    }

    public sealed class TilesStatusMessage : TilesViewerIpcEnvelope
    {
        public TilesStatusMessage()
        {
            Type = "tilesStatus";
        }

        [JsonProperty("payload")]
        public TilesStatusPayload Payload { get; set; } = new TilesStatusPayload();
    }

    public sealed class ErrorPayload
    {
        [JsonProperty("code")]
        public string Code { get; set; } = string.Empty;

        [JsonProperty("message")]
        public string Message { get; set; } = string.Empty;
    }

    public sealed class ErrorMessage : TilesViewerIpcEnvelope
    {
        public ErrorMessage()
        {
            Type = "error";
        }

        [JsonProperty("payload")]
        public ErrorPayload Payload { get; set; } = new ErrorPayload();
    }

    public sealed class LogPayload
    {
        [JsonProperty("level")]
        public string Level { get; set; } = string.Empty;

        [JsonProperty("message")]
        public string Message { get; set; } = string.Empty;
    }

    public sealed class LogMessage : TilesViewerIpcEnvelope
    {
        public LogMessage()
        {
            Type = "log";
        }

        [JsonProperty("payload")]
        public LogPayload Payload { get; set; } = new LogPayload();
    }
}
