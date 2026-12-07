using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace LexBrowser.Core;

public sealed class ResumableDownloadService
{
    public const long MinAutoHandoffBytes = 64 * 1024;
    private const int BufferSizeBytes = 65536;
    private const int MaxRedirects = 8;

    public sealed record OpenStreamProbe(
        HttpResponseMessage Response,
        Uri EffectiveUri,
        long TotalBytes,
        bool SupportsRange,
        string? StrongETag,
        string? LastModifiedRaw);

    private sealed class ActiveTaskState
    {
        public required string EntryId { get; init; }
        public required DownloadEntry Entry { get; init; }
        public required string PartFilePath { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public required Task CompletionTask { get; set; }
        public volatile bool PauseRequested;
        public volatile bool CancelRequested;
        public volatile bool IsShutdownPause;
        public volatile bool RequestedAutoResumeOnShutdown;
        public string? StrongETag;
        public string? LastModifiedRaw;
        public Func<string, Task<string?>>? CookieProviderAsync;
        public string? UserAgent;
        public string? RefererUrl;
        public Action<DownloadEntry>? OnCompleted;
        public Action<DownloadEntry, string>? OnInterrupted;
        public Action<string>? OpenUrlFallback;
    }

    private readonly DownloadStore _store;
    private readonly HttpClient _httpClient;
    private readonly object _tasksLock = new();
    private readonly Dictionary<string, ActiveTaskState> _activeTasks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _recentNonGetUrls = new(StringComparer.Ordinal);

    public static ResumableDownloadService Instance { get; } = new(DownloadManager.Store);

    public ResumableDownloadService(DownloadStore store, HttpMessageHandler? customHandler = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        HttpMessageHandler handler = customHandler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        _httpClient = new HttpClient(handler, disposeHandler: customHandler == null)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public int ActiveCount
    {
        get
        {
            lock (_tasksLock)
                return _activeTasks.Count;
        }
    }

    public bool IsEntryActive(string? entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return false;
        lock (_tasksLock)
            return _activeTasks.ContainsKey(entryId);
    }

    public HashSet<string> GetActiveEntryIdsSnapshot()
    {
        lock (_tasksLock)
            return new HashSet<string>(_activeTasks.Keys, StringComparer.Ordinal);
    }

    public void RecordRecentNonGetRequest(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (_recentNonGetUrls.Count > 200)
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-2);
            foreach (var kv in _recentNonGetUrls)
            {
                if (kv.Value < cutoff)
                    _recentNonGetUrls.TryRemove(kv.Key, out _);
            }
        }
        _recentNonGetUrls[url] = DateTime.UtcNow;
    }

    public bool WasRecentNonGetRequest(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (_recentNonGetUrls.TryGetValue(url, out var ts))
        {
            if ((DateTime.UtcNow - ts).TotalSeconds <= 60)
                return true;
            _recentNonGetUrls.TryRemove(url, out _);
        }
        return false;
    }

    public static bool IsEligibleHttpDownloadUrl(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public static string BuildPartFilePath(string finalFilePath)
    {
        return finalFilePath + ".lexpart";
    }

    public async Task<OpenStreamProbe?> TryProbeResumableDownloadAsync(
        string url,
        string resultPath,
        string? cookieHeader = null,
        string? userAgent = null,
        string? refererUrl = null,
        long knownTotalBytes = -1,
        CancellationToken ct = default)
    {
        if (!IsEligibleHttpDownloadUrl(url) || WasRecentNonGetRequest(url))
            return null;

        if (knownTotalBytes > 0 && knownTotalBytes < MinAutoHandoffBytes)
            return null;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;

        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probeCts.CancelAfter(TimeSpan.FromMilliseconds(3500));

        HttpResponseMessage? resp = null;
        try
        {
            var (openedResp, effectiveUri) = await SendWithSafeRedirectsAsync(
                uri,
                startOffset: 0,
                ifRangeHeaderValue: null,
                cookieHeader: cookieHeader,
                userAgent: userAgent,
                refererUrl: refererUrl,
                ct: probeCts.Token).ConfigureAwait(false);
            resp = openedResp;

            if (!IsDownloadableResumableResponse(resp, resultPath, requireRangeSupport: true, out long totalBytes, out bool supportsRange))
            {
                resp.Dispose();
                return null;
            }

            if (totalBytes <= 0 && knownTotalBytes > 0)
                totalBytes = knownTotalBytes;

            if (totalBytes <= 0)
            {
                resp.Dispose();
                return null;
            }

            var (strongETag, lastModifiedRaw) = ExtractValidators(resp);
            return new OpenStreamProbe(resp, effectiveUri, totalBytes, supportsRange, strongETag, lastModifiedRaw);
        }
        catch
        {
            resp?.Dispose();
            return null;
        }
    }

    public DownloadEntry StartFromOpenProbe(
        OpenStreamProbe probe,
        string originalUrl,
        string resultPath,
        Func<string, Task<string?>>? cookieProviderAsync = null,
        string? userAgent = null,
        string? refererUrl = null,
        Action<DownloadEntry>? onCompleted = null,
        Action<DownloadEntry, string>? onInterrupted = null,
        Action<string>? openUrlFallback = null)
    {
        string fileName = Path.GetFileName(resultPath);
        string partPath = BuildPartFilePath(resultPath);
        var entry = _store.RegisterDownload(fileName, resultPath, originalUrl, probe.TotalBytes, "En progreso", isIncognito: false);

        _store.UpdateResumableMetadata(
            entry.Id,
            partPath,
            supportsRangeResume: probe.SupportsRange,
            entityTag: probe.StrongETag,
            lastModifiedRaw: probe.LastModifiedRaw,
            autoResumeOnStartup: true);

        LaunchActiveTask(
            entry,
            partPath,
            initialOpenProbe: probe,
            cookieProviderAsync: cookieProviderAsync,
            userAgent: userAgent,
            refererUrl: refererUrl,
            onCompleted: onCompleted,
            onInterrupted: onInterrupted,
            openUrlFallback: openUrlFallback);

        return entry;
    }

    public DownloadEntry StartOrResumeDirect(
        string url,
        string resultPath,
        Func<string, Task<string?>>? cookieProviderAsync = null,
        string? userAgent = null,
        string? refererUrl = null,
        Action<DownloadEntry>? onCompleted = null,
        Action<DownloadEntry, string>? onInterrupted = null,
        Action<string>? openUrlFallback = null)
    {
        string fileName = Path.GetFileName(resultPath);
        string partPath = BuildPartFilePath(resultPath);
        var entry = _store.RegisterDownload(fileName, resultPath, url, 0, "En progreso", isIncognito: false);

        _store.UpdateResumableMetadata(
            entry.Id,
            partPath,
            supportsRangeResume: true,
            entityTag: null,
            lastModifiedRaw: null,
            autoResumeOnStartup: true);

        LaunchActiveTask(
            entry,
            partPath,
            initialOpenProbe: null,
            cookieProviderAsync: cookieProviderAsync,
            userAgent: userAgent,
            refererUrl: refererUrl,
            onCompleted: onCompleted,
            onInterrupted: onInterrupted,
            openUrlFallback: openUrlFallback);

        return entry;
    }

    public bool ResumeEntry(
        DownloadEntry entry,
        Func<string, Task<string?>>? cookieProviderAsync = null,
        string? userAgent = null,
        string? refererUrl = null,
        Action<DownloadEntry>? onCompleted = null,
        Action<DownloadEntry, string>? onInterrupted = null,
        Action<string>? openUrlFallback = null)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.Url) || string.IsNullOrWhiteSpace(entry.FilePath))
            return false;

        if (!IsEligibleHttpDownloadUrl(entry.Url))
            return false;

        lock (_tasksLock)
        {
            if (_activeTasks.ContainsKey(entry.Id))
                return false;
        }

        string partPath = !string.IsNullOrWhiteSpace(entry.PartFilePath)
            ? entry.PartFilePath
            : BuildPartFilePath(entry.FilePath);

        long existingBytes = 0;
        try
        {
            if (File.Exists(partPath))
                existingBytes = new FileInfo(partPath).Length;
        }
        catch { }

        _store.UpdateResumableMetadata(
            entry.Id,
            partPath,
            supportsRangeResume: true,
            entityTag: entry.EntityTag,
            lastModifiedRaw: entry.LastModifiedRaw,
            autoResumeOnStartup: true);
        _store.UpdateDownloadProgress(entry.Id, existingBytes, entry.TotalBytes, "En progreso", canResume: false);

        LaunchActiveTask(
            entry,
            partPath,
            initialOpenProbe: null,
            cookieProviderAsync: cookieProviderAsync,
            userAgent: userAgent,
            refererUrl: refererUrl,
            onCompleted: onCompleted,
            onInterrupted: onInterrupted,
            openUrlFallback: openUrlFallback);

        return true;
    }

    public void HydratePersistedEntries(
        Func<string, Task<string?>>? cookieProviderAsync = null,
        string? userAgent = null,
        Action<DownloadEntry>? onCompleted = null,
        Action<DownloadEntry, string>? onInterrupted = null,
        Action<string>? openUrlFallback = null)
    {
        var entries = _store.GetResumablePersistedEntries();
        foreach (var entry in entries)
        {
            WireEntryActions(entry, cookieProviderAsync, userAgent, refererUrl: null, onCompleted, onInterrupted, openUrlFallback);
        }
    }

    public int AutoResumePendingOnStartup(
        Func<string, Task<string?>>? cookieProviderAsync = null,
        string? userAgent = null,
        Action<DownloadEntry>? onCompleted = null,
        Action<DownloadEntry, string>? onInterrupted = null,
        Action<string>? openUrlFallback = null)
    {
        var entries = _store.GetResumablePersistedEntries();
        int resumed = 0;
        foreach (var entry in entries)
        {
            WireEntryActions(entry, cookieProviderAsync, userAgent, refererUrl: null, onCompleted, onInterrupted, openUrlFallback);
            if (!entry.AutoResumeOnStartup || !entry.CanResume || entry.IsActive)
                continue;

            if (string.IsNullOrWhiteSpace(entry.PartFilePath) || !File.Exists(entry.PartFilePath))
            {
                _store.UpdateResumableMetadata(entry.Id, entry.PartFilePath, entry.SupportsRangeResume, entry.EntityTag, entry.LastModifiedRaw, autoResumeOnStartup: false);
                continue;
            }

            if (ResumeEntry(entry, cookieProviderAsync, userAgent, refererUrl: null, onCompleted, onInterrupted, openUrlFallback))
                resumed++;
        }
        return resumed;
    }

    public void PauseEntry(string entryId)
    {
        ActiveTaskState? task;
        lock (_tasksLock)
        {
            _activeTasks.TryGetValue(entryId, out task);
        }
        if (task == null) return;
        task.PauseRequested = true;
        try { task.Cts.Cancel(); } catch { }
    }

    public void CancelEntry(string entryId)
    {
        ActiveTaskState? task;
        lock (_tasksLock)
        {
            _activeTasks.TryGetValue(entryId, out task);
        }

        if (task != null)
        {
            task.CancelRequested = true;
            try { task.Cts.Cancel(); } catch { }
            return;
        }

        var persisted = _store.GetEntries().FirstOrDefault(e => e.Id == entryId);
        if (persisted != null)
        {
            DownloadStore.TryDeletePartFile(persisted.PartFilePath);
            _store.UpdateResumableMetadata(persisted.Id, null, persisted.SupportsRangeResume, persisted.EntityTag, persisted.LastModifiedRaw, autoResumeOnStartup: false);
            _store.UpdateDownloadProgress(persisted.Id, persisted.BytesReceived, persisted.TotalBytes, "Cancelado", "Cancelada por el usuario");
        }
    }

    public void PauseAllForShutdown(bool autoResumeOnStartup, int maxWaitMs = 1500)
    {
        List<ActiveTaskState> snapshot;
        lock (_tasksLock)
        {
            snapshot = _activeTasks.Values.ToList();
        }

        if (snapshot.Count == 0)
            return;

        foreach (var task in snapshot)
        {
            task.IsShutdownPause = true;
            task.RequestedAutoResumeOnShutdown = autoResumeOnStartup;
            try { task.Cts.Cancel(); } catch { }
        }

        try
        {
            var waitables = snapshot.Select(s => s.CompletionTask).ToArray();
            if (waitables.Length > 0 && maxWaitMs > 0)
                Task.WhenAll(waitables).Wait(maxWaitMs);
        }
        catch { }

        try { _store.Flush(); } catch { }
    }

    private void WireEntryActions(
        DownloadEntry entry,
        Func<string, Task<string?>>? cookieProviderAsync,
        string? userAgent,
        string? refererUrl,
        Action<DownloadEntry>? onCompleted,
        Action<DownloadEntry, string>? onInterrupted,
        Action<string>? openUrlFallback)
    {
        entry.PauseAction = () => PauseEntry(entry.Id);
        entry.ResumeAction = () => ResumeEntry(entry, cookieProviderAsync, userAgent, refererUrl, onCompleted, onInterrupted, openUrlFallback);
        entry.CancelAction = () => CancelEntry(entry.Id);
        entry.RetryAction = () =>
        {
            if (IsEligibleHttpDownloadUrl(entry.Url))
            {
                DownloadStore.TryDeletePartFile(entry.PartFilePath);
                string freshPart = BuildPartFilePath(entry.FilePath);
                _store.UpdateResumableMetadata(entry.Id, freshPart, true, null, null, autoResumeOnStartup: true);
                _store.UpdateDownloadProgress(entry.Id, 0, entry.TotalBytes, "En progreso", canResume: false);
                LaunchActiveTask(entry, freshPart, null, cookieProviderAsync, userAgent, refererUrl, onCompleted, onInterrupted, openUrlFallback);
            }
            else if (!string.IsNullOrWhiteSpace(entry.Url))
            {
                openUrlFallback?.Invoke(entry.Url);
            }
        };
    }

    private void LaunchActiveTask(
        DownloadEntry entry,
        string partPath,
        OpenStreamProbe? initialOpenProbe,
        Func<string, Task<string?>>? cookieProviderAsync,
        string? userAgent,
        string? refererUrl,
        Action<DownloadEntry>? onCompleted,
        Action<DownloadEntry, string>? onInterrupted,
        Action<string>? openUrlFallback)
    {
        WireEntryActions(entry, cookieProviderAsync, userAgent, refererUrl, onCompleted, onInterrupted, openUrlFallback);

        var cts = new CancellationTokenSource();
        var state = new ActiveTaskState
        {
            EntryId = entry.Id,
            Entry = entry,
            PartFilePath = partPath,
            Cts = cts,
            CompletionTask = Task.CompletedTask,
            StrongETag = initialOpenProbe?.StrongETag ?? entry.EntityTag,
            LastModifiedRaw = initialOpenProbe?.LastModifiedRaw ?? entry.LastModifiedRaw,
            CookieProviderAsync = cookieProviderAsync,
            UserAgent = userAgent,
            RefererUrl = refererUrl,
            OnCompleted = onCompleted,
            OnInterrupted = onInterrupted,
            OpenUrlFallback = openUrlFallback
        };

        lock (_tasksLock)
        {
            _activeTasks[entry.Id] = state;
        }

        state.CompletionTask = Task.Run(() => RunDownloadTaskAsync(state, initialOpenProbe));
    }

    private async Task RunDownloadTaskAsync(ActiveTaskState state, OpenStreamProbe? initialOpenProbe)
    {
        var entry = state.Entry;
        string partPath = state.PartFilePath;
        HttpResponseMessage? resp = initialOpenProbe?.Response;

        try
        {
            string? partDir = Path.GetDirectoryName(partPath);
            if (!string.IsNullOrWhiteSpace(partDir))
                Directory.CreateDirectory(partDir);

            long existingOffset = 0;
            if (initialOpenProbe == null && File.Exists(partPath))
            {
                try { existingOffset = new FileInfo(partPath).Length; } catch { existingOffset = 0; }
            }

            long totalBytes = initialOpenProbe?.TotalBytes ?? entry.TotalBytes;
            bool supportsRange = initialOpenProbe?.SupportsRange ?? true;

            if (resp == null)
            {
                if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri))
                    throw new InvalidOperationException("URL de descarga inválida.");

                string? cookies = null;
                if (state.CookieProviderAsync != null)
                {
                    try { cookies = await state.CookieProviderAsync(entry.Url).ConfigureAwait(false); } catch { }
                }

                string? ifRange = !string.IsNullOrWhiteSpace(state.StrongETag)
                    ? state.StrongETag
                    : state.LastModifiedRaw;

                var (openedResp, _) = await SendWithSafeRedirectsAsync(
                    uri,
                    startOffset: existingOffset,
                    ifRangeHeaderValue: existingOffset > 0 ? ifRange : null,
                    cookieHeader: cookies,
                    userAgent: state.UserAgent,
                    refererUrl: state.RefererUrl,
                    ct: state.Cts.Token).ConfigureAwait(false);
                resp = openedResp;

                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingOffset > 0)
                {
                    long? rangeLen = resp.Content.Headers.ContentRange?.Length;
                    if (rangeLen.HasValue && rangeLen.Value > 0 && existingOffset == rangeLen.Value)
                    {
                        resp.Dispose();
                        resp = null;
                        await FinalizeCompletedPartFileAsync(state, existingOffset).ConfigureAwait(false);
                        return;
                    }

                    // Desajuste de tamaño en servidor: reiniciar desde 0
                    resp.Dispose();
                    resp = null;
                    existingOffset = 0;
                    DownloadStore.TryDeletePartFile(partPath);
                    var (freshResp, _) = await SendWithSafeRedirectsAsync(
                        uri,
                        startOffset: 0,
                        ifRangeHeaderValue: null,
                        cookieHeader: cookies,
                        userAgent: state.UserAgent,
                        refererUrl: state.RefererUrl,
                        ct: state.Cts.Token).ConfigureAwait(false);
                    resp = freshResp;
                }

                if (resp.StatusCode == HttpStatusCode.Unauthorized ||
                    resp.StatusCode == HttpStatusCode.Forbidden ||
                    resp.StatusCode == HttpStatusCode.Gone ||
                    resp.StatusCode == HttpStatusCode.NotFound)
                {
                    int code = (int)resp.StatusCode;
                    _store.UpdateResumableMetadata(entry.Id, partPath, supportsRangeResume: false, state.StrongETag, state.LastModifiedRaw, autoResumeOnStartup: false);
                    _store.UpdateDownloadProgress(entry.Id, existingOffset, entry.TotalBytes, "Interrumpido", $"Enlace caducado o HTTP {code} · Usa Reintentar", canResume: false);
                    state.OnInterrupted?.Invoke(entry, $"Enlace caducado (HTTP {code})");
                    return;
                }

                if (!IsDownloadableResumableResponse(resp, entry.FilePath, requireRangeSupport: false, out long detectedTotal, out bool detectedSupportsRange))
                {
                    throw new HttpRequestException($"Respuesta no válida del servidor ({(int)resp.StatusCode}).");
                }

                if (detectedTotal > 0)
                    totalBytes = detectedTotal;
                supportsRange = detectedSupportsRange;

                var (newETag, newLastMod) = ExtractValidators(resp);
                if (!string.IsNullOrWhiteSpace(newETag) || !string.IsNullOrWhiteSpace(newLastMod))
                {
                    state.StrongETag = newETag;
                    state.LastModifiedRaw = newLastMod;
                }
            }

            long writeOffset = 0;
            bool truncateExisting = false;
            if (resp.StatusCode == HttpStatusCode.PartialContent)
            {
                long rangeFrom = resp.Content.Headers.ContentRange?.From ?? existingOffset;
                writeOffset = Math.Max(0, rangeFrom);
                if (writeOffset == 0 && existingOffset > 0)
                    truncateExisting = true;
            }
            else
            {
                // 200 OK: iniciar o reiniciar archivo desde cero (p. ej. si el archivo cambió en servidor vía If-Range)
                writeOffset = 0;
                truncateExisting = true;
            }

            _store.UpdateResumableMetadata(
                entry.Id,
                partPath,
                supportsRangeResume: supportsRange,
                entityTag: state.StrongETag,
                lastModifiedRaw: state.LastModifiedRaw,
                autoResumeOnStartup: true);

            long writtenBytes = writeOffset;
            long lastUiTick = 0;
            long bytesSinceStoreFlush = 0;
            long bytesSinceDiskFlush = 0;

            await using (var netStream = await resp.Content.ReadAsStreamAsync(state.Cts.Token).ConfigureAwait(false))
            await using (var fs = new FileStream(partPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, BufferSizeBytes, useAsync: true))
            {
                if (truncateExisting)
                {
                    fs.SetLength(0);
                    fs.Seek(0, SeekOrigin.Begin);
                    writtenBytes = 0;
                }
                else
                {
                    if (fs.Length < writeOffset)
                        writeOffset = fs.Length;
                    else if (fs.Length > writeOffset)
                        fs.SetLength(writeOffset);

                    fs.Seek(writeOffset, SeekOrigin.Begin);
                    writtenBytes = writeOffset;
                }

                _store.UpdateDownloadProgress(entry.Id, writtenBytes, totalBytes, "En progreso");

                byte[] buffer = new byte[BufferSizeBytes];
                while (true)
                {
                    int read = await netStream.ReadAsync(buffer, 0, buffer.Length, state.Cts.Token).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    await fs.WriteAsync(buffer, 0, read, state.Cts.Token).ConfigureAwait(false);
                    writtenBytes += read;
                    bytesSinceDiskFlush += read;
                    bytesSinceStoreFlush += read;

                    if (bytesSinceDiskFlush >= 512 * 1024)
                    {
                        await fs.FlushAsync(state.Cts.Token).ConfigureAwait(false);
                        bytesSinceDiskFlush = 0;
                    }

                    long now = Environment.TickCount64;
                    if (now - lastUiTick >= 200 || (totalBytes > 0 && writtenBytes >= totalBytes))
                    {
                        lastUiTick = now;
                        _store.UpdateDownloadProgress(entry.Id, writtenBytes, totalBytes, "En progreso");
                    }

                    if (bytesSinceStoreFlush >= 2 * 1024 * 1024)
                    {
                        bytesSinceStoreFlush = 0;
                        _store.Flush();
                    }
                }

                await fs.FlushAsync(state.Cts.Token).ConfigureAwait(false);
            }

            long finalSize = totalBytes > 0 ? Math.Max(writtenBytes, totalBytes) : writtenBytes;
            if (totalBytes > 0 && writtenBytes < totalBytes)
            {
                _store.UpdateDownloadProgress(entry.Id, writtenBytes, totalBytes, "Interrumpido", "Transferencia incompleta · Reanudable", canResume: supportsRange);
                state.OnInterrupted?.Invoke(entry, "Transferencia incompleta");
                return;
            }

            await FinalizeCompletedPartFileAsync(state, finalSize).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (state.Cts.IsCancellationRequested)
        {
            long diskLen = 0;
            try
            {
                if (File.Exists(partPath))
                    diskLen = new FileInfo(partPath).Length;
            }
            catch { }

            if (state.CancelRequested)
            {
                DownloadStore.TryDeletePartFile(partPath);
                _store.UpdateResumableMetadata(entry.Id, null, supportsRangeResume: false, state.StrongETag, state.LastModifiedRaw, autoResumeOnStartup: false);
                _store.UpdateDownloadProgress(entry.Id, diskLen, entry.TotalBytes, "Cancelado", "Cancelada por el usuario");
            }
            else if (state.IsShutdownPause)
            {
                _store.UpdateResumableMetadata(
                    entry.Id,
                    partPath,
                    supportsRangeResume: true,
                    entityTag: state.StrongETag,
                    lastModifiedRaw: state.LastModifiedRaw,
                    autoResumeOnStartup: state.RequestedAutoResumeOnShutdown);
                _store.UpdateDownloadProgress(
                    entry.Id,
                    diskLen,
                    entry.TotalBytes,
                    "Interrumpido",
                    state.RequestedAutoResumeOnShutdown
                        ? "Sesión cerrada · Reanudable automáticamente"
                        : "Pausado en disco · Listo para reanudar",
                    canResume: true);
            }
            else
            {
                _store.UpdateResumableMetadata(entry.Id, partPath, supportsRangeResume: true, state.StrongETag, state.LastModifiedRaw, autoResumeOnStartup: false);
                _store.UpdateDownloadProgress(entry.Id, diskLen, entry.TotalBytes, "Pausado", canResume: true);
            }
        }
        catch (Exception ex)
        {
            long diskLen = 0;
            try
            {
                if (File.Exists(partPath))
                    diskLen = new FileInfo(partPath).Length;
            }
            catch { }

            bool hasPartOnDisk = File.Exists(partPath) && diskLen > 0;
            _store.UpdateResumableMetadata(
                entry.Id,
                partPath,
                supportsRangeResume: hasPartOnDisk,
                entityTag: state.StrongETag,
                lastModifiedRaw: state.LastModifiedRaw,
                autoResumeOnStartup: false);

            string reason = hasPartOnDisk
                ? $"Sin conexión ({ex.GetType().Name}) · Reanudable"
                : $"Error de descarga ({ex.Message})";

            _store.UpdateDownloadProgress(entry.Id, diskLen, entry.TotalBytes, "Interrumpido", reason, canResume: hasPartOnDisk);
            state.OnInterrupted?.Invoke(entry, reason);
        }
        finally
        {
            resp?.Dispose();
            lock (_tasksLock)
            {
                if (_activeTasks.TryGetValue(state.EntryId, out var current) && ReferenceEquals(current, state))
                    _activeTasks.Remove(state.EntryId);
            }
            try { state.Cts.Dispose(); } catch { }
        }
    }

    private Task FinalizeCompletedPartFileAsync(ActiveTaskState state, long finalSize)
    {
        var entry = state.Entry;
        string partPath = state.PartFilePath;
        string finalPath = entry.FilePath;

        string? destDir = Path.GetDirectoryName(finalPath);
        if (!string.IsNullOrWhiteSpace(destDir))
            Directory.CreateDirectory(destDir);

        File.Move(partPath, finalPath, overwrite: true);

        _store.UpdateResumableMetadata(entry.Id, null, supportsRangeResume: true, state.StrongETag, state.LastModifiedRaw, autoResumeOnStartup: false);
        _store.UpdateDownloadProgress(entry.Id, finalSize, finalSize, "Completado");
        state.OnCompleted?.Invoke(entry);
        return Task.CompletedTask;
    }

    private async Task<(HttpResponseMessage Response, Uri EffectiveUri)> SendWithSafeRedirectsAsync(
        Uri initialUri,
        long startOffset,
        string? ifRangeHeaderValue,
        string? cookieHeader,
        string? userAgent,
        string? refererUrl,
        CancellationToken ct)
    {
        Uri currentUri = initialUri;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");

            if (!string.IsNullOrWhiteSpace(userAgent))
                req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            else
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) LexJuniorBrowser/2.8.8");

            if (!string.IsNullOrWhiteSpace(refererUrl) && hop == 0)
                req.Headers.TryAddWithoutValidation("Referer", refererUrl);

            if (!string.IsNullOrWhiteSpace(cookieHeader) &&
                string.Equals(currentUri.Host, initialUri.Host, StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            }

            if (startOffset > 0)
            {
                req.Headers.Range = new RangeHeaderValue(startOffset, null);
                if (!string.IsNullOrWhiteSpace(ifRangeHeaderValue))
                    req.Headers.TryAddWithoutValidation("If-Range", ifRangeHeaderValue);
            }
            else
            {
                req.Headers.Range = new RangeHeaderValue(0, null);
            }

            var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (IsRedirectStatus(resp.StatusCode) && resp.Headers.Location != null)
            {
                Uri nextUri = resp.Headers.Location.IsAbsoluteUri
                    ? resp.Headers.Location
                    : new Uri(currentUri, resp.Headers.Location);
                resp.Dispose();

                if (nextUri.Scheme != Uri.UriSchemeHttp && nextUri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidOperationException("Redirección a esquema no permitido.");

                currentUri = nextUri;
                continue;
            }

            return (resp, currentUri);
        }

        throw new HttpRequestException("Demasiadas redirecciones al descargar el archivo.");
    }

    private static bool IsRedirectStatus(HttpStatusCode code)
    {
        int n = (int)code;
        return n is 301 or 302 or 303 or 307 or 308;
    }

    private static bool IsDownloadableResumableResponse(
        HttpResponseMessage resp,
        string destinationPath,
        bool requireRangeSupport,
        out long totalBytes,
        out bool supportsRange)
    {
        totalBytes = -1;
        supportsRange = false;

        if (!resp.IsSuccessStatusCode)
            return false;

        supportsRange =
            resp.StatusCode == HttpStatusCode.PartialContent ||
            resp.Headers.AcceptRanges.Any(v => v.Equals("bytes", StringComparison.OrdinalIgnoreCase));

        if (requireRangeSupport && !supportsRange)
            return false;

        string? mediaType = resp.Content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrWhiteSpace(mediaType) &&
            mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) &&
            !IsHtmlDestination(destinationPath))
        {
            return false;
        }

        if (resp.StatusCode == HttpStatusCode.PartialContent &&
            resp.Content.Headers.ContentRange?.Length is long crLen && crLen > 0)
        {
            totalBytes = crLen;
        }
        else if (resp.Content.Headers.ContentLength is long cl && cl > 0)
        {
            totalBytes = cl;
        }

        return true;
    }

    private static bool IsHtmlDestination(string destinationPath)
    {
        string ext = Path.GetExtension(destinationPath);
        return ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".xhtml", StringComparison.OrdinalIgnoreCase);
    }

    private static (string? StrongETag, string? LastModifiedRaw) ExtractValidators(HttpResponseMessage resp)
    {
        string? strongETag = null;
        var etag = resp.Headers.ETag;
        if (etag != null && !etag.IsWeak && !string.IsNullOrWhiteSpace(etag.Tag) &&
            !etag.Tag.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            strongETag = etag.Tag;
        }

        string? lastModifiedRaw = null;
        if (resp.Content.Headers.LastModified is DateTimeOffset lm)
        {
            lastModifiedRaw = lm.ToUniversalTime().ToString("R");
        }

        return (strongETag, lastModifiedRaw);
    }
}
