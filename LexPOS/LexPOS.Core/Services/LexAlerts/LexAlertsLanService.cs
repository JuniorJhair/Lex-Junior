using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using LexPOS.Core.Data;
using LexPOS.Core.Models;

namespace LexPOS.Core.Services.LexAlerts;

public sealed record DiscoveredLexAlertsHost(
    string PrimaryIp,
    IReadOnlyList<string> AllIps,
    int TcpPort,
    string Alias,
    bool PairingOpen
);

public sealed record LexAlertsLiveState(
    bool IsPaired,
    bool IsConnected,
    string ConnectionStatusText,
    string HostIp,
    int HostPort,
    string PrincipalAlias,
    bool SpeakOnPc,
    bool AutoMatchCheckout,
    string PcVoiceName = "auto",
    int PcVoiceRate = 0,
    int PcVoiceVolume = 100,
    bool PcVoiceChime = true,
    string PcVoiceStyle = "Balanced",
    bool PcVoiceCode = true,
    string VoiceStatusText = "",
    IReadOnlyList<PcVoiceOption>? AvailableVoices = null
);

/// <summary>
/// Cliente LAN persistente + descubridor UDP + sintetizador de voz local de Windows (OneCore es-* / SAPI + Chime Bluetooth)
/// que conecta LexPOS con Lex Alerts en Android usando el protocolo AES-GCM + HMAC-SHA256.
/// </summary>
public sealed class LexAlertsLanService : IDisposable
{
    private readonly PosDatabase _db;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private volatile bool _isConnected;
    private string _statusText = "Sin vincular";
    private long _clockOffsetMs;

    public event Action<IncomingWalletAlert>? OnPaymentAlertReceived;
    public event Action<string, string>? OnBarcodeScannedFromPhone;
    public event Action<LexAlertsLiveState>? OnConnectionStateChanged;

    public LexAlertsLanService(PosDatabase db)
    {
        _db = db;
        var cfg = _db.GetLexAlertsConfig();
        _statusText = cfg.IsPaired ? "Reconectando en red local..." : "Sin vincular";
    }

    public LexAlertsLiveState GetLiveState()
    {
        var cfg = _db.GetLexAlertsConfig();
        return new LexAlertsLiveState(
            cfg.IsPaired,
            _isConnected,
            cfg.IsPaired ? _statusText : "Sin vincular",
            cfg.HostIp,
            cfg.HostPort,
            cfg.PrincipalAlias,
            cfg.SpeakOnPc,
            cfg.AutoMatchCheckout,
            cfg.PcVoiceName,
            cfg.PcVoiceRate,
            cfg.PcVoiceVolume,
            cfg.PcVoiceChime,
            cfg.PcVoiceStyle,
            cfg.PcVoiceCode,
            LexPosVoiceEngine.LastVoiceStatus,
            LexPosVoiceEngine.GetInstalledVoices()
        );
    }

    public void StartIfPaired()
    {
        var cfg = _db.GetLexAlertsConfig();
        if (!cfg.IsPaired || string.IsNullOrWhiteSpace(cfg.HostIp))
            return;

        if (_loopTask != null && !_loopTask.IsCompleted)
            return;

        _loopCts?.Cancel();
        _loopCts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunPersistentSyncLoopAsync(_loopCts.Token));
    }

    public void Stop()
    {
        _loopCts?.Cancel();
        _loopCts = null;
        _isConnected = false;
        _statusText = "Desconectado";
        NotifyStateChanged();
    }

    public void Dispose() => Stop();

    public async Task<IReadOnlyList<DiscoveredLexAlertsHost>> DiscoverHostsAsync(int timeoutMs = 1300, CancellationToken ct = default)
    {
        var found = new Dictionary<string, DiscoveredLexAlertsHost>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            udp.Client.ReceiveTimeout = 350;

            byte[] queryBytes = Encoding.UTF8.GetBytes("LEXALERTS_DISCOVER_V1");
            var targets = new HashSet<IPAddress> { IPAddress.Broadcast };

            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null)
                        continue;

                    byte[] ipBytes = ua.Address.GetAddressBytes();
                    byte[] maskBytes = ua.IPv4Mask.GetAddressBytes();
                    byte[] bcast = new byte[4];
                    for (int i = 0; i < 4; i++)
                        bcast[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                    targets.Add(new IPAddress(bcast));
                }
            }

            foreach (var target in targets)
            {
                try
                {
                    await udp.SendAsync(queryBytes, new IPEndPoint(target, LexAlertsProtocolCodec.DefaultDiscoveryUdpPort), ct).ConfigureAwait(false);
                }
                catch { }
            }

            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline && !ct.IsCancellationRequested)
            {
                try
                {
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    waitCts.CancelAfter(Math.Max(100, (int)(deadline - Environment.TickCount64)));
                    var res = await udp.ReceiveAsync(waitCts.Token).ConfigureAwait(false);
                    string msg = Encoding.UTF8.GetString(res.Buffer).Trim();
                    if (msg.StartsWith("LEXALERTS_HERE|", StringComparison.Ordinal))
                    {
                        var parsed = ParseDiscoveryReply(msg, res.RemoteEndPoint.Address.ToString());
                        if (parsed != null)
                        {
                            found[parsed.PrimaryIp + ":" + parsed.TcpPort] = parsed;
                        }
                    }
                }
                catch
                {
                    break;
                }
            }
        }
        catch { }

        return found.Values
            .OrderByDescending(h => h.PairingOpen)
            .ThenBy(h => h.Alias, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<LexAlertsLiveState> PairAsync(
        string? rawIpOrQrUri,
        int port,
        string pin6,
        string pcAlias,
        CancellationToken ct = default)
    {
        string? targetIp = rawIpOrQrUri?.Trim();
        int targetPort = port > 0 ? port : LexAlertsProtocolCodec.DefaultTcpPort;
        string cleanPin = pin6?.Trim() ?? "";

        var qr = LexAlertsProtocolCodec.ParsePairingUri(targetIp ?? "");
        if (qr != null)
        {
            targetIp = qr.HostIp;
            targetPort = qr.Port;
            cleanPin = qr.Pin6;
        }

        if (cleanPin.Length != 6 || !cleanPin.All(char.IsDigit))
            throw new ArgumentException("Ingresa el código PIN de 6 dígitos que muestra Lex Alerts en tu celular.");

        var candidateEndpoints = new List<(string Ip, int Port)>();
        if (!string.IsNullOrWhiteSpace(targetIp) && !targetIp.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            candidateEndpoints.Add((targetIp, targetPort));
        }
        else
        {
            var discovered = await DiscoverHostsAsync(1500, ct).ConfigureAwait(false);
            foreach (var h in discovered)
            {
                candidateEndpoints.Add((h.PrimaryIp, h.TcpPort));
                foreach (var altIp in h.AllIps)
                {
                    if (!string.Equals(altIp, h.PrimaryIp, StringComparison.OrdinalIgnoreCase))
                        candidateEndpoints.Add((altIp, h.TcpPort));
                }
            }
        }

        if (candidateEndpoints.Count == 0)
        {
            throw new InvalidOperationException(
                "No se detectó ningún teléfono con Lex Alerts esperando en esta red Wi-Fi/Hotspot. " +
                "Abre en Lex Alerts la pestaña 'Cierre y Equipos Wi-Fi' -> 'Conectar PC' o ingresa la IP manualmente.");
        }

        Exception? lastErr = null;
        foreach (var (epIp, epPort) in candidateEndpoints.Distinct())
        {
            try
            {
                using var tcp = new TcpClient();
                using var ctsConn = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ctsConn.CancelAfter(4500);
                await tcp.ConnectAsync(epIp, epPort, ctsConn.Token).ConfigureAwait(false);

                using var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                var (clientNonce, reqFrame) = LexAlertsProtocolCodec.BuildEncryptedPairRequest(cleanPin, pcAlias);
                await writer.WriteLineAsync(reqFrame).ConfigureAwait(false);

                string? respLine = await reader.ReadLineAsync(ctsConn.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(respLine))
                    throw new IOException("Sin respuesta de Lex Alerts.");

                var respFields = LexAlertsWireCodec.DecodeMap(respLine);
                if (respFields.TryGetValue("type", out var t) && t == LexAlertsProtocolCodec.TypePairErr)
                {
                    string reason = respFields.TryGetValue("reason", out var r) ? r : "PIN rechazado por Lex Alerts.";
                    throw new UnauthorizedAccessException(reason);
                }

                var okPayload = LexAlertsProtocolCodec.UnwrapEncryptedPairOk(respFields, cleanPin, clientNonce)
                    ?? throw new UnauthorizedAccessException("PIN inválido o respuesta corrupta.");

                string deviceId = okPayload["deviceId"];
                string sharedSecret = okPayload["sharedSecret"];
                string principalAlias = okPayload.TryGetValue("principalAlias", out var pa) && !string.IsNullOrWhiteSpace(pa)
                    ? pa : "Principal";

                _db.SaveLexAlertsPairing(epIp, epPort, deviceId, sharedSecret, principalAlias);
                _isConnected = false;
                _statusText = $"Vinculado a {principalAlias}";
                StartIfPaired();
                NotifyStateChanged();
                return GetLiveState();
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastErr = ex;
            }
        }

        throw new InvalidOperationException($"No se pudo conectar con Lex Alerts en la red local: {lastErr?.Message}");
    }

    public static void SpeakTextSafe(string text, PcVoiceSettings? settings = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        LexPosVoiceEngine.EnqueueAnnouncement(text, System.Security.SecurityElement.Escape(text) ?? text, settings);
    }

    public static void SpeakPaymentSafe(
        string walletId,
        long amountCents,
        string senderName,
        string securityCode,
        LexAlertsLinkConfig? cfg = null)
    {
        var effective = cfg != null
            ? new PcVoiceSettings(cfg.PcVoiceName, cfg.PcVoiceRate, cfg.PcVoiceVolume, cfg.PcVoiceChime, cfg.PcVoiceStyle, cfg.PcVoiceCode)
            : new PcVoiceSettings();
        var (plain, xml) = LexPosSpeechFormatter.BuildAnnouncement(
            walletId, amountCents, senderName, securityCode,
            effective.VoiceStyle, effective.AnnounceSecurityCode);
        LexPosVoiceEngine.EnqueueAnnouncement(plain, xml, effective);
    }

    private async Task RunPersistentSyncLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var cfg = _db.GetLexAlertsConfig();
            string secret = _db.GetLexAlertsDecryptedSecret();
            if (!cfg.IsPaired || string.IsNullOrWhiteSpace(cfg.HostIp) || string.IsNullOrWhiteSpace(secret))
            {
                _isConnected = false;
                _statusText = "Sin vincular";
                NotifyStateChanged();
                return;
            }

            try
            {
                _statusText = $"Conectando a {cfg.PrincipalAlias} ({cfg.HostIp})...";
                NotifyStateChanged();

                using var tcp = new TcpClient();
                try
                {
                    using var dialCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    dialCts.CancelAfter(4000);
                    await tcp.ConnectAsync(cfg.HostIp, cfg.HostPort, dialCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Auto-recuperación si cambió la IP DHCP del celular en el router/hotspot
                    var rediscovered = await DiscoverHostsAsync(1200, ct).ConfigureAwait(false);
                    var match = rediscovered.FirstOrDefault(h => h.TcpPort == cfg.HostPort) ?? rediscovered.FirstOrDefault();
                    if (match != null && !string.Equals(match.PrimaryIp, cfg.HostIp, StringComparison.OrdinalIgnoreCase))
                    {
                        _db.UpdateLexAlertsEndpoint(match.PrimaryIp, match.TcpPort);
                        using var dial2Cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        dial2Cts.CancelAfter(4000);
                        await tcp.ConnectAsync(match.PrimaryIp, match.TcpPort, dial2Cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        throw;
                    }
                }

                using var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                var replayGuard = new LexAlertsReplayGuard();

                string authReq = LexAlertsProtocolCodec.BuildSignedFrame(
                    LexAlertsProtocolCodec.TypeAuthReq,
                    secret,
                    new Dictionary<string, string> { ["deviceId"] = cfg.DeviceId }
                );
                await writer.WriteLineAsync(authReq).ConfigureAwait(false);

                string? ackLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(ackLine))
                    throw new IOException("Handshake interrumpido.");

                var ackMap = LexAlertsWireCodec.DecodeMap(ackLine);
                if (ackMap.TryGetValue("type", out var tErr) && tErr == LexAlertsProtocolCodec.TypeAuthErr)
                {
                    _isConnected = false;
                    _statusText = "Acceso revocado en el teléfono";
                    NotifyStateChanged();
                    return;
                }

                var authOk = LexAlertsProtocolCodec.UnwrapSealedSessionFrame(ackMap, secret, replayGuard: null)
                    ?? throw new UnauthorizedAccessException("Respuesta AUTH_OK inválida.");

                if (authOk.TryGetValue("serverTimeMs", out var stStr) && long.TryParse(stStr, out long serverTimeMs))
                {
                    _clockOffsetMs = serverTimeMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }
                else
                {
                    _clockOffsetMs = 0L;
                }

                long AdjustedNowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + _clockOffsetMs;

                string alias = authOk.TryGetValue("principalAlias", out var pa) && !string.IsNullOrWhiteSpace(pa)
                    ? pa : cfg.PrincipalAlias;

                _isConnected = true;
                _statusText = $"En línea con {alias}";
                NotifyStateChanged();

                // Pedir pagos pendientes desde la última sincronización (hasta 24h atrás máximo si es primera vez)
                long sinceMs = cfg.LastSyncMs > 0
                    ? Math.Max(0, cfg.LastSyncMs - 60_000L)
                    : AdjustedNowMs() - 24L * 3600_000L;

                string syncReq = LexAlertsProtocolCodec.BuildSealedSessionFrame(
                    LexAlertsProtocolCodec.TypeSyncSince,
                    secret,
                    new Dictionary<string, string> { ["sinceMs"] = sinceMs.ToString() },
                    tsOverrideMs: AdjustedNowMs()
                );
                await writer.WriteLineAsync(syncReq).ConfigureAwait(false);

                using var pingTaskCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _ = Task.Run(async () =>
                {
                    while (!pingTaskCts.IsCancellationRequested)
                    {
                        try
                        {
                            await Task.Delay(20_000, pingTaskCts.Token).ConfigureAwait(false);
                            string ping = LexAlertsProtocolCodec.BuildSealedSessionFrame(
                                LexAlertsProtocolCodec.TypePing,
                                secret,
                                new Dictionary<string, string>(),
                                tsOverrideMs: AdjustedNowMs()
                            );
                            await writer.WriteLineAsync(ping).ConfigureAwait(false);
                        }
                        catch
                        {
                            break;
                        }
                    }
                }, pingTaskCts.Token);

                while (!ct.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var frame = LexAlertsWireCodec.DecodeMap(line);
                    if (!frame.TryGetValue("type", out var frameType)) continue;
                    var body = LexAlertsProtocolCodec.UnwrapSealedSessionFrame(frame, secret, replayGuard, nowMsOverride: AdjustedNowMs());
                    if (body == null) continue;

                    if (frameType == LexAlertsProtocolCodec.TypePayment)
                    {
                        HandleIncomingPaymentBody(body);
                    }
                    else if (frameType == LexAlertsProtocolCodec.TypeBarcode)
                    {
                        string bc = body.TryGetValue("barcode", out var b) ? b.Trim() : "";
                        string src = body.TryGetValue("sourceAlias", out var sa) ? sa : "Celular";
                        if (!string.IsNullOrEmpty(bc))
                            OnBarcodeScannedFromPhone?.Invoke(bc, src);
                    }
                }
                pingTaskCts.Cancel();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                _isConnected = false;
                _statusText = "Sin red o Lex Alerts pausado (reintentando...)";
                NotifyStateChanged();
            }

            try
            {
                await Task.Delay(4500, ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
        }
    }

    private void HandleIncomingPaymentBody(Dictionary<string, string> body)
    {
        if (!body.TryGetValue("amountCents", out var amtRaw) || !long.TryParse(amtRaw, out long amountCents) || amountCents <= 0)
            return;

        string walletId = body.TryGetValue("walletId", out var wid) ? wid : "yape";
        string walletLabel = LexPosSpeechFormatter.MapWalletDisplayLabel(walletId);
        string sender = body.TryGetValue("senderName", out var s) && !string.IsNullOrWhiteSpace(s) ? s : "Cliente";
        string secCode = body.TryGetValue("securityCode", out var sc) ? sc : "";
        string devAlias = body.TryGetValue("deviceAlias", out var da) ? da : "Principal";
        string fp = body.TryGetValue("fingerprint", out var f) && !string.IsNullOrWhiteSpace(f)
            ? f
            : $"lan|{amountCents}|{sender}|{body.GetValueOrDefault("receivedAtEpochMs", "0")}";

        long adjustedNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + _clockOffsetMs;
        long ts = body.TryGetValue("receivedAtEpochMs", out var tsRaw) && long.TryParse(tsRaw, out long parsedTs)
            ? parsedTs
            : adjustedNow;

        var (inserted, alert) = _db.IngestIncomingWalletAlert(fp, walletId, walletLabel, amountCents, sender, secCode, devAlias, ts);
        if (inserted)
        {
            var latestCfg = _db.GetLexAlertsConfig();
            if (latestCfg.SpeakOnPc && Math.Abs(adjustedNow - ts) < 120_000L)
            {
                SpeakPaymentSafe(walletId, amountCents, sender, secCode, latestCfg);
            }
            OnPaymentAlertReceived?.Invoke(alert);
        }
    }

    private void NotifyStateChanged()
        => OnConnectionStateChanged?.Invoke(GetLiveState());

    private static DiscoveredLexAlertsHost? ParseDiscoveryReply(string msg, string senderIp)
    {
        var parts = msg.Split('|', StringSplitOptions.RemoveEmptyEntries);
        int tcpPort = LexAlertsProtocolCodec.DefaultTcpPort;
        string alias = "Lex Alerts";
        bool pairingOpen = false;
        var ips = new List<string> { senderIp };

        foreach (string part in parts.Skip(1))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string k = part[..eq];
            string v = part[(eq + 1)..];
            switch (k)
            {
                case "port": int.TryParse(v, out tcpPort); break;
                case "alias": if (!string.IsNullOrWhiteSpace(v)) alias = v; break;
                case "pairingOpen": pairingOpen = v == "1"; break;
                case "ips":
                    foreach (string x in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!ips.Contains(x, StringComparer.OrdinalIgnoreCase)) ips.Add(x);
                    }
                    break;
            }
        }
        return new DiscoveredLexAlertsHost(senderIp, ips, tcpPort, alias, pairingOpen);
    }
}
