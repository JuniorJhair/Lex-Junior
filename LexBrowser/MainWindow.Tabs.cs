using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using System.Windows.Threading;
using LexBrowser.Core;
using LexBrowser.Core.AdBlock;
using LexBrowser.Core.AdBlock.ShieldCore;
using LexBrowser.Core.Engine;
using LexBrowser.Core.Interop;
using LexBrowser.Core.Notifications;
using LexBrowser.Core.Pdf;
using LexBrowser.Core.Tv;
using LexBrowser.UI.Models;
using LexBrowser.UI.Views;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LexBrowser;

public partial class MainWindow
{
    private static readonly byte[] EmptyResponseBytes = Array.Empty<byte>();
    private bool _fullScreenChromeActive = false;
    private readonly Dictionary<BrowserTab, double> _preFullScreenZoomByTab = new();
    private readonly List<BrowserTab> _tabActivationHistory = new();
    private DispatcherTimer? _suspensionTimer;
    private bool _isSuspensionTickRunning;
    private bool _isWindowClosing;

    private TabSuspensionCandidate BuildSuspensionCandidate(BrowserTab tab)
    {
        var core = tab.WebView?.CoreWebView2;
        bool isPlayingAudio = false;
        bool isFullScreen = false;
        bool alreadySuspended = tab.IsSuspendedByLex;
        if (core != null && !tab.IsDisposed)
        {
            try { isPlayingAudio = core.IsDocumentPlayingAudio; } catch { }
            try { isFullScreen = core.ContainsFullScreenElement; } catch { }
            try { alreadySuspended = alreadySuspended || core.IsSuspended; } catch { }
        }

        string? origin = NotificationPermissionManager.NormalizeOrigin(tab.Url ?? tab.CurrentUri?.AbsoluteUri);
        bool hasNotificationPermission = false;
        if (!string.IsNullOrEmpty(origin))
        {
            var notifMode = NotificationPermissionManager.GetSiteMode(origin, tab.IsIncognito);
            hasNotificationPermission = notifMode is SiteNotificationMode.Allow
                or SiteNotificationMode.Silent
                or SiteNotificationMode.Digest;
        }

        bool isFloatingTarget = _pipWindow?.IsVisible == true && _pipWindow.TargetTab == tab;
        bool isPipSource = _nativePipSourceTab == tab;

        return new TabSuspensionCandidate(
            IsActive: _activeTab == tab || tab.IsSelected,
            IsPinned: tab.IsPinned,
            IsNewTab: tab.IsNewTab,
            IsLazyLoaded: tab.IsLazyLoaded,
            IsLoading: tab.IsLoading,
            IsDisposed: tab.IsDisposed,
            IsPlayingAudio: isPlayingAudio,
            HasActiveMedia: tab.HasActiveMedia || tab.MediaIsPlaying,
            IsPipSource: isPipSource,
            IsFloatingTarget: isFloatingTarget,
            IsSnifferActive: tab.IsMediaSnifferActive,
            IsFullScreen: isFullScreen,
            HasNotificationPermission: hasNotificationPermission,
            HasCaptureDevicePermission: tab.HasCaptureDevicePermission,
            AlreadySuspended: alreadySuspended,
            LastDeactivatedUtc: tab.LastDeactivatedUtc,
            NextAttemptUtc: tab.NextSuspendAttemptUtc,
            HasActiveDownload: HasRetainedDownloadForCore(core));
    }

    private void RescheduleSuspensionTimer()
    {
        if (_isWindowClosing)
        {
            _suspensionTimer?.Stop();
            return;
        }

        int idleMinutes = SettingsManager.Current.TabSuspensionMinutes;
        if (idleMinutes <= 0 || Tabs.Count == 0)
        {
            _suspensionTimer?.Stop();
            return;
        }

        bool suspendPinned = SettingsManager.Current.SuspendPinnedTabs;
        DateTime nowUtc = DateTime.UtcNow;
        DateTime? minEligible = null;

        for (int i = 0; i < Tabs.Count; i++)
        {
            var candidate = BuildSuspensionCandidate(Tabs[i]);
            DateTime? eligible = TabSuspensionPolicy.NextEligibleUtc(in candidate, idleMinutes, suspendPinned, nowUtc);
            if (eligible.HasValue && (!minEligible.HasValue || eligible.Value < minEligible.Value))
            {
                minEligible = eligible.Value;
            }
        }

        if (!minEligible.HasValue)
        {
            _suspensionTimer?.Stop();
            return;
        }

        TimeSpan delay = minEligible.Value - nowUtc;
        if (delay < TimeSpan.FromSeconds(30))
        {
            delay = TimeSpan.FromSeconds(30);
        }

        if (_suspensionTimer == null)
        {
            _suspensionTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _suspensionTimer.Tick += SuspensionTimer_Tick;
        }
        else
        {
            _suspensionTimer.Stop();
        }

        _suspensionTimer.Interval = delay;
        _suspensionTimer.Start();
    }

    private async void SuspensionTimer_Tick(object? sender, EventArgs e)
    {
        _suspensionTimer?.Stop();
        if (_isWindowClosing || _isSuspensionTickRunning) return;
        _isSuspensionTickRunning = true;

        try
        {
            int idleMinutes = SettingsManager.Current.TabSuspensionMinutes;
            if (idleMinutes <= 0) return;

            bool suspendPinned = SettingsManager.Current.SuspendPinnedTabs;
            var snapshot = Tabs.ToList();

            foreach (var tab in snapshot)
            {
                if (_isWindowClosing) break;
                var candidate = BuildSuspensionCandidate(tab);
                if (TabSuspensionPolicy.CanSuspend(in candidate, idleMinutes, suspendPinned, DateTime.UtcNow))
                {
                    await TrySuspendTabAsync(tab);
                }
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("SuspensionTimer_Tick", ex);
        }
        finally
        {
            _isSuspensionTickRunning = false;
            if (!_isWindowClosing)
            {
                RescheduleSuspensionTimer();
            }
        }
    }

    private async Task TrySuspendTabAsync(BrowserTab tab)
    {
        var webView = tab.WebView;
        var core = webView?.CoreWebView2;
        if (core == null || tab.IsDisposed) return;

        CoreWebView2Controller? controller = null;
        bool forcedHidden = false;
        try
        {
            // WebView2 requiere IsVisible == false para suspender; aseguramos el controlador si sigue visible.
            controller = GetController(webView);
            if (controller != null && controller.IsVisible)
            {
                controller.IsVisible = false;
                forcedHidden = true;
            }

            bool ok = await core.TrySuspendAsync();
            if (!ok)
            {
                if (forcedHidden && controller != null && !tab.IsDisposed &&
                    (_activeTab == tab || webView!.Visibility == Visibility.Visible))
                {
                    controller.IsVisible = true;
                }
                tab.NextSuspendAttemptUtc = DateTime.UtcNow.AddMinutes(5);
                return;
            }

            tab.IsSuspendedByLex = true;
            // Carrera: el usuario pudo seleccionar la pestaña mientras se suspendía
            if (_activeTab == tab || tab.IsDisposed)
            {
                ResumeTab(tab);
            }
            else
            {
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            }
        }
        catch (Exception ex)
        {
            if (forcedHidden && controller != null && !tab.IsDisposed &&
                (_activeTab == tab || webView!.Visibility == Visibility.Visible))
            {
                try { controller.IsVisible = true; } catch { }
            }
            tab.NextSuspendAttemptUtc = DateTime.UtcNow.AddMinutes(10);
            ShieldLogger.LogForTab(tab, "TAB_SUSPEND_ERROR", tab.CurrentUri?.Host ?? "unknown", "", "Suspend", ex.Message);
        }
    }

    private void ResumeTab(BrowserTab tab)
    {
        bool shouldResume = tab.IsSuspendedByLex;
        var core = tab.WebView?.CoreWebView2;
        if (!shouldResume && core != null && !tab.IsDisposed)
        {
            try { shouldResume = core.IsSuspended; } catch { }
        }
        if (!shouldResume) return;

        tab.IsSuspendedByLex = false;
        try
        {
            if (core != null && core.IsSuspended)
            {
                core.Resume();
            }

            if (tab.WebView != null && tab.WebView.Visibility == Visibility.Visible)
            {
                var controller = GetController(tab.WebView);
                if (controller != null && !controller.IsVisible)
                {
                    controller.IsVisible = true;
                }
            }
        }
        catch (Exception ex)
        {
            ShieldLogger.LogForTab(tab, "TAB_RESUME_ERROR", tab.CurrentUri?.Host ?? "unknown", "", "Resume", ex.Message);
        }
    }

    private bool _isBrowserF11FullScreen = false;
    private readonly FullScreenWindowCoordinator _fullScreenCoordinator = new();
    private FullScreenExitHoverController? _fullScreenExitHoverController;

    private FullScreenExitHoverController GetFullScreenExitHoverController()
        => _fullScreenExitHoverController ??= new FullScreenExitHoverController(
            this,
            () => RootWindowGrid,
            () => PopupFullScreenExit,
            () => FullScreenExitCard,
            () => _fullScreenChromeActive,
            () => _isWindowClosing);

    internal static bool IsYouTubeHost(string? host)
        => ShieldIsolation.IsYouTubeHost(host);

    internal static bool IsYouTubeTab(BrowserTab? tab)
    {
        if (tab == null || tab.IsDisposed) return false;
        Uri? uri = tab.CurrentUri;
        if (uri == null && !string.IsNullOrWhiteSpace(tab.Url))
        {
            Uri.TryCreate(tab.Url, UriKind.Absolute, out uri);
        }
        return uri != null && IsYouTubeHost(uri.Host);
    }

    internal static bool IsTabInDomFullScreen(BrowserTab? tab)
    {
        if (tab == null || tab.IsDisposed) return false;
        try
        {
            return tab.WebView?.CoreWebView2?.ContainsFullScreenElement == true;
        }
        catch
        {
            return false;
        }
    }

    private void RequestExitTabDomFullScreen(BrowserTab? tab)
    {
        if (tab == null || tab.IsDisposed) return;
        var core = tab.WebView?.CoreWebView2;
        if (core == null) return;
        try
        {
            if (!core.ContainsFullScreenElement) return;
            _ = core.ExecuteScriptAsync(
                "try{if(document.fullscreenElement)document.exitFullscreen();else if(document.webkitFullscreenElement)document.webkitExitFullscreen();}catch{}");
        }
        catch { }
    }

    internal bool ShouldFullScreenChromeBeActive()
        => _isBrowserF11FullScreen || IsTabInDomFullScreen(_activeTab);

    private void UpdateFullScreenChromeState()
        => ApplyFullScreenChrome(ShouldFullScreenChromeBeActive());

    private void SchedulePostFullScreenExitChromeVerify()
    {
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(180);
            if (_isWindowClosing) return;
            UpdateFullScreenChromeState();
            if (_activeTab?.WebView != null && !_activeTab.IsDisposed)
            {
                try
                {
                    GetController(_activeTab.WebView)?.NotifyParentWindowPositionChanged();
                }
                catch { }
            }
        }, DispatcherPriority.Background);
    }

    internal void ExitAllFullScreen()
    {
        _isBrowserF11FullScreen = false;
        HideFullScreenExitPopupImmediate();
        if (IsTabInDomFullScreen(_activeTab))
        {
            RequestExitTabDomFullScreen(_activeTab);
        }
        UpdateFullScreenChromeState();
        SchedulePostFullScreenExitChromeVerify();
    }

    private void BtnExitFullScreen_Click(object sender, RoutedEventArgs e)
        => ExitAllFullScreen();

    private void SyncFullScreenExitHoverMonitor()
        => GetFullScreenExitHoverController().Sync();

    internal void HideFullScreenExitPopupImmediate()
        => _fullScreenExitHoverController?.HideImmediate();

    internal void ToggleBrowserFullScreen()
    {
        CloseOpenToolbarPopups();
        bool domFullScreen = IsTabInDomFullScreen(_activeTab);

        if (_isBrowserF11FullScreen)
        {
            // F11 siempre debe poder salir de pantalla completa sin quedar atrapado
            _isBrowserF11FullScreen = false;
            if (domFullScreen)
            {
                RequestExitTabDomFullScreen(_activeTab);
            }
            UpdateFullScreenChromeState();
            SchedulePostFullScreenExitChromeVerify();
            return;
        }

        if (domFullScreen)
        {
            // En sitios como YouTube: si el reproductor estaba en fullscreen DOM y el usuario pulsa F11,
            // salir limpiamente del fullscreen del video sin invertir ni trabar el estado F11 global.
            _isBrowserF11FullScreen = false;
            RequestExitTabDomFullScreen(_activeTab);
            UpdateFullScreenChromeState();
            SchedulePostFullScreenExitChromeVerify();
            return;
        }

        _isBrowserF11FullScreen = true;
        UpdateFullScreenChromeState();
    }

    private void RestoreTabZoomAfterDomFullScreenExit(BrowserTab tab)
    {
        if (tab == null || tab.IsDisposed || tab.WebView == null) return;
        if (!_preFullScreenZoomByTab.Remove(tab, out double preZoom)) return;
        try { tab.WebView.ZoomFactor = preZoom; } catch { }
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(150);
            var core = tab.WebView?.CoreWebView2;
            if (!tab.IsDisposed && tab.WebView != null && core != null && !core.ContainsFullScreenElement)
            {
                try
                {
                    if (Math.Abs(tab.WebView.ZoomFactor - preZoom) > 0.01)
                        tab.WebView.ZoomFactor = preZoom;
                    GetController(tab.WebView)?.NotifyParentWindowPositionChanged();
                    UpdateZoomIndicatorUI(showFloating: false);
                }
                catch { }
            }
        });
    }

    private void ApplyFullScreenChrome(bool enter)
    {
        if (_isWindowClosing) return;

        if (enter == _fullScreenChromeActive)
        {
            SyncFullScreenExitHoverMonitor();
            return;
        }

        _fullScreenChromeActive = enter;

        var targetTab = _activeTab;

        if (enter)
        {
            CloseOpenToolbarPopups();
            CloseSnapLayoutsPopupImmediate();

            if (targetTab?.WebView != null && !_preFullScreenZoomByTab.ContainsKey(targetTab))
            {
                try { _preFullScreenZoomByTab[targetTab] = targetTab.WebView.ZoomFactor; }
                catch { _preFullScreenZoomByTab[targetTab] = 1.0; }
            }

            _isApplyingNormalBounds = true;
            try
            {
                _fullScreenCoordinator.EnterFullScreen(this, () =>
                {
                    // Colapsar barras superiores completamente antes de limpiar estilos nativos y región HRGN
                    RowHeader.Height = new GridLength(0);
                    RowNavBar.Height = new GridLength(0);
                    RowBookmarksBar.Height = new GridLength(0);
                    RowBookmarksGrid.Visibility = Visibility.Collapsed;
                    RowInfoBar.Height = new GridLength(0);
                    RowProgressBar.Height = new GridLength(0);

                    UpdateWindowMargin();
                });
            }
            finally
            {
                _isApplyingNormalBounds = false;
            }

            SyncFullScreenExitHoverMonitor();

            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!_isWindowClosing && _fullScreenChromeActive)
                {
                    ReassertFullScreenTaskbarLayering();
                }
            }, DispatcherPriority.Loaded);
        }
        else
        {
            SyncFullScreenExitHoverMonitor();

            _isApplyingNormalBounds = true;
            try
            {
                _fullScreenCoordinator.ExitFullScreen(
                    this,
                    restoreChromeAndRows: () =>
                    {
                        // Restaurar barras del navegador (Auditoría E7: mantener barra en modo invitado)
                        RowHeader.Height = new GridLength(42);
                        RowNavBar.Height = new GridLength(50);
                        bool showBar = SettingsManager.Current.ShowBookmarksBar || _isGuestSession;
                        RowBookmarksBar.Height = _isGuestSession ? GridLength.Auto : (showBar ? new GridLength(34) : new GridLength(0));
                        RowBookmarksGrid.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
                        RowInfoBar.Height = GridLength.Auto;
                        RowProgressBar.Height = new GridLength(2);

                        if (AppWindowChrome != null)
                        {
                            AppWindowChrome.CaptionHeight = 42;
                        }
                    },
                    applyFinalMargins: () =>
                    {
                        _savedWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
                        UpdateWindowMargin();
                    });
            }
            finally
            {
                _isApplyingNormalBounds = false;
            }
        }

        if (targetTab != null && !targetTab.IsDisposed && targetTab.WebView != null)
        {
            bool hasPreZoom = false;
            double preFullScreenZoom = 1.0;
            bool isStillFs = IsTabInDomFullScreen(targetTab);
            if (!enter && !isStillFs && _preFullScreenZoomByTab.Remove(targetTab, out preFullScreenZoom))
            {
                hasPreZoom = true;
            }

            try
            {
                if (hasPreZoom)
                {
                    targetTab.WebView.ZoomFactor = preFullScreenZoom;
                }
                var ctrl = GetController(targetTab.WebView);
                if (ctrl != null)
                {
                    if (!ctrl.IsVisible && targetTab == _activeTab) ctrl.IsVisible = true;
                    ctrl.NotifyParentWindowPositionChanged();
                }
                if (!enter) UpdateZoomIndicatorUI(showFloating: false);
            }
            catch { }

            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!_isWindowClosing && !targetTab.IsDisposed && targetTab.WebView != null && _activeTab == targetTab)
                {
                    try
                    {
                        var core = targetTab.WebView.CoreWebView2;
                        if (hasPreZoom && core != null && !core.ContainsFullScreenElement &&
                            Math.Abs(targetTab.WebView.ZoomFactor - preFullScreenZoom) > 0.01)
                        {
                            targetTab.WebView.ZoomFactor = preFullScreenZoom;
                        }
                        var ctrl = GetController(targetTab.WebView);
                        if (ctrl != null)
                        {
                            if (!ctrl.IsVisible) ctrl.IsVisible = true;
                            ctrl.NotifyParentWindowPositionChanged();
                        }
                        targetTab.WebView.InvalidateVisual();
                        if (!enter)
                        {
                            UpdateWindowMargin();
                            UpdateZoomIndicatorUI(showFloating: false);
                        }
                    }
                    catch { }
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private void ReassertFullScreenTaskbarLayering()
    {
        if (_isWindowClosing || !_fullScreenChromeActive) return;

        _isApplyingNormalBounds = true;
        try
        {
            _fullScreenCoordinator.Reassert(this);
        }
        finally
        {
            _isApplyingNormalBounds = false;
        }
    }

    internal static bool ShouldOpenNewWindowAsPopup(bool hasPopupSize, bool isOAuthUrl, string? url, bool hasChromelessFeatures)
    {
        if (hasPopupSize || isOAuthUrl)
            return true;

        if (hasChromelessFeatures &&
            (string.IsNullOrWhiteSpace(url) ||
             string.Equals(url.Trim(), "about:blank", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    internal static bool ShouldTriggerAutoPiPOnTabSwitch(bool enableAutoVideoPip, BrowserTab? previousTab, BrowserTab? targetTab)
    {
        if (!enableAutoVideoPip ||
            previousTab == null ||
            targetTab == null ||
            ReferenceEquals(previousTab, targetTab) ||
            previousTab.IsDisposed ||
            targetTab.IsDisposed)
        {
            return false;
        }

        if (!targetTab.IsNewTab &&
            (string.IsNullOrWhiteSpace(targetTab.Url) ||
             string.Equals(targetTab.Url.Trim(), "about:blank", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    private static bool IsSafeHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    internal static bool IsSameTopDocumentOrigin(string? messageSourceUrl, Uri? tabCurrentUri)
    {
        if (string.IsNullOrWhiteSpace(messageSourceUrl) || tabCurrentUri == null)
            return false;

        if (!Uri.TryCreate(messageSourceUrl.Trim(), UriKind.Absolute, out var msgUri))
            return false;

        if ((msgUri.Scheme != Uri.UriSchemeHttp && msgUri.Scheme != Uri.UriSchemeHttps) ||
            (tabCurrentUri.Scheme != Uri.UriSchemeHttp && tabCurrentUri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        return string.Equals(msgUri.Scheme, tabCurrentUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(msgUri.Host, tabCurrentUri.Host, StringComparison.OrdinalIgnoreCase) &&
               msgUri.Port == tabCurrentUri.Port;
    }

    internal static bool IsSecureOriginForPasswordMessage(string? messageSourceUrl, Uri? tabCurrentUri)
    {
        if (!IsSameTopDocumentOrigin(messageSourceUrl, tabCurrentUri))
            return false;

        if (!Uri.TryCreate(messageSourceUrl!.Trim(), UriKind.Absolute, out var msgUri))
            return false;

        bool isLocal = msgUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                       msgUri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase);

        return msgUri.Scheme == Uri.UriSchemeHttps || isLocal;
    }

    private static bool IsSafeRuntimeMessageSource(string? messageSourceUrl)
    {
        if (string.IsNullOrWhiteSpace(messageSourceUrl))
            return false;

        if (!Uri.TryCreate(messageSourceUrl.Trim(), UriKind.Absolute, out var uri))
            return false;

        return uri.Scheme == Uri.UriSchemeHttps ||
               uri.Scheme == Uri.UriSchemeHttp ||
               uri.Scheme == Uri.UriSchemeFile;
    }

    internal static bool IsAuthorizedRuntimeWebMessage(
        JsonElement root,
        string? expectedRuntimeToken,
        string? expectedShieldToken = null,
        string? messageSource = null,
        bool requireHttpOrFileSource = true)
    {
        if (requireHttpOrFileSource && !IsSafeRuntimeMessageSource(messageSource))
            return false;

        if (!root.TryGetProperty("token", out var tokenProp) || tokenProp.ValueKind != JsonValueKind.String)
            return false;

        string? msgToken = tokenProp.GetString();
        if (string.IsNullOrEmpty(msgToken))
            return false;

        if (!string.IsNullOrEmpty(expectedRuntimeToken) &&
            string.Equals(msgToken, expectedRuntimeToken, StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(expectedShieldToken) &&
            string.Equals(msgToken, expectedShieldToken, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static double TryGetFiniteDouble(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return 0;

        return prop.TryGetDouble(out double value) && double.IsFinite(value) ? value : 0;
    }

    internal static bool TryParseMediaState(
        JsonElement root,
        out bool isPlaying,
        out string title,
        out double currentTime,
        out double duration)
    {
        isPlaying = false;
        title = string.Empty;
        currentTime = 0;
        duration = 0;

        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return false;

        isPlaying = data.TryGetProperty("isPlaying", out var ipProp) && ipProp.ValueKind == JsonValueKind.True;
        title = data.TryGetProperty("title", out var tProp) && tProp.ValueKind == JsonValueKind.String
            ? (tProp.GetString() ?? string.Empty)
            : string.Empty;
        currentTime = TryGetFiniteDouble(data, "currentTime");
        duration = TryGetFiniteDouble(data, "duration");
        return true;
    }

    internal static bool ShouldAcceptPasswordSubmittedMessage(
        string? messageSourceUrl,
        Uri? uriAtMessageTime,
        Uri? liveTabUri,
        BrowserTab? tab = null)
    {
        if (string.IsNullOrWhiteSpace(messageSourceUrl) ||
            !Uri.TryCreate(messageSourceUrl.Trim(), UriKind.Absolute, out var srcUri))
        {
            return false;
        }

        bool isLocal = srcUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                       srcUri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase);
        if (srcUri.Scheme != Uri.UriSchemeHttps && !isLocal)
            return false;

        if (IsSecureOriginForPasswordMessage(messageSourceUrl, uriAtMessageTime) ||
            IsSecureOriginForPasswordMessage(messageSourceUrl, liveTabUri))
        {
            return true;
        }

        if (tab != null &&
            (IsSecureOriginForPasswordMessage(messageSourceUrl, tab.PendingMainNavigationUri) ||
             tab.HasRecentTopNavigationOrigin(srcUri, TimeSpan.FromSeconds(10))))
        {
            return true;
        }

        return false;
    }

    // Pinceles estáticos congelados para evitar asignaciones repetidas (Auditoría L3)
    private static readonly SolidColorBrush s_bookmarkDefaultBorderBrush = CreateFrozenBrush(0x2E, 0x2E, 0x3A);
    private static readonly SolidColorBrush s_bookmarkDefaultBgBrush = CreateFrozenBrush(0x18, 0x18, 0x22);
    private static readonly SolidColorBrush s_bookmarkActiveBgBrush = CreateFrozenBrush(0x22, 0x22, 0x38);
    private static readonly SolidColorBrush s_bookmarkMutedIconBrush = CreateFrozenBrush(0x8B, 0x8B, 0x96);
    private static readonly SolidColorBrush s_bookmarkNormalIconBrush = CreateFrozenBrush(0xA1, 0xA1, 0xAA);
    private static readonly SolidColorBrush s_translateActiveBgBrush = CreateFrozenBrush(0x1E, 0x3A, 0x8A);
    private static readonly SolidColorBrush s_translateDefaultBgBrush = CreateFrozenBrush(0x1E, 0x29, 0x3B);
    private static readonly SolidColorBrush s_dragTabBorderBrush = CreateFrozenBrush(0x81, 0x8C, 0xF8);

    public record TranslateLanguageItem(string Code, string Name);

    public void AttachExistingTab(BrowserTab tab, int? insertIndex = null)
    {
        if (tab == null || tab.IsDisposed) return;

        tab.OwnerWindow = this;

        if (!Tabs.Contains(tab))
        {
            if (insertIndex.HasValue && insertIndex.Value >= 0 && insertIndex.Value <= Tabs.Count)
                Tabs.Insert(insertIndex.Value, tab);
            else
                Tabs.Add(tab);
        }

        ResumeTab(tab);
        ReinsertWebViewToContainer(tab);
        SelectTab(tab, force: true);
    }

    // ─────────────────────────────────────────────────────────────────────
    // REINSERTAR EL WEBVIEW AL CONTENEDOR PRINCIPAL
    // ─────────────────────────────────────────────────────────────────────
    private void ReinsertWebViewToContainer(BrowserTab tab)
    {
        if (tab?.WebView == null || tab.IsDisposed) return;
        var webView = tab.WebView;

        if (webView.Parent is Panel oldParent && oldParent != BrowserContainer)
        {
            oldParent.Children.Remove(webView);
        }

        if (!BrowserContainer.Children.Contains(webView))
        {
            BrowserContainer.Children.Add(webView);
        }

        webView.Visibility = (_activeTab == tab) ? Visibility.Visible : Visibility.Collapsed;
        if (_activeTab == tab || tab.IsSelected)
        {
            ResumeTab(tab);
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // CREAR NUEVA PESTAÑA (Al costado de la activa o en índice indicado)
    // ─────────────────────────────────────────────────────────────────────
    private async Task<BrowserTab?> AddNewTabAsync(string? initialUrl = null, bool isIncognito = false, int? insertIndex = null, bool skipInitialNavigate = false, bool bypassLockCheck = false, bool deferWebViewInit = false)
    {
        if (!bypassLockCheck && IsBrowserLockOverlayActive())
        {
            return _activeTab;
        }
        if (_isGuestSession)
        {
            isIncognito = true;
        }

        var webView = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        bool isNewTabDefault = string.IsNullOrWhiteSpace(initialUrl) && !skipInitialNavigate;
        bool shouldDeferInit = deferWebViewInit && !isNewTabDefault && !string.IsNullOrWhiteSpace(initialUrl);
        string tabDefaultTitle = _isGuestSession ? "Modo Invitado" : (isIncognito ? "Incógnito" : "Nueva pestaña");

        var tab = new BrowserTab(webView)
        {
            Url = isNewTabDefault ? "" : (initialUrl ?? ""),
            Title = isNewTabDefault ? tabDefaultTitle : (shouldDeferInit ? initialUrl! : "Cargando..."),
            IsIncognito = isIncognito,
            IsGuest = _isGuestSession,
            IsNewTab = isNewTabDefault,
            IsLazyLoaded = shouldDeferInit,
            OwnerWindow = this
        };

        int resolvedIndex = insertIndex ?? (_activeTab != null ? Tabs.IndexOf(_activeTab) + 1 : Tabs.Count);
        if (resolvedIndex >= 0 && resolvedIndex <= Tabs.Count)
        {
            Tabs.Insert(resolvedIndex, tab);
        }
        else
        {
            Tabs.Add(tab);
        }

        if (!BrowserContainer.Children.Contains(webView))
        {
            webView.Visibility = Visibility.Collapsed;
            BrowserContainer.Children.Add(webView);
        }

        if (shouldDeferInit)
        {
            return tab;
        }

        tab.IsLazyInitInProgress = true;
        try
        {
            SelectTab(tab);

            if (isNewTabDefault)
            {
                _isUpdatingOmniboxTextProgrammatically = true;
                TxtUrl.Text = "";
                _isUpdatingOmniboxTextProgrammatically = false;
                TxtUrl.Focus();
                Keyboard.Focus(TxtUrl);
                TxtUrl.CaretIndex = 0;
            }

            await InitializeTabCoreWebViewAsync(
                tab,
                navigateTargetUrl: isNewTabDefault ? null : (skipInitialNavigate ? null : initialUrl),
                navigateToNewTabPage: !skipInitialNavigate && isNewTabDefault);
        }
        finally
        {
            tab.IsLazyInitInProgress = false;
        }

        return tab;
    }

    private async Task InitializeTabCoreWebViewAsync(
        BrowserTab tab,
        string? navigateTargetUrl,
        bool navigateToNewTabPage)
    {
        if (tab == null || tab.IsDisposed || tab.WebView == null) return;
        await tab.CoreInitSemaphore.WaitAsync();
        try
        {
            if (tab.IsDisposed || tab.WebView == null) return;

            if (tab.WebView.CoreWebView2 == null)
            {
                var env = await BrowserEngine.GetEnvironmentAsync();
                if (tab.IsDisposed || tab.WebView == null) return;

                if (tab.IsIncognito)
                {
                    var controllerOptions = env.CreateCoreWebView2ControllerOptions();
                    controllerOptions.IsInPrivateModeEnabled = true;
                    await tab.WebView.EnsureCoreWebView2Async(env, controllerOptions);
                }
                else
                {
                    await tab.WebView.EnsureCoreWebView2Async(env);
                }
            }

            if (tab.IsDisposed || tab.WebView == null) return;
            if (!tab.IsCoreWebViewConfigured)
            {
                await ConfigureTabWebViewAsync(tab);
            }

            if (tab.IsDisposed || tab.WebView.CoreWebView2 == null) return;
            if (navigateToNewTabPage)
            {
                try
                {
                    tab.WebView.NavigateToString(NewTabPage.GetHtml(tab.IsIncognito, isGuest: tab.IsGuest));
                }
                catch (Exception navEx)
                {
                    ShieldLogger.Log("NAVIGATE_TO_STRING_ERROR", "local", "newtab", "MainFrame", navEx.Message, tab.TabId);
                    bool isLight = string.Equals(
                        BrowserThemeManager.NormalizeTheme(SettingsManager.Current?.Theme),
                        BrowserThemeManager.Light,
                        StringComparison.OrdinalIgnoreCase);
                    string fallbackBg = isLight ? "#FFFFFF" : "#0F0F12";
                    string fallbackFg = isLight ? "#0F172A" : "#FFFFFF";
                    tab.WebView.NavigateToString($"<!DOCTYPE html><html><body style='background:{fallbackBg};color:{fallbackFg};font-family:sans-serif;padding:40px;text-align:center;'><h2>Nueva pestaña</h2></body></html>");
                }
            }
            else if (!string.IsNullOrWhiteSpace(navigateTargetUrl))
            {
                string navTarget = PdfStudioService.IsPdfTarget(navigateTargetUrl)
                    ? PdfStudioService.GetViewerUrl(navigateTargetUrl)
                    : navigateTargetUrl;
                tab.WebView.CoreWebView2.Navigate(navTarget);
            }
        }
        catch (Exception ex)
        {
            if (tab.IsDisposed) return;
            tab.Title = "Error";
            MessageBox.Show(
                $"Error al inicializar el motor de navegación:\n{ex.Message}",
                "Lex Junior", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            tab.CoreInitSemaphore.Release();
        }
    }

    private async Task EnsureDeferredTabInitializedAndNavigateAsync(BrowserTab tab)
    {
        if (tab == null || tab.IsDisposed || tab.IsLazyInitInProgress || tab.WebView == null)
            return;

        if (tab.WebView.CoreWebView2 != null)
        {
            if (!string.IsNullOrWhiteSpace(tab.Url))
            {
                tab.IsLazyLoaded = false;
                string navTarget = PdfStudioService.IsPdfTarget(tab.Url)
                    ? PdfStudioService.GetViewerUrl(tab.Url)
                    : tab.Url;
                tab.WebView.CoreWebView2.Navigate(navTarget);
            }
            return;
        }

        tab.IsLazyInitInProgress = true;
        tab.IsLazyLoaded = false;
        try
        {
            await InitializeTabCoreWebViewAsync(
                tab,
                navigateTargetUrl: string.IsNullOrWhiteSpace(tab.Url) ? null : tab.Url,
                navigateToNewTabPage: tab.IsNewTab);
        }
        finally
        {
            tab.IsLazyInitInProgress = false;
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // CONFIGURACIÓN DE EVENTOS DEL WEBVIEW (Enrutados a tab.OwnerWindow)
    // ─────────────────────────────────────────────────────────────────────
    private async Task ConfigureTabWebViewAsync(BrowserTab tab)
    {
        var core = tab.WebView.CoreWebView2;
        if (core == null) return;

        long configureGeneration = tab.BeginConfigureGeneration();
        tab.IsCoreWebViewConfigured = false;
        tab.DetachWebViewHandlers();

        tab.ServiceWorkerWatchdog?.Dispose();
        tab.ServiceWorkerWatchdog = new ServiceWorkerTabWatchdog(
            tab,
            core,
            () => (tab.OwnerWindow ?? this).Dispatcher,
            () => (tab.OwnerWindow ?? this)._isWindowClosing);

        var controller = GetController(tab.WebView);
        try
        {
            tab.WebView.ZoomFactor = 1.0;
            if (controller != null)
            {
                controller.NotifyParentWindowPositionChanged();
                EventHandler<CoreWebView2AcceleratorKeyPressedEventArgs> onAcceleratorKeyPressed = (s, args) =>
                {
                    if (args.Handled)
                    {
                        return;
                    }

                    if (args.KeyEventKind != CoreWebView2KeyEventKind.KeyDown &&
                        args.KeyEventKind != CoreWebView2KeyEventKind.SystemKeyDown)
                    {
                        return;
                    }

                    // WebView2.Wpf ya reenvía AcceleratorKeyPressed a WPF PreviewKeyDownEvent (MainWindow / FloatingPipWindow)
                    // y copia e.Handled de vuelta a args.Handled. Evitar doble ejecución si el control sigue en un Window WPF.
                    if (tab.IsDisposed || tab.WebView == null || System.Windows.Window.GetWindow(tab.WebView) != null)
                    {
                        return;
                    }

                    var win = tab.OwnerWindow ?? this;
                    if (win.IsBrowserLockOverlayActive())
                    {
                        args.Handled = true;
                        return;
                    }

                    Key key = KeyInterop.KeyFromVirtualKey((int)args.VirtualKey);
                    if (win.HandleBrowserShortcutKey(key, Keyboard.Modifiers, core, args.PhysicalKeyStatus.WasKeyDown != 0, deferWindowMutations: true))
                    {
                        args.Handled = true;
                    }
                };
                controller.AcceleratorKeyPressed += onAcceleratorKeyPressed;
                tab.RegisterWebViewDetachHandler(() =>
                {
                    try { controller.AcceleratorKeyPressed -= onAcceleratorKeyPressed; } catch { }
                });
            }
        }
        catch { }

        try
        {
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.IsReputationCheckingRequired = SettingsManager.Current.EnableSmartScreen;
        }
        catch { }

        if (!tab.IsIncognito && !tab.IsGuest)
        {
            _ = ResetStaleCapturePermissionsOnceAsync(core);
        }

        // Zoom suave con Ctrl + Rueda del ratón cuando el cursor está sobre el WebView
        MouseWheelEventHandler onPreviewMouseWheel = (s, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (e.Delta > 0)
                {
                    (tab.OwnerWindow ?? this).ZoomIn();
                }
                else if (e.Delta < 0)
                {
                    (tab.OwnerWindow ?? this).ZoomOut();
                }
            }
        };
        tab.WebView.PreviewMouseWheel += onPreviewMouseWheel;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { tab.WebView.PreviewMouseWheel -= onPreviewMouseWheel; } catch { }
        });

        // Puente síncrono COM para scriptlets/cosmética/CSP de LexShield Core antes de RefreshTabShieldScriptsAsync
        if (tab.ShieldBridge == null)
        {
            tab.ShieldBridge = new LexShieldBridgeHostObject(
                Guid.NewGuid().ToString("N"),
                () => tab.PendingMainNavigationUri ?? tab.CurrentUri,
                () => tab.TemporaryCompatMode);
            try
            {
                core.AddHostObjectToScript("lexShield", tab.ShieldBridge);
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "LEXSHIELD_BRIDGE_REGISTER_ERROR", "Init", "", "MainFrame", $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        // Inyectar scripts de optimización, anti-anuncios, iframes, PiP y captura/autocompletado pasivo de contraseñas
        // cada uno en su propio bloque try/catch aislado para que un fallo en uno no cancele los demás.
        await RefreshTabShieldScriptsAsync(tab);

        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                PasswordManager.BuildInjectedPasswordScript(tab.RuntimeMessageToken));
        }
        catch (Exception ex)
        {
            ShieldLogger.LogForTab(tab, "SCRIPT_INJECT_ERROR", "PasswordManager", "", "Init", ex.Message);
        }

        if (!TabInitializationPolicy.ShouldApplyConfiguredHandlers(
                tab.IsDisposed,
                tab.WebView?.CoreWebView2 == core,
                configureGeneration,
                tab.CurrentConfigureGeneration))
        {
            return;
        }

        tab.IsCoreWebViewConfigured = true;

        // 1. MANEJO DE PANTALLA COMPLETA REAL DE LAPTOP (CERO FRANJAS VACÍAS Y RESTABLECIMIENTO DE ZOOM)
        EventHandler<object> onContainsFullScreenElementChanged = (s, e) =>
        {
            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing || tab.IsDisposed) return;
            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (win._isWindowClosing || tab.IsDisposed) return;
                bool enterFs = false;
                try { enterFs = core.ContainsFullScreenElement; } catch { }
                if (enterFs && tab.WebView != null && !win._preFullScreenZoomByTab.ContainsKey(tab))
                {
                    try { win._preFullScreenZoomByTab[tab] = tab.WebView.ZoomFactor; }
                    catch { win._preFullScreenZoomByTab[tab] = 1.0; }
                }

                if (win._activeTab == tab)
                {
                    win.UpdateFullScreenChromeState();
                    if (!enterFs && win._isBrowserF11FullScreen)
                    {
                        win.RestoreTabZoomAfterDomFullScreenExit(tab);
                    }
                }
                else if (!enterFs)
                {
                    win.RestoreTabZoomAfterDomFullScreenExit(tab);
                }
            });
        };
        core.ContainsFullScreenElementChanged += onContainsFullScreenElementChanged;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.ContainsFullScreenElementChanged -= onContainsFullScreenElementChanged; } catch { }
        });

        // 2. ESCUDO ANTI-POPUNDERS + CONEXIÓN NATIVA DE VENTANAS EMERGENTES OAUTH
        EventHandler<object> onWindowCloseRequested = (s, e) =>
        {
            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing || tab.IsDisposed) return;
            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (!win._isWindowClosing && !tab.IsDisposed && win.Tabs.Count > 1 && !HasActiveDownloadForCore(core))
                {
                    win.CloseTab(tab);
                }
            });
        };
        core.WindowCloseRequested += onWindowCloseRequested;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.WindowCloseRequested -= onWindowCloseRequested; } catch { }
        });

        EventHandler<CoreWebView2NewWindowRequestedEventArgs> onNewWindowRequested = (s, e) =>
        {
            var win = tab.OwnerWindow ?? this;
            string url = e.Uri ?? string.Empty;
            tab.LastNewWindowRequestedTime = DateTime.UtcNow;

            Uri? currentUri = null;
            try
            {
                if (tab.WebView?.Source != null)
                {
                    currentUri = tab.WebView.Source;
                }
            }
            catch { }

            bool isFromSubframe = false;
            Uri? frameSourceUri = null;
            try
            {
                if (e.OriginalSourceFrameInfo != null)
                {
                    isFromSubframe = e.OriginalSourceFrameInfo.FrameKind != CoreWebView2FrameKind.MainFrame;
                    if (!string.IsNullOrEmpty(e.OriginalSourceFrameInfo.Source) &&
                        Uri.TryCreate(e.OriginalSourceFrameInfo.Source, UriKind.Absolute, out var fUri))
                    {
                        frameSourceUri = fUri;
                    }
                }
            }
            catch { }

            bool isOAuthUrl = url.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase) ||
                              url.Contains("appleid.apple.com", StringComparison.OrdinalIgnoreCase) ||
                              url.Contains("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase) ||
                              url.Contains("login.live.com", StringComparison.OrdinalIgnoreCase) ||
                              url.Contains("/oauth", StringComparison.OrdinalIgnoreCase) ||
                              url.Contains("gsi/select", StringComparison.OrdinalIgnoreCase);

            string tabDesc = $"Tab:{tab.TabId} ({(currentUri != null ? currentUri.Host : "blank")})";
            var originPolicy = SitePolicy.Resolve(currentUri, tab.TemporaryCompatMode);

            if (string.IsNullOrWhiteSpace(url) || url == "about:blank")
            {
                if (originPolicy.ShieldEnabled && originPolicy.Popups && (isFromSubframe || !e.IsUserInitiated))
                {
                    ShieldLogger.LogForTab(tab, "NEW_WINDOW_CANCELLED", currentUri?.Host ?? "unknown", url, isFromSubframe ? "Subframe" : "MainFrame", "Empty/about:blank popunder", tabDesc);
                    e.Handled = true;
                    return;
                }
            }
            else if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                string destHost = uri.Host.ToLowerInvariant();
                bool isSensitiveAuthOrPay = isOAuthUrl ||
                    ShieldExemptions.IsPaymentOrAuthHost(destHost) ||
                    ShieldExemptions.IsPaymentOrAuthHost(frameSourceUri?.Host);

                if (originPolicy.ShieldEnabled && originPolicy.Popups && !isSensitiveAuthOrPay)
                {
                    bool shouldBlock = ShieldRouter.ShouldBlockPopup(
                        uri,
                        currentUri,
                        originPolicy,
                        isFromSubframe,
                        e.IsUserInitiated,
                        out string blockReason);

                    if (!shouldBlock && isFromSubframe)
                    {
                        string targetHost = destHost;
                        bool matchesMainSite = currentUri != null && PublicSuffix.IsSameRegistrableDomain(targetHost, currentUri.Host);
                        bool matchesFrameSite = frameSourceUri != null && PublicSuffix.IsSameRegistrableDomain(targetHost, frameSourceUri.Host);
                        bool fromVideoEmbed = ShieldExemptions.IsVideoEmbedUrl(frameSourceUri);

                        if (!matchesMainSite && !matchesFrameSite && !AdBlockFilter.IsTrustedDomain(targetHost) &&
                            (!e.IsUserInitiated || fromVideoEmbed))
                        {
                            shouldBlock = true;
                            blockReason = fromVideoEmbed ? "Cross-origin video embed popup hijack" : "Cross-origin subframe unauthorized popunder";
                        }
                    }
                    else if (!shouldBlock && !isFromSubframe &&
                             ShieldExemptions.IsVideoEmbedUrl(currentUri) &&
                             currentUri != null &&
                             !PublicSuffix.IsSameRegistrableDomain(destHost, currentUri.Host) &&
                             !AdBlockFilter.IsTrustedDomain(destHost))
                    {
                        shouldBlock = true;
                        blockReason = "Video embed top-frame cross-origin popup hijack";
                    }

                    if (shouldBlock)
                    {
                        ShieldLogger.LogForTab(tab, "NEW_WINDOW_CANCELLED", currentUri?.Host ?? "unknown", uri.AbsoluteUri, isFromSubframe ? "Subframe" : "MainFrame", blockReason, tabDesc);
                        e.Handled = true;
                        _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                        {
                            if (win._isWindowClosing || tab.IsDisposed) return;
                            tab.RecordShieldBlock(ShieldBlockCategory.Popup);
                            if (win._activeTab == tab)
                                win.UpdateShieldBadgeText();
                        });
                        return;
                    }
                }
            }

            bool hasPopupSize = false;
            bool hasChromelessFeatures = false;
            double? reqW = null;
            double? reqH = null;
            try
            {
                if (e.WindowFeatures != null)
                {
                    if (e.WindowFeatures.HasSize)
                    {
                        hasPopupSize = true;
                        reqW = e.WindowFeatures.Width;
                        reqH = e.WindowFeatures.Height;
                    }

                    hasChromelessFeatures = !e.WindowFeatures.ShouldDisplayToolbar ||
                                            !e.WindowFeatures.ShouldDisplayMenuBar ||
                                            !e.WindowFeatures.ShouldDisplayStatus;
                }
            }
            catch { }

            bool openAsPopup = ShouldOpenNewWindowAsPopup(hasPopupSize, isOAuthUrl, url, hasChromelessFeatures);
            ShieldLogger.LogForTab(tab, "NEW_WINDOW_ALLOWED", currentUri?.Host ?? "unknown", url, isFromSubframe ? "Subframe" : "MainFrame", isOAuthUrl ? "OAuth login window" : (openAsPopup ? "Popup window" : "User initiated new window"), tabDesc);

            var deferral = e.GetDeferral();
            _ = win.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    if (openAsPopup)
                    {
                        var popupWin = new OAuthPopupWindow(tab.IsIncognito, url, reqW, reqH)
                        {
                            Owner = win
                        };
                        popupWin.PasswordSubmittedInPopup += (subUrl, subUser, subPwd) =>
                        {
                            win.PromptSaveOrUpdatePassword(subUrl, subUser, subPwd);
                        };
                        popupWin.Show();

                        var popupCore = await popupWin.InitializePopupCoreAsync();
                        e.NewWindow = popupCore;
                        e.Handled = true;
                    }
                    else
                    {
                        var newTab = await win.AddNewTabAsync(url, isIncognito: tab.IsIncognito, skipInitialNavigate: true);
                        if (newTab?.WebView?.CoreWebView2 != null)
                        {
                            e.NewWindow = newTab.WebView.CoreWebView2;
                        }
                        e.Handled = true;
                    }
                }
                catch
                {
                    e.Handled = true;
                }
                finally
                {
                    try { deferral.Complete(); } catch { }
                }
            });
        };
        core.NewWindowRequested += onNewWindowRequested;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.NewWindowRequested -= onNewWindowRequested; } catch { }
        });

        // 3. Filtro de red (bloqueo de recursos publicitarios y rastreadores)
        // Nota: Nunca registrar CoreWebView2WebResourceContext.Websocket (rompe silenciosamente WebResourceRequested en WebView2)
        foreach (var ctx in ShieldRouter.SupportedWebResourceContexts)
        {
            try
            {
                core.AddWebResourceRequestedFilter("*", ctx, CoreWebView2WebResourceRequestSourceKinds.All);
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "WEBRESOURCE_FILTER_ERROR", "Init", "", ctx.ToString(), $"{ex.GetType().Name}: {ex.Message}");
            }
        }
        try
        {
            core.AddWebResourceRequestedFilter("https://pdf.lex.local/*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter("https://tv.lex.local/*", CoreWebView2WebResourceContext.All);
        }
        catch (Exception ex)
        {
            ShieldLogger.LogForTab(tab, "WEBRESOURCE_FILTER_ERROR", "Init", "", "LocalAll", $"{ex.GetType().Name}: {ex.Message}");
        }
        EventHandler<CoreWebView2WebResourceRequestedEventArgs> onWebResourceRequested = (s, e) =>
        {
            try
            {
                if (PdfStudioService.TryHandleWebResourceRequest(core.Environment, e, core))
                    return;
                if (TvStudioService.TryHandleWebResourceRequest(core.Environment, e))
                    return;

                if (SettingsManager.Current.EnableAdBlocker && Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri))
                {
                    string referer = string.Empty;
                    string? secFetchDest = null;
                    string? secFetchSite = null;
                    try
                    {
                        var reqHeaders = e.Request.Headers;
                        if (reqHeaders.Contains("Referer"))
                            referer = reqHeaders.GetHeader("Referer");
                        else if (reqHeaders.Contains("Origin"))
                            referer = reqHeaders.GetHeader("Origin");

                        if (reqHeaders.Contains("Sec-Fetch-Dest"))
                            secFetchDest = reqHeaders.GetHeader("Sec-Fetch-Dest");
                        if (reqHeaders.Contains("Sec-Fetch-Site"))
                            secFetchSite = reqHeaders.GetHeader("Sec-Fetch-Site");
                    }
                    catch { }

                    var (mainTabHost, originHost, policyHost, frameDesc) = ShieldRouter.ClassifyWebResourceRequest(
                        uri,
                        tab.PendingMainNavigationUri ?? tab.CurrentUri,
                        tab.Url,
                        referer,
                        secFetchDest,
                        e.ResourceContext,
                        secFetchSite,
                        tab.IsKnownSubframeHost);

                    if (frameDesc.StartsWith("SubframeDoc:", StringComparison.Ordinal))
                    {
                        tab.RecordActiveSubframeHost(originHost);
                    }

                    // Evaluar política del sitio principal de la pestaña (o del originHost si la pestaña aún no tiene host) con caché por revisión
                    var policy = tab.ResolveCachedPolicy(policyHost);
                    if (!policy.ShieldEnabled)
                        return;

                    bool isDailymotionContext = DailymotionRules.IsDailymotionContext(
                        uri, mainTabHost, tab.Url, referer, originHost);

                    if (isDailymotionContext && (originHost == "unknown" || !PublicSuffix.HostMatchesDomain(originHost, "dailymotion.com")))
                    {
                        originHost = "geo.dailymotion.com";
                    }

                    string? httpMethod = null;
                    try { httpMethod = e.Request.Method; } catch { }

                    var decision = ShieldRouter.EvaluateWebResource(
                        uri,
                        originHost,
                        policyHost,
                        mainTabHost,
                        tab.Url,
                        referer,
                        policy,
                        e.ResourceContext,
                        secFetchDest,
                        httpMethod);

                    bool isRedirectStub = decision.IsRedirectStub;
                    byte[] stubBytes = decision.RedirectBytes;
                    string stubContentType = decision.RedirectContentType;
                    bool shouldBlockNetwork = decision.ShouldBlock && !decision.IsRedirectStub;

                    if (isRedirectStub || shouldBlockNetwork)
                    {
                        string engineName = ShieldRouter.GetConfiguredEngineName();
                        string tabDesc = ShieldLogger.DiagnosticMode
                            ? $"Tab:{tab.TabId} ({(tab.CurrentUri != null ? tab.CurrentUri.Host : "blank")})"
                            : $"Tab:{tab.TabId}";

                        int statusCode = 403;
                        string statusReason = "Blocked by LexShield";
                        string contentType = "Content-Type: text/plain";
                        byte[] responseBytes = EmptyResponseBytes;

                        if (isRedirectStub)
                        {
                            statusCode = 200;
                            statusReason = "OK";
                            contentType = stubContentType;
                            responseBytes = stubBytes;

                            ShieldLogger.LogForTab(
                                tab,
                                "REQUEST_STUB_200",
                                originHost,
                                uri.AbsoluteUri,
                                frameDesc,
                                ShieldRouter.FormatNetworkDecisionLogReason(in decision, uri, frameDesc, e.ResourceContext, engineName, "AdBlockResources redirect stub (200 OK)"),
                                tabDesc);
                        }
                        else if (MediaShieldRules.WantsEmptyJson(uri))
                        {
                            statusCode = 200;
                            statusReason = "OK";
                            contentType = "Content-Type: application/json; charset=utf-8";
                            responseBytes = Encoding.UTF8.GetBytes("{}");
                            ShieldLogger.LogForTab(
                                tab,
                                "REQUEST_STUB_200",
                                originHost,
                                uri.AbsoluteUri,
                                frameDesc,
                                ShieldRouter.FormatNetworkDecisionLogReason(in decision, uri, frameDesc, e.ResourceContext, engineName, "YouTube ad JSON stub (200 OK)"),
                                tabDesc);
                        }
                        else if (MediaShieldRules.IsServiceOrStreamHost(uri.Host) ||
                                 MediaShieldRules.IsServiceHost(originHost) ||
                                 AdBlockFilter.IsGoogleDomain(originHost))
                        {
                            statusCode = 204;
                            statusReason = "No Content";
                            ShieldLogger.LogForTab(
                                tab,
                                "REQUEST_BLOCKED_204",
                                originHost,
                                uri.AbsoluteUri,
                                frameDesc,
                                ShieldRouter.FormatNetworkDecisionLogReason(in decision, uri, frameDesc, e.ResourceContext, engineName, "Google/YouTube ad or telemetry endpoint (204 No Content)"),
                                tabDesc);
                        }
                        else
                        {
                            ShieldLogger.LogForTab(
                                tab,
                                "REQUEST_BLOCKED_403",
                                originHost,
                                uri.AbsoluteUri,
                                frameDesc,
                                ShieldRouter.FormatNetworkDecisionLogReason(in decision, uri, frameDesc, e.ResourceContext, engineName, "Blocked ad domain or pattern"),
                                tabDesc);
                        }

                        string allowOrigin = "*";
                        string allowHeaders = "*";
                        bool withCredentials = false;
                        try
                        {
                            var corsHeaders = e.Request.Headers;
                            if (corsHeaders.Contains("Origin"))
                            {
                                string reqOrigin = corsHeaders.GetHeader("Origin");
                                if (Uri.TryCreate(reqOrigin, UriKind.Absolute, out var originUri) &&
                                    (originUri.Scheme == Uri.UriSchemeHttp || originUri.Scheme == Uri.UriSchemeHttps))
                                {
                                    allowOrigin = originUri.GetLeftPart(UriPartial.Authority);
                                    withCredentials = true;
                                    if (corsHeaders.Contains("Access-Control-Request-Headers"))
                                    {
                                        string reqHdrs = corsHeaders.GetHeader("Access-Control-Request-Headers");
                                        if (!string.IsNullOrWhiteSpace(reqHdrs) && reqHdrs.IndexOfAny(new[] { '\r', '\n' }) < 0)
                                            allowHeaders = reqHdrs;
                                    }
                                }
                            }
                        }
                        catch { }

                        string responseHeaders = $"{contentType}\r\nAccess-Control-Allow-Origin: {allowOrigin}\r\n" +
                            (withCredentials ? "Access-Control-Allow-Credentials: true\r\nVary: Origin\r\n" : "") +
                            $"Access-Control-Allow-Methods: GET, POST, OPTIONS, HEAD\r\nAccess-Control-Allow-Headers: {allowHeaders}";

                        e.Response = core.Environment.CreateWebResourceResponse(
                            new MemoryStream(responseBytes, 0, responseBytes.Length, writable: false, publiclyVisible: true), statusCode, statusReason, responseHeaders);

                        var category = isRedirectStub
                            ? ShieldBlockCategory.Stub
                            : (statusCode == 204 ? ShieldBlockCategory.Telemetry204 : ShieldBlockCategory.Network);

                        var win = tab.OwnerWindow ?? this;
                        _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                        {
                            if (tab.IsDisposed) return;
                            tab.RecordShieldBlock(category);
                            if (win._activeTab == tab)
                                win.UpdateShieldBadgeText();
                        });
                    }
                    else
                    {
                        // Señal C# -> JS para Dailymotion: al detectar manifiesto de video real, apagar el defuser inmediatamente
                        if (isDailymotionContext && !tab.DailymotionRealVideoSignaled &&
                            (uri.AbsoluteUri.Contains("cdndirector", StringComparison.OrdinalIgnoreCase) ||
                             uri.AbsoluteUri.Contains("manifest/video", StringComparison.OrdinalIgnoreCase) ||
                             (PublicSuffix.HostMatchesDomain(uri.Host, "dmcdn.net") && uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))))
                        {
                            tab.DailymotionRealVideoSignaled = true;
                            var win = tab.OwnerWindow ?? this;
                            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                            {
                                if (!tab.IsDisposed && tab.WebView?.CoreWebView2 != null)
                                {
                                    try { tab.WebView.CoreWebView2.PostWebMessageAsJson("{\"action\":\"dm_real_video_detected\"}"); } catch { }
                                }
                            });
                        }

                        string engineName = ShieldRouter.GetConfiguredEngineName();
                        if (ShieldRouter.TryFormatAllowedNetworkLog(
                                in decision,
                                uri,
                                policyHost,
                                tab.CurrentUri?.Host,
                                frameDesc,
                                e.ResourceContext,
                                engineName,
                                ShieldLogger.DiagnosticMode,
                                out string reasonText,
                                out bool bypassDiag))
                        {
                            string tabDesc = ShieldLogger.DiagnosticMode
                                ? $"Tab:{tab.TabId} ({(tab.CurrentUri != null ? tab.CurrentUri.Host : "blank")})"
                                : $"Tab:{tab.TabId}";
                            ShieldLogger.LogForTab(
                                tab,
                                "REQUEST_ALLOWED",
                                originHost,
                                uri.AbsoluteUri,
                                frameDesc,
                                reasonText,
                                tabDesc,
                                bypassDiagnosticFilter: bypassDiag);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "WEBRESOURCE_REQUESTED_ERROR", tab.CurrentUri?.Host ?? "unknown", e.Request?.Uri ?? "", e.ResourceContext.ToString(), $"{ex.GetType().Name}: {ex.Message}");
            }
        };
        core.WebResourceRequested += onWebResourceRequested;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.WebResourceRequested -= onWebResourceRequested; } catch { }
        });

        // 3.1 Manejo granular de permisos (Notificaciones web nativas con control por sitio)
        EventHandler<CoreWebView2PermissionRequestedEventArgs> onPermissionRequested = (s, e) =>
        {
            HandleCorePermissionRequested(tab, core, e);
        };
        core.PermissionRequested += onPermissionRequested;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.PermissionRequested -= onPermissionRequested; } catch { }
        });

        // 3.1b Despachador central de notificaciones W3C (Notification API)
        EventHandler<CoreWebView2NotificationReceivedEventArgs> onNotificationReceived = (s, e) =>
        {
            NotificationManager.HandleNotificationReceived(tab, e);
        };
        core.NotificationReceived += onNotificationReceived;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.NotificationReceived -= onNotificationReceived; } catch { }
        });

        // 3.1c Menú contextual bajo demanda para "Leer texto seleccionado" (Windows SAPI local)
        EventHandler<CoreWebView2ContextMenuRequestedEventArgs> onContextMenuRequested = (s, e) =>
        {
            if (tab.IsDisposed || !SettingsManager.Current.EnableReadAloud) return;

            bool hasSelection = e.ContextMenuTarget != null &&
                                e.ContextMenuTarget.HasSelection &&
                                !string.IsNullOrWhiteSpace(e.ContextMenuTarget.SelectionText);
            bool isSpeaking = ReadAloudService.IsSpeaking;
            if (!hasSelection && !isSpeaking) return;

            try
            {
                int insertIndex = e.MenuItems.Count;
                for (int i = 0; i < e.MenuItems.Count; i++)
                {
                    if (string.Equals(e.MenuItems[i].Name, "copy", StringComparison.OrdinalIgnoreCase))
                    {
                        insertIndex = i + 1;
                        break;
                    }
                }

                if (hasSelection)
                {
                    string selectedText = e.ContextMenuTarget!.SelectionText ?? string.Empty;
                    string ownerId = tab.TabId.ToString();
                    var readItem = core.Environment.CreateContextMenuItem(
                        "Leer texto seleccionado",
                        null,
                        CoreWebView2ContextMenuItemKind.Command);
                    readItem.CustomItemSelected += (_, _) =>
                    {
                        var win = tab.OwnerWindow ?? this;
                        _ = win.Dispatcher.InvokeAsync(async () =>
                        {
                            try
                            {
                                string lang = await TranslationService.DetectPageLanguageAsync(core);
                                ReadAloudService.Speak(selectedText, lang, ownerId);
                            }
                            catch (Exception ex)
                            {
                                ShieldLogger.Log("READ_ALOUD_TRIGGER_ERROR", "local", "", "ContextMenu", ex.Message);
                            }
                        });
                    };
                    e.MenuItems.Insert(insertIndex++, readItem);
                }

                if (isSpeaking)
                {
                    var stopItem = core.Environment.CreateContextMenuItem(
                        "Detener lectura",
                        null,
                        CoreWebView2ContextMenuItemKind.Command);
                    stopItem.CustomItemSelected += (_, _) => ReadAloudService.Stop();
                    e.MenuItems.Insert(insertIndex, stopItem);
                }
            }
            catch (Exception ex)
            {
                ShieldLogger.Log("READ_ALOUD_MENU_ERROR", "local", "", "ContextMenu", ex.Message);
            }
        };
        core.ContextMenuRequested += onContextMenuRequested;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.ContextMenuRequested -= onContextMenuRequested; } catch { }
        });

        // 3.2 Recuperación automática acotada si el proceso de renderizado o navegador falla inesperadamente
        EventHandler<CoreWebView2ProcessFailedEventArgs> onProcessFailed = (s, e) =>
        {
            if (tab.IsDisposed) return;
            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing) return;

            var kind = e.ProcessFailedKind;
            ShieldLogger.LogForTab(
                tab,
                "WEBVIEW_PROCESS_FAILED",
                tab.CurrentUri?.Host ?? "unknown",
                tab.CurrentUri?.AbsoluteUri ?? string.Empty,
                kind.ToString(),
                $"Reason={e.Reason}");

            if (kind == CoreWebView2ProcessFailedKind.RenderProcessExited ||
                kind == CoreWebView2ProcessFailedKind.FrameRenderProcessExited)
            {
                _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (win._isWindowClosing || tab.IsDisposed) return;

                    var now = DateTime.UtcNow;
                    win.ResumeTab(tab);
                    tab.NextSuspendAttemptUtc = default;

                    if ((now - tab.LastCrashRecoveryUtc).TotalSeconds > 30)
                    {
                        tab.CrashRecoveryAttempts = 0;
                    }

                    if (tab.CrashRecoveryAttempts < 2)
                    {
                        tab.CrashRecoveryAttempts++;
                        tab.LastCrashRecoveryUtc = now;
                        try { core.Reload(); } catch { }
                        win.OfferCompatibilityModeToast(tab, "El proceso de la pestaña se reinició inesperadamente.");
                    }
                    else
                    {
                        win.OfferCompatibilityModeToast(tab, "La pestaña falló varias veces seguidas. Se detuvo la recarga automática.");
                    }
                    win.RescheduleSuspensionTimer();
                });
            }
            else if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (win._isWindowClosing || win._activeTab != tab) return;
                    win.ShowToast("El motor web se reinició inesperadamente. Recarga la pestaña para continuar.", durationSeconds: 5);
                });
            }
        };
        core.ProcessFailed += onProcessFailed;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.ProcessFailed -= onProcessFailed; } catch { }
        });

        // 3.3 Sincronización instantánea de iframes
        EventHandler<CoreWebView2FrameCreatedEventArgs> onFrameCreated = (s, e) =>
        {
            if (tab.IsDisposed) return;
            var frame = e.Frame;
            tab.ActiveFrames.TryAdd(frame, 0);

            EventHandler<CoreWebView2NavigationStartingEventArgs>? onFrameNavigationStarting = null;
            EventHandler<object>? onFrameDestroyed = null;
            onFrameDestroyed = (fs, fe) =>
            {
                tab.ActiveFrames.TryRemove(frame, out _);
                try { frame.Destroyed -= onFrameDestroyed; } catch { }
                if (onFrameNavigationStarting != null)
                {
                    try { frame.NavigationStarting -= onFrameNavigationStarting; } catch { }
                }
            };
            frame.Destroyed += onFrameDestroyed;

            if (tab.ShieldBridge != null)
            {
                try
                {
                    frame.AddHostObjectToScript("lexShield", tab.ShieldBridge, new[] { "*" });
                }
                catch (Exception ex)
                {
                    ShieldLogger.LogForTab(tab, "LEXSHIELD_FRAME_BRIDGE_ERROR", tab.CurrentUri?.Host ?? "unknown", "", "Subframe", $"{ex.GetType().Name}: {ex.Message}");
                }
            }

            try
            {
                onFrameNavigationStarting = (fs, fe) =>
                {
                    string fTabDesc = $"Tab:{tab.TabId} ({(tab.CurrentUri != null ? tab.CurrentUri.Host : "blank")})";
                    if (ShieldLogger.DiagnosticMode)
                    {
                        ShieldLogger.LogForTab(tab, "SUBFRAME_NAVIGATION_STARTING", tab.CurrentUri?.Host ?? "unknown", fe.Uri, "Subframe", $"IsUserInitiated={fe.IsUserInitiated}, IsRedirected={fe.IsRedirected}", fTabDesc);
                    }

                    if (!SettingsManager.Current.EnableAdBlocker ||
                        string.IsNullOrWhiteSpace(fe.Uri) ||
                        !Uri.TryCreate(fe.Uri, UriKind.Absolute, out var fUri) ||
                        (fUri.Scheme != Uri.UriSchemeHttp && fUri.Scheme != Uri.UriSchemeHttps))
                    {
                        return;
                    }

                    var mainUri = tab.PendingMainNavigationUri ?? tab.CurrentUri;
                    string originHost = mainUri?.Host ?? "unknown";
                    var policy = tab.ResolveCachedPolicy(originHost);
                    if (!policy.ShieldEnabled || !policy.Network)
                    {
                        tab.RecordActiveSubframeHost(fUri.Host);
                        return;
                    }

                    if (ShieldExemptions.IsPaymentOrAuthHost(fUri.Host) ||
                        ShieldExemptions.IsPaymentOrAuthHost(originHost) ||
                        ShieldIsolation.IsIsolatedHost(fUri.Host) ||
                        ShieldIsolation.IsIsolatedHost(originHost))
                    {
                        tab.RecordActiveSubframeHost(fUri.Host);
                        return;
                    }

                    var subDecision = ShieldRouter.EvaluateWebResource(
                        fUri,
                        originHost,
                        originHost,
                        mainUri?.Host,
                        tab.Url,
                        tab.Url,
                        policy,
                        CoreWebView2WebResourceContext.Document,
                        secFetchDest: "iframe",
                        httpMethod: "GET");

                    if (subDecision.ShouldBlock && !subDecision.IsRedirectStub)
                    {
                        fe.Cancel = true;
                        ShieldLogger.LogForTab(
                            tab,
                            "SUBFRAME_BLOCKED",
                            originHost,
                            fUri.AbsoluteUri,
                            "Subframe",
                            ShieldRouter.FormatNetworkDecisionLogReason(in subDecision, fUri, "Subframe", CoreWebView2WebResourceContext.Document, ShieldRouter.GetConfiguredEngineName(), "Ad iframe blocked at navigation"),
                            fTabDesc);

                        var win = tab.OwnerWindow ?? this;
                        _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                        {
                            if (tab.IsDisposed) return;
                            tab.RecordShieldBlock(ShieldBlockCategory.Network);
                            if (win._activeTab == tab)
                                win.UpdateShieldBadgeText();
                        });
                    }
                    else
                    {
                        tab.RecordActiveSubframeHost(fUri.Host);
                    }
                };
                frame.NavigationStarting += onFrameNavigationStarting;
                tab.RegisterWebViewDetachHandler(() =>
                {
                    try { frame.Destroyed -= onFrameDestroyed; } catch { }
                    if (onFrameNavigationStarting != null)
                    {
                        try { frame.NavigationStarting -= onFrameNavigationStarting; } catch { }
                    }
                });
            }
            catch { }

            int currentBoost = tab.VolumeBoostPercent;
            if (currentBoost != 100)
            {
                try
                {
                    _ = frame.ExecuteScriptAsync($"if (window.__lexSetVolumeBoostGlobal) window.__lexSetVolumeBoostGlobal({currentBoost});");
                }
                catch { }
            }
        };
        core.FrameCreated += onFrameCreated;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.FrameCreated -= onFrameCreated; } catch { }
        });

        // Al iniciar una navegación en el frame principal, descartar subframes obsoletos y solicitudes pendientes
        EventHandler<CoreWebView2NavigationStartingEventArgs> onResetSubframesNavigationStarting = (s, e) =>
        {
            tab.ActiveFrames.Clear();
            tab.ClearActiveSubframeHosts();
            tab.DailymotionRealVideoSignaled = false;
            tab.HasShownYouTubeIssueNotice = false;
            tab.CorsUnlocker?.Dispose();
            tab.CorsUnlocker = null;

            if (!string.IsNullOrEmpty(e.Uri) &&
                Uri.TryCreate(e.Uri, UriKind.Absolute, out var nextNavUri) &&
                !string.Equals(nextNavUri.Host, tab.CurrentUri?.Host, StringComparison.OrdinalIgnoreCase))
            {
                tab.HasCaptureDevicePermission = false;
            }

            if (tab.PendingNotificationRequest != null)
            {
                tab.PendingNotificationRequest.Resolve(CoreWebView2PermissionState.Default, savesInProfile: false);
                tab.PendingNotificationRequest = null;
                var win = tab.OwnerWindow ?? this;
                _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (win._activeTab == tab)
                    {
                        win.PillNotificationPermission.Visibility = Visibility.Collapsed;
                        win.PopupNotificationPermission.IsOpen = false;
                    }
                });
            }
        };
        core.NavigationStarting += onResetSubframesNavigationStarting;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.NavigationStarting -= onResetSubframesNavigationStarting; } catch { }
        });

        // Detección nativa de reproducción de audio para decidir si una pestaña puede suspenderse
        EventHandler<object> onIsDocumentPlayingAudioChanged = (s, e) =>
        {
            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing || tab.IsDisposed) return;
            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (tab.IsDisposed || win._isWindowClosing) return;
                bool isPlayingAudio = core.IsDocumentPlayingAudio;
                tab.HasActiveMedia = isPlayingAudio;
                if (!tab.IsSelected && (win._pipWindow?.TargetTab != tab))
                {
                    try
                    {
                        core.MemoryUsageTargetLevel = isPlayingAudio
                            ? CoreWebView2MemoryUsageTargetLevel.Normal
                            : CoreWebView2MemoryUsageTargetLevel.Low;
                    }
                    catch { }
                }

                if (!isPlayingAudio)
                {
                    if (!tab.IsSelected && tab.LastDeactivatedUtc != default)
                    {
                        tab.LastDeactivatedUtc = DateTime.UtcNow;
                    }
                    win.RescheduleSuspensionTimer();
                }
            });
        };
        core.IsDocumentPlayingAudioChanged += onIsDocumentPlayingAudioChanged;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.IsDocumentPlayingAudioChanged -= onIsDocumentPlayingAudioChanged; } catch { }
        });

        // 4. Escuchar mensajes del script inyectado
        EventHandler<CoreWebView2WebMessageReceivedEventArgs> onWebMessageReceived = (s, e) =>
        {
            if (tab.IsDisposed) return;
            var win = tab.OwnerWindow ?? this;
            try
            {
                string rawJson = e.WebMessageAsJson;
                if (string.IsNullOrEmpty(rawJson) || rawJson.Length > 32768) return;

                using var doc = JsonDocument.Parse(rawJson);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var typeProp)) return;
                string type = typeProp.GetString() ?? "";

                if (type == "open_raw_pdf")
                {
                    if (!PdfStudioService.IsInternalViewerPage(e.Source)) return;
                    string rawPdfUrl = root.TryGetProperty("url", out var urlProp) ? (urlProp.GetString() ?? "") : "";
                    if (!PdfStudioService.TryResolveNativePdfNavigationTarget(rawPdfUrl, out string? nativeNavUri) ||
                        string.IsNullOrWhiteSpace(nativeNavUri))
                    {
                        return;
                    }

                    _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                    {
                        if (tab.IsDisposed || tab.WebView?.CoreWebView2 == null) return;
                        tab.BypassPdfRedirectOnceUrl = nativeNavUri;
                        tab.WebView.CoreWebView2.Navigate(nativeNavUri);
                    });
                    return;
                }

                if (type == "lex_shield_cosmetic_query")
                {
                    string host = root.TryGetProperty("host", out var hProp) ? (hProp.GetString() ?? "") : "";
                    bool initial = root.TryGetProperty("initial", out var initProp) && initProp.ValueKind == JsonValueKind.True;
                    List<string>? clsList = ReadJsonStringList(root, "classes", maxItems: 200);
                    List<string>? idList = ReadJsonStringList(root, "ids", maxItems: 200);

                    Uri? tabUri = tab.CurrentUri;
                    string policyHost = !string.IsNullOrEmpty(host) ? host : (tabUri?.Host ?? string.Empty);
                    var policy = tab.ResolveCachedPolicy(policyHost);

                    string responseJson = ShieldRouter.BuildCosmeticQueryResponseJson(
                        host, initial, clsList, idList, tabUri, policy);

                    if (win.Dispatcher.CheckAccess())
                    {
                        try { core.PostWebMessageAsJson(responseJson); } catch { }
                    }
                    else
                    {
                        _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                        {
                            if (tab.IsDisposed) return;
                            try { core.PostWebMessageAsJson(responseJson); } catch { }
                        });
                    }
                    return;
                }

                if (type == "ad_blocked")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, tab.ShieldBridge?.BridgeToken, e.Source))
                        return;

                    string reason = root.TryGetProperty("reason", out var rProp) ? (rProp.GetString() ?? "") : "ad_script";
                    string adUrl = root.TryGetProperty("url", out var uProp) ? (uProp.GetString() ?? "") : "";
                    string catStr = root.TryGetProperty("category", out var cProp) ? (cProp.GetString() ?? "") : "";
                    string eventType = reason.Contains("overlay") || reason.Contains("sibling") || reason.Contains("anchor")
                        ? "OVERLAY_REMOVED"
                        : (reason.Contains("window_open") ? "POPUP_DECOY_INJECTED" : "SCRIPT_DEFUSED");

                    ShieldBlockCategory category = catStr switch
                    {
                        "popup" => ShieldBlockCategory.Popup,
                        "overlay" => ShieldBlockCategory.Overlay,
                        "cosmetic" => ShieldBlockCategory.Cosmetic,
                        "adapter" => ShieldBlockCategory.Adapter,
                        _ => eventType == "OVERLAY_REMOVED"
                            ? ShieldBlockCategory.Overlay
                            : (eventType == "POPUP_DECOY_INJECTED" ? ShieldBlockCategory.Popup : ShieldBlockCategory.Adapter)
                    };

                    string tabDesc = $"Tab:{tab.TabId} ({(tab.CurrentUri != null ? tab.CurrentUri.Host : "blank")})";
                    ShieldLogger.LogForTab(tab, eventType, tab.CurrentUri?.Host ?? "unknown", string.IsNullOrEmpty(adUrl) ? (tab.CurrentUri?.AbsoluteUri ?? "") : adUrl, "DOM", reason, tabDesc);

                    _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        if (tab.IsDisposed) return;
                        tab.RecordShieldBlock(category);
                        if (win._activeTab == tab)
                            win.UpdateShieldBadgeText();
                    });
                }
                else if (type == "site_issue")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, tab.ShieldBridge?.BridgeToken, e.Source))
                        return;

                    string site = root.TryGetProperty("site", out var sProp) ? (sProp.GetString() ?? "") : "unknown";
                    string reason = root.TryGetProperty("reason", out var rProp) ? (rProp.GetString() ?? "") : "issue_detected";
                    string issueUrl = root.TryGetProperty("url", out var uProp) ? (uProp.GetString() ?? "") : (tab.CurrentUri?.AbsoluteUri ?? "");

                    string tabDesc = $"Tab:{tab.TabId} ({(tab.CurrentUri != null ? tab.CurrentUri.Host : "blank")})";
                    ShieldLogger.LogForTab(tab, "SITE_ISSUE", site, issueUrl, "DOM", reason, tabDesc);

                    _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        if (tab.IsDisposed) return;
                        if (tab.HasShownYouTubeIssueNotice) return;
                        tab.HasShownYouTubeIssueNotice = true;

                        if (win._activeTab == tab)
                        {
                            win.ShowToast(
                                "¿Tiene error esta página? Prueba desactivar el bloqueo de YouTube y recarga",
                                "Modo Compatible",
                                () => _ = win.ActivateCompatModeForTabAsync(tab, persistForSite: false),
                                durationSeconds: 3);
                        }
                    });
                }
                else if (type == "diag")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, tab.ShieldBridge?.BridgeToken, e.Source))
                        return;

                    string site = root.TryGetProperty("site", out var sProp) ? (sProp.GetString() ?? "") : "";
                    if (site == "youtube")
                    {
                        int stripped = root.TryGetProperty("stripped", out var stProp) ? stProp.GetInt32() : 0;
                        int skipClicks = root.TryGetProperty("skipClicks", out var scProp) ? scProp.GetInt32() : 0;
                        int enforcement = root.TryGetProperty("enforcement", out var efProp) ? efProp.GetInt32() : 0;
                        bool breaker = root.TryGetProperty("breaker", out var bkProp) && bkProp.GetBoolean();

                        string tabDesc = $"Tab:{tab.TabId} ({(tab.CurrentUri != null ? tab.CurrentUri.Host : "blank")})";
                        ShieldLogger.LogForTab(tab, "YOUTUBE_DIAG", "youtube.com", tab.CurrentUri?.AbsoluteUri ?? "", "DOM",
                            $"stripped={stripped}, skipClicks={skipClicks}, enforcement={enforcement}, breaker={breaker}", tabDesc);
                    }
                }
                else if (type == "pip_entered")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;

                    int vw = root.TryGetProperty("videoWidth", out var vwProp) ? vwProp.GetInt32() : 16;
                    int vh = root.TryGetProperty("videoHeight", out var vhProp) ? vhProp.GetInt32() : 9;
                    string pipUrl = root.TryGetProperty("url", out var uProp) ? (uProp.GetString() ?? "") : "";
                    bool isVert = (vh > vw) || pipUrl.Contains("/shorts/", StringComparison.OrdinalIgnoreCase);

                    _ = win.Dispatcher.BeginInvoke(() => win.StartNativePipMonitoring(isVert, tab));
                }
                else if (type == "pip_leaving_now")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;

                    if (win._nativePipSourceTab != tab && win._activeTab != tab) return;
                    NativeMethods.GetCursorPos(out win._pipExitCursorPos);
                    win._pipSessionId++;
                    win._canRecordUserPipResize = false;

                    if (win._lastNativePipVisibleRect.Width == 0)
                    {
                        IntPtr h = win._nativePipHwnd != IntPtr.Zero ? win._nativePipHwnd : win.FindNativePipWindow();
                        if (h != IntPtr.Zero) win.UpdateCachedNativePipBounds(h);
                    }

                    _ = win.Dispatcher.BeginInvoke(() => { win._nativePipTimer?.Stop(); win._nativePipSourceTab = null; });
                }
                else if (type == "pip_left")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;

                    if (win._nativePipSourceTab != tab && win._activeTab != tab) return;
                    bool isPaused = root.TryGetProperty("isPaused", out var pProp) && pProp.GetBoolean();
                    double scale = win._lastNativePipDpi > 0 ? win._lastNativePipDpi / 96.0 : 1.25;
                    if (scale <= 0) scale = 1.25;

                    double rightDip = (win._lastNativePipVisibleRect.right - win._pipExitCursorPos.x) / scale;
                    double topDip = (win._pipExitCursorPos.y - win._lastNativePipVisibleRect.top) / scale;

                    bool clickedMinimize = !isPaused && win._lastNativePipVisibleRect.Width > 0 && rightDip >= 62.5;
                    string actionTaken = isPaused ? "close_paused" : (clickedMinimize ? "minimize_keep_playing" : "return_to_tab");

                    LogPipEvent($"{{\"type\":\"pip_left\",\"action\":\"{actionTaken}\",\"isPaused\":{isPaused.ToString().ToLowerInvariant()},\"rightDip\":{rightDip:F1},\"topDip\":{topDip:F1},\"rectW\":{win._lastNativePipVisibleRect.Width},\"rectH\":{win._lastNativePipVisibleRect.Height}}}");

                    if (!isPaused && !clickedMinimize)
                    {
                        _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                        {
                            if (win._isWindowClosing || tab.IsDisposed || (win._nativePipSourceTab != null && win._nativePipSourceTab != tab && win._activeTab != tab)) return;
                            if (win.WindowState == WindowState.Minimized)
                            {
                                win.WindowState = WindowState.Normal;
                            }
                            win.Topmost = true;
                            win.Topmost = false;
                            win.Activate();
                            win.Focus();
                            win.SelectTab(tab, force: true);

                            if (root.TryGetProperty("isFullScreen", out var fsProp) && fsProp.GetBoolean())
                            {
                                string restoreJson = JsonSerializer.Serialize(new { action = "restore_fullscreen" });
                                try { core.PostWebMessageAsJson(restoreJson); } catch { }
                            }
                        });
                    }
                }
                else if (type == "pip_closed" || type == "pip_dismissed")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;

                    LogPipEvent(e.WebMessageAsJson);
                }
                else if (type == "pip_return_requested")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;

                    if (win._nativePipSourceTab != tab && win._activeTab != tab) return;
                    LogPipEvent(e.WebMessageAsJson);
                    _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                    {
                        if (win._isWindowClosing || tab.IsDisposed) return;
                        if (win.WindowState == WindowState.Minimized)
                        {
                            win.WindowState = WindowState.Normal;
                        }
                        win.Topmost = true;
                        win.Topmost = false;
                        win.Activate();
                        win.Focus();
                        win.SelectTab(tab, force: true);

                        if (root.TryGetProperty("isFullScreen", out var fsProp) && fsProp.GetBoolean())
                        {
                            string restoreJson = JsonSerializer.Serialize(new { action = "restore_fullscreen" });
                            try { core.PostWebMessageAsJson(restoreJson); } catch { }
                        }
                    });
                }
                else if (type == "media_state")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;

                    if (!TryParseMediaState(root, out bool isPlaying, out string title, out double curTime, out double duration))
                        return;

                    _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        if (tab.IsDisposed) return;
                        tab.HasActiveMedia = isPlaying || curTime > 0;
                        tab.MediaIsPlaying = isPlaying;
                        tab.MediaTitle = title;
                        tab.MediaCurrentTime = curTime;
                        tab.MediaDuration = duration;

                        if (win._pipWindow.IsVisible && win._pipWindow.TargetTab == tab)
                        {
                            win._pipWindow.UpdateMediaControls(title, curTime, duration, isPlaying);
                        }
                    });
                }
                else if (type == "cors_unlock_req")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;

                    if (tab.VolumeBoostPercent <= 100) return;
                    if (win._activeTab != tab && win._pipWindow?.TargetTab != tab) return;
                    string origin = root.TryGetProperty("origin", out var oP) ? (oP.GetString() ?? "") : "";
                    if (!IsSafeHttpUrl(origin)) return;

                    _ = win.Dispatcher.BeginInvoke(async () =>
                    {
                        if (tab.IsDisposed) return;
                        tab.CorsUnlocker ??= new CorsMediaUnlocker(core);
                        if (await tab.CorsUnlocker.AllowAsync(origin))
                            win.BroadcastToFrames(tab, $"window.__lexCorsUnlockAck && window.__lexCorsUnlockAck({JsonSerializer.Serialize(origin)});");
                    });
                }
                else if (type == "audio_status")
                {
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;

                    string status = root.TryGetProperty("status", out var sP) ? (sP.GetString() ?? "") : "";
                    string? msg = status switch
                    {
                        "drm" => "🔒 Contenido con protección DRM: no se puede amplificar por encima de 100%.",
                        "cors_blocked" or "route_failed" => "🔇 Este reproductor no permite amplificar sobre 100%. Volumen devuelto a 100%.",
                        _ => null
                    };
                    if (msg != null && tab.VolumeBoostPercent > 100)
                    {
                        _ = win.Dispatcher.BeginInvoke(() =>
                        {
                            if (tab.IsDisposed) return;
                            tab.VolumeBoostPercent = 100;
                            if (win._activeTab == tab) win.UpdateVolumeBoosterUI();
                            win.SendVolumeBoostToTab(tab);
                            win.ShowToast(msg);
                        });
                    }
                }
                else if (type == "newtab_suggest_req")
                {
                    if (!tab.IsNewTab || tab.IsIncognito || win._isGuestSession || win.IsLocked || !SettingsManager.Current.EnableSearchSuggestions)
                        return;

                    string src = e.Source ?? string.Empty;
                    if (!src.Equals("about:blank", StringComparison.OrdinalIgnoreCase) &&
                        !src.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase))
                        return;

                    string query = root.TryGetProperty("query", out var qProp) ? (qProp.GetString() ?? "") : "";
                    int seq = root.TryGetProperty("seq", out var seqProp) && seqProp.TryGetInt32(out int sv) ? sv : 0;
                    string cleanQuery = OmniboxInputResolver.NormalizePastedAddressBarText(query);
                    if (string.IsNullOrEmpty(cleanQuery)) return;

                    string engineName = SettingsManager.Current.DefaultSearchEngine;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var suggestions = await OmniboxSuggestionService.FetchSearchSuggestionsAsync(
                                cleanQuery, engineName, System.Threading.CancellationToken.None);
                            string payload = JsonSerializer.Serialize(new
                            {
                                seq,
                                query = cleanQuery,
                                items = suggestions
                            });
                            _ = win.Dispatcher.BeginInvoke(async () =>
                            {
                                if (tab.IsDisposed || !tab.IsNewTab || tab.WebView?.CoreWebView2 == null) return;
                                try
                                {
                                    await tab.WebView.CoreWebView2.ExecuteScriptAsync(
                                        $"window.__lexSetNewTabSuggestions && window.__lexSetNewTabSuggestions({payload});");
                                }
                                catch { }
                            });
                        }
                        catch { }
                    });
                }
                else if (type == "autofill_requested")
                {
                    // Auditoría E5 + P0: Exigir token secreto del runtime, origen real (e.Source) y pestaña activa antes de autocompletar
                    if (tab.IsIncognito || win._isGuestSession || win.IsLocked || !SettingsManager.Current.EnablePasswordManager)
                        return;

                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, tab.ShieldBridge?.BridgeToken, e.Source))
                        return;

                    string actualSource = e.Source ?? string.Empty;
                    Rect? inputRect = null;
                    if (root.TryGetProperty("rect", out var rectProp) && rectProp.ValueKind == JsonValueKind.Object)
                    {
                        double l = rectProp.TryGetProperty("left", out var lp) && lp.TryGetDouble(out var lv) ? lv : 0;
                        double t = rectProp.TryGetProperty("top", out var tp) && tp.TryGetDouble(out var tv) ? tv : 0;
                        double r = rectProp.TryGetProperty("right", out var rp) && rp.TryGetDouble(out var rv) ? rv : l + 240;
                        double b = rectProp.TryGetProperty("bottom", out var bp) && bp.TryGetDouble(out var bv) ? bv : t + 36;
                        if (r > l && b > t)
                        {
                            inputRect = new Rect(l, t, r - l, b - t);
                        }
                    }

                    _ = win.Dispatcher.BeginInvoke(async () =>
                    {
                        if (tab.IsDisposed || win._activeTab != tab || win.IsLocked) return;
                        Uri? expectedUri = tab.CurrentUri ?? (Uri.TryCreate(core.Source, UriKind.Absolute, out var cu) ? cu : null);
                        if (!IsSecureOriginForPasswordMessage(actualSource, expectedUri)) return;
                        await win.HandleAutofillRequestAsync(tab, actualSource, inputRect);
                    });
                }
                else if (type == "password_submitted")
                {
                    if (tab.IsIncognito || win._isGuestSession || win.IsLocked || !SettingsManager.Current.EnablePasswordManager)
                        return;

                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, tab.ShieldBridge?.BridgeToken, e.Source))
                        return;

                    string actualSource = e.Source ?? string.Empty;
                    Uri? uriAtMessageTime = tab.CurrentUri ?? (Uri.TryCreate(core.Source, UriKind.Absolute, out var mu) ? mu : null);
                    string submittedUser = root.TryGetProperty("username", out var usrProp) ? (usrProp.GetString() ?? "") : "";
                    string submittedPwd = root.TryGetProperty("password", out var pwdProp) ? (pwdProp.GetString() ?? "") : "";

                    if (!string.IsNullOrWhiteSpace(actualSource) && !string.IsNullOrEmpty(submittedPwd))
                    {
                        _ = win.Dispatcher.BeginInvoke(() =>
                        {
                            if (tab.IsDisposed || win._activeTab != tab || win.IsLocked) return;
                            Uri? liveUri = tab.CurrentUri ?? (Uri.TryCreate(core.Source, UriKind.Absolute, out var cu) ? cu : null);
                            if (!ShouldAcceptPasswordSubmittedMessage(actualSource, uriAtMessageTime, liveUri, tab)) return;
                            win.PromptSaveOrUpdatePassword(actualSource, submittedUser, submittedPwd);
                        });
                    }
                }
                else if (type == "media_detected_batch")
                {
                    if (!tab.IsMediaSnifferActive) return;
                    if (!IsAuthorizedRuntimeWebMessage(root, tab.RuntimeMessageToken, messageSource: e.Source))
                        return;
                    if (root.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
                    {
                        var pairs = new List<(string Url, string Category)>();
                        foreach (var el in itemsProp.EnumerateArray())
                        {
                            string u = el.TryGetProperty("url", out var uProp) ? (uProp.GetString() ?? "") : "";
                            string c = el.TryGetProperty("category", out var cProp) ? (cProp.GetString() ?? "") : "";
                            if (!string.IsNullOrWhiteSpace(u))
                            {
                                pairs.Add((u, c));
                            }
                        }
                        if (pairs.Count > 0)
                        {
                            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                            {
                                foreach (var (u, c) in pairs)
                                {
                                    win.RegisterDetectedMediaUrl(tab, u, c, contentType: null, contentLength: 0);
                                }
                            });
                        }
                    }
                }
            }
            catch { }
        };
        core.WebMessageReceived += onWebMessageReceived;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.WebMessageReceived -= onWebMessageReceived; } catch { }
        });

        // 5. Detector Multimedia de Red Bajo Demanda (inactivo cuando tab.IsMediaSnifferActive == false)
        EventHandler<CoreWebView2WebResourceResponseReceivedEventArgs> onWebResourceResponseReceived = (s, e) =>
        {
            if (tab.IsDisposed) return;
            try
            {
                if (!string.Equals(e.Request.Method, "GET", StringComparison.OrdinalIgnoreCase))
                {
                    ResumableDownloadService.Instance.RecordRecentNonGetRequest(e.Request.Uri);
                }
            }
            catch { }

            if (!tab.IsMediaSnifferActive) return;
            var win = tab.OwnerWindow ?? this;
            win.InspectNetworkMediaResponse(tab, e);
        };
        core.WebResourceResponseReceived += onWebResourceResponseReceived;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.WebResourceResponseReceived -= onWebResourceResponseReceived; } catch { }
        });

        // 6. Historial de Descargas en sesión
        EventHandler<CoreWebView2DownloadStartingEventArgs> onDownloadStarting = (s, e) =>
        {
            try
            {
                try { if (core.IsDefaultDownloadDialogOpen) core.CloseDefaultDownloadDialog(); } catch { }

                var op = e.DownloadOperation;
                var win = tab.OwnerWindow ?? this;
                string rawSuggested = !string.IsNullOrWhiteSpace(e.ResultFilePath)
                    ? Path.GetFileName(e.ResultFilePath)
                    : Path.GetFileName(op.ResultFilePath);
                string suggestedName = DownloadManager.SanitizeFileName(rawSuggested, op.Uri);
                var deferral = e.GetDeferral();

                _ = win.Dispatcher.BeginInvoke(async () =>
                {
                    ResumableDownloadService.OpenStreamProbe? resumableProbe = null;
                    try
                    {
                        if (win._isWindowClosing || tab.IsDisposed)
                        {
                            e.Cancel = true;
                            e.Handled = true;
                            return;
                        }

                        string baseDir = !string.IsNullOrWhiteSpace(win._lastChosenDownloadDir) && Directory.Exists(win._lastChosenDownloadDir)
                            ? win._lastChosenDownloadDir
                            : SettingsManager.GetEffectiveDownloadDirectory();
                        try { Directory.CreateDirectory(baseDir); } catch { }

                        string resultPath;
                        if (SettingsManager.Current.AskWhereToSaveDownloads)
                        {
                            string ext = Path.GetExtension(suggestedName);
                            string filter = !string.IsNullOrWhiteSpace(ext) && ext.Length <= 12
                                ? $"Archivo {ext.TrimStart('.').ToUpperInvariant()} (*{ext})|*{ext}|Todos los archivos (*.*)|*.*"
                                : "Todos los archivos (*.*)|*.*";

                            var sfd = new Microsoft.Win32.SaveFileDialog
                            {
                                Title = "Guardar archivo como — Lex Junior",
                                FileName = suggestedName,
                                InitialDirectory = baseDir,
                                Filter = filter,
                                OverwritePrompt = true,
                                AddExtension = !string.IsNullOrWhiteSpace(ext)
                            };

                            if (sfd.ShowDialog(win) != true || string.IsNullOrWhiteSpace(sfd.FileName))
                            {
                                e.Cancel = true;
                                e.Handled = true;
                                return;
                            }

                            resultPath = sfd.FileName;
                            string? chosenDir = Path.GetDirectoryName(resultPath);
                            if (!string.IsNullOrWhiteSpace(chosenDir) && Directory.Exists(chosenDir))
                            {
                                win._lastChosenDownloadDir = chosenDir;
                            }
                        }
                        else
                        {
                            resultPath = DownloadManager.SanitizeAndMakeUniquePath(
                                baseDir,
                                suggestedName,
                                op.Uri,
                                DownloadManager.GetActiveDestinationPaths());
                        }

                        string fileName = Path.GetFileName(resultPath);
                        long total = DownloadManager.SafeBytesFromUlong(op.TotalBytesToReceive);
                        bool isPrivate = tab.IsIncognito || tab.IsGuest;

                        // Motor reanudable (.lexpart + HTTP Range): guarda progreso en disco entre reinicios/apagados
                        if (SettingsManager.Current.EnableResumableDownloads &&
                            !isPrivate &&
                            ResumableDownloadService.IsEligibleHttpDownloadUrl(op.Uri) &&
                            !ResumableDownloadService.Instance.WasRecentNonGetRequest(op.Uri) &&
                            (total <= 0 || total >= ResumableDownloadService.MinAutoHandoffBytes))
                        {
                            string? cookieHeader = null;
                            try
                            {
                                var cookies = await core.CookieManager.GetCookiesAsync(op.Uri);
                                if (cookies != null && cookies.Count > 0)
                                    cookieHeader = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
                            }
                            catch { }

                            string? userAgent = null;
                            try { userAgent = core.Settings.UserAgent; } catch { }

                            resumableProbe = await ResumableDownloadService.Instance.TryProbeResumableDownloadAsync(
                                op.Uri,
                                resultPath,
                                cookieHeader: cookieHeader,
                                userAgent: userAgent,
                                refererUrl: tab.Url,
                                knownTotalBytes: total);

                            if (win._isWindowClosing || tab.IsDisposed)
                            {
                                resumableProbe?.Response.Dispose();
                                resumableProbe = null;
                                e.Cancel = true;
                                e.Handled = true;
                                return;
                            }

                            if (resumableProbe != null)
                            {
                                e.Cancel = true;
                                e.Handled = true;
                                try { if (core.IsDefaultDownloadDialogOpen) core.CloseDefaultDownloadDialog(); } catch { }

                                var probeToStart = resumableProbe;
                                resumableProbe = null;
                                ResumableDownloadService.Instance.StartFromOpenProbe(
                                    probeToStart,
                                    op.Uri,
                                    resultPath,
                                    cookieProviderAsync: ResolveCookiesFromAnyOpenTabAsync,
                                    userAgent: userAgent,
                                    refererUrl: tab.Url,
                                    onCompleted: HandleResumableDownloadCompleted,
                                    onInterrupted: HandleResumableDownloadInterrupted,
                                    openUrlFallback: OpenDownloadOriginFallback);

                                win.UpdateDownloadsToolbarIndicator();
                                if (win.PopupDownloads != null && win.PopupDownloads.IsOpen)
                                    win.RefreshDownloadsPopupUI();

                                win.ShowToast($"⬇️ Descargando (reanudable): {fileName}", "Ver descargas", () =>
                                {
                                    win.RefreshDownloadsPopupUI();
                                    if (win.PopupDownloads != null) win.PopupDownloads.IsOpen = true;
                                }, durationSeconds: 4);
                                return;
                            }
                        }

                        e.ResultFilePath = resultPath;
                        e.Handled = true;
                        try { if (core.IsDefaultDownloadDialogOpen) core.CloseDefaultDownloadDialog(); } catch { }

                        var entry = DownloadManager.RegisterDownload(fileName, resultPath, op.Uri, total, "En progreso", isPrivate);

                        int handlersAttached = 0;
                        TrackedWebViewDownload tracked = null!;

                        void AttachHandlers()
                        {
                            if (System.Threading.Interlocked.Exchange(ref handlersAttached, 1) != 0)
                                return;
                            try
                            {
                                op.BytesReceivedChanged += OnBytesReceived;
                                op.StateChanged += OnStateChanged;
                            }
                            catch
                            {
                                System.Threading.Interlocked.Exchange(ref handlersAttached, 0);
                            }
                        }

                        void DetachHandlers()
                        {
                            if (System.Threading.Interlocked.Exchange(ref handlersAttached, 0) != 1)
                                return;
                            try
                            {
                                op.BytesReceivedChanged -= OnBytesReceived;
                                op.StateChanged -= OnStateChanged;
                            }
                            catch { }
                        }

                        void OnBytesReceived(object? sender2, object args2)
                        {
                            SyncTrackedDownloadOperation(tracked, forceProgressUpdate: false);
                        }

                        void OnStateChanged(object? sender2, object args2)
                        {
                            SyncTrackedDownloadOperation(tracked, forceProgressUpdate: true);
                        }

                        tracked = new TrackedWebViewDownload
                        {
                            EntryId = entry.Id,
                            OwnerCore = core,
                            Operation = op,
                            FileName = fileName,
                            ResultPath = resultPath,
                            AttachHandlersAction = AttachHandlers,
                            DetachHandlersAction = DetachHandlers
                        };

                        entry.PauseAction = () => _ = Application.Current?.Dispatcher.BeginInvoke(() => { try { op.Pause(); } catch { } });
                        entry.ResumeAction = () => _ = Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            try
                            {
                                tracked.IsTerminal = false;
                                AttachHandlers();
                                RegisterTrackedDownloadOperation(tracked);
                                op.Resume();
                                NotifyTrackedDownloadResumed();
                            }
                            catch { }
                        });
                        entry.CancelAction = () => _ = Application.Current?.Dispatcher.BeginInvoke(() => { try { op.Cancel(); } catch { } });
                        entry.RetryAction = () => _ = Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            try
                            {
                                if (!tab.IsDisposed && tab.WebView?.CoreWebView2 != null && !string.IsNullOrWhiteSpace(entry.Url))
                                {
                                    tab.WebView.CoreWebView2.Navigate(entry.Url);
                                    return;
                                }

                                var host = Application.Current?.Windows.OfType<MainWindow>()
                                    .FirstOrDefault(w => !w._isWindowClosing && !w._isGuestSession);
                                if (host != null && !string.IsNullOrWhiteSpace(entry.Url))
                                {
                                    _ = host.AddNewTabAsync(entry.Url, isIncognito: entry.IsIncognito);
                                }
                            }
                            catch { }
                        });

                        AttachHandlers();
                        RegisterTrackedDownloadOperation(tracked);

                        win.UpdateDownloadsToolbarIndicator();
                        if (win.PopupDownloads != null && win.PopupDownloads.IsOpen)
                            win.RefreshDownloadsPopupUI();

                        win.ShowToast($"⬇️ Descargando: {fileName}", "Ver descargas", () =>
                        {
                            win.RefreshDownloadsPopupUI();
                            if (win.PopupDownloads != null) win.PopupDownloads.IsOpen = true;
                        }, durationSeconds: 4);

                        SyncTrackedDownloadOperation(tracked, forceProgressUpdate: true);
                    }
                    catch
                    {
                        try { resumableProbe?.Response.Dispose(); } catch { }
                        try { e.Cancel = true; e.Handled = true; } catch { }
                    }
                    finally
                    {
                        try { deferral.Complete(); } catch { }
                    }
                });
            }
            catch { }
        };
        core.DownloadStarting += onDownloadStarting;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.DownloadStarting -= onDownloadStarting; } catch { }
        });

        // Escuchar cambios de zoom en el WebView para actualizar el indicador en Omnibox
        void OnZoomFactorChanged(object? s, object e)
        {
            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing || tab.IsDisposed) return;
            _ = win.Dispatcher.BeginInvoke(() =>
            {
                if (win._isWindowClosing || tab.IsDisposed) return;
                if (win._activeTab == tab)
                {
                    win.UpdateZoomIndicatorUI(showFloating: false);
                }
            });
        }
        if (tab.WebView != null)
        {
            var zoomWebView = tab.WebView;
            zoomWebView.ZoomFactorChanged += OnZoomFactorChanged;
            tab.RegisterWebViewDetachHandler(() =>
            {
                try { zoomWebView.ZoomFactorChanged -= OnZoomFactorChanged; } catch { }
            });
        }

        EventHandler<CoreWebView2NavigationStartingEventArgs> onMainNavigationStarting = (s, e) =>
        {
            if (tab.IsDisposed) return;
            ReadAloudService.StopIfOwner(tab.TabId.ToString());
            string FormatTabDesc() => $"Tab:{tab.TabId} ({(tab.CurrentUri != null ? tab.CurrentUri.Host : "blank")})";

            if (ShieldLogger.DiagnosticMode)
            {
                ShieldLogger.LogForTab(tab, "NAVIGATION_STARTING", tab.CurrentUri?.Host ?? "initial", e.Uri, "MainFrame", $"IsUserInitiated={e.IsUserInitiated}, IsRedirected={e.IsRedirected}, NavigationKind={e.NavigationKind}", FormatTabDesc());
            }

            // Reautorizar URL remota si el usuario vuelve/recarga una pestaña del visor interno (ej. Atrás/Adelante)
            if (PdfStudioService.IsInternalViewerPage(e.Uri) &&
                PdfStudioService.TryUnwrapInternalViewerUrl(e.Uri, out string? existingViewerTarget) &&
                IsSafeHttpUrl(existingViewerTarget))
            {
                PdfStudioService.AuthorizeRemoteUrl(existingViewerTarget);
            }

            void CleanupCancelledNavigation()
            {
                tab.PendingMainNavigationUri = null;
                tab.ServiceWorkerWatchdog?.OnNavigationCompleted(e.NavigationId);
            }

            // Redirección hacia Lex PDF Studio si el destino es un documento PDF
            if (PdfStudioService.IsPdfTarget(e.Uri))
            {
                if (!tab.ConsumeBypassPdfRedirect(e.Uri))
                {
                    e.Cancel = true;
                    CleanupCancelledNavigation();
                    string viewerUrl = PdfStudioService.GetViewerUrl(e.Uri);
                    var winRef = tab.OwnerWindow ?? this;
                    _ = winRef.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!tab.IsDisposed)
                        {
                            tab.WebView?.CoreWebView2?.Navigate(viewerUrl);
                        }
                    }));
                    return;
                }
            }

            if (TvStudioService.IsTvUrl(e.Uri))
            {
                return;
            }

            if (TvStudioService.IsTvShortcut(e.Uri))
            {
                e.Cancel = true;
                CleanupCancelledNavigation();
                var winRef = tab.OwnerWindow ?? this;
                _ = winRef.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!tab.IsDisposed)
                    {
                        tab.WebView?.CoreWebView2?.Navigate(TvStudioService.HomeUrl);
                    }
                }));
                return;
            }

            if (UI.Views.LexClassComingSoonDialog.IsLexClassUrl(e.Uri))
            {
                e.Cancel = true;
                CleanupCancelledNavigation();
                var winRef = tab.OwnerWindow ?? this;
                _ = winRef.Dispatcher.BeginInvoke(new Action(() =>
                {
                    winRef.OpenLexClassComingSoon();
                }));
                return;
            }

            // Filtro de seguridad y anti-secuestro de pestaña (Tab-under / Reverse Popunder)
            if (SettingsManager.Current.EnableAdBlocker && Uri.TryCreate(e.Uri, UriKind.Absolute, out var targetUri))
            {
                if (targetUri.Scheme == "http" || targetUri.Scheme == "https")
                {
                    var currentUri = tab.CurrentUri;
                    var originPolicy = SitePolicy.Resolve(currentUri ?? targetUri, tab.TemporaryCompatMode);
                    var targetPolicy = SitePolicy.Resolve(targetUri, tab.TemporaryCompatMode);

                    if (originPolicy.ShieldEnabled && originPolicy.Network &&
                        ShieldRouter.ShouldBlockUrl(targetUri, currentUri?.Host, originPolicy, CoreWebView2WebResourceContext.Document))
                    {
                        e.Cancel = true;
                        CleanupCancelledNavigation();
                        ShieldLogger.LogForTab(tab, "NAVIGATION_CANCELLED", currentUri?.Host ?? "unknown", targetUri.AbsoluteUri, "MainFrame", "Blocked ad/malware domain on navigation", FormatTabDesc());
                        return;
                    }

                    bool isCrossDomain = currentUri != null && !AdBlockFilter.IsSameSiteOrDomain(targetUri, currentUri);
                    bool isTrusted = AdBlockFilter.IsTrustedDomain(targetUri.Host);

                    if (originPolicy.ShieldEnabled && originPolicy.Popups && !e.IsUserInitiated && isCrossDomain && !isTrusted)
                    {
                        if (tab.LastNewWindowRequestedTime.HasValue &&
                            (DateTime.UtcNow - tab.LastNewWindowRequestedTime.Value).TotalMilliseconds < 3500)
                        {
                            e.Cancel = true;
                            CleanupCancelledNavigation();
                            ShieldLogger.LogForTab(tab, "TAB_UNDER_PREVENTED", currentUri?.Host ?? "unknown", targetUri.AbsoluteUri, "MainFrame", "Script navigation hijacked original tab after new window open", FormatTabDesc());
                            return;
                        }

                        if (ShieldRouter.ShouldBlockPopup(targetUri, currentUri, originPolicy, isFromSubframe: false, e.IsUserInitiated, out _))
                        {
                            e.Cancel = true;
                            CleanupCancelledNavigation();
                            ShieldLogger.LogForTab(tab, "NAVIGATION_CANCELLED", currentUri?.Host ?? "unknown", targetUri.AbsoluteUri, "MainFrame", "Suspicious script-initiated cross-origin redirect", FormatTabDesc());
                            return;
                        }
                    }

                    // Limpieza de parámetros de rastreo en URLs (utm_*, fbclid, gclid, etc.) en navegaciones directas
                    if (targetPolicy.ShieldEnabled && targetPolicy.Tracking && e.IsUserInitiated && !e.IsRedirected &&
                        SitePolicy.TryStripTrackingParameters(targetUri, out string cleanedUrl))
                    {
                        e.Cancel = true;
                        CleanupCancelledNavigation();
                        ShieldLogger.LogForTab(tab, "TRACKING_PARAMS_STRIPPED", targetUri.Host, cleanedUrl, "MainFrame", "Removed tracking query parameters", FormatTabDesc());
                        var winClean = tab.OwnerWindow ?? this;
                        _ = winClean.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!tab.IsDisposed)
                            {
                                tab.WebView?.CoreWebView2?.Navigate(cleanedUrl);
                            }
                        }));
                        return;
                    }
                }
            }

            if (!e.Cancel &&
                Uri.TryCreate(e.Uri, UriKind.Absolute, out var nextMainNavUri) &&
                (nextMainNavUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 nextMainNavUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                tab.PendingMainNavigationUri = nextMainNavUri;
                tab.ServiceWorkerWatchdog?.OnNavigationStarting(e.NavigationId, nextMainNavUri);
            }
            else if (e.Cancel)
            {
                CleanupCancelledNavigation();
            }
            else
            {
                tab.ServiceWorkerWatchdog?.OnNavigationCompleted(e.NavigationId);
            }

            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing || tab.IsDisposed) return;

            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (win._isWindowClosing || tab.IsDisposed) return;
                tab.IsLoading = true;
                if (win._activeTab == tab)
                {
                    win.LoadingProgressBar.Visibility = Visibility.Visible;
                }
                if (win._nativePipSourceTab == tab)
                {
                    win._nativePipTimer?.Stop();
                    win._nativePipLostTicks = 0;
                    win._nativePipSourceTab = null;
                }

                if (tab.SnifferSession != null && tab.SnifferSession.ConsumeExpectedReload())
                {
                }
                else if (tab.IsMediaSnifferActive && !tab.KeepSnifferActiveOnNavigate)
                {
                    win.StopSnifferSessionForTab(tab);
                    tab.IsMediaSnifferActive = false;
                    tab.ClearDetectedMedia();
                    if (win._activeTab == tab) win.UpdateMediaSnifferUI();
                }
                else if (tab.IsMediaSnifferActive && tab.KeepSnifferActiveOnNavigate)
                {
                    tab.SnifferSession?.ResetForNewPage();
                    tab.ClearDetectedMedia();
                    if (win._activeTab == tab) win.UpdateMediaSnifferUI();
                }
            });
        };
        core.NavigationStarting += onMainNavigationStarting;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.NavigationStarting -= onMainNavigationStarting; } catch { }
        });

        EventHandler<object> onFaviconChanged = (s, e) =>
        {
            if (tab.IsDisposed) return;
            var win = tab.OwnerWindow ?? this;
            _ = win.UpdateTabFaviconAsync(tab);
        };
        core.FaviconChanged += onFaviconChanged;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.FaviconChanged -= onFaviconChanged; } catch { }
        });

        EventHandler<CoreWebView2NavigationCompletedEventArgs> onNavigationCompleted = (s, e) =>
        {
            tab.ServiceWorkerWatchdog?.OnNavigationCompleted(e.NavigationId);
            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing || tab.IsDisposed) return;
            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (win._isWindowClosing || tab.IsDisposed) return;
                tab.IsLoading = false;
                tab.PendingMainNavigationUri = null;
                if (win._activeTab != tab)
                {
                    if (tab.LastDeactivatedUtc == default)
                    {
                        tab.LastDeactivatedUtc = DateTime.UtcNow;
                    }
                    win.RescheduleSuspensionTimer();
                }
                tab.CanGoBack = core.CanGoBack;
                tab.CanGoForward = core.CanGoForward;
                if (win._activeTab == tab)
                {
                    win.LoadingProgressBar.Visibility = Visibility.Collapsed;
                    win.UpdateNavigationButtons();
                    win.UpdateCurrentTabBookmarkUI();
                    win.UpdateShieldBadgeText();
                    if (win.PopupShieldPanel != null && win.PopupShieldPanel.IsOpen)
                        win.UpdateShieldPopupUI();
                }

                if (tab.VolumeBoostPercent != 100)
                {
                    win.SendVolumeBoostToTab(tab);
                }

                if (tab.IsMediaSnifferActive)
                {
                    if (tab.SnifferSession != null)
                    {
                        _ = tab.SnifferSession.RescanAsync();
                    }
                    win.RequestDomMediaScan(tab);
                }

                if (e.IsSuccess && !tab.IsIncognito && !tab.IsGuest && !tab.IsNewTab &&
                    !string.IsNullOrWhiteSpace(core.Source) &&
                    !TvStudioService.IsTvUrl(core.Source) &&
                    !LexClassStudioService.IsClassUrl(core.Source))
                {
                    HistoryManager.AddEntry(core.Source, core.DocumentTitle);
                }

                if (win._pipWindow?.IsVisible == true && win._pipWindow.TargetTab == tab)
                    win.SetMediaProgressReporting(tab, true);

                _ = win.UpdateTabFaviconAsync(tab);
                _ = win.UpdateTranslateIndicatorUIAsync(tab);
                win.SyncEmbeddedPdfTheme(tab, SettingsManager.Current.Theme);
            });
        };
        core.NavigationCompleted += onNavigationCompleted;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.NavigationCompleted -= onNavigationCompleted; } catch { }
        });

        EventHandler<CoreWebView2SourceChangedEventArgs> onSourceChanged = (s, e) =>
        {
            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing || tab.IsDisposed) return;
            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (win._isWindowClosing || tab.IsDisposed) return;
                tab.PendingMainNavigationUri = null;
                string prevUrl = tab.Url;
                if (core.Source.StartsWith("data:text/html") || core.Source == "about:blank")
                {
                    tab.Url = "";
                    tab.IsNewTab = true;
                }
                else
                {
                    if (PdfStudioService.TryUnwrapInternalViewerUrl(core.Source, out string? realPdfUrl) && !string.IsNullOrWhiteSpace(realPdfUrl))
                    {
                        tab.Url = realPdfUrl;
                    }
                    else
                    {
                        tab.Url = core.Source;
                    }
                    tab.IsNewTab = false;
                }

                if (tab.IsMediaSnifferActive && !string.Equals(prevUrl, tab.Url, StringComparison.OrdinalIgnoreCase))
                {
                    string? prevYtId = MediaExtractorService.TryExtractYouTubeVideoId(prevUrl);
                    string? newYtId = MediaExtractorService.TryExtractYouTubeVideoId(tab.Url);

                    if (tab.KeepSnifferActiveOnNavigate || (prevYtId == null && newYtId != null))
                    {
                        tab.ClearDetectedMedia();
                        win.RequestDomMediaScan(tab);
                    }
                    else if (prevYtId != newYtId)
                    {
                        tab.IsMediaSnifferActive = false;
                        tab.ClearDetectedMedia();
                    }
                }

                if (win._activeTab == tab)
                {
                    bool isUserTypingInNewTab = tab.IsNewTab && win.TxtUrl.IsKeyboardFocusWithin && !string.IsNullOrEmpty(win.TxtUrl.Text);
                    if (!isUserTypingInNewTab)
                    {
                        win._isUpdatingOmniboxTextProgrammatically = true;
                        win.TxtUrl.Text = tab.IsNewTab ? "" : tab.Url;
                        win._isUpdatingOmniboxTextProgrammatically = false;
                    }
                    win.PopupOmniboxSuggestions.IsOpen = false;
                    win.UpdateSecurityIndicatorUI();
                    win.UpdateCurrentTabBookmarkUI();
                    win.UpdateMediaSnifferUI();
                    win.UpdateNavigationButtons();
                }

                if (!tab.IsNewTab && !tab.IsIncognito && !tab.IsGuest)
                {
                    win.ScheduleSessionSave();
                }
            });
        };
        core.SourceChanged += onSourceChanged;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.SourceChanged -= onSourceChanged; } catch { }
        });

        EventHandler<object> onHistoryChanged = (s, e) =>
        {
            var win = tab.OwnerWindow ?? this;
            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (tab.IsDisposed) return;
                tab.CanGoBack = core.CanGoBack;
                tab.CanGoForward = core.CanGoForward;
                if (win._activeTab == tab)
                {
                    win.UpdateNavigationButtons();
                }
            });
        };
        core.HistoryChanged += onHistoryChanged;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.HistoryChanged -= onHistoryChanged; } catch { }
        });

        EventHandler<object> onDocumentTitleChanged = (s, e) =>
        {
            var win = tab.OwnerWindow ?? this;
            if (win._isWindowClosing || tab.IsDisposed) return;
            _ = win.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (win._isWindowClosing || tab.IsDisposed) return;
                if (tab.IsNewTab)
                {
                    tab.Title = tab.IsGuest ? "Modo Invitado" : (tab.IsIncognito ? "Incógnito" : "Nueva pestaña");
                }
                else
                {
                    tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Nueva pestaña" : core.DocumentTitle;
                    if (!tab.IsIncognito && !tab.IsGuest &&
                        !string.IsNullOrWhiteSpace(core.Source) &&
                        !TvStudioService.IsTvUrl(core.Source) &&
                        !LexClassStudioService.IsClassUrl(core.Source))
                    {
                        HistoryManager.UpdateTitle(core.Source, tab.Title);
                    }
                }

                if (win._activeTab == tab)
                {
                    win.UpdateCurrentTabBookmarkUI();
                }

                if (!tab.IsNewTab && !tab.IsIncognito && !tab.IsGuest)
                {
                    win.ScheduleSessionSave();
                }
            });
        };
        core.DocumentTitleChanged += onDocumentTitleChanged;
        tab.RegisterWebViewDetachHandler(() =>
        {
            try { core.DocumentTitleChanged -= onDocumentTitleChanged; } catch { }
        });
    }

    private async Task UpdateTabFaviconAsync(BrowserTab tab)
    {
        if (tab?.WebView?.CoreWebView2 == null || tab.IsDisposed) return;
        var ownerWin = tab.OwnerWindow ?? this;
        if (ownerWin._isWindowClosing) return;
        try
        {
            if (tab.IsNewTab || string.IsNullOrWhiteSpace(tab.Url) || tab.Url == "about:blank")
            {
                _ = ownerWin.Dispatcher.BeginInvoke(() =>
                {
                    if (!tab.IsDisposed) tab.FaviconImage = null;
                });
                return;
            }

            Stream? stream = null;
            try
            {
                stream = await tab.WebView.CoreWebView2.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            }
            catch { }

            string faviconUri = "";
            try
            {
                faviconUri = tab.WebView.CoreWebView2.FaviconUri ?? "";
            }
            catch { }

            var icon = await FaviconService.ResolveFaviconAsync(tab.Url, stream, faviconUri, tab.IsIncognito || tab.IsGuest);
            if (stream != null)
            {
                try { stream.Dispose(); } catch { }
            }

            var currentOwner = tab.OwnerWindow ?? ownerWin;
            if (icon != null && !tab.IsDisposed && !currentOwner._isWindowClosing)
            {
                _ = currentOwner.Dispatcher.BeginInvoke(() =>
                {
                    if (!tab.IsDisposed)
                    {
                        tab.FaviconImage = icon;
                    }
                });
            }
        }
        catch { }
    }

    // ─────────────────────────────────────────────────────────────────────
    // SELECCIONAR PESTAÑA Y MINI-REPRODUCTOR LIBRE AUTOMÁTICO
    // ─────────────────────────────────────────────────────────────────────
    private void SelectTab(BrowserTab? tab, bool force = false)
    {
        if (tab == null || tab.IsDisposed) return;
        if (!force && _activeTab == tab) return;

        try
        {
            var previousTab = _activeTab;
            if (previousTab != null && previousTab != tab && !previousTab.IsDisposed)
            {
                previousTab.LastDeactivatedUtc = DateTime.UtcNow;
                // Aislar fullscreen DOM/HTML5 de pestaña anterior (especialmente YouTube) antes de ocultarla con Ctrl+Tab
                if (IsTabInDomFullScreen(previousTab))
                {
                    RequestExitTabDomFullScreen(previousTab);
                }
            }

            if (ShouldTriggerAutoPiPOnTabSwitch(SettingsManager.Current.EnableAutoVideoPip, previousTab, tab))
            {
                try
                {
                    if (previousTab!.WebView?.CoreWebView2 != null)
                    {
                        _ = TriggerAutoPiPAsync(previousTab);
                    }
                }
                catch { }
            }

            try
            {
                if (tab.WebView?.CoreWebView2 != null)
                {
                    _ = TriggerExitPiPAsync(tab);
                }
            }
            catch { }

            if (_pipWindow?.IsVisible == true && _pipWindow.TargetTab == tab)
            {
                _pipWindow.HideAndDetach();
                ReinsertWebViewToContainer(tab);
            }

            foreach (var t in Tabs)
            {
                bool isCurrent = (t == tab);
                t.IsSelected = isCurrent;
                if (t.WebView != null && !t.IsDisposed)
                {
                    bool isFloating = _pipWindow?.IsVisible == true && _pipWindow.TargetTab == t;
                    t.WebView.Visibility = (isCurrent || isFloating) ? Visibility.Visible : Visibility.Collapsed;

                    try
                    {
                        if (t.WebView.CoreWebView2 != null)
                        {
                            if (!isCurrent && !isFloating)
                            {
                                bool isPlayingAudio = t.WebView.CoreWebView2.IsDocumentPlayingAudio;
                                bool keepForDownload = HasRetainedDownloadForCore(t.WebView.CoreWebView2);
                                t.WebView.CoreWebView2.MemoryUsageTargetLevel = (isPlayingAudio || keepForDownload)
                                    ? CoreWebView2MemoryUsageTargetLevel.Normal
                                    : CoreWebView2MemoryUsageTargetLevel.Low;
                            }
                            else if (isCurrent)
                            {
                                t.WebView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                            }
                        }
                    }
                    catch { }
                }
            }

            _activeTab = tab;
            TabActivationPolicy.RecordActivation(_tabActivationHistory, tab);
            CloseOpenToolbarPopups();
            if (PopupZoomWidget != null) PopupZoomWidget.IsOpen = false;

            if (tab?.WebView != null)
            {
                if (!BrowserContainer.Children.Contains(tab.WebView))
                {
                    if (tab.WebView.Parent is Panel existingParent)
                    {
                        existingParent.Children.Remove(tab.WebView);
                    }
                    BrowserContainer.Children.Add(tab.WebView);
                }

                tab.WebView.Visibility = Visibility.Visible;
                ResumeTab(tab);
            }

            UpdateFullScreenChromeState();

            if (tab?.WebView != null)
            {
                try
                {
                    BrowserContainer.UpdateLayout();
                    var ctrl = GetController(tab.WebView);
                    if (ctrl != null)
                    {
                        if (!ctrl.IsVisible) ctrl.IsVisible = true;
                        ctrl.NotifyParentWindowPositionChanged();
                    }
                    tab.WebView.InvalidateVisual();
                }
                catch { }

                var activeTabRef = tab;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    if (_activeTab != activeTabRef || activeTabRef.IsDisposed || activeTabRef.WebView == null) return;
                    try
                    {
                        var ctrl = GetController(activeTabRef.WebView);
                        if (ctrl != null)
                        {
                            if (!ctrl.IsVisible) ctrl.IsVisible = true;
                            ctrl.NotifyParentWindowPositionChanged();
                        }
                        activeTabRef.WebView.InvalidateVisual();
                    }
                    catch { }
                });
            }

            if (tab != null &&
                TabInitializationPolicy.ShouldTriggerDeferredLoadOnSelect(
                    tab.IsDisposed,
                    tab.IsLazyLoaded,
                    tab.IsLazyInitInProgress,
                    tab.Url))
            {
                if (tab.WebView?.CoreWebView2 != null)
                {
                    tab.IsLazyLoaded = false;
                    // Auditoría L7: Redirigir PDFs restaurados perezosamente por PdfStudioService
                    string navTarget = PdfStudioService.IsPdfTarget(tab.Url)
                        ? PdfStudioService.GetViewerUrl(tab.Url)
                        : tab.Url;
                    tab.WebView.CoreWebView2.Navigate(navTarget);
                }
                else
                {
                    _ = EnsureDeferredTabInitializedAndNavigateAsync(tab);
                }
            }

            if (tab != null)
            {
                bool isUserTypingInCurrentNewTab = tab.IsNewTab && _activeTab == tab && TxtUrl.IsKeyboardFocusWithin && !string.IsNullOrEmpty(TxtUrl.Text);
                if (!isUserTypingInCurrentNewTab)
                {
                    _isUpdatingOmniboxTextProgrammatically = true;
                    TxtUrl.Text = tab.IsNewTab ? "" : tab.Url;
                    _isUpdatingOmniboxTextProgrammatically = false;
                }
                PopupOmniboxSuggestions.IsOpen = false;
                UpdateShieldBadgeText();
                if (PopupShieldPanel != null && PopupShieldPanel.IsOpen)
                    UpdateShieldPopupUI();
                LoadingProgressBar.Visibility = tab.IsLoading ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdateNavigationButtons();
            UpdateSecurityIndicatorUI();
            UpdateCurrentTabBookmarkUI();
            UpdateZoomIndicatorUI(showFloating: false);
            UpdateVolumeBoosterUI();
            UpdateMediaSnifferUI();
            UpdateNotificationPermissionUI();
            _ = UpdateTranslateIndicatorUIAsync(tab);
            if (tab != null && tab.IsNewTab)
            {
                FocusOmniboxIfNewTab(tab);
            }
            else if (tab?.WebView != null && IsActive)
            {
                var tabFocusRef = tab;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (_activeTab == tabFocusRef && !tabFocusRef.IsDisposed && tabFocusRef.WebView != null &&
                        tabFocusRef.WebView.IsVisible && !TxtUrl.IsKeyboardFocusWithin)
                    {
                        try { tabFocusRef.WebView.Focus(); } catch { }
                    }
                });
            }
            RescheduleSuspensionTimer();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SelectTab] Error: {ex.Message}");
        }
    }

    private void FocusOmniboxIfNewTab(BrowserTab? tab)
    {
        if (tab == null || tab.IsDisposed || !tab.IsNewTab || _activeTab != tab) return;
        if (TxtUrl.IsKeyboardFocusWithin && !string.IsNullOrEmpty(TxtUrl.Text)) return;

        TxtUrl.Focus();
        Keyboard.Focus(TxtUrl);
        TxtUrl.CaretIndex = TxtUrl.Text.Length;
    }

    private static string GetDefaultTranslationTargetLanguage()
    {
        string iso = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return string.IsNullOrWhiteSpace(iso) ? "es" : iso.ToLowerInvariant();
    }

    private void InitializeTranslateLanguageList()
    {
        var languages = new List<TranslateLanguageItem>
        {
            new("es", "⭐ Español"),
            new("en", "⭐ Inglés (English)"),
            new("fr", "⭐ Francés (Français)"),
            new("pt", "⭐ Portugués (Português)"),
            new("de", "⭐ Alemán (Deutsch)"),
            new("it", "⭐ Italiano"),
            new("ja", "⭐ Japonés (日本語)"),
            new("zh-CN", "⭐ Chino Simplificado (简体中文)"),
            new("zh-TW", "⭐ Chino Tradicional (繁體中文)"),
            new("ru", "⭐ Ruso (Русский)"),
            new("ko", "⭐ Coreano (한국어)"),
            new("ar", "⭐ Árabe (العربية)"),
            new("hi", "⭐ Hindi (हिन्दी)"),
            new("nl", "⭐ Holandés (Nederlands)"),
            new("af", "Afrikáans"),
            new("sq", "Albanés"),
            new("am", "Amárico"),
            new("hy", "Armenio"),
            new("as", "Asamés"),
            new("ay", "Aymara"),
            new("az", "Azerbaiyano"),
            new("bm", "Bambara"),
            new("bn", "Bengalí"),
            new("bho", "Bhojpuri"),
            new("be", "Bielorruso"),
            new("my", "Birmano"),
            new("bs", "Bosnio"),
            new("bg", "Búlgaro"),
            new("ca", "Catalán"),
            new("ceb", "Cebuano"),
            new("cs", "Checo"),
            new("ny", "Chichewa"),
            new("si", "Cingalés"),
            new("co", "Corso"),
            new("hr", "Croata"),
            new("da", "Danés"),
            new("dv", "Divehi"),
            new("doi", "Dogri"),
            new("sk", "Eslovaco"),
            new("sl", "Esloveno"),
            new("eo", "Esperanto"),
            new("et", "Estonio"),
            new("eu", "Euskera (Vasco)"),
            new("ee", "Ewe"),
            new("tl", "Filipino (Tagalo)"),
            new("fi", "Finés"),
            new("fy", "Frisón"),
            new("gd", "Gaélico escocés"),
            new("cy", "Galés"),
            new("gl", "Gallego"),
            new("ka", "Georgiano"),
            new("el", "Griego"),
            new("gn", "Guaraní"),
            new("gu", "Guyaratí"),
            new("ha", "Hausa"),
            new("haw", "Hawaiano"),
            new("he", "Hebreo"),
            new("hmn", "Hmong"),
            new("hu", "Húngaro"),
            new("ig", "Igbo"),
            new("ilo", "Ilocano"),
            new("id", "Indonesio"),
            new("ga", "Irlandés"),
            new("is", "Islandés"),
            new("jv", "Javanés"),
            new("km", "Jemer (Camboyano)"),
            new("kn", "Kannada"),
            new("kk", "Kazajo"),
            new("rw", "Kinyarwanda"),
            new("ky", "Kirguís"),
            new("gom", "Konkani"),
            new("kri", "Krio"),
            new("ku", "Kurdo (Kurmanji)"),
            new("ckb", "Kurdo (Sorani)"),
            new("lo", "Lao"),
            new("la", "Latín"),
            new("lv", "Letón"),
            new("ln", "Lingala"),
            new("lt", "Lituano"),
            new("lg", "Luganda"),
            new("lb", "Luxemburgués"),
            new("mk", "Macedonio"),
            new("mai", "Maithili"),
            new("mg", "Malgache"),
            new("ms", "Malayo"),
            new("ml", "Malayalam"),
            new("mt", "Maltés"),
            new("mi", "Maorí"),
            new("mr", "Maratí"),
            new("mni-Mtei", "Meiteilon (Manipuri)"),
            new("mzo", "Mizo"),
            new("mn", "Mongol"),
            new("ne", "Nepalí"),
            new("no", "Noruego"),
            new("om", "Oromo"),
            new("pa", "Panyabí"),
            new("ps", "Pashto"),
            new("fa", "Persa"),
            new("pl", "Polaco"),
            new("qu", "Quechua"),
            new("ro", "Rumano"),
            new("sm", "Samoano"),
            new("sa", "Sánscrito"),
            new("nso", "Sepedi"),
            new("sr", "Serbio"),
            new("st", "Sesotho"),
            new("sn", "Shona"),
            new("sd", "Sindhi"),
            new("so", "Somalí"),
            new("sw", "Suajili"),
            new("sv", "Sueco"),
            new("su", "Sundanés"),
            new("tg", "Tayiko"),
            new("ta", "Tamil"),
            new("tt", "Tártaro"),
            new("te", "Telugu"),
            new("th", "Tailandés"),
            new("ti", "Tigriña"),
            new("ts", "Tsonga"),
            new("tr", "Turco"),
            new("tk", "Turcomano"),
            new("ak", "Twi"),
            new("uk", "Ucraniano"),
            new("ug", "Uigur"),
            new("ur", "Urdu"),
            new("uz", "Uzbeko"),
            new("vi", "Vietnamita"),
            new("xh", "Xhosa"),
            new("yi", "Yidis"),
            new("yo", "Yoruba"),
            new("zu", "Zulú")
        };
        CmbTargetLanguage.ItemsSource = languages;
        string defaultLang = GetDefaultTranslationTargetLanguage();
        CmbTargetLanguage.SelectedValue = languages.Any(l => l.Code.Equals(defaultLang, StringComparison.OrdinalIgnoreCase))
            ? defaultLang
            : "es";
    }

    private async Task UpdateTranslateIndicatorUIAsync(BrowserTab? tab)
    {
        if (tab == null || tab.IsDisposed || tab.IsNewTab || tab != _activeTab || tab.WebView?.CoreWebView2 == null)
        {
            PillTranslateIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            bool isTranslated = await TranslationService.IsPageTranslatedAsync(tab.WebView.CoreWebView2);
            if (isTranslated)
            {
                PillTranslateIndicator.Visibility = Visibility.Visible;
                TxtTranslateAction.Text = "Original";
                PillTranslateIndicator.Background = TryFindResource("PanelInfoPillBg") as Brush ?? s_translateActiveBgBrush;
                PillTranslateIndicator.ToolTip = "Página traducida (clic para cambiar idioma o restaurar)";
                return;
            }

            string lang = await TranslationService.DetectPageLanguageAsync(tab.WebView.CoreWebView2);
            string preferredLang = GetDefaultTranslationTargetLanguage();
            bool isForeign = !string.IsNullOrEmpty(lang) && !lang.StartsWith(preferredLang, StringComparison.OrdinalIgnoreCase);
            PillTranslateIndicator.Visibility = isForeign ? Visibility.Visible : Visibility.Collapsed;
            TxtTranslateAction.Text = "Traducir";
            PillTranslateIndicator.Background = TryFindResource("UtilityBtnBg") as Brush ?? s_translateDefaultBgBrush;
            PillTranslateIndicator.ToolTip = string.IsNullOrEmpty(lang) ? "Traducir esta página" : $"Traducir página ({lang.ToUpperInvariant()})";
        }
        catch
        {
            PillTranslateIndicator.Visibility = Visibility.Collapsed;
        }
    }

    private void PillTranslate_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.WebView?.CoreWebView2 == null || _activeTab.IsDisposed) return;
        ToggleToolbarPopup(PopupTranslate);
    }

    private void BtnCloseTranslatePopup_Click(object sender, RoutedEventArgs e)
    {
        PopupTranslate.IsOpen = false;
    }

    private async void BtnDoTranslate_Click(object sender, RoutedEventArgs e)
    {
        PopupTranslate.IsOpen = false;
        if (_activeTab?.WebView?.CoreWebView2 == null || _activeTab.IsDisposed) return;

        string targetLang = CmbTargetLanguage.SelectedValue as string ?? GetDefaultTranslationTargetLanguage();
        bool translated = await TranslationService.TranslatePageAsync(_activeTab.WebView.CoreWebView2, targetLang);
        if (translated)
        {
            TxtTranslateAction.Text = "Original";
            PillTranslateIndicator.Background = TryFindResource("PanelInfoPillBg") as Brush ?? s_translateActiveBgBrush;
            ShowToast($"🌐 Traduciendo página a {targetLang.ToUpperInvariant()}... Clic para opciones.");
        }
        else
        {
            ShowToast("⚠️ Este sitio restringe scripts de traducción (CSP).");
        }
    }

    private async void BtnRestoreTranslate_Click(object sender, RoutedEventArgs e)
    {
        PopupTranslate.IsOpen = false;
        if (_activeTab?.WebView?.CoreWebView2 == null || _activeTab.IsDisposed) return;

        await TranslationService.RestoreOriginalAsync(_activeTab.WebView.CoreWebView2);
        TxtTranslateAction.Text = "Traducir";
        PillTranslateIndicator.Background = TryFindResource("UtilityBtnBg") as Brush ?? s_translateDefaultBgBrush;
        ShowToast("Página restaurada al idioma original.");
    }

    // ─────────────────────────────────────────────────────────────────────
    // ARRASTRAR Y DESPLAZAR PESTAÑAS VISUALMENTE (LIVE SMOOTH DRAG & REORDER)
    // ─────────────────────────────────────────────────────────────────────
    private void Tab_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsBrowserLockOverlayActive()) return;
        try
        {
            if (e.OriginalSource is DependencyObject dep && FindVisualParent<Button>(dep) != null)
            {
                return;
            }

            if (sender is FrameworkElement el && el.DataContext is BrowserTab tab)
            {
                _draggedTab = tab;
                _draggedBorder = el as Border;
                _tabDragStartPoint = e.GetPosition(this);
                _isDraggingTab = false;
                SelectTab(tab);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TabDrag] Error in LeftButtonDown: {ex.Message}");
        }
    }

    private void Tab_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        try
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                if (_isDraggingTab) EndTabDrag();
                return;
            }

            if (_draggedTab == null || _draggedBorder == null) return;

            Point currentPos = e.GetPosition(this);
            double deltaX = currentPos.X - _tabDragStartPoint.X;
            double deltaY = currentPos.Y - _tabDragStartPoint.Y;

            if (!_isDraggingTab)
            {
                if (Math.Abs(deltaX) > 6 || Math.Abs(deltaY) > 8)
                {
                    _isDraggingTab = true;
                    _draggedBorder.CaptureMouse();

                    Panel.SetZIndex(_draggedBorder, 999);
                    _draggedBorder.Opacity = 0.9;
                    _draggedBorder.BorderBrush = s_dragTabBorderBrush;
                    _draggedBorder.BorderThickness = new Thickness(1.5);
                    _draggedBorder.Effect = new DropShadowEffect
                    {
                        BlurRadius = 14,
                        ShadowDepth = 4,
                        Direction = 270,
                        Opacity = 0.6,
                        Color = Colors.Black
                    };
                }
                else
                {
                    return;
                }
            }

            if (_isDraggingTab)
            {
                bool isOutsideTabBar = Math.Abs(deltaY) > 42 || currentPos.X < -30 || currentPos.X > ActualWidth + 30;
                if (isOutsideTabBar)
                {
                    _draggedBorder.Opacity = 0.65;
                    _draggedBorder.RenderTransform = new TranslateTransform(deltaX, deltaY);
                    return;
                }

                _draggedBorder.Opacity = 0.9;
                _draggedBorder.RenderTransform = new TranslateTransform(deltaX, 0);

                int currentIndex = Tabs.IndexOf(_draggedTab);
                if (currentIndex < 0) return;

                double currentWidth = _draggedBorder.ActualWidth > 0 ? _draggedBorder.ActualWidth : 120;

                if (deltaX > 15)
                {
                    int nextIndex = currentIndex + 1;
                    if (nextIndex < Tabs.Count)
                    {
                        double neighborWidth = currentWidth;
                        var container = TabsItemsControl.ItemContainerGenerator.ContainerFromIndex(nextIndex) as FrameworkElement;
                        if (container != null && container.ActualWidth > 0)
                        {
                            neighborWidth = container.ActualWidth;
                        }

                        double swapThreshold = (currentWidth + neighborWidth) * 0.40;
                        if (deltaX > swapThreshold)
                        {
                            Tabs.Move(currentIndex, nextIndex);
                            _tabDragStartPoint = new Point(_tabDragStartPoint.X + neighborWidth, _tabDragStartPoint.Y);
                            deltaX = currentPos.X - _tabDragStartPoint.X;
                            _draggedBorder.RenderTransform = new TranslateTransform(deltaX, 0);
                        }
                    }
                }
                else if (deltaX < -15)
                {
                    int prevIndex = currentIndex - 1;
                    if (prevIndex >= 0)
                    {
                        double neighborWidth = currentWidth;
                        var container = TabsItemsControl.ItemContainerGenerator.ContainerFromIndex(prevIndex) as FrameworkElement;
                        if (container != null && container.ActualWidth > 0)
                        {
                            neighborWidth = container.ActualWidth;
                        }

                        double swapThreshold = -(currentWidth + neighborWidth) * 0.40;
                        if (deltaX < swapThreshold)
                        {
                            Tabs.Move(currentIndex, prevIndex);
                            _tabDragStartPoint = new Point(_tabDragStartPoint.X - neighborWidth, _tabDragStartPoint.Y);
                            deltaX = currentPos.X - _tabDragStartPoint.X;
                            _draggedBorder.RenderTransform = new TranslateTransform(deltaX, 0);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TabDrag] Error in MouseMove: {ex.Message}");
            EndTabDrag();
        }
    }

    private void Tab_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndTabDrag();
    }

    private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndTabDrag();
    }

    private void EndTabDrag()
    {
        BrowserTab? tabToTearOff = null;
        MainWindow? targetDockWindow = null;

        try
        {
            if (_isDraggingTab && _draggedTab != null)
            {
                Point releasePos = Mouse.GetPosition(this);
                double deltaY = releasePos.Y - _tabDragStartPoint.Y;
                bool isOutsideTabBar = Math.Abs(deltaY) > 42 || releasePos.X < -30 || releasePos.X > ActualWidth + 30;

                if (isOutsideTabBar)
                {
                    targetDockWindow = TryFindTargetWindowAtCursor();
                    if (targetDockWindow != null || Tabs.Count > 1)
                    {
                        tabToTearOff = _draggedTab;
                    }
                }
            }

            if (_draggedBorder != null)
            {
                if (_draggedBorder.IsMouseCaptured)
                {
                    _draggedBorder.ReleaseMouseCapture();
                }
                _draggedBorder.RenderTransform = null;
                _draggedBorder.Opacity = 1.0;
                _draggedBorder.ClearValue(Border.BorderBrushProperty);
                _draggedBorder.ClearValue(Border.BorderThicknessProperty);
                _draggedBorder.Effect = null;
                Panel.SetZIndex(_draggedBorder, 0);
            }

            for (int i = 0; i < Tabs.Count; i++)
            {
                var cp = TabsItemsControl.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                if (cp != null)
                {
                    cp.RenderTransform = null;
                    Panel.SetZIndex(cp, 0);
                }
            }

            if (tabToTearOff == null && _draggedTab != null)
            {
                SelectTab(_draggedTab);
            }
        }
        catch { }
        finally
        {
            _isDraggingTab = false;
            _draggedBorder = null;
            _draggedTab = null;
        }

        if (tabToTearOff != null)
        {
            if (targetDockWindow != null)
            {
                MoveTabToWindow(tabToTearOff, targetDockWindow);
            }
            else if (Tabs.Count > 1)
            {
                DetachTabToNewWindow(tabToTearOff, useCursorPosition: true);
            }
        }
    }

    private MainWindow? TryFindTargetWindowAtCursor()
    {
        if (Application.Current == null) return null;
        if (!NativeMethods.GetCursorPos(out var screenPt)) return null;

        foreach (Window w in Application.Current.Windows)
        {
            if (w is MainWindow other && other != this &&
                other._isGuestSession == this._isGuestSession &&
                !other.IsBrowserLockOverlayActive() &&
                other.IsVisible && other.WindowState != WindowState.Minimized)
            {
                try
                {
                    Point relPt = other.PointFromScreen(new Point(screenPt.x, screenPt.y));
                    if (relPt.X >= 0 && relPt.X <= other.ActualWidth && relPt.Y >= -12 && relPt.Y <= 86)
                    {
                        return other;
                    }
                }
                catch { }
            }
        }
        return null;
    }

    private void MoveTabToWindow(BrowserTab tab, MainWindow targetWindow)
    {
        if (tab == null || tab.IsDisposed || targetWindow == null || targetWindow == this) return;
        if (targetWindow._isGuestSession != this._isGuestSession) return;

        int index = Tabs.IndexOf(tab);
        bool wasActive = (_activeTab == tab);

        if (_pipWindow.TargetTab == tab)
        {
            _pipWindow.HideAndDetach();
        }

        Tabs.Remove(tab);
        TabActivationPolicy.RemoveTab(_tabActivationHistory, tab);
        if (BrowserContainer.Children.Contains(tab.WebView))
        {
            BrowserContainer.Children.Remove(tab.WebView);
        }

        if (Tabs.Count == 0)
        {
            _activeTab = null;
            targetWindow.AttachExistingTab(tab);
            targetWindow.Activate();
            targetWindow.Focus();
            Close();
            return;
        }
        else if (wasActive)
        {
            _activeTab = null;
            var nextTab = TabActivationPolicy.SelectFallbackAfterRemoval(Tabs, _tabActivationHistory, index, t => t.IsDisposed);
            if (nextTab != null)
                SelectTab(nextTab, force: true);
        }

        targetWindow.AttachExistingTab(tab);
        targetWindow.Activate();
        targetWindow.Focus();
    }

    private void DetachTabToNewWindow(BrowserTab tab, bool useCursorPosition = false)
    {
        if (tab == null || tab.IsDisposed || Tabs.Count <= 1) return;

        int index = Tabs.IndexOf(tab);
        bool wasActive = (_activeTab == tab);

        if (_pipWindow.TargetTab == tab)
        {
            _pipWindow.HideAndDetach();
        }

        ResumeTab(tab);
        Tabs.Remove(tab);
        TabActivationPolicy.RemoveTab(_tabActivationHistory, tab);
        if (BrowserContainer.Children.Contains(tab.WebView))
        {
            BrowserContainer.Children.Remove(tab.WebView);
        }

        if (wasActive && Tabs.Count > 0)
        {
            _activeTab = null;
            var nextTab = TabActivationPolicy.SelectFallbackAfterRemoval(Tabs, _tabActivationHistory, index, t => t.IsDisposed);
            if (nextTab != null)
                SelectTab(nextTab, force: true);
        }
        RescheduleSuspensionTimer();

        var newWin = new MainWindow(null, tab, tab.IsIncognito, _isGuestSession)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = ActualWidth > 400 ? ActualWidth : 1280,
            Height = ActualHeight > 300 ? ActualHeight : 800
        };

        if (useCursorPosition && NativeMethods.GetCursorPos(out var pt))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            newWin.Left = (pt.x / scaleX) - 140;
            newWin.Top = (pt.y / scaleY) - 18;
            var workArea = UI.WindowScreenHelper.GetWorkAreaForDipPoint(newWin.Left + newWin.Width * 0.5, newWin.Top + newWin.Height * 0.5, this);
            newWin.Left = Math.Clamp(newWin.Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - newWin.Width));
            newWin.Top = Math.Clamp(newWin.Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - newWin.Height));
        }
        else
        {
            var workArea = UI.WindowScreenHelper.GetWorkAreaForWindow(this);
            double targetLeft = WindowState == WindowState.Maximized ? workArea.Left + 80 : Left + 36;
            double targetTop = WindowState == WindowState.Maximized ? workArea.Top + 60 : Top + 36;
            newWin.Left = Math.Clamp(targetLeft, workArea.Left, Math.Max(workArea.Left, workArea.Right - newWin.Width));
            newWin.Top = Math.Clamp(targetTop, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - newWin.Height));
        }

        newWin.Show();
        newWin.Activate();
        newWin.Focus();
    }

    // ─────────────────────────────────────────────────────────────────────
    // FIJADO DE PESTAÑAS (SOLO LOGO, LOGO Y NOMBRE, DESFIJAR)
    // ─────────────────────────────────────────────────────────────────────
    private void MenuPinLogoOnly_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab == null) return;

        tab.PinMode = TabPinMode.LogoOnly;
        MoveToPinnedSection(tab);
        UpdateTabWidths();
        ScheduleSessionSave();
    }

    private void MenuPinLogoAndName_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab == null) return;

        tab.PinMode = TabPinMode.LogoAndName;
        MoveToPinnedSection(tab);
        UpdateTabWidths();
        ScheduleSessionSave();
    }

    private void MenuUnpin_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab == null) return;

        tab.PinMode = TabPinMode.None;

        int oldIndex = Tabs.IndexOf(tab);
        int targetIndex = Tabs.Count(t => t.IsPinned);
        if (oldIndex != targetIndex && oldIndex >= 0 && targetIndex < Tabs.Count)
        {
            Tabs.Move(oldIndex, targetIndex);
        }
        UpdateTabWidths();
        RescheduleSuspensionTimer();
        ScheduleSessionSave();
    }

    private void MoveToPinnedSection(BrowserTab tab)
    {
        int oldIndex = Tabs.IndexOf(tab);
        int targetIndex = Tabs.Count(t => t.IsPinned && t != tab);
        if (oldIndex != targetIndex && oldIndex >= 0)
        {
            Tabs.Move(oldIndex, targetIndex);
        }
        SelectTab(tab);
    }

    // ─────────────────────────────────────────────────────────────────────
    // BARRA DE ACCESOS DIRECTOS PRO (BOOKMARKS BAR)
    // ─────────────────────────────────────────────────────────────────────
    private void UpdateCurrentTabBookmarkUI()
    {
        if (BorderCurrentTabBookmark == null || TxtCurrentTabBookmarkIcon == null || TxtCurrentTabBookmarkTitle == null) return;

        if (_activeTab == null || string.IsNullOrWhiteSpace(_activeTab.Url) || _activeTab.IsNewTab)
        {
            BorderCurrentTabBookmark.SetResourceReference(Border.BorderBrushProperty, "BorderDark");
            BorderCurrentTabBookmark.SetResourceReference(Border.BackgroundProperty, "BookmarkItemBg");
            TxtCurrentTabBookmarkIcon.Text = "＋";
            TxtCurrentTabBookmarkIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            TxtCurrentTabBookmarkTitle.Text = "Anclar página";
            return;
        }

        bool isBookmarked = BookmarkManager.IsBookmarked(_activeTab.Url);

        if (isBookmarked)
        {
            BorderCurrentTabBookmark.SetResourceReference(Border.BorderBrushProperty, "AccentColor");
            BorderCurrentTabBookmark.SetResourceReference(Border.BackgroundProperty, "BookmarkActiveBg");
            TxtCurrentTabBookmarkIcon.Text = "★";
            TxtCurrentTabBookmarkIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentHover");
            TxtCurrentTabBookmarkTitle.Text = string.IsNullOrWhiteSpace(_activeTab.Title) ? "Anclado" : _activeTab.Title;
        }
        else
        {
            BorderCurrentTabBookmark.SetResourceReference(Border.BorderBrushProperty, "BorderDark");
            BorderCurrentTabBookmark.SetResourceReference(Border.BackgroundProperty, "BookmarkItemBg");
            TxtCurrentTabBookmarkIcon.Text = "＋";
            TxtCurrentTabBookmarkIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            TxtCurrentTabBookmarkTitle.Text = string.IsNullOrWhiteSpace(_activeTab.Title) ? "Anclar página" : $"Anclar {_activeTab.Title}";
        }
    }

    private void CurrentTabBookmark_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isGuestSession || _activeTab == null || string.IsNullOrWhiteSpace(_activeTab.Url) || _activeTab.IsNewTab)
            return;

        bool nowBookmarked = BookmarkManager.ToggleBookmark(_activeTab.Title, _activeTab.Url);
        UpdateCurrentTabBookmarkUI();

        if (!nowBookmarked)
        {
            ShowUndoBanner();
        }
    }

    private void BookmarkItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement el && el.DataContext is BookmarkItem item)
        {
            if (!IsSafeHttpUrl(item.Url)) return;
            if (_activeTab?.WebView != null)
            {
                if (_activeTab.WebView.CoreWebView2 != null)
                {
                    _activeTab.WebView.CoreWebView2.Navigate(item.Url);
                }
                else if (Uri.TryCreate(item.Url, UriKind.Absolute, out var navUri))
                {
                    _activeTab.WebView.Source = navUri;
                }
            }
        }
    }

    private void BtnRemoveBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (_isGuestSession) return;
        if (sender is Button btn && btn.Tag is BookmarkItem item)
        {
            BookmarkManager.Remove(item);
            UpdateCurrentTabBookmarkUI();
            ShowUndoBanner();
        }
    }

    private void ShowUndoBanner()
    {
        UndoBanner.Visibility = Visibility.Visible;
        _undoBookmarkTimer.Stop();
        _undoBookmarkTimer.Start();
    }

    private void BtnUndoBookmark_Click(object sender, RoutedEventArgs e)
    {
        BookmarkManager.UndoRemove();
        _undoBookmarkTimer.Stop();
        UndoBanner.Visibility = Visibility.Collapsed;
        UpdateCurrentTabBookmarkUI();
    }

    private void BtnCloseUndoBanner_Click(object sender, RoutedEventArgs e)
    {
        _undoBookmarkTimer.Stop();
        UndoBanner.Visibility = Visibility.Collapsed;
    }

    private void BtnHideBookmarksBar_Click(object sender, RoutedEventArgs e)
    {
        SettingsManager.Current.ShowBookmarksBar = false;
        SettingsManager.Save();
        ShowToast("Barra de accesos directos oculta. Para volver a activarla ve a Configuración (o presiona Ctrl+Shift+B)");
    }

    public void FocusAndSelectTab(BrowserTab tab)
    {
        if (tab == null || tab.IsDisposed) return;
        SelectTab(tab, force: true);
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Focus();
    }

    // ─────────────────────────────────────────────────────────────────────
    // BOTONES Y PESTAÑAS (Auditoría E2: bloquear si BrowserLockOverlay está activo)
    // ─────────────────────────────────────────────────────────────────────
    private async void RunTabActionSafeAsync(Func<Task> action, string context)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            CrashLogger.Log(context, ex);
        }
    }

    private void BtnNewTab_Click(object sender, RoutedEventArgs e)
    {
        if (IsBrowserLockOverlayActive()) return;
        RunTabActionSafeAsync(() => AddNewTabAsync(null, isIncognito: false), "BtnNewTab_Click");
    }

    private void BtnNewIncognitoTab_Click(object sender, RoutedEventArgs e)
    {
        if (IsBrowserLockOverlayActive()) return;
        if (_isGuestSession)
        {
            _ = ExecuteWithOwnerUnlockAsync(
                "Ingresa tu PIN de propietario para abrir una pestaña de incógnito",
                owner => owner.AddNewTabAsync(null, isIncognito: true));
            return;
        }
        RunTabActionSafeAsync(() => AddNewTabAsync(null, isIncognito: true), "BtnNewIncognitoTab_Click");
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (IsBrowserLockOverlayActive()) return;
        if (sender is Button btn && btn.Tag is BrowserTab tabToClose)
        {
            CloseTab(tabToClose);
        }
    }

    private void CloseTab(BrowserTab tabToClose)
    {
        if (tabToClose.IsDisposed) return;
        tabToClose.IsDisposed = true;
        ReadAloudService.StopIfOwner(tabToClose.TabId.ToString());

        if (_nativePipSourceTab == tabToClose)
        {
            _nativePipTimer?.Stop();
            _nativePipLostTicks = 0;
            _nativePipSourceTab = null;
        }

        StopSnifferSessionForTab(tabToClose);
        _preFullScreenZoomByTab.Remove(tabToClose);
        tabToClose.CorsUnlocker?.Dispose();
        tabToClose.CorsUnlocker = null;
        tabToClose.ServiceWorkerWatchdog?.Dispose();
        tabToClose.ServiceWorkerWatchdog = null;
        tabToClose.ClearDetectedMedia();
        tabToClose.ActiveFrames.Clear();
        tabToClose.RecentReloadTimesUtc.Clear();
        tabToClose.CompatibilityPromptShownDomains.Clear();
        tabToClose.FaviconImage = null;
        tabToClose.OwnerWindow = null;

        if (tabToClose.PendingNotificationRequest != null)
        {
            tabToClose.PendingNotificationRequest.Resolve(CoreWebView2PermissionState.Default, savesInProfile: false);
            tabToClose.PendingNotificationRequest = null;
        }

        // Privacidad de Incógnito e Invitado: jamás guardar en el historial de Ctrl+Shift+T, y limitar a 25 (Auditoría F7)
        if (!tabToClose.IsIncognito && !tabToClose.IsGuest && !string.IsNullOrWhiteSpace(tabToClose.Url) && !tabToClose.IsNewTab)
        {
            if (_closedTabsHistory.Count >= 25)
            {
                var items = _closedTabsHistory.Take(24).Reverse().ToArray();
                _closedTabsHistory.Clear();
                foreach (var it in items)
                {
                    _closedTabsHistory.Push(it);
                }
            }
            _closedTabsHistory.Push((tabToClose.Url, tabToClose.Title, false));
        }

        int index = Tabs.IndexOf(tabToClose);
        bool wasActive = (_activeTab == tabToClose);

        Tabs.Remove(tabToClose);
        TabActivationPolicy.RemoveTab(_tabActivationHistory, tabToClose);
        RescheduleSuspensionTimer();

        if (TvStudioService.IsTvUrl(tabToClose.Url))
        {
            bool anyTvOpen = Application.Current?.Windows
                .OfType<MainWindow>()
                .Any(w => w.Tabs.Any(t => !t.IsDisposed && TvStudioService.IsTvUrl(t.Url))) == true;
            if (!anyTvOpen)
                TvStudioService.ReleaseAll();
        }

        if (_pipWindow.TargetTab == tabToClose)
        {
            _pipWindow.HideAndDetach();
        }

        if (Tabs.Count == 0)
        {
            _activeTab = null;
            Close();
            return;
        }
        else if (wasActive)
        {
            _activeTab = null;
            var nextTab = TabActivationPolicy.SelectFallbackAfterRemoval(Tabs, _tabActivationHistory, index, t => t.IsDisposed);
            if (nextTab != null)
                SelectTab(nextTab);
        }

        if (tabToClose.IsSuspendedByLex) { ResumeTab(tabToClose); }

        bool keepAliveForDownload = !_isWindowClosing && HasRetainedDownloadForCore(tabToClose.WebView?.CoreWebView2);
        if (keepAliveForDownload)
        {
            ParkTabWebViewForActiveDownload(tabToClose);
            return;
        }

        try { tabToClose.WebView?.CoreWebView2?.Stop(); } catch { }

        if (BrowserContainer.Children.Contains(tabToClose.WebView))
        {
            BrowserContainer.Children.Remove(tabToClose.WebView);
        }

        tabToClose.DetachWebViewHandlers();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            try { tabToClose.WebView?.Dispose(); } catch { }
        });
    }

    private void ReopenLastClosedTab()
    {
        if (IsBrowserLockOverlayActive() || _isGuestSession) return;
        if (_closedTabsHistory.Count > 0)
        {
            var (url, _, isIncognito) = _closedTabsHistory.Pop();
            RunTabActionSafeAsync(() => AddNewTabAsync(url, isIncognito), "ReopenLastClosedTab");
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // MENÚ CONTEXTUAL DE PESTAÑAS (CLIC DERECHO)
    // ─────────────────────────────────────────────────────────────────────
    private BrowserTab? GetTabFromMenuItem(object sender)
    {
        if (sender is MenuItem mi)
        {
            if (mi.DataContext is BrowserTab tab) return tab;
            if (mi.Parent is ContextMenu cm && cm.PlacementTarget is FrameworkElement fe && fe.DataContext is BrowserTab targetTab)
                return targetTab;
        }
        return _activeTab;
    }

    private void MenuNewTabRight_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        int targetIndex = tab != null ? Tabs.IndexOf(tab) + 1 : Tabs.Count;
        RunTabActionSafeAsync(() => AddNewTabAsync(null, isIncognito: tab?.IsIncognito ?? false, insertIndex: targetIndex), "MenuNewTabRight_Click");
    }

    private void MenuDuplicateTab_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab == null) return;
        RunTabActionSafeAsync(async () =>
        {
            int targetIndex = Tabs.IndexOf(tab) + 1;
            var duplicated = await AddNewTabAsync(tab.Url, isIncognito: tab.IsIncognito, insertIndex: targetIndex);
            if (duplicated == null) return;

            if (tab.IsPinned)
            {
                duplicated.PinMode = tab.PinMode;
                UpdateTabWidths();
                ScheduleSessionSave();
            }
        }, "MenuDuplicateTab_Click");
    }

    private void MenuToggleMute_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab?.WebView?.CoreWebView2 != null)
        {
            tab.IsMuted = !tab.IsMuted;
            try
            {
                tab.WebView.CoreWebView2.IsMuted = tab.IsMuted;
            }
            catch { }

            string json = JsonSerializer.Serialize(new { action = "set_mute", muted = tab.IsMuted });
            tab.WebView.CoreWebView2.PostWebMessageAsJson(json);
        }
    }

    private void MenuMoveToNewWindow_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab != null)
        {
            RunTabActionSafeAsync(async () =>
            {
                if (Tabs.Count <= 1)
                {
                    await AddNewTabAsync(null, isIncognito: false);
                }
                DetachTabToNewWindow(tab, useCursorPosition: false);
            }, "MenuMoveToNewWindow_Click");
        }
    }

    private void MenuReload_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab != null)
        {
            RecordUserReloadAndCheckCompat(tab);
            tab.WebView?.CoreWebView2?.Reload();
        }
    }

    public async Task RefreshTabShieldScriptsAsync(BrowserTab tab)
    {
        if (tab == null || tab.IsDisposed || tab.WebView?.CoreWebView2 == null)
            return;

        var core = tab.WebView.CoreWebView2;

        if (string.IsNullOrEmpty(tab.MediaRuntimeScriptId))
        {
            try
            {
                tab.MediaRuntimeScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    MediaRuntime.BuildInjectedScript(tab.RuntimeMessageToken));
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "SCRIPT_INJECT_ERROR", "MediaRuntime", "", "Refresh", ex.Message);
            }
        }

        if (!string.IsNullOrEmpty(tab.YouTubeScriptId))
        {
            try { core.RemoveScriptToExecuteOnDocumentCreated(tab.YouTubeScriptId); } catch { }
            tab.YouTubeScriptId = null;
        }
        if (!string.IsNullOrEmpty(tab.DailymotionScriptId))
        {
            try { core.RemoveScriptToExecuteOnDocumentCreated(tab.DailymotionScriptId); } catch { }
            tab.DailymotionScriptId = null;
        }
        if (!string.IsNullOrEmpty(tab.VideoDefuserScriptId))
        {
            try { core.RemoveScriptToExecuteOnDocumentCreated(tab.VideoDefuserScriptId); } catch { }
            tab.VideoDefuserScriptId = null;
        }
        if (!string.IsNullOrEmpty(tab.ShieldBootstrapScriptId))
        {
            try { core.RemoveScriptToExecuteOnDocumentCreated(tab.ShieldBootstrapScriptId); } catch { }
            tab.ShieldBootstrapScriptId = null;
        }
        foreach (string hostScriptId in tab.DrainShieldHostScriptIds())
        {
            try { core.RemoveScriptToExecuteOnDocumentCreated(hostScriptId); } catch { }
        }
        if (!string.IsNullOrEmpty(tab.CookieBannerScriptId))
        {
            try { core.RemoveScriptToExecuteOnDocumentCreated(tab.CookieBannerScriptId); } catch { }
            tab.CookieBannerScriptId = null;
        }

        var s = SettingsManager.Current;
        string ytHost = (tab.CurrentUri != null && MediaShieldRules.IsServiceHost(tab.CurrentUri.Host))
            ? tab.CurrentUri.Host
            : "youtube.com";
        var ytPolicy = SitePolicy.Resolve(ytHost, tab.TemporaryCompatMode);
        if (ytPolicy.YouTubeAdapter)
        {
            try
            {
                tab.YouTubeScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    YouTubeOptimizer.BuildInjectedScript(tab.RuntimeMessageToken));
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "SCRIPT_INJECT_ERROR", "YouTubeOptimizer", "", "Refresh", ex.Message);
            }
        }
        string dmHost = (tab.CurrentUri != null && DailymotionRules.IsDailymotionDomain(tab.CurrentUri.Host))
            ? tab.CurrentUri.Host
            : "dailymotion.com";
        var dmPolicy = SitePolicy.Resolve(dmHost, tab.TemporaryCompatMode);
        if (dmPolicy.DailymotionAdapter)
        {
            try
            {
                tab.DailymotionScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(DailymotionOptimizer.InjectedScript);
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "SCRIPT_INJECT_ERROR", "DailymotionOptimizer", "", "Refresh", ex.Message);
            }
        }

        if (s.EnableAdBlocker)
        {
            try
            {
                if (tab.ShieldBridge == null)
                {
                    tab.ShieldBridge = new LexShieldBridgeHostObject(
                        Guid.NewGuid().ToString("N"),
                        () => tab.PendingMainNavigationUri ?? tab.CurrentUri,
                        () => tab.TemporaryCompatMode);
                    try
                    {
                        core.AddHostObjectToScript("lexShield", tab.ShieldBridge);
                    }
                    catch (Exception ex)
                    {
                        ShieldLogger.LogForTab(tab, "LEXSHIELD_BRIDGE_REGISTER_ERROR", "Refresh", "", "MainFrame", $"{ex.GetType().Name}: {ex.Message}");
                    }
                }

                string bootstrapScript = LexShieldScriptletEngine.BuildBootstrapScript(tab.ShieldBridge.BridgeToken);
                tab.ShieldBootstrapScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(bootstrapScript);
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "SCRIPT_INJECT_ERROR", "LexShieldBootstrap", "", "Refresh", ex.Message);
            }

            try
            {
                string defuserScript = WebShield.GetVideoDefuserScript(s.EnableVideoPlayerDefuser, s.Shield?.Sites);
                tab.VideoDefuserScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(defuserScript);
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "SCRIPT_INJECT_ERROR", "VideoPlayerDefuser", "", "Refresh", ex.Message);
            }
        }

        if (s.EnableCookieBannerHiding)
        {
            try
            {
                tab.CookieBannerScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    CookieBannerShield.GetInjectedScript(s.Shield?.Sites, tab.RuntimeMessageToken));
            }
            catch (Exception ex)
            {
                ShieldLogger.LogForTab(tab, "SCRIPT_INJECT_ERROR", "CookieBannerShield", "", "Refresh", ex.Message);
            }
        }
    }

    public async Task RefreshAllTabsShieldScriptsAsync()
    {
        foreach (var tab in Tabs.ToList())
        {
            if (!tab.IsDisposed && tab.WebView?.CoreWebView2 != null)
            {
                await RefreshTabShieldScriptsAsync(tab);
            }
        }
    }

    private static List<string>? ReadJsonStringList(JsonElement root, string propName, int maxItems)
    {
        if (!root.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;
        int len = arr.GetArrayLength();
        if (len == 0)
            return null;

        var list = new List<string>(Math.Min(len, maxItems));
        foreach (var el in arr.EnumerateArray())
        {
            if (list.Count >= maxItems)
                break;
            if (el.ValueKind == JsonValueKind.String)
            {
                string? s = el.GetString();
                if (!string.IsNullOrEmpty(s))
                    list.Add(s);
            }
        }
        return list;
    }

    private void MenuCloseTab_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab != null) CloseTab(tab);
    }

    private void MenuCloseOtherTabs_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab == null) return;

        var otherTabs = Tabs.Where(t => t != tab && !t.IsPinned).ToList();
        foreach (var t in otherTabs)
        {
            CloseTab(t);
        }
    }

    private void MenuCloseTabsToRight_Click(object sender, RoutedEventArgs e)
    {
        var tab = GetTabFromMenuItem(sender);
        if (tab == null) return;

        int index = Tabs.IndexOf(tab);
        var tabsToRight = Tabs.Skip(index + 1).Where(t => !t.IsPinned).ToList();
        foreach (var t in tabsToRight)
        {
            CloseTab(t);
        }
    }

    internal static string FormatDownloadInterruptReason(CoreWebView2DownloadInterruptReason reason) => reason switch
    {
        CoreWebView2DownloadInterruptReason.UserPaused => "Pausada por el usuario",
        CoreWebView2DownloadInterruptReason.UserCanceled => "Cancelada por el usuario",
        CoreWebView2DownloadInterruptReason.NetworkDisconnected => "Conexión perdida",
        CoreWebView2DownloadInterruptReason.NetworkTimeout => "Tiempo de espera agotado",
        CoreWebView2DownloadInterruptReason.NetworkServerDown => "Servidor no disponible",
        CoreWebView2DownloadInterruptReason.NetworkInvalidRequest => "Solicitud inválida",
        CoreWebView2DownloadInterruptReason.NetworkFailed => "Error de red",
        CoreWebView2DownloadInterruptReason.FileNoSpace => "Espacio insuficiente en disco",
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "Acceso denegado al archivo",
        CoreWebView2DownloadInterruptReason.FileNameTooLong => "Nombre de archivo demasiado largo",
        CoreWebView2DownloadInterruptReason.FileTooLarge => "Archivo demasiado grande",
        CoreWebView2DownloadInterruptReason.FileMalicious => "Bloqueado por seguridad",
        CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => "Bloqueado por directiva",
        CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => "Falló verificación de seguridad",
        CoreWebView2DownloadInterruptReason.FileTransientError => "Archivo en uso o error temporal",
        CoreWebView2DownloadInterruptReason.FileFailed => "Error al escribir archivo",
        CoreWebView2DownloadInterruptReason.ServerForbidden => "Acceso prohibido (403)",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized => "No autorizado (401)",
        CoreWebView2DownloadInterruptReason.ServerNoRange => "El servidor no soporta reanudación",
        CoreWebView2DownloadInterruptReason.ServerBadContent or
        CoreWebView2DownloadInterruptReason.ServerUnexpectedResponse or
        CoreWebView2DownloadInterruptReason.ServerContentLengthMismatch or
        CoreWebView2DownloadInterruptReason.ServerFailed => "Error del servidor",
        CoreWebView2DownloadInterruptReason.DownloadProcessCrashed => "Proceso de descarga detenido",
        _ => reason.ToString()
    };

    private void MenuReopenClosedTab_Click(object sender, RoutedEventArgs e)
    {
        ReopenLastClosedTab();
    }
}
