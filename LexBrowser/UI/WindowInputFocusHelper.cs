using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using LexBrowser.Core.Interop;

namespace LexBrowser.UI;

/// <summary>
/// Helpers compartidos para garantizar foco real Win32 + foco de teclado WPF en controles de entrada
/// (especialmente al abrir diálogos sobre WebView2 o pantallas de bloqueo sin marco al iniciar).
/// </summary>
internal static class WindowInputFocusHelper
{
    internal static bool ShouldRedirectFocusToOverlayPin(
        bool isWindowClosing,
        bool isOverlayVisible,
        bool isPinPanelVisible,
        bool isPinPanelKeyboardFocusWithin,
        bool isPinInputKeyboardFocused)
    {
        return !isWindowClosing &&
               isOverlayVisible &&
               isPinPanelVisible &&
               !isPinPanelKeyboardFocusWithin &&
               !isPinInputKeyboardFocused;
    }

    internal static void ReclaimWin32KeyboardFocus(Window? window)
    {
        if (window == null || !window.IsVisible || window.WindowState == WindowState.Minimized)
            return;

        try
        {
            window.Activate();
        }
        catch { }

        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            if (NativeMethods.GetForegroundWindow() != hwnd)
            {
                _ = NativeMethods.SetForegroundWindow(hwnd);
            }

            if (NativeMethods.GetFocus() != hwnd)
            {
                _ = NativeMethods.SetFocus(hwnd);
            }
        }
        catch { }
    }

    internal static bool FocusInputControl(Window? window, IInputElement? target, bool activateWindow = true)
    {
        if (window == null || target == null)
            return false;

        if (target is UIElement ue && (!ue.IsVisible || !ue.IsEnabled || !ue.Focusable))
            return false;

        if (activateWindow)
        {
            ReclaimWin32KeyboardFocus(window);
        }

        try
        {
            FocusManager.SetFocusedElement(window, target);
            _ = Keyboard.Focus(target);
            if (target is UIElement element && !element.IsKeyboardFocused)
            {
                _ = element.Focus();
            }
            return ReferenceEquals(Keyboard.FocusedElement, target);
        }
        catch
        {
            return false;
        }
    }

    internal static void ScheduleInputFocus(
        Window? window,
        IInputElement? target,
        DispatcherPriority priority = DispatcherPriority.Input,
        bool activateWindow = true)
    {
        if (window == null || target == null)
            return;

        if (window.IsLoaded && window.IsVisible)
        {
            _ = FocusInputControl(window, target, activateWindow);
        }

        _ = window.Dispatcher.BeginInvoke(priority, () =>
        {
            if (target is FrameworkElement fe && !fe.IsLoaded)
                return;
            _ = FocusInputControl(window, target, activateWindow);
        });
    }
}
