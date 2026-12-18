using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Synthetic.Features.TilesViewer.Contracts;
using Synthetic.Features.TilesViewer.Services;

namespace Synthetic.Features.TilesViewer.Adapters
{
    /// <summary>
    /// Split <c>net48</c> / <c>net8.0+</c> <see cref="I3DTilesViewerHost"/> backed by
    /// <see cref="WebView2"/> (<c>HwndHost</c>) over <c>https://synthetic-viewer.local</c>
    /// (folder-mapped static assets) and in-memory <c>WebResourceRequested</c> <c>.glb</c>
    /// streaming on <c>https://synthetic-models.local</c>.
    /// All <c>CoreWebView2</c> calls are restricted to the <c>1.0.1264.42</c> API surface.
    /// </summary>
    public sealed class WebView2TilesViewerHost : I3DTilesViewerHost
    {
        public const string VirtualHostName = "synthetic-viewer.local";
        public const string VirtualOrigin = "https://synthetic-viewer.local/";
        public const string ModelVirtualHostName = "synthetic-models.local";
        public const string ModelVirtualOrigin = "https://synthetic-models.local/";

        private readonly Action<UIElement> _attachControl;
        private readonly ConcurrentDictionary<int, byte[]> _modelsByRevision = new ConcurrentDictionary<int, byte[]>();
        private readonly CameraStateRequestTracker _cameraStateRequests = new CameraStateRequestTracker();
        private readonly CaptureImageRequestTracker _captureRequests = new CaptureImageRequestTracker();

        private WebView2? _webView;
        private CoreWebView2Environment? _environment;
        private bool _disposed;
        private bool _starting;

        public WebView2TilesViewerHost(Action<UIElement> attachControl)
        {
            _attachControl = attachControl ?? throw new ArgumentNullException(nameof(attachControl));
        }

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

        public void Start()
        {
            if (_disposed || _starting)
            {
                return;
            }

            _starting = true;
            InitializeWebViewAsync();
        }

        public void SendInit(InitPayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            PostEnvelope(new InitMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payload
            });
        }

        public void SendLoadModel(LoadModelPayload payload, byte[] glbBytes)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (glbBytes == null) throw new ArgumentNullException(nameof(glbBytes));

            _modelsByRevision[payload.Revision] = glbBytes;
            foreach (int existingRevision in _modelsByRevision.Keys)
            {
                if (existingRevision != payload.Revision && existingRevision != payload.Revision - 1)
                {
                    _modelsByRevision.TryRemove(existingRevision, out _);
                }
            }

            PostEnvelope(new LoadModelMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payload
            });
        }

        public void SendFlyToModel()
        {
            PostEnvelope(new FlyToModelMessage { RequestId = Guid.NewGuid().ToString("N") });
        }

        public void SendUpdatePlacement(UpdatePlacementPayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            PostEnvelope(new UpdatePlacementMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payload
            });
        }

        public void SendSetInteractionMode(SetInteractionModePayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            PostEnvelope(new SetInteractionModeMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payload
            });
        }

        public void SendSetLotBoundaries(SetLotBoundariesPayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            PostEnvelope(new SetLotBoundariesMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payload
            });
        }

        public void SendSetCamera(SetCameraPayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            PostEnvelope(new SetCameraMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payload
            });
        }

        public void SendSetSun(SetSunPayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            PostEnvelope(new SetSunMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payload
            });
        }

        public void SendSetSafeFrame(SetSafeFramePayload payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            PostEnvelope(new SetSafeFrameMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Payload = payload
            });
        }

        public Task<CameraStatePayload?> RequestCameraStateAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed || _webView?.CoreWebView2 == null)
            {
                var canceled = new TaskCompletionSource<CameraStatePayload?>();
                canceled.SetCanceled();
                return canceled.Task;
            }

            return _cameraStateRequests.RequestAsync(PostEnvelope, cancellationToken);
        }

        public Task<CaptureImageResult> CaptureImageAsync(CaptureImageRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (_disposed || _webView?.CoreWebView2 == null)
            {
                var canceled = new TaskCompletionSource<CaptureImageResult>();
                canceled.SetCanceled();
                return canceled.Task;
            }

            return _captureRequests.RequestAsync(request, PostEnvelope, cancellationToken);
        }

        public void Reload()
        {
            if (_disposed || _webView?.CoreWebView2 == null)
            {
                return;
            }

            _cameraStateRequests.MarkNotInitialized();
            _captureRequests.MarkNotInitialized();
            _webView.CoreWebView2.Reload();
        }

        public void Recreate()
        {
            if (_disposed)
            {
                return;
            }

            _cameraStateRequests.MarkNotInitialized();
            _captureRequests.MarkNotInitialized();
            DisposeWebViewInstance();
            _environment = null;
            _starting = false;
            Start();
        }

        public static string GetUserDataFolderPath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "Synthetic", "WebView2");
        }

        public static string GetProcessTempUserDataFolderPath()
        {
            return Path.Combine(
                Path.GetTempPath(),
                "Synthetic",
                "WebView2",
                $"proc-{Process.GetCurrentProcess().Id}");
        }

        internal static bool IsUserDataFolderContention(Exception? ex)
        {
            const int HResultUdfContention = unchecked((int)0x8007139F);
            while (ex != null)
            {
                if (ex.HResult == HResultUdfContention)
                {
                    return true;
                }

                ex = ex.InnerException;
            }

            return false;
        }

        public static string? ResolveWebViewerRootDirectory()
        {
            string? addinRoot = GetSyntheticAddinRoot();
            if (!string.IsNullOrWhiteSpace(addinRoot))
            {
                string? fromAddinRoot = TryResolveFromPayloadDir(addinRoot!);
                if (fromAddinRoot != null)
                {
                    return fromAddinRoot;
                }
            }

            string? assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (!string.IsNullOrWhiteSpace(assemblyDir))
            {
                string? fromAssembly = TryResolveFromPayloadDir(assemblyDir!);
                if (fromAssembly != null)
                {
                    return fromAssembly;
                }
            }

            return TryWalkUpForDevRoot(assemblyDir ?? AppDomain.CurrentDomain.BaseDirectory);
        }

        private static string? GetSyntheticAddinRoot()
        {
#if NETFRAMEWORK
            return AppDomain.CurrentDomain.GetData("SYNTHETIC_ADDIN_ROOT") as string;
#else
            return AppContext.GetData("SYNTHETIC_ADDIN_ROOT") as string;
#endif
        }

        private static string? TryResolveFromPayloadDir(string payloadDir)
        {
            DirectoryInfo? parent = Directory.GetParent(payloadDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (parent != null)
            {
                string sharedCandidate = Path.Combine(parent.FullName, "Shared", "3DTilesViewer");
                if (HasViewerIndexHtml(sharedCandidate))
                {
                    return sharedCandidate;
                }
            }

            string directCandidate = Path.Combine(payloadDir, "Shared", "3DTilesViewer");
            if (HasViewerIndexHtml(directCandidate))
            {
                return directCandidate;
            }

            return null;
        }

        private static string? TryWalkUpForDevRoot(string? startDir)
        {
            if (string.IsNullOrWhiteSpace(startDir))
            {
                return null;
            }

            DirectoryInfo? dir = new DirectoryInfo(startDir);
            while (dir != null)
            {
                string staged = Path.Combine(dir.FullName, "output", "Synthetic", "Payload", "Shared", "3DTilesViewer");
                if (HasViewerIndexHtml(staged))
                {
                    return staged;
                }

                string dist = Path.Combine(dir.FullName, "web", "3d-tiles-viewer", "dist");
                if (HasViewerIndexHtml(dist))
                {
                    return dist;
                }

                dir = dir.Parent;
            }

            return null;
        }

        private static bool HasViewerIndexHtml(string directory)
        {
            return Directory.Exists(directory) && File.Exists(Path.Combine(directory, "index.html"));
        }

        private async void InitializeWebViewAsync()
        {
            try
            {
                string udfPath = GetUserDataFolderPath();
                Directory.CreateDirectory(udfPath);

                string? webRoot = ResolveWebViewerRootDirectory();
                if (string.IsNullOrEmpty(webRoot))
                {
                    ErrorReceived?.Invoke(
                        "WEBVIEW_ASSETS_MISSING",
                        "3D Tiles Viewer web assets (Payload/Shared/3DTilesViewer/index.html) were not found. Reinstall or stage the viewer assets.");
                    return;
                }

                _environment = await CreateEnvironmentWithFallbackAsync(udfPath);

                if (_disposed)
                {
                    return;
                }

                _webView = new WebView2();
                _attachControl(_webView);

                await _webView.EnsureCoreWebView2Async(_environment);
                if (_disposed || _webView.CoreWebView2 == null)
                {
                    return;
                }

                CoreWebView2 core = _webView.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
#if !DEBUG
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
#endif

                core.SetVirtualHostNameToFolderMapping(
                    VirtualHostName,
                    webRoot!,
                    CoreWebView2HostResourceAccessKind.Allow);

                core.AddWebResourceRequestedFilter(
                    ModelVirtualOrigin + "models/*",
                    CoreWebView2WebResourceContext.All);

                core.WebResourceRequested += OnWebResourceRequested;
                core.NavigationStarting += OnNavigationStarting;
                core.NewWindowRequested += OnNewWindowRequested;
                core.WebMessageReceived += OnWebMessageReceived;
                core.ProcessFailed += OnCoreProcessFailed;

                core.Navigate(VirtualOrigin + "index.html");
            }
            catch (WebView2RuntimeNotFoundException)
            {
                ErrorReceived?.Invoke(
                    "WEBVIEW2_RUNTIME_MISSING",
                    "Microsoft Edge WebView2 Evergreen Runtime is required to run 3D Tiles Viewer. Install the Evergreen WebView2 Runtime and click Retry.");
            }
            catch (COMException ex) when (IsUserDataFolderContention(ex))
            {
                ErrorReceived?.Invoke(
                    "WEBVIEW2_UDF_CONTENTION",
                    "WebView2 user data folder is locked by another process (0x8007139F). Close conflicting viewer instances or click Retry.");
            }
            catch (Exception ex)
            {
                ErrorReceived?.Invoke("WEBVIEW2_INIT_FAILED", ex.Message);
            }
        }

        private static async Task<CoreWebView2Environment> CreateEnvironmentWithFallbackAsync(string primaryUdfPath)
        {
            try
            {
                return await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: primaryUdfPath);
            }
            catch (Exception ex) when (IsUserDataFolderContention(ex))
            {
                string tempUdfPath = GetProcessTempUserDataFolderPath();
                Directory.CreateDirectory(tempUdfPath);
                return await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: tempUdfPath);
            }
        }

        private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (_environment == null)
            {
                return;
            }

            string uri = e.Request.Uri ?? string.Empty;
            if (!TryParseModelRevision(uri, out int revision))
            {
                return;
            }

            if (string.Equals(e.Request.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                e.Response = _environment.CreateWebResourceResponse(
                    Stream.Null,
                    204,
                    "No Content",
                    "Access-Control-Allow-Origin: https://synthetic-viewer.local\r\n" +
                    "Access-Control-Allow-Methods: GET, HEAD, OPTIONS\r\n" +
                    "Access-Control-Allow-Headers: *\r\n" +
                    "Cache-Control: no-store\r\n");
                return;
            }

            if (!_modelsByRevision.TryGetValue(revision, out byte[]? bytes))
            {
                e.Response = _environment.CreateWebResourceResponse(
                    Stream.Null,
                    404,
                    "Not Found",
                    "Content-Type: text/plain\r\nAccess-Control-Allow-Origin: https://synthetic-viewer.local\r\n");
                return;
            }

            var stream = new MemoryStream(bytes, writable: false);
            e.Response = _environment.CreateWebResourceResponse(
                stream,
                200,
                "OK",
                "Content-Type: model/gltf-binary\r\nAccess-Control-Allow-Origin: https://synthetic-viewer.local\r\nCache-Control: no-store\r\n");
        }

        private static bool TryParseModelRevision(string uri, out int revision)
        {
            revision = 0;
            const string prefix = ModelVirtualOrigin + "models/model-";
            const string suffix = ".glb";
            if (!uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !uri.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string span = uri.Substring(prefix.Length, uri.Length - prefix.Length - suffix.Length);
            return int.TryParse(span, out revision) && revision >= 1;
        }

        private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            string uri = e.Uri ?? string.Empty;
            if (!uri.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
            }
        }

        private static void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
        }

        private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string source = e.Source ?? string.Empty;
            if (!source.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            try
            {
                string json = e.WebMessageAsJson;
                TilesViewerIpcEnvelope? envelope = TilesViewerContractSerializer.DeserializeViewerMessage(json);
                switch (envelope)
                {
                    case ReadyMessage:
                        ReadyReceived?.Invoke();
                        break;
                    case InitializedMessage initMsg:
                        _cameraStateRequests.MarkInitialized();
                        _captureRequests.MarkInitialized();
                        InitializedReceived?.Invoke(initMsg.Payload.CesiumVersion);
                        break;
                    case TilesStatusMessage statusMsg:
                        TilesStatusReceived?.Invoke(statusMsg.Payload.Status, statusMsg.Payload.Message);
                        break;
                    case InteractionModeChangedMessage modeMsg:
                        InteractionModeChangedReceived?.Invoke(modeMsg.Payload.Mode);
                        break;
                    case ModelMovedMessage movedMsg:
                        ModelMovedReceived?.Invoke(
                            movedMsg.Payload.DeltaEastMeters,
                            movedMsg.Payload.DeltaNorthMeters,
                            movedMsg.Payload.Final);
                        break;
                    case LotBoundaryDrawnMessage drawnMsg:
                        LotBoundaryDrawnReceived?.Invoke(drawnMsg.Payload.VerticesEnu);
                        break;
                    case StreetGradePickedMessage gradeMsg:
                        StreetGradePickedReceived?.Invoke(gradeMsg.Payload.Wgs84EllipsoidHeightMeters);
                        break;
                    case CameraStateMessage cameraStateMsg:
                        _cameraStateRequests.TryComplete(cameraStateMsg.RequestId, cameraStateMsg.Payload);
                        CameraStateReceived?.Invoke(this, cameraStateMsg.Payload);
                        break;
                    case CameraChangedMessage cameraChangedMsg:
                        CameraChangedReceived?.Invoke(this, cameraChangedMsg.Payload);
                        break;
                    case CaptureResultMessage captureResultMsg:
                        _captureRequests.TryComplete(captureResultMsg.RequestId, captureResultMsg.Payload);
                        break;
                    case ErrorMessage errMsg:
                        if (!_captureRequests.TryFail(errMsg.RequestId, errMsg.Payload.Code, errMsg.Payload.Message))
                        {
                            ErrorReceived?.Invoke(errMsg.Payload.Code, errMsg.Payload.Message);
                        }
                        break;
                    case LogMessage logMsg:
                        LogReceived?.Invoke(logMsg.Payload.Level, logMsg.Payload.Message);
                        break;
                }
            }
            catch (Exception ex)
            {
                ErrorReceived?.Invoke("IPC_DESERIALIZE_ERROR", ex.Message);
            }
        }

        private void OnCoreProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
        {
            string kind = e.ProcessFailedKind.ToString();
            _cameraStateRequests.HandleProcessFailed(kind);
            _captureRequests.HandleProcessFailed(kind);
            ProcessFailed?.Invoke(kind);
        }

        private void PostEnvelope(TilesViewerIpcEnvelope envelope)
        {
            if (_disposed || _webView?.CoreWebView2 == null)
            {
                return;
            }

            string json = TilesViewerContractSerializer.Serialize(envelope);
            _webView.CoreWebView2.PostWebMessageAsJson(json);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cameraStateRequests.Dispose();
            _captureRequests.Dispose();
            DisposeWebViewInstance();
            _modelsByRevision.Clear();
        }

        private void DisposeWebViewInstance()
        {
            if (_webView != null)
            {
                if (_webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.WebResourceRequested -= OnWebResourceRequested;
                    _webView.CoreWebView2.NavigationStarting -= OnNavigationStarting;
                    _webView.CoreWebView2.NewWindowRequested -= OnNewWindowRequested;
                    _webView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                    _webView.CoreWebView2.ProcessFailed -= OnCoreProcessFailed;
                }

                _webView.Dispose();
                _webView = null;
            }
        }
    }
}
