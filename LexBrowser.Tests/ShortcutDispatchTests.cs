using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Xunit;

namespace LexBrowser.Tests;

public sealed class ShortcutDispatchTests
{
    public static IEnumerable<object[]> SingleShotShortcutCases()
    {
        yield return new object[] { Key.N, ModifierKeys.Control };
        yield return new object[] { Key.N, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.T, ModifierKeys.Control };
        yield return new object[] { Key.T, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.W, ModifierKeys.Control };
        yield return new object[] { Key.R, ModifierKeys.Control };
        yield return new object[] { Key.F5, ModifierKeys.None };
        yield return new object[] { Key.F11, ModifierKeys.None };
        yield return new object[] { Key.F12, ModifierKeys.None };
        yield return new object[] { Key.I, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.L, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.D, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.K, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.B, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.L, ModifierKeys.Control };
        yield return new object[] { Key.D, ModifierKeys.Alt };
        yield return new object[] { Key.OemComma, ModifierKeys.Control };
        yield return new object[] { Key.H, ModifierKeys.Control };
        yield return new object[] { Key.J, ModifierKeys.Control };
        yield return new object[] { Key.J, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.D0, ModifierKeys.Control };
        yield return new object[] { Key.NumPad0, ModifierKeys.Control };
        yield return new object[] { Key.D1, ModifierKeys.Control };
        yield return new object[] { Key.D9, ModifierKeys.Control };
        yield return new object[] { Key.Escape, ModifierKeys.None };
    }

    public static IEnumerable<object[]> RepeatableShortcutCases()
    {
        yield return new object[] { Key.Tab, ModifierKeys.Control };
        yield return new object[] { Key.Tab, ModifierKeys.Control | ModifierKeys.Shift };
        yield return new object[] { Key.OemPlus, ModifierKeys.Control };
        yield return new object[] { Key.Add, ModifierKeys.Control };
        yield return new object[] { Key.OemMinus, ModifierKeys.Control };
        yield return new object[] { Key.Subtract, ModifierKeys.Control };
    }

    [Theory]
    [MemberData(nameof(SingleShotShortcutCases))]
    public void SingleShotShortcuts_AcceptFirstPress_BlockRepeat_AndBlockImmediateEcho(
        Key key,
        ModifierKeys modifiers)
    {
        var lastKey = Key.None;
        var lastMods = ModifierKeys.None;
        long lastTick = 0;
        long lastF11Tick = 0;

        // Primera pulsación entra
        Assert.True(MainWindow.ShouldAcceptShortcutInvocation(
            key, modifiers, isRepeat: false, nowTickMs: 1000,
            ref lastKey, ref lastMods, ref lastTick, ref lastF11Tick, allowRepeat: false));

        // Repetición al mantener tecla pulsada debe rechazarse
        Assert.False(MainWindow.ShouldAcceptShortcutInvocation(
            key, modifiers, isRepeat: true, nowTickMs: 1120,
            ref lastKey, ref lastMods, ref lastTick, ref lastF11Tick, allowRepeat: false));

        // Eco simultáneo no repetido (ej. <40ms) debe rechazarse
        Assert.False(MainWindow.ShouldAcceptShortcutInvocation(
            key, modifiers, isRepeat: false, nowTickMs: 1010,
            ref lastKey, ref lastMods, ref lastTick, ref lastF11Tick, allowRepeat: false));

        // Una nueva pulsación intencional posterior vuelve a aceptarse
        long nextIntentionalMs = (modifiers == ModifierKeys.None && key == Key.F11) ? 1300 : 1080;
        Assert.True(MainWindow.ShouldAcceptShortcutInvocation(
            key, modifiers, isRepeat: false, nowTickMs: nextIntentionalMs,
            ref lastKey, ref lastMods, ref lastTick, ref lastF11Tick, allowRepeat: false));
    }

    [Theory]
    [MemberData(nameof(RepeatableShortcutCases))]
    public void RepeatableShortcuts_BlockImmediateDoubleEcho_ButAllowIntentionalHoldRepeat(
        Key key,
        ModifierKeys modifiers)
    {
        var lastKey = Key.None;
        var lastMods = ModifierKeys.None;
        long lastTick = 0;
        long lastF11Tick = 0;

        Assert.True(MainWindow.ShouldAcceptShortcutInvocation(
            key, modifiers, isRepeat: false, nowTickMs: 2000,
            ref lastKey, ref lastMods, ref lastTick, ref lastF11Tick, allowRepeat: true));

        // Eco no repetido inmediato bloqueado
        Assert.False(MainWindow.ShouldAcceptShortcutInvocation(
            key, modifiers, isRepeat: false, nowTickMs: 2012,
            ref lastKey, ref lastMods, ref lastTick, ref lastF11Tick, allowRepeat: true));

        // Auto-repetición legítima al mantener pulsado (zoom / cambiar pestañas) sí avanza
        Assert.True(MainWindow.ShouldAcceptShortcutInvocation(
            key, modifiers, isRepeat: true, nowTickMs: 2250,
            ref lastKey, ref lastMods, ref lastTick, ref lastF11Tick, allowRepeat: true));
    }

    [Fact]
    public void ShouldDeferShortcutFromSource_ReturnsTrueWhenWebViewOwnsInput()
    {
        Assert.False(MainWindow.ShouldDeferShortcutFromSource(false, false));
        Assert.True(MainWindow.ShouldDeferShortcutFromSource(true, false));
        Assert.True(MainWindow.ShouldDeferShortcutFromSource(false, true));
        Assert.True(MainWindow.ShouldDeferShortcutFromSource(true, true));
    }

    [Fact]
    public void ShortcutRoutingArchitecture_EnforcesSingleDispatchAndGuardsEveryAction()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string tabsCs = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "MainWindow.Tabs.cs"));
        string xamlCs = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "MainWindow.xaml.cs"));
        string pipCs = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "UI", "Views", "FloatingPipWindow.xaml.cs"));

        // 1. No debe existir suscripción redundante a tab.WebView.PreviewKeyDown en ConfigureTabWebViewAsync
        Assert.DoesNotContain("tab.WebView.PreviewKeyDown +=", tabsCs, StringComparison.Ordinal);

        // 2. onAcceleratorKeyPressed debe ignorar eventos ya manejados por WPF o con WebView hospedado en Window
        Assert.Contains("if (args.Handled)", tabsCs, StringComparison.Ordinal);
        Assert.Contains("System.Windows.Window.GetWindow(tab.WebView) != null", tabsCs, StringComparison.Ordinal);

        // 3. MainWindow_PreviewKeyDown debe ignorar eventos ya manejados y diferir mutaciones cuando foco está en WebView
        Assert.Contains("if (e.Handled || IsLocked)", xamlCs, StringComparison.Ordinal);
        Assert.Contains("ShouldDeferShortcutFromSource(", xamlCs, StringComparison.Ordinal);

        // 4. FloatingPipWindow reenvía PreviewKeyDown a OwnerWindow
        Assert.Contains("FloatingPipWindow_PreviewKeyDown", pipCs, StringComparison.Ordinal);
        Assert.Contains("HandleBrowserShortcutKey(", pipCs, StringComparison.Ordinal);

        // 5. Cada RunShortcutAction dentro de HandleBrowserShortcutKey debe ir precedido por AcceptShortcutOnce
        int start = xamlCs.IndexOf("internal bool HandleBrowserShortcutKey(", StringComparison.Ordinal);
        int end = xamlCs.IndexOf("private void ScrollViewer_PreviewMouseWheel", start, StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        string methodBody = xamlCs.Substring(start, end - start);

        int runCalls = Regex.Matches(methodBody, @"\bRunShortcutAction\(").Count;
        int guardCalls = Regex.Matches(methodBody, @"\bAcceptShortcutOnce\(").Count;
        Assert.True(runCalls >= 20, $"Se esperaban >= 20 acciones de atajo, encontradas: {runCalls}");
        Assert.Equal(runCalls, guardCalls);
    }

    [Fact]
    public void LexBrowserCsproj_IsAtVersion288()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string csproj = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "LexBrowser.csproj"));
        Assert.Contains("<Version>2.8.8</Version>", csproj, StringComparison.Ordinal);
        Assert.Contains("<AssemblyVersion>2.8.8.0</AssemblyVersion>", csproj, StringComparison.Ordinal);
        Assert.Contains("<FileVersion>2.8.8.0</FileVersion>", csproj, StringComparison.Ordinal);
    }
}
