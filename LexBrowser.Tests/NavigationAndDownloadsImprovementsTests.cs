using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LexBrowser.Core;
using LexBrowser.UI.Converters;
using LexBrowser.UI.Views;
using Xunit;

namespace LexBrowser.Tests;

[Collection("SettingsCollection")]
public sealed class NavigationAndDownloadsImprovementsTests : IDisposable
{
    private readonly string _tempDir;

    public NavigationAndDownloadsImprovementsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"lex_nav_dl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        TestSettingsIsolation.ResetToIsolatedDefault();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void NavigationHistoryMenuBuilder_ParsesBackAndForwardInExpectedOrder()
    {
        const string sampleCdpJson = """
        {
          "currentIndex": 2,
          "entries": [
            { "id": 10, "url": "data:text/html;charset=utf-8,<html></html>", "title": "Lex New Tab" },
            { "id": 11, "url": "https://www.google.com/search?q=lex", "title": "lex - Buscar con Google" },
            { "id": 12, "url": "https://github.com/JuniorJhair", "title": "JuniorJhair · GitHub" },
            { "id": 13, "url": "https://github.com/JuniorJhair/Lex-Junior", "title": "" },
            { "id": 14, "url": "https://lexjunior.pages.dev/", "title": "Estudio Lex Junior" }
          ]
        }
        """;

        var back = NavigationHistoryMenuBuilder.ParseDevToolsHistoryJson(sampleCdpJson, forward: false);
        Assert.Equal(2, back.Count);
        Assert.Equal(11, back[0].EntryId);
        Assert.Equal(1, back[0].StepDelta);
        Assert.Equal("lex - Buscar con Google", back[0].Title);
        Assert.Equal("www.google.com", back[0].HostDisplay);

        Assert.Equal(10, back[1].EntryId);
        Assert.Equal(2, back[1].StepDelta);
        Assert.Equal("Nueva pestaña", back[1].Title);
        Assert.Equal("Lex Junior", back[1].HostDisplay);

        var forward = NavigationHistoryMenuBuilder.ParseDevToolsHistoryJson(sampleCdpJson, forward: true);
        Assert.Equal(2, forward.Count);
        Assert.Equal(13, forward[0].EntryId);
        Assert.Equal(1, forward[0].StepDelta);
        Assert.Equal("github.com", forward[0].Title); // Empty title falls back cleanly to host
        Assert.Equal(14, forward[1].EntryId);
        Assert.Equal(2, forward[1].StepDelta);
        Assert.Equal("Estudio Lex Junior", forward[1].Title);
    }

    [Fact]
    public void TabActivationPolicy_ReturnsToPreviouslyFocusedTab_OnClose()
    {
        var tabA = new object();
        var tabB = new object();
        var tabC = new object();
        var tabs = new List<object> { tabA, tabB, tabC };
        var history = new List<object>();

        // Usuario entra en A, abre B, luego salta a A y de A abre C (activa: C, anterior: A)
        TabActivationPolicy.RecordActivation(history, tabA);
        TabActivationPolicy.RecordActivation(history, tabB);
        TabActivationPolicy.RecordActivation(history, tabA);
        TabActivationPolicy.RecordActivation(history, tabC);

        // Cierra C (índice 2): debe regresar a A (no a B aunque B sea el vecino izquierdo)
        int closedIdx = tabs.IndexOf(tabC);
        tabs.Remove(tabC);
        TabActivationPolicy.RemoveTab(history, tabC);
        var nextAfterC = TabActivationPolicy.SelectFallbackAfterRemoval(tabs, history, closedIdx);
        Assert.Same(tabA, nextAfterC);

        // Luego cierra A (índice 0): debe regresar a B
        closedIdx = tabs.IndexOf(tabA);
        tabs.Remove(tabA);
        TabActivationPolicy.RemoveTab(history, tabA);
        var nextAfterA = TabActivationPolicy.SelectFallbackAfterRemoval(tabs, history, closedIdx);
        Assert.Same(tabB, nextAfterA);
    }

    [Fact]
    public void DownloadProgressArcConverter_BuildsExpectedGeometries()
    {
        StaWpfTestHost.Run(() =>
        {
            Assert.Same(Geometry.Empty, DownloadProgressArcConverter.BuildArcGeometry(0));

            var quarter = DownloadProgressArcConverter.BuildArcGeometry(25) as PathGeometry;
            Assert.NotNull(quarter);
            var seg25 = Assert.IsType<ArcSegment>(Assert.Single(Assert.Single(quarter!.Figures).Segments));
            Assert.False(seg25.IsLargeArc);

            var threeQuarters = DownloadProgressArcConverter.BuildArcGeometry(75) as PathGeometry;
            Assert.NotNull(threeQuarters);
            var seg75 = Assert.IsType<ArcSegment>(Assert.Single(Assert.Single(threeQuarters!.Figures).Segments));
            Assert.True(seg75.IsLargeArc);

            var full = DownloadProgressArcConverter.BuildArcGeometry(100);
            Assert.IsType<EllipseGeometry>(full);
        });
    }

    [Fact]
    public void DownloadsWindow_PreservesScrollPositionDuringLiveProgress_AndShowsGreenIndicators()
    {
        StaWpfTestHost.Run(() =>
        {
            BrowserThemeManager.ApplyTheme(BrowserThemeManager.Dark);
            DownloadManager.ClearFinishedHistory();

            for (int i = 1; i <= 18; i++)
            {
                string doneFile = Path.Combine(_tempDir, $"archivo_{i:00}.pdf");
                File.WriteAllBytes(doneFile, new byte[128]);
                DownloadManager.RegisterDownload($"archivo_{i:00}.pdf", doneFile, $"https://example.com/archivo_{i:00}.pdf", 128, "Completado");
            }

            var active = DownloadManager.RegisterDownload(
                "instalador_grande.exe",
                Path.Combine(_tempDir, "instalador_grande.exe"),
                "https://example.com/instalador_grande.exe",
                10_000_000,
                "En progreso");

            var win = new DownloadsWindow
            {
                Width = 960,
                Height = 460
            };

            try
            {
                win.Show();
                win.UpdateLayout();

                IEnumerable? initialItemsSource = win.LstDownloads.ItemsSource;
                var sv = FindVisualChild<ScrollViewer>(win.LstDownloads);
                Assert.NotNull(sv);
                Assert.True(sv!.ScrollableHeight > 60, $"Expected scrollable list, got ScrollableHeight={sv.ScrollableHeight}");

                sv.ScrollToVerticalOffset(Math.Min(220, sv.ScrollableHeight));
                PumpDispatcherFrames(win.Dispatcher);
                double offsetBeforeProgress = sv.VerticalOffset;
                Assert.True(offsetBeforeProgress > 40, $"Expected offset > 40 before progress ticks, got {offsetBeforeProgress}");

                // Simular múltiples ticks de progreso activo mientras el usuario bajó el scroll
                for (int pct = 20; pct <= 80; pct += 20)
                {
                    DownloadManager.UpdateDownloadProgress(active.Id, pct * 100_000L, 10_000_000, "En progreso");
                    PumpDispatcherFrames(win.Dispatcher);
                }

                // Esperar ventana del throttle (180ms) para asegurar cualquier refresh pendiente
                Task.Delay(230).GetAwaiter().GetResult();
                PumpDispatcherFrames(win.Dispatcher);

                Assert.Same(initialItemsSource, win.LstDownloads.ItemsSource);
                Assert.Equal(offsetBeforeProgress, sv.VerticalOffset, precision: 1);
                Assert.Equal(80, active.ProgressPercent);

                // Verificar que existe barra horizontal verde de progreso activa en la plantilla
                sv.ScrollToTop();
                PumpDispatcherFrames(win.Dispatcher);
                var progressBar = FindVisualChild<ProgressBar>(win.LstDownloads, pb => pb.IsVisible);
                Assert.NotNull(progressBar);
                Assert.Equal(80.0, progressBar!.Value, precision: 1);
            }
            finally
            {
                DownloadManager.UpdateDownloadProgress(active.Id, 10_000_000, 10_000_000, "Cancelado", "Test cleanup");
                DownloadManager.ClearFinishedHistory();
                win.Close();
                PumpDispatcherFrames(win.Dispatcher);
            }
        });
    }

    private static void PumpDispatcherFrames(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static T? FindVisualChild<T>(DependencyObject root, Func<T, bool>? predicate = null) where T : DependencyObject
    {
        if (root == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && (predicate == null || predicate(match)))
                return match;
            var nested = FindVisualChild(child, predicate);
            if (nested != null)
                return nested;
        }
        return null;
    }

    [Fact]
    public void DownloadPowerAssertionCoordinator_AcquiresAndReleasesOnlyOnTransitions()
    {
        var calls = new List<uint>();
        var coord = new DownloadPowerAssertionCoordinator(
            flags => { calls.Add(flags); return flags; },
            work => work());

        Assert.False(coord.IsWakeLockHeld);

        // Sin descargas en progreso -> no invoca SetThreadExecutionState
        coord.Update(0, enabled: true);
        Assert.Empty(calls);

        // Inicia descarga -> adquiere ES_CONTINUOUS | ES_SYSTEM_REQUIRED (sin ES_DISPLAY_REQUIRED)
        coord.Update(1, enabled: true);
        Assert.True(coord.IsWakeLockHeld);
        Assert.Equal(new[] { DownloadPowerAssertionCoordinator.EsActiveDownloadMask }, calls);

        // Segunda descarga simultánea -> transición 1 -> 2 no duplica llamadas Win32
        coord.Update(2, enabled: true);
        Assert.Single(calls);

        // Desactivar preferencia mientras descarga -> libera bloqueo inmediatamente
        coord.Update(2, enabled: false);
        Assert.False(coord.IsWakeLockHeld);
        Assert.Equal(new[]
        {
            DownloadPowerAssertionCoordinator.EsActiveDownloadMask,
            DownloadPowerAssertionCoordinator.EsContinuous
        }, calls);

        // Reactivar y luego terminar
        coord.Update(1, enabled: true);
        coord.Release();
        Assert.False(coord.IsWakeLockHeld);
        Assert.Equal(4, calls.Count);
        Assert.Equal(DownloadPowerAssertionCoordinator.EsContinuous, calls[3]);
    }

    [Fact]
    public async Task ResumableDownloadService_PersistsPartAcrossRestart_ResumesViaHttpRange_AndVerifiesIfRange()
    {
        byte[] payload = RandomNumberGenerator.GetBytes(196 * 1024);
        string storePath = Path.Combine(_tempDir, "downloads_resume.json");
        string finalPath = Path.Combine(_tempDir, "package.bin");
        string partPath = ResumableDownloadService.BuildPartFilePath(finalPath);
        const string etag = "\"v1-payload-196k\"";

        var firstHalfFlushed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recordedRanges = new List<(long? From, string? IfRange)>();

        var handler = new FakeRangeHttpHandler(async (req, ct) =>
        {
            long? from = req.Headers.Range?.Ranges.FirstOrDefault()?.From;
            string? ifRange = req.Headers.IfRange?.ToString();
            lock (recordedRanges)
                recordedRanges.Add((from, ifRange));

            if (from is > 0)
            {
                long start = from.Value;
                var ms = new MemoryStream(payload, (int)start, payload.Length - (int)start, writable: false);
                var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new StreamContent(ms)
                };
                resp.Headers.AcceptRanges.Add("bytes");
                resp.Headers.ETag = new EntityTagHeaderValue(etag);
                resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                resp.Content.Headers.ContentLength = payload.Length - start;
                resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, payload.Length - 1, payload.Length);
                return await Task.FromResult(resp);
            }
            else
            {
                var stream = new GatedFirstChunkStream(payload, firstChunkBytes: 64 * 1024, pauseGate.Task);
                var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new StreamContent(stream)
                };
                resp.Headers.AcceptRanges.Add("bytes");
                resp.Headers.ETag = new EntityTagHeaderValue(etag);
                resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                resp.Content.Headers.ContentLength = payload.Length;
                resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, payload.Length - 1, payload.Length);
                return await Task.FromResult(resp);
            }
        });

        // Sesión 1: iniciar descarga, esperar a que se escriban >= 64 KB y cerrar por apagado
        var store1 = new DownloadStore(storePath);
        store1.DownloadsChanged += () =>
        {
            var e = store1.GetEntries().FirstOrDefault();
            if (e != null && e.BytesReceived >= 64 * 1024)
                firstHalfFlushed.TrySetResult(true);
        };

        var service1 = new ResumableDownloadService(store1, handler);
        var probe = await service1.TryProbeResumableDownloadAsync("https://cdn.example.com/package.bin", finalPath);
        Assert.NotNull(probe);

        var entry1 = service1.StartFromOpenProbe(probe!, "https://cdn.example.com/package.bin", finalPath);
        Assert.True(await firstHalfFlushed.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        service1.PauseAllForShutdown(autoResumeOnStartup: true);
        pauseGate.TrySetResult(true);

        Assert.True(File.Exists(partPath));
        Assert.False(File.Exists(finalPath));
        long pausedLen = new FileInfo(partPath).Length;
        Assert.True(pausedLen >= 64 * 1024 && pausedLen < payload.Length);

        // Sesión 2 (nuevo DownloadStore y nuevo ResumableDownloadService tras reiniciar equipo)
        var completedTcs = new TaskCompletionSource<DownloadEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store2 = new DownloadStore(storePath);
        var loadedEntries = store2.GetEntries();
        var resumedEntry = Assert.Single(loadedEntries);
        Assert.Equal("Interrumpido", resumedEntry.State);
        Assert.True(resumedEntry.CanResume);
        Assert.True(resumedEntry.SupportsRangeResume);
        Assert.True(resumedEntry.AutoResumeOnStartup);
        Assert.Equal(pausedLen, resumedEntry.BytesReceived);

        var service2 = new ResumableDownloadService(store2, handler);
        int resumedCount = service2.AutoResumePendingOnStartup(
            onCompleted: e => completedTcs.TrySetResult(e),
            onInterrupted: (e, r) => completedTcs.TrySetException(new InvalidOperationException(r)));
        Assert.Equal(1, resumedCount);

        var completed = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Completado", completed.State);
        Assert.Equal(payload.Length, completed.BytesReceived);
        Assert.True(File.Exists(finalPath));
        Assert.False(File.Exists(partPath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(finalPath));

        lock (recordedRanges)
        {
            Assert.Contains(recordedRanges, r => r.From == pausedLen && r.IfRange == etag);
        }
    }

    [Fact]
    public async Task ResumableDownloadService_RestartsCleanlyWhenRemoteFileChanges_AndCleansPartOnDelete()
    {
        byte[] oldPrefix = RandomNumberGenerator.GetBytes(32 * 1024);
        byte[] newPayload = RandomNumberGenerator.GetBytes(96 * 1024);

        string storePath = Path.Combine(_tempDir, "downloads_mismatch.json");
        string finalPath = Path.Combine(_tempDir, "updated.bin");
        string partPath = ResumableDownloadService.BuildPartFilePath(finalPath);
        await File.WriteAllBytesAsync(partPath, oldPrefix);

        var store = new DownloadStore(storePath);
        var entry = store.RegisterDownload("updated.bin", finalPath, "https://cdn.example.com/updated.bin", newPayload.Length, "Interrumpido");
        store.UpdateResumableMetadata(entry.Id, partPath, supportsRangeResume: true, entityTag: "\"old-etag\"", lastModifiedRaw: null, autoResumeOnStartup: false);
        store.UpdateDownloadProgress(entry.Id, oldPrefix.Length, newPayload.Length, "Interrumpido", "Pausado", canResume: true);

        // Si el archivo cambió en servidor (If-Range no coincide), servidor responde 200 OK con el nuevo contenido
        var handler = new FakeRangeHttpHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(newPayload)
            };
            resp.Headers.AcceptRanges.Add("bytes");
            resp.Headers.ETag = new EntityTagHeaderValue("\"new-etag\"");
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            resp.Content.Headers.ContentLength = newPayload.Length;
            return Task.FromResult(resp);
        });

        var doneTcs = new TaskCompletionSource<DownloadEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new ResumableDownloadService(store, handler);
        Assert.True(service.ResumeEntry(entry, onCompleted: e => doneTcs.TrySetResult(e), onInterrupted: (_, r) => doneTcs.TrySetException(new Exception(r))));

        var completed = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Completado", completed.State);
        Assert.Equal(newPayload, await File.ReadAllBytesAsync(finalPath));

        // También verificar limpieza automática de .lexpart al eliminar registro no completado
        string orphanFinal = Path.Combine(_tempDir, "orphan.bin");
        string orphanPart = ResumableDownloadService.BuildPartFilePath(orphanFinal);
        await File.WriteAllBytesAsync(orphanPart, new byte[1024]);
        var orphan = store.RegisterDownload("orphan.bin", orphanFinal, "https://cdn.example.com/orphan.bin", 4096, "Interrumpido");
        store.UpdateResumableMetadata(orphan.Id, orphanPart, true, null, null, false);
        Assert.True(File.Exists(orphanPart));
        store.DeleteEntry(orphan.Id);
        Assert.False(File.Exists(orphanPart));
    }

    private sealed class FakeRangeHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public FakeRangeHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _responder(request, cancellationToken);
    }

    private sealed class GatedFirstChunkStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _firstChunkLimit;
        private readonly Task _gateTask;
        private int _pos;

        public GatedFirstChunkStream(byte[] data, int firstChunkBytes, Task gateTask)
        {
            _data = data;
            _firstChunkLimit = Math.Min(firstChunkBytes, data.Length);
            _gateTask = gateTask;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= _data.Length)
                return 0;

            if (_pos >= _firstChunkLimit)
                await _gateTask.WaitAsync(cancellationToken).ConfigureAwait(false);

            int maxSlice = _pos < _firstChunkLimit ? _firstChunkLimit - _pos : _data.Length - _pos;
            int toCopy = Math.Min(buffer.Length, maxSlice);
            _data.AsSpan(_pos, toCopy).CopyTo(buffer.Span);
            _pos += toCopy;
            return toCopy;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
