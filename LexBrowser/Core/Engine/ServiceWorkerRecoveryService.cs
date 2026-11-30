using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LexBrowser.Core.AdBlock;
using LexBrowser.UI.Models;
using Microsoft.Web.WebView2.Core;

namespace LexBrowser.Core.Engine;

internal sealed record ServiceWorkerRegistrationRecord(
    string RegistrationId,
    string ScopeUrl,
    bool IsDeleted);

internal sealed record ServiceWorkerVersionRecord(
    string VersionId,
    string RegistrationId,
    string ScriptUrl,
    string RunningStatus,
    string Status);

internal sealed record StuckServiceWorkerTarget(
    string VersionId,
    string RegistrationId,
    string? ScopeUrl,
    string ScriptUrl);

/// <summary>
/// Mantiene estado thread-safe de registros y versiones de Service Workers reportados por CDP
/// y detecta workers atascados en estado <c>starting</c> para desbloquear navegaciones colgadas
/// (p. ej. WebView2Feedback #5764 en Gmail <c>/mail/u/0/</c>) sin borrar cookies ni cerrar sesión.
/// </summary>
internal sealed class ServiceWorkerRecoveryState
{
    private readonly object _lock = new();
    private readonly Dictionary<string, ServiceWorkerRegistrationRecord> _registrations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ServiceWorkerVersionRecord> _versions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _lastReloadByOriginUtc = new(StringComparer.OrdinalIgnoreCase);

    public static bool HasSameOrigin(Uri? targetUri, string? candidateUrl)
    {
        if (targetUri == null || !targetUri.IsAbsoluteUri || string.IsNullOrWhiteSpace(candidateUrl))
            return false;

        if (targetUri.Scheme != Uri.UriSchemeHttp && targetUri.Scheme != Uri.UriSchemeHttps)
            return false;

        if (!Uri.TryCreate(candidateUrl.Trim(), UriKind.Absolute, out var candidateUri))
            return false;

        return string.Equals(targetUri.Scheme, candidateUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(targetUri.Host, candidateUri.Host, StringComparison.OrdinalIgnoreCase) &&
               targetUri.Port == candidateUri.Port;
    }

    public static string? TryGetOriginKey(Uri? uri)
    {
        if (uri == null || !uri.IsAbsoluteUri)
            return null;

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return null;

        return $"{uri.Scheme.ToLowerInvariant()}://{uri.Host.ToLowerInvariant()}:{uri.Port}";
    }

    public static IReadOnlyList<ServiceWorkerRegistrationRecord> ParseRegistrationsUpdateJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<ServiceWorkerRegistrationRecord>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("registrations", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return Array.Empty<ServiceWorkerRegistrationRecord>();

            var list = new List<ServiceWorkerRegistrationRecord>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string regId = item.TryGetProperty("registrationId", out var rProp) ? (rProp.GetString() ?? string.Empty) : string.Empty;
                string scopeUrl = item.TryGetProperty("scopeURL", out var sProp) ? (sProp.GetString() ?? string.Empty) : string.Empty;
                bool isDeleted = item.TryGetProperty("isDeleted", out var dProp) && dProp.ValueKind == JsonValueKind.True;

                if (!string.IsNullOrWhiteSpace(regId))
                {
                    list.Add(new ServiceWorkerRegistrationRecord(regId, scopeUrl, isDeleted));
                }
            }
            return list;
        }
        catch
        {
            return Array.Empty<ServiceWorkerRegistrationRecord>();
        }
    }

    public static IReadOnlyList<ServiceWorkerVersionRecord> ParseVersionsUpdateJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<ServiceWorkerVersionRecord>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("versions", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return Array.Empty<ServiceWorkerVersionRecord>();

            var list = new List<ServiceWorkerVersionRecord>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string verId = item.TryGetProperty("versionId", out var vProp) ? (vProp.GetString() ?? string.Empty) : string.Empty;
                string regId = item.TryGetProperty("registrationId", out var rProp) ? (rProp.GetString() ?? string.Empty) : string.Empty;
                string scriptUrl = item.TryGetProperty("scriptURL", out var scProp) ? (scProp.GetString() ?? string.Empty) : string.Empty;
                string runningStatus = item.TryGetProperty("runningStatus", out var rsProp) ? (rsProp.GetString() ?? string.Empty) : string.Empty;
                string status = item.TryGetProperty("status", out var stProp) ? (stProp.GetString() ?? string.Empty) : string.Empty;

                if (!string.IsNullOrWhiteSpace(verId))
                {
                    list.Add(new ServiceWorkerVersionRecord(verId, regId, scriptUrl, runningStatus, status));
                }
            }
            return list;
        }
        catch
        {
            return Array.Empty<ServiceWorkerVersionRecord>();
        }
    }

    public void ApplyRegistrationsJson(string? json)
    {
        var parsed = ParseRegistrationsUpdateJson(json);
        if (parsed.Count == 0) return;

        lock (_lock)
        {
            foreach (var rec in parsed)
            {
                _registrations[rec.RegistrationId] = rec;
            }
        }
    }

    public void ApplyVersionsJson(string? json)
    {
        var parsed = ParseVersionsUpdateJson(json);
        if (parsed.Count == 0) return;

        lock (_lock)
        {
            foreach (var ver in parsed)
            {
                if (string.Equals(ver.Status, "redundant", StringComparison.OrdinalIgnoreCase))
                    _versions.Remove(ver.VersionId);
                else
                    _versions[ver.VersionId] = ver;
            }
        }
    }

    public IReadOnlyList<StuckServiceWorkerTarget> FindStuckWorkersForUri(Uri? navigationUri)
    {
        if (navigationUri == null || !navigationUri.IsAbsoluteUri)
            return Array.Empty<StuckServiceWorkerTarget>();

        lock (_lock)
        {
            List<StuckServiceWorkerTarget>? matches = null;
            foreach (var ver in _versions.Values)
            {
                if (!string.Equals(ver.RunningStatus, "starting", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ver.Status, "redundant", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _registrations.TryGetValue(ver.RegistrationId, out var reg);
                if (reg != null && reg.IsDeleted)
                    continue;

                bool scriptMatches = HasSameOrigin(navigationUri, ver.ScriptUrl);
                bool scopeMatches = reg != null && HasSameOrigin(navigationUri, reg.ScopeUrl);
                if (!scriptMatches && !scopeMatches)
                    continue;

                matches ??= new List<StuckServiceWorkerTarget>();
                matches.Add(new StuckServiceWorkerTarget(ver.VersionId, ver.RegistrationId, reg?.ScopeUrl, ver.ScriptUrl));
            }

            return matches ?? (IReadOnlyList<StuckServiceWorkerTarget>)Array.Empty<StuckServiceWorkerTarget>();
        }
    }

    public IReadOnlyList<string> FindScopeUrlsForUri(Uri? navigationUri)
    {
        if (navigationUri == null || !navigationUri.IsAbsoluteUri)
            return Array.Empty<string>();

        lock (_lock)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var scopes = new List<string>();
            foreach (var reg in _registrations.Values)
            {
                if (reg.IsDeleted || string.IsNullOrWhiteSpace(reg.ScopeUrl))
                    continue;

                if (HasSameOrigin(navigationUri, reg.ScopeUrl) && seen.Add(reg.ScopeUrl))
                {
                    scopes.Add(reg.ScopeUrl);
                }
            }
            return scopes;
        }
    }

    public bool TryReserveReloadForOrigin(Uri? navigationUri, DateTime utcNow, TimeSpan cooldown)
    {
        string? originKey = TryGetOriginKey(navigationUri);
        if (originKey == null)
            return false;

        lock (_lock)
        {
            if (_lastReloadByOriginUtc.TryGetValue(originKey, out DateTime lastUtc) &&
                (utcNow - lastUtc) < cooldown)
            {
                return false;
            }

            _lastReloadByOriginUtc[originKey] = utcNow;
            return true;
        }
    }
}

/// <summary>
/// Vigila navegaciones principales que se queden colgadas por un Service Worker bloqueado en <c>starting</c>
/// y lo destraba automáticamente vía CDP (<c>ServiceWorker.stopWorker</c> y, si persiste, <c>ServiceWorker.unregister</c> + recarga única).
/// Solo activa CDP si la navegación supera el umbral de espera para mantener cero sobrecarga en cargas normales.
/// </summary>
internal sealed class ServiceWorkerTabWatchdog : IDisposable
{
    private const int StallDetectDelayMs = 4000;
    private const int CdpSnapshotWaitMs = 250;
    private const int PostStopVerifyDelayMs = 3500;
    private static readonly TimeSpan OriginReloadCooldown = TimeSpan.FromSeconds(60);

    private readonly BrowserTab _tab;
    private readonly CoreWebView2 _core;
    private readonly Func<Dispatcher> _getDispatcher;
    private readonly Func<bool> _isWindowClosing;
    private readonly ServiceWorkerRecoveryState _state = new();

    private CoreWebView2DevToolsProtocolEventReceiver? _regRx;
    private CoreWebView2DevToolsProtocolEventReceiver? _verRx;
    private bool _cdpSubscribed;
    private bool _swDomainEnabled;
    private ulong _activeNavigationId;
    private CancellationTokenSource? _activeNavCts;
    private volatile bool _disposed;

    public ServiceWorkerTabWatchdog(
        BrowserTab tab,
        CoreWebView2 core,
        Func<Dispatcher> getDispatcher,
        Func<bool> isWindowClosing)
    {
        _tab = tab ?? throw new ArgumentNullException(nameof(tab));
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _getDispatcher = getDispatcher ?? throw new ArgumentNullException(nameof(getDispatcher));
        _isWindowClosing = isWindowClosing ?? throw new ArgumentNullException(nameof(isWindowClosing));
    }

    public void OnNavigationStarting(ulong navigationId, Uri navigationUri)
    {
        if (_disposed || _tab.IsDisposed || _isWindowClosing() || navigationUri == null || !navigationUri.IsAbsoluteUri)
            return;

        if (navigationUri.Scheme != Uri.UriSchemeHttp && navigationUri.Scheme != Uri.UriSchemeHttps)
            return;

        CancelActiveWatchdog();

        var cts = new CancellationTokenSource();
        _activeNavigationId = navigationId;
        _activeNavCts = cts;
        _ = RunWatchdogAsync(navigationId, navigationUri, cts.Token);
    }

    public void OnNavigationCompleted(ulong navigationId)
    {
        if (_activeNavigationId == navigationId || navigationId == 0)
        {
            CancelActiveWatchdog();
        }
    }

    private void CancelActiveWatchdog()
    {
        var old = Interlocked.Exchange(ref _activeNavCts, null);
        if (old != null)
        {
            try { old.Cancel(); } catch { }
            try { old.Dispose(); } catch { }
        }
    }

    private async Task RunWatchdogAsync(ulong navigationId, Uri navigationUri, CancellationToken ct)
    {
        try
        {
            await Task.Delay(StallDetectDelayMs, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || !IsNavigationStillActive(navigationId))
                return;

            bool cdpReady = await EnsureCdpServiceWorkerDomainAsync(ct).ConfigureAwait(false);
            if (!cdpReady || ct.IsCancellationRequested || !IsNavigationStillActive(navigationId))
                return;

            await Task.Delay(CdpSnapshotWaitMs, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || !IsNavigationStillActive(navigationId))
                return;

            var stuckWorkers = _state.FindStuckWorkersForUri(navigationUri);
            if (stuckWorkers.Count == 0)
                return;

            await StopWorkersOnUiThreadAsync(navigationUri, stuckWorkers, ct).ConfigureAwait(false);

            await Task.Delay(PostStopVerifyDelayMs, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || !IsNavigationStillActive(navigationId))
                return;

            if (!_state.TryReserveReloadForOrigin(navigationUri, DateTime.UtcNow, OriginReloadCooldown))
                return;

            await UnregisterAndReloadOnUiThreadAsync(navigationUri, stuckWorkers, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShieldLogger.LogForTab(_tab, "SERVICE_WORKER_WATCHDOG_ERROR", navigationUri.Host, navigationUri.AbsoluteUri, "MainFrame", ex.Message);
        }
    }

    private bool IsNavigationStillActive(ulong navigationId)
    {
        if (_disposed || _tab.IsDisposed || _isWindowClosing())
            return false;

        return _activeNavigationId == navigationId && _activeNavCts != null;
    }

    private async Task<bool> EnsureCdpServiceWorkerDomainAsync(CancellationToken ct)
    {
        return await _getDispatcher().InvokeAsync(async () =>
        {
            if (_disposed || _tab.IsDisposed || _isWindowClosing() || ct.IsCancellationRequested)
                return false;

            if (!_cdpSubscribed)
            {
                _regRx = _core.GetDevToolsProtocolEventReceiver("ServiceWorker.workerRegistrationUpdated");
                _regRx.DevToolsProtocolEventReceived += OnWorkerRegistrationUpdated;
                _verRx = _core.GetDevToolsProtocolEventReceiver("ServiceWorker.workerVersionUpdated");
                _verRx.DevToolsProtocolEventReceived += OnWorkerVersionUpdated;
                _cdpSubscribed = true;
            }

            if (!_swDomainEnabled)
            {
                await _core.CallDevToolsProtocolMethodAsync("ServiceWorker.enable", "{}");
                _swDomainEnabled = true;
            }

            return true;
        }).Task.Unwrap().ConfigureAwait(false);
    }

    private async Task StopWorkersOnUiThreadAsync(
        Uri navigationUri,
        IReadOnlyList<StuckServiceWorkerTarget> stuckWorkers,
        CancellationToken ct)
    {
        await _getDispatcher().InvokeAsync(async () =>
        {
            if (_disposed || _tab.IsDisposed || _isWindowClosing() || ct.IsCancellationRequested)
                return;

            for (int i = 0; i < stuckWorkers.Count; i++)
            {
                var sw = stuckWorkers[i];
                try
                {
                    string paramJson = JsonSerializer.Serialize(new { versionId = sw.VersionId });
                    await _core.CallDevToolsProtocolMethodAsync("ServiceWorker.stopWorker", paramJson);
                    ShieldLogger.LogForTab(
                        _tab,
                        "SERVICE_WORKER_UNSTUCK",
                        navigationUri.Host,
                        sw.ScriptUrl,
                        "ServiceWorker",
                        $"Stopped stalled Service Worker versionId={sw.VersionId} (WebView2 #5764)");
                }
                catch { }
            }
        }).Task.Unwrap().ConfigureAwait(false);
    }

    private async Task UnregisterAndReloadOnUiThreadAsync(
        Uri navigationUri,
        IReadOnlyList<StuckServiceWorkerTarget> stuckWorkers,
        CancellationToken ct)
    {
        await _getDispatcher().InvokeAsync(async () =>
        {
            if (_disposed || _tab.IsDisposed || _isWindowClosing() || ct.IsCancellationRequested)
                return;

            var scopesToUnregister = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string s in _state.FindScopeUrlsForUri(navigationUri))
                scopesToUnregister.Add(s);

            foreach (var sw in stuckWorkers)
            {
                if (!string.IsNullOrWhiteSpace(sw.ScopeUrl))
                    scopesToUnregister.Add(sw.ScopeUrl);
            }

            bool clearedAny = false;
            foreach (string scope in scopesToUnregister)
            {
                try
                {
                    string paramJson = JsonSerializer.Serialize(new { scopeURL = scope });
                    await _core.CallDevToolsProtocolMethodAsync("ServiceWorker.unregister", paramJson);
                    clearedAny = true;
                    ShieldLogger.LogForTab(
                        _tab,
                        "SERVICE_WORKER_UNREGISTERED",
                        navigationUri.Host,
                        scope,
                        "ServiceWorker",
                        "Unregistered persistently stalled Service Worker without touching cookies; reloading tab.");
                }
                catch { }
            }

            if (!clearedAny)
            {
                string? origin = ServiceWorkerRecoveryState.TryGetOriginKey(navigationUri);
                if (!string.IsNullOrWhiteSpace(origin))
                {
                    try
                    {
                        string originAuthority = navigationUri.GetLeftPart(UriPartial.Authority);
                        string cdpParams = JsonSerializer.Serialize(new
                        {
                            origin = originAuthority,
                            storageTypes = "service_workers"
                        });
                        await _core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", cdpParams);
                        clearedAny = true;
                        ShieldLogger.LogForTab(
                            _tab,
                            "SERVICE_WORKER_UNREGISTERED",
                            navigationUri.Host,
                            originAuthority,
                            "ServiceWorker",
                            "Cleared stalled service_workers for origin without touching cookies; reloading tab.");
                    }
                    catch { }
                }
            }

            if (clearedAny && !_disposed && !_tab.IsDisposed && !_isWindowClosing())
            {
                try { _core.Reload(); } catch { }
            }
        }).Task.Unwrap().ConfigureAwait(false);
    }

    private void OnWorkerRegistrationUpdated(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (_disposed) return;
        _state.ApplyRegistrationsJson(e.ParameterObjectAsJson);
    }

    private void OnWorkerVersionUpdated(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (_disposed) return;
        _state.ApplyVersionsJson(e.ParameterObjectAsJson);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelActiveWatchdog();

        if (_regRx != null)
        {
            try { _regRx.DevToolsProtocolEventReceived -= OnWorkerRegistrationUpdated; } catch { }
            _regRx = null;
        }
        if (_verRx != null)
        {
            try { _verRx.DevToolsProtocolEventReceived -= OnWorkerVersionUpdated; } catch { }
            _verRx = null;
        }
    }
}
