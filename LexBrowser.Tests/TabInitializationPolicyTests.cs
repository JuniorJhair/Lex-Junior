using System;
using System.IO;
using System.Text.RegularExpressions;
using LexBrowser.Core;
using LexBrowser.UI.Models;
using Xunit;

namespace LexBrowser.Tests;

public sealed class TabInitializationPolicyTests
{
    [Fact]
    public void ShouldTriggerDeferredLoadOnSelect_ReturnsFalse_ForNonLazyNewTabWithInitialUrl()
    {
        // Caso real al abrir un PDF desde Gmail/Descargas/Historial/NewWindowRequested:
        // deferWebViewInit=false (IsLazyLoaded=false) aunque CoreWebView2 aún sea null durante SelectTab.
        bool result = TabInitializationPolicy.ShouldTriggerDeferredLoadOnSelect(
            isDisposed: false,
            isLazyLoaded: false,
            isInitInProgress: false,
            url: "https://pdf.lex.local/viewer.html?file=doc.pdf");

        Assert.False(result);
    }

    [Fact]
    public void ShouldTriggerDeferredLoadOnSelect_ReturnsFalse_WhenInitAlreadyInProgressOrDisposedOrEmptyUrl()
    {
        Assert.False(TabInitializationPolicy.ShouldTriggerDeferredLoadOnSelect(
            isDisposed: true, isLazyLoaded: true, isInitInProgress: false, url: "https://example.com"));
        Assert.False(TabInitializationPolicy.ShouldTriggerDeferredLoadOnSelect(
            isDisposed: false, isLazyLoaded: true, isInitInProgress: true, url: "https://example.com"));
        Assert.False(TabInitializationPolicy.ShouldTriggerDeferredLoadOnSelect(
            isDisposed: false, isLazyLoaded: true, isInitInProgress: false, url: "   "));
        Assert.False(TabInitializationPolicy.ShouldTriggerDeferredLoadOnSelect(
            isDisposed: false, isLazyLoaded: true, isInitInProgress: false, url: null));
    }

    [Fact]
    public void ShouldTriggerDeferredLoadOnSelect_ReturnsTrue_OnlyForIdleDeferredLazyTabWithUrl()
    {
        Assert.True(TabInitializationPolicy.ShouldTriggerDeferredLoadOnSelect(
            isDisposed: false,
            isLazyLoaded: true,
            isInitInProgress: false,
            url: "https://www.youtube.com/watch?v=dQw4w9WgXcQ"));
    }

    [Fact]
    public void ShouldApplyConfiguredHandlers_RejectsStaleGenerationDisposedOrSwappedCore()
    {
        Assert.True(TabInitializationPolicy.ShouldApplyConfiguredHandlers(
            isDisposed: false, hasMatchingCoreWebView: true, expectedGeneration: 2, currentGeneration: 2));

        Assert.False(TabInitializationPolicy.ShouldApplyConfiguredHandlers(
            isDisposed: false, hasMatchingCoreWebView: true, expectedGeneration: 1, currentGeneration: 2));
        Assert.False(TabInitializationPolicy.ShouldApplyConfiguredHandlers(
            isDisposed: true, hasMatchingCoreWebView: true, expectedGeneration: 2, currentGeneration: 2));
        Assert.False(TabInitializationPolicy.ShouldApplyConfiguredHandlers(
            isDisposed: false, hasMatchingCoreWebView: false, expectedGeneration: 2, currentGeneration: 2));
        Assert.False(TabInitializationPolicy.ShouldApplyConfiguredHandlers(
            isDisposed: false, hasMatchingCoreWebView: true, expectedGeneration: 0, currentGeneration: 0));
    }

    [Fact]
    public void BrowserTab_BeginConfigureGeneration_IncrementsMonotonically_AndDetachClearsRegisteredHandlers()
    {
        var tab = new BrowserTab();
        int detachCalls = 0;

        long g1 = tab.BeginConfigureGeneration();
        long g2 = tab.BeginConfigureGeneration();
        Assert.Equal(1, g1);
        Assert.Equal(2, g2);
        Assert.Equal(2, tab.CurrentConfigureGeneration);

        tab.RegisterWebViewDetachHandler(() => detachCalls++);
        tab.RegisterWebViewDetachHandler(() => detachCalls++);
        Assert.Equal(2, tab.RegisteredWebViewDetachHandlerCount);

        tab.DetachWebViewHandlers();
        Assert.Equal(2, detachCalls);
        Assert.Equal(0, tab.RegisteredWebViewDetachHandlerCount);

        // Idempotente en segunda llamada sin nuevos registros
        tab.DetachWebViewHandlers();
        Assert.Equal(2, detachCalls);
    }

    [Fact]
    public void MainWindowTabs_DoesNotTriggerDeferredLoadJustBecauseCoreWebViewIsNull_AndGuardsSingleInit()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string tabsCs = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "MainWindow.Tabs.cs"));

        Assert.DoesNotContain(
            "tab.IsLazyLoaded || tab.WebView?.CoreWebView2 == null",
            tabsCs,
            StringComparison.Ordinal);
        Assert.Contains(
            "TabInitializationPolicy.ShouldTriggerDeferredLoadOnSelect",
            tabsCs,
            StringComparison.Ordinal);
        Assert.Contains(
            "TabInitializationPolicy.ShouldApplyConfiguredHandlers",
            tabsCs,
            StringComparison.Ordinal);
        Assert.Contains(
            "tab.CoreInitSemaphore.WaitAsync()",
            tabsCs,
            StringComparison.Ordinal);

        // Asegurar una sola suscripción a NewWindowRequested dentro de ConfigureTabWebViewAsync
        int newWindowSubscriptions = Regex.Matches(
            tabsCs,
            @"core\.NewWindowRequested\s*\+=\s*onNewWindowRequested").Count;
        Assert.Equal(1, newWindowSubscriptions);
    }

    [Fact]
    public void LexBrowserCsproj_KeepsVersion287AsRequested()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string csproj = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "LexBrowser.csproj"));
        Assert.Contains("<Version>2.8.7</Version>", csproj, StringComparison.Ordinal);
    }
}
