using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using LexPOS.Core.Data;
using LexPOS.Core.Host;
using LexPOS.Core.Models;
using LexPOS.Core.Security;
using LexPOS.Core.Services;
using LexPOS.Core.Services.LexAlerts;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace LexPOS;

public partial class MainWindow : Window
{
    private const string VirtualOrigin = "https://pos.lex.local/";
    private readonly PosDatabase _db;
    private readonly PosAuthService _auth;
    private readonly ExchangeRateService _fx;
    private readonly LexAlertsLanService _alerts;
    private readonly PosCommandRouter _router;
    private readonly string _webViewDataFolder;
    private CustomerDisplayWindow? _customerDisplay;

    private sealed record RpcEnvelope(long RequestId, string BridgeToken, string Action, JsonElement Payload);

    public MainWindow(string? customDataDirectory = null)
    {
        InitializeComponent();

        _db = new PosDatabase(customDataDirectory);
        _auth = new PosAuthService(_db);
        _fx = new ExchangeRateService(_db);
        _alerts = new LexAlertsLanService(_db);
        _router = new PosCommandRouter(_db, _auth, _fx, _alerts);

        _alerts.OnPaymentAlertReceived += alert => Dispatcher.InvokeAsync(() => PushWebEvent("alertArrived", alert));
        _alerts.OnBarcodeScannedFromPhone += (barcode, source) => Dispatcher.InvokeAsync(() => PushWebEvent("barcodeScanned", new { barcode, source }));
        _alerts.OnConnectionStateChanged += st => Dispatcher.InvokeAsync(() => PushWebEvent("lexAlertsState", st));

        _webViewDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LexJuniorPOS",
            "WebView2Data"
        );
        Directory.CreateDirectory(_webViewDataFolder);

        ApplyResponsiveWindowBounds();
        Loaded += MainWindow_Loaded;
        Closed += (_, _) =>
        {
            _alerts.Dispose();
            try { _customerDisplay?.Close(); } catch { }
        };
    }

    private void ApplyResponsiveWindowBounds()
    {
        var work = SystemParameters.WorkArea;
        if (work.Width <= 0 || work.Height <= 0) return;

        double targetWidth = Math.Min(1340, Math.Max(MinWidth, work.Width * 0.94));
        double targetHeight = Math.Min(820, Math.Max(MinHeight, work.Height * 0.92));

        Width = targetWidth;
        Height = targetHeight;
        Left = work.Left + Math.Max(0, (work.Width - targetWidth) / 2.0);
        Top = work.Top + Math.Max(0, (work.Height - targetHeight) / 2.0);

        if (work.Width <= 1220 || work.Height <= 720)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _webViewDataFolder);
            await PosWebView.EnsureCoreWebView2Async(env);

            var wv = PosWebView.CoreWebView2;
            wv.Settings.AreDevToolsEnabled = false;
            wv.Settings.AreDefaultContextMenusEnabled = false;
            wv.Settings.AreBrowserAcceleratorKeysEnabled = false;
            wv.Settings.AreHostObjectsAllowed = false;
            wv.Settings.IsStatusBarEnabled = false;
            wv.Settings.IsZoomControlEnabled = false;

            wv.AddWebResourceRequestedFilter(VirtualOrigin + "*", CoreWebView2WebResourceContext.All);
            wv.WebResourceRequested += CoreWebView2_WebResourceRequested;
            wv.NavigationStarting += CoreWebView2_NavigationStarting;
            wv.NewWindowRequested += (_, args) => args.Handled = true;
            wv.WebMessageReceived += CoreWebView2_WebMessageReceived;
            wv.NavigationCompleted += (_, _) =>
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                _alerts.StartIfPaired();
            };

            wv.Navigate(VirtualOrigin + "index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"No se pudo iniciar WebView2 para Lex Junior POS.\nAsegúrate de tener Microsoft Edge WebView2 Runtime instalado.\n\nDetalle: {ex.Message}",
                "Lex Junior POS",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
            Close();
        }
    }

    private void CoreWebView2_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        string uri = args.Uri ?? string.Empty;
        if (uri.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase) ||
            uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        args.Cancel = true;
    }

    private void CoreWebView2_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri))
            return;

        if (!string.Equals(uri.Host, "pos.lex.local", StringComparison.OrdinalIgnoreCase))
            return;

        string relPath = uri.AbsolutePath.TrimStart('/');
        if (string.IsNullOrEmpty(relPath)) relPath = "index.html";

        if (relPath.Contains("..", StringComparison.Ordinal) || relPath.Contains(':'))
        {
            e.Response = PosWebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            return;
        }

        byte[]? assetBytes = LoadWebAssetBytes(relPath);
        if (assetBytes == null)
        {
            e.Response = PosWebView.CoreWebView2.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }

        if (relPath.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            string html = Encoding.UTF8.GetString(assetBytes);
            string safeToken = System.Net.WebUtility.HtmlEncode(_auth.BridgeToken);
            html = html.Replace("{{LEXPOS_BRIDGE_TOKEN}}", safeToken, StringComparison.Ordinal);
            assetBytes = Encoding.UTF8.GetBytes(html);
        }

        string mime = Path.GetExtension(relPath).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".png" => "image/png",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream"
        };

        const string csp =
            "default-src 'self' https://pos.lex.local; " +
            "script-src 'self' https://pos.lex.local; " +
            "style-src 'self' https://pos.lex.local 'unsafe-inline'; " +
            "img-src 'self' https://pos.lex.local data:; " +
            "connect-src 'none'; " +
            "object-src 'none'; " +
            "base-uri 'self'; " +
            "form-action 'none'";

        string headers = $"Content-Type: {mime}\r\nCache-Control: no-store\r\nContent-Security-Policy: {csp}";
        var ms = new MemoryStream(assetBytes);
        e.Response = PosWebView.CoreWebView2.Environment.CreateWebResourceResponse(ms, 200, "OK", headers);
    }

    private static byte[]? LoadWebAssetBytes(string relPath)
    {
        if (relPath.Equals("pos.png", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/pos.png"));
                if (info != null)
                {
                    using var ms = new MemoryStream();
                    info.Stream.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch { }
        }

        string logicalName = "LexPosWeb/" + relPath.Replace('\\', '/');
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(logicalName);
        if (stream != null)
        {
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }

        string diskFallback = Path.Combine(AppContext.BaseDirectory, "Assets", "web", relPath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(diskFallback))
            return File.ReadAllBytes(diskFallback);

        return null;
    }

    private async void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        long reqId = 0;
        try
        {
            string raw = e.WebMessageAsJson;
            var env = JsonSerializer.Deserialize<RpcEnvelope>(raw, PosCommandRouter.SerializerOptions);
            if (env == null) return;
            reqId = env.RequestId;

            if (!_auth.ValidateBridgeToken(env.BridgeToken))
            {
                SendRpcResponse(reqId, new PosBridgeResponse(false, 401, "401 Token inválido.", null));
                return;
            }

            if (env.Action.StartsWith("host:", StringComparison.OrdinalIgnoreCase))
            {
                var hostResp = HandleDesktopHostAction(env.Action, env.Payload);
                SendRpcResponse(reqId, hostResp);
                return;
            }

            string routerReqJson = JsonSerializer.Serialize(
                new PosBridgeRequest(env.BridgeToken, env.Action, env.Payload),
                PosCommandRouter.SerializerOptions
            );
            var response = await _router.HandleAsync(routerReqJson);
            SendRpcResponse(reqId, response);
        }
        catch (Exception ex)
        {
            SendRpcResponse(reqId, new PosBridgeResponse(false, 500, ex.Message, null));
        }
    }

    private PosBridgeResponse HandleDesktopHostAction(string action, JsonElement payload)
    {
        switch (action)
        {
            case "host:openPrintPreview":
            {
                string html = payload.TryGetProperty("html", out var h) ? h.GetString() ?? "" : "";
                string title = payload.TryGetProperty("title", out var t) ? t.GetString() ?? "Comprobante" : "Comprobante";
                if (string.IsNullOrWhiteSpace(html))
                    return new PosBridgeResponse(false, 400, "No hay contenido HTML para imprimir.", null);

                var preview = new PrintPreviewWindow(html, title, _webViewDataFolder) { Owner = this };
                preview.ShowDialog();
                return new PosBridgeResponse(true, 200, null, new { opened = true });
            }

            case "host:saveFile":
            {
                string fileName = payload.TryGetProperty("suggestedFileName", out var fn) ? fn.GetString() ?? "archivo.txt" : "archivo.txt";
                string filter = payload.TryGetProperty("filter", out var flt) ? flt.GetString() ?? "Todos (*.*)|*.*" : "Todos (*.*)|*.*";
                bool isBase64 = payload.TryGetProperty("isBase64", out var b64) && b64.GetBoolean();
                string content = payload.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";

                var dlg = new SaveFileDialog
                {
                    FileName = Path.GetFileName(fileName),
                    Filter = filter
                };
                if (dlg.ShowDialog(this) != true)
                    return new PosBridgeResponse(true, 200, null, new { cancelled = true });

                byte[] bytes = isBase64 ? Convert.FromBase64String(content) : new UTF8Encoding(true).GetBytes(content);
                File.WriteAllBytes(dlg.FileName, bytes);
                return new PosBridgeResponse(true, 200, null, new { cancelled = false, savedPath = dlg.FileName });
            }

            case "host:pickAndRestoreBackup":
            {
                var check = _auth.Authorize(PosPermission.ManageStoreSettings);
                if (!check.Allowed) return new PosBridgeResponse(false, check.StatusCode, check.Reason, null);

                string pass = payload.TryGetProperty("password", out var p) ? p.GetString() ?? "" : "";
                var dlg = new OpenFileDialog
                {
                    Filter = "Respaldo Lex POS (*.lexbak)|*.lexbak|Todos (*.*)|*.*"
                };
                if (dlg.ShowDialog(this) != true)
                    return new PosBridgeResponse(true, 200, null, new { cancelled = true });

                byte[] bytes = File.ReadAllBytes(dlg.FileName);
                var sess = _auth.GetSessionState();
                _db.RestoreEncryptedBackup(bytes, pass, sess.Username, sess.Role);
                _auth.RefreshAutoSession();
                return new PosBridgeResponse(true, 200, null, new { cancelled = false, restored = true });
            }

            case "host:pickPfxFile":
            {
                var check = _auth.Authorize(PosPermission.ManagePrintingAndSunat);
                if (!check.Allowed) return new PosBridgeResponse(false, check.StatusCode, check.Reason, null);

                var dlg = new OpenFileDialog
                {
                    Filter = "Certificado Digital (*.pfx;*.p12)|*.pfx;*.p12"
                };
                if (dlg.ShowDialog(this) != true)
                    return new PosBridgeResponse(true, 200, null, new { cancelled = true });

                return new PosBridgeResponse(true, 200, null, new { cancelled = false, path = dlg.FileName });
            }

            case "host:openCustomerDisplay":
            {
                if (_customerDisplay == null || !_customerDisplay.IsLoaded)
                {
                    _customerDisplay = new CustomerDisplayWindow();
                    _customerDisplay.Closed += (_, _) => _customerDisplay = null;
                    _customerDisplay.Show();
                }
                else
                {
                    if (_customerDisplay.WindowState == WindowState.Minimized)
                        _customerDisplay.WindowState = WindowState.Normal;
                    _customerDisplay.Activate();
                }
                return new PosBridgeResponse(true, 200, null, new { opened = true });
            }

            case "host:updateCustomerDisplay":
            {
                if (_customerDisplay != null && _customerDisplay.IsLoaded)
                {
                    string biz = payload.TryGetProperty("businessName", out var b) ? b.GetString() ?? "" : "";
                    string status = payload.TryGetProperty("statusText", out var st) ? st.GetString() ?? "" : "";
                    bool verified = payload.TryGetProperty("isVerifiedSuccess", out var v) && v.GetBoolean();
                    bool practice = payload.TryGetProperty("isPracticeMode", out var pr) && pr.GetBoolean();
                    string total = payload.TryGetProperty("totalText", out var t) ? t.GetString() ?? "S/ 0.00" : "S/ 0.00";
                    var lines = new List<CustomerDisplayLineItem>();
                    if (payload.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in arr.EnumerateArray())
                        {
                            string title = el.TryGetProperty("title", out var t1) ? t1.GetString() ?? "" : "";
                            string sub = el.TryGetProperty("subtitle", out var s1) ? s1.GetString() ?? "" : "";
                            string amt = el.TryGetProperty("amount", out var a1) ? a1.GetString() ?? "" : "";
                            lines.Add(new CustomerDisplayLineItem(title, sub, amt));
                        }
                    }
                    _customerDisplay.UpdateView(biz, status, verified, practice, total, lines);
                }
                return new PosBridgeResponse(true, 200, null, new { updated = true });
            }

            default:
                return new PosBridgeResponse(false, 404, $"Acción de escritorio desconocida: {action}", null);
        }
    }

    private void PushWebEvent(string eventName, object data)
    {
        if (PosWebView?.CoreWebView2 == null) return;
        string json = JsonSerializer.Serialize(new { @event = eventName, data }, PosCommandRouter.SerializerOptions);
        PosWebView.CoreWebView2.PostWebMessageAsJson(json);
    }

    private void SendRpcResponse(long requestId, PosBridgeResponse resp)
    {
        string json = JsonSerializer.Serialize(new { requestId, resp.Ok, resp.StatusCode, resp.Error, resp.Data }, PosCommandRouter.SerializerOptions);
        PosWebView.CoreWebView2?.PostWebMessageAsJson(json);
    }
}
