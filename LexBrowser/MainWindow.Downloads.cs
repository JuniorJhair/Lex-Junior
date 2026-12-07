using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LexBrowser.Core;
using Microsoft.Web.WebView2.Core;

namespace LexBrowser;

public partial class MainWindow
{
    private static readonly SolidColorBrush BrushDownloadIdle = CreateFrozenBrush(0xA1, 0xA1, 0xAA);
    private static readonly SolidColorBrush BrushDownloadActive = CreateFrozenBrush(0x10, 0xB9, 0x81);

    internal sealed class TrackedWebViewDownload
    {
        public required string EntryId { get; init; }
        public required CoreWebView2 OwnerCore { get; init; }
        public required CoreWebView2DownloadOperation Operation { get; init; }
        public required string FileName { get; init; }
        public required string ResultPath { get; init; }
        public long LastReportedTick;
        public long LastReportedBytes = -1;
        public long LastReportedTotal = -1;
        public long FirstAt100PercentTick;
        public CoreWebView2DownloadState? LastReportedState;
        public bool IsTerminal;
        public Action? AttachHandlersAction;
        public Action? DetachHandlersAction;
    }

    internal sealed class ParkedDownloadWebViewHost
    {
        public required MainWindow Window { get; init; }
        public required LexBrowser.UI.Models.BrowserTab Tab { get; init; }
        public required CoreWebView2 Core { get; init; }
    }

    private static readonly object _activeOpsLock = new();
    private static readonly Dictionary<string, TrackedWebViewDownload> _activeWebViewDownloads = new(StringComparer.Ordinal);
    private static readonly HashSet<string> _activeMediaDownloadIds = new(StringComparer.Ordinal);
    private static readonly Dictionary<CoreWebView2, ParkedDownloadWebViewHost> _parkedDownloadWebViews = new();
    private static DispatcherTimer? _activeDownloadSyncTimer;

    private bool _isDownloadingBrowserUpdate = false;
    private string _lastChosenDownloadDir = "";
    private readonly object _downloadsUiSync = new();
    private long _lastDownloadsUiRefreshTick = 0;
    private bool _downloadsUiRefreshPending = false;
    private DispatcherTimer? _downloadsUiTrailingTimer;
    private readonly System.Collections.ObjectModel.ObservableCollection<DownloadEntry> _downloadsObservable = new();

    internal static void RegisterTrackedDownloadOperation(TrackedWebViewDownload tracked)
    {
        lock (_activeOpsLock)
        {
            _activeWebViewDownloads[tracked.EntryId] = tracked;
        }
        EnsureActiveDownloadSyncTimer();
    }

    internal static void NotifyTrackedDownloadResumed()
    {
        EnsureActiveDownloadSyncTimer();
    }

    private static void EnsureActiveDownloadSyncTimer()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;

        void EnsureOnUi()
        {
            bool hasInProgress;
            lock (_activeOpsLock)
            {
                hasInProgress = _activeWebViewDownloads.Values.Any(t =>
                {
                    if (t.IsTerminal) return false;
                    try { return t.Operation.State == CoreWebView2DownloadState.InProgress; }
                    catch { return false; }
                });
            }

            if (hasInProgress)
            {
                if (_activeDownloadSyncTimer == null)
                {
                    _activeDownloadSyncTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(350)
                    };
                    _activeDownloadSyncTimer.Tick += (_, _) => SyncAllTrackedDownloadsOnUi();
                }
                if (!_activeDownloadSyncTimer.IsEnabled)
                    _activeDownloadSyncTimer.Start();
            }
            else if (_activeDownloadSyncTimer != null && _activeDownloadSyncTimer.IsEnabled)
            {
                _activeDownloadSyncTimer.Stop();
            }
        }

        if (dispatcher.CheckAccess())
            EnsureOnUi();
        else
            _ = dispatcher.BeginInvoke(DispatcherPriority.Normal, EnsureOnUi);
    }

    internal static void RegisterActiveMediaDownload(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return;
        lock (_activeOpsLock)
        {
            _activeMediaDownloadIds.Add(entryId);
        }
    }

    internal static void UnregisterActiveMediaDownload(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId)) return;
        lock (_activeOpsLock)
        {
            _activeMediaDownloadIds.Remove(entryId);
        }
    }

    internal static bool HasActiveDownloadForCore(CoreWebView2? core)
        => HasDownloadForCore(core, includePaused: false);

    internal static bool HasRetainedDownloadForCore(CoreWebView2? core)
        => HasDownloadForCore(core, includePaused: true);

    private static bool HasDownloadForCore(CoreWebView2? core, bool includePaused)
    {
        if (core == null) return false;
        List<TrackedWebViewDownload> matches;
        lock (_activeOpsLock)
        {
            matches = _activeWebViewDownloads.Values
                .Where(t => !t.IsTerminal && ReferenceEquals(t.OwnerCore, core))
                .ToList();
        }

        foreach (var tracked in matches)
        {
            try
            {
                var st = tracked.Operation.State;
                if (st == CoreWebView2DownloadState.InProgress)
                    return true;
                if (includePaused && st == CoreWebView2DownloadState.Interrupted && tracked.Operation.CanResume)
                    return true;
            }
            catch { }
        }
        return false;
    }

    internal void ParkTabWebViewForActiveDownload(LexBrowser.UI.Models.BrowserTab tab)
    {
        var webView = tab?.WebView;
        var core = webView?.CoreWebView2;
        if (tab == null || webView == null || core == null) return;

        try { core.IsMuted = true; } catch { }
        try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; } catch { }

        if (BrowserContainer.Children.Contains(webView))
            BrowserContainer.Children.Remove(webView);

        webView.Visibility = Visibility.Collapsed;
        if (BackgroundDownloadWebViewsHost != null && !BackgroundDownloadWebViewsHost.Children.Contains(webView))
            BackgroundDownloadWebViewsHost.Children.Add(webView);

        lock (_activeOpsLock)
        {
            _parkedDownloadWebViews[core] = new ParkedDownloadWebViewHost
            {
                Window = this,
                Tab = tab,
                Core = core
            };
        }
    }

    internal static void ReleaseParkedWebViewIfUnused(CoreWebView2? core)
    {
        if (core == null || HasRetainedDownloadForCore(core))
            return;

        ParkedDownloadWebViewHost? hostInfo;
        lock (_activeOpsLock)
        {
            if (!_parkedDownloadWebViews.TryGetValue(core, out hostInfo))
                return;
            _parkedDownloadWebViews.Remove(core);
        }

        var win = hostInfo.Window;
        var tab = hostInfo.Tab;
        var disp = win.Dispatcher;
        if (disp == null) return;

        void DisposeParked()
        {
            try { win.BackgroundDownloadWebViewsHost?.Children.Remove(tab.WebView); } catch { }
            try { tab.DetachWebViewHandlers(); } catch { }
            try { tab.WebView?.Dispose(); } catch { }
        }

        if (disp.CheckAccess()) DisposeParked();
        else _ = disp.BeginInvoke(DispatcherPriority.Background, DisposeParked);
    }

    internal void ReleaseAllParkedDownloadWebViews()
    {
        List<ParkedDownloadWebViewHost> mine;
        lock (_activeOpsLock)
        {
            mine = _parkedDownloadWebViews.Values.Where(p => p.Window == this).ToList();
            foreach (var p in mine)
                _parkedDownloadWebViews.Remove(p.Core);
        }

        foreach (var p in mine)
        {
            try { p.Core.IsMuted = true; } catch { }
            try { BackgroundDownloadWebViewsHost?.Children.Remove(p.Tab.WebView); } catch { }
            try { p.Tab.DetachWebViewHandlers(); } catch { }
            try { p.Tab.WebView?.Dispose(); } catch { }
        }
    }

    internal static void SyncAndReconcileAllActiveDownloadsOnUi()
    {
        SyncAllTrackedDownloadsOnUi();

        HashSet<string> liveIds = new(StringComparer.Ordinal);
        lock (_activeOpsLock)
        {
            foreach (var kv in _activeWebViewDownloads)
            {
                if (kv.Value.IsTerminal) continue;
                try
                {
                    var st = kv.Value.Operation.State;
                    if (st == CoreWebView2DownloadState.InProgress ||
                        (st == CoreWebView2DownloadState.Interrupted && kv.Value.Operation.CanResume))
                    {
                        liveIds.Add(kv.Key);
                    }
                }
                catch { }
            }

            foreach (var id in _activeMediaDownloadIds)
            {
                liveIds.Add(id);
            }

            foreach (var id in ResumableDownloadService.Instance.GetActiveEntryIdsSnapshot())
            {
                liveIds.Add(id);
            }
        }

        DownloadManager.ReconcileOrphanedActiveEntries(liveIds);
    }

    private static void SyncAllTrackedDownloadsOnUi()
    {
        List<TrackedWebViewDownload> snapshot;
        lock (_activeOpsLock)
        {
            snapshot = _activeWebViewDownloads.Values.ToList();
        }

        foreach (var tracked in snapshot)
        {
            SyncTrackedDownloadOperation(tracked, forceProgressUpdate: true);
        }

        EnsureActiveDownloadSyncTimer();
    }

    private static MainWindow? FindActiveHostWindowForDownloadToast()
    {
        if (Application.Current == null) return null;
        var windows = Application.Current.Windows.OfType<MainWindow>().Where(w => !w._isWindowClosing).ToList();
        return windows.FirstOrDefault(w => w.IsActive && !w._isGuestSession)
               ?? windows.FirstOrDefault(w => !w._isGuestSession)
               ?? windows.FirstOrDefault();
    }

    internal enum StalledAt100Action
    {
        KeepWaiting,
        CompleteFromDisk,
        ShowSecurityVerificationHint
    }

    internal static StalledAt100Action EvaluateStalledAt100Download(
        string? resultPath,
        long totalBytes,
        long elapsedAt100Ms,
        Func<string, bool>? fileExists = null,
        Func<string, long>? getFileLength = null,
        Func<string, bool>? canOpenForSharedRead = null)
    {
        if (totalBytes <= 0 || elapsedAt100Ms < 2000)
            return StalledAt100Action.KeepWaiting;

        if (!string.IsNullOrWhiteSpace(resultPath))
        {
            Func<string, bool> existsFn = fileExists ?? File.Exists;
            Func<string, long> lengthFn = getFileLength ?? (p => new FileInfo(p).Length);
            Func<string, bool> canReadFn = canOpenForSharedRead ?? CanOpenDownloadedFileSharedRead;

            try
            {
                if (existsFn(resultPath) && lengthFn(resultPath) >= totalBytes && canReadFn(resultPath))
                    return StalledAt100Action.CompleteFromDisk;
            }
            catch { }
        }

        return elapsedAt100Ms >= 15000
            ? StalledAt100Action.ShowSecurityVerificationHint
            : StalledAt100Action.KeepWaiting;
    }

    private static bool CanOpenDownloadedFileSharedRead(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CompleteTrackedDownloadOnUi(
        TrackedWebViewDownload tracked,
        long receivedBytes,
        long finalTotal)
    {
        tracked.IsTerminal = true;
        tracked.FirstAt100PercentTick = 0;
        tracked.LastReportedState = CoreWebView2DownloadState.Completed;
        lock (_activeOpsLock)
        {
            _activeWebViewDownloads.Remove(tracked.EntryId);
        }
        tracked.DetachHandlersAction?.Invoke();

        DownloadManager.UpdateDownloadProgress(tracked.EntryId, receivedBytes, finalTotal, "Completado");
        EnsureActiveDownloadSyncTimer();
        ReleaseParkedWebViewIfUnused(tracked.OwnerCore);

        var host = FindActiveHostWindowForDownloadToast();
        host?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            host.RefreshDownloadsUiOnDispatcher();
            host.ShowToast($"✅ Descarga completada: {tracked.FileName}", "Abrir carpeta 📂", () =>
            {
                host.RevealFileInExplorer(tracked.ResultPath);
            }, durationSeconds: 6);
        });
    }

    internal static void SyncTrackedDownloadOperation(TrackedWebViewDownload tracked, bool forceProgressUpdate)
    {
        if (tracked.IsTerminal) return;

        CoreWebView2DownloadOperation op = tracked.Operation;
        CoreWebView2DownloadState state;
        long received;
        long tot;
        DateTime estEnd;
        try
        {
            state = op.State;
            received = op.BytesReceived;
            tot = DownloadManager.SafeBytesFromUlong(op.TotalBytesToReceive);
            estEnd = DateTime.MinValue;
            try { estEnd = op.EstimatedEndTime; } catch { }
        }
        catch
        {
            // El WebView u operación COM ya no existe: reconciliar para no dejar descarga fantasma activa
            tracked.IsTerminal = true;
            lock (_activeOpsLock)
            {
                _activeWebViewDownloads.Remove(tracked.EntryId);
            }
            tracked.DetachHandlersAction?.Invoke();
            DownloadManager.ReconcileSingleOrphanEntry(tracked.EntryId);
            EnsureActiveDownloadSyncTimer();
            ReleaseParkedWebViewIfUnused(tracked.OwnerCore);
            return;
        }

        if (state == CoreWebView2DownloadState.InProgress)
        {
            long now = Environment.TickCount64;
            bool isAt100 = tot > 0 && received >= tot;
            bool isDelayedAt100 = false;

            if (isAt100)
            {
                if (tracked.FirstAt100PercentTick == 0)
                    tracked.FirstAt100PercentTick = now;

                long elapsed100Ms = Math.Max(0, unchecked(now - tracked.FirstAt100PercentTick));
                var action = EvaluateStalledAt100Download(tracked.ResultPath, tot, elapsed100Ms);
                if (action == StalledAt100Action.CompleteFromDisk)
                {
                    long diskLen = tot;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(tracked.ResultPath) && File.Exists(tracked.ResultPath))
                            diskLen = Math.Max(tot, new FileInfo(tracked.ResultPath).Length);
                    }
                    catch { }

                    CompleteTrackedDownloadOnUi(tracked, diskLen, diskLen);
                    return;
                }

                isDelayedAt100 = action == StalledAt100Action.ShowSecurityVerificationHint;
            }
            else
            {
                tracked.FirstAt100PercentTick = 0;
            }

            bool changed =
                tracked.LastReportedState != state ||
                received != tracked.LastReportedBytes ||
                tot != tracked.LastReportedTotal;

            bool stalledTick = !changed && (now - tracked.LastReportedTick >= 1500);
            if (!changed && !stalledTick)
                return;

            bool stateTransition = tracked.LastReportedState != state;
            if (!forceProgressUpdate && !stateTransition && !stalledTick && now - tracked.LastReportedTick < 220 && !isAt100)
                return;

            tracked.LastReportedTick = now;
            tracked.LastReportedState = state;
            tracked.LastReportedBytes = received;
            tracked.LastReportedTotal = tot;

            double? etaSec = (!stalledTick && !isAt100 && estEnd > DateTime.Now) ? (estEnd - DateTime.Now).TotalSeconds : null;
            DownloadManager.UpdateDownloadProgress(
                tracked.EntryId,
                received,
                tot,
                "En progreso",
                estimatedSecondsRemaining: etaSec,
                isFinalizationDelayed: isDelayedAt100);
            return;
        }

        if (state == CoreWebView2DownloadState.Completed)
        {
            long finalTotal = tot > 0 ? tot : received;
            CompleteTrackedDownloadOnUi(tracked, received > 0 ? received : finalTotal, finalTotal);
            return;
        }

        if (state == CoreWebView2DownloadState.Interrupted)
        {
            CoreWebView2DownloadInterruptReason reason;
            bool canResume;
            try
            {
                reason = op.InterruptReason;
                canResume = op.CanResume;
            }
            catch
            {
                return;
            }

            if (reason == CoreWebView2DownloadInterruptReason.UserPaused && canResume)
            {
                if (tracked.LastReportedState == state && tracked.LastReportedBytes == received && tracked.LastReportedTotal == tot)
                    return;

                tracked.LastReportedState = state;
                tracked.LastReportedBytes = received;
                tracked.LastReportedTotal = tot;
                DownloadManager.UpdateDownloadProgress(tracked.EntryId, received, tot, "Pausado", canResume: true);
                EnsureActiveDownloadSyncTimer();
                return;
            }

            if (reason == CoreWebView2DownloadInterruptReason.UserCanceled)
            {
                tracked.IsTerminal = true;
                tracked.LastReportedState = state;
                lock (_activeOpsLock)
                {
                    _activeWebViewDownloads.Remove(tracked.EntryId);
                }
                tracked.DetachHandlersAction?.Invoke();
                DownloadManager.UpdateDownloadProgress(tracked.EntryId, received, tot, "Cancelado", "Cancelada por el usuario");
                EnsureActiveDownloadSyncTimer();
                ReleaseParkedWebViewIfUnused(tracked.OwnerCore);
                FindActiveHostWindowForDownloadToast()?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                    FindActiveHostWindowForDownloadToast()?.RefreshDownloadsUiOnDispatcher());
                return;
            }

            tracked.LastReportedState = state;
            tracked.IsTerminal = true;
            lock (_activeOpsLock)
            {
                _activeWebViewDownloads.Remove(tracked.EntryId);
            }
            tracked.DetachHandlersAction?.Invoke();

            string reasonLabel = FormatDownloadInterruptReason(reason);
            DownloadManager.UpdateDownloadProgress(tracked.EntryId, received, tot, "Interrumpido", reasonLabel, canResume: canResume);
            EnsureActiveDownloadSyncTimer();
            ReleaseParkedWebViewIfUnused(tracked.OwnerCore);

            var host = FindActiveHostWindowForDownloadToast();
            host?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                host.RefreshDownloadsUiOnDispatcher();
                host.ShowToast($"⚠️ Descarga interrumpida: {tracked.FileName} ({reasonLabel})", "Ver descargas", () =>
                {
                    host.RefreshDownloadsPopupUI();
                    if (host.PopupDownloads != null) host.PopupDownloads.IsOpen = true;
                });
            });
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // HISTORIAL DE DESCARGAS EN SESIÓN (BAJO DEMANDA + THROTTLE UI ~5/s CON TRAILING GARANTIZADO)
    // ─────────────────────────────────────────────────────────────────────
    private static void SyncDownloadPowerAssertion(ActiveDownloadSummary? summary = null)
    {
        try
        {
            var effectiveSummary = summary ?? DownloadManager.GetActiveSummary();
            bool enabled = SettingsManager.Current?.PreventSleepDuringDownloads ?? true;
            DownloadPowerAssertionCoordinator.Instance.Update(effectiveSummary.InProgressCount, enabled);
        }
        catch { }
    }

    internal static void HandleResumableDownloadCompleted(DownloadEntry entry)
    {
        SyncDownloadPowerAssertion();
        var host = FindActiveHostWindowForDownloadToast();
        host?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            host.RefreshDownloadsUiOnDispatcher();
            host.ShowToast($"✅ Descarga completada: {entry.FileName}", "Abrir carpeta 📂", () =>
            {
                host.RevealFileInExplorer(entry.FilePath);
            }, durationSeconds: 6);
        });
    }

    internal static void HandleResumableDownloadInterrupted(DownloadEntry entry, string reason)
    {
        SyncDownloadPowerAssertion();
        var host = FindActiveHostWindowForDownloadToast();
        host?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            host.RefreshDownloadsUiOnDispatcher();
            host.ShowToast($"⚠️ Descarga pausada/interrumpida: {entry.FileName} ({reason})", "Ver descargas", () =>
            {
                host.RefreshDownloadsPopupUI();
                if (host.PopupDownloads != null) host.PopupDownloads.IsOpen = true;
            });
        });
    }

    internal static void OpenDownloadOriginFallback(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        var host = FindActiveHostWindowForDownloadToast();
        host?.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            _ = host.AddNewTabAsync(url);
        });
    }

    internal static async Task<string?> ResolveCookiesFromAnyOpenTabAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var disp = Application.Current?.Dispatcher;
        if (disp == null || disp.HasShutdownStarted || disp.HasShutdownFinished) return null;

        try
        {
            return await await disp.InvokeAsync(async () =>
            {
                var host = Application.Current?.Windows.OfType<MainWindow>()
                    .FirstOrDefault(w => !w._isWindowClosing && !w._isGuestSession);
                var core = host?.Tabs
                    .FirstOrDefault(t => !t.IsDisposed && !t.IsIncognito && t.WebView?.CoreWebView2 != null)
                    ?.WebView?.CoreWebView2;
                if (core?.CookieManager == null) return (string?)null;
                var cookies = await core.CookieManager.GetCookiesAsync(url);
                if (cookies == null || cookies.Count == 0) return null;
                return string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
            });
        }
        catch
        {
            return null;
        }
    }

    internal void HydrateAndAutoResumePendingDownloads()
    {
        if (_isGuestSession || IsLocked || !SettingsManager.Current.EnableResumableDownloads)
            return;

        try
        {
            int resumed = ResumableDownloadService.Instance.AutoResumePendingOnStartup(
                cookieProviderAsync: ResolveCookiesFromAnyOpenTabAsync,
                onCompleted: HandleResumableDownloadCompleted,
                onInterrupted: HandleResumableDownloadInterrupted,
                openUrlFallback: OpenDownloadOriginFallback);

            SyncDownloadPowerAssertion();
            UpdateDownloadsToolbarIndicator();
            if (resumed > 0)
            {
                ShowToast(
                    resumed == 1
                        ? "🔄 Reanudando 1 descarga pendiente desde disco..."
                        : $"🔄 Reanudando {resumed} descargas pendientes desde disco...",
                    "Ver descargas",
                    () => OpenDownloadsPopup(fromKeyboardShortcut: false),
                    durationSeconds: 5);
            }
        }
        catch { }
    }

    private void OnDownloadsChanged()
    {
        SyncDownloadPowerAssertion();
        bool runImmediately = false;
        bool scheduleTrailing = false;

        lock (_downloadsUiSync)
        {
            long now = Environment.TickCount64;
            if (!_downloadsUiRefreshPending && now - _lastDownloadsUiRefreshTick >= 180)
            {
                _lastDownloadsUiRefreshTick = now;
                runImmediately = true;
            }
            else if (!_downloadsUiRefreshPending)
            {
                _downloadsUiRefreshPending = true;
                scheduleTrailing = true;
            }
        }

        if (runImmediately)
        {
            try { Dispatcher.BeginInvoke(DispatcherPriority.Normal, RefreshDownloadsUiOnDispatcher); } catch { }
        }
        else if (scheduleTrailing)
        {
            ScheduleTrailingDownloadsUiRefresh();
        }
    }

    private void ScheduleTrailingDownloadsUiRefresh()
    {
        try
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (_isWindowClosing) return;
                if (_downloadsUiTrailingTimer == null)
                {
                    _downloadsUiTrailingTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(180)
                    };
                    _downloadsUiTrailingTimer.Tick += (_, _) =>
                    {
                        _downloadsUiTrailingTimer?.Stop();
                        lock (_downloadsUiSync)
                        {
                            _downloadsUiRefreshPending = false;
                            _lastDownloadsUiRefreshTick = Environment.TickCount64;
                        }
                        RefreshDownloadsUiOnDispatcher();
                    };
                }
                if (!_downloadsUiTrailingTimer.IsEnabled)
                    _downloadsUiTrailingTimer.Start();
            });
        }
        catch { }
    }

    private void RefreshDownloadsUiOnDispatcher()
    {
        if (_isWindowClosing) return;
        UpdateDownloadsToolbarIndicator();
        if (PopupDownloads != null && PopupDownloads.IsOpen)
        {
            RefreshDownloadsPopupUI();
        }
    }

    internal void UpdateDownloadsToolbarIndicator()
    {
        if (BtnDownloads == null) return;

        var summary = DownloadManager.GetActiveSummary();
        SyncDownloadPowerAssertion(summary);
        if (!summary.HasActive)
        {
            if (BadgeDownloadsCount != null) BadgeDownloadsCount.Visibility = Visibility.Collapsed;
            if (TxtDownloadsBtnStatus != null) TxtDownloadsBtnStatus.Visibility = Visibility.Collapsed;
            if (PbDownloadsToolbar != null)
            {
                PbDownloadsToolbar.Visibility = Visibility.Collapsed;
                PbDownloadsToolbar.IsIndeterminate = false;
                PbDownloadsToolbar.Value = 0;
            }
            if (TxtDownloadsBtnIcon != null)
                TxtDownloadsBtnIcon.Foreground = BrushDownloadIdle;
            BtnDownloads.ToolTip = "Historial de Descargas (Ctrl+J)";
            return;
        }

        if (TxtDownloadsBtnIcon != null)
            TxtDownloadsBtnIcon.Foreground = BrushDownloadActive;

        if (BadgeDownloadsCount != null && TxtDownloadsBadgeCount != null)
        {
            TxtDownloadsBadgeCount.Text = summary.ActiveCount.ToString();
            BadgeDownloadsCount.Visibility = Visibility.Visible;
        }

        if (TxtDownloadsBtnStatus != null)
        {
            TxtDownloadsBtnStatus.Text = summary.HasIndeterminate
                ? (summary.PausedCount == summary.ActiveCount ? "⏸" : "⋯")
                : $"{summary.TotalProgressPercent}%";
            TxtDownloadsBtnStatus.Visibility = Visibility.Visible;
        }

        if (PbDownloadsToolbar != null)
        {
            PbDownloadsToolbar.Visibility = Visibility.Visible;
            PbDownloadsToolbar.IsIndeterminate = summary.HasIndeterminate && summary.InProgressCount > 0;
            if (!PbDownloadsToolbar.IsIndeterminate)
                PbDownloadsToolbar.Value = summary.TotalProgressPercent;
        }

        BtnDownloads.ToolTip = summary.HasIndeterminate
            ? $"{summary.ActiveCount} {(summary.ActiveCount == 1 ? "descarga activa" : "descargas activas")} (Ctrl+J)"
            : $"{summary.ActiveCount} {(summary.ActiveCount == 1 ? "descarga activa" : "descargas activas")} · {summary.TotalProgressPercent}% (Ctrl+J)";
    }

    private DateTime _lastDownloadsPopupClosedUtc = DateTime.MinValue;
    private DateTime _lastDownloadsShortcutOpenedUtc = DateTime.MinValue;

    private void BtnDownloads_Click(object sender, RoutedEventArgs e)
    {
        if ((DateTime.UtcNow - _lastDownloadsPopupClosedUtc).TotalMilliseconds < 250)
        {
            return;
        }
        OpenDownloadsPopup(fromKeyboardShortcut: false);
    }

    internal void OpenDownloadsPopup() => OpenDownloadsPopup(fromKeyboardShortcut: false);

    internal void OpenDownloadsPopup(bool fromKeyboardShortcut)
    {
        if (IsLocked || PopupDownloads == null) return;
        if (_isGuestSession)
        {
            _ = ExecuteWithOwnerUnlockAsync(
                "Desbloquea con tu PIN para ver el Historial de Descargas",
                owner =>
                {
                    owner.OpenDownloadsPopup(fromKeyboardShortcut);
                    return Task.CompletedTask;
                });
            return;
        }

        if (PopupDownloads.IsOpen)
        {
            if (fromKeyboardShortcut &&
                (DateTime.UtcNow - _lastDownloadsShortcutOpenedUtc).TotalMilliseconds < 350)
            {
                return;
            }
            PopupDownloads.IsOpen = false;
            return;
        }

        CloseOpenToolbarPopups();
        SyncAllTrackedDownloadsOnUi();
        RefreshDownloadsPopupUI();

        // Recuperar foco Win32 desde el HWND de Chromium para que StaysOpen="False" no se descarte tras Ctrl+J
        UI.WindowInputFocusHelper.ReclaimWin32KeyboardFocus(this);
        if (fromKeyboardShortcut)
        {
            _lastDownloadsShortcutOpenedUtc = DateTime.UtcNow;
        }
        PopupDownloads.IsOpen = true;
    }

    private void PopupDownloads_Opened(object? sender, EventArgs e)
    {
        SyncAllTrackedDownloadsOnUi();
        RefreshDownloadsPopupUI();

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_isWindowClosing || PopupDownloads == null || !PopupDownloads.IsOpen || BorderDownloadsPopup == null)
                return;
            System.Windows.Input.Keyboard.Focus(BorderDownloadsPopup);
        });
    }

    private void PopupDownloads_Closed(object? sender, EventArgs e)
    {
        _lastDownloadsPopupClosedUtc = DateTime.UtcNow;
    }

    private void BtnToggleDirectDownload_Click(object sender, RoutedEventArgs e)
    {
        bool askWhereToSave = !SettingsManager.Current.AskWhereToSaveDownloads;
        SettingsManager.Current.AskWhereToSaveDownloads = askWhereToSave;
        SettingsManager.Save();
        UpdateDirectDownloadToggleUI();
    }

    private void UpdateDirectDownloadToggleUI()
    {
        if (BtnToggleDirectDownload == null || TxtDownloadSaveModeLabel == null) return;
        bool askWhere = SettingsManager.Current.AskWhereToSaveDownloads;
        if (askWhere)
        {
            TxtDownloadSaveModeLabel.Text = "📁 Guardar como: elige dónde guardar cada archivo";
            TxtDownloadSaveModeLabel.Foreground = Core.BrowserThemeManager.GetThemeBrush(this, "PanelTextMuted", CreateFrozenBrush(0xA1, 0xA1, 0xAA));
            BtnToggleDirectDownload.Content = "⚡ Descarga directa: OFF";
        }
        else
        {
            string dirName = Path.GetFileName(SettingsManager.GetEffectiveDownloadDirectory().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(dirName)) dirName = "Descargas";
            TxtDownloadSaveModeLabel.Text = $"⚡ Descarga directa: guarda automático en «{dirName}»";
            TxtDownloadSaveModeLabel.Foreground = Core.BrowserThemeManager.GetThemeBrush(this, "PanelSuccessFg", BrushDownloadActive);
            BtnToggleDirectDownload.Content = "⚡ Descarga directa: ON";
        }
    }

    internal void RefreshDownloadsPopupUI()
    {
        if (ItemsDownloadsHistory == null || TxtDownloadsEmptyState == null || ScrollDownloadsHistory == null)
            return;

        UpdateDownloadsToolbarIndicator();
        UpdateDirectDownloadToggleUI();

        var entries = DownloadManager.GetEntries();
        if (ItemsDownloadsHistory.ItemsSource != _downloadsObservable)
        {
            ItemsDownloadsHistory.ItemsSource = _downloadsObservable;
        }

        // Actualizar colección observable sin reemplazar innecesariamente cuando el orden es idéntico (evita parpadeos de botones)
        bool sameIds = _downloadsObservable.Count == entries.Count;
        if (sameIds)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (!ReferenceEquals(_downloadsObservable[i], entries[i]))
                {
                    sameIds = false;
                    break;
                }
            }
        }

        if (!sameIds)
        {
            _downloadsObservable.Clear();
            for (int i = 0; i < entries.Count; i++)
                _downloadsObservable.Add(entries[i]);
        }

        int missingCount = entries.Count(e => e.IsFileMissing);
        int finishedCount = entries.Count(e => !e.IsActive);

        if (TxtDownloadsCountSubtitle != null)
        {
            var summary = DownloadManager.GetActiveSummary();
            string missingSuffix = missingCount > 0 ? $" · {missingCount} eliminado(s)" : string.Empty;
            if (summary.HasActive)
            {
                TxtDownloadsCountSubtitle.Text = $"{summary.ActiveCount} {(summary.ActiveCount == 1 ? "activa" : "activas")} · {entries.Count} total{missingSuffix}";
            }
            else
            {
                TxtDownloadsCountSubtitle.Text = entries.Count == 0
                    ? "Historial local guardado · Sin descargas"
                    : $"{entries.Count} {(entries.Count == 1 ? "archivo" : "archivos")} · Historial guardado{missingSuffix}";
            }
        }

        if (TxtDownloadsMissingHint != null)
        {
            if (missingCount > 0)
            {
                TxtDownloadsMissingHint.Text = $"{missingCount} {(missingCount == 1 ? "archivo no encontrado" : "archivos no encontrados")} en disco";
                TxtDownloadsMissingHint.Foreground = Core.BrowserThemeManager.GetThemeBrush(this, "PanelWarningBadgeFg", CreateFrozenBrush(0xFB, 0xBF, 0x24));
            }
            else
            {
                TxtDownloadsMissingHint.Text = entries.Count == 0
                    ? "Historial limpio"
                    : "Archivos verificados en disco";
                TxtDownloadsMissingHint.Foreground = Core.BrowserThemeManager.GetThemeBrush(this, "PanelTextMuted", CreateFrozenBrush(0x8B, 0x8B, 0x96));
            }
        }

        if (BtnRemoveMissingDownloads != null)
        {
            BtnRemoveMissingDownloads.IsEnabled = missingCount > 0;
            BtnRemoveMissingDownloads.Content = missingCount > 0
                ? $"🧹 Quitar eliminados ({missingCount})"
                : "🧹 Quitar eliminados";
        }

        if (BtnClearDownloadsHistory != null)
        {
            BtnClearDownloadsHistory.IsEnabled = finishedCount > 0;
        }

        if (entries.Count == 0)
        {
            ScrollDownloadsHistory.Visibility = Visibility.Collapsed;
            TxtDownloadsEmptyState.Visibility = Visibility.Visible;
        }
        else
        {
            TxtDownloadsEmptyState.Visibility = Visibility.Collapsed;
            ScrollDownloadsHistory.Visibility = Visibility.Visible;
        }
    }

    internal void RevealFileInExplorer(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        try
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                string? dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = dir,
                        UseShellExecute = true
                    });
                }
                else
                {
                    ShowToast("⚠️ El archivo o la carpeta ya no existen.");
                }
            }
        }
        catch { }
    }

    private void BtnOpenDownloadsWindow_Click(object sender, RoutedEventArgs e)
    {
        if (PopupDownloads != null) PopupDownloads.IsOpen = false;
        OpenDownloadsWindow();
    }

    internal void OpenDownloadsWindow()
    {
        if (IsLocked) return;
        if (_isGuestSession)
        {
            _ = ExecuteWithOwnerUnlockAsync(
                "Desbloquea con tu PIN para ver el Historial de Descargas",
                owner =>
                {
                    owner.OpenDownloadsWindow();
                    return Task.CompletedTask;
                });
            return;
        }

        try
        {
            var existing = Application.Current?.Windows.OfType<UI.Views.DownloadsWindow>().FirstOrDefault();
            if (existing != null)
            {
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            var win = new UI.Views.DownloadsWindow { Owner = this };
            win.UrlRequested += url => _ = AddNewTabAsync(url);
            win.Show();
        }
        catch { }
    }

    private void BtnOpenDownloadOrigin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadEntry entry } && entry.HasSourceUrl)
        {
            if (PopupDownloads != null) PopupDownloads.IsOpen = false;
            _ = AddNewTabAsync(entry.Url);
        }
    }

    private void BtnOpenDownloadsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = SettingsManager.GetEffectiveDownloadDirectory();
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void BtnRemoveMissingDownloads_Click(object sender, RoutedEventArgs e)
    {
        int removed = DownloadManager.RemoveMissingCompletedEntries();
        RefreshDownloadsPopupUI();
        ShowToast(removed > 0
            ? $"Se quitaron {removed} {(removed == 1 ? "registro sin archivo" : "registros sin archivo")} del historial."
            : "No hay descargas eliminadas o movidas por quitar.");
    }

    private void BtnClearDownloadsHistory_Click(object sender, RoutedEventArgs e)
    {
        int cleared = DownloadManager.ClearFinishedHistory();
        RefreshDownloadsPopupUI();
        ShowToast(cleared > 0
            ? "Historial de descargas finalizadas limpiado (tus archivos en disco se conservan)."
            : "No hay registros finalizados por limpiar.");
    }

    private void BtnOpenDownloadedFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DownloadEntry entry && !string.IsNullOrWhiteSpace(entry.FilePath))
        {
            if (!File.Exists(entry.FilePath))
            {
                ShowToast("⚠️ El archivo ya no se encuentra en esa ubicación.");
                return;
            }
            try
            {
                PopupDownloads.IsOpen = false;
                Process.Start(new ProcessStartInfo
                {
                    FileName = entry.FilePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ShowToast($"⚠️ No se pudo abrir el archivo: {ex.Message}");
            }
        }
    }

    private void BtnShowDownloadedFileInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DownloadEntry entry && !string.IsNullOrWhiteSpace(entry.FilePath))
        {
            if (PopupDownloads != null) PopupDownloads.IsOpen = false;
            RevealFileInExplorer(entry.FilePath);
        }
    }

    private void BtnPauseDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DownloadEntry entry)
            entry.PauseAction?.Invoke();
    }

    private void BtnResumeDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DownloadEntry entry)
            entry.ResumeAction?.Invoke();
    }

    private void BtnCancelDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DownloadEntry entry)
            entry.CancelAction?.Invoke();
    }

    private void BtnRetryDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DownloadEntry entry)
        {
            if (PopupDownloads != null) PopupDownloads.IsOpen = false;
            entry.RetryAction?.Invoke();
        }
    }

    private void BtnRemoveDownloadEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DownloadEntry entry)
        {
            if (entry.IsActive)
                entry.CancelAction?.Invoke();
            DownloadManager.DeleteEntry(entry.Id);
            RefreshDownloadsPopupUI();
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // AUTO-ACTUALIZADOR CONECTADO A GITHUB RELEASES (JuniorJhair/Lex-Junior)
    // ─────────────────────────────────────────────────────────────────────
    private void BtnUpdateAvailable_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloadingBrowserUpdate || IsLocked) return;
        var update = UpdateManager.AvailableUpdate;
        if (update == null) return;

        try
        {
            var dlg = new UI.Views.UpdatePromptDialog(
                update,
                pct =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        _isDownloadingBrowserUpdate = pct > 0 && pct < 100;
                        if (TxtUpdateAvailableLabel != null)
                        {
                            TxtUpdateAvailableLabel.Text = $"Descargando {pct}%";
                        }
                    });
                })
            {
                Owner = this
            };

            dlg.ShowDialog();
        }
        finally
        {
            _isDownloadingBrowserUpdate = false;
            BtnUpdateAvailable.IsEnabled = true;
            TxtUpdateAvailableLabel.Text = $"Actualizar ({update.VersionTag})";
        }
    }
}

