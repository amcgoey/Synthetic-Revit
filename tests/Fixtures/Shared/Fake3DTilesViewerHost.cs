using System;
using System.Collections.Generic;
using Synthetic.Features.TilesViewer.Adapters;
using Synthetic.Features.TilesViewer.Contracts;

namespace SyntheticTests.Fixtures
{
    public sealed class Fake3DTilesViewerHost : I3DTilesViewerHost
    {
        public event Action? ReadyReceived;
        public event Action<string>? InitializedReceived;
        public event Action<string, string?>? TilesStatusReceived;
        public event Action<string, string>? ErrorReceived;
        public event Action<string, string>? LogReceived;
        public event Action<string>? ProcessFailed;

        public int StartCount { get; private set; }
        public int ReloadCount { get; private set; }
        public int RecreateCount { get; private set; }
        public int FlyToModelCount { get; private set; }
        public int SetPlanViewCount { get; private set; }
        public int ResetNorthCount { get; private set; }
        public bool Disposed { get; private set; }

        public List<InitPayload> SentInits { get; } = new List<InitPayload>();
        public List<(LoadModelPayload Payload, byte[] Bytes)> SentLoadModels { get; } = new List<(LoadModelPayload, byte[])>();

        public void Start() => StartCount++;
        public void SendInit(InitPayload payload) => SentInits.Add(payload);
        public void SendLoadModel(LoadModelPayload payload, byte[] glbBytes) => SentLoadModels.Add((payload, glbBytes));
        public void SendFlyToModel() => FlyToModelCount++;
        public void SendSetPlanView() => SetPlanViewCount++;
        public void SendResetNorth() => ResetNorthCount++;
        public void Reload() => ReloadCount++;
        public void Recreate() => RecreateCount++;
        public void Dispose() => Disposed = true;

        public void RaiseReady() => ReadyReceived?.Invoke();
        public void RaiseInitialized(string cesiumVersion = "1.148.1") => InitializedReceived?.Invoke(cesiumVersion);
        public void RaiseTilesStatus(string status, string? message = null) => TilesStatusReceived?.Invoke(status, message);
        public void RaiseError(string code, string message) => ErrorReceived?.Invoke(code, message);
        public void RaiseLog(string level, string message) => LogReceived?.Invoke(level, message);
        public void RaiseProcessFailed(string reason = "RenderProcessExited") => ProcessFailed?.Invoke(reason);
    }
}
