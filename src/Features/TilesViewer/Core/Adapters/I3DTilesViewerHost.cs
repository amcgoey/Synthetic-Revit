using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Synthetic.Features.TilesViewer.Contracts;

namespace Synthetic.Features.TilesViewer.Adapters
{
    /// <summary>
    /// Transport-agnostic seam between <c>Core/</c> viewer orchestration and the <c>Addin/</c> WebView2 host.
    /// </summary>
    public interface I3DTilesViewerHost : IDisposable
    {
        event Action? ReadyReceived;
        event Action<string>? InitializedReceived;
        event Action<string, string?>? TilesStatusReceived;
        event Action<string>? InteractionModeChangedReceived;
        event Action<double, double, bool>? ModelMovedReceived;
        event Action<IReadOnlyList<EnuPoint2DPayload>>? LotBoundaryDrawnReceived;
        event Action<double>? StreetGradePickedReceived;
        event EventHandler<CameraStatePayload>? CameraStateReceived;
        event EventHandler<CameraChangedPayload>? CameraChangedReceived;
        event Action<string, string>? ErrorReceived;
        event Action<string, string>? LogReceived;
        event Action<string>? ProcessFailed;

        void Start();
        void SendInit(InitPayload payload);
        void SendLoadModel(LoadModelPayload payload, byte[] glbBytes);
        void SendUpdatePlacement(UpdatePlacementPayload payload);
        void SendSetInteractionMode(SetInteractionModePayload payload);
        void SendSetLotBoundaries(SetLotBoundariesPayload payload);
        void SendSetCamera(SetCameraPayload payload);
        void SendSetSun(SetSunPayload payload);
        void SendSetSafeFrame(SetSafeFramePayload payload);
        Task<CameraStatePayload?> RequestCameraStateAsync(CancellationToken cancellationToken = default);
        Task<CaptureImageResult> CaptureImageAsync(CaptureImageRequest request, CancellationToken cancellationToken = default);
        void SendFlyToModel();
        void Reload();
        void Recreate();
    }
}
