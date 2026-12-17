using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Contracts;

namespace SyntheticTests.Fixtures
{
    public sealed class Fake3DTilesViewerHost : I3DTilesViewerHost
    {
        public event Action? ReadyReceived;
        public event Action<string>? InitializedReceived;
        public event Action<string, string?>? TilesStatusReceived;
        public event Action<string>? InteractionModeChangedReceived;
        public event Action<double, double, bool>? ModelMovedReceived;
        public event Action<IReadOnlyList<EnuPoint2DPayload>>? LotBoundaryDrawnReceived;
        public event Action<double>? StreetGradePickedReceived;
        public event EventHandler<CameraStatePayload>? CameraStateReceived;
        public event EventHandler<CameraChangedPayload>? CameraChangedReceived;
        public event Action<string, string>? ErrorReceived;
        public event Action<string, string>? LogReceived;
        public event Action<string>? ProcessFailed;

        public int StartCount { get; private set; }
        public int ReloadCount { get; private set; }
        public int RecreateCount { get; private set; }
        public int FlyToModelCount { get; private set; }
        public int RequestCameraStateCallCount { get; private set; }
        public bool Disposed { get; private set; }
        public CameraStatePayload? NextCameraStateToReturn { get; set; }
        public Func<CancellationToken, Task<CameraStatePayload?>>? RequestCameraStateHandler { get; set; }

        public List<InitPayload> SentInits { get; } = new List<InitPayload>();
        public List<(LoadModelPayload Payload, byte[] Bytes)> SentLoadModels { get; } = new List<(LoadModelPayload, byte[])>();
        public List<UpdatePlacementPayload> SentUpdatePlacements { get; } = new List<UpdatePlacementPayload>();
        public List<SetInteractionModePayload> SentInteractionModes { get; } = new List<SetInteractionModePayload>();
        public List<SetLotBoundariesPayload> SentLotBoundaries { get; } = new List<SetLotBoundariesPayload>();
        public List<SetCameraPayload> SentCameras { get; } = new List<SetCameraPayload>();
        public List<SetSunPayload> SentSuns { get; } = new List<SetSunPayload>();
        public List<SetSafeFramePayload> SentSafeFrames { get; } = new List<SetSafeFramePayload>();
        public List<CaptureImageRequest> SentCaptures { get; } = new List<CaptureImageRequest>();
        public CaptureImageResult? NextCaptureResultToReturn { get; set; }
        public Func<CaptureImageRequest, CancellationToken, Task<CaptureImageResult>>? CaptureImageHandler { get; set; }
        public List<string> CallLog { get; } = new List<string>();

        public void Start() { StartCount++; CallLog.Add("start"); }
        public void SendInit(InitPayload payload) { SentInits.Add(payload); CallLog.Add("init"); }
        public void SendLoadModel(LoadModelPayload payload, byte[] glbBytes) { SentLoadModels.Add((payload, glbBytes)); CallLog.Add("loadModel"); }
        public void SendUpdatePlacement(UpdatePlacementPayload payload) { SentUpdatePlacements.Add(payload); CallLog.Add("updatePlacement"); }
        public void SendSetInteractionMode(SetInteractionModePayload payload) { SentInteractionModes.Add(payload); CallLog.Add("setInteractionMode"); }
        public void SendSetLotBoundaries(SetLotBoundariesPayload payload) { SentLotBoundaries.Add(payload); CallLog.Add("setLotBoundaries"); }
        public void SendSetCamera(SetCameraPayload payload) { SentCameras.Add(payload); CallLog.Add("setCamera"); }
        public void SendSetSun(SetSunPayload payload) { SentSuns.Add(payload); CallLog.Add("setSun"); }
        public void SendSetSafeFrame(SetSafeFramePayload payload) { SentSafeFrames.Add(payload); CallLog.Add("setSafeFrame"); }
        public Task<CameraStatePayload?> RequestCameraStateAsync(CancellationToken cancellationToken = default)
        {
            RequestCameraStateCallCount++;
            CallLog.Add("requestCameraState");
            if (RequestCameraStateHandler != null)
            {
                return RequestCameraStateHandler(cancellationToken);
            }

            if (NextCameraStateToReturn != null)
            {
                CameraStateReceived?.Invoke(this, NextCameraStateToReturn);
            }

            return Task.FromResult(NextCameraStateToReturn);
        }
        public Task<CaptureImageResult> CaptureImageAsync(CaptureImageRequest request, CancellationToken cancellationToken = default)
        {
            SentCaptures.Add(request);
            CallLog.Add("captureImage");
            if (CaptureImageHandler != null)
            {
                return CaptureImageHandler(request, cancellationToken);
            }

            if (NextCaptureResultToReturn != null)
            {
                return Task.FromResult(NextCaptureResultToReturn);
            }

            return Task.FromResult(new CaptureImageResult
            {
                PngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
                WidthPx = request.UseViewportSize ? 1200 : request.WidthPx,
                HeightPx = request.UseViewportSize ? 800 : request.HeightPx,
                AttributionText = "Map data © Google"
            });
        }
        public void SendFlyToModel() { FlyToModelCount++; CallLog.Add("flyToModel"); }
        public void Reload() { ReloadCount++; CallLog.Add("reload"); }
        public void Recreate() { RecreateCount++; CallLog.Add("recreate"); }
        public void Dispose() { Disposed = true; CallLog.Add("dispose"); }

        public void RaiseReady() => ReadyReceived?.Invoke();
        public void RaiseInitialized(string cesiumVersion = "1.148.1") => InitializedReceived?.Invoke(cesiumVersion);
        public void RaiseTilesStatus(string status, string? message = null) => TilesStatusReceived?.Invoke(status, message);
        public void RaiseInteractionModeChanged(string mode) => InteractionModeChangedReceived?.Invoke(mode);
        public void RaiseModelMoved(double deltaEastMeters, double deltaNorthMeters, bool final) =>
            ModelMovedReceived?.Invoke(deltaEastMeters, deltaNorthMeters, final);
        public void RaiseLotBoundaryDrawn(IReadOnlyList<EnuPoint2DPayload> verticesEnu) =>
            LotBoundaryDrawnReceived?.Invoke(verticesEnu);
        public void RaiseStreetGradePicked(double wgs84EllipsoidHeightMeters) =>
            StreetGradePickedReceived?.Invoke(wgs84EllipsoidHeightMeters);
        public void RaiseCameraState(CameraStatePayload payload) =>
            CameraStateReceived?.Invoke(this, payload);
        public void RaiseCameraChanged(CameraChangedPayload payload) =>
            CameraChangedReceived?.Invoke(this, payload);
        public void RaiseError(string code, string message) => ErrorReceived?.Invoke(code, message);
        public void RaiseLog(string level, string message) => LogReceived?.Invoke(level, message);
        public void RaiseProcessFailed(string reason = "RenderProcessExited") => ProcessFailed?.Invoke(reason);
    }
}
