// THROWAWAY PROTOTYPE CODE FOR WAYFINDER #343 — DO NOT MERGE TO MAIN/DEVELOP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Prototype3DTilesSpike.Addin
{
    public partial class Prototype3DTilesWindow : Window
    {
        private sealed class View3DChoice
        {
            public ElementId Id { get; set; } = ElementId.InvalidElementId;
            public string Name { get; set; } = string.Empty;
        }

        private static readonly HttpClient SharedHttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        private readonly UIApplication _uiApp;
        private readonly Document _pinnedDoc;
        private readonly CoalescedExternalEventDispatcher<UIApplication> _dispatcher;
        private readonly string _tempRoot;
        private readonly string _exportRoot;
        private readonly string _sharedViewerDir;
        private bool _viewerReady;
        private bool _isClosed;
        private string? _apiKey;

        public Prototype3DTilesWindow(UIApplication uiApp, Document pinnedDoc)
        {
            _uiApp = uiApp ?? throw new ArgumentNullException(nameof(uiApp));
            _pinnedDoc = pinnedDoc ?? throw new ArgumentNullException(nameof(pinnedDoc));

            string sessionId = Guid.NewGuid().ToString("N").Substring(0, 8);
            _tempRoot = Path.Combine(Path.GetTempPath(), "Synthetic", "TilesViewerSpike", sessionId);
            _exportRoot = Path.Combine(Path.GetTempPath(), "Synthetic", "Prototype3DTilesExports");
            Directory.CreateDirectory(_tempRoot);
            Directory.CreateDirectory(_exportRoot);

            _sharedViewerDir = ResolveSharedViewerDir();

            _dispatcher = new CoalescedExternalEventDispatcher<UIApplication>(
                (app, doc) => app,
                pinnedDocument: _pinnedDoc,
                bindingMode: DocumentBindingMode.PinnedDocument,
                handlerName: "Prototype3DTilesSpike");

            InitializeComponent();

            Loaded += OnLoaded;
            Closed += OnClosed;
            _uiApp.Application.DocumentClosing += OnDocumentClosing;

            PopulateInitialState();
        }

        private void PopulateInitialState()
        {
            PrototypeAnchorSpec seed = PrototypeCameraBridge.SeedAnchorFromRevit(_pinnedDoc);
            LatBox.Text = seed.LatitudeDeg.ToString("F6", CultureInfo.InvariantCulture);
            LonBox.Text = seed.LongitudeDeg.ToString("F6", CultureInfo.InvariantCulture);
            HeightBox.Text = seed.HeightEllipsoidMeters.ToString("F2", CultureInfo.InvariantCulture);
            TrueNorthBox.Text = seed.TrueNorthDeg.ToString("F3", CultureInfo.InvariantCulture);

            RefreshView3DList(_pinnedDoc);

            _apiKey = Environment.GetEnvironmentVariable("SYNTHETIC_GOOGLE_MAPS_API_KEY");
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                _apiKey = Environment.GetEnvironmentVariable("SYNTHETIC_GOOGLE_MAPS_API_KEY", EnvironmentVariableTarget.User);
            }

            string addinRoot = AppContext.GetData("SYNTHETIC_ADDIN_ROOT") as string ?? "(unset)";
            string asmLoc = Assembly.GetExecutingAssembly().Location;
            bool viewerExists = File.Exists(Path.Combine(_sharedViewerDir, "index.html"));

            TelemetryText.Text =
                $"Doc: {_pinnedDoc.Title}\n" +
                $"Assembly: {Path.GetFileName(Path.GetDirectoryName(asmLoc))}\n" +
                $"AddinRoot: {addinRoot}\n" +
                $"ViewerDir: {_sharedViewerDir} (Exists={viewerExists})\n" +
                $"API Key: {(string.IsNullOrWhiteSpace(_apiKey) ? "MISSING" : "Configured")}";
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            await InitializeWebViewAsync();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            // NOTE: Never touch _uiApp.Application outside a Revit API context (throws InvalidOperationException).
            try
            {
                if (MapWebView.CoreWebView2 != null)
                {
                    MapWebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                }
                MapWebView.Dispose();
            }
            catch
            {
                // best-effort WebView2 cleanup
            }

            try
            {
                _dispatcher.Dispose();
            }
            catch
            {
                // best-effort dispatcher cleanup
            }

            try
            {
                if (Directory.Exists(_tempRoot))
                {
                    Directory.Delete(_tempRoot, true);
                }
            }
            catch
            {
                // best-effort cleanup
            }
        }

        private void OnDocumentClosing(object? sender, DocumentClosingEventArgs e)
        {
            if (_isClosed) return;
            if (e.Document != null && e.Document.Equals(_pinnedDoc))
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_isClosed) Close();
                }));
            }
        }

        private async Task InitializeWebViewAsync()
        {
            if (!File.Exists(Path.Combine(_sharedViewerDir, "index.html")))
            {
                AppendLog($"ERROR: Missing viewer assets at {_sharedViewerDir}");
                return;
            }

            try
            {
                string udf = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Synthetic", "WebView2");
                Directory.CreateDirectory(udf);

                var env = await CoreWebView2Environment.CreateAsync(null, udf);
                await MapWebView.EnsureCoreWebView2Async(env);

                string runtimeVer = env.BrowserVersionString;
                AppendLog($"WebView2 Runtime: {runtimeVer}");

                CoreWebView2 core = MapWebView.CoreWebView2;
                core.SetVirtualHostNameToFolderMapping(
                    "synthetic-viewer.local",
                    _sharedViewerDir,
                    CoreWebView2HostResourceAccessKind.Allow);

                core.SetVirtualHostNameToFolderMapping(
                    "synthetic-temp.local",
                    _tempRoot,
                    CoreWebView2HostResourceAccessKind.Allow);

                core.WebMessageReceived += OnWebMessageReceived;
                core.ProcessFailed += (_, args) =>
                {
                    AppendLog($"WebView2 ProcessFailed ({args.ProcessFailedKind}); reloading...");
                    Dispatcher.BeginInvoke(new Action(() => core.Reload()));
                };

                core.Navigate("https://synthetic-viewer.local/index.html");
            }
            catch (Exception ex)
            {
                AppendLog($"WebView2 init failed: {ex.Message}");
            }
        }

        private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                JObject msg = JObject.Parse(e.WebMessageAsJson);
                string type = msg.Value<string>("type") ?? string.Empty;
                JObject payload = msg["payload"] as JObject ?? new JObject();

                switch (type)
                {
                    case "ready":
                        _viewerReady = true;
                        _ = InitWithElevationSeedAsync();
                        break;
                    case "initialized":
                        AppendLog($"CesiumJS {payload.Value<string>("cesiumVersion")} ready.");
                        break;
                    case "heightSnapped":
                        double snapped = payload.Value<double>("heightEllipsoid");
                        HeightBox.Text = snapped.ToString("F2", CultureInfo.InvariantCulture);
                        break;
                    case "log":
                        AppendLog(payload.Value<string>("message") ?? string.Empty);
                        break;
                    case "polygonsChanged":
                        AppendLog($"Lot polygons active: {payload.Value<int>("count")}");
                        break;
                    case "cameraState":
                        _ = HandleCameraFromViewerAsync(payload);
                        break;
                    case "captureResult":
                        HandleCaptureResult(payload);
                        break;
                }
            }
            catch (Exception ex)
            {
                AppendLog($"WebMessage parse error: {ex.Message}");
            }
        }

        private async Task InitWithElevationSeedAsync()
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                AppendLog("ERROR: SYNTHETIC_GOOGLE_MAPS_API_KEY not found in Process or User env.");
                return;
            }

            PrototypeAnchorSpec anchor = ReadAnchorInputs();
            try
            {
                string url = string.Format(
                    CultureInfo.InvariantCulture,
                    "https://maps.googleapis.com/maps/api/elevation/json?locations={0:F6},{1:F6}&key={2}",
                    anchor.LatitudeDeg,
                    anchor.LongitudeDeg,
                    Uri.EscapeDataString(_apiKey));

                string json = await SharedHttpClient.GetStringAsync(url);
                JObject doc = JObject.Parse(json);
                string? status = doc.Value<string>("status");
                JArray? results = doc["results"] as JArray;
                if (string.Equals(status, "OK", StringComparison.OrdinalIgnoreCase) && results != null && results.Count > 0)
                {
                    double? elevM = results[0].Value<double?>("elevation");
                    if (elevM.HasValue)
                    {
                        anchor.HeightEllipsoidMeters = elevM.Value;
                        HeightBox.Text = elevM.Value.ToString("F2", CultureInfo.InvariantCulture);
                        AppendLog($"Elevation API ground seed: {elevM.Value:F2} m (ASL approx; use 'Snap Height to Tiles' for exact ellipsoid).");
                    }
                }
                else
                {
                    AppendLog($"Elevation API returned status '{status}'; using Height={anchor.HeightEllipsoidMeters:F2} m.");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"Elevation API lookup skipped ({ex.Message}); using Height={anchor.HeightEllipsoidMeters:F2} m.");
            }

            PostToViewer("init", new
            {
                apiKey = _apiKey,
                anchor = new
                {
                    lat = anchor.LatitudeDeg,
                    lon = anchor.LongitudeDeg,
                    heightEllipsoid = anchor.HeightEllipsoidMeters,
                    trueNorthRad = anchor.TrueNorthDeg * (Math.PI / 180.0)
                }
            });
        }

        private void PostToViewer(string type, object payload)
        {
            if (!_viewerReady || MapWebView.CoreWebView2 == null)
            {
                AppendLog($"Viewer not ready (skipped '{type}').");
                return;
            }
            string json = JsonConvert.SerializeObject(new { type, payload });
            MapWebView.CoreWebView2.PostWebMessageAsJson(json);
        }

        private void PinAboveRevit_Changed(object sender, RoutedEventArgs e)
        {
            bool pin = PinAboveRevitCheckBox.IsChecked == true;
            RevitWindowHelper.SetOwner(this, pin ? RevitWindowHelper.MainWindowHandle : IntPtr.Zero);
        }

        private void ApplyAnchor_Click(object sender, RoutedEventArgs e)
        {
            PrototypeAnchorSpec anchor = ReadAnchorInputs();
            PostToViewer("updateAnchor", new
            {
                lat = anchor.LatitudeDeg,
                lon = anchor.LongitudeDeg,
                heightEllipsoid = anchor.HeightEllipsoidMeters,
                trueNorthRad = anchor.TrueNorthDeg * (Math.PI / 180.0)
            });
        }

        private void SnapHeight_Click(object sender, RoutedEventArgs e)
        {
            PostToViewer("snapHeightToTiles", new { });
        }

        private void ResetView_Click(object sender, RoutedEventArgs e)
        {
            PostToViewer("flyToAnchor", new { });
        }

        private async void ExportGlb_Click(object sender, RoutedEventArgs e)
        {
            var selected = View3DCombo.SelectedItem as View3DChoice;
            if (selected == null)
            {
                AppendLog("Select a perspective View3D first.");
                return;
            }

            string fileName = $"model_{DateTime.Now:HHmmss}.glb";
            string glbPath = Path.Combine(_tempRoot, fileName);
            PrototypeAnchorSpec anchor = ReadAnchorInputs();

            var outcome = await _dispatcher.DispatchAsync(
                (app, ct) =>
                {
                    Document doc = app.ActiveUIDocument.Document;
                    var view = doc.GetElement(selected.Id) as View3D;
                    if (view == null) throw new InvalidOperationException("Selected View3D no longer exists.");
                    return PrototypeGlbExporter.ExportView(doc, view, glbPath, levelOfDetail: 4);
                },
                RevitDispatchMode.RejectIfBusy);

            if (outcome.Status != DispatchStatus.Succeeded || outcome.Value == null)
            {
                AppendLog($"Export failed ({outcome.Status}): {outcome.ErrorMessage}");
                return;
            }

            PrototypeGlbExportStats stats = outcome.Value;
            AppendLog($"Exported {stats.TriangleCount:N0} tris, {stats.MaterialCount} mats ({stats.FileBytes / 1024.0:F1} KB).");

            PostToViewer("loadModel", new
            {
                url = $"https://synthetic-temp.local/{fileName}",
                anchor = new
                {
                    lat = anchor.LatitudeDeg,
                    lon = anchor.LongitudeDeg,
                    heightEllipsoid = anchor.HeightEllipsoidMeters,
                    trueNorthRad = anchor.TrueNorthDeg * (Math.PI / 180.0)
                }
            });
        }

        private void ClipMode_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_viewerReady) return;
            var item = ClipModeCombo.SelectedItem as ComboBoxItem;
            string mode = item?.Tag as string ?? "customShader";
            double baseZ = ParseDouble(BaseZBox.Text, 1.0);
            PostToViewer("setClipMode", new { mode, baseZMeters = baseZ });
        }

        private void DrawPolygon_Click(object sender, RoutedEventArgs e)
        {
            double baseZ = ParseDouble(BaseZBox.Text, 1.0);
            PostToViewer("startDrawPolygon", new { baseZMeters = baseZ });
        }

        private void ClearPolygons_Click(object sender, RoutedEventArgs e)
        {
            PostToViewer("clearPolygons", new { });
        }

        private async void SyncFromRevit_Click(object sender, RoutedEventArgs e)
        {
            var selected = View3DCombo.SelectedItem as View3DChoice;
            if (selected == null) return;
            PrototypeAnchorSpec anchor = ReadAnchorInputs();

            var outcome = await _dispatcher.DispatchAsync(
                (app, ct) =>
                {
                    Document doc = app.ActiveUIDocument.Document;
                    var view = doc.GetElement(selected.Id) as View3D;
                    if (view == null) throw new InvalidOperationException("View3D not found.");
                    return PrototypeCameraBridge.ReadFromView3D(doc, view, anchor);
                },
                RevitDispatchMode.CoalesceLatest);

            if (outcome.Status != DispatchStatus.Succeeded || outcome.Value == null)
            {
                AppendLog($"Read View3D failed: {outcome.ErrorMessage}");
                return;
            }

            PrototypeCameraPose pose = outcome.Value;
            double hfov = SyncRevitVfovCheck.IsChecked == true ? pose.HfovDeg : HfovSlider.Value;
            PostToViewer("setCameraFromRevit", new
            {
                eyeEnu = pose.EyeEnu,
                forwardEnu = pose.ForwardEnu,
                upEnu = pose.UpEnu,
                hfovDeg = hfov,
                vfovDeg = pose.VfovDeg,
                fovMode = SyncRevitVfovCheck.IsChecked == true ? "vfov" : "hfov"
            });
        }

        private void SyncToRevit_Click(object sender, RoutedEventArgs e)
        {
            PostToViewer("getCamera", new { });
        }

        private async Task HandleCameraFromViewerAsync(JObject payload)
        {
            var pose = new PrototypeCameraPose
            {
                EyeEnu = payload["eyeEnu"]?.ToObject<double[]>() ?? new double[3],
                ForwardEnu = payload["forwardEnu"]?.ToObject<double[]>() ?? new double[] { 0, 1, 0 },
                UpEnu = payload["upEnu"]?.ToObject<double[]>() ?? new double[] { 0, 0, 1 },
                HfovDeg = payload.Value<double?>("hfovDeg") ?? 70.0,
                VfovDeg = payload.Value<double?>("vfovDeg") ?? 45.0
            };

            var selected = View3DCombo.SelectedItem as View3DChoice;
            PrototypeAnchorSpec anchor = ReadAnchorInputs();

            var outcome = await _dispatcher.DispatchAsync(
                (app, ct) =>
                {
                    UIDocument uidoc = app.ActiveUIDocument;
                    Document doc = uidoc.Document;
                    View3D? target = selected != null ? doc.GetElement(selected.Id) as View3D : null;
                    View3D updated = PrototypeCameraBridge.SaveToRevitView3D(uidoc, target, pose, anchor, out string msg);
                    return new { updated.Id, updated.Name, msg };
                },
                RevitDispatchMode.RejectIfBusy);

            if (outcome.Status == DispatchStatus.Succeeded && outcome.Value != null)
            {
                AppendLog($"Revit View3D saved: {outcome.Value.msg} (HFOV={pose.HfovDeg:F1}°, VFOV={pose.VfovDeg:F1}°)");
                RefreshView3DList(_pinnedDoc, outcome.Value.Id);
            }
            else
            {
                AppendLog($"Save to Revit failed: {outcome.ErrorMessage}");
            }
        }

        private void FovControl_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            double hfov = HfovSlider.Value;
            if (HfovValueText != null) HfovValueText.Text = $"{hfov:F0}°";
            if (!_viewerReady) return;
            PostToViewer("setFov", new
            {
                hfovDeg = hfov,
                fovMode = SyncRevitVfovCheck.IsChecked == true ? "vfov" : "hfov"
            });
        }

        private void SafeFrame_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_viewerReady) return;
            var item = SafeFrameCombo.SelectedItem as ComboBoxItem;
            double ratio = ParseDouble(item?.Tag as string, 0.0);
            PostToViewer("setSafeFrame", new { ratio });
        }

        private void RenderOpt_Changed(object sender, RoutedEventArgs e)
        {
            if (!_viewerReady) return;
            PostToViewer("setRenderOptions", new
            {
                shadows = ShadowsCheck.IsChecked == true,
                ssao = SsaoCheck.IsChecked == true
            });
        }

        private void CapturePng_Click(object sender, RoutedEventArgs e)
        {
            var item = CapturePresetCombo.SelectedItem as ComboBoxItem;
            string tag = item?.Tag as string ?? "0x0";
            string[] parts = tag.Split('x');
            int w = parts.Length == 2 && int.TryParse(parts[0], out int pw) ? pw : 0;
            int h = parts.Length == 2 && int.TryParse(parts[1], out int ph) ? ph : 0;
            AppendLog($"Capturing {(w > 0 ? $"{w}x{h}" : "Viewport")} PNG...");
            PostToViewer("captureImage", new { width = w, height = h });
        }

        private void HandleCaptureResult(JObject payload)
        {
            string dataUrl = payload.Value<string>("dataUrl") ?? string.Empty;
            int width = payload.Value<int>("width");
            int height = payload.Value<int>("height");
            int elapsedMs = payload.Value<int>("elapsedMs");

            const string prefix = "data:image/png;base64,";
            if (!dataUrl.StartsWith(prefix, StringComparison.Ordinal))
            {
                AppendLog("Capture failed: invalid PNG dataUrl.");
                return;
            }

            byte[] bytes = Convert.FromBase64String(dataUrl.Substring(prefix.Length));
            string fileName = $"Prototype3DTiles_{width}x{height}_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            string outPath = Path.Combine(_exportRoot, fileName);
            File.WriteAllBytes(outPath, bytes);

            AppendLog($"Saved PNG ({width}x{height}, {elapsedMs} ms): {outPath}");
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{outPath}\"") { UseShellExecute = true });
        }

        private void RefreshView3DList(Document doc, ElementId? selectId = null)
        {
            var views = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v => !v.IsTemplate && v.IsPerspective)
                .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                .Select(v => new View3DChoice { Id = v.Id, Name = v.Name })
                .ToList();

            View3DCombo.ItemsSource = views;
            if (selectId != null)
            {
                View3DCombo.SelectedItem = views.FirstOrDefault(v => v.Id == selectId);
            }
            if (View3DCombo.SelectedItem == null && views.Count > 0)
            {
                View3DCombo.SelectedIndex = 0;
            }
        }

        private PrototypeAnchorSpec ReadAnchorInputs()
        {
            return new PrototypeAnchorSpec
            {
                LatitudeDeg = ParseDouble(LatBox.Text, 40.7580),
                LongitudeDeg = ParseDouble(LonBox.Text, -73.9855),
                HeightEllipsoidMeters = ParseDouble(HeightBox.Text, -14.5),
                TrueNorthDeg = ParseDouble(TrueNorthBox.Text, 0.0)
            };
        }

        private static double ParseDouble(string? text, double fallback)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double val)
                ? val
                : fallback;
        }

        private static string ResolveSharedViewerDir()
        {
            string? addinRoot = AppContext.GetData("SYNTHETIC_ADDIN_ROOT") as string;
            if (!string.IsNullOrWhiteSpace(addinRoot))
            {
                DirectoryInfo? parent = Directory.GetParent(addinRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (parent != null)
                {
                    string candidate = Path.Combine(parent.FullName, "Shared", "3DTilesViewer");
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            string repoFallback = @"C:\Users\amcgoey\Dropbox\Projects\Revit API Synthetic v2\output\Synthetic\Payload\Shared\3DTilesViewer";
            return repoFallback;
        }

        private void AppendLog(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
                LogTextBox.ScrollToEnd();
            }));
        }
    }
}
